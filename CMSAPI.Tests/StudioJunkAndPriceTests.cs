#nullable enable
using System.Linq;
using CMSAPI.Application.Services;
using Xunit;

// Brand Studio: names and short searches are not questions; NexEagle's prices are checked in every draft.
public class StudioJunkAndPriceTests
{
    [Theory]
    [InlineData("Atif akram", "info")]
    [InlineData("Atif Akram", null)]
    [InlineData("Dr Shamim Alam", "info")]
    [InlineData("glisan hospital", "info")]
    public void Names_and_short_searches_are_not_questions(string text, string? intent) => Assert.False(StudioRules.IsQuestion(text, intent));

    [Theory]
    [InlineData("kidney stone ka ilaj purnia", null)]
    [InlineData("hospital management software for small clinic", "info")]
    [InlineData("what is abdm", null)]
    [InlineData("1hms price", null)]
    public void Real_questions_stay(string text, string? intent) => Assert.True(StudioRules.IsQuestion(text, intent));

    [Fact]
    public void One_HMS_is_never_called_free_and_other_prices_are_flagged()
    {
        var bad = StudioRules.CheckAnswer("1HMS is free for every hospital in Purnia. It has billing, OPD and pharmacy, and the team trains your staff at your hospital.", false);
        Assert.Contains(bad.Must, m => m.StartsWith("1HMS is not free"));
        var odd = StudioRules.CheckAnswer("1HMS costs ₹9,999 a year and runs billing, OPD and pharmacy for clinics and hospitals across Seemanchal and nearby districts.", false);
        Assert.Contains(odd.Should, m => m.Contains("₹12,000"));
        var ok = StudioRules.CheckAnswer("1HMS is up to ₹12,000 a year and you can book a free demo. Doctor Dekho is free for life for doctors who list their clinic.", false);
        Assert.DoesNotContain(ok.Must, m => m.Contains("1HMS"));
        Assert.DoesNotContain(ok.Should, m => m.Contains("₹12,000") || m.Contains("Doctor Dekho"));
        var dd = StudioRules.CheckAnswer("Doctor Dekho has a small monthly fee for doctors who want a profile, and patients can book through it in Purnia and nearby towns.", false);
        Assert.Contains(dd.Should, m => m.Contains("Doctor Dekho is free for life"));
        Assert.Contains("1HMS is up to ₹12,000 a year", string.Join(" ", StudioRules.Guidance(false)));
    }
}
