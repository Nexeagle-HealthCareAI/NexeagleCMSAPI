namespace CMSAPI.Application.Models;

// Site content for nexeagle.com (script 57). Each section is kept as JSON in these shapes (camelCase).

public class SiteNumber { public string Value { get; set; } = string.Empty; public string Label { get; set; } = string.Empty; }
public class SiteNumbers
{
    public List<SiteNumber> Items { get; set; } = new();
    /// <summary>Adds "4 + 1 · hospitals and a diagnostic centre live in Bihar", counted from the shown customers.</summary>
    public bool LiveSitesFromCustomers { get; set; } = true;
}

public class SiteCustomer
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Place { get; set; }
    public string? State { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Url { get; set; }
    public string? Logo { get; set; }
    public string Initials { get; set; } = string.Empty;
    public bool Shown { get; set; } = true;
}
public class SiteCustomers { public List<SiteCustomer> Items { get; set; } = new(); }

public class SiteContact
{
    public string Phone { get; set; } = string.Empty;
    public string Whatsapp { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Office { get; set; } = string.Empty;
    public string? Linkedin { get; set; }
}

public class SiteFaq { public string Q { get; set; } = string.Empty; public string A { get; set; } = string.Empty; }
public class SiteFaqs { public List<SiteFaq> Items { get; set; } = new(); }

public class SiteNotice
{
    public bool On { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? LinkText { get; set; }
    public string? Link { get; set; }
}

/// <summary>One section in the CMS: the draft (or the published copy, or the site's own text when neither exists).</summary>
public class SiteContentSectionDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Where { get; set; } = string.Empty;
    public System.Text.Json.JsonElement Draft { get; set; }
    public System.Text.Json.JsonElement Published { get; set; }
    /// <summary>The draft differs from what the site shows.</summary>
    public bool Changed { get; set; }
    /// <summary>Never published: the site still shows the text in its own code (the same as Published here).</summary>
    public bool FromSiteCode { get; set; }
    public string? DraftByName { get; set; }
    public DateTime? DraftAt { get; set; }
    public string? PublishedByName { get; set; }
    public DateTime? PublishedAt { get; set; }
}

public class SiteContentDto
{
    public string Site { get; set; } = "nexeagle";
    public List<SiteContentSectionDto> Sections { get; set; } = new();
}

public class SiteContentPublish
{
    /// <summary>Sections to publish; empty or missing publishes every changed section.</summary>
    public List<string>? Keys { get; set; }
}
