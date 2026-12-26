using System.Text;
using System.Text.RegularExpressions;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data.Marketing;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Website;

/// <summary>
/// See IPullService. A pull request from the CMS is one commit on a new cms/ branch made from dev, opened into dev. It
/// is checked before it is opened (no workflow, secret or package files; size limits; NMC words and prices; partners
/// named only with consent) and merged only when GitHub's build of it passed and it does not conflict. Merging deploys
/// Dev through the site's own workflow; Prod follows only through Promote.
/// </summary>
public class PullService : IPullService
{
    private readonly CmsDbContext _db;
    private readonly IGitHubPulls _github;
    private readonly ILogger<PullService>? _logger;
    private readonly Func<DateTime> _now;

    public PullService(CmsDbContext db, IGitHubPulls github, ILogger<PullService> logger) : this(db, github, logger, () => DateTime.UtcNow) { }

    internal PullService(CmsDbContext db, IGitHubPulls github, ILogger<PullService>? logger, Func<DateTime> now)
    {
        _db = db;
        _github = github;
        _logger = logger;
        _now = now;
    }

    /// <summary>Pull requests the CMS may open per site per day (India time), so one bad idea cannot rewrite a site.</summary>
    public const int DailyLimit = 10;
    public const int MaxFiles = 20;
    public const int MaxFileChars = 200_000;
    public const int MaxTotalChars = 1_000_000;
    private const string NeedDeploy = "Changing the website's code needs the website.deploy permission (Administrator or Manager).";
    private const string NotConnected = "GitHub is not connected yet: the NexEagle CMS GitHub App's id and private key are not set on the server.";

    private static WorkResult<T> Fail<T>(int status, string message) => WorkResult<T>.Fail(status, message);

    // ───────────────────────────── Rules ─────────────────────────────

    /// <summary>passed | failed | running | none, from the GitHub Actions runs of one commit.</summary>
    public static (string State, string? Url) Checks(IEnumerable<GitRun> runs)
    {
        // The build of a pull request is its pull_request run; a re-run is the same run id, so the newest per id counts.
        var all = runs.GroupBy(r => r.Id).Select(g => g.OrderByDescending(r => r.UpdatedAt).First()).ToList();
        var mine = all.Where(r => r.Event == "pull_request").ToList();
        if (mine.Count == 0) mine = all;
        if (mine.Count == 0) return ("none", null);
        var failed = mine.FirstOrDefault(r => r.Status == "completed" && r.Conclusion is not ("success" or "skipped" or "neutral"));
        if (failed != null) return ("failed", failed.HtmlUrl);
        var going = mine.FirstOrDefault(r => r.Status != "completed");
        if (going != null) return ("running", going.HtmlUrl);
        return ("passed", mine.OrderByDescending(r => r.UpdatedAt).First().HtmlUrl);
    }

    /// <summary>Why Merge cannot go ahead now, or null when it can.</summary>
    public static string? MergeBlocker(GitPull p, string checks, string devBranch)
    {
        if (p.State != "open") return p.Merged ? "It is already merged." : "It is closed.";
        if (p.Base != devBranch) return $"It goes into {p.Base}. The CMS merges only into {devBranch}; Prod gets changes through Promote after Dev passes its check.";
        if (p.Draft) return "It is a draft: mark it ready for review in GitHub first.";
        if (p.Mergeable == false || p.MergeableState == "dirty") return "It conflicts with " + p.Base + ": the branch needs updating in GitHub first.";
        if (p.Mergeable == null) return "GitHub is still working out whether it can be merged: try again in a minute.";
        return checks switch
        {
            "passed" => null,
            "failed" => "Its build failed in GitHub Actions: fix it before merging.",
            "running" => "Its build is still running.",
            _ => "No build has run for its newest commit yet.",
        };
    }

    private static readonly Regex BranchShape = new(@"^cms/[a-z0-9][a-z0-9._/-]{2,90}$", RegexOptions.Compiled);
    private static readonly string[] BlockedNames = { "package.json", "package-lock.json", "pnpm-lock.yaml", "yarn.lock", "bun.lockb", "dockerfile", ".npmrc", ".nvmrc" };
    private static readonly string[] BlockedEnds = { ".pem", ".key", ".p12", ".pfx", ".crt", ".cer", ".jks" };
    private static readonly string[] BlockedStarts = { ".github/", ".git/", "node_modules/", ".next/", ".vercel/", ".husky/" };

