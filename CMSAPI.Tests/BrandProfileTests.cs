#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Xunit;

// Business profile: the facts are checked, turned into the auto-reply texts and the Instagram bio, and into what
// WhatsApp, Google and Facebook take. Only what changes is sent; a name or address on Google and Facebook, and
// anything on Instagram, is left for a person to change.
public class BrandProfileTests
{
    private static List<DayHours> WeekdaysAndSaturday() =>
        new[] { "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY" }.Select(d => new DayHours(d, "09:00", "18:00"))
            .Append(new DayHours("SATURDAY", "09:00", "13:00")).ToList();

    private static BrandProfileSave Facts() => new()
    {
        Name = "Example Clinic", About = "Doctors and booking for Purnia (example).", Description = "An example description for tests.",
        Phone = "+91 90000 00000", Email = "hello@example.com", Website = "https://example.com", AddressLine = "Example Road", Area = "Line Bazar",
        City = "Purnia", State = "Bihar", Pincode = "854301", Landmark = "Near the example chowk", MapsUrl = "https://maps.example.com/x",
        Hours = WeekdaysAndSaturday(), BookingUrl = "https://example.com/book",
        ReviewUrl = "https://search.google.com/local/writereview?placeid=ChIJexample",
    };

    [Fact]
    public void Hours_read_as_plain_words()
    {
        Assert.Equal("Monday to Friday: 9 am to 6 pm. Saturday: 9 am to 1 pm. Sunday: closed.", BrandRules.HoursText(WeekdaysAndSaturday()));
        var split = new List<DayHours> { new("MONDAY", "10:30", "13:00"), new("MONDAY", "17:00", "20:00"), new("TUESDAY", "00:00", "24:00") };
        Assert.Equal("Monday: 10:30 am to 1 pm and 5 pm to 8 pm. Tuesday: 12 am to midnight. Wednesday to Sunday: closed.", BrandRules.HoursText(split));
        Assert.Null(BrandRules.HoursText(new List<DayHours>()));
    }

    [Fact]
    public void Facts_are_checked_before_saving()
    {
        Assert.Null(BrandRules.Check(Facts()));
        var f = Facts(); f.Name = " "; Assert.NotNull(BrandRules.Check(f));
        f = Facts(); f.About = new string('a', 140); Assert.Contains("139", BrandRules.Check(f));
        f = Facts(); f.Phone = "call me"; Assert.NotNull(BrandRules.Check(f));
        f = Facts(); f.BookingUrl = "example.com/book"; Assert.Contains("https://", BrandRules.Check(f));
        f = Facts(); f.Pincode = "8543"; Assert.NotNull(BrandRules.Check(f));
        f = Facts(); f.Hours = new() { new("MONDAY", "18:00", "09:00") }; Assert.Contains("after the opening", BrandRules.Check(f));
        f = Facts(); f.Hours = new() { new("MONDAY", "09:00", "13:00"), new("MONDAY", "12:00", "18:00") }; Assert.Contains("overlap", BrandRules.Check(f));
        f = Facts(); f.Hours = new() { new("FUNDAY", "09:00", "13:00") }; Assert.NotNull(BrandRules.Check(f));

        var empty = new BrandProfileSave { Name = "Example" };
        var missing = BrandRules.Missing(empty).Select(m => m.Field).ToList();
        Assert.Contains("about", missing);
        Assert.Contains("hours", missing);
        Assert.Contains("review", missing);
        Assert.Empty(BrandRules.Missing(Facts()));
    }

    [Fact]
    public void Only_a_Google_link_is_kept_as_the_review_link()
    {
        Assert.Equal("https://search.google.com/local/writereview?placeid=ChIJexample", BrandRules.CleanReviewUrl(" https://search.google.com/local/writereview?placeid=ChIJexample "));
        Assert.Equal("https://g.page/r/example/review", BrandRules.CleanReviewUrl("https://g.page/r/example/review"));
        Assert.Null(BrandRules.CleanReviewUrl("http://search.google.com/local/writereview?placeid=x"));
        Assert.Null(BrandRules.CleanReviewUrl("https://google.com.example.net/review"));
        Assert.Null(BrandRules.CleanReviewUrl("https://example.com/review"));
        var f = Facts(); f.ReviewUrl = "https://example.com/review";
        Assert.Contains("Google link", BrandRules.Check(f));
    }

    [Fact]
    public void The_auto_reply_texts_and_Instagram_bio_come_from_the_facts()
    {
        var t = BrandRules.Texts(Facts());
        Assert.Equal("Timings: Monday to Friday: 9 am to 6 pm. Saturday: 9 am to 1 pm. Sunday: closed.", t.HoursReply);
        Assert.Equal("Address: Example Road, Line Bazar, Purnia, Bihar 854301. Landmark: Near the example chowk.\nMap: https://maps.example.com/x", t.AddressReply);
        Assert.Equal("To book, use this link: https://example.com/book\nOr call +91 90000 00000.", t.BookingReply);
        Assert.Equal("Doctors and booking for Purnia (example).", t.InstagramBio);
        Assert.True(BrandRules.Cut(new string('a', 100) + " " + new string('b', 100), 150)!.Length <= 150);
        var none = BrandRules.Texts(new BrandProfileSave { Name = "Example" });
        Assert.Null(none.HoursReply);
        Assert.Null(none.AddressReply);
        Assert.Null(none.BookingReply);
    }

