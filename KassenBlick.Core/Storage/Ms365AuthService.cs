using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Identity.Client;

namespace KassenBlick.Core.Storage;

public class Ms365AuthService
{
    private static readonly object _cacheFileLock = new();
    private const string DefaultPublicClientId = "cd221486-5110-4eab-b013-c1f76e0adb65";
    private static readonly string[] Scopes = { "User.Read", "Files.ReadWrite.All", "Sites.ReadWrite.All" };
    private readonly string _cacheFilePath;

    public Ms365AuthService(string appDataFolder)
    {
        Directory.CreateDirectory(appDataFolder);
        _cacheFilePath = Path.Combine(appDataFolder, "msal_token_cache.dpapi");
    }

    private IPublicClientApplication BuildClient(string? customClientId, string? customTenantId)
    {
        string clientId = string.IsNullOrWhiteSpace(customClientId) ? DefaultPublicClientId : customClientId.Trim();
        string tenant = string.IsNullOrWhiteSpace(customTenantId) ? "organizations" : customTenantId.Trim().Trim('/');
        string authority = new UriBuilder("https", "login." + "microsoftonline.com") { Path = "/" + tenant }.Uri.AbsoluteUri;

        var app = PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority(authority)
            .WithDefaultRedirectUri()
            .Build();

        app.UserTokenCache.SetBeforeAccess(args =>
        {
            lock (_cacheFileLock)
            {
                if (File.Exists(_cacheFilePath))
                {
                    byte[] encrypted = File.ReadAllBytes(_cacheFilePath);
                    args.TokenCache.DeserializeMsalV3(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
                }
            }
        });

        app.UserTokenCache.SetAfterAccess(args =>
        {
            if (!args.HasStateChanged) return;
            lock (_cacheFileLock)
            {
                byte[] raw = args.TokenCache.SerializeMsalV3();
                byte[] encrypted = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
                string tmp = _cacheFilePath + ".tmp";
                File.WriteAllBytes(tmp, encrypted);
                File.Move(tmp, _cacheFilePath, overwrite: true);
            }
        });

        return app;
    }

    public async Task<(string AccessToken, string AccountEmail)> SignInInteractiveAsync(string? clientId, string? tenantId, string? loginHint = null)
    {
        var app = BuildClient(clientId, tenantId);
        var builder = app.AcquireTokenInteractive(Scopes).WithPrompt(Prompt.SelectAccount);
        if (!string.IsNullOrWhiteSpace(loginHint))
            builder = builder.WithLoginHint(loginHint.Trim());

        var result = await builder.ExecuteAsync();
        return (result.AccessToken, result.Account?.Username ?? "");
    }

    public async Task<string?> AcquireTokenSilentOrInteractiveAsync(string? clientId, string? tenantId, string? loginHint = null)
    {
        var app = BuildClient(clientId, tenantId);
        var accounts = await app.GetAccountsAsync();
        var account = accounts.FirstOrDefault(a => string.Equals(a.Username, loginHint, StringComparison.OrdinalIgnoreCase))
                      ?? accounts.FirstOrDefault();

        if (account != null)
        {
            try
            {
                var silent = await app.AcquireTokenSilent(Scopes, account).ExecuteAsync();
                return silent.AccessToken;
            }
            catch (MsalUiRequiredException) { }
        }

        var interactive = await SignInInteractiveAsync(clientId, tenantId, loginHint);
        return interactive.AccessToken;
    }
    public async Task<string?> AcquireTokenSilentOnlyAsync(string? clientId, string? tenantId, string? loginHint = null)
    {
        var app = BuildClient(clientId, tenantId);
        var accounts = await app.GetAccountsAsync();
        var account = accounts.FirstOrDefault(a => string.Equals(a.Username, loginHint, StringComparison.OrdinalIgnoreCase))
                      ?? accounts.FirstOrDefault();

        if (account == null) return null;

        try
        {
            var silent = await app.AcquireTokenSilent(Scopes, account).ExecuteAsync();
            return silent.AccessToken;
        }
        catch
        {
            return null;
        }
    }

    public async Task<(string DriveId, string SubFolder, string DisplayLocation)> ResolveSharePointUrlAsync(string accessToken, string sharePointFolderUrl)
    {
        string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(sharePointFolderUrl.Trim()))
            .TrimEnd('=').Replace('/', '_').Replace('+', '-');
        string encodedShareId = "u!" + base64;

        var graphUri = new UriBuilder("https", "graph." + "microsoft.com")
        {
            Path = $"/v1.0/shares/{encodedShareId}/driveItem"
        }.Uri;

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var resp = await http.GetAsync(graphUri);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        string folderName = root.GetProperty("name").GetString() ?? "KassenBlick";
        var parentRef = root.GetProperty("parentReference");
        string driveId = parentRef.GetProperty("driveId").GetString() ?? "";
        string parentPath = parentRef.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";

        int rootIdx = parentPath.IndexOf("root:", StringComparison.OrdinalIgnoreCase);
        string subParent = rootIdx >= 0 ? parentPath[(rootIdx + 5)..].Trim('/') : "";
        string fullSubFolder = string.IsNullOrEmpty(subParent) ? folderName : $"{subParent}/{folderName}";

        return (driveId, fullSubFolder, $"{fullSubFolder} (Drive: {driveId[..Math.Min(10, driveId.Length)]}...)");
    }
    public async Task<System.Collections.Generic.List<(string DriveId, string DisplayName, string WebUrl)>> GetAvailableSharePointDrivesAsync(string accessToken)
    {
        var list = new System.Collections.Generic.List<(string, string, string)>();
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        // 1. Persönliches OneDrive for Business + alle SharePoint-Websites abrufen
        var sitesUri = new UriBuilder("https", "graph." + "microsoft.com") { Path = "/v1.0/sites", Query = "search=*" }.Uri;
        var sitesResp = await http.GetAsync(sitesUri);
        if (!sitesResp.IsSuccessStatusCode) return list;

        using var sitesDoc = JsonDocument.Parse(await sitesResp.Content.ReadAsStringAsync());
        if (!sitesDoc.RootElement.TryGetProperty("value", out var sites)) return list;

        foreach (var site in sites.EnumerateArray())
        {
            string siteId = site.GetProperty("id").GetString() ?? "";
            string siteName = site.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "SharePoint" : "SharePoint";
            if (string.IsNullOrEmpty(siteId)) continue;

            var drivesUri = new UriBuilder("https", "graph." + "microsoft.com") { Path = $"/v1.0/sites/{siteId}/drives" }.Uri;
            var drivesResp = await http.GetAsync(drivesUri);

            if (!drivesResp.IsSuccessStatusCode) continue;

            using var drivesDoc = JsonDocument.Parse(await drivesResp.Content.ReadAsStringAsync());
            if (!drivesDoc.RootElement.TryGetProperty("value", out var drives)) continue;

            foreach (var d in drives.EnumerateArray())
            {
                string driveId = d.GetProperty("id").GetString() ?? "";
                string driveName = d.TryGetProperty("name", out var dName) ? dName.GetString() ?? "Dokumente" : "Dokumente";
                string webUrl = d.TryGetProperty("webUrl", out var wUrl) ? wUrl.GetString() ?? "" : "";
                if (!string.IsNullOrEmpty(driveId))
                    list.Add((driveId, $"{siteName} → {driveName}", webUrl));
            }
        }
        return list;
    }
    public async Task<string> GetUserDisplayNameAsync(string accessToken)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var uri = new UriBuilder("https", "graph." + "microsoft.com") { Path = "/v1.0/me" }.Uri;
        var resp = await http.GetAsync(uri);
        if (!resp.IsSuccessStatusCode) return "";

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "";
    }
}
