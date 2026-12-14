#nullable enable
using System.Collections.Generic;
using System.Linq;
using CMSAPI.Application.Services;
using Xunit;

// Doctor Dekho doctors' pages and the links to them: reading the site's feed, the message to a doctor, and badge pages.
public class DoctorPresenceTests
{
    [Fact]
    public void The_feed_is_read_by_doctor_id_and_bad_rows_are_skipped()
    {
        var json = """
        {"success":true,"data":[
          {"slug":"dr-a-urology-purnea--3f2a-11","name":"Dr A (example)","kind":"partner","specialty":"Urology","city":"Purnea","gaps":["photo","fee","nonsense"]},
          {"slug":"dr-b--u9","name":"Dr B (example)","kind":"unclaimed","gaps":[]},
          {"slug":"../bad","name":"x"},
          {"slug":"no-id-here","name":"y"}
        ]}
        """;
        var feed = DoctorPresenceRules.ReadFeed(json);
        Assert.Equal(2, feed.Count);
        Assert.Equal(new[] { "photo", "fee" }, feed[0].Gaps);
        Assert.Equal("unclaimed", feed[1].Kind);
        Assert.Equal("3f2a-11", DoctorPresenceRules.Key(feed[0].Slug));
        Assert.Empty(DoctorPresenceRules.ReadFeed("not json"));
    }

    [Fact]
    public void The_message_names_the_share_page_and_what_is_missing_in_English_and_Hindi()
    {
        var en = DoctorPresenceRules.Message("Dr A (example)", "https://example.test/doctors/a--1/share", new List<string> { "photo", "fee" }, false);
        Assert.Contains("Google listing", en);
        Assert.Contains("Photo, Fee", en);
        var hi = DoctorPresenceRules.Message("Dr A (example)", "https://example.test/doctors/a--1/share", new List<string>(), true);
        Assert.Contains("Google लिस्टिंग", hi);
        Assert.DoesNotContain("जानकारी अभी नहीं", hi);
    }

    [Fact]
    public void Badge_pages_are_kept_clean_and_few()
    {
        Assert.Equal("https://clinic.example/about", DoctorPresenceRules.CleanBadgePage("https://clinic.example/about/?x=1"));
        Assert.Null(DoctorPresenceRules.CleanBadgePage("https://doctordekho.nexeagle.com/doctors/a"));
        Assert.Null(DoctorPresenceRules.CleanBadgePage("javascript:alert(1)"));
        var (pages, added) = DoctorPresenceRules.AddBadgePage(null, "https://a.example");
        Assert.True(added);
        Assert.False(DoctorPresenceRules.AddBadgePage(pages, "https://A.example").Added);
        var many = Enumerable.Range(0, 15).Aggregate((string?)null, (acc, i) => DoctorPresenceRules.AddBadgePage(acc, $"https://s{i}.example").Pages);
        Assert.Equal(10, many!.Split('\n').Length);
        Assert.True(DoctorPresenceRules.Priority(500, 2, "Unknown", false) > DoctorPresenceRules.Priority(10, 2, "Linked", true));
    }
}