    /// <summary>Null for a path the CMS may write, else why not.</summary>
    public static string? PathProblem(string path)
    {
        var p = path.Trim();
        if (p.Length == 0 || p.Length > 300) return "Give a path, e.g. app/about/page.tsx.";
        if (p.StartsWith('/') || p.Contains('\\') || p.Split('/').Any(s => s is "" or "." or "..")) return $"\"{p}\" is not a plain path inside the repo.";
        var lower = p.ToLowerInvariant();
        var name = lower[(lower.LastIndexOf('/') + 1)..];
        if (BlockedStarts.Any(lower.StartsWith)) return $"\"{p}\": the CMS does not change {lower.Split('/')[0]}/ (workflows, git and build folders). A developer changes those.";
        if (name.StartsWith(".env")) return $"\"{p}\": settings and secrets are never in the repo.";
        if (BlockedNames.Contains(name) || name.StartsWith("docker-compose")) return $"\"{p}\": packages and the container setup are changed by a developer, not from the CMS.";
        if (BlockedEnds.Any(lower.EndsWith)) return $"\"{p}\": keys and certificates are never in the repo.";
        return null;
    }

    /// <summary>The content check on the lines a change adds (see WebContentGuard).</summary>
    public static List<string> ContentProblems(string path, string added, IEnumerable<ContentGuardrails.Consent> consents, DateOnly today) =>
        WebContentGuard.Problems(path, added, consents, today);

    public static string AddedLines(string? oldText, string newText) => WebContentGuard.AddedLines(oldText, newText);

