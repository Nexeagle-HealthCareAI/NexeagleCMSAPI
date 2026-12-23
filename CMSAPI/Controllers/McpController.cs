using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CMSAPI.Controllers;

// The NexEagle CMS for Claude: a Model Context Protocol server (streamable HTTP, JSON answers) at POST /mcp.
// Each request carries the person's Claude token (OAuthController); without a live one the answer is 401 with
// a pointer to the sign-in metadata, which is how Claude knows to ask the person to connect. The tools come from
// each CMS area (ICmsToolSet: the board, the Health Wiki, Keywords, Google, marketing) and act as that person,
// with their permissions as of now: an area the role does not include lists no tools.
[AllowAnonymous]
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
public class McpController : ControllerBase
{
    /// <summary>Protocol versions this server speaks, newest first.</summary>
    public static readonly string[] Versions = { "2025-06-18", "2025-03-26", "2024-11-05" };

    private const string Instructions =
        "The NexEagle CMS, as the signed-in team member: the Daily Work Board, the Doctor Dekho Health Wiki, Keywords and SEO, " +
        "Google and marketing, as far as their role allows. Start with whoami. " +
        "Board: refer to items by key (CON-12); ask before moving an item to Done or giving it to someone else. " +
        "Health Wiki: write drafts only, accurate and cautious, with sources, never inventing facts, studies or doctors; run wiki_seo_check " +
        "against the phrase people search for (use keywords to find it) and link to Doctor Dekho doctor pages; ask before wiki_send_for_review. " +
        "Only a verified doctor or an editor approves and publishes. " +
        "Website live chat (live_chats, live_chat, live_chat_reply): reply as Vita, an AI assistant, only from NexEagle's own facts, never medical advice or invented prices; " +
        "show the person the reply before sending unless they told you to answer waiting chats without asking; Vita stays out of a chat a person on the team has taken over. " +
        "Content Planner (content_week, content_piece_save…): plan pieces by week, platform and pillar and fill empty slots; never post, and record a post's link only when the person posted it. " +
        "Docs (docs_folders, docs_list, doc_read, docs_folder_create, doc_save): pages are read and written in Markdown; read a page before changing it and pass its version; " +
        "write only what the person asked for. " +
        "Apart from those chat replies nothing can be deleted or sent to customers from here; everything is saved under the person's name, marked via Claude.";

    private readonly IClaudeConnectService _connect;
    private readonly IEnumerable<ICmsToolSet> _areas;
    private readonly IConfiguration _config;
    private readonly ILogger<McpController> _log;

    public McpController(IClaudeConnectService connect, IEnumerable<ICmsToolSet> areas, IConfiguration config, ILogger<McpController> log)
    {
        _connect = connect;
        _areas = areas;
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
                    ["serverInfo"] = new JsonObject { ["name"] = "nexeagle-cms", ["title"] = "NexEagle CMS", ["version"] = "2.0.0" },
                    ["instructions"] = Instructions,
                });
            }
            case "ping":
                return new Answer(new JsonObject());
            case "tools/list":
            {
                var list = new JsonArray();
                foreach (var t in _areas.SelectMany(a => a.List(user)))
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
                var area = _areas.FirstOrDefault(a => a.Handles(name));
                try
                {
                    r = area == null
                        ? BoardToolResult.Fail("There is no tool called " + name + ". Deleting and sending are not possible from Claude.")
                        : await area.CallAsync(user, name, args);
                }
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
