#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Xunit;

// Claude on the Daily Work Board: the sign-in rules (which apps may get a code, PKCE, what the Connect page
// promises) and the board tools Claude calls, acting as one person with that person's permissions.
public class ClaudeConnectorTests
{
    // ── Sign-in rules ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Only_Claude_or_the_persons_own_computer_can_be_sent_a_code()
    {
        Assert.True(ClaudeConnectRules.RedirectAllowed("https://claude.ai/api/mcp/auth_callback"));
        Assert.True(ClaudeConnectRules.RedirectAllowed("https://claude.com/api/mcp/auth_callback"));
        Assert.True(ClaudeConnectRules.RedirectAllowed("http://localhost:33418/callback"));
        Assert.True(ClaudeConnectRules.RedirectAllowed("http://127.0.0.1:5000/cb"));
        Assert.False(ClaudeConnectRules.RedirectAllowed("http://claude.ai/api/mcp/auth_callback"));      // not https
        Assert.False(ClaudeConnectRules.RedirectAllowed("https://evil.example.com/cb"));
        Assert.False(ClaudeConnectRules.RedirectAllowed("https://claude.ai.evil.com/cb"));
        Assert.False(ClaudeConnectRules.RedirectAllowed("https://claude.ai/cb#x"));
        Assert.False(ClaudeConnectRules.RedirectAllowed("https://user@claude.ai/cb"));
        Assert.False(ClaudeConnectRules.RedirectAllowed("not a url"));
        Assert.True(ClaudeConnectRules.RedirectAllowed("https://cms.example.org/cb", new[] { "example.org" }));
    }

    [Fact]
    public void Pkce_needs_the_verifier_that_made_the_challenge()
    {
        const string verifier = "bmV4ZWFnbGUtdGVzdC12ZXJpZmllci0wMTIzNDU2Nzg5LWFiY2RlZmdoaWo";
        const string challenge = "wI6p3SXwBBurSVewExgvh_SoV_j_xuooabHcHan3zjM";
        Assert.True(ClaudeConnectRules.PkceMatches(verifier, challenge));
        Assert.False(ClaudeConnectRules.PkceMatches(verifier + "x", challenge));
        Assert.False(ClaudeConnectRules.PkceMatches("short", challenge));
        Assert.False(ClaudeConnectRules.PkceMatches(null, challenge));
        Assert.True(ClaudeConnectRules.ChallengeLooksRight(challenge, "S256"));
        Assert.True(ClaudeConnectRules.ChallengeLooksRight(challenge, null));
        Assert.False(ClaudeConnectRules.ChallengeLooksRight(challenge, "plain"));
        Assert.False(ClaudeConnectRules.ChallengeLooksRight("abc", "S256"));
    }

    [Fact]
    public void Tokens_are_random_and_only_their_hash_is_kept()
    {
        var a = ClaudeConnectRules.NewSecret("nxa_");
        var b = ClaudeConnectRules.NewSecret("nxa_");
        Assert.NotEqual(a, b);
        Assert.StartsWith("nxa_", a);
        Assert.Equal(64, ClaudeConnectRules.Hash(a).Length);
        Assert.Equal(ClaudeConnectRules.Hash(a), ClaudeConnectRules.Hash(a));
        Assert.Equal("nxa_x", ClaudeConnectRules.BearerToken("Bearer nxa_x"));
        Assert.Null(ClaudeConnectRules.BearerToken("Basic abc"));
        Assert.Equal("https://claude.ai/cb?code=c%2B1&state=s%201", ClaudeConnectRules.WithCode("https://claude.ai/cb", "c+1", "s 1"));
        Assert.Equal("https://claude.ai/cb?a=1&code=c", ClaudeConnectRules.WithCode("https://claude.ai/cb?a=1", "c", null));
    }

