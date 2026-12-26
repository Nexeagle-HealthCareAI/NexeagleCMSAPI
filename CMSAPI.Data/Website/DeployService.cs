using System.Text.RegularExpressions;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Website;

/// <summary>
/// See IDeployService. Both sites build an image per commit (dev-abc1234 on dev, abc1234 on main) and their deploy
/// workflow takes an image_tag input that redeploys an earlier image without building: that is Rollback.
/// </summary>
public class DeployService : IDeployService
{
    private readonly CmsDbContext _db;
    private readonly IGitHubApp _github;
    private readonly ISiteChecker _checker;
    private readonly ILogger<DeployService>? _logger;
    private readonly Func<DateTime> _now;

    public DeployService(CmsDbContext db, IGitHubApp github, ISiteChecker checker, ILogger<DeployService> logger)
        : this(db, github, checker, logger, () => DateTime.UtcNow) { }

    internal DeployService(CmsDbContext db, IGitHubApp github, ISiteChecker checker, ILogger<DeployService>? logger, Func<DateTime> now)
    {
        _db = db;
        _github = github;
        _checker = checker;
        _logger = logger;
        _now = now;
    }

    public static readonly string[] Envs = { "dev", "prod" };
    private static readonly string[] Going = { "starting", "queued", "running", "waiting" };
    private const string NeedDeploy = "Deploying needs the website.deploy permission (Administrator or Manager).";

    private static WorkResult<T> Fail<T>(int status, string message) => WorkResult<T>.Fail(status, message);

    // ───────────────────────────── Rules ─────────────────────────────

    /// <summary>The image a commit builds: dev-abc1234 on Dev, abc1234 on Prod.</summary>
    public static string TagFor(string env, string sha) => (env == "dev" ? "dev-" : "") + (sha.Length >= 7 ? sha[..7] : sha).ToLowerInvariant();

    /// <summary>True for an image tag of the env's shape, the only kind the workflows accept.</summary>
    public static bool TagFits(string env, string? tag) =>
        tag != null && Regex.IsMatch(tag, env == "dev" ? "^dev-[0-9a-f]{7}$" : "^[0-9a-f]{7}$");

    public static string Status(string ghStatus, string? conclusion) => ghStatus switch
    {
        "completed" => conclusion switch { "success" => "success", "cancelled" => "cancelled", _ => "failed" },
        "in_progress" => "running",
        "waiting" => "waiting",
        _ => "queued",
    };

    private static IEnumerable<string> CheckPaths(SiteRepo r) =>
        (r.CheckPaths ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.StartsWith('/')).Take(6);

    private static DeployRowDto Row(SiteDeploy d) => new()
    {
        DeployId = d.DeployId, Env = d.Env, Kind = d.Kind, Status = d.Status, Sha = d.Sha, ImageTag = d.ImageTag, CommitTitle = d.CommitTitle,
        RunUrl = d.RunUrl, CheckStatus = d.CheckStatus, CheckNote = d.CheckNote, Note = d.Note, ByName = d.ByName,
        StartedAt = d.StartedAt, FinishedAt = d.FinishedAt,
    };

    /// <summary>The newest finished deploy, the one going now, and the good one before the live one.</summary>
    internal static (SiteDeploy? Live, SiteDeploy? Running, SiteDeploy? Back) Pick(IEnumerable<SiteDeploy> rows, string env, DateTime now)
    {
        var mine = rows.Where(r => r.Env == env).OrderByDescending(r => r.StartedAt).ToList();
        var live = mine.FirstOrDefault(r => r.Status == "success");
        var running = mine.FirstOrDefault(r => Going.Contains(r.Status) && r.StartedAt > now.AddHours(-3));
        var back = live == null ? null : mine.FirstOrDefault(r => r.StartedAt < live.StartedAt && r.Status == "success" && r.CheckStatus != "failed"
                                                                 && r.ImageTag != null && r.ImageTag != live.ImageTag);
        return (live, running, back);
    }

    private async Task<SiteRepo?> RepoAsync(string site, CancellationToken ct) =>
        await _db.SiteRepos.FirstOrDefaultAsync(r => r.Site == site, ct);

    // ───────────────────────────── Overview ─────────────────────────────

