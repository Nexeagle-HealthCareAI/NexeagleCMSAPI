#nullable enable
using System.Collections.Generic;
using System.Linq;
using CMSAPI.Application.Models;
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
    public void Google_search_keeps_only_place_ids_and_details_are_read_for_the_call()
    {
        var (ids, next, err) = PlaceLeadRules.ReadSearch(200, """{"places":[{"id":"ChIJabc_1"},{"id":"bad id!"},{"id":"ChIJdef-2"}],"nextPageToken":"tok"}""");
        Assert.Null(err);
        Assert.Equal(new[] { "ChIJabc_1", "ChIJdef-2" }, ids);
        Assert.Equal("tok", next);
        var (none, _, denied) = PlaceLeadRules.ReadSearch(403, """{"error":{"message":"API key not valid"}}""");
        Assert.Empty(none);
        Assert.Contains("API key not valid", denied);
        Assert.Contains("pageToken", PlaceLeadRules.SearchBody("dentist in Katihar, Bihar, India", "tok"));
        Assert.Equal("Kishanganj", PlaceLeadRules.Town("KISHANGANJ")!.Value.Name);
        Assert.Null(PlaceLeadRules.Town("Patna"));

        var d = PlaceLeadRules.ReadDetails("""
        {"id":"ChIJabc_1","displayName":{"text":"Example Clinic (example)"},"formattedAddress":"Line Bazar, Purnia","nationalPhoneNumber":"090000 00001",
         "regularOpeningHours":{"weekdayDescriptions":["Monday: 9 AM – 5 PM"]},"businessStatus":"CLOSED_PERMANENTLY"}
        """)!;
        Assert.Equal("Example Clinic (example)", d.Name);
        Assert.Equal("090000 00001", d.Phone);
        Assert.Single(d.Hours);
        Assert.True(d.ClosedForGood);
        Assert.True(PlaceLeadRules.Open("CallBack"));
        Assert.False(PlaceLeadRules.Open("Added"));
    }

    [Fact]
    public void Doctors_at_clean_addresses_are_known_by_the_id_the_feed_gives()
    {
        const string json = """
        {"success":true,"data":[
          {"id":"F7445125-DF8B-45D9","slug":"dr-a-urology-purnea","name":"Dr A (example)","kind":"partner","gaps":[]},
          {"slug":"dr-b-ent-purnea--9b82","name":"Dr B (example)","kind":"unclaimed","gaps":[]},
          {"slug":"dr-c-ent-purnea","name":"Dr C (example)","gaps":[]}
        ]}
        """;
        var feed = DoctorPresenceRules.ReadFeed(json);
        Assert.Equal(2, feed.Count);
        Assert.Equal("f7445125-df8b-45d9", feed[0].DoctorKey);
        Assert.Equal("9b82", feed[1].DoctorKey);
        var bySlug = feed.ToDictionary(d => d.Slug, d => d.DoctorKey);
        Assert.Equal("f7445125-df8b-45d9", DoctorPresenceRules.KeyOfPage("https://doctordekho.nexeagle.com/doctors/dr-a-urology-purnea?utm_campaign=doctor-listing", bySlug));
        Assert.Equal("f7445125-df8b-45d9", DoctorPresenceRules.KeyOfPage("/doctors/dr-a-urology-purnea--F7445125-DF8B-45D9", bySlug));
        Assert.Null(DoctorPresenceRules.KeyOfPage("/doctors/someone-else", bySlug));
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

    [Fact]
    public void Other_listings_are_compared_with_Doctor_Dekho_in_plain_words()
    {
        Assert.True(ListingRules.SameName("Dr. A. Kumar", "A Kumar (example)") || ListingRules.SameName("Dr. A. Kumar", "A Kumar"));
        Assert.True(ListingRules.SameName("Example Clinic Purnia", "Example Clinic"));
        Assert.False(ListingRules.SameName("Sunrise Hospital", "Dr R Singh"));
        Assert.Equal("9000000001", ListingRules.Phone10("+91 90000 00001"));
        Assert.Equal(new[] { "9000000001", "9000000002" }, ListingRules.Phones("09000000001, +91-90000-00002"));

        var same = ListingRules.Compare("JustDial", "Dr A Kumar", "Example Clinic", "Line Bazar, Purnea 854301", "854301", "Purnea", "+91 90000 00001",
            "Example Clinic", "090000 00001", "Line Bazar, Purnia, Bihar 854301");
        Assert.Empty(same);
        var differs = ListingRules.Compare("JustDial", "Dr A Kumar", "Example Clinic", "Line Bazar, Purnea 854301", "854301", "Purnea", "+91 90000 00001",
            "Sunrise Hospital", "90000 00009", "Katihar 854105");
        Assert.Contains(differs, p => p.StartsWith("Name differs"));
        Assert.Contains(differs, p => p.StartsWith("Phone differs: JustDial shows 9000000009, Doctor Dekho 9000000001"));
        Assert.Contains(differs, p => p.StartsWith("PIN code differs"));
        Assert.Contains("Confirm it with the clinic", ListingRules.Compare("Practo", "Dr B", null, null, null, "Araria", null, null, "9000000003", null).Single());

        Assert.StartsWith("https://www.google.com/maps/search/?api=1&query=", ListingRules.SearchUrl("google", "Dr A Kumar", "Example Clinic", "Purnea"));
        Assert.Contains("site%3Ajustdial.com", ListingRules.SearchUrl("justdial", "Dr A Kumar", null, "Purnea"));
        Assert.False(ListingRules.Valid("facebook"));
    }

    [Fact]
    public void Doctor_records_are_checked_cleaned_and_matched_before_they_are_saved()
    {
        var (row, error) = DoctorRecordRules.Check(new DoctorRecordSave
        {
            Name = "  Dr  Rina   Sharma ", Qualifications = "MBBS, MS", Town = "purnea", Pincode = "854 301", Phone = "+91 98765-43210",
        });
        Assert.Null(error);
        Assert.Equal("Dr Rina Sharma", row!.Name);
        Assert.Equal("Purnia", row.Town);
        Assert.Equal("854301", row.Pincode);
        Assert.Equal("98765 43210", row.Phone);
        Assert.Equal("Confirmed", row.Status);
        Assert.Equal("Doctor", row.Kind);

        Assert.Equal("Give the doctor's or hospital's name.", DoctorRecordRules.Check(new DoctorRecordSave { Name = " " }).Error);
        Assert.Contains("6 digits", DoctorRecordRules.Check(new DoctorRecordSave { Name = "A", Pincode = "12345" }).Error);
        Assert.Contains("not a phone number", DoctorRecordRules.Check(new DoctorRecordSave { Name = "A", Phone = "123" }).Error);
        Assert.Contains("Status is one of", DoctorRecordRules.Check(new DoctorRecordSave { Name = "A", Status = "Done" }).Error);
        Assert.Equal("06454 222333", DoctorRecordRules.Check(new DoctorRecordSave { Name = "A", Phone = "06454 222333" }).Row!.Phone);

        // The same doctor typed twice, with or without "Dr" and the country code, is one row.
        Assert.Equal(DoctorRecordRules.SameKey("Dr. Rina Sharma", "+91 9876543210", null, null), DoctorRecordRules.SameKey("rina sharma", "98765 43210", "Other", "Katihar"));
        Assert.Equal(DoctorRecordRules.SameKey("Dr A Kumar", null, "Sparsh Hospital", "Purnea"), DoctorRecordRules.SameKey("A Kumar", "", "sparsh hospital", "Purnia"));
        Assert.NotEqual(DoctorRecordRules.SameKey("Dr A Kumar", null, "Sparsh Hospital", "Purnia"), DoctorRecordRules.SameKey("Dr A Kumar", null, "Sparsh Hospital", "Katihar"));

        var sorted = DoctorRecordRules.Sort(new[]
        {
            new DoctorRecordRowDto { Name = "B", Town = null },
            new DoctorRecordRowDto { Name = "Z", Town = "Kishanganj", Speciality = "ENT" },
            new DoctorRecordRowDto { Name = "A", Town = "Kishanganj", Speciality = "ENT" },
            new DoctorRecordRowDto { Name = "C", Town = "Katihar" },
        });
        Assert.Equal(new[] { "C", "A", "Z", "B" }, sorted.Select(r => r.Name).ToArray());
    }

    [Fact]
    public void The_feed_gives_each_doctor_their_degree()
    {
        var json = """{"success":true,"data":[{"id":"abc-1","slug":"dr-a-urology-purnea","name":"Dr A","kind":"partner","qualifications":"MBBS, MCh Urology","gaps":[]}]}""";
        Assert.Equal("MBBS, MCh Urology", DoctorPresenceRules.ReadFeed(json).Single().Qualifications);
    }
}
