#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Website;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Manage Website → Changes (script 64): the build state of a pull request, when it may be merged, which files the CMS may
// write, the content check on added text, opening, merging and closing, keeping the record in step with GitHub, Today
// and Claude's tools.
public class SitePullTests
{
    private DateTime _now = new(2027, 1, 5, 6, 0, 0, DateTimeKind.Utc);   // 11:30 IST

    private sealed class FakePulls : IGitHubPulls
    {
        public bool IsConfigured { get; set; } = true;
        public Dictionary<int, GitPull> Pulls { get; } = new();
        public Dictionary<string, List<GitRun>> Runs { get; } = new();
        public Dictionary<string, string> Files { get; } = new();   // path → text on dev
        public List<(string Base, string Branch, List<GitFileChange> Files)> Commits { get; } = new();
        public List<int> Merged { get; } = new();
        public List<int> Closed { get; } = new();
        public List<string> Deleted { get; } = new();
        private int _next = 40;

        public Task<List<GitPull>> PullsAsync(string o, string r, int n, CancellationToken ct = default) =>
            Task.FromResult(Pulls.Values.Where(p => p.State == "open").ToList());
        public Task<GitPull?> PullAsync(string o, string r, int n, CancellationToken ct = default) => Task.FromResult(Pulls.TryGetValue(n, out var p) ? p : null);
        public Task<List<GitPullFile>> PullFilesAsync(string o, string r, int n, CancellationToken ct = default) =>
            Task.FromResult(new List<GitPullFile> { new("app/page.tsx", "modified", 3, 1, "@@ -1 +1 @@\n-old\n+new") });
        public Task<List<GitRun>> RunsForShaAsync(string o, string r, string sha, CancellationToken ct = default) =>
            Task.FromResult(Runs.TryGetValue(sha, out var l) ? l : new List<GitRun>());
        public Task<GitFile?> FileAsync(string o, string r, string path, string branch, CancellationToken ct = default) =>
            Task.FromResult(Files.TryGetValue(path, out var t) ? new GitFile(path, false, t, new List<string>(), t.Length) : path == "app" ? new GitFile("app", true, null, new List<string> { "about/", "page.tsx" }, 2) : null);
        public Task<GitCommit> CommitToNewBranchAsync(string o, string r, string @base, string branch, string message, IReadOnlyList<GitFileChange> files, CancellationToken ct = default)
        {
            Commits.Add((@base, branch, files.ToList()));
            return Task.FromResult(new GitCommit("c0ffee1234567", message.Split('\n')[0], "NexEagle CMS", DateTime.UtcNow));
        }
        public Task<GitPull> OpenPullAsync(string o, string r, string head, string @base, string title, string body, CancellationToken ct = default)
        {
            var p = Pull(_next++, title, head, @base, "c0ffee1234567") with { Body = body };
            Pulls[p.Number] = p;
            return Task.FromResult(p);
        }
        public Task<string> MergePullAsync(string o, string r, int n, string sha, string title, CancellationToken ct = default)
        {
            Merged.Add(n);
            Pulls[n] = Pulls[n] with { State = "closed", Merged = true };
            return Task.FromResult("deadbeef00000000");
        }
        public Task ClosePullAsync(string o, string r, int n, CancellationToken ct = default)
        {
            Closed.Add(n);
            Pulls[n] = Pulls[n] with { State = "closed" };
            return Task.CompletedTask;
        }
        public Task DeleteBranchAsync(string o, string r, string branch, CancellationToken ct = default)
        {
            Deleted.Add(branch);
            return Task.CompletedTask;
        }
    }

    private static GitPull Pull(int n, string title, string head, string @base = "dev", string sha = "abc1234def", bool? mergeable = true, bool draft = false) =>
        new(n, title, null, head, @base, sha, "someone", draft, "open", false, mergeable, mergeable == false ? "dirty" : "clean",
            $"https://github.com/x/y/pull/{n}", new DateTime(2027, 1, 4), new DateTime(2027, 1, 5), 1, 3, 1);