    public async Task<WorkResult<DeployOverviewDto>> OverviewAsync(string site, CancellationToken ct = default)
    {
        var repo = await RepoAsync(site, ct);
        if (repo == null) return Fail<DeployOverviewDto>(404, "That site has no repo set up for deploys (script 63).");
        var rows = await _db.SiteDeploys.AsNoTracking().Where(d => d.Site == site).OrderByDescending(d => d.StartedAt).Take(60).ToListAsync(ct);
        var now = _now();
        var dto = new DeployOverviewDto
        {
            Site = site, Repo = $"{repo.Owner}/{repo.Repo}", RepoUrl = $"https://github.com/{repo.Owner}/{repo.Repo}",
            GitHubReady = _github.IsConfigured, AutoRollback = repo.AutoRollback,
            Recent = rows.Take(20).Select(Row).ToList(),
        };
        foreach (var env in Envs)
        {
            var (live, running, back) = Pick(rows, env, now);
            var e = new DeployEnvDto
            {
                Env = env, Branch = env == "dev" ? repo.DevBranch : repo.ProdBranch, Url = env == "dev" ? repo.DevUrl : repo.ProdUrl,
                Live = live == null ? null : Row(live), Running = running == null ? null : Row(running), RollbackTo = back == null ? null : Row(back),
            };
            if (env == "dev") dto.Dev = e; else dto.Prod = e;
        }
        if (!_github.IsConfigured)
        {
            dto.Problem = "GitHub is not connected yet: the NexEagle CMS GitHub App's id and private key are not set on the server.";
            return WorkResult<DeployOverviewDto>.Success(dto);
        }
        try
        {
            dto.Dev.Head = await _github.BranchHeadAsync(repo.Owner, repo.Repo, repo.DevBranch, ct);
            dto.Prod.Head = await _github.BranchHeadAsync(repo.Owner, repo.Repo, repo.ProdBranch, ct);
            dto.ToPromote = await _github.AheadAsync(repo.Owner, repo.Repo, repo.ProdBranch, repo.DevBranch, ct);
        }
        catch (GitHubException ex) { dto.Problem = ex.Message; }
        return WorkResult<DeployOverviewDto>.Success(dto);
    }

    // ───────────────────────────── Actions ─────────────────────────────

    private async Task<(SiteRepo? Repo, string? Error, int Status)> ReadyAsync(DeployActor actor, string site, string? env, CancellationToken ct)
    {
        if (!actor.CanDeploy) return (null, NeedDeploy, 403);
        if (env != null && !Envs.Contains(env)) return (null, "Choose dev or prod.", 400);
        if (!_github.IsConfigured) return (null, "GitHub is not connected yet: set GitHub__AppId and GitHub__PrivateKey on the server.", 503);
        var repo = await RepoAsync(site, ct);
        return repo == null ? (null, "That site has no repo set up for deploys.", 404) : (repo, null, 200);
    }

    private SiteDeploy NewRow(string site, string env, string kind, DeployActor actor, string? sha, string? tag, string? title, string? note) => new()
    {
        DeployId = Guid.NewGuid(), Site = site, Env = env, Kind = kind, Status = "starting", Sha = sha, ImageTag = tag,
        CommitTitle = title?.Length > 300 ? title[..300] : title, Note = note?.Length > 600 ? note[..600] : note,
        ByName = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name, StartedAt = _now(), UpdatedAt = _now(),
    };

    public async Task<WorkResult<DeployRowDto>> RedeployAsync(DeployActor actor, string site, string env, CancellationToken ct = default)
    {
        var (repo, error, status) = await ReadyAsync(actor, site, env, ct);
        if (repo == null) return Fail<DeployRowDto>(status, error!);
        var rows = await _db.SiteDeploys.AsNoTracking().Where(d => d.Site == site && d.Env == env).ToListAsync(ct);
        if (Pick(rows, env, _now()).Running is { } going) return Fail<DeployRowDto>(409, $"A deploy to {Label(env)} is already {going.Status}. Wait for it to finish.");
        var branch = env == "dev" ? repo.DevBranch : repo.ProdBranch;
        try
        {
            var head = await _github.BranchHeadAsync(repo.Owner, repo.Repo, branch, ct);
            await _github.DispatchAsync(repo.Owner, repo.Repo, repo.Workflow, branch, new Dictionary<string, string> { ["image_tag"] = "" }, ct);
            var row = NewRow(site, env, "redeploy", actor, head?.Sha, head == null ? null : TagFor(env, head.Sha), head?.Title, $"Build and deploy {branch} again.");
            _db.SiteDeploys.Add(row);
            await _db.SaveChangesAsync(ct);
            return WorkResult<DeployRowDto>.Success(Row(row), $"Started: {branch} is being built and deployed to {Label(env)}. It takes a few minutes; the CMS checks the site when it is done.");
        }
        catch (GitHubException ex) { return Fail<DeployRowDto>(ex.Status >= 500 ? 502 : 400, ex.Message); }
    }

