using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.GitHub;

/// <summary>
/// GitHub as the "NexEagle CMS" GitHub App, installed on NexEagleWebsite and DoctorDekhoWeb only. GitHub__AppId and
/// GitHub__PrivateKey (the app's .pem, newlines as \n) or GitHub__PrivateKeyBase64 on the server. The app signs a
/// 9-minute JWT, swaps it for an installation token (cached until 5 minutes before it ends) and calls the REST API.
/// Permissions the app needs: Actions read and write, Contents read and write, Pull requests read and write, Metadata
/// read, Deployments read.
/// </summary>
public class GitHubAppClient : IGitHubApp, IGitHubPulls
{
    private readonly HttpClient _http;
    private readonly ILogger<GitHubAppClient> _logger;
    private readonly string? _appId;
    private readonly RSA? _key;
    // Shared: the typed HttpClient makes a new client per scope, and an installation token lasts an hour.
    private static readonly ConcurrentDictionary<string, (string Token, DateTime Until)> _tokens = new();

    public GitHubAppClient(HttpClient http, IConfiguration config, ILogger<GitHubAppClient> logger)
    {
        _http = http;
        _logger = logger;
        _http.BaseAddress ??= new Uri(config["GitHub:ApiUrl"] is { Length: > 0 } u ? u.TrimEnd('/') + "/" : "https://api.github.com/");
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd("NexEagle-CMS");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        _appId = config["GitHub:AppId"];
        var pem = config["GitHub:PrivateKey"];
        if (string.IsNullOrWhiteSpace(pem) && config["GitHub:PrivateKeyBase64"] is { Length: > 0 } b64)
        {
            try { pem = Encoding.UTF8.GetString(Convert.FromBase64String(b64)); } catch (FormatException) { pem = null; }
        }
        if (!string.IsNullOrWhiteSpace(pem) && !string.IsNullOrWhiteSpace(_appId))
        {
            try
            {
                var rsa = RSA.Create();
                rsa.ImportFromPem(pem.Replace("\\n", "\n"));
                _key = rsa;
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                _logger.LogWarning("GitHub App private key could not be read: {Message}", ex.Message);
            }
        }
    }

    public bool IsConfigured => _key != null && !string.IsNullOrWhiteSpace(_appId);

