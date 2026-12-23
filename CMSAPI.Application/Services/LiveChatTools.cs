using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// The nexeagle.com live chat for Claude (live-support.view, the same permission as the Live Support page). Claude
/// reads the chats waiting for an answer and replies as Vita, an AI assistant: the visitor sees "Vita (AI assistant)"
/// and the Live Support page shows the reply as sent through Claude by the team member. Once a person on the team has
/// replied in a chat, Vita does not reply there any more. Claude cannot end or delete chats.
/// </summary>
public class LiveChatTools : ICmsToolSet
{
    public const string Permission = "live-support.view";
    private static readonly HashSet<string> Names = new() { "live_chats", "live_chat", "live_chat_reply" };

    private readonly ILiveChatService _chat;

    public LiveChatTools(ILiveChatService chat) => _chat = chat;

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, Permission)) return Array.Empty<BoardTool>();
        return new[]
        {
            Tool("live_chats", "Website live chats", "Open chats from the live chat on nexeagle.com (hospitals, clinics and diagnostic centres asking about NexEagle), " +
                 "the ones waiting for an answer first: who, their last message, whether they are on the site now, and whether a person on the team has taken the chat over.", true,
                ("view", E("waiting: the visitor wrote last and no person on the team has taken the chat over (the default); all: every open chat with messages.", "waiting", "all"), false),
                ("limit", N("How many, 1 to 50 (default 20)."), false)),
            Tool("live_chat", "Read a live chat", "The whole conversation of one website chat, oldest first, with who wrote each message (Visitor, Team or Vita).", true,
                ("id", S("The chat's sessionId from live_chats."), true)),
            Tool("live_chat_reply", "Reply as Vita", "Sends a reply in a nexeagle.com chat as Vita, NexEagle's AI assistant; the visitor sees it at once, marked as an AI assistant. " +
                 "Read the whole chat first (live_chat). Answer what the visitor asked, in the language they wrote in, in two or three short sentences. " +
                 "Say only what NexEagle's own pages and the CMS say (products 1HMS, 1Rad, 1Lab, 1Pharma, Doctor Dekho, Vita; use the website and keyword tools to check), never invent customers, figures, prices, dates or features. " +
                 "Never give medical advice or comment on a patient's condition. For prices say it depends on the products and size and is quoted after a short call. " +
                 "Offer a demo at nexeagle.com/contact or a person from the team when it helps, and if the visitor asks whether they are talking to a person, say plainly that Vita is an AI. " +
                 "Show the person you are working with the reply first and send it when they agree, unless they have told you in this conversation to answer waiting chats without asking; then still stop and ask for anything about money, a complaint, a contract or a patient. " +
                 "Refused once a person on the team has replied in the chat.", false,
                ("id", S("The chat's sessionId from live_chats."), true),
                ("text", S("The reply, at most 1,200 characters, plain text."), true)),
        };
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, Permission)) return BoardToolResult.Fail("Your role does not include Live Support.");
        try
        {
            switch (name)
            {
                case "live_chats":
                {
                    var view = Str(args, "view")?.Trim().ToLowerInvariant() ?? "waiting";
                    if (view is not ("waiting" or "all")) throw new InputException("view is waiting or all.");
                    var list = await _chat.ChatsAsync(view == "waiting", Int(args, "limit", 20, 1, 50));
                    var note = list.Count == 0
                        ? (view == "waiting" ? "No chat is waiting for an answer." : "No open chat has messages.")
                        : $"{list.Count} chat(s){(view == "waiting" ? " waiting for an answer, the longest-waiting first" : "")}. Times are UTC; India is UTC+5:30.";
                    return Json(note, list);
                }
                case "live_chat":
                    return FromResult(await _chat.ChatAsync(NeedId(args, "id")), "The chat, oldest message first. Times are UTC; India is UTC+5:30.");
                case "live_chat_reply":
                {
                    var r = await _chat.ReplyAsVitaAsync(u, NeedId(args, "id"), Need(args, "text"));
                    return r.Ok ? Json(r.Message ?? "Sent.", r.Data) : BoardToolResult.Fail(r.Message ?? "The reply could not be sent.");
                }
                default:
                    return BoardToolResult.Fail("Unknown tool.");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }
}
