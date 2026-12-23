using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Data;
using CMSAPI.Domain.Entities;
using CMSAPI.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Services;

/// <summary>
/// The website's live chat for Claude (LiveChatTools, live-support.view). Claude reads chats and replies as
/// "Vita" (SenderType Vita, shown to the visitor as an AI assistant), under the team member who asked it:
/// SenderId "claude:{their name}". The reply reaches the visitor and the Live Support page at once, as an
/// agent's would. Once a person on the team has replied in a chat (SenderType Agent), Vita stays out of it.
/// </summary>
public class LiveChatService : ILiveChatService
{
    public const string VitaSender = "Vita";
    public const int MaxReply = 1200;

    private readonly AppDbContext _db;
    private readonly IHubContext<ChatHub> _hub;

    public LiveChatService(AppDbContext db, IHubContext<ChatHub> hub)
    {
        _db = db;
        _hub = hub;
    }

    private static string From(string senderType) => senderType switch { "Guest" => "Visitor", "Agent" => "Team", _ => "Vita" };

    public async Task<List<LiveChatSummaryDto>> ChatsAsync(bool waitingOnly, int limit, CancellationToken ct = default)
    {
        var rows = await _db.SupportSessions.AsNoTracking()
            .Where(s => s.Status == "Active" && s.Messages.Any())
            .Select(s => new
            {
                Session = s,
                Last = s.Messages.OrderByDescending(m => m.SentAt).Select(m => new { m.SenderType, m.MessageText, m.SentAt }).First(),
                TakenOver = s.Messages.Any(m => m.SenderType == "Agent"),
            })
            .OrderByDescending(x => x.Last.SentAt)
            .Take(200)
            .ToListAsync(ct);

        return rows
            .Select(x => new LiveChatSummaryDto
            {
                SessionId = x.Session.SessionId, VisitorName = x.Session.GuestName, VisitorEmail = x.Session.GuestEmail, StartedAtUtc = x.Session.StartedAt,
                LastFrom = From(x.Last.SenderType), LastText = x.Last.MessageText.Length > 300 ? x.Last.MessageText[..300] + "…" : x.Last.MessageText,
                LastAtUtc = x.Last.SentAt, WaitingForAnswer = x.Last.SenderType == "Guest", TakenOverByTeam = x.TakenOver,
                VisitorOnline = ChatHub.IsGuestOnline(x.Session.SessionId),
            })
            .Where(c => !waitingOnly || (c.WaitingForAnswer && !c.TakenOverByTeam))
            .OrderByDescending(c => c.WaitingForAnswer).ThenBy(c => c.WaitingForAnswer ? c.LastAtUtc : DateTime.MaxValue).ThenByDescending(c => c.LastAtUtc)
            .Take(Math.Clamp(limit, 1, 50))
            .ToList();
    }

    public async Task<WorkResult<LiveChatDto>> ChatAsync(Guid sessionId, CancellationToken ct = default)
    {
        var s = await _db.SupportSessions.AsNoTracking().FirstOrDefaultAsync(x => x.SessionId == sessionId, ct);
        if (s == null) return WorkResult<LiveChatDto>.Fail(404, "That chat was not found.");
        var msgs = await _db.SupportMessages.AsNoTracking().Where(m => m.SessionId == sessionId)
            .OrderByDescending(m => m.SentAt).Take(100).OrderBy(m => m.SentAt).ToListAsync(ct);
        var last = msgs.LastOrDefault();
        return WorkResult<LiveChatDto>.Success(new LiveChatDto
        {
            SessionId = s.SessionId, VisitorName = s.GuestName, VisitorEmail = s.GuestEmail, StartedAtUtc = s.StartedAt, Status = s.Status,
            LastFrom = last == null ? "" : From(last.SenderType), LastText = last?.MessageText ?? "", LastAtUtc = last?.SentAt ?? s.StartedAt,
            WaitingForAnswer = last?.SenderType == "Guest", TakenOverByTeam = msgs.Any(m => m.SenderType == "Agent"),
            VisitorOnline = ChatHub.IsGuestOnline(s.SessionId),
            Messages = msgs.Select(m => new LiveChatMessageDto { MessageId = m.MessageId, From = From(m.SenderType), Text = m.MessageText, SentAtUtc = m.SentAt }).ToList(),
        });
    }

    public async Task<WorkResult<LiveChatMessageDto>> ReplyAsVitaAsync(ConnectedUser u, Guid sessionId, string text, CancellationToken ct = default)
    {
        text = (text ?? string.Empty).Trim();
        if (text.Length == 0) return WorkResult<LiveChatMessageDto>.Fail(400, "Write the reply first.");
        if (text.Length > MaxReply) return WorkResult<LiveChatMessageDto>.Fail(400, $"Keep a chat reply under {MaxReply} characters: two or three short paragraphs at most.");

        var session = await _db.SupportSessions.FirstOrDefaultAsync(s => s.SessionId == sessionId, ct);
        if (session == null) return WorkResult<LiveChatMessageDto>.Fail(404, "That chat was not found.");
        if (session.Status != "Active") return WorkResult<LiveChatMessageDto>.Fail(409, "This chat has ended; the visitor can no longer see replies.");
        if (await _db.SupportMessages.AnyAsync(m => m.SessionId == sessionId && m.SenderType == "Agent", ct))
            return WorkResult<LiveChatMessageDto>.Fail(409, "A person on the team has taken this chat over, so Vita does not reply here. Leave it to them.");

        var hadMessages = await _db.SupportMessages.AnyAsync(m => m.SessionId == sessionId, ct);
        var name = string.IsNullOrWhiteSpace(u.FullName) ? "team" : u.FullName.Trim();
        var msg = new SupportMessage
        {
            SessionId = sessionId, MessageText = text, SenderType = VitaSender,
            SenderId = ("claude:" + name).Length > 100 ? ("claude:" + name)[..100] : "claude:" + name,
            SentAt = DateTime.UtcNow,
        };
        _db.SupportMessages.Add(msg);
        await _db.SaveChangesAsync(ct);

        await _hub.Clients.Group(sessionId.ToString()).SendAsync("ReceiveMessage", msg, ct);
        if (hadMessages) await _hub.Clients.Group("Agents").SendAsync("SessionUpdate", sessionId, msg, ct);
        else await _hub.Clients.Group("Agents").SendAsync("NewSession", ChatHub.Summary(session, (msg.MessageText, msg.SentAt, msg.SenderType)), ct);

        return WorkResult<LiveChatMessageDto>.Success(new LiveChatMessageDto { MessageId = msg.MessageId, From = "Vita", Text = msg.MessageText, SentAtUtc = msg.SentAt },
            ChatHub.IsGuestOnline(sessionId) ? "Sent. The visitor has the website open and sees it now." : "Sent. The visitor is away; they see it when they come back to the website.");
    }
}