    /// <summary>The app's own JWT (RS256), valid 9 minutes from a minute ago.</summary>
    internal static string AppJwt(string appId, RSA key, DateTimeOffset now)
    {
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = B64(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        var payload = B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { iat = now.AddSeconds(-60).ToUnixTimeSeconds(), exp = now.AddMinutes(9).ToUnixTimeSeconds(), iss = appId })));
        var sig = key.SignData(Encoding.ASCII.GetBytes(header + "." + payload), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return header + "." + payload + "." + B64(sig);
    }

    private async Task<string> TokenAsync(string owner, string repo, CancellationToken ct)
    {
        if (!IsConfigured) throw new GitHubException(503, "GitHub is not connected: set GitHub__AppId and GitHub__PrivateKey on the server.");
        var cacheKey = (owner + "/" + repo).ToLowerInvariant();
        if (_tokens.TryGetValue(cacheKey, out var t) && t.Until > DateTime.UtcNow) return t.Token;
        var jwt = AppJwt(_appId!, _key!, DateTimeOffset.UtcNow);
        using var findReq = new HttpRequestMessage(HttpMethod.Get, $"repos/{owner}/{repo}/installation");
        findReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        using var findRes = await _http.SendAsync(findReq, ct);
        if (findRes.StatusCode == HttpStatusCode.NotFound)
            throw new GitHubException(404, $"The NexEagle CMS GitHub App is not installed on {owner}/{repo}. Install it there in GitHub (organisation settings → GitHub Apps).");
        var installation = await ReadAsync(findRes, ct);
        var id = installation?["id"]?.GetValue<long>() ?? throw new GitHubException(502, "GitHub did not say which installation to use.");
        using var tokReq = new HttpRequestMessage(HttpMethod.Post, $"app/installations/{id}/access_tokens");
        tokReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        using var tokRes = await _http.SendAsync(tokReq, ct);
        var tok = await ReadAsync(tokRes, ct);
        var token = tok?["token"]?.GetValue<string>() ?? throw new GitHubException(502, "GitHub gave no installation token.");
        var until = DateTime.TryParse(tok?["expires_at"]?.GetValue<string>(), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var e) ? e.AddMinutes(-5) : DateTime.UtcNow.AddMinutes(50);
        _tokens[cacheKey] = (token, until);
        return token;
    }

    private async Task<JsonNode?> SendAsync(string owner, string repo, HttpMethod method, string path, object? body, CancellationToken ct, bool allow404 = false)
    {
        var token = await TokenAsync(owner, repo, ct);
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req, ct);
        if (allow404 && res.StatusCode == HttpStatusCode.NotFound) return null;
        return await ReadAsync(res, ct);
    }

    private async Task<JsonNode?> ReadAsync(HttpResponseMessage res, CancellationToken ct)
    {
        var text = await res.Content.ReadAsStringAsync(ct);
        if (res.IsSuccessStatusCode) return text.Length == 0 ? null : JsonNode.Parse(text);
        string? message = null;
        try { message = JsonNode.Parse(text)?["message"]?.GetValue<string>(); } catch (JsonException) { }
        _logger.LogWarning("GitHub answered {Status}: {Message}", (int)res.StatusCode, message ?? text[..Math.Min(text.Length, 200)]);
        throw new GitHubException((int)res.StatusCode, (int)res.StatusCode switch
        {
            401 => "GitHub refused the CMS's sign-in. Check GitHub__AppId and the private key on the server.",
            403 => "The NexEagle CMS GitHub App is not allowed to do that. Check its permissions (Actions, Contents and Pull requests: read and write) " + (message != null ? $"({message})" : ""),
            404 => "GitHub could not find that (repo, branch or workflow).",
            405 => message ?? "GitHub cannot merge this pull request yet.",
            409 => message ?? "GitHub could not merge: the branches conflict.",
            422 => message ?? "GitHub did not accept the request.",
            _ => $"GitHub answered {(int)res.StatusCode}" + (message != null ? $": {message}" : "."),
        });
    }

    private static GitCommit Commit(JsonNode? c)
    {
        var sha = c?["sha"]?.GetValue<string>() ?? "";
        var msg = c?["commit"]?["message"]?.GetValue<string>() ?? "";
        var title = msg.Split('\n')[0];
        var author = c?["commit"]?["author"]?["name"]?.GetValue<string>();
        DateTime? at = DateTime.TryParse(c?["commit"]?["author"]?["date"]?.GetValue<string>(), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
        return new GitCommit(sha, title.Length > 300 ? title[..300] : title, author, at);
    }

    public async Task<GitCommit?> BranchHeadAsync(string owner, string repo, string branch, CancellationToken ct = default)
    {
        var b = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/branches/{Uri.EscapeDataString(branch)}", null, ct, allow404: true);
        return b == null ? null : Commit(b["commit"]);
    }

    public async Task<List<GitCommit>> AheadAsync(string owner, string repo, string @base, string head, CancellationToken ct = default)
    {
        var c = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/compare/{Uri.EscapeDataString(@base)}...{Uri.EscapeDataString(head)}?per_page=50", null, ct);
        return (c?["commits"] as JsonArray ?? new JsonArray()).Select(Commit).Reverse().Take(50).ToList();
    }

    public async Task<List<GitRun>> RunsAsync(string owner, string repo, string workflow, string branch, int count, CancellationToken ct = default)
    {
        var r = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/actions/workflows/{Uri.EscapeDataString(workflow)}/runs?branch={Uri.EscapeDataString(branch)}&per_page={count}", null, ct);
        var list = new List<GitRun>();
        foreach (var x in r?["workflow_runs"] as JsonArray ?? new JsonArray())
        {
            if (x == null) continue;
            DateTime D(string k) => DateTime.TryParse(x[k]?.GetValue<string>(), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var d) ? d : DateTime.UtcNow;
            list.Add(new GitRun(x["id"]!.GetValue<long>(), x["head_sha"]?.GetValue<string>() ?? "", x["head_branch"]?.GetValue<string>() ?? branch,
                x["event"]?.GetValue<string>() ?? "", x["status"]?.GetValue<string>() ?? "", x["conclusion"]?.GetValue<string>(),
                D("created_at"), D("updated_at"), x["html_url"]?.GetValue<string>() ?? "", x["display_title"]?.GetValue<string>()));
        }
        return list;
    }

    public async Task<bool> WaitingApprovalAsync(string owner, string repo, long runId, CancellationToken ct = default)
    {
        var r = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/actions/runs/{runId}/pending_deployments", null, ct, allow404: true);
        return r is JsonArray a && a.Count > 0;
    }

    public async Task DispatchAsync(string owner, string repo, string workflow, string branch, IDictionary<string, string> inputs, CancellationToken ct = default) =>
        await SendAsync(owner, repo, HttpMethod.Post, $"repos/{owner}/{repo}/actions/workflows/{Uri.EscapeDataString(workflow)}/dispatches", new { @ref = branch, inputs }, ct);

    public async Task<GitCommit?> MergeAsync(string owner, string repo, string @base, string head, string message, CancellationToken ct = default)
    {
        // 201 with the merge commit; 204 when base already has everything (no body).
        var m = await SendAsync(owner, repo, HttpMethod.Post, $"repos/{owner}/{repo}/merges", new { @base, head, commit_message = message }, ct);
        return m == null ? null : Commit(m);
    }

    // ───────────────────────────── Pull requests (Manage Website → Changes) ─────────────────────────────

    private static DateTime When(JsonNode? n) =>
        DateTime.TryParse(n?.GetValue<string>(), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var d) ? d : DateTime.UtcNow;

    private static GitPull Pull(JsonNode p) => new(
        p["number"]!.GetValue<int>(), p["title"]?.GetValue<string>() ?? "", p["body"]?.GetValue<string>(),
        p["head"]?["ref"]?.GetValue<string>() ?? "", p["base"]?["ref"]?.GetValue<string>() ?? "", p["head"]?["sha"]?.GetValue<string>() ?? "",
        p["user"]?["login"]?.GetValue<string>(), p["draft"]?.GetValue<bool>() ?? false, p["state"]?.GetValue<string>() ?? "open",
        p["merged"]?.GetValue<bool>() ?? p["merged_at"] is not null, p["mergeable"]?.GetValue<bool?>(), p["mergeable_state"]?.GetValue<string>(),
        p["html_url"]?.GetValue<string>() ?? "", When(p["created_at"]), When(p["updated_at"]),
        p["changed_files"]?.GetValue<int>() ?? 0, p["additions"]?.GetValue<int>() ?? 0, p["deletions"]?.GetValue<int>() ?? 0);

    private static string PathPart(string path) => string.Join("/", path.Trim('/').Split('/').Select(Uri.EscapeDataString));

    public async Task<List<GitPull>> PullsAsync(string owner, string repo, int count, CancellationToken ct = default)
    {
        var r = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/pulls?state=open&sort=updated&direction=desc&per_page={Math.Clamp(count, 1, 50)}", null, ct);
        return (r as JsonArray ?? new JsonArray()).Where(x => x != null).Select(x => Pull(x!)).ToList();
    }

    public async Task<GitPull?> PullAsync(string owner, string repo, int number, CancellationToken ct = default)
    {
        var r = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/pulls/{number}", null, ct, allow404: true);
        return r == null ? null : Pull(r);
    }

    public async Task<List<GitPullFile>> PullFilesAsync(string owner, string repo, int number, CancellationToken ct = default)
    {
        var r = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/pulls/{number}/files?per_page=100", null, ct);
        return (r as JsonArray ?? new JsonArray()).Where(x => x != null).Select(x => new GitPullFile(
            x!["filename"]?.GetValue<string>() ?? "", x["status"]?.GetValue<string>() ?? "", x["additions"]?.GetValue<int>() ?? 0,
            x["deletions"]?.GetValue<int>() ?? 0, x["patch"]?.GetValue<string>())).ToList();
    }

    public async Task<List<GitRun>> RunsForShaAsync(string owner, string repo, string sha, CancellationToken ct = default)
    {
        var r = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/actions/runs?head_sha={Uri.EscapeDataString(sha)}&per_page=20", null, ct);
        var list = new List<GitRun>();
        foreach (var x in r?["workflow_runs"] as JsonArray ?? new JsonArray())
        {
            if (x == null) continue;
            list.Add(new GitRun(x["id"]!.GetValue<long>(), x["head_sha"]?.GetValue<string>() ?? sha, x["head_branch"]?.GetValue<string>() ?? "",
                x["event"]?.GetValue<string>() ?? "", x["status"]?.GetValue<string>() ?? "", x["conclusion"]?.GetValue<string>(),
                When(x["created_at"]), When(x["updated_at"]), x["html_url"]?.GetValue<string>() ?? "", x["display_title"]?.GetValue<string>()));
        }
        return list;
    }

    public async Task<GitFile?> FileAsync(string owner, string repo, string path, string branch, CancellationToken ct = default)
    {
        var clean = path.Trim().Trim('/');
        var r = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/contents/{PathPart(clean)}?ref={Uri.EscapeDataString(branch)}", null, ct, allow404: true);
        if (r == null) return null;
        if (r is JsonArray items)
        {
            var entries = items.Where(i => i != null).Select(i => (i!["name"]?.GetValue<string>() ?? "") + (i["type"]?.GetValue<string>() == "dir" ? "/" : ""))
                .OrderBy(n => !n.EndsWith('/')).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            return new GitFile(clean, true, null, entries, entries.Count);
        }
        var size = r["size"]?.GetValue<int>() ?? 0;
        string? text = null;
        if (r["encoding"]?.GetValue<string>() == "base64" && r["content"]?.GetValue<string>() is { Length: > 0 } b64)
        {
            var bytes = Convert.FromBase64String(b64.Replace("\n", "").Replace("\r", ""));
            text = bytes.Take(8000).Contains((byte)0) ? null : Encoding.UTF8.GetString(bytes);
        }
        return new GitFile(clean, false, text, new List<string>(), size);
    }

    public async Task<GitCommit> CommitToNewBranchAsync(string owner, string repo, string @base, string branch, string message, IReadOnlyList<GitFileChange> files, CancellationToken ct = default)
    {
        var baseRef = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/git/ref/heads/{PathPart(@base)}", null, ct);
        var baseSha = baseRef?["object"]?["sha"]?.GetValue<string>() ?? throw new GitHubException(404, $"There is no branch {@base}.");
        var baseCommit = await SendAsync(owner, repo, HttpMethod.Get, $"repos/{owner}/{repo}/git/commits/{baseSha}", null, ct);
        var baseTree = baseCommit?["tree"]?["sha"]?.GetValue<string>() ?? throw new GitHubException(502, "GitHub did not give the branch's files.");
        var entries = files.Select(f => f.Content == null
            ? (object)new Dictionary<string, object?> { ["path"] = f.Path, ["mode"] = "100644", ["type"] = "blob", ["sha"] = null }
            : new Dictionary<string, object?> { ["path"] = f.Path, ["mode"] = "100644", ["type"] = "blob", ["content"] = f.Content }).ToList();
        var tree = await SendAsync(owner, repo, HttpMethod.Post, $"repos/{owner}/{repo}/git/trees", new { base_tree = baseTree, tree = entries }, ct);
        var treeSha = tree?["sha"]?.GetValue<string>() ?? throw new GitHubException(502, "GitHub did not make the change.");
        var commit = await SendAsync(owner, repo, HttpMethod.Post, $"repos/{owner}/{repo}/git/commits", new { message, tree = treeSha, parents = new[] { baseSha } }, ct);
        var sha = commit?["sha"]?.GetValue<string>() ?? throw new GitHubException(502, "GitHub did not make the commit.");
        await SendAsync(owner, repo, HttpMethod.Post, $"repos/{owner}/{repo}/git/refs", new { @ref = "refs/heads/" + branch, sha }, ct);
        return new GitCommit(sha, message.Split('\n')[0], "NexEagle CMS", DateTime.UtcNow);
    }

    public async Task<GitPull> OpenPullAsync(string owner, string repo, string head, string @base, string title, string body, CancellationToken ct = default)
    {
        var r = await SendAsync(owner, repo, HttpMethod.Post, $"repos/{owner}/{repo}/pulls", new { title, head, @base, body }, ct);
        return Pull(r ?? throw new GitHubException(502, "GitHub did not open the pull request."));
    }

    public async Task<string> MergePullAsync(string owner, string repo, int number, string sha, string title, CancellationToken ct = default)
    {
        var r = await SendAsync(owner, repo, HttpMethod.Put, $"repos/{owner}/{repo}/pulls/{number}/merge", new { sha, merge_method = "squash", commit_title = title }, ct);
        return r?["sha"]?.GetValue<string>() ?? "";
    }

    public async Task ClosePullAsync(string owner, string repo, int number, CancellationToken ct = default) =>
        await SendAsync(owner, repo, HttpMethod.Patch, $"repos/{owner}/{repo}/pulls/{number}", new { state = "closed" }, ct);

    public async Task DeleteBranchAsync(string owner, string repo, string branch, CancellationToken ct = default)
    {
        try { await SendAsync(owner, repo, HttpMethod.Delete, $"repos/{owner}/{repo}/git/refs/heads/{PathPart(branch)}", null, ct, allow404: true); }
        catch (GitHubException ex) when (ex.Status == 422) { /* already gone */ }
    }
}

