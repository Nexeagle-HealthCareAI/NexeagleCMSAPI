#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.GitHub;
using CMSAPI.Data.Website;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Manage Website → Deploys (script 63): following GitHub Actions runs, the check after each deploy, the automatic
// rollback of Prod, Promote's checks, Rollback, Today and Claude's tools; and the GitHub App's own JWT.
public class SiteDeployTests
{
    private DateTime _now = new(2027, 1, 5, 6, 0, 0, DateTimeKind.Utc);

    private sealed class FakeGitHub : IGitHubApp
    {
        public bool IsConfigured { get; set; } = true;
        public Dictionary<string, GitCommit> Heads { get; } = new();
        public List<GitCommit> Ahead { get; set; } = new();
        public Dictionary<string, List<GitRun>> Runs { get; } = new() { ["dev"] = new(), ["main"] = new() };
        public List<(string Branch, string Tag)> Dispatched { get; } = new();
        public List<(string Base, string Head)> Merged { get; } = new();
        public Task<GitCommit?> BranchHeadAsync(string o, string r, string b, CancellationToken ct = default) => Task.FromResult(Heads.TryGetValue(b, out var c) ? c : null);
        public Task<List<GitCommit>> AheadAsync(string o, string r, string @base, string head, CancellationToken ct = default) => Task.FromResult(Ahead);
        public Task<List<GitRun>> RunsAsync(string o, string r, string w, string b, int n, CancellationToken ct = default) => Task.FromResult(Runs[b].ToList());
        public Task<bool> WaitingApprovalAsync(string o, string r, long id, CancellationToken ct = default) => Task.FromResult(false);
        public Task DispatchAsync(string o, string r, string w, string b, IDictionary<string, string> inputs, CancellationToken ct = default)
        {
            Dispatched.Add((b, inputs.TryGetValue("image_tag", out var t) ? t : ""));
            return Task.CompletedTask;
        }
        public Task<GitCommit?> MergeAsync(string o, string r, string @base, string head, string message, CancellationToken ct = default)
        {
            Merged.Add((@base, head));
            return Task.FromResult<GitCommit?>(new GitCommit("ffff0001aaaa", "Merge dev", "CMS", DateTime.UtcNow));
        }
    }

    private sealed class FakeChecker : ISiteChecker
    {
        public Queue<bool> Answers { get; } = new();
        public List<string> Checked { get; } = new();
        public Task<(bool Ok, string Note)> CheckAsync(string baseUrl, IEnumerable<string> paths, CancellationToken ct = default)
        {
            Checked.Add(baseUrl);
            var ok = Answers.Count == 0 || Answers.Dequeue();
            return Task.FromResult(ok ? (true, "All answer.") : (false, "/ answered 502."));
        }
    }