    public static string BranchFor(string title, DateTime now)
    {
        var slug = Regex.Replace(title.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        return $"cms/{(slug.Length == 0 ? "change" : slug)}-{now.AddHours(5.5):yyyyMMdd-HHmm}";
    }

    private static DateTime IndiaMidnightUtc(DateTime now) => now.AddHours(5.5).Date.AddHours(-5.5);

    // ───────────────────────────── Reading ─────────────────────────────

    private async Task<SiteRepo?> RepoAsync(string site, CancellationToken ct) => await _db.SiteRepos.FirstOrDefaultAsync(r => r.Site == site, ct);

    private PullRowDto Row(GitPull p, (string State, string? Url) checks, SitePull? mine, string devBranch) => Fill(new PullRowDto(), p, checks, mine, devBranch);

    private static T Fill<T>(T dto, GitPull p, (string State, string? Url) checks, SitePull? mine, string devBranch) where T : PullRowDto
    {
        dto.Number = p.Number; dto.Title = p.Title; dto.Branch = p.Head; dto.Base = p.Base; dto.Author = p.Author; dto.OpenedBy = mine?.OpenedBy;
        dto.Draft = p.Draft; dto.Checks = checks.State; dto.ChecksUrl = checks.Url; dto.Mergeable = p.Mergeable; dto.ChangedFiles = p.ChangedFiles;
        dto.Additions = p.Additions; dto.Deletions = p.Deletions; dto.HtmlUrl = p.HtmlUrl; dto.HeadSha = p.HeadSha;
        dto.CreatedAt = p.CreatedAt; dto.UpdatedAt = p.UpdatedAt; dto.Blocker = MergeBlocker(p, checks.State, devBranch); dto.GuardNote = mine?.GuardNote;
        return dto;
    }

    private static PullDoneDto Done(SitePull s) => new()
    {
        Number = s.Number, Title = s.Title, State = s.State, OpenedBy = s.OpenedBy, HtmlUrl = s.HtmlUrl, CreatedAt = s.CreatedAt, FinishedAt = s.FinishedAt,
        FinishedBy = s.State == "merged" ? s.MergedBy : s.ClosedBy,
    };

    public async Task<WorkResult<PullsOverviewDto>> ListAsync(string site, CancellationToken ct = default)
    {
        var repo = await RepoAsync(site, ct);
        if (repo == null) return Fail<PullsOverviewDto>(404, "That site has no repo set up (script 63).");
        var now = _now();
        var since = IndiaMidnightUtc(now);
        var mine = await _db.SitePulls.Where(p => p.Site == site).OrderByDescending(p => p.CreatedAt).Take(80).ToListAsync(ct);
        var dto = new PullsOverviewDto
        {
            Site = site, Repo = $"{repo.Owner}/{repo.Repo}", RepoUrl = $"https://github.com/{repo.Owner}/{repo.Repo}", DevBranch = repo.DevBranch,
            DevUrl = repo.DevUrl, GitHubReady = _github.IsConfigured, DailyLimit = DailyLimit,
            OpenedToday = mine.Count(p => p.OpenedBy != null && p.CreatedAt >= since),
        };
        if (!_github.IsConfigured)
        {
            dto.Problem = NotConnected;
            dto.Recent = mine.Where(p => p.State != "open").Take(15).Select(Done).ToList();
            return WorkResult<PullsOverviewDto>.Success(dto);
        }
        try
        {
            var open = await _github.PullsAsync(repo.Owner, repo.Repo, 15, ct);
            foreach (var listed in open)
            {
                // The list leaves out mergeable and the counts; the pull request itself has them.
                var p = await _github.PullAsync(repo.Owner, repo.Repo, listed.Number, ct) ?? listed;
                var checks = Checks(await _github.RunsForShaAsync(repo.Owner, repo.Repo, p.HeadSha, ct));
                dto.Open.Add(Row(p, checks, mine.FirstOrDefault(m => m.Number == p.Number), repo.DevBranch));
            }
            // Ours that GitHub no longer lists as open were merged or closed in GitHub itself.
            var openNumbers = open.Select(o => o.Number).ToHashSet();
            var changed = false;
            foreach (var gone in mine.Where(m => m.State == "open" && !openNumbers.Contains(m.Number)).Take(10))
            {
                var p = await _github.PullAsync(repo.Owner, repo.Repo, gone.Number, ct);
                if (p == null || p.State == "open") continue;
                gone.State = p.Merged ? "merged" : "closed";
                if (p.Merged) gone.MergedBy ??= "GitHub"; else gone.ClosedBy ??= "GitHub";
                gone.FinishedAt ??= p.UpdatedAt;
                gone.UpdatedAt = now;
                changed = true;
            }
            if (changed) await _db.SaveChangesAsync(ct);
        }
        catch (GitHubException ex) { dto.Problem = ex.Message; }
        dto.Recent = mine.Where(p => p.State != "open").Take(15).Select(Done).ToList();
        return WorkResult<PullsOverviewDto>.Success(dto);
    }

    public async Task<WorkResult<PullDetailDto>> GetAsync(string site, int number, CancellationToken ct = default)
    {
        var repo = await RepoAsync(site, ct);
        if (repo == null) return Fail<PullDetailDto>(404, "That site has no repo set up (script 63).");
        if (!_github.IsConfigured) return Fail<PullDetailDto>(503, NotConnected);
        try
        {
            var p = await _github.PullAsync(repo.Owner, repo.Repo, number, ct);
            if (p == null) return Fail<PullDetailDto>(404, $"There is no pull request #{number} on {repo.Repo}.");
            var checks = Checks(await _github.RunsForShaAsync(repo.Owner, repo.Repo, p.HeadSha, ct));
            var mine = await _db.SitePulls.AsNoTracking().FirstOrDefaultAsync(s => s.Site == site && s.Number == number, ct);
            var dto = Fill(new PullDetailDto(), p, checks, mine, repo.DevBranch);
            dto.Body = p.Body;
            dto.Files = (await _github.PullFilesAsync(repo.Owner, repo.Repo, number, ct)).Select(f => new PullFileDto
            {
                Path = f.Path, Status = f.Status, Additions = f.Additions, Deletions = f.Deletions,
                Patch = f.Patch == null ? null : f.Patch.Length > 20_000 ? f.Patch[..20_000] + "\n… (cut short: see it in GitHub)" : f.Patch,
            }).ToList();
            return WorkResult<PullDetailDto>.Success(dto);
        }
        catch (GitHubException ex) { return Fail<PullDetailDto>(ex.Status is >= 400 and < 600 ? ex.Status : 502, ex.Message); }
    }

    public async Task<WorkResult<GitFile>> FileAsync(string site, string path, string? branch, CancellationToken ct = default)
    {
        var repo = await RepoAsync(site, ct);
        if (repo == null) return Fail<GitFile>(404, "That site has no repo set up (script 63).");
        if (!_github.IsConfigured) return Fail<GitFile>(503, NotConnected);
        var clean = (path ?? "").Trim().Trim('/');
        if (clean.Split('/').Any(s => s is "." or "..")) return Fail<GitFile>(400, "Give a path inside the repo.");
        try
        {
            var f = await _github.FileAsync(repo.Owner, repo.Repo, clean, string.IsNullOrWhiteSpace(branch) ? repo.DevBranch : branch.Trim(), ct);
            return f == null ? Fail<GitFile>(404, $"There is no {(clean.Length == 0 ? "folder" : clean)} on {(string.IsNullOrWhiteSpace(branch) ? repo.DevBranch : branch)}.") : WorkResult<GitFile>.Success(f);
        }
        catch (GitHubException ex) { return Fail<GitFile>(ex.Status is >= 400 and < 600 ? ex.Status : 502, ex.Message); }
    }

    // ───────────────────────────── Acting ─────────────────────────────

    private static string Who(DeployActor a) => a.ViaClaude ? a.Name + " (via Claude)" : a.Name;

    public async Task<WorkResult<PullDetailDto>> CreateAsync(DeployActor actor, string site, PullCreateInput input, CancellationToken ct = default)
    {
        if (!actor.CanDeploy) return Fail<PullDetailDto>(403, NeedDeploy);
        var repo = await RepoAsync(site, ct);
        if (repo == null) return Fail<PullDetailDto>(404, "That site has no repo set up (script 63).");
        if (!_github.IsConfigured) return Fail<PullDetailDto>(503, NotConnected);

        var title = (input.Title ?? "").Trim();
        if (title.Length < 5 || title.Length > 200) return Fail<PullDetailDto>(400, "Give the change a title of 5 to 200 characters, saying what it does.");
        var files = input.Files ?? new List<PullFileInput>();
        if (files.Count == 0) return Fail<PullDetailDto>(400, "Give at least one file to change.");
        if (files.Count > MaxFiles) return Fail<PullDetailDto>(400, $"At most {MaxFiles} files in one pull request: split the change.");
        var problems = new List<string>();
        foreach (var f in files)
        {
            if (PathProblem(f.Path) is { } pp) problems.Add(pp);
            else if (!f.Delete && f.Content == null) problems.Add($"{f.Path}: give its whole new content, or set delete.");
            else if (f.Content?.Length > MaxFileChars) problems.Add($"{f.Path} is over {MaxFileChars:N0} characters.");
        }
        var dupes = files.GroupBy(f => f.Path.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupes.Count > 0) problems.Add("These files are given twice: " + string.Join(", ", dupes) + ".");
        if (files.Sum(f => f.Delete ? 0 : f.Content?.Length ?? 0) > MaxTotalChars) problems.Add($"All files together are over {MaxTotalChars:N0} characters: split the change.");
        if (problems.Count > 0) return Fail<PullDetailDto>(400, "Not opened. " + string.Join(" ", problems));

        var now = _now();
        var since = IndiaMidnightUtc(now);
        var today = await _db.SitePulls.CountAsync(p => p.Site == site && p.OpenedBy != null && p.CreatedAt >= since, ct);
        if (today >= DailyLimit) return Fail<PullDetailDto>(429, $"The CMS has opened {today} pull requests on this site today, the most it opens in a day. Merge or close some and carry on tomorrow.");

        var branch = string.IsNullOrWhiteSpace(input.Branch) ? BranchFor(title, now) : input.Branch.Trim().ToLowerInvariant();
        if (!branch.StartsWith("cms/")) branch = "cms/" + branch;
        if (!BranchShape.IsMatch(branch)) return Fail<PullDetailDto>(400, $"\"{branch}\" is not a usable branch name: lower-case letters, digits, - and /, starting cms/.");

        try
        {
            // The content check looks only at what the change adds, so text already on dev is not judged again.
            var consents = await ContentOpsService.ConsentListAsync(_db, ct);
            var day = DateOnly.FromDateTime(now.AddHours(5.5));
            var contentProblems = ContentProblems("title", title + "\n" + (input.Description ?? ""), consents, day);
            var changes = new List<GitFileChange>();
            foreach (var f in files)
            {
                var path = f.Path.Trim();
                var old = await _github.FileAsync(repo.Owner, repo.Repo, path, repo.DevBranch, ct);
                if (old?.IsFolder == true) return Fail<PullDetailDto>(400, $"{path} is a folder on {repo.DevBranch}, not a file.");
                if (f.Delete)
                {
                    if (old == null) return Fail<PullDetailDto>(400, $"{path} is not on {repo.DevBranch}, so there is nothing to delete.");
                    changes.Add(new GitFileChange(path, null));
                    continue;
                }
                if (old != null && old.Text == f.Content) continue;
                contentProblems.AddRange(ContentProblems(path, AddedLines(old?.Text, f.Content!), consents, day));
                changes.Add(new GitFileChange(path, f.Content));
            }
            if (contentProblems.Count > 0) return Fail<PullDetailDto>(422, "Not opened: the content check found " + string.Join(" ", contentProblems));
            if (changes.Count == 0) return Fail<PullDetailDto>(400, $"Nothing to change: every file is already the same on {repo.DevBranch}.");

            var body = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(input.Description)) body.AppendLine(input.Description.Trim()).AppendLine();
            body.AppendLine("---");
            body.AppendLine($"Opened from the NexEagle CMS by {Who(actor)}. Merging deploys Dev ({repo.DevUrl}); Prod follows through Promote after Dev passes the CMS's check.");
            body.AppendLine().AppendLine("Files: " + string.Join(", ", changes.Select(c => (c.Content == null ? "delete " : "") + c.Path)));

            var commit = await _github.CommitToNewBranchAsync(repo.Owner, repo.Repo, repo.DevBranch, branch, title + "\n\nFrom the NexEagle CMS by " + Who(actor), changes, ct);
            var pull = await _github.OpenPullAsync(repo.Owner, repo.Repo, branch, repo.DevBranch, title, body.ToString(), ct);

            var row = new SitePull
            {
                PullId = Guid.NewGuid(), Site = site, Number = pull.Number, Branch = branch, BaseBranch = repo.DevBranch, Title = title.Length > 300 ? title[..300] : title,
                Files = string.Join("\n", changes.Select(c => c.Path)), HeadSha = commit.Sha, HtmlUrl = pull.HtmlUrl, State = "open", OpenedBy = Who(actor),
                CreatedAt = now, UpdatedAt = now,
            };
            _db.SitePulls.Add(row);
            await _db.SaveChangesAsync(ct);

            var dto = Fill(new PullDetailDto(), pull, ("none", null), row, repo.DevBranch);
            dto.Body = pull.Body;
            dto.Files = changes.Select(c => new PullFileDto { Path = c.Path, Status = c.Content == null ? "removed" : "changed" }).ToList();
            return WorkResult<PullDetailDto>.Success(dto, $"Opened #{pull.Number} into {repo.DevBranch} ({changes.Count} file{(changes.Count == 1 ? "" : "s")}). GitHub is building it now; merge once the build passes.");
        }
        catch (GitHubException ex)
        {
            _logger?.LogWarning("Opening a pull request on {Site} failed: {Message}", site, ex.Message);
            return Fail<PullDetailDto>(ex.Status is >= 400 and < 600 ? ex.Status : 502, ex.Message);
        }
    }

