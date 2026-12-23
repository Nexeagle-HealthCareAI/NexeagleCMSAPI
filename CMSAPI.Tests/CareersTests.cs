#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Website;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

// Careers on nexeagle.com (script 56): jobs written in the CMS, the site's form, and who may see applications.
public class CareersTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 6, 0, 0, DateTimeKind.Utc);

    private sealed class MemoryStore : IDocFileStore
    {
        public readonly Dictionary<string, byte[]> Files = new();
        public bool IsConfigured => true;
        public async Task SaveAsync(string key, Stream content, string contentType)
        {
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms);
            Files[key] = ms.ToArray();
        }
        public Task<Stream> OpenAsync(string key) => Task.FromResult<Stream>(new MemoryStream(Files[key]));
        public Task DeleteAsync(string key) { Files.Remove(key); return Task.CompletedTask; }
    }

    private sealed class World
    {
        public CmsDbContext Db = null!;
        public MemoryStore Store = new();
        public Mock<IEmailService> Email = new();
        public CareersService Careers = null!;
        public DateTime Clock = Now;
    }

    private static World Make()
    {
        var w = new World { Db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options) };
        w.Email.Setup(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>())).ReturnsAsync(true);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        w.Careers = new CareersService(w.Db, w.Store, w.Email.Object, config, NullLogger<CareersService>.Instance, () => w.Clock);
        return w;
    }

    private static readonly CareersActor Editor = new() { Name = "Tasquil", CanEdit = true, CanPublish = true };
    private static readonly CareersActor Hiring = new() { Name = "Tasquil", CanEdit = true, CanPublish = true, CanSeeApplications = true };

    private static byte[] Pdf => Encoding.ASCII.GetBytes("%PDF-1.7\n% résumé\n");

    private static CareerJobSave Intern => new()
    {
        Title = "AI/ML Marketing Intern", Team = "Growth", JobType = "Internship", WorkMode = "Remote", Location = "Kolkata or remote",
        Summary = "Help hospitals find NexEagle through search and content.", Requirements = "- Python\n- Curiosity about search",
        Skills = "SEO, Python, SEO", NotifyEmails = "info@nexeagle.com",
        Asks = new CareerAsks { Resume = "Required", Letter = "Required", Links = "Optional", Education = "Required", Notice = "Off" },
        Questions = new List<CareerQuestion> { new() { Label = "Which tool have you used to study search data?", Required = true } },
    };

    private static CareerApplicationForm Asha(string email = "asha@example.com") => new()
    {
        FullName = "Asha Kumari", Email = email, Phone = "+91 98765 43210", City = "Purnea", College = "NIT Patna, B.Tech CSE",
        GraduationYear = "2027", Letter = "I want to learn how hospitals are found online.", Consent = true,
        Answers = new Dictionary<string, string> { ["which-tool-have-you-used-to-study-search-data"] = "Google Search Console" },
        Resume = new CareerUpload { FileName = "Asha CV.pdf", Bytes = Pdf },
    };

    private static async Task<CareerJobDto> OpenJob(World w)
    {
        var saved = await w.Careers.SaveJobAsync(Editor, null, Intern);
        Assert.True(saved.Ok, saved.Message);
        var open = await w.Careers.SetStatusAsync(Editor, saved.Data!.JobId, "Open");
        Assert.True(open.Ok, open.Message);
        return open.Data!;
    }

    [Fact]
    public void Web_addresses_and_files_are_checked_by_their_contents()
    {
        Assert.Equal("ai-ml-marketing-intern", CareerRules.Slug("AI/ML Marketing Intern"));
        Assert.Equal("resume-ecole", CareerRules.Slug("Résumé  École!"));
        Assert.Equal("application/pdf", CareerRules.FileType(new CareerUpload { FileName = "cv.docx", Bytes = Pdf }));
        Assert.Null(CareerRules.FileType(new CareerUpload { FileName = "cv.pdf", Bytes = Encoding.ASCII.GetBytes("MZ\x90\x00 not a pdf") }));
        Assert.Null(CareerRules.FileType(new CareerUpload { FileName = "cv.zip", Bytes = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0 } }));
        Assert.Equal("Asha CVscript.pdf", CareerRules.SafeName("../../Asha CV<script>.exe", "application/pdf"));
        Assert.DoesNotContain("/", CareerRules.SafeName("../../etc/passwd", "application/pdf"));
        Assert.Equal("https://linkedin.com/in/asha\nhttps://github.com/asha", CareerRules.CleanLinks("linkedin.com/in/asha, https://github.com/asha"));
        Assert.Equal(new[] { "Python", "Curiosity" }, CareerRules.Split("- Python\n\n• Curiosity"));
    }

    [Fact]
    public async Task A_job_goes_on_the_site_only_when_published_and_before_its_closing_date()
    {
        var w = Make();
        var draft = await w.Careers.SaveJobAsync(Editor, null, Intern);
        Assert.Equal("Draft", draft.Data!.Status);
        Assert.Equal("SEO, Python", draft.Data.Skills);
        Assert.Empty(await w.Careers.OpenJobsAsync());

        var noPublish = await w.Careers.SetStatusAsync(new CareersActor { CanEdit = true }, draft.Data.JobId, "Open");
        Assert.Equal(403, noPublish.Status);

        await w.Careers.SetStatusAsync(Editor, draft.Data.JobId, "Open");
        var site = Assert.Single(await w.Careers.OpenJobsAsync());
        Assert.Equal("ai-ml-marketing-intern", site.Slug);
        Assert.Equal(new[] { "Python", "Curiosity about search" }, site.Requirements);

        var renamed = Intern; renamed.Slug = "marketing-intern";
        Assert.Equal(400, (await w.Careers.SaveJobAsync(Editor, draft.Data.JobId, renamed)).Status);

        var dated = Intern; dated.ClosesOn = new DateOnly(2026, 12, 22);
        await w.Careers.SaveJobAsync(Editor, draft.Data.JobId, dated);
        Assert.Empty(await w.Careers.OpenJobsAsync());
        Assert.True((await w.Careers.JobAsync(draft.Data.JobId)).Data!.PastClosingDate);
    }

    [Fact]
    public async Task An_application_keeps_its_resume_private_and_emails_the_applicant()
    {
        var w = Make();
        await OpenJob(w);
        var r = await w.Careers.ApplyAsync("ai-ml-marketing-intern", Asha("asha1@example.com"), "10.0.0.1");
        Assert.True(r.Ok, r.Message);

        var a = Assert.Single(w.Db.CareerApplications);
        Assert.Equal($"careers/{a.ApplicationId:N}/resume.pdf", a.ResumeKey);
        Assert.Equal("Asha CV.pdf", a.ResumeName);
        Assert.True(w.Store.Files.ContainsKey(a.ResumeKey!));
        Assert.Equal((short)2027, a.GraduationYear);
        w.Email.Verify(e => e.SendAsync("asha1@example.com", It.Is<string>(s => s.Contains("AI/ML Marketing Intern")), It.IsAny<string>(), It.IsAny<string?>()), Times.Once);
        w.Email.Verify(e => e.SendAsync("info@nexeagle.com", It.IsAny<string>(), It.Is<string>(h => !h.Contains("98765")), It.IsAny<string?>()), Times.Once);

        Assert.Equal(403, (await w.Careers.ApplicationsAsync(Editor, null, false, null, null)).Status);
        Assert.Equal(403, (await w.Careers.FileAsync(Editor, a.ApplicationId, "resume")).Status);

        var list = await w.Careers.ApplicationsAsync(Hiring, null, false, null, "asha");
        Assert.Single(list.Data!.Rows);
        var one = await w.Careers.ApplicationAsync(Hiring, a.ApplicationId);
        Assert.True(one.Data!.Seen);
        Assert.Equal("Google Search Console", Assert.Single(one.Data.Answers).Value);
        var file = await w.Careers.FileAsync(Hiring, a.ApplicationId, "resume");
        Assert.Equal("application/pdf", file.Data.Type);

        var moved = await w.Careers.SetStageAsync(Hiring, a.ApplicationId, "Shortlisted");
        Assert.Equal("Shortlisted", moved.Data!.Stage);
        var noted = await w.Careers.AddNoteAsync(Hiring, a.ApplicationId, "Call on Monday.");
        Assert.Single(noted.Data!.Notes);
    }

    [Fact]
    public async Task The_form_refuses_what_the_job_needs_and_bots()
    {
        var w = Make();
        await OpenJob(w);

        var noResume = Asha("asha2@example.com"); noResume.Resume = null;
        Assert.Equal("Attach your résumé or CV.", (await w.Careers.ApplyAsync("ai-ml-marketing-intern", noResume, "10.0.0.2")).Message);

        var exe = Asha("asha3@example.com"); exe.Resume = new CareerUpload { FileName = "cv.pdf", Bytes = Encoding.ASCII.GetBytes("MZ not a pdf") };
        Assert.Equal(400, (await w.Careers.ApplyAsync("ai-ml-marketing-intern", exe, "10.0.0.3")).Status);

        var unanswered = Asha("asha4@example.com"); unanswered.Answers = new();
        Assert.StartsWith("Please answer", (await w.Careers.ApplyAsync("ai-ml-marketing-intern", unanswered, "10.0.0.4")).Message);

        var noConsent = Asha("asha5@example.com"); noConsent.Consent = false;
        Assert.Equal(400, (await w.Careers.ApplyAsync("ai-ml-marketing-intern", noConsent, "10.0.0.5")).Status);

        var bot = Asha("bot@example.com"); bot.Website = "http://spam";
        Assert.True((await w.Careers.ApplyAsync("ai-ml-marketing-intern", bot, "10.0.0.6")).Ok);

        Assert.Equal(410, (await w.Careers.ApplyAsync("no-such-role", Asha("asha6@example.com"), "10.0.0.7")).Status);
        Assert.Empty(w.Db.CareerApplications);

        var general = Asha("asha7@example.com"); general.Answers = null;
        Assert.True((await w.Careers.ApplyAsync("general", general, "10.0.0.8")).Ok);
        Assert.Null(Assert.Single(w.Db.CareerApplications).JobId);
    }

    [Fact]
    public async Task Applications_are_removed_twelve_months_after_their_job_closes()
    {
        var w = Make();
        var job = await OpenJob(w);
        await w.Careers.ApplyAsync("ai-ml-marketing-intern", Asha("asha8@example.com"), "10.0.0.9");
        await w.Careers.SetStatusAsync(Editor, job.JobId, "Closed");

        w.Clock = Now.AddMonths(11);
        Assert.Equal(0, await w.Careers.PurgeAsync());

        w.Clock = Now.AddMonths(12).AddDays(1);
        Assert.Equal(1, await w.Careers.PurgeAsync());
        Assert.Empty(w.Db.CareerApplications);
        Assert.Empty(w.Store.Files);
    }
}