    [Fact]
    public void The_Connect_page_promises_only_what_the_role_allows()
    {
        var (can, never) = ClaudeConnectRules.Describe(new HashSet<string> { "work.view", "work.claude" }, new[] { "Content" });
        Assert.Contains(can, c => c.Contains("Content"));
        Assert.Contains(never, n => n.StartsWith("Change anything"));
        Assert.Contains(never, n => n.StartsWith("Copy out whole boards"));
        Assert.Contains(never, n => n.StartsWith("Delete"));

        var (can2, never2) = ClaudeConnectRules.Describe(new HashSet<string> { "work.view", "work.edit", "work.export", "work.claude" }, new string[0]);
        Assert.Contains(can2, c => c.StartsWith("Change an item"));
        Assert.DoesNotContain(never2, n => n.StartsWith("Copy out"));
        Assert.Contains(never2, n => n.StartsWith("Delete"));
    }

    // ── The board tools ─────────────────────────────────────────────────────────────────────────

    private static readonly Guid Aquib = Guid.NewGuid();
    private static readonly Guid Tasquil = Guid.NewGuid();
    private static readonly Guid Asha = Guid.NewGuid();

    private static ConnectedUser Person(Guid id, string name, params string[] perms) =>
        new ConnectedUser { ConnectionId = Guid.NewGuid(), UserId = id, FullName = name, Permissions = new HashSet<string>(perms.Concat(new[] { "work.view", "work.claude" })) };

    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement;
    private static JsonElement None => JsonDocument.Parse("{}").RootElement;

    private static (WorkBoardTools Tools, FakeWork Work, FakeMentions Mentions, FakeAccess Access) Board()
    {
        var work = new FakeWork();
        var mentions = new FakeMentions(work);
        var access = new FakeAccess();
        return (new WorkBoardTools(work, access, mentions), work, mentions, access);
    }

    [Fact]
    public void Edit_tools_are_offered_only_with_work_edit_and_there_is_never_a_delete_tool()
    {
        var viewer = WorkBoardTools.List(Person(Aquib, "Aquib Hussain")).Select(t => t.Name).ToList();
        Assert.DoesNotContain(viewer, n => n == "update_item" || n == "add_comment" || n == "create_item");
        var editor = WorkBoardTools.List(Person(Aquib, "Aquib Hussain", "work.edit", "work.delete")).Select(t => t.Name).ToList();
        Assert.Contains("update_item", editor);
        Assert.Contains("add_comment", editor);
        Assert.DoesNotContain(editor, n => n.Contains("delete"));
        Assert.All(WorkBoardTools.List(Person(Aquib, "Aquib Hussain", "work.edit")), t => Assert.Equal("object", t.InputSchema["type"]!.GetValue<string>()));
    }

    [Fact]
    public async Task My_items_lists_what_is_mine_and_open_overdue_first()
    {
        var (tools, work, _, _) = Board();
        work.Item("CON", 1, "Write the Piles article", "InProgress", Aquib, due: "2020-01-01");
        work.Item("CON", 2, "Someone else's", "ToDo", Tasquil);
        work.Item("CON", 3, "Already done", "Done", Aquib);
        work.Item("DD", 1, "Check the Purnea doctors", "ToDo", Aquib, due: "2999-01-01");
        var r = await tools.CallAsync(Person(Aquib, "Aquib Hussain"), "my_items", None);
        Assert.False(r.IsError, r.Text);
        Assert.Contains("2 items assigned to you", r.Text);
        Assert.True(r.Text.IndexOf("CON-1") < r.Text.IndexOf("DD-1"), r.Text);
        Assert.Contains("overdue", r.Text);
        Assert.False(r.Text.Contains("CON-2") || r.Text.Contains("CON-3"), r.Text);
    }

    [Fact]
    public async Task Without_export_a_board_list_shows_only_your_own_items()
    {
        var (tools, work, _, _) = Board();
        work.Item("CON", 1, "Mine", "ToDo", Aquib);
        work.Item("CON", 2, "Tasquil's", "ToDo", Tasquil);
        var limited = await tools.CallAsync(Person(Aquib, "Aquib Hussain"), "board_items", Args(new { board = "Content" }));
        Assert.Contains("only yours", limited.Text);
        Assert.Contains("CON-1", limited.Text);
        Assert.False(limited.Text.Contains("CON-2"), limited.Text);

        var full = await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.export"), "board_items", Args(new { board = "con" }));
        Assert.Contains("CON-2", full.Text);
        var filtered = await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.export"), "board_items", Args(new { board = "CON", assignee = "Tasquil" }));
        Assert.Contains("CON-2", filtered.Text);
        Assert.False(filtered.Text.Contains("CON-1"), filtered.Text);
    }