    public async Task<WorkResult<DeployRowDto>> PromoteAsync(DeployActor actor, string site, CancellationToken ct = default)
    {
        var (repo, error, status) = await ReadyAsync(actor, site, null, ct);
        if (repo == null) return Fail<DeployRowDto>(status, error!);
        var rows = await _db.SiteDeploys.AsNoTracking().Where(d => d.Site == site).ToListAsync(ct);
        var now = _now();
        if (Pick(rows, "prod", now).Running is { } going) return Fail<DeployRowDto>(409, $"A deploy to Prod is already {going.Status}. Wait for it to finish.");
        try
        {
            var ahead = await _github.AheadAsync(repo.Owner, repo.Repo, repo.ProdBranch, repo.DevBranch, ct);
            if (ahead.Count == 0) return Fail<DeployRowDto>(409, "Prod already has everything that is on dev.");
            // The checks that stand in for a person's approval: Dev runs the newest dev commit, and it passed the CMS's check.
            var devHead = await _github.BranchHeadAsync(repo.Owner, repo.Repo, repo.DevBranch, ct);
            var (devLive, devRunning, _) = Pick(rows, "dev", now);
            if (devRunning != null) return Fail<DeployRowDto>(409, "Dev is deploying right now. Promote once it is live and checked.");
            if (devLive == null || devHead == null || !string.Equals(devLive.Sha, devHead.Sha, StringComparison.OrdinalIgnoreCase))
                return Fail<DeployRowDto>(409, "Dev is not running the newest dev commit yet. Wait for its deploy, or Redeploy Dev, then promote.");
            if (devLive.CheckStatus != "ok")
                return Fail<DeployRowDto>(409, devLive.CheckStatus == "failed"
                    ? $"Dev failed its check ({devLive.CheckNote}). Fix it before it goes to Prod."
                    : "Dev has not been checked yet. Wait a minute and try again.");
            var merged = await _github.MergeAsync(repo.Owner, repo.Repo, repo.ProdBranch, repo.DevBranch,
                $"Promote dev to main from the CMS ({actor.Name}{(actor.ViaClaude ? ", via Claude" : "")}): {ahead.Count} commit{(ahead.Count == 1 ? "" : "s")}", ct);
            if (merged == null) return Fail<DeployRowDto>(409, "Prod already has everything that is on dev.");
            var row = NewRow(site, "prod", "promote", actor, merged.Sha, TagFor("prod", merged.Sha), ahead[0].Title,
                $"{ahead.Count} commit{(ahead.Count == 1 ? "" : "s")} from dev: " + string.Join("; ", ahead.Take(5).Select(c => c.Title)));
            _db.SiteDeploys.Add(row);
            await _db.SaveChangesAsync(ct);
            return WorkResult<DeployRowDto>.Success(Row(row), $"Dev merged into main ({ahead.Count} commit{(ahead.Count == 1 ? "" : "s")}). GitHub now builds and deploys Prod; the CMS checks it after and rolls back by itself if it fails.");
        }
        catch (GitHubException ex) { return Fail<DeployRowDto>(ex.Status == 409 ? 409 : ex.Status >= 500 ? 502 : 400, ex.Message); }
    }

    public async Task<WorkResult<DeployRowDto>> RollbackAsync(DeployActor actor, string site, string env, string? imageTag, CancellationToken ct = default)
    {
        var (repo, error, status) = await ReadyAsync(actor, site, env, ct);
        if (repo == null) return Fail<DeployRowDto>(status, error!);
        var rows = await _db.SiteDeploys.AsNoTracking().Where(d => d.Site == site).ToListAsync(ct);
        var (live, running, back) = Pick(rows, env, _now());
        if (running != null) return Fail<DeployRowDto>(409, $"A deploy to {Label(env)} is already {running.Status}. Wait for it to finish.");
        var tag = string.IsNullOrWhiteSpace(imageTag) ? back?.ImageTag : imageTag.Trim().ToLowerInvariant();
        if (tag == null) return Fail<DeployRowDto>(409, $"There is no earlier good {Label(env)} deploy to go back to yet.");
        if (!TagFits(env, tag)) return Fail<DeployRowDto>(400, env == "dev" ? "A Dev image tag looks like dev-abc1234." : "A Prod image tag looks like abc1234.");
        if (live?.ImageTag == tag) return Fail<DeployRowDto>(409, $"{Label(env)} is already running {tag}.");
        return await DispatchRollbackAsync(repo, env, tag, "rollback", actor, rows.FirstOrDefault(r => r.ImageTag == tag), $"Back to {tag}" + (live?.ImageTag != null ? $" from {live.ImageTag}." : "."), ct);
    }

