// Services/CiscoDeviceInfoClient.cs
using System.Text.Json;
using McpServer.Models;

namespace McpServer.Services;

public class CiscoDeviceInfoClient : ICiscoDeviceInfoClient
{
    private readonly IRestconfClient _restconf;
    private readonly ILogger<CiscoDeviceInfoClient> _logger;

    public CiscoDeviceInfoClient(IRestconfClient restconf, ILogger<CiscoDeviceInfoClient> logger)
    {
        _restconf = restconf;
        _logger = logger;
    }

    private static string BaseUrl(string mgmtIp) => $"https://{mgmtIp}/restconf";

    public async Task<DeviceInfo> GetDeviceInfoAsync(string mgmtIp, CancellationToken ct = default)
    {
        var info = new DeviceInfo { MgmtIp = mgmtIp };

        try
        {
            var json = await _restconf.GetAsync(BaseUrl(mgmtIp),
                "Cisco-IOS-XE-native:native/hostname", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("Cisco-IOS-XE-native:hostname", out var h)
                && h.ValueKind == JsonValueKind.String)
                info.Name = h.GetString() ?? "";
        }
        catch (Exception ex) { _logger.LogDebug(ex, "hostname недоступен"); }

        try
        {
            var json = await _restconf.GetAsync(BaseUrl(mgmtIp),
                "Cisco-IOS-XE-native:native/version", ct);
            info.Version = ExtractShortVersion(json);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "version недоступен"); }

        info.Interfaces = await GetInterfacesAsync(mgmtIp, ct);

        return info;
    }

    public async Task<List<InterfaceInfo>> GetInterfacesAsync(string mgmtIp, CancellationToken ct = default)
    {
        var result = new List<InterfaceInfo>();

        string json;
        try
        {
            json = await _restconf.GetAsync(BaseUrl(mgmtIp),
                "ietf-interfaces:interfaces", ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ietf-interfaces недоступен на {Ip}", mgmtIp);
            return result;
        }

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("ietf-interfaces:interfaces", out var root))
            return result;

        if (!root.TryGetProperty("interface", out var list)
            || list.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in list.EnumerateArray())
        {
            var iface = new InterfaceInfo
            {
                Name = GetStr(item, "name") ?? "",
                Description = GetStr(item, "description") ?? "",
                Type = GetStr(item, "type") ?? "",
                Enabled = item.TryGetProperty("enabled", out var en) && en.GetBoolean()
            };

            if (item.TryGetProperty("ietf-ip:ipv4", out var v4)
                && v4.ValueKind == JsonValueKind.Object
                && v4.TryGetProperty("address", out var addrList)
                && addrList.ValueKind == JsonValueKind.Array)
            {
                var first = addrList.EnumerateArray().FirstOrDefault();
                if (first.ValueKind == JsonValueKind.Object)
                {
                    iface.IpAddress = GetStr(first, "ip") ?? "";
                    if (first.TryGetProperty("prefix-length", out var pl) && pl.ValueKind == JsonValueKind.Number)
                    {
                        iface.PrefixLength = pl.GetInt32().ToString();
                    }
                    else if (first.TryGetProperty("netmask", out var nm) && nm.ValueKind == JsonValueKind.String)
                    {
                        iface.PrefixLength = nm.GetString() ?? "";
                    }
                }
            }

            result.Add(iface);
        }

        return result;
    }

    private static string? GetStr(JsonElement obj, string key)
        => obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static string ExtractShortVersion(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("Cisco-IOS-XE-native:version", out var v)
                && v.ValueKind == JsonValueKind.String)
                return v.GetString() ?? "";
        }
        catch { }
        return "";
    }
}