    [Fact]
    public async Task A_board_the_person_cannot_open_answers_not_found()
    {
        var (tools, work, _, access) = Board();
        work.Item("HR", 1, "Salaries", "ToDo", Asha);
        access.Closed.Add(work.Boards.Single(b => b.Key == "HR").ProjectId);
        var r = await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.edit", "work.export"), "get_item", Args(new { item = "HR-1" }));
        Assert.True(r.IsError);
        Assert.Contains("not found", r.Text);
        var boards = await tools.CallAsync(Person(Aquib, "Aquib Hussain"), "list_boards", None);
        Assert.False(boards.Text.Contains("HR"), boards.Text);
        var u = await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.edit"), "update_item", Args(new { item = "HR-1", status = "Done" }));
        Assert.True(u.IsError);
        Assert.Equal(0, work.Updates.Count);
    }

    [Fact]
    public async Task Update_changes_only_what_is_given_as_the_person_marked_via_Claude()
    {
        var (tools, work, _, _) = Board();
        var item = work.Item("CON", 7, "Health Wiki links", "InProgress", null, due: "2026-12-20", priority: "High");
        var r = await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.edit"), "update_item", Args(new { item = "con-7", status = "review", assignee = "me" }));
        Assert.False(r.IsError, r.Text);
        var (id, req, actor, via) = Assert.Single(work.Updates);
        Assert.Equal(item.WorkItemId, id);
        Assert.Equal("Review", req.Status);
        Assert.Equal((Guid?)Aquib, req.AssigneeUserId);
        Assert.Equal("High", req.Priority);
        Assert.Equal("2026-12-20", req.DueDate);
        Assert.Equal("Health Wiki links", req.Title);
        Assert.Equal((Guid?)Aquib, actor);
        Assert.Equal("claude", via);
        Assert.Null(WorkOrigin.Via);
        Assert.Contains("column → Review", r.Text);
    }

    [Fact]
    public async Task Bad_input_gets_a_plain_answer_and_changes_nothing()
    {
        var (tools, work, _, _) = Board();
        work.Item("CON", 1, "A", "ToDo", Aquib);
        var me = Person(Aquib, "Aquib Hussain", "work.edit");
        Assert.Contains("no column", (await tools.CallAsync(me, "update_item", Args(new { item = "CON-1", status = "Shipped" }))).Text);
        Assert.Contains("Priority must be", (await tools.CallAsync(me, "update_item", Args(new { item = "CON-1", priority = "Urgent" }))).Text);
        Assert.Contains("not a date", (await tools.CallAsync(me, "update_item", Args(new { item = "CON-1", due_date = "next friday" }))).Text);
        Assert.Contains("Nobody called", (await tools.CallAsync(me, "update_item", Args(new { item = "CON-1", assignee = "Zoya" }))).Text);
        Assert.Contains("not an item key", (await tools.CallAsync(me, "get_item", Args(new { item = "piles" }))).Text);
        Assert.Contains("Nothing changed", (await tools.CallAsync(me, "update_item", Args(new { item = "CON-1", status = "To Do" }))).Text);
        Assert.Equal(0, work.Updates.Count);
    }