    private async Task<WorkResult<DeployRowDto>> DispatchRollbackAsync(SiteRepo repo, string env, string tag, string kind, DeployActor actor, SiteDeploy? from, string note, CancellationToken ct)
    {
        var branch = env == "dev" ? repo.DevBranch : repo.ProdBranch;
        try
        {
            await _github.DispatchAsync(repo.Owner, repo.Repo, repo.Workflow, branch, new Dictionary<string, string> { ["image_tag"] = tag }, ct);
            var row = NewRow(repo.Site, env, kind, actor, from?.Sha, tag, from?.CommitTitle, note);
            _db.SiteDeploys.Add(row);
            await _db.SaveChangesAsync(ct);
            return WorkResult<DeployRowDto>.Success(Row(row), $"Rolling {Label(env)} back to {tag}: GitHub deploys that earlier image without building. The CMS checks the site after.");
        }
        catch (GitHubException ex) { return Fail<DeployRowDto>(ex.Status >= 500 ? 502 : 400, ex.Message); }
    }

    private static string Label(string env) => env == "dev" ? "Dev" : "Prod";

    /// <summary>At most one automatic rollback per site and env in this many minutes.</summary>
    internal const int AutoRollbackGapMinutes = 30;

    /// <summary>The rollback the CMS started just before a GitHub run it has no row for, if any (within 5 minutes).</summary>
    internal static SiteDeploy? RollbackTwin(IEnumerable<SiteDeploy> rows, string env, DateTime runAt) =>
        rows.Where(r => r.Env == env && r.Kind is "rollback" or "auto-rollback" && r.RunId != null && r.ImageTag != null
                        && r.StartedAt <= runAt.AddMinutes(1) && r.StartedAt > runAt.AddMinutes(-5))
            .OrderByDescending(r => r.StartedAt).FirstOrDefault();

    /// <summary>
    /// Script 63 gave Doctor Dekho the check page /specialties, which the site does not have (404), so every Prod deploy
    /// failed its check and was rolled back. Put right here on the next sync, so it needs no script run by hand; a list
    /// the team changed since is left alone.
    /// </summary>
    internal static bool FixCheckPaths(SiteRepo repo)
    {
        if (repo.Site != "doctordekho" || repo.CheckPaths != "/specialties,/llms.txt") return false;
        repo.CheckPaths = "/specialties/urology/purnea-bihar,/about,/llms.txt";
        return true;
    }

    // ───────────────────────────── Sync, check, automatic rollback ─────────────────────────────

    /// <summary>One sync at a time in this server: the worker and "Read GitHub now" must not both start a rollback.</summary>
    private static readonly SemaphoreSlim SyncGate = new(1, 1);

    public async Task<int> SyncAsync(CancellationToken ct = default)
    {
        if (!_github.IsConfigured) return 0;
        if (!await SyncGate.WaitAsync(0, ct)) return 0;
        try { return await SyncAllAsync(ct); }
        finally { SyncGate.Release(); }
    }

    private async Task<int> SyncAllAsync(CancellationToken ct)
    {
        var changed = 0;
        foreach (var repo in await _db.SiteRepos.ToListAsync(ct))
        {
            if (FixCheckPaths(repo)) { await _db.SaveChangesAsync(ct); changed++; }
            try { changed += await SyncSiteAsync(repo, ct); }
            catch (GitHubException ex) { _logger?.LogWarning("Deploys: {Site} could not be read from GitHub: {Message}", repo.Site, ex.Message); }
        }
        return changed;
    }

