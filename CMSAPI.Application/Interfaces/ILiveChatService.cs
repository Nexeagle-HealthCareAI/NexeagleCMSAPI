using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>The website's live chat (ChatHub) for Claude through the connector: read chats, reply as Vita (AI).</summary>
public interface ILiveChatService
{
    /// <summary>Open chats that have messages, the ones waiting for an answer first.</summary>
    Task<List<LiveChatSummaryDto>> ChatsAsync(bool waitingOnly, int limit, CancellationToken ct = default);
    Task<WorkResult<LiveChatDto>> ChatAsync(Guid sessionId, CancellationToken ct = default);
    /// <summary>Replies in the chat as Vita (AI), shown to the visitor at once. Refused once a person on the team has replied there.</summary>
    Task<WorkResult<LiveChatMessageDto>> ReplyAsVitaAsync(ConnectedUser u, Guid sessionId, string text, CancellationToken ct = default);
}