    [Fact]
    public async Task Without_work_edit_nothing_can_be_changed_even_when_asked_directly()
    {
        var (tools, work, _, _) = Board();
        work.Item("CON", 1, "A", "ToDo", Aquib);
        var viewer = Person(Aquib, "Aquib Hussain");
        Assert.True((await tools.CallAsync(viewer, "update_item", Args(new { item = "CON-1", status = "Done" }))).IsError);
        Assert.True((await tools.CallAsync(viewer, "add_comment", Args(new { item = "CON-1", text = "hi" }))).IsError);
        Assert.True((await tools.CallAsync(viewer, "create_item", Args(new { board = "CON", title = "x" }))).IsError);
        Assert.True((await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.edit", "work.delete"), "delete_item", Args(new { item = "CON-1" }))).IsError);
        Assert.Equal(0, work.Updates.Count);
        Assert.Equal(0, work.Comments.Count);
    }

    [Fact]
    public async Task A_comment_tags_people_by_name_and_says_so_in_the_text()
    {
        var (tools, work, mentions, _) = Board();
        var item = work.Item("CON", 4, "Wiki", "Review", Aquib);
        var r = await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.edit"), "add_comment",
            Args(new { item = "CON-4", text = "Links are live, please check.", mention = new[] { "tasquil" } }));
        Assert.False(r.IsError, r.Text);
        var (id, body, ids, via) = Assert.Single(work.Comments);
        Assert.Equal(item.WorkItemId, id);
        Assert.StartsWith("@Tasquil Noori ", body);
        Assert.Equal(new List<Guid> { Tasquil }, ids);
        Assert.Equal("claude", via);
        Assert.Equal(1, mentions.Tagged.Count);
        Assert.Contains("Tagged: Tasquil Noori", r.Text);
    }

    [Fact]
    public async Task A_new_item_goes_on_the_named_board_as_the_person()
    {
        var (tools, work, _, _) = Board();
        work.Item("CON", 1, "Epic", "ToDo", null, type: "Epic");
        var r = await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.edit"), "create_item",
            Args(new { board = "Content", title = "Kidney stone article", type = "story", assignee = "Asha", priority = "low", due_date = "2026-12-31", parent = "CON-1" }));
        Assert.False(r.IsError, r.Text);
        var (req, actor, via) = Assert.Single(work.Created);
        Assert.Equal("Story", req.ItemType);
        Assert.Equal("Low", req.Priority);
        Assert.Equal((Guid?)Asha, req.AssigneeUserId);
        Assert.Equal("2026-12-31", req.DueDate);
        Assert.NotNull(req.ParentId);
        Assert.Equal((Guid?)Aquib, actor);
        Assert.Equal("claude", via);
        Assert.Contains("Added CON-2", r.Text);
        Assert.Contains("Type must be", (await tools.CallAsync(Person(Aquib, "Aquib Hussain", "work.edit"), "create_item", Args(new { board = "CON", title = "x", type = "Chore" }))).Text);
    }

    [Fact]
    public async Task Whoami_says_who_and_what_they_may_do()
    {
        var (tools, work, _, _) = Board();
        work.Item("CON", 1, "A", "ToDo", Aquib);
        var r = await tools.CallAsync(Person(Aquib, "Aquib Hussain"), "whoami", None);
        Assert.Contains("You are Aquib Hussain", r.Text);
        Assert.Contains("Content (CON)", r.Text);
        Assert.Contains("look but not change", r.Text);
        Assert.Contains("only your own items", r.Text);
    }

    // ── Fakes ───────────────────────────────────────────────────────────────────────────────────

    public sealed class FakeAccess : IWorkAccessService
    {
        public HashSet<Guid> Closed = new HashSet<Guid>();
        public Task<HashSet<Guid>> ClosedProjectIdsAsync(WorkActor actor) => Task.FromResult(new HashSet<Guid>(Closed));
        public Task<bool> CanOpenProjectAsync(Guid projectId, WorkActor actor) => Task.FromResult(!Closed.Contains(projectId));
        public Task<bool> CanOpenItemAsync(Guid workItemId, WorkActor actor) => Task.FromResult(true);
        public Task<bool> CanOpenStatusAsync(Guid statusId, WorkActor actor) => Task.FromResult(true);
        public Task<bool> CanOpenCommentAsync(Guid commentId, WorkActor actor) => Task.FromResult(true);
        public Task<WorkResult<WorkProjectAccessDto>> GetAccessAsync(Guid projectId) => throw new NotImplementedException();
        public Task<WorkResult<WorkProjectAccessDto>> SaveAccessAsync(Guid projectId, SaveWorkProjectAccessRequest request, Guid? actorUserId) => throw new NotImplementedException();
    }