    private async Task<int> SyncSiteAsync(SiteRepo repo, CancellationToken ct)
    {
        var now = _now();
        var changed = 0;
        var rows = await _db.SiteDeploys.Where(d => d.Site == repo.Site && d.StartedAt > now.AddDays(-30)).ToListAsync(ct);
        foreach (var env in Envs)
        {
            var branch = env == "dev" ? repo.DevBranch : repo.ProdBranch;
            var runs = (await _github.RunsAsync(repo.Owner, repo.Repo, repo.Workflow, branch, 10, ct))
                .Where(r => r.Event is "push" or "workflow_dispatch" && r.CreatedAt > now.AddDays(-30)).OrderBy(r => r.CreatedAt).ToList();
            foreach (var run in runs)
            {
                var row = rows.FirstOrDefault(r => r.RunId == run.Id);
                if (row == null)
                {
                    // A deploy the CMS started: the oldest one still starting that this run fits.
                    row = rows.Where(r => r.Env == env && r.RunId == null && r.Status == "starting" && r.StartedAt <= run.CreatedAt.AddMinutes(2)
                                          && (run.Event == "workflow_dispatch" ? r.Kind is "redeploy" or "rollback" or "auto-rollback"
                                                                               : r.Kind == "promote" && string.Equals(r.Sha, run.HeadSha, StringComparison.OrdinalIgnoreCase)))
                              .OrderBy(r => r.StartedAt).FirstOrDefault();
                    // A second run of a rollback the CMS started (asked twice): it deploys that same earlier image,
                    // not the branch's newest commit, so it is recorded as that rollback.
                    var twin = row == null && run.Event == "workflow_dispatch" ? RollbackTwin(rows, env, run.CreatedAt) : null;
                    if (twin != null)
                    {
                        row = NewRow(repo.Site, env, twin.Kind, new DeployActor { Name = twin.ByName ?? "CMS" }, twin.Sha, twin.ImageTag, twin.CommitTitle,
                            "The same rollback, started again.");
                        row.ByName = twin.ByName;
                        row.StartedAt = run.CreatedAt;
                        row.Status = "queued";
                        _db.SiteDeploys.Add(row);
                        rows.Add(row);
                    }
                    if (row == null)
                    {
                        row = new SiteDeploy
                        {
                            DeployId = Guid.NewGuid(), Site = repo.Site, Env = env, Kind = run.Event == "push" ? "push" : "redeploy",
                            Sha = run.HeadSha, ImageTag = TagFor(env, run.HeadSha), ByName = "GitHub", StartedAt = run.CreatedAt, Status = "queued",
                        };
                        _db.SiteDeploys.Add(row);
                        rows.Add(row);
                    }
                    row.RunId = run.Id;
                    row.RunUrl = run.HtmlUrl.Length > 300 ? run.HtmlUrl[..300] : run.HtmlUrl;
                    row.Sha ??= run.HeadSha;
                    row.ImageTag ??= TagFor(env, run.HeadSha);
                    changed++;
                }
                var st = Status(run.Status, run.Conclusion);
                if (st != "success" && st != "failed" && st != "cancelled" && env == "prod" && st != "waiting")
                {
                    try { if (await _github.WaitingApprovalAsync(repo.Owner, repo.Repo, run.Id, ct)) st = "waiting"; } catch (GitHubException) { }
                }
                var title = string.IsNullOrWhiteSpace(run.Title) ? row.CommitTitle : (run.Event == "workflow_dispatch" ? row.CommitTitle ?? run.Title : run.Title);
                if (row.Status != st || row.CommitTitle != title)
                {
                    row.Status = st;
                    row.CommitTitle = title?.Length > 300 ? title[..300] : title;
                    if (st is "success" or "failed" or "cancelled") row.FinishedAt ??= run.UpdatedAt;
                    row.UpdatedAt = now;
                    changed++;
                }
            }
        }
        // Asked of GitHub but no run after 30 minutes.
        foreach (var r in rows.Where(r => r.Status == "starting" && r.RunId == null && r.StartedAt < now.AddMinutes(-30)))
        {
            r.Status = "failed";
            r.Note = Trim((r.Note + " GitHub never started a run for this.").Trim());
            r.FinishedAt = now;
            r.UpdatedAt = now;
            changed++;
        }
        await _db.SaveChangesAsync(ct);
        changed += await CheckSiteAsync(repo, rows, ct);
        return changed;
    }

