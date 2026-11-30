using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

// Unclaimed doctors on Doctor Dekho (claude/unclaimed-doctors-plan.md). The data is in the 1HMS database; this passes CMS calls on to
// 1HMSAPI's /internal/unclaimed routes after the CMS login and permission checks. showMobile is true only for requests.handle.
public interface IUnclaimedDoctorsService
{
    Task<HealthWikiProxyResponse> GetAsync(string path, string? query, string actor, bool showMobile);
    Task<HealthWikiProxyResponse> SendAsync(HttpMethod method, string path, JsonElement? body, string actor, bool showMobile);
    Task<HealthWikiProxyResponse> UploadAsync(string path, string fileName, string contentType, Stream content, string actor);
    Task<UnclaimedFile?> DownloadAsync(string path, string actor);
}

public sealed record UnclaimedFile(byte[] Content, string ContentType, string FileName);