    [Fact]
    public void WhatsApp_gets_about_address_description_email_and_two_websites()
    {
        var now = new WaProfileDto { About = "Old about", Vertical = "HEALTH", Websites = new() { "https://example.com/" } };
        var then = BrandRules.ForWhatsApp(Facts(), now);
        Assert.Equal("Doctors and booking for Purnia (example).", then.About);
        Assert.Equal("Example Road, Line Bazar, Purnia, Bihar 854301", then.Address);
        Assert.Equal(new List<string> { "https://example.com", "https://example.com/book" }, then.Websites);
        Assert.Equal("HEALTH", then.Vertical);
        var changes = BrandRules.WhatsAppChanges(now, then);
        Assert.True(changes.Single(c => c.Label == "About").Changes);
        Assert.True(changes.Single(c => c.Label == "Websites").Changes);
        // Nothing written for a field: WhatsApp keeps what it has.
        var kept = BrandRules.ForWhatsApp(new BrandProfileSave { Name = "Example" }, now);
        Assert.Equal("Old about", kept.About);
    }

    [Fact]
    public void Google_gets_only_what_changes_and_never_the_name_or_address()
    {
        var now = new GbpLocation
        {
            Name = "locations/1", Title = "Example Clinik", Phone = "090000 00000", OtherPhones = { "+91 90000 00001" }, Website = "https://example.com/",
            Description = "Old", Address = "Old Road, Purnia, Bihar 854301", Hours = WeekdaysAndSaturday(),
        };
        var patch = BrandRules.GooglePatch(Facts(), now);
        Assert.NotNull(patch);
        Assert.Equal("profile.description", patch!.Value.Mask);   // same phone (digits), same website, same hours
        Assert.Equal("An example description for tests.", patch.Value.Patch["profile"]!["description"]!.GetValue<string>());
        var byHand = BrandRules.GoogleByHand(Facts(), now).Select(f => f.Label).ToList();
        Assert.Equal(new[] { "Name", "Address" }, byHand);

        now.Description = "An example description for tests.";
        Assert.Null(BrandRules.GooglePatch(Facts(), now));

        now.Hours = new();
        now.Phone = "+91 80000 00000";
        var both = BrandRules.GooglePatch(Facts(), now)!.Value;
        Assert.Equal("phoneNumbers,regularHours", both.Mask);
        Assert.Equal("+91 90000 00001", both.Patch["phoneNumbers"]!["additionalPhones"]![0]!.GetValue<string>());   // other numbers kept
        var periods = both.Patch["regularHours"]!["periods"]!.AsArray();
        Assert.Equal(6, periods.Count);
        Assert.Equal(18, periods[0]!["closeTime"]!["hours"]!.GetValue<int>());
    }

    [Fact]
    public void Google_hours_read_back_the_same()
    {
        var json = BrandRules.GoogleHours(WeekdaysAndSaturday()).ToJsonString();
        Assert.Equal(BrandRules.HoursText(WeekdaysAndSaturday()), BrandRules.HoursText(BrandRules.FromGoogleHours(JsonDocument.Parse(json).RootElement)));
        var night = JsonDocument.Parse("""{"periods":[{"openDay":"FRIDAY","openTime":{"hours":20},"closeDay":"SATURDAY","closeTime":{}}]}""").RootElement;
        Assert.Equal(new DayHours("FRIDAY", "20:00", "24:00"), BrandRules.FromGoogleHours(night).Single());
    }

    [Fact]
    public void Facebook_gets_about_description_phone_website_email_and_hours()
    {
        var now = new MetaPageProfile { Name = "Example Clinic", About = "Doctors and booking for Purnia (example).", Website = "https://example.com" };
        var fields = BrandRules.FacebookFields(Facts(), now);
        Assert.Equal(new[] { "description", "phone", "emails", "hours" }, fields.Keys.ToArray());
        Assert.Equal("[\"hello@example.com\"]", fields["emails"]);
        var hours = JsonDocument.Parse(fields["hours"]).RootElement;
        Assert.Equal("09:00", hours.GetProperty("mon_1_open").GetString());
        Assert.Equal("13:00", hours.GetProperty("sat_1_close").GetString());
        Assert.False(hours.TryGetProperty("sun_1_open", out _));

        now.Hours = BrandRules.FacebookHours(WeekdaysAndSaturday()).ToDictionary(k => k.Key, k => k.Value!.GetValue<string>());
        Assert.DoesNotContain("hours", BrandRules.FacebookFields(Facts(), now).Keys);
        Assert.Equal(new[] { "Address" }, BrandRules.FacebookByHand(Facts(), now).Select(f => f.Label));
    }

    [Fact]
    public void Instagram_is_only_compared_and_suggested()
    {
        var now = new MetaPageProfile { IgUsername = "example", IgBiography = "Old bio" };
        var byHand = BrandRules.InstagramByHand(Facts(), now);
        Assert.Equal("Doctors and booking for Purnia (example).", byHand.Single(f => f.Label == "Bio").Then);
        Assert.Equal("https://example.com/book", byHand.Single(f => f.Label == "Website").Then);
    }
}