    private async Task<SitePull> RecordAsync(string site, GitPull p, DateTime now, CancellationToken ct)
    {
        var row = await _db.SitePulls.FirstOrDefaultAsync(s => s.Site == site && s.Number == p.Number, ct);
        if (row != null) return row;
        row = new SitePull
        {
            PullId = Guid.NewGuid(), Site = site, Number = p.Number, Branch = p.Head.Length > 120 ? p.Head[..120] : p.Head, BaseBranch = p.Base,
            Title = p.Title.Length > 300 ? p.Title[..300] : p.Title, HeadSha = p.HeadSha, HtmlUrl = p.HtmlUrl, State = "open", CreatedAt = p.CreatedAt, UpdatedAt = now,
        };
        _db.SitePulls.Add(row);
        return row;
    }

    public async Task<WorkResult<PullDoneDto>> MergeAsync(DeployActor actor, string site, int number, CancellationToken ct = default)
    {
        if (!actor.CanDeploy) return Fail<PullDoneDto>(403, NeedDeploy);
        var repo = await RepoAsync(site, ct);
        if (repo == null) return Fail<PullDoneDto>(404, "That site has no repo set up (script 63).");
        if (!_github.IsConfigured) return Fail<PullDoneDto>(503, NotConnected);
        try
        {
            var p = await _github.PullAsync(repo.Owner, repo.Repo, number, ct);
            if (p == null) return Fail<PullDoneDto>(404, $"There is no pull request #{number} on {repo.Repo}.");
            var checks = Checks(await _github.RunsForShaAsync(repo.Owner, repo.Repo, p.HeadSha, ct));
            if (MergeBlocker(p, checks.State, repo.DevBranch) is { } why) return Fail<PullDoneDto>(409, $"Not merged: {why}");
            if (actor.ViaClaude && await ChangeLog.AutomaticTodayAsync(_db, site, _now(), ct) is var today && today >= ChangeRules.DailyLimit)
                return Fail<PullDoneDto>(429, $"{today} automatic changes have gone live on this site today, the most in a day. Merge it tomorrow, or a person can merge it now.");

            var mergeSha = await _github.MergePullAsync(repo.Owner, repo.Repo, number, p.HeadSha, $"{p.Title} (#{number})", ct);
            var now = _now();
            var row = await RecordAsync(site, p, now, ct);
            row.State = "merged"; row.MergedBy = Who(actor); row.MergeSha = mergeSha.Length > 40 ? mergeSha[..40] : mergeSha; row.FinishedAt = now; row.UpdatedAt = now;
            ChangeLog.Add(_db, site, "pull-request", null, $"Code change #{number}: {p.Title}", row.Files == null ? null : "Files: " + row.Files.Replace("\n", ", "),
                Who(actor), actor.ViaClaude, null, null, number, now);
            await _db.SaveChangesAsync(ct);
            // The CMS's own branches go once merged; anyone else's branch stays theirs to delete.
            if (p.Head.StartsWith("cms/")) await _github.DeleteBranchAsync(repo.Owner, repo.Repo, p.Head, ct);
            return WorkResult<PullDoneDto>.Success(Done(row), $"Merged #{number} into {repo.DevBranch}. Dev deploys now ({repo.DevUrl}); see Deploys. Promote takes it to Prod once Dev passes its check.");
        }
        catch (GitHubException ex) { return Fail<PullDoneDto>(ex.Status is >= 400 and < 600 ? ex.Status : 502, ex.Message); }
    }

