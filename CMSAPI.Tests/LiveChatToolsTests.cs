#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Xunit;

// The nexeagle.com live chat in the Claude connector: only Live Support people see it, and replies go out as Vita.
public class LiveChatToolsTests
{
    private sealed class FakeChat : ILiveChatService
    {
        public readonly List<(Guid Id, string Text, string By)> Sent = new();
        public bool TakenOver;
        public Task<List<LiveChatSummaryDto>> ChatsAsync(bool waitingOnly, int limit, CancellationToken ct = default) =>
            Task.FromResult(new List<LiveChatSummaryDto> { new() { SessionId = Guid.NewGuid(), VisitorName = "Example visitor", LastFrom = "Visitor", LastText = "Do you work in Purnea?", WaitingForAnswer = true } });
        public Task<WorkResult<LiveChatDto>> ChatAsync(Guid sessionId, CancellationToken ct = default) =>
            Task.FromResult(WorkResult<LiveChatDto>.Success(new LiveChatDto { SessionId = sessionId }));
        public Task<WorkResult<LiveChatMessageDto>> ReplyAsVitaAsync(ConnectedUser u, Guid sessionId, string text, CancellationToken ct = default)
        {
            if (TakenOver) return Task.FromResult(WorkResult<LiveChatMessageDto>.Fail(409, "A person on the team has taken this chat over."));
            Sent.Add((sessionId, text, u.FullName));
            return Task.FromResult(WorkResult<LiveChatMessageDto>.Success(new LiveChatMessageDto { From = "Vita", Text = text }, "Sent."));
        }
    }

    private static ConnectedUser Person(params string[] p) => new() { UserId = Guid.NewGuid(), FullName = "Tasquil", Permissions = new HashSet<string>(p) };
    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    [Fact]
    public async Task Only_live_support_people_get_the_chat_tools()
    {
        var chat = new FakeChat();
        var tools = new LiveChatTools(chat);
        Assert.Empty(tools.List(Person("work.view")));
        Assert.Equal(new[] { "live_chats", "live_chat", "live_chat_reply" }, tools.List(Person("live-support.view")).Select(t => t.Name));
        Assert.True((await tools.CallAsync(Person("work.view"), "live_chat_reply", Args(new { id = Guid.NewGuid(), text = "Hello" }))).IsError);
        Assert.Empty(chat.Sent);
    }

    [Fact]
    public async Task Replies_go_out_as_Vita_and_stop_once_the_team_takes_over()
    {
        var chat = new FakeChat();
        var tools = new LiveChatTools(chat);
        var u = Person("live-support.view");
        Assert.Contains("Do you work in Purnea?", (await tools.CallAsync(u, "live_chats", Args(new { }))).Text);
        var id = Guid.NewGuid();
        var sent = await tools.CallAsync(u, "live_chat_reply", Args(new { id, text = "Yes, NexEagle runs at hospitals in Purnea." }));
        Assert.False(sent.IsError);
        Assert.Equal((id, "Yes, NexEagle runs at hospitals in Purnea.", "Tasquil"), chat.Sent.Single());
        chat.TakenOver = true;
        Assert.True((await tools.CallAsync(u, "live_chat_reply", Args(new { id, text = "Anything else?" }))).IsError);
        Assert.True((await tools.CallAsync(u, "live_chat_reply", Args(new { id = "not-an-id", text = "Hi" }))).IsError);
        Assert.Contains("AI", ClaudeConnectRules.Areas(new HashSet<string> { "live-support.view" }).Single());
    }
}
