namespace CMSAPI.Application.Models;

/// <summary>
/// Where the document editor (ONLYOFFICE Docs) runs, and the secret it shares with this API.
/// Office:DocumentServerUrl   the editor's address as browsers reach it, e.g. http://151.185.45.77:8085
/// Office:JwtSecret           the same value as JWT_SECRET in the editor's container
/// Office:CallbackBaseUrl     this API's address as the editor's server reaches it, e.g. http://151.185.45.77:5002
///                            (left out: the address the browser used)
/// Office:InternalUrl         optional: another address of the editor that this API may fetch saved files from
/// </summary>
public class OfficeSettings
{
    public string? DocumentServerUrl { get; set; }
    public string? JwtSecret { get; set; }
    public string? CallbackBaseUrl { get; set; }
    public string? InternalUrl { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(DocumentServerUrl) && !string.IsNullOrWhiteSpace(JwtSecret) && JwtSecret!.Length >= 32;
}

/// <summary>What the browser needs to open a document in the editor: where the editor is, and its signed settings.</summary>
public class OfficeOpenDto
{
    public string DocumentServerUrl { get; set; } = string.Empty;
    /// <summary>The editor's settings, with "token" (the same settings, signed) inside.</summary>
    public Dictionary<string, object?> Config { get; set; } = new Dictionary<string, object?>();
    public bool CanEdit { get; set; }
    public int VersionNumber { get; set; }
}

public class OfficeOpenRequest
{
    public bool Edit { get; set; }
    /// <summary>True for the small preview inside the document page; false for full screen.</summary>
    public bool Embedded { get; set; }
}