    private static GitRun Run(long id, string ev, string status, string? conclusion, int minutes = 0) =>
        new(id, "abc1234def", "x", ev, status, conclusion, new DateTime(2027, 1, 5).AddMinutes(minutes), new DateTime(2027, 1, 5).AddMinutes(minutes + 3), $"https://github.com/x/y/actions/runs/{id}", null);

    private (CmsDbContext Db, FakePulls Gh, PullService Svc) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.SiteRepos.Add(new SiteRepo { Site = "nexeagle", Owner = "Nexeagle-HealthCareAI", Repo = "NexEagleWebsite", DevUrl = "https://nexeagle-dev.nexeagle.com", ProdUrl = "https://nexeagle.com" });
        db.SaveChanges();
        var gh = new FakePulls();
        return (db, gh, new PullService(db, gh, null, () => _now));
    }

    private static readonly DeployActor Manager = new() { Name = "Md Tasquil Noori", CanDeploy = true };
    private static readonly DeployActor Viewer = new() { Name = "Viewer", CanDeploy = false };
    private static readonly ContentGuardrails.Consent[] NoConsents = Array.Empty<ContentGuardrails.Consent>();
    private static readonly DateOnly Today = new(2027, 1, 5);

    [Fact]
    public void Build_state_comes_from_the_pull_request_run()
    {
        Assert.Equal("none", PullService.Checks(new List<GitRun>()).State);
        Assert.Equal("passed", PullService.Checks(new[] { Run(1, "pull_request", "completed", "success"), Run(2, "push", "completed", "failure") }).State);
        Assert.Equal("failed", PullService.Checks(new[] { Run(1, "pull_request", "completed", "failure") }).State);
        Assert.Equal("running", PullService.Checks(new[] { Run(1, "pull_request", "in_progress", null), Run(2, "pull_request", "completed", "success") }).State);
        Assert.Equal("passed", PullService.Checks(new[] { Run(1, "pull_request", "completed", "skipped") }).State);
        // Without a pull_request run, whatever ran on the commit counts.
        Assert.Equal("failed", PullService.Checks(new[] { Run(3, "push", "completed", "cancelled") }).State);
    }

    [Fact]
    public void Merge_needs_dev_a_passed_build_and_no_conflict()
    {
        Assert.Null(PullService.MergeBlocker(Pull(1, "t", "cms/a"), "passed", "dev"));
        Assert.Contains("Promote", PullService.MergeBlocker(Pull(1, "t", "dev", "main"), "passed", "dev"));
        Assert.Contains("draft", PullService.MergeBlocker(Pull(1, "t", "cms/a", draft: true), "passed", "dev"));
        Assert.Contains("conflicts", PullService.MergeBlocker(Pull(1, "t", "cms/a", mergeable: false), "passed", "dev"));
        Assert.Contains("still working out", PullService.MergeBlocker(Pull(1, "t", "cms/a", mergeable: null), "passed", "dev"));
        Assert.Contains("failed", PullService.MergeBlocker(Pull(1, "t", "cms/a"), "failed", "dev"));
        Assert.Contains("still running", PullService.MergeBlocker(Pull(1, "t", "cms/a"), "running", "dev"));
        Assert.Contains("No build", PullService.MergeBlocker(Pull(1, "t", "cms/a"), "none", "dev"));
        Assert.Contains("already merged", PullService.MergeBlocker(Pull(1, "t", "cms/a") with { State = "closed", Merged = true }, "passed", "dev"));
    }

    [Theory]
    [InlineData("app/about/page.tsx", true)]
    [InlineData("public/llms.txt", true)]
    [InlineData("next.config.mjs", true)]
    [InlineData(".github/workflows/deploy.yml", false)]
    [InlineData(".env.production", false)]
    [InlineData("config/.env", false)]
    [InlineData("package.json", false)]
    [InlineData("package-lock.json", false)]
    [InlineData("Dockerfile", false)]
    [InlineData("docker-compose.prod.yml", false)]
    [InlineData("certs/site.pem", false)]
    [InlineData("../other/file.ts", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("app//page.tsx", false)]
    public void Which_files_the_CMS_may_write(string path, bool ok) => Assert.Equal(ok, PullService.PathProblem(path) == null);

    [Fact]
    public void Content_check_catches_NMC_words_and_wrong_prices_but_not_code()
    {
        Assert.Contains(PullService.ContentProblems("a", "<h1>The best urologists in Purnia</h1>", NoConsents, Today), p => p.Contains("best urologists"));
        Assert.Contains(PullService.ContentProblems("a", "Guaranteed results", NoConsents, Today), p => p.Contains("Guaranteed"));
        Assert.Contains(PullService.ContentProblems("a", "We cure stones", NoConsents, Today), p => p.Contains("cure"));
        Assert.Contains(PullService.ContentProblems("a", "1HMS is free for the first year", NoConsents, Today), p => p.Contains("not free"));
        Assert.Contains(PullService.ContentProblems("a", "1HMS costs ₹18,000 a year", NoConsents, Today), p => p.Contains("₹12,000"));
        Assert.Contains(PullService.ContentProblems("a", "Doctor Dekho for ₹499 per month", NoConsents, Today), p => p.Contains("free for life"));
        // Code and right prices pass.
        Assert.Empty(PullService.ContentProblems("a", "style={{ top: 0, width: '100%' }} secure procured", NoConsents, Today));
        Assert.Empty(PullService.ContentProblems("a", "1HMS: up to ₹12,000 a year. Doctor Dekho is free for life.", NoConsents, Today));
        // A partner named without consent.
        var consents = new[] { new ContentGuardrails.Consent("Glisan Akbari Hospital", new[] { "Glisan Akbari" }, "asked", "name", null) };
        Assert.Contains(PullService.ContentProblems("a", "Trusted by Glisan Akbari", consents, Today), p => p.Contains("consent"));
    }

    [Fact]
    public void Only_added_lines_are_checked()
    {
        var added = PullService.AddedLines("<p>Best doctors</p>\n<p>Old</p>", "<p>Best doctors</p>\n<p>New line</p>");
        Assert.Equal("<p>New line</p>", added);
        Assert.Equal("a\nb", PullService.AddedLines(null, "a\n\nb"));
    }

    [Fact]
    public void Branch_names()
    {
        Assert.Equal("cms/add-faq-to-1hms-page-20270105-1130", PullService.BranchFor("Add FAQ to 1HMS page!", _now));
        Assert.StartsWith("cms/change-", PullService.BranchFor("!!!", _now));
    }

    private static PullCreateInput Input(params PullFileInput[] files) => new() { Title = "Add FAQ to the 1HMS page", Description = "Questions from Search Console.", Files = files.ToList() };

    [Fact]
    public async Task Opening_makes_one_commit_into_dev_and_records_who()
    {
        var (db, gh, svc) = World();
        gh.Files["app/solutions/1hms/page.tsx"] = "export default function P() { return <h1>1HMS</h1>; }";
        gh.Files["public/old.txt"] = "old";
        var r = await svc.CreateAsync(Manager with { ViaClaude = true }, "nexeagle", Input(
            new PullFileInput { Path = "app/solutions/1hms/page.tsx", Content = "export default function P() { return <><h1>1HMS</h1><p>Up to ₹12,000 a year.</p></>; }" },
            new PullFileInput { Path = "public/old.txt", Delete = true },
            new PullFileInput { Path = "app/faq.ts", Content = "export const faq = [];" }));
        Assert.True(r.Ok, r.Message);
        var c = Assert.Single(gh.Commits);
        Assert.Equal("dev", c.Base);
        Assert.StartsWith("cms/add-faq-to-the-1hms-page-", c.Branch);
        Assert.Equal(3, c.Files.Count);
        Assert.Null(c.Files.Single(f => f.Path == "public/old.txt").Content);
        var row = await db.SitePulls.SingleAsync();
        Assert.Equal("Md Tasquil Noori (via Claude)", row.OpenedBy);
        Assert.Equal("open", row.State);
        Assert.Contains("Opened from the NexEagle CMS by Md Tasquil Noori (via Claude)", gh.Pulls[row.Number].Body);
    }

    [Fact]
    public async Task Opening_is_refused_for_bad_files_content_limits_and_roles()
    {
        var (db, gh, svc) = World();
        Assert.Equal(403, (await svc.CreateAsync(Viewer, "nexeagle", Input(new PullFileInput { Path = "a.ts", Content = "x" }))).Status);
        var bad = await svc.CreateAsync(Manager, "nexeagle", Input(new PullFileInput { Path = ".github/workflows/deploy.yml", Content = "x" }));
        Assert.Equal(400, bad.Status);
        Assert.Contains(".github/", bad.Message);
        var nmc = await svc.CreateAsync(Manager, "nexeagle", Input(new PullFileInput { Path = "app/page.tsx", Content = "<h1>No. 1 hospital software</h1>" }));
        Assert.Equal(422, nmc.Status);
        // Text already on dev is not judged again: only what the change adds.
        gh.Files["app/page.tsx"] = "<h1>Best doctors</h1>";
        Assert.True((await svc.CreateAsync(Manager, "nexeagle", Input(new PullFileInput { Path = "app/page.tsx", Content = "<h1>Best doctors</h1>\n<p>Book in two minutes.</p>" }))).Ok);
        // Unchanged files are left out; all unchanged means nothing to open.
        gh.Files["app/same.tsx"] = "same";
        Assert.Contains("Nothing to change", (await svc.CreateAsync(Manager, "nexeagle", Input(new PullFileInput { Path = "app/same.tsx", Content = "same" }))).Message);
        // At most DailyLimit a day.
        for (var i = 0; i < PullService.DailyLimit; i++)
            db.SitePulls.Add(new SitePull { PullId = Guid.NewGuid(), Site = "nexeagle", Number = 100 + i, Branch = "cms/x" + i, Title = "x", State = "open", OpenedBy = "A", CreatedAt = _now.AddMinutes(-i), UpdatedAt = _now });
        await db.SaveChangesAsync();
        Assert.Equal(429, (await svc.CreateAsync(Manager, "nexeagle", Input(new PullFileInput { Path = "app/n.tsx", Content = "n" }))).Status);
    }

    [Fact]
    public async Task Merging_needs_a_passed_build_then_deletes_the_cms_branch()
    {
        var (db, gh, svc) = World();
        gh.Pulls[7] = Pull(7, "Fix title", "cms/fix-title");
        gh.Runs["abc1234def"] = new List<GitRun> { Run(1, "pull_request", "completed", "failure") };
        var no = await svc.MergeAsync(Manager, "nexeagle", 7);
        Assert.Equal(409, no.Status);
        Assert.Empty(gh.Merged);

        gh.Runs["abc1234def"] = new List<GitRun> { Run(1, "pull_request", "completed", "success") };
        var yes = await svc.MergeAsync(Manager, "nexeagle", 7);
        Assert.True(yes.Ok, yes.Message);
        Assert.Equal(new[] { 7 }, gh.Merged);
        Assert.Equal(new[] { "cms/fix-title" }, gh.Deleted);
        var row = await db.SitePulls.SingleAsync();
        Assert.Equal("merged", row.State);
        Assert.Equal("Md Tasquil Noori", row.MergedBy);
        Assert.Null(row.OpenedBy);   // opened in GitHub, merged from the CMS

        // Someone's own branch stays.
        gh.Pulls[8] = Pull(8, "Dev work", "feature/x");
        Assert.True((await svc.MergeAsync(Manager, "nexeagle", 8)).Ok);
        Assert.DoesNotContain("feature/x", gh.Deleted);
        Assert.Equal(403, (await svc.MergeAsync(Viewer, "nexeagle", 8)).Status);
    }

    [Fact]
    public async Task Closing_and_keeping_the_record_in_step_with_GitHub()
    {
        var (db, gh, svc) = World();
        var opened = await svc.CreateAsync(Manager, "nexeagle", Input(new PullFileInput { Path = "app/a.tsx", Content = "a" }));
        var n = opened.Data!.Number;
        var closed = await svc.CloseAsync(Manager, "nexeagle", n);
        Assert.True(closed.Ok);
        Assert.Contains(gh.Deleted, b => b.StartsWith("cms/"));
        Assert.Equal(409, (await svc.CloseAsync(Manager, "nexeagle", n)).Status);

        // One merged in GitHub itself shows as merged on the next look.
        var second = await svc.CreateAsync(Manager, "nexeagle", Input(new PullFileInput { Path = "app/b.tsx", Content = "b" }));
        gh.Pulls[second.Data!.Number] = gh.Pulls[second.Data.Number] with { State = "closed", Merged = true };
        var list = await svc.ListAsync("nexeagle");
        Assert.True(list.Ok);
        Assert.Empty(list.Data!.Open);
        Assert.Equal(2, list.Data.OpenedToday);
        Assert.Contains(list.Data.Recent, d => d.Number == second.Data.Number && d.State == "merged" && d.FinishedBy == "GitHub");
    }

    [Fact]
    public async Task List_shows_builds_and_blockers_and_Today_flags_broken_ones()
    {
        var (db, gh, svc) = World();
        gh.Pulls[3] = Pull(3, "Ready", "cms/ready", sha: "aaa");
        gh.Pulls[4] = Pull(4, "Broken", "cms/broken", sha: "bbb");
        gh.Runs["aaa"] = new List<GitRun> { Run(1, "pull_request", "completed", "success") };
        gh.Runs["bbb"] = new List<GitRun> { Run(2, "pull_request", "completed", "failure") };
        db.SitePulls.Add(new SitePull { PullId = Guid.NewGuid(), Site = "nexeagle", Number = 4, Branch = "cms/broken", Title = "Broken", State = "open", OpenedBy = "A (via Claude)", CreatedAt = _now, UpdatedAt = _now });
        await db.SaveChangesAsync();
        var list = (await svc.ListAsync("nexeagle")).Data!;
        Assert.Null(list.Open.Single(p => p.Number == 3).Blocker);
        Assert.Equal("failed", list.Open.Single(p => p.Number == 4).Checks);
        Assert.Equal("A (via Claude)", list.Open.Single(p => p.Number == 4).OpenedBy);
        var tasks = await svc.TasksAsync("nexeagle");
        var t = Assert.Single(tasks);
        Assert.Contains("#4", t.Title);

        gh.IsConfigured = false;
        Assert.NotNull((await svc.ListAsync("nexeagle")).Data!.Problem);
        Assert.Equal(503, (await svc.MergeAsync(Manager, "nexeagle", 3)).Status);
    }

    [Fact]
    public async Task Claude_tools_follow_the_role()
    {
        var (db, gh, svc) = World();
        var tools = new PullTools(svc);
        var viewer = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Viewer", Permissions = new HashSet<string> { "website.view" } };
        var manager = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Md Tasquil Noori", Permissions = new HashSet<string> { "website.view", "website.deploy" } };
        Assert.Equal(new[] { "site_prs", "site_pr", "site_file" }, tools.List(viewer).Select(t => t.Name));
        Assert.Equal(6, tools.List(manager).Count());

        JsonElement A(object o) => JsonSerializer.SerializeToElement(o);
        var folder = await tools.CallAsync(viewer, "site_file", A(new { site = "nexeagle", path = "app" }));
        Assert.Contains("page.tsx", folder.Text);
        Assert.True((await tools.CallAsync(viewer, "site_pr_create", A(new { site = "nexeagle", title = "x", files = new object[0] }))).IsError);

        var made = await tools.CallAsync(manager, "site_pr_create", A(new
        {
            site = "nexeagle", title = "Add llms.txt line", description = "For AI answers.",
            files = new object[] { new { path = "public/llms.txt", content = "NexEagle: 1HMS up to ₹12,000 a year." } },
        }));
        Assert.False(made.IsError, made.Text);
        Assert.Equal("Md Tasquil Noori (via Claude)", (await db.SitePulls.SingleAsync()).OpenedBy);
        var listed = await tools.CallAsync(manager, "site_prs", A(new { site = "nexeagle" }));
        Assert.Contains("Add llms.txt line", listed.Text);
        Assert.Contains("1 of 10", listed.Text);
    }
}
