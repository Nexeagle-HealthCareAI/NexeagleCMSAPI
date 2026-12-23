#nullable enable
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.SignalR;
using Xunit;

// SignalR binds a call only when it passes every parameter: it does not apply C# default values. A hub
// method with an optional parameter therefore fails, with "an error on the server", for every client that
// leaves it out. That is how the website's live chat stopped sending messages (fixed 2026-12-23).
public class HubSignatureTests
{
    [Fact]
    public void No_hub_method_has_optional_parameters()
    {
        var hubs = typeof(CMSAPI.Hubs.ChatHub).Assembly.GetTypes().Where(t => typeof(Hub).IsAssignableFrom(t) && !t.IsAbstract);
        var optional = hubs
            .SelectMany(h => h.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => (h, m)))
            .SelectMany(x => x.m.GetParameters().Where(p => p.IsOptional).Select(p => $"{x.h.Name}.{x.m.Name}({p.Name})"))
            .ToList();
        Assert.Empty(optional);
    }

    [Fact]
    public void Chat_messages_take_the_two_arguments_both_apps_send()
    {
        var send = typeof(CMSAPI.Hubs.ChatHub).GetMethod("SendMessage")!;
        Assert.Equal(new[] { "sessionId", "message" }, send.GetParameters().Select(p => p.Name));
    }
}
