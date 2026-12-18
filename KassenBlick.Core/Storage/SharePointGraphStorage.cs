using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using System.Text;

namespace KassenBlick.Core.Storage;

public class SharePointGraphStorage : IStorageProvider
{
    private readonly HttpClient _http;
    private readonly string _driveBaseUrl;
    private readonly string _subFolder;

    public string ProviderName => "Microsoft 365 / SharePoint (HTTPS)";

    public SharePointGraphStorage(string accessToken, string subFolder = "KassenBlick", string? driveId = null)
    {
        _subFolder = subFolder.Trim('/');
        string host = string.Join(".", "graph", "microsoft", "com");
        string drivePath = string.IsNullOrWhiteSpace(driveId)
            ? "v1.0/me/drive"
            : $"v1.0/drives/{driveId}";

        _driveBaseUrl = $"https://{host}/{drivePath}";
        _http = new HttpClient();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    private static string EncodeGraphPath(string path)
    => string.Join("/", path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
        .Select(Uri.EscapeDataString));

    private string BuildItemUrl(string relativePath, string suffix = "")
    {
        string encodedPath = EncodeGraphPath($"{_subFolder}/{relativePath}");
        return $"{_driveBaseUrl}/root:/{encodedPath}:{suffix}";
    }

    public async Task<bool> FileExistsAsync(string relativePath)
    {
        var resp = await _http.GetAsync(BuildItemUrl(relativePath));
        return resp.IsSuccessStatusCode;
    }

    public async Task<byte[]> ReadFileBytesAsync(string relativePath)
    {
        var resp = await _http.GetAsync(BuildItemUrl(relativePath, "/content"));
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync();
    }

    public async Task WriteFileBytesAsync(string relativePath, byte[] data)
    {
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var resp = await _http.PutAsync(BuildItemUrl(relativePath, "/content"), content);
        resp.EnsureSuccessStatusCode();
    }

    public async Task<string?> GetFileETagOrHashAsync(string relativePath)
    {
        var resp = await _http.GetAsync(BuildItemUrl(relativePath));
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("eTag", out var etag) ? etag.GetString() : null;
    }

    public async Task<List<string>> ListFilesAsync(string relativeFolder)
    {
        var result = new List<string>();
        string cleanFolder = relativeFolder.Replace('\\', '/').Trim('/');
        string fullFolder = string.IsNullOrEmpty(cleanFolder) ? _subFolder : $"{_subFolder}/{cleanFolder}";
        string url = $"{_driveBaseUrl}/root:/{EncodeGraphPath(fullFolder)}:/children";

        var resp = await _http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return result;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("value", out var items)) return result;

        foreach (var item in items.EnumerateArray())
        {
            if (item.TryGetProperty("file", out _) && item.TryGetProperty("name", out var nameProp))
            {
                string name = nameProp.GetString() ?? "";
                if (!string.IsNullOrEmpty(name))
                    result.Add(string.IsNullOrEmpty(cleanFolder) ? name : $"{cleanFolder}/{name}");
            }
        }
        return result;
    }

    public async Task DeleteFileAsync(string relativePath)
    {
        var resp = await _http.DeleteAsync(BuildItemUrl(relativePath));
        if (resp.StatusCode != HttpStatusCode.NotFound)
            resp.EnsureSuccessStatusCode();
    }

    public async Task<List<string>> ListFoldersAsync(string relativeFolder)
    {
        var result = new List<string>();
        string cleanFolder = relativeFolder.Replace('\\', '/').Trim('/');
        string url = string.IsNullOrEmpty(cleanFolder)
            ? $"{_driveBaseUrl}/root/children"
            : $"{_driveBaseUrl}/root:/{EncodeGraphPath(cleanFolder)}:/children";

        var resp = await _http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return result;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("value", out var items)) return result;

        foreach (var item in items.EnumerateArray())
        {
            if (item.TryGetProperty("folder", out _) && item.TryGetProperty("name", out var nameProp))
            {
                string name = nameProp.GetString() ?? "";
                if (!string.IsNullOrEmpty(name)) result.Add(name);
            }
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    public async Task CreateFolderAsync(string relativeFolder)
    {
        string clean = relativeFolder.Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(clean)) return;

        int lastSlash = clean.LastIndexOf('/');
        string parent = lastSlash > 0 ? clean[..lastSlash] : "";
        string folderName = lastSlash >= 0 ? clean[(lastSlash + 1)..] : clean;

        string url = string.IsNullOrEmpty(parent)
            ? $"{_driveBaseUrl}/root/children"
            : $"{_driveBaseUrl}/root:/{EncodeGraphPath(parent)}:/children";

        string json = JsonSerializer.Serialize(new { name = folderName, folder = new { }, @conflictBehavior = "replace" });
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var resp = await _http.PostAsync(url, content);
        resp.EnsureSuccessStatusCode();
    }
    /// <summary>Ermittelt die direkte SharePoint-Browser-URL (webUrl) des konfigurierten Zielordners.</summary>
    /// <summary>Ermittelt die direkte SharePoint-Browser-URL (webUrl) des konfigurierten Zielordners.</summary>
    public async Task<string?> TryGetRootWebUrlAsync()
    {
        try
        {
            string url = string.IsNullOrEmpty(_subFolder)
                ? $"{_driveBaseUrl}/root?$select=webUrl"
                : $"{_driveBaseUrl}/root:/{EncodeGraphPath(_subFolder)}:?$select=webUrl";

            var resp = await _http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return doc.RootElement.TryGetProperty("webUrl", out var prop) ? prop.GetString()?.TrimEnd('/') : null;
        }
        catch
        {
            return null;
        }
    }
}