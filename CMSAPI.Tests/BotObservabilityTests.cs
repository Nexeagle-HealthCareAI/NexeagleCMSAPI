#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using CMSAPI.Controllers;
using CMSAPI.Data.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Xunit;

// The Bot health page: the numbers made from the bot's LLM call log, the 30-second cache, and who may read them.
// A fake store stands in for the bot's database.
public class BotObservabilityTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private static BotCallLogRow Row(int minute = 30, string task = "classify", bool ok = true, string? provider = "groq", bool fellBack = false, int ms = 300, string? attempts = "default")
    {
        provider = ok ? provider : null;
        attempts = attempts == "default"
            ? JsonSerializer.Serialize(new[] { new { p = provider ?? "groq", ms, err = (string?)null, status = 200 } })
            : attempts;
        return new BotCallLogRow { CreatedAt = new DateTime(2026, 12, 22, 11, minute, 0, DateTimeKind.Utc), Task = task, Ok = ok, Provider = provider, FellBack = fellBack, TotalMs = ms, AttemptsJson = attempts };
    }

    private static BotCallLogRead Read(params BotCallLogRow[] rows) => new() { Rows = rows.ToList() };

    // ── The numbers ──

    [Fact]
    public void Percentile_IsNearestRank()
    {
        Assert.Null(BotObservabilityService.Percentile(new List<int>(), 95));
        Assert.Equal(200, BotObservabilityService.Percentile(new List<int> { 400, 100, 300, 200 }, 50));
        Assert.Equal(95, BotObservabilityService.Percentile(Enumerable.Range(1, 100).ToList(), 95));
    }

    [Fact]
    public void Summary_CountsPerTask_Provider_AndHour()
    {
        var failed = Row(ms: 4000, ok: false, attempts: JsonSerializer.Serialize(new[]
        {
            new { p = "groq", ms = 4000, err = "timeout", status = (int?)null },
            new { p = "sarvam", ms = 10, err = "no_key", status = (int?)null },
        }));
        var s = BotObservabilityService.Build(Read(Row(ms: 100), Row(ms: 200), Row(ms: 300), failed, Row(task: "phrase", provider: "sarvam", fellBack: true, ms: 500)), 24, Now);

        Assert.Equal(24, s.WindowHours);
        Assert.Equal("2026-12-22T12:00:00Z", s.GeneratedAt);
        Assert.True(s.CallLogAvailable);
        Assert.Equal(5, s.RowsInWindow);
        Assert.Equal(3000, s.Target.P95Ms);

        var classify = s.ByTask.Single(t => t.Task == "classify");
        Assert.Equal(4, classify.Calls);
        Assert.Equal(0.75, classify.OkRate);
        Assert.Equal(200, classify.P50Ms);
        Assert.Equal(4000, classify.P95Ms);
        Assert.Equal(1.0, s.ByTask.Single(t => t.Task == "phrase").FallbackRate);

        var groq = s.ByProvider.Single(p => p.Provider == "groq");
        Assert.Equal(3, groq.CallsAsFinal);
        Assert.Equal(new Dictionary<string, int> { ["timeout"] = 1 }, groq.Errors);
        var sarvam = s.ByProvider.Single(p => p.Provider == "sarvam");
        Assert.Equal(1, sarvam.CallsAsFinal);
        Assert.Equal(new Dictionary<string, int> { ["no_key"] = 1 }, sarvam.Errors);

        Assert.Equal(5, s.Hourly.Sum(h => h.Calls));
        Assert.Equal(1, s.Hourly.Sum(h => h.Errors));
        Assert.All(s.Hourly, h => Assert.EndsWith(":00:00Z", h.Hour));
    }

    [Fact]
    public void EmptyWindow_GivesEmptyLists_NotInventedZeros()
    {
        var s = BotObservabilityService.Build(Read(), 1, Now);
        Assert.True(s.CallLogAvailable);
        Assert.Equal(0, s.RowsInWindow);
        Assert.Empty(s.ByTask);
        Assert.Empty(s.ByProvider);
        Assert.Empty(s.Hourly);
    }

    [Fact]
    public void MissingTable_IsReported_NotAnError()
    {
        var s = BotObservabilityService.Build(new BotCallLogRead { TableMissing = true }, 24, Now);
        Assert.False(s.CallLogAvailable);
        Assert.Equal(0, s.RowsInWindow);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"p\":\"groq\"}")]
    [InlineData("[1, \"x\", null]")]
    public void BrokenAttemptsJson_DoesNotBreakTheSummary(string? attempts)
    {
        var s = BotObservabilityService.Build(Read(Row(attempts: attempts)), 24, Now);
        Assert.Equal(1, s.RowsInWindow);
        Assert.Empty(s.ByProvider.SelectMany(p => p.Errors));
    }

    [Fact]
    public void TruncatedRead_IsPassedOn()
    {
        var read = Read(Row());
        read.Truncated = true;
        Assert.True(BotObservabilityService.Build(read, 24, Now).Truncated);
    }

    [Fact]
    public void TheSummary_CarriesNoTextOrNumbers()
    {
        var json = JsonSerializer.Serialize(BotObservabilityService.Build(Read(Row()), 24, Now));
        foreach (var word in new[] { "phone", "utterance", "message", "content" })
            Assert.DoesNotContain(word, json, StringComparison.OrdinalIgnoreCase);
    }

    // ── The service: windows and the 30-second cache ──

    private static (BotObservabilityService Service, Mock<IBotCallLogStore> Store) Service(BotCallLogRead? read = null)
    {
        var store = new Mock<IBotCallLogStore>();
        store.Setup(s => s.RecentAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(read ?? Read(Row()));
        return (new BotObservabilityService(store.Object, new MemoryCache(new MemoryCacheOptions())), store);
    }

    [Theory]
    [InlineData(1)] [InlineData(6)] [InlineData(24)] [InlineData(72)] [InlineData(168)]
    public async Task AllowedWindows_AreRead_WithABoundedRowCount(int hours)
    {
        var (service, store) = Service();
        var s = await service.SummaryAsync(hours);
        Assert.Equal(hours, s.WindowHours);
        store.Verify(x => x.RecentAsync(hours, BotObservabilityService.MaxRows), Times.Once);
    }

    [Theory]
    [InlineData(0)] [InlineData(5)] [InlineData(169)] [InlineData(-1)]
    public async Task AnyOtherWindow_IsRefused_WithoutReadingTheTable(int hours)
    {
        var (service, store) = Service();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.SummaryAsync(hours));
        store.Verify(x => x.RecentAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task ASecondCallWithinThirtySeconds_ComesFromTheCache_ButAnotherWindowDoesNot()
    {
        var (service, store) = Service();
        await service.SummaryAsync(24);
        await service.SummaryAsync(24);
        store.Verify(x => x.RecentAsync(24, It.IsAny<int>()), Times.Once);
        await service.SummaryAsync(6);
        store.Verify(x => x.RecentAsync(6, It.IsAny<int>()), Times.Once);
    }

    [Fact]
    public async Task AFailedRead_IsNotCached_SoTheNextCallTriesAgain()
    {
        var store = new Mock<IBotCallLogStore>();
        store.SetupSequence(s => s.RecentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ThrowsAsync(new WhatsAppBotUnavailableException("down"))
            .ReturnsAsync(Read(Row()));
        var service = new BotObservabilityService(store.Object, new MemoryCache(new MemoryCacheOptions()));
        await Assert.ThrowsAsync<WhatsAppBotUnavailableException>(() => service.SummaryAsync(24));
        Assert.Equal(1, (await service.SummaryAsync(24)).RowsInWindow);
    }

    // ── The controller: who may read it, and what it answers ──

    [Fact]
    public void TheController_NeedsALoginAndTheBotHealthPermission_OnEveryRoute()
    {
        var type = typeof(BotObservabilityController);
        var classLevel = type.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();
        Assert.Contains(classLevel, a => a is not HasPermissionAttribute && a.Policy == null);
        var route = type.GetMethod(nameof(BotObservabilityController.GetSummary))!;
        var permission = Assert.Single(route.GetCustomAttributes<HasPermissionAttribute>());
        Assert.Equal($"{PermissionConstants.PolicyPrefix}bot-observability.view", permission.Policy);
        Assert.DoesNotContain(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            m => m.GetCustomAttribute<AllowAnonymousAttribute>() != null);
    }

    [Fact]
    public async Task Controller_AnswersOk_WithTheSummary()
    {
        var service = new Mock<IBotObservabilityService>();
        service.Setup(s => s.SummaryAsync(24)).ReturnsAsync(new BotObsSummary { WindowHours = 24, RowsInWindow = 7 });
        var result = await new BotObservabilityController(service.Object).GetSummary(24);
        Assert.Equal(7, Assert.IsType<BotObsSummary>(Assert.IsType<OkObjectResult>(result).Value).RowsInWindow);
    }

    [Fact]
    public async Task Controller_Answers400_ForAWindowThatIsNotOffered_WithoutCallingTheService()
    {
        var service = new Mock<IBotObservabilityService>();
        var result = await new BotObservabilityController(service.Object).GetSummary(5);
        Assert.IsType<BadRequestObjectResult>(result);
        service.Verify(s => s.SummaryAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Controller_Answers503_WhenTheBotsDatabaseCannotBeRead()
    {
        var service = new Mock<IBotObservabilityService>();
        service.Setup(s => s.SummaryAsync(It.IsAny<int>())).ThrowsAsync(new WhatsAppBotUnavailableException("login failed"));
        var result = await new BotObservabilityController(service.Object).GetSummary(24);
        Assert.Equal(503, Assert.IsType<ObjectResult>(result).StatusCode);
    }
}
