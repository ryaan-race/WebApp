using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MdmServer.Services;

/// <summary>
/// Sends Firebase Cloud Messaging (HTTP v1) data messages that wake the agent so it checks in immediately.
/// Messages carry no data beyond "sync": commands are still fetched over the authenticated agent API.
/// </summary>
public class Firebase(StoragePaths paths, IHttpClientFactory http, ILogger<Firebase> log, SecretProtector secrets)
{
    private string? _accessToken;
    private DateTime _tokenExpires;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public record ClientConfig(string ProjectId, string AppId, string ApiKey, string SenderId);

    public bool CanSend => File.Exists(paths.FirebaseServiceAccount);

    /// <summary>The Android app settings from google-services.json, handed to the agent so it can register for push.</summary>
    public ClientConfig? GetClientConfig()
    {
        if (!File.Exists(paths.FirebaseClientConfig)) return null;
        try { return ParseClientConfig(File.ReadAllText(paths.FirebaseClientConfig)); } catch { return null; }
    }

    public static ClientConfig ParseClientConfig(string json)
    {
        var root = JsonNode.Parse(json)!;
        var info = root["project_info"]!;
        var clients = root["client"]!.AsArray();
        var client = clients.FirstOrDefault(c => (string?)c?["client_info"]?["android_client_info"]?["package_name"] == AgentInfo.PackageName)
                     ?? throw new InvalidOperationException($"google-services.json has no Android app with package {AgentInfo.PackageName}. Add that app in the Firebase console.");
        return new ClientConfig(
            (string)info["project_id"]!,
            (string)client["client_info"]!["mobilesdk_app_id"]!,
            (string)client["api_key"]![0]!["current_key"]!,
            (string)info["project_number"]!);
    }

    public static void ValidateServiceAccount(string json)
    {
        var root = JsonNode.Parse(json) ?? throw new InvalidOperationException("Not JSON.");
        if ((string?)root["type"] != "service_account" || root["private_key"] == null || root["client_email"] == null || root["project_id"] == null)
            throw new InvalidOperationException("That is not a Firebase service account key file.");
    }

    /// <summary>Wakes the given devices. Failures are logged and never thrown: the device still checks in on its timer.</summary>
    public void WakeInBackground(IEnumerable<string?> tokens)
    {
        var list = tokens.Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList();
        if (list.Count == 0 || !CanSend) return;
        _ = Task.Run(async () =>
        {
            foreach (var t in list)
            {
                try { await Send(t!); }
                catch (Exception e) { log.LogWarning(e, "FCM send failed"); }
            }
        });
    }

    public async Task Send(string token)
    {
        var sa = JsonNode.Parse(secrets.Unprotect(await File.ReadAllTextAsync(paths.FirebaseServiceAccount)))!;
        var projectId = (string)sa["project_id"]!;
        var access = await GetAccessToken(sa);
        var body = new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["token"] = token,
                ["data"] = new JsonObject { ["action"] = "sync" },
                ["android"] = new JsonObject { ["priority"] = "high", ["ttl"] = "600s" }
            }
        };
        var client = http.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{projectId}/messages:send")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var res = await client.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"FCM returned {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
    }

    /// <summary>OAuth2 service-account flow: sign a JWT with the key from the JSON file and exchange it for an access token.</summary>
    private async Task<string> GetAccessToken(JsonNode sa)
    {
        await _lock.WaitAsync();
        try
        {
            if (_accessToken != null && DateTime.UtcNow < _tokenExpires) return _accessToken;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string B64(byte[] b) => Security.Base64Url(b);
            var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
            var claims = B64(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                ["iss"] = (string)sa["client_email"]!,
                ["scope"] = "https://www.googleapis.com/auth/firebase.messaging",
                ["aud"] = "https://oauth2.googleapis.com/token",
                ["iat"] = now,
                ["exp"] = now + 3600
            }));
            using var rsa = RSA.Create();
            rsa.ImportFromPem((string)sa["private_key"]!);
            var sig = B64(rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            var client = http.CreateClient();
            using var res = await client.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = $"{header}.{claims}.{sig}"
            }));
            var json = JsonNode.Parse(await res.Content.ReadAsStringAsync())!;
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Google sign-in for FCM failed: {json["error_description"] ?? json["error"]}");
            _accessToken = (string)json["access_token"]!;
            _tokenExpires = DateTime.UtcNow.AddSeconds((int)json["expires_in"]! - 120);
            return _accessToken;
        }
        finally { _lock.Release(); }
    }
}
