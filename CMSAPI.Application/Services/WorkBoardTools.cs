using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>One tool Claude can call on the board, as the MCP tools/list answer describes it.</summary>
public class BoardTool
{
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public JsonObject InputSchema { get; set; } = new JsonObject();
    public bool ReadOnly { get; set; }
}

/// <summary>What a tool call returns: text for Claude, and whether it is an error the person should hear about.</summary>
public class BoardToolResult
{
    public string Text { get; set; } = string.Empty;
    public bool IsError { get; set; }
    public static BoardToolResult Ok(string text) => new BoardToolResult { Text = text };
    public static BoardToolResult Fail(string text) => new BoardToolResult { Text = text, IsError = true };
}

/// <summary>
/// The Daily Work Board as tools for Claude, acting as one person. Every call goes through the same services
/// and checks as the CMS screens (WorkController): the board must be open to the person, editing needs
/// work.edit, and changes are written under the person's name, marked "via Claude" (WorkOrigin). There is no
/// delete tool. Without work.export a board list shows only the person's own items, as the Connect page says.
/// </summary>
public class WorkBoardTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new HashSet<string>
    {
        "whoami", "list_boards", "my_items", "board_items", "get_item", "my_notifications", "mark_notifications_read",
        "update_item", "add_comment", "create_item",
    };

    public bool Handles(string name) => Names.Contains(name);

    /// <summary>The board's tools, for a person whose role opens the board.</summary>
    IEnumerable<BoardTool> ICmsToolSet.List(ConnectedUser u) =>
        u.Permissions.Contains("work.view") ? List(u) : List(u).Where(t => t.Name == "whoami").ToList();

    private readonly IWorkService _work;
    private readonly IWorkAccessService _access;
    private readonly IWorkMentionService _mentions;
    private const int MaxListed = 100;

    public WorkBoardTools(IWorkService work, IWorkAccessService access, IWorkMentionService mentions)
    {
        _work = work;
        _access = access;
        _mentions = mentions;
    }

    public static bool CanEdit(ConnectedUser u) => u.Permissions.Contains("work.edit");
    public static bool CanExport(ConnectedUser u) => u.Permissions.Contains("work.export");

    // ── The tool list ───────────────────────────────────────────────────────────────────────────

    public static List<BoardTool> List(ConnectedUser u)
    {
        var tools = new List<BoardTool>
        {
            Tool("whoami", "Who am I", "Your name, the CMS areas you can work in from Claude, the boards you can open and what you may do. Call this first.", true),
            Tool("list_boards", "List boards", "The boards you can open, with their key (e.g. CON) and their columns in order.", true),
            Tool("my_items", "My items", "Items assigned to you on every board you can open, most urgent first. Done items are left out unless include_done is true.", true,
                ("include_done", Bool("Also list items in a Done column."), false)),
            Tool("board_items", "Items on a board", "Items on one board, optionally only one column or one person. If your role cannot export, only items assigned to you or reported by you are listed.", true,
                ("board", Str("The board's key or name, e.g. CON or Content."), true),
                ("status", Str("Only this column (its name or key)."), false),
                ("assignee", Str("Only this person: their name, 'me', or 'unassigned'."), false),
                ("include_done", Bool("Also list items in a Done column."), false)),
            Tool("get_item", "Open an item", "Everything about one item: details, description, sub-items, comments and recent history.", true,
                ("item", Str("The item's key, e.g. CON-12."), true)),
            Tool("my_notifications", "My notifications", "Times people tagged you in an item. Unread only unless include_read is true.", true,
                ("include_read", Bool("Also list ones already read."), false)),
            Tool("mark_notifications_read", "Mark notifications read", "Marks notifications read: the ones given, or all of them when none are given.", false,
                ("notification_ids", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Notification ids from my_notifications. Leave out to mark all read." }, false)),
        };
        if (CanEdit(u))
        {
            tools.Add(Tool("update_item", "Change an item", "Changes one item. Give only what should change; the rest stays as it is. Confirm with the person before moving an item to a Done column or giving it to someone else.", false,
                ("item", Str("The item's key, e.g. CON-12."), true),
                ("status", Str("The column to move it to (its name or key)."), false),
                ("assignee", Str("Who it is for: a person's name, 'me', or 'unassigned'."), false),
                ("priority", Str("Highest, High, Medium, Low or Lowest."), false),
                ("due_date", Str("yyyy-MM-dd, or 'none' to clear it."), false),
                ("title", Str("A new title."), false),
                ("blocked_reason", Str("Mark it blocked with this reason, or 'none' to unblock it."), false)));
            tools.Add(Tool("add_comment", "Comment on an item", "Adds a comment under your name. To tag someone, list their names in mention; they are told.", false,
                ("item", Str("The item's key, e.g. CON-12."), true),
                ("text", Str("The comment."), true),
                ("mention", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Names of people to tag." }, false)));
            tools.Add(Tool("create_item", "Add an item", "Adds an item to a board's first column, with you as reporter.", false,
                ("board", Str("The board's key or name."), true),
                ("title", Str("What needs doing."), true),
                ("type", Str("Epic, Feature, Story, Task, Bug or Subtask. Task if left out."), false),
                ("description", Str("More detail."), false),
                ("assignee", Str("Who it is for: a person's name, 'me', or 'unassigned'."), false),
                ("priority", Str("Highest, High, Medium, Low or Lowest."), false),
                ("due_date", Str("yyyy-MM-dd."), false),
                ("parent", Str("The key of the item it belongs under, e.g. CON-3."), false)));
        }
        return tools;
    }

    // ── Calling a tool ──────────────────────────────────────────────────────────────────────────

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        try
        {
            if (!u.Permissions.Contains("work.view") && name != "whoami") return BoardToolResult.Fail("Your role does not open the Daily Work Board.");
            switch (name)
            {
                case "whoami": return await WhoAmIAsync(u);
                case "list_boards": return await ListBoardsAsync(u);
                case "my_items": return await MyItemsAsync(u, GetBool(args, "include_done"));
                case "board_items": return await BoardItemsAsync(u, args);
                case "get_item": return await GetItemAsync(u, GetStr(args, "item"));
                case "my_notifications": return await NotificationsAsync(u, GetBool(args, "include_read"));
                case "mark_notifications_read": return await MarkReadAsync(u, args);
                case "update_item": return CanEdit(u) ? await UpdateItemAsync(u, args) : NoEdit();
                case "add_comment": return CanEdit(u) ? await AddCommentAsync(u, args) : NoEdit();
                case "create_item": return CanEdit(u) ? await CreateItemAsync(u, args) : NoEdit();
                default: return BoardToolResult.Fail("There is no tool called " + name + ". Deleting is not possible from Claude.");
            }
        }
        catch (ToolInputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private static BoardToolResult NoEdit() => BoardToolResult.Fail("Your role can look at the board but not change it.");

    private async Task<BoardToolResult> WhoAmIAsync(ConnectedUser u)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"You are {u.FullName}.");
        var areas = ClaudeConnectRules.Areas(u.Permissions);
        sb.AppendLine("CMS areas you can work in from here: " + (areas.Count == 0 ? "none" : string.Join("; ", areas)) + ".");
        if (u.Permissions.Contains("work.view"))
        {
            var boards = await OpenBoardsAsync(u);
            sb.AppendLine("Boards you can open: " + (boards.Count == 0 ? "none" : string.Join(", ", boards.Select(b => $"{b.Name} ({b.Key})"))) + ".");
            sb.AppendLine(CanEdit(u) ? "On the board you can change items, comment and add items." : "On the board you can look but not change anything.");
            if (!CanExport(u)) sb.AppendLine("Board lists show only your own items (your role cannot export).");
        }
        sb.AppendLine("Nothing can be deleted from Claude. Everything done here is saved under your name, marked via Claude.");
        sb.Append("Today is ").Append(Today().ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture)).Append(" (India time).");
        return BoardToolResult.Ok(sb.ToString());
    }

    private async Task<BoardToolResult> ListBoardsAsync(ConnectedUser u)
    {
        var boards = await OpenBoardsAsync(u);
        if (boards.Count == 0) return BoardToolResult.Ok("You cannot open any board.");
        var sb = new StringBuilder();
        foreach (var b in boards)
            sb.AppendLine($"{b.Name} ({b.Key}): columns " + string.Join(" → ", b.Statuses.OrderBy(s => s.SortOrder).Select(s => s.Name + (s.Category == WorkRules.DoneCategory ? " [done]" : ""))));
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<BoardToolResult> MyItemsAsync(ConnectedUser u, bool includeDone)
    {
        var items = new List<(WorkProjectDto Board, WorkItemDto Item)>();
        foreach (var b in await OpenBoardsAsync(u))
        {
            var r = await _work.GetItemsAsync(b.ProjectId);
            if (!r.Ok || r.Data == null) continue;
            items.AddRange(r.Data.Where(i => i.AssigneeUserId == u.UserId && (includeDone || i.StatusCategory != WorkRules.DoneCategory)).Select(i => (b, i)));
        }
        if (items.Count == 0) return BoardToolResult.Ok(includeDone ? "Nothing is assigned to you." : "Nothing open is assigned to you.");
        var sorted = Urgent(items.Select(x => x.Item)).ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"{sorted.Count} item{(sorted.Count == 1 ? "" : "s")} assigned to you:");
        foreach (var i in sorted.Take(MaxListed)) sb.AppendLine(Line(i, showAssignee: false));
        if (sorted.Count > MaxListed) sb.AppendLine($"…and {sorted.Count - MaxListed} more.");
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<BoardToolResult> BoardItemsAsync(ConnectedUser u, JsonElement args)
    {
        var board = await FindBoardAsync(u, Need(args, "board"));
        var r = await _work.GetItemsAsync(board.ProjectId);
        if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "Could not read the board.");
        IEnumerable<WorkItemDto> items = r.Data;

        var status = GetStr(args, "status");
        if (status != null) { var s = FindStatus(board, status); items = items.Where(i => i.Status == s.Key); }
        else if (!GetBool(args, "include_done")) items = items.Where(i => i.StatusCategory != WorkRules.DoneCategory);

        var assignee = GetStr(args, "assignee");
        if (assignee != null)
        {
            var who = await FindPersonAsync(u, assignee);
            items = items.Where(i => i.AssigneeUserId == who);
        }
        var limited = !CanExport(u);
        if (limited) items = items.Where(i => i.AssigneeUserId == u.UserId || i.ReporterUserId == u.UserId);

        var list = Urgent(items).ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"{board.Name} ({board.Key}): {list.Count} item{(list.Count == 1 ? "" : "s")}" + (limited ? ", only yours (your role cannot export whole boards)" : "") + ":");
        foreach (var i in list.Take(MaxListed)) sb.AppendLine(Line(i, showAssignee: true));
        if (list.Count > MaxListed) sb.AppendLine($"…and {list.Count - MaxListed} more. Narrow it with status or assignee.");
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<BoardToolResult> GetItemAsync(ConnectedUser u, string? key)
    {
        var (board, summary) = await FindItemAsync(u, key ?? throw new ToolInputException("Give the item's key, e.g. CON-12."));
        var r = await _work.GetItemAsync(summary.WorkItemId);
        if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "Item not found.");
        var d = r.Data;
        await _mentions.FillAsync(d);
        var sb = new StringBuilder();
        sb.AppendLine($"{d.Key} · {d.ItemType} · {d.Title}");
        sb.AppendLine($"Board: {board.Name} · Column: {d.StatusName} · Priority: {d.Priority}");
        sb.AppendLine($"Assignee: {d.AssigneeName ?? "nobody"} · Reporter: {d.ReporterName ?? "unknown"}");
        if (d.DueDate != null) sb.AppendLine("Due: " + DueText(d.DueDate, d.StatusCategory));
        if (d.ParentKey != null) sb.AppendLine($"Belongs under: {d.ParentKey} {d.ParentTitle}");
        if (d.IsBlocked) sb.AppendLine("Blocked: " + (d.BlockedReason ?? "no reason given"));
        if (d.Labels.Count > 0) sb.AppendLine("Labels: " + string.Join(", ", d.Labels));
        if (!string.IsNullOrWhiteSpace(d.Description)) { sb.AppendLine(); sb.AppendLine("Description:"); sb.AppendLine(d.Description.Trim()); }
        if (d.Children.Count > 0)
        {
            sb.AppendLine(); sb.AppendLine($"Sub-items ({d.DoneChildCount} of {d.ChildCount} done):");
            foreach (var c in d.Children) sb.AppendLine(Line(c, showAssignee: true));
        }
        if (d.Comments.Count > 0)
        {
            sb.AppendLine(); sb.AppendLine("Comments (latest last):");
            foreach (var c in d.Comments.TakeLast(20))
                sb.AppendLine($"- {c.AuthorName}{(c.Via == WorkOrigin.Claude ? " (via Claude)" : "")}, {When(c.CreatedAt)}: {c.Body}");
        }
        if (d.History.Count > 0)
        {
            sb.AppendLine(); sb.AppendLine("Recent changes:");
            foreach (var h in d.History.Take(15))
                sb.AppendLine($"- {When(h.CreatedAt)} {h.ActorName}{(h.Via == WorkOrigin.Claude ? " (via Claude)" : "")}: {h.Field}" +
                              (h.NewValue != null || h.OldValue != null ? $" {h.OldValue ?? "—"} → {h.NewValue ?? "—"}" : ""));
        }
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<BoardToolResult> UpdateItemAsync(ConnectedUser u, JsonElement args)
    {
        var (board, summary) = await FindItemAsync(u, Need(args, "item"));
        var r = await _work.GetItemAsync(summary.WorkItemId);
        if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "Item not found.");
        var d = r.Data;
        var req = new UpdateWorkItemRequest
        {
            Title = d.Title, Description = d.Description, Status = d.Status, Priority = d.Priority, StoryPoints = d.StoryPoints,
            AssigneeUserId = d.AssigneeUserId, ParentId = d.ParentId, SprintId = d.SprintId, Labels = d.Labels,
            StartDate = d.StartDate, DueDate = d.DueDate, IsBlocked = d.IsBlocked, BlockedReason = d.BlockedReason,
            // Null leaves who is tagged as it is (UpdateWorkItemRequest).
            DescriptionMentionUserIds = null, BlockedMentionUserIds = null,
        };
        var changed = new List<string>();
        var status = GetStr(args, "status");
        if (status != null) { var s = FindStatus(board, status); if (s.Key != req.Status) { req.Status = s.Key; changed.Add("column → " + s.Name); } }
        var assignee = GetStr(args, "assignee");
        if (assignee != null)
        {
            var who = await FindPersonAsync(u, assignee);
            if (who != req.AssigneeUserId) { req.AssigneeUserId = who; changed.Add("assignee → " + (who == null ? "nobody" : await NameAsync(who.Value))); }
        }
        var priority = GetStr(args, "priority");
        if (priority != null)
        {
            var p = WorkRules.Priorities.FirstOrDefault(x => x.Equals(priority.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw new ToolInputException("Priority must be one of: " + string.Join(", ", WorkRules.Priorities) + ".");
            if (p != req.Priority) { req.Priority = p; changed.Add("priority → " + p); }
        }
        var due = GetStr(args, "due_date");
        if (due != null)
        {
            var value = IsNone(due) ? null : Date(due);
            if (value != req.DueDate) { req.DueDate = value; changed.Add("due date → " + (value ?? "none")); }
        }
        var title = GetStr(args, "title");
        if (title != null && title.Trim().Length > 0 && title.Trim() != req.Title) { req.Title = title.Trim(); changed.Add("title changed"); }
        var blocked = GetStr(args, "blocked_reason");
        if (blocked != null)
        {
            if (IsNone(blocked)) { if (req.IsBlocked) { req.IsBlocked = false; req.BlockedReason = null; changed.Add("unblocked"); } }
            else { req.IsBlocked = true; req.BlockedReason = blocked.Trim(); changed.Add("blocked: " + blocked.Trim()); }
        }
        if (changed.Count == 0) return BoardToolResult.Ok($"{d.Key} already looks like that. Nothing changed.");

        using (WorkOrigin.Use(WorkOrigin.Claude))
        {
            var saved = await _work.UpdateItemAsync(d.WorkItemId, req, u.UserId);
            if (!saved.Ok || saved.Data == null) return BoardToolResult.Fail(saved.Message ?? "Could not save the change.");
            await _mentions.TagTextAsync(d.WorkItemId, WorkMentionPlaces.Blocked, saved.Data.IsBlocked ? saved.Data.BlockedReason : null,
                saved.Data.IsBlocked ? null : new List<Guid>(), u.UserId);
            return BoardToolResult.Ok($"{saved.Data.Key} {saved.Data.Title}: " + string.Join("; ", changed) + ". Now in " + saved.Data.StatusName + ".");
        }
    }

    private async Task<BoardToolResult> AddCommentAsync(ConnectedUser u, JsonElement args)
    {
        var (_, summary) = await FindItemAsync(u, Need(args, "item"));
        var text = Need(args, "text").Trim();
        var wanted = new List<Guid>();
        var tagged = new List<string>();
        var names = GetStrings(args, "mention");
        if (names.Count > 0)
        {
            var taggable = (await _mentions.TaggableAsync(summary.WorkItemId, u.UserId)).ToHashSet();
            var people = (await _work.GetUsersAsync()).Where(p => taggable.Contains(p.UserId)).ToList();
            foreach (var n in names)
            {
                var person = MatchPerson(people, n, "can be tagged on this board");
                wanted.Add(person.UserId);
                tagged.Add(person.FullName);
                // A tag only counts when "@Their Name" is in the text (IWorkMentionService).
                if (text.IndexOf("@" + person.FullName, StringComparison.OrdinalIgnoreCase) < 0) text = "@" + person.FullName + " " + text;
            }
        }
        using (WorkOrigin.Use(WorkOrigin.Claude))
        {
            var r = await _work.AddCommentAsync(summary.WorkItemId, new AddWorkCommentRequest { Body = text, MentionUserIds = wanted }, u.UserId);
            if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "Could not add the comment.");
            await _mentions.TagCommentAsync(summary.WorkItemId, r.Data.CommentId, r.Data.Body, wanted, u.UserId);
            return BoardToolResult.Ok($"Comment added to {summary.Key}." + (tagged.Count > 0 ? " Tagged: " + string.Join(", ", tagged.Distinct()) + "." : ""));
        }
    }

    private async Task<BoardToolResult> CreateItemAsync(ConnectedUser u, JsonElement args)
    {
        var board = await FindBoardAsync(u, Need(args, "board"));
        var type = GetStr(args, "type");
        var itemType = type == null ? "Task" : WorkRules.ItemTypes.FirstOrDefault(t => t.Equals(type.Trim(), StringComparison.OrdinalIgnoreCase))
                       ?? throw new ToolInputException("Type must be one of: " + string.Join(", ", WorkRules.ItemTypes) + ".");
        var req = new CreateWorkItemRequest { ProjectId = board.ProjectId, ItemType = itemType, Title = Need(args, "title").Trim(), Description = GetStr(args, "description") };
        var assignee = GetStr(args, "assignee");
        if (assignee != null) req.AssigneeUserId = await FindPersonAsync(u, assignee);
        var priority = GetStr(args, "priority");
        if (priority != null)
            req.Priority = WorkRules.Priorities.FirstOrDefault(x => x.Equals(priority.Trim(), StringComparison.OrdinalIgnoreCase))
                           ?? throw new ToolInputException("Priority must be one of: " + string.Join(", ", WorkRules.Priorities) + ".");
        var due = GetStr(args, "due_date");
        if (due != null) req.DueDate = Date(due);
        var parent = GetStr(args, "parent");
        if (parent != null)
        {
            var (parentBoard, p) = await FindItemAsync(u, parent);
            if (parentBoard.ProjectId != board.ProjectId) throw new ToolInputException("The parent must be on the same board.");
            req.ParentId = p.WorkItemId;
        }
        using (WorkOrigin.Use(WorkOrigin.Claude))
        {
            var r = await _work.CreateItemAsync(req, u.UserId);
            if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "Could not add the item.");
            return BoardToolResult.Ok($"Added {r.Data.Key}: {r.Data.Title} ({r.Data.ItemType}) in {r.Data.StatusName}" +
                                      (r.Data.AssigneeName != null ? ", for " + r.Data.AssigneeName : "") + ".");
        }
    }

    private async Task<BoardToolResult> NotificationsAsync(ConnectedUser u, bool includeRead)
    {
        var all = await _mentions.GetNotificationsAsync(Actor(u));
        var list = all.Where(n => includeRead || !n.IsRead).OrderByDescending(n => n.CreatedAt).Take(50).ToList();
        if (list.Count == 0) return BoardToolResult.Ok(includeRead ? "No notifications." : "No unread notifications.");
        var sb = new StringBuilder();
        foreach (var n in list)
            sb.AppendLine($"- [{n.NotificationId}] {When(n.CreatedAt)} {n.ActorName} tagged you in {n.ItemKey} {n.ItemTitle} ({n.Place}){(n.IsRead ? "" : " · unread")}: {n.Text}");
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<BoardToolResult> MarkReadAsync(ConnectedUser u, JsonElement args)
    {
        var ids = new List<Guid>();
        foreach (var s in GetStrings(args, "notification_ids"))
            ids.Add(Guid.TryParse(s, out var g) ? g : throw new ToolInputException("Not a notification id: " + s));
        await _mentions.MarkNotificationsReadAsync(u.UserId, ids);
        return BoardToolResult.Ok(ids.Count == 0 ? "All notifications marked read." : $"{ids.Count} marked read.");
    }

    // ── Finding things ──────────────────────────────────────────────────────────────────────────

    private static WorkActor Actor(ConnectedUser u) => new WorkActor { UserId = u.UserId, SeesAllBoards = u.Permissions.Contains("work.members") };

    private async Task<List<WorkProjectDto>> OpenBoardsAsync(ConnectedUser u)
    {
        var closed = await _access.ClosedProjectIdsAsync(Actor(u));
        return (await _work.GetProjectsAsync()).Where(p => !p.IsArchived && !closed.Contains(p.ProjectId)).OrderBy(p => p.Name).ToList();
    }

    private async Task<WorkProjectDto> FindBoardAsync(ConnectedUser u, string text)
    {
        var boards = await OpenBoardsAsync(u);
        var t = text.Trim();
        var hit = boards.FirstOrDefault(b => b.Key.Equals(t, StringComparison.OrdinalIgnoreCase))
                  ?? boards.FirstOrDefault(b => b.Name.Equals(t, StringComparison.OrdinalIgnoreCase));
        if (hit == null)
        {
            var near = boards.Where(b => b.Name.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
            if (near.Count == 1) hit = near[0];
        }
        return hit ?? throw new ToolInputException($"No board you can open is called \"{t}\". Your boards: " +
                                                   (boards.Count == 0 ? "none" : string.Join(", ", boards.Select(b => $"{b.Name} ({b.Key})"))) + ".");
    }

    private async Task<(WorkProjectDto Board, WorkItemDto Item)> FindItemAsync(ConnectedUser u, string key)
    {
        var k = key.Trim().ToUpperInvariant();
        var dash = k.LastIndexOf('-');
        if (dash <= 0 || !int.TryParse(k.Substring(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            throw new ToolInputException($"\"{key}\" is not an item key. Keys look like CON-12.");
        var boards = await OpenBoardsAsync(u);
        var board = boards.FirstOrDefault(b => b.Key.Equals(k.Substring(0, dash), StringComparison.OrdinalIgnoreCase));
        // A board the person cannot open answers the same as one that does not exist (WorkController.Hidden).
        if (board == null) throw new ToolInputException($"Item {k} not found.");
        var items = await _work.GetItemsAsync(board.ProjectId);
        var item = items.Data?.FirstOrDefault(i => i.Number == number) ?? throw new ToolInputException($"Item {k} not found.");
        return (board, item);
    }

    private static WorkStatusDto FindStatus(WorkProjectDto board, string text)
    {
        var t = text.Trim();
        return board.Statuses.FirstOrDefault(s => s.Name.Equals(t, StringComparison.OrdinalIgnoreCase) || s.Key.Equals(t, StringComparison.OrdinalIgnoreCase))
               ?? throw new ToolInputException($"{board.Name} has no column \"{t}\". Its columns: " + string.Join(", ", board.Statuses.OrderBy(s => s.SortOrder).Select(s => s.Name)) + ".");
    }

    /// <summary>A person by name or email; 'me' is the caller; 'unassigned', 'none' or 'nobody' is null.</summary>
    private async Task<Guid?> FindPersonAsync(ConnectedUser u, string text)
    {
        var t = text.Trim();
        if (t.Equals("me", StringComparison.OrdinalIgnoreCase) || t.Equals("myself", StringComparison.OrdinalIgnoreCase)) return u.UserId;
        if (IsNone(t) || t.Equals("unassigned", StringComparison.OrdinalIgnoreCase) || t.Equals("nobody", StringComparison.OrdinalIgnoreCase)) return null;
        return MatchPerson(await _work.GetUsersAsync(), t, "is on the CMS").UserId;
    }

    private static WorkUserDto MatchPerson(List<WorkUserDto> people, string text, string where)
    {
        var t = text.Trim().TrimStart('@');
        var exact = people.Where(p => p.FullName.Equals(t, StringComparison.OrdinalIgnoreCase) || p.Email.Equals(t, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1) return exact[0];
        var near = people.Where(p => p.FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w.Equals(t, StringComparison.OrdinalIgnoreCase))
                                     || p.FullName.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        if (near.Count == 1) return near[0];
        if (near.Count > 1) throw new ToolInputException($"More than one person matches \"{t}\": " + string.Join(", ", near.Select(p => p.FullName)) + ". Which one?");
        throw new ToolInputException($"Nobody called \"{t}\" {where}.");
    }

    private async Task<string> NameAsync(Guid id) => (await _work.GetUsersAsync()).FirstOrDefault(p => p.UserId == id)?.FullName ?? "someone";

    // ── Text ────────────────────────────────────────────────────────────────────────────────────

    private static readonly string[] PriorityOrder = { "Highest", "High", "Medium", "Low", "Lowest" };

    /// <summary>Overdue first, then by due date, then by priority; undated items last.</summary>
    private static IEnumerable<WorkItemDto> Urgent(IEnumerable<WorkItemDto> items) => items
        .OrderBy(i => i.DueDate == null ? 1 : 0)
        .ThenBy(i => i.DueDate)
        .ThenBy(i => PriorityRank(i.Priority))
        .ThenBy(i => i.Key, StringComparer.Ordinal);

    private static int PriorityRank(string priority)
    {
        var p = Array.IndexOf(PriorityOrder, priority);
        return p < 0 ? 9 : p;
    }

    private static string Line(WorkItemDto i, bool showAssignee)
    {
        var parts = new List<string> { i.Key, i.Title, i.StatusName, i.Priority };
        if (i.DueDate != null) parts.Add("due " + DueText(i.DueDate, i.StatusCategory));
        if (showAssignee) parts.Add(i.AssigneeName ?? "unassigned");
        if (i.IsBlocked) parts.Add("BLOCKED");
        return "- " + string.Join(" · ", parts);
    }

    private static DateTime Today() => DateTime.UtcNow.AddHours(5.5).Date;

    private static string DueText(string due, string category)
    {
        if (!DateTime.TryParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return due;
        var text = d.ToString("ddd d MMM", CultureInfo.InvariantCulture);
        if (category == WorkRules.DoneCategory) return text;
        var days = (d - Today()).Days;
        return days < 0 ? text + $" (overdue by {-days} day{(days == -1 ? "" : "s")})" : days == 0 ? text + " (today)" : text;
    }

    private static string When(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).AddHours(5.5).ToString("d MMM, h:mm tt", CultureInfo.InvariantCulture);

    private static string Date(string text)
    {
        var t = text.Trim();
        if (DateTime.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        throw new ToolInputException($"\"{t}\" is not a date. Use yyyy-MM-dd, e.g. {Today():yyyy-MM-dd}.");
    }

    private static bool IsNone(string t) => t.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) || t.Trim().Length == 0;

    // ── Arguments ───────────────────────────────────────────────────────────────────────────────

    private sealed class ToolInputException : Exception
    {
        public ToolInputException(string message) : base(message) { }
    }

    private static string? GetStr(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Need(JsonElement args, string name)
    {
        var v = GetStr(args, name);
        return string.IsNullOrWhiteSpace(v) ? throw new ToolInputException($"{name} is needed.") : v;
    }

    private static bool GetBool(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static List<string> GetStrings(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v)) return new List<string>();
        if (v.ValueKind == JsonValueKind.String) return new List<string> { v.GetString()! };
        if (v.ValueKind != JsonValueKind.Array) return new List<string>();
        return v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(s => s.Trim().Length > 0).ToList();
    }

    private static JsonObject Str(string description) => new JsonObject { ["type"] = "string", ["description"] = description };
    private static JsonObject Bool(string description) => new JsonObject { ["type"] = "boolean", ["description"] = description };

    private static BoardTool Tool(string name, string title, string description, bool readOnly, params (string Name, JsonObject Schema, bool Required)[] props)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var p in props)
        {
            // A schema shared between tools (one 'from' field for every Google tool, say) is copied, since a JSON node can have only one parent.
            properties[p.Name] = p.Schema.Parent is null ? p.Schema : p.Schema.DeepClone();
            if (p.Required) required.Add(p.Name);
        }
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        if (required.Count > 0) schema["required"] = required;
        return new BoardTool { Name = name, Title = title, Description = description, InputSchema = schema, ReadOnly = readOnly };
    }
}