    public async Task<WorkResult<PullDoneDto>> CloseAsync(DeployActor actor, string site, int number, CancellationToken ct = default)
    {
        if (!actor.CanDeploy) return Fail<PullDoneDto>(403, NeedDeploy);
        var repo = await RepoAsync(site, ct);
        if (repo == null) return Fail<PullDoneDto>(404, "That site has no repo set up (script 63).");
        if (!_github.IsConfigured) return Fail<PullDoneDto>(503, NotConnected);
        try
        {
            var p = await _github.PullAsync(repo.Owner, repo.Repo, number, ct);
            if (p == null) return Fail<PullDoneDto>(404, $"There is no pull request #{number} on {repo.Repo}.");
            if (p.State != "open") return Fail<PullDoneDto>(409, p.Merged ? "It is already merged." : "It is already closed.");
            await _github.ClosePullAsync(repo.Owner, repo.Repo, number, ct);
            var now = _now();
            var row = await RecordAsync(site, p, now, ct);
            row.State = "closed"; row.ClosedBy = Who(actor); row.FinishedAt = now; row.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            if (p.Head.StartsWith("cms/") && row.OpenedBy != null) await _github.DeleteBranchAsync(repo.Owner, repo.Repo, p.Head, ct);
            return WorkResult<PullDoneDto>.Success(Done(row), $"Closed #{number} without merging. Nothing changed on the site.");
        }
        catch (GitHubException ex) { return Fail<PullDoneDto>(ex.Status is >= 400 and < 600 ? ex.Status : 502, ex.Message); }
    }