    /// <summary>
    /// Checks the live deploy of each env once it has finished: the home page, sitemap.xml, robots.txt and the site's
    /// check pages. A failure is tried again on the next round; two in a row mark it failed, and on Prod that rolls back
    /// to the last good image by itself (never after a rollback, so it cannot go round in circles).
    /// </summary>
    private async Task<int> CheckSiteAsync(SiteRepo repo, List<SiteDeploy> rows, CancellationToken ct)
    {
        var now = _now();
        var changed = 0;
        foreach (var env in Envs)
        {
            var (live, running, back) = Pick(rows, env, now);
            if (live == null || running != null || live.FinishedAt < now.AddDays(-1)) continue;
            if (live.CheckStatus is "ok" or "failed") continue;
            if (live.CheckStatus == "retry" && live.CheckedAt > now.AddSeconds(-90)) continue;
            var (ok, note) = await _checker.CheckAsync(env == "dev" ? repo.DevUrl : repo.ProdUrl, CheckPaths(repo), ct);
            live.CheckedAt = now;
            live.CheckNote = Trim(note);
            live.UpdatedAt = now;
            live.CheckStatus = ok ? "ok" : live.CheckStatus == "retry" ? "failed" : "retry";
            changed++;
            if (live.CheckStatus == "failed" && env == "prod" && repo.AutoRollback)
            {
                if (live.Kind is "rollback" or "auto-rollback")
                    live.Note = Trim((live.Note + " Not rolled back again by itself: this was already a rollback. A person needs to look.").Trim());
                else if (back?.ImageTag == null)
                    live.Note = Trim((live.Note + " No earlier good deploy to go back to.").Trim());
                else if (rows.Any(r => r.Env == env && r.Kind == "auto-rollback" && r.StartedAt > now.AddMinutes(-AutoRollbackGapMinutes)))
                    live.Note = Trim((live.Note + $" Not rolled back by itself: it already did so in the last {AutoRollbackGapMinutes} minutes. A person needs to look.").Trim());
                else
                {
                    await _db.SaveChangesAsync(ct);
                    var robot = new DeployActor { Name = "CMS (automatic)", CanDeploy = true };
                    var r = await DispatchRollbackAsync(repo, env, back.ImageTag, "auto-rollback", robot, back,
                        $"Prod {live.ImageTag} failed its check twice ({note}). Rolled back to {back.ImageTag} by itself.", ct);
                    live.Note = Trim((live.Note + (r.Ok ? $" Rolled back to {back.ImageTag} by itself." : $" Automatic rollback failed: {r.Message}")).Trim());
                    _logger?.LogWarning("Deploys: {Site} Prod {Tag} failed its check; rollback to {Back}: {Result}", repo.Site, live.ImageTag, back.ImageTag, r.Ok ? "started" : r.Message);
                }
            }
        }
        await _db.SaveChangesAsync(ct);
        return changed;
    }

    private static string Trim(string s) => s.Length > 600 ? s[..600] : s;

    // ───────────────────────────── Today ─────────────────────────────

    public async Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default)
    {
        var tasks = new List<FixItemDto>();
        var now = _now();
        var rows = await _db.SiteDeploys.AsNoTracking().Where(d => d.Site == site && d.Env == "prod" && d.StartedAt > now.AddDays(-3))
            .OrderByDescending(d => d.StartedAt).Take(10).ToListAsync(ct);
        var latest = rows.FirstOrDefault();
        if (latest == null) return tasks;
        const string action = "Open Manage Website → Deploys.";
        if (latest.Status == "waiting")
            tasks.Add(new FixItemDto { Kind = "deploy", Priority = 2, Title = "A Prod deploy waits for approval in GitHub", Detail = $"{latest.ImageTag}: {latest.CommitTitle}", Action = "Approve it in GitHub Actions, or remove the approval step for this repo to deploy automatically." });
        else if (latest.Status == "failed")
            tasks.Add(new FixItemDto { Kind = "deploy", Priority = 1, Title = "The last Prod deploy failed", Detail = $"{latest.ImageTag}: {latest.CommitTitle}. {latest.Note}".Trim(), Action = action });
        else if (latest.Kind == "auto-rollback")
            tasks.Add(new FixItemDto { Kind = "deploy", Priority = 1, Title = "Prod was rolled back by itself", Detail = latest.Note ?? "", Action = "Fix the commit that failed, then Promote again." });
        else if (latest.CheckStatus == "failed")
            tasks.Add(new FixItemDto { Kind = "deploy", Priority = 1, Title = "Prod failed its check after a deploy", Detail = $"{latest.CheckNote} {latest.Note}".Trim(), Action = action });
        return tasks;
    }
}
