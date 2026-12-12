using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CMSAPI.Controllers;

// The Daily Work Board for Claude: a Model Context Protocol server (streamable HTTP, JSON answers) at POST /mcp.
// Each request carries the person's Claude token (OAuthController); without a live one the answer is 401 with
// a pointer to the sign-in metadata, which is how Claude knows to ask the person to connect. The tools are in
// WorkBoardTools and act as that person, with their permissions as of now.
[AllowAnonymous]
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
public class McpController : ControllerBase
{
    /// <summary>Protocol versions this server speaks, newest first.</summary>
    public static readonly string[] Versions = { "2025-06-18", "2025-03-26", "2024-11-05" };

    private const string Instructions =
        "The NexEagle CMS Daily Work Board, as the signed-in team member. Start with whoami. Refer to items by key (CON-12). " +
        "Ask before moving an item to a Done column or giving it to someone else. Nothing can be deleted from here; " +
        "everything is saved under the person's name, marked via Claude.";

    private readonly IClaudeConnectService _connect;
    private readonly WorkBoardTools _tools;
    private readonly IConfiguration _config;
    private readonly ILogger<McpController> _log;

    public McpController(IClaudeConnectService connect, WorkBoardTools tools, IConfiguration config, ILogger<McpController> log)
    {
        _connect = connect;
        _tools = tools;
        _config = config;
        _log = log;
    }

    [HttpGet("/mcp")]
    public IActionResult Get() => StatusCode(405);   // no server-to-client stream

    [HttpPost("/mcp")]
    [EnableRateLimiting("ClaudeMcp")]
    public async Task<IActionResult> Post()
    {
        var user = await _connect.ValidateAccessTokenAsync(ClaudeConnectRules.BearerToken(Request.Headers.Authorization));
        if (user == null)
        {
            var base_ = OAuthController.PublicBase(Request, _config);
            Response.Headers["WWW-Authenticate"] = $"Bearer resource_metadata=\"{base_}/.well-known/oauth-protected-resource\"";
            return Unauthorized(new { error = "invalid_token", error_description = "Connect Claude to the CMS again." });
        }

        JsonDocument doc;
        try { doc = await JsonDocument.ParseAsync(Request.Body); }
        catch (JsonException) { return Ok(Error(null, -32700, "Parse error")); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Ok(Error(null, -32600, "Send one JSON-RPC request at a time."));
            var id = root.TryGetProperty("id", out var idEl) ? JsonNode.Parse(idEl.GetRawText()) : null;
            var method = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            var prms = root.TryGetProperty("params", out var p) ? p : default;

            // A notification (no id) gets no answer.
            if (id == null) return Accepted();

            var answer = await HandleAsync(user, method, prms);
            if (answer.Error != null) return Ok(Error(id, answer.Code, answer.Error));
            return Ok(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = answer.Result });
        }
    }

    private sealed record Answer(JsonNode? Result, int Code = 0, string? Error = null);

    private async Task<Answer> HandleAsync(ConnectedUser user, string? method, JsonElement prms)
    {
        switch (method)
        {
            case "initialize":
            {
                var asked = prms.ValueKind == JsonValueKind.Object && prms.TryGetProperty("protocolVersion", out var v) ? v.GetString() : null;
                var version = asked != null && Versions.Contains(asked) ? asked : Versions[0];
                return new Answer(new JsonObject
                {
                    ["protocolVersion"] = version,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "nexeagle-cms-work-board", ["title"] = "NexEagle CMS — Daily Work Board", ["version"] = "1.0.0" },
                    ["instructions"] = Instructions,
                });
            }
            case "ping":
                return new Answer(new JsonObject());
            case "tools/list":
            {
                var list = new JsonArray();
                foreach (var t in WorkBoardTools.List(user))
                    list.Add(new JsonObject
                    {
                        ["name"] = t.Name,
                        ["title"] = t.Title,
                        ["description"] = t.Description,
                        ["inputSchema"] = JsonNode.Parse(t.InputSchema.ToJsonString()),
                        ["annotations"] = new JsonObject
                        {
                            ["title"] = t.Title,
                            ["readOnlyHint"] = t.ReadOnly,
                            ["destructiveHint"] = false,
                            ["idempotentHint"] = t.ReadOnly,
                            ["openWorldHint"] = false,
                        },
                    });
                return new Answer(new JsonObject { ["tools"] = list });
            }
            case "tools/call":
            {
                if (prms.ValueKind != JsonValueKind.Object || !prms.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String)
                    return new Answer(null, -32602, "params.name is needed.");
                var name = n.GetString()!;
                var args = prms.TryGetProperty("arguments", out var a) ? a : default;
                BoardToolResult r;
                try { r = await _tools.CallAsync(user, name, args); }
                catch (Exception e)
                {
                    _log.LogError(e, "Claude tool {Tool} failed for {User}", name, user.UserId);
                    r = BoardToolResult.Fail("Something went wrong on the CMS. Try again, or do it on the board.");
                }
                return new Answer(new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = r.Text }),
                    ["isError"] = r.IsError,
                });
            }
            case "resources/list":
                return new Answer(new JsonObject { ["resources"] = new JsonArray() });
            case "prompts/list":
                return new Answer(new JsonObject { ["prompts"] = new JsonArray() });
            default:
                return new Answer(null, -32601, "Method not found: " + method);
        }
    }

    private static JsonObject Error(JsonNode? id, int code, string message) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };
}
