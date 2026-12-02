using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

// Unclaimed doctors in the CMS: what is passed on to 1HMSAPI (key, actor, the patient-number switch), how its answers come back, and
// how Quick add's AI answer becomes a draft.
public class UnclaimedDoctorsTests
{
    private const string Key = "hwk_test_key_1234567890";

    private sealed class Upstream : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? Body;
        public int Calls;
        public Func<HttpResponseMessage> Respond = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Request = request;
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return Respond();
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (UnclaimedDoctorsService Service, Upstream Upstream) Make(string? key = Key)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EasyHmsApi:BaseUrl"] = "https://1hms-dev-api.example.com/",
            ["ServiceAuth:HealthWikiServiceKey"] = key,
        }).Build();
        var upstream = new Upstream();
        return (new UnclaimedDoctorsService(new HttpClient(upstream), config, NullLogger<UnclaimedDoctorsService>.Instance), upstream);
    }

    [Fact]
    public async Task WithoutAKey_NothingIsCalled()
    {
        var (service, upstream) = Make("<set-via-env-ServiceAuth-HealthWikiServiceKey>");
        var r = await service.GetAsync("requests", null, "Asha", true);
        Assert.Equal(503, r.StatusCode);
        Assert.Equal(0, upstream.Calls);
    }

    [Fact]
    public async Task PatientNumbersAreAskedForOnlyWhenAllowed()
    {
        var (service, upstream) = Make();
        upstream.Respond = () => Json(HttpStatusCode.OK, "[]");

        await service.GetAsync("requests", "overdue=true", "Asha", false);
        Assert.Equal("https://1hms-dev-api.example.com/internal/unclaimed/requests?overdue=true", upstream.Request!.RequestUri!.ToString());
        Assert.False(upstream.Request.Headers.Contains("X-Show-Mobile"));
        Assert.Equal("Asha", Assert.Single(upstream.Request.Headers.GetValues("X-Actor")));
        Assert.Equal(Key, Assert.Single(upstream.Request.Headers.GetValues("X-Internal-Key")));

        await service.GetAsync("requests", null, "Asha", true);
        Assert.Equal("true", Assert.Single(upstream.Request!.Headers.GetValues("X-Show-Mobile")));
    }

    [Fact]
    public async Task APostWithoutABodySendsAnEmptyObject()
    {
        var (service, upstream) = Make();
        await service.SendAsync(HttpMethod.Post, "doctors/7c9e6679-7425-40de-944b-e07fc1f90ae7/publish", null, "Asha", false);
        Assert.Equal("{}", upstream.Body);
    }

    [Fact]
    public async Task PublishProblemsComeBackAsTheDiagnostic()
    {
        var (service, upstream) = Make();
        upstream.Respond = () => Json((HttpStatusCode)422, "{\"message\":\"Record the clinic's consent.\",\"data\":{\"problems\":[\"Record the clinic's consent.\",\"Add the OPD days to a chamber.\"]}}");
        var r = await service.SendAsync(HttpMethod.Post, "doctors/x/publish", null, "Asha", false);
        Assert.False(r.Success);
        Assert.Equal(422, r.StatusCode);
        Assert.Equal("Record the clinic's consent.\nAdd the OPD days to a chamber.", r.Diagnostic);
    }

    [Fact]
    public async Task ARefusedKeyIsNeverAnsweredAsSignedOut()
    {
        var (service, upstream) = Make();
        upstream.Respond = () => Json(HttpStatusCode.Unauthorized, "{}");
        Assert.Equal(502, (await service.GetAsync("summary", null, "Asha", false)).StatusCode);
    }

    [Fact]
    public void QuickRead_KeepsWhatIsWritten_AndDropsWhatIsMalformed()
    {
        var r = UnclaimedQuickReadService.Parse("""
            {"doctorName":"Dr. S. Rahman","specialty":"Urologist","qualifications":"MBBS, MS, MCh","clinicName":"Seemanchal Nursing Home",
             "address":"Line Bazar","city":"Purnea","phone":"+91 98765 43210",
             "days":[{"day":"Monday","from":"17:00","to":"20:00"},{"day":"Wed","from":"5 pm","to":"20:00"},{"day":"Mon","from":"9:00","to":"10:00"}],
             "fee":400,"unsure":["fee"]}
            """);
        Assert.True(r.Ok);
        Assert.Equal("Dr. S. Rahman", r.DoctorName);
        Assert.Equal("mobile", r.PhoneKind);
        Assert.Equal("Mon", Assert.Single(r.Days).Day);
        Assert.Equal(400m, r.Fee);
        Assert.Equal("fee", Assert.Single(r.Unsure));

        Assert.Equal("landline", UnclaimedQuickReadService.Parse("{\"phone\":\"06454-222333\"}").PhoneKind);
        Assert.False(UnclaimedQuickReadService.Parse("not json").Ok);
    }

    [Fact]
    public void QuickRead_SaysWhyGroqRefused()
    {
        var key = UnclaimedQuickReadService.FailureMessage(401, "{\"error\":{\"message\":\"Invalid API Key\",\"type\":\"invalid_request_error\"}}");
        Assert.Contains("Groq 401: Invalid API Key", key);
        Assert.Contains("Groq key", key);
        Assert.Contains("Groq:TextModel", UnclaimedQuickReadService.FailureMessage(404, "{\"error\":{\"message\":\"The model does not exist\"}}"));
        Assert.Contains("busy", UnclaimedQuickReadService.FailureMessage(429, ""));
        Assert.Contains("(Groq 500)", UnclaimedQuickReadService.FailureMessage(500, "<html>oops</html>"));
    }

    [Fact]
    public void QuickRead_UsesAModelGroqStillServes_WithoutThinking()
    {
        Assert.Equal("qwen/qwen3.8-27b", UnclaimedQuickReadService.DefaultModel);
        var qwen = UnclaimedQuickReadService.RequestBody(UnclaimedQuickReadService.DefaultModel, "Dr. S. Rahman");
        Assert.Equal("none", qwen["reasoning_effort"]);
        Assert.Equal(UnclaimedQuickReadService.DefaultModel, qwen["model"]);
        Assert.False(UnclaimedQuickReadService.RequestBody("openai/gpt-oss-120b", "x").ContainsKey("reasoning_effort"));
    }

    [Fact]
    public async Task QuickRead_WithoutTheAiKey_SaysSo()
    {
        var service = new UnclaimedQuickReadService(new HttpClient(new Upstream()), new ConfigurationBuilder().Build(), NullLogger<UnclaimedQuickReadService>.Instance);
        var r = await service.ReadAsync("Dr. A", null, null, CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains("Groq:ApiKey", r.Error);
    }
}
