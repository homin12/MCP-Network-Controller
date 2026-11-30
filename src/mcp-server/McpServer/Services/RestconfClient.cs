using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;

namespace McpServer.Services;

public class RestconfClient : IRestconfClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<RestconfClient> _logger;
    private readonly RestconfOptions _options;

    public RestconfClient(HttpClient httpClient, ILogger<RestconfClient> logger,
        IOptions<RestconfOptions> options)
    {
        _httpClient = httpClient;
        _logger = logger;
        _options = options.Value;
    }

    private HttpRequestMessage BuildRequest(HttpMethod method, string url, string? payload = null)
    {
        var req = new HttpRequestMessage(method, url);
        var auth = Convert.ToBase64String(
            Encoding.ASCII.GetBytes($"{_options.Username}:{_options.Password}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/yang-data+json"));
        req.Headers.Add("X-Remote-User", _options.Username);

        if (payload != null)
        {
            req.Content = new StringContent(payload, Encoding.UTF8, "application/yang-data+json");
        }
        return req;
    }

    private static string BuildUrl(string baseUrl, string dataPath)
    {
        return $"{baseUrl.TrimEnd('/')}/data/{dataPath.TrimStart('/')}";
    }

    public async Task<string> GetAsync(string baseUrl, string dataPath, CancellationToken ct = default)
    {
        var url = BuildUrl(baseUrl, dataPath);
        _logger.LogInformation("RESTCONF GET {Url}", url);

        var req = BuildRequest(HttpMethod.Get, url);
        var resp = await _httpClient.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("RESTCONF GET {Url} → {Status}: {Body}", url, resp.StatusCode, body);
            throw new HttpRequestException($"RESTCONF GET failed ({resp.StatusCode}): {body}");
        }
        return body;
    }

    public async Task<string> PatchAsync(string baseUrl, string dataPath, string jsonPayload,
        CancellationToken ct = default)
    {
        var url = BuildUrl(baseUrl, dataPath);
        _logger.LogInformation("RESTCONF PATCH {Url}", url);

        var req = BuildRequest(HttpMethod.Patch, url, jsonPayload);
        var resp = await _httpClient.SendAsync(req, ct);

        if (!resp.IsSuccessStatusCode)
        {
            var errorBody = await resp.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("RESTCONF PATCH {Url} → {Status}: {Body}", url, resp.StatusCode, errorBody);
            throw new HttpRequestException($"RESTCONF PATCH failed ({resp.StatusCode}): {errorBody}");
        }

        if (resp.StatusCode == System.Net.HttpStatusCode.NoContent)
        {
            return "OK";
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(body) ? "OK" : body;
    }

    public async Task<string> PutAsync(string baseUrl, string dataPath, string jsonPayload,
        CancellationToken ct = default)
    {
        var url = BuildUrl(baseUrl, dataPath);
        _logger.LogInformation("RESTCONF PUT {Url}", url);

        var req = BuildRequest(HttpMethod.Put, url, jsonPayload);
        var resp = await _httpClient.SendAsync(req, ct);

        if (!resp.IsSuccessStatusCode)
        {
            var errorBody = await resp.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("RESTCONF PUT {Url} → {Status}: {Body}", url, resp.StatusCode, errorBody);
            throw new HttpRequestException($"RESTCONF PUT failed ({resp.StatusCode}): {errorBody}");
        }

        if (resp.StatusCode == System.Net.HttpStatusCode.NoContent)
        {
            return "OK";
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(body) ? "OK" : body;
    }

    public async Task<string> DeleteAsync(string baseUrl, string dataPath, CancellationToken ct = default)
    {
        var url = BuildUrl(baseUrl, dataPath);
        _logger.LogInformation("RESTCONF DELETE {Url}", url);

        var req = BuildRequest(HttpMethod.Delete, url);
        var resp = await _httpClient.SendAsync(req, ct);

        if (!resp.IsSuccessStatusCode)
        {
            var errorBody = await resp.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("RESTCONF DELETE {Url} → {Status}: {Body}", url, resp.StatusCode, errorBody);
            throw new HttpRequestException($"RESTCONF DELETE failed ({resp.StatusCode}): {errorBody}");
        }

        if (resp.StatusCode == System.Net.HttpStatusCode.NoContent)
        {
            return "OK";
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(body) ? "OK" : body;
    }
}