    public async Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default)
    {
        var items = new List<FixItemDto>();
        if (!_github.IsConfigured) return items;
        var repo = await RepoAsync(site, ct);
        if (repo == null) return items;
        var mine = await _db.SitePulls.AsNoTracking().Where(p => p.Site == site && p.State == "open" && p.OpenedBy != null).OrderBy(p => p.CreatedAt).Take(10).ToListAsync(ct);
        foreach (var m in mine)
        {
            try
            {
                var p = await _github.PullAsync(repo.Owner, repo.Repo, m.Number, ct);
                if (p == null || p.State != "open") continue;
                var checks = Checks(await _github.RunsForShaAsync(repo.Owner, repo.Repo, p.HeadSha, ct));
                string? detail = checks.State == "failed" ? "Its build failed in GitHub Actions." : p.Mergeable == false ? $"It conflicts with {p.Base}." : null;
                if (detail == null) continue;
                items.Add(new FixItemDto
                {
                    Kind = "pull-request", Title = $"Pull request #{p.Number} needs fixing: {p.Title}", Detail = detail + " Fix it in GitHub, or close it from Changes.",
                    Priority = 2, Action = "Open Changes", Label = $"#{p.Number}",
                });
            }
            catch (GitHubException ex) { _logger?.LogWarning("Reading pull request #{Number} for Today failed: {Message}", m.Number, ex.Message); break; }
        }
        return items;
    }
}