    public sealed class FakeMentions : IWorkMentionService
    {
        private readonly FakeWork _work;
        public List<(Guid Item, List<Guid> Ids)> Tagged = new List<(Guid, List<Guid>)>();
        public FakeMentions(FakeWork work) => _work = work;
        public Task<List<Guid>> TaggableAsync(Guid workItemId, Guid? me) => Task.FromResult(_work.People.Select(p => p.UserId).Where(id => id != me).ToList());
        public Task<List<Guid>> TagCommentAsync(Guid workItemId, Guid commentId, string body, List<Guid>? wanted, Guid? actor)
        {
            Tagged.Add((workItemId, wanted ?? new List<Guid>()));
            return Task.FromResult(wanted ?? new List<Guid>());
        }
        public Task TagTextAsync(Guid workItemId, string place, string? text, List<Guid>? wanted, Guid? actor) => Task.CompletedTask;
        public Task FillAsync(WorkItemDetailDto item) => Task.CompletedTask;
        public Task CommentRemovedAsync(Guid commentId) => Task.CompletedTask;
        public Task<List<WorkItemNotificationDto>> GetNotificationsAsync(WorkActor actor) => Task.FromResult(new List<WorkItemNotificationDto>());
        public Task MarkNotificationsReadAsync(Guid userId, List<Guid> notificationIds) => Task.CompletedTask;
    }

    public sealed class FakeWork : IWorkService
    {
        public List<WorkProjectDto> Boards = new List<WorkProjectDto>();
        public List<WorkItemDto> Items = new List<WorkItemDto>();
        public List<WorkUserDto> People = new List<WorkUserDto>
        {
            new WorkUserDto { UserId = Aquib, FullName = "Aquib Hussain", Email = "aquib@nexeagle.com" },
            new WorkUserDto { UserId = Tasquil, FullName = "Tasquil Noori", Email = "tasquil@nexeagle.com" },
            new WorkUserDto { UserId = Asha, FullName = "Asha Rao", Email = "asha@nexeagle.com" },
        };
        public List<(Guid Id, UpdateWorkItemRequest Req, Guid? Actor, string? Via)> Updates = new List<(Guid, UpdateWorkItemRequest, Guid?, string?)>();
        public List<(Guid Id, string Body, List<Guid> Ids, string? Via)> Comments = new List<(Guid, string, List<Guid>, string?)>();
        public List<(CreateWorkItemRequest Req, Guid? Actor, string? Via)> Created = new List<(CreateWorkItemRequest, Guid?, string?)>();

        private static readonly (string Key, string Name, string Cat)[] Columns =
            { ("ToDo", "To Do", "ToDo"), ("InProgress", "In Progress", "InProgress"), ("Review", "Review", "InProgress"), ("Done", "Done", "Done") };

        private WorkProjectDto BoardFor(string key)
        {
            var b = Boards.FirstOrDefault(x => x.Key == key);
            if (b != null) return b;
            var names = new Dictionary<string, string> { ["CON"] = "Content", ["DD"] = "Doctor Dekho", ["HR"] = "People" };
            b = new WorkProjectDto
            {
                ProjectId = Guid.NewGuid(), Key = key, Name = names.TryGetValue(key, out var n) ? n : key,
                Statuses = Columns.Select((c, i) => new WorkStatusDto { StatusId = Guid.NewGuid(), Key = c.Key, Name = c.Name, Category = c.Cat, SortOrder = i }).ToList(),
            };
            Boards.Add(b);
            return b;
        }

        public WorkItemDto Item(string board, int number, string title, string status, Guid? assignee, string? due = null, string priority = "Medium", string type = "Task")
        {
            var b = BoardFor(board);
            var col = b.Statuses.Single(s => s.Key == status);
            var item = new WorkItemDto
            {
                WorkItemId = Guid.NewGuid(), ProjectId = b.ProjectId, Key = board + "-" + number, Number = number, ItemType = type, Title = title,
                Status = col.Key, StatusName = col.Name, StatusCategory = col.Category, Priority = priority, AssigneeUserId = assignee,
                AssigneeName = People.FirstOrDefault(p => p.UserId == assignee)?.FullName, DueDate = due,
            };
            Items.Add(item);
            return item;
        }