    private (CmsDbContext Db, FakeGitHub Gh, FakeChecker Check, DeployService Svc) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.SiteRepos.Add(new SiteRepo { Site = "nexeagle", Owner = "Nexeagle-HealthCareAI", Repo = "NexEagleWebsite", DevUrl = "https://nexeagle-dev.nexeagle.com", ProdUrl = "https://nexeagle.com", CheckPaths = "/1000-doctors" });
        db.SaveChanges();
        var gh = new FakeGitHub();
        var check = new FakeChecker();
        return (db, gh, check, new DeployService(db, gh, check, null, () => _now));
    }

    private static readonly DeployActor Manager = new() { Name = "Md Tasquil Noori", CanDeploy = true };

    private GitRun Run(long id, string sha, string branch, string ev, string status, string? conclusion, int minutesAgo) =>
        new(id, sha, branch, ev, status, conclusion, _now.AddMinutes(-minutesAgo), _now.AddMinutes(-minutesAgo + 4), $"https://github.com/x/y/actions/runs/{id}", "Commit " + sha[..4]);

    [Fact]
    public void Doctor_Dekhos_missing_check_page_is_put_right_once_and_a_teams_own_list_is_left_alone()
    {
        var dd = new SiteRepo { Site = "doctordekho", CheckPaths = "/specialties,/llms.txt" };
        Assert.True(DeployService.FixCheckPaths(dd));
        Assert.Equal("/specialties/urology/purnea-bihar,/about,/llms.txt", dd.CheckPaths);
        Assert.False(DeployService.FixCheckPaths(dd));
        var own = new SiteRepo { Site = "doctordekho", CheckPaths = "/about" };
        Assert.False(DeployService.FixCheckPaths(own));
        Assert.Equal("/about", own.CheckPaths);
        Assert.False(DeployService.FixCheckPaths(new SiteRepo { Site = "nexeagle", CheckPaths = "/specialties,/llms.txt" }));
    }

    [Fact]
    public void Tags_and_statuses()
    {
        Assert.Equal("dev-abc1234", DeployService.TagFor("dev", "ABC1234DEF"));
        Assert.Equal("abc1234", DeployService.TagFor("prod", "abc1234def"));
        Assert.True(DeployService.TagFits("dev", "dev-abc1234"));
        Assert.False(DeployService.TagFits("prod", "dev-abc1234"));
        Assert.False(DeployService.TagFits("prod", "abc1234; rm -rf /"));
        Assert.Equal("success", DeployService.Status("completed", "success"));
        Assert.Equal("failed", DeployService.Status("completed", "failure"));
        Assert.Equal("running", DeployService.Status("in_progress", null));
        Assert.Equal("waiting", DeployService.Status("waiting", null));
    }

    [Fact]
    public void The_app_signs_its_own_jwt()
    {
        using var rsa = RSA.Create(2048);
        var jwt = GitHubAppClient.AppJwt("123456", rsa, new DateTimeOffset(_now));
        var parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);
        static byte[] B(string s) { s = s.Replace('-', '+').Replace('_', '/'); return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=')); }
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), B(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var payload = JsonDocument.Parse(B(parts[1])).RootElement;
        Assert.Equal("123456", payload.GetProperty("iss").GetString());
        Assert.True(payload.GetProperty("exp").GetInt64() - payload.GetProperty("iat").GetInt64() <= 600);
    }

    [Fact]
    public async Task Sync_follows_runs_and_checks_the_live_deploy()
    {
        var (db, gh, check, svc) = World();
        gh.Runs["dev"].Add(Run(11, "aaaa111bbbb", "dev", "push", "completed", "success", 60));
        gh.Runs["dev"].Add(Run(12, "cccc222dddd", "dev", "push", "in_progress", null, 3));
        gh.Runs["main"].Add(Run(21, "eeee333ffff", "main", "push", "completed", "success", 120));
        gh.Runs["main"].Add(Run(22, "9999888aaaa", "main", "pull_request", "completed", "success", 1));   // not a deploy
        await svc.SyncAsync();
        var rows = await db.SiteDeploys.ToListAsync();
        Assert.Equal(3, rows.Count);
        Assert.Equal("dev-cccc222", rows.Single(r => r.RunId == 12).ImageTag);
        Assert.Equal("running", rows.Single(r => r.RunId == 12).Status);
        Assert.Equal("eeee333", rows.Single(r => r.RunId == 21).ImageTag);
        // Dev is deploying, so only Prod's live deploy is checked.
        Assert.Equal(new[] { "https://nexeagle.com" }, check.Checked);
        Assert.Equal("ok", rows.Single(r => r.RunId == 21).CheckStatus);
        Assert.Null(rows.Single(r => r.RunId == 11).CheckStatus);

        var o = (await svc.OverviewAsync("nexeagle")).Data!;
        Assert.Equal("dev-aaaa111", o.Dev.Live!.ImageTag);
        Assert.Equal("dev-cccc222", o.Dev.Running!.ImageTag);
        Assert.Equal("eeee333", o.Prod.Live!.ImageTag);
    }

    [Fact]
    public async Task Prod_that_fails_its_check_twice_rolls_back_by_itself_once()
    {
        var (db, gh, check, svc) = World();
        gh.Runs["main"].Add(Run(31, "1111aaa0000", "main", "push", "completed", "success", 300));
        await svc.SyncAsync();                                         // good deploy, checked ok
        _now = _now.AddMinutes(10);
        gh.Runs["main"].Add(Run(32, "2222bbb0000", "main", "push", "completed", "success", 2));
        check.Answers.Enqueue(false);
        await svc.SyncAsync();
        var bad = await db.SiteDeploys.SingleAsync(r => r.RunId == 32);
        Assert.Equal("retry", bad.CheckStatus);
        Assert.Empty(gh.Dispatched);                                   // one failure is tried again first

        _now = _now.AddMinutes(2);
        check.Answers.Enqueue(false);
        await svc.SyncAsync();
        bad = await db.SiteDeploys.SingleAsync(r => r.RunId == 32);
        Assert.Equal("failed", bad.CheckStatus);
        Assert.Equal(new[] { ("main", "1111aaa") }, gh.Dispatched);
        var auto = await db.SiteDeploys.SingleAsync(r => r.Kind == "auto-rollback");
        Assert.Equal("1111aaa", auto.ImageTag);
        Assert.Equal("CMS (automatic)", auto.ByName);
        Assert.Contains(await svc.TasksAsync("nexeagle"), t => t.Title.Contains("rolled back by itself") && t.Priority == 1);

        // The rollback runs and also fails its checks: it is not rolled back again.
        _now = _now.AddMinutes(3);
        gh.Runs["main"].Add(Run(33, "2222bbb0000", "main", "workflow_dispatch", "completed", "success", 1));
        check.Answers.Enqueue(false);
        check.Answers.Enqueue(false);
        await svc.SyncAsync();
        _now = _now.AddMinutes(2);
        await svc.SyncAsync();
        auto = await db.SiteDeploys.SingleAsync(r => r.Kind == "auto-rollback");
        Assert.Equal(33, auto.RunId);
        Assert.Equal("1111aaa", auto.ImageTag);                         // kept from the CMS, not the branch head
        Assert.Equal("failed", auto.CheckStatus);
        Assert.Single(gh.Dispatched);
        Assert.Contains("A person needs to look", auto.Note);
    }

    [Fact]
    public async Task A_rollback_that_runs_twice_is_not_read_as_a_redeploy_of_the_newest_commit_and_does_not_go_round()
    {
        var (db, gh, check, svc) = World();
        gh.Runs["main"].Add(Run(31, "1111aaa0000", "main", "push", "completed", "success", 300));
        await svc.SyncAsync();
        _now = _now.AddMinutes(10);
        gh.Runs["main"].Add(Run(32, "2222bbb0000", "main", "push", "completed", "success", 2));
        check.Answers.Enqueue(false);
        await svc.SyncAsync();
        _now = _now.AddMinutes(2);
        check.Answers.Enqueue(false);
        await svc.SyncAsync();                                         // rolls back to 1111aaa
        Assert.Single(gh.Dispatched);

        // GitHub shows two dispatch runs on main (the rollback asked twice); the newest commit is still 2222bbb.
        _now = _now.AddMinutes(1);
        gh.Runs["main"].Add(Run(33, "2222bbb0000", "main", "workflow_dispatch", "completed", "cancelled", 1));
        gh.Runs["main"].Add(Run(34, "2222bbb0000", "main", "workflow_dispatch", "completed", "success", 0));
        check.Answers.Enqueue(false);
        check.Answers.Enqueue(false);
        await svc.SyncAsync();
        _now = _now.AddMinutes(2);
        await svc.SyncAsync();

        var second = await db.SiteDeploys.SingleAsync(r => r.RunId == 34);
        Assert.Equal("auto-rollback", second.Kind);
        Assert.Equal("1111aaa", second.ImageTag);                       // the earlier image, not 2222bbb
        Assert.DoesNotContain(await db.SiteDeploys.ToListAsync(), r => r.Kind == "redeploy");
        Assert.Single(gh.Dispatched);                                   // no second automatic rollback
    }

    [Fact]
    public void A_rollback_twin_is_only_a_rollback_started_just_before()
    {
        var at = _now;
        var rows = new List<SiteDeploy>
        {
            new() { Env = "prod", Kind = "auto-rollback", RunId = 1, ImageTag = "1111aaa", StartedAt = at.AddMinutes(-2) },
            new() { Env = "prod", Kind = "redeploy", RunId = 2, ImageTag = "2222bbb", StartedAt = at.AddMinutes(-1) },
            new() { Env = "dev", Kind = "rollback", RunId = 3, ImageTag = "dev-3333ccc", StartedAt = at.AddMinutes(-1) },
        };
        Assert.Equal("1111aaa", DeployService.RollbackTwin(rows, "prod", at)?.ImageTag);
        Assert.Null(DeployService.RollbackTwin(rows, "prod", at.AddMinutes(10)));
        Assert.Equal("dev-3333ccc", DeployService.RollbackTwin(rows, "dev", at)?.ImageTag);
    }

    [Fact]
    public async Task Redeploy_is_matched_to_its_run()
    {
        var (db, gh, check, svc) = World();
        gh.Heads["dev"] = new GitCommit("abcdef1234", "Drive page", "T", _now);
        var r = await svc.RedeployAsync(Manager, "nexeagle", "dev");
        Assert.True(r.Ok, r.Message);
        Assert.Equal(new[] { ("dev", "") }, gh.Dispatched);
        Assert.False((await svc.RedeployAsync(Manager, "nexeagle", "dev")).Ok);      // one at a time
        Assert.False((await svc.RedeployAsync(new DeployActor { Name = "Viewer" }, "nexeagle", "prod")).Ok);
        gh.Runs["dev"].Add(Run(41, "abcdef1234", "dev", "workflow_dispatch", "queued", null, 0));
        await svc.SyncAsync();
        var row = await db.SiteDeploys.SingleAsync();
        Assert.Equal("redeploy", row.Kind);
        Assert.Equal(41, row.RunId);
        Assert.Equal("queued", row.Status);
        Assert.Equal("Md Tasquil Noori", row.ByName);
    }

    [Fact]
    public async Task Promote_needs_dev_live_on_the_newest_commit_and_checked()
    {
        var (db, gh, check, svc) = World();
        gh.Heads["dev"] = new GitCommit("dddd4440000", "Drive page", "T", _now);
        gh.Ahead = new() { new GitCommit("dddd4440000", "Drive page", "T", _now) };
        Assert.Contains("not running the newest", (await svc.PromoteAsync(Manager, "nexeagle")).Message);
        gh.Runs["dev"].Add(Run(51, "dddd4440000", "dev", "push", "completed", "success", 5));
        check.Answers.Enqueue(false);
        await svc.SyncAsync();
        Assert.Contains("not been checked", (await svc.PromoteAsync(Manager, "nexeagle")).Message);   // first failure: retry
        _now = _now.AddMinutes(2);
        check.Answers.Enqueue(true);
        await svc.SyncAsync();
        var p = await svc.PromoteAsync(Manager with { }, "nexeagle");
        Assert.True(p.Ok, p.Message);
        Assert.Equal(new[] { ("main", "dev") }, gh.Merged);
        var row = await db.SiteDeploys.SingleAsync(r => r.Kind == "promote");
        Assert.Equal("ffff000", row.ImageTag);
        // The push the merge makes is matched to the promote.
        gh.Runs["main"].Add(Run(52, "ffff0001aaaa", "main", "push", "in_progress", null, 0));
        await svc.SyncAsync();
        Assert.Equal(52, (await db.SiteDeploys.SingleAsync(r => r.Kind == "promote")).RunId);
        Assert.Equal(2, await db.SiteDeploys.CountAsync());
        gh.Ahead = new();
        Assert.False((await svc.PromoteAsync(Manager, "nexeagle")).Ok);
    }

    [Fact]
    public async Task Rollback_goes_to_the_deploy_before_or_a_tag()
    {
        var (db, gh, check, svc) = World();
        Assert.Contains("no earlier good", (await svc.RollbackAsync(Manager, "nexeagle", "prod", null)).Message);
        gh.Runs["main"].Add(Run(61, "aaaa000", "main", "push", "completed", "success", 300));
        gh.Runs["main"].Add(Run(62, "bbbb000", "main", "push", "completed", "success", 100));
        await svc.SyncAsync();
        Assert.Equal("aaaa000", (await svc.OverviewAsync("nexeagle")).Data!.Prod.RollbackTo!.ImageTag);
        Assert.False((await svc.RollbackAsync(Manager, "nexeagle", "prod", "dev-aaaa000")).Ok);        // wrong shape for Prod
        Assert.False((await svc.RollbackAsync(Manager, "nexeagle", "prod", "bbbb000")).Ok);           // already live
        var r = await svc.RollbackAsync(Manager, "nexeagle", "prod", null);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(new[] { ("main", "aaaa000") }, gh.Dispatched);
        Assert.Equal("rollback", r.Data!.Kind);
    }

    [Fact]
    public async Task Without_github_nothing_is_sent()
    {
        var (db, gh, check, svc) = World();
        gh.IsConfigured = false;
        var o = (await svc.OverviewAsync("nexeagle")).Data!;
        Assert.False(o.GitHubReady);
        Assert.Contains("not connected", o.Problem);
        Assert.Equal(503, (await svc.RedeployAsync(Manager, "nexeagle", "dev")).Status);
        Assert.Equal(0, await svc.SyncAsync());
    }

    [Fact]
    public async Task Claude_sees_and_deploys_with_the_right_permissions()
    {
        var (db, gh, check, svc) = World();
        var tools = new DeployTools(svc);
        var viewer = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Viewer", Permissions = new HashSet<string> { "website.view" } };
        var manager = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Md Tasquil Noori", Permissions = new HashSet<string> { "website.view", "website.deploy" } };
        Assert.Equal(new[] { "site_deploys" }, tools.List(viewer).Select(t => t.Name));
        Assert.Contains("site_promote", tools.List(manager).Select(t => t.Name));
        JsonElement A(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement;
        var seen = await tools.CallAsync(viewer, "site_deploys", A(new { site = "nexeagle" }));
        Assert.Contains("Prod (https://nexeagle.com", seen.Text);
        Assert.True((await tools.CallAsync(viewer, "site_redeploy", A(new { site = "nexeagle", env = "dev" }))).IsError);
        gh.Heads["dev"] = new GitCommit("abcdef1234", "x", "T", _now);
        var ok = await tools.CallAsync(manager, "site_redeploy", A(new { site = "nexeagle", env = "dev" }));
        Assert.False(ok.IsError, ok.Text);
        Assert.Equal("Md Tasquil Noori (via Claude)", (await db.SiteDeploys.SingleAsync()).ByName);
    }
}