/// <summary>Reads a site's home page, sitemap.xml, robots.txt and a few pages after a deploy.</summary>
public class HttpSiteChecker : ISiteChecker
{
    private readonly HttpClient _http;

    public HttpSiteChecker(HttpClient http)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(25);
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd("NexEagle-CMS-DeployCheck/1.0");
    }

    public async Task<(bool Ok, string Note)> CheckAsync(string baseUrl, IEnumerable<string> paths, CancellationToken ct = default)
    {
        var root = baseUrl.TrimEnd('/');
        var wrong = new List<string>();
        foreach (var p in new[] { "/", "/sitemap.xml", "/robots.txt" }.Concat(paths).Distinct())
        {
            try
            {
                using var res = await _http.GetAsync(root + p, HttpCompletionOption.ResponseHeadersRead, ct);
                if ((int)res.StatusCode >= 400) { wrong.Add($"{p} answered {(int)res.StatusCode}"); continue; }
                if (p == "/")
                {
                    var html = await res.Content.ReadAsStringAsync(ct);
                    if (!html.Contains("<title", StringComparison.OrdinalIgnoreCase)) wrong.Add("the home page has no title");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                wrong.Add($"{p} did not answer");
            }
        }
        return wrong.Count == 0 ? (true, "Home page, sitemap, robots.txt and the check pages answer.") : (false, string.Join("; ", wrong) + ".");
    }
}