        public Task<List<WorkProjectDto>> GetProjectsAsync() => Task.FromResult(Boards.ToList());
        public Task<List<WorkUserDto>> GetUsersAsync() => Task.FromResult(People.ToList());
        public Task<WorkResult<List<WorkItemDto>>> GetItemsAsync(Guid projectId) =>
            Task.FromResult(WorkResult<List<WorkItemDto>>.Success(Items.Where(i => i.ProjectId == projectId).ToList()));

        public Task<WorkResult<WorkItemDetailDto>> GetItemAsync(Guid workItemId)
        {
            var i = Items.Single(x => x.WorkItemId == workItemId);
            return Task.FromResult(WorkResult<WorkItemDetailDto>.Success(Detail(i)));
        }

        private static WorkItemDetailDto Detail(WorkItemDto i) => new WorkItemDetailDto
        {
            WorkItemId = i.WorkItemId, ProjectId = i.ProjectId, Key = i.Key, Number = i.Number, ItemType = i.ItemType, Title = i.Title,
            Status = i.Status, StatusName = i.StatusName, StatusCategory = i.StatusCategory, Priority = i.Priority,
            AssigneeUserId = i.AssigneeUserId, AssigneeName = i.AssigneeName, DueDate = i.DueDate,
        };

        public Task<WorkResult<WorkItemDetailDto>> UpdateItemAsync(Guid workItemId, UpdateWorkItemRequest request, Guid? actorUserId)
        {
            Updates.Add((workItemId, request, actorUserId, WorkOrigin.Via));
            var i = Items.Single(x => x.WorkItemId == workItemId);
            var col = Boards.Single(b => b.ProjectId == i.ProjectId).Statuses.Single(s => s.Key == request.Status);
            i.Status = col.Key; i.StatusName = col.Name; i.StatusCategory = col.Category;
            return Task.FromResult(WorkResult<WorkItemDetailDto>.Success(Detail(i)));
        }

        public Task<WorkResult<WorkItemDetailDto>> CreateItemAsync(CreateWorkItemRequest request, Guid? actorUserId)
        {
            Created.Add((request, actorUserId, WorkOrigin.Via));
            var b = Boards.Single(x => x.ProjectId == request.ProjectId);
            var n = Items.Where(i => i.ProjectId == b.ProjectId).Select(i => i.Number).DefaultIfEmpty(0).Max() + 1;
            var item = Item(b.Key, n, request.Title, "ToDo", request.AssigneeUserId, request.DueDate, request.Priority ?? "Medium", request.ItemType);
            return Task.FromResult(WorkResult<WorkItemDetailDto>.Success(Detail(item)));
        }

        public Task<WorkResult<WorkCommentDto>> AddCommentAsync(Guid workItemId, AddWorkCommentRequest request, Guid? actorUserId)
        {
            Comments.Add((workItemId, request.Body, request.MentionUserIds ?? new List<Guid>(), WorkOrigin.Via));
            return Task.FromResult(WorkResult<WorkCommentDto>.Success(new WorkCommentDto { CommentId = Guid.NewGuid(), Body = request.Body, AuthorUserId = actorUserId }));
        }

        public Task<WorkResult<WorkProjectDto>> CreateProjectAsync(CreateWorkProjectRequest request, Guid? actorUserId) => throw new NotImplementedException();
        public Task<WorkResult<WorkStatusDto>> AddStatusAsync(Guid projectId, SaveWorkStatusRequest request) => throw new NotImplementedException();
        public Task<WorkResult<WorkStatusDto>> UpdateStatusAsync(Guid statusId, SaveWorkStatusRequest request) => throw new NotImplementedException();
        public Task<WorkResult<List<WorkStatusDto>>> ReorderStatusesAsync(Guid projectId, ReorderWorkStatusesRequest request) => throw new NotImplementedException();
        public Task<WorkResult<bool>> DeleteStatusAsync(Guid statusId, string? moveToKey) => throw new NotImplementedException();
        public Task<WorkResult<bool>> DeleteItemAsync(Guid workItemId, Guid? actorUserId) => throw new NotImplementedException();
        public Task<WorkResult<bool>> DeleteCommentAsync(Guid commentId, Guid? actorUserId, bool canManage) => throw new NotImplementedException();
    }
}
