using System.Text.Json;
using McpServer.Models;
using McpServer.Utilities;

namespace McpServer.Services;

public class CiscoTopologyClient : ICiscoTopologyClient
{
    private readonly IRestconfClient _restconf;
    private readonly ILogger<CiscoTopologyClient> _logger;

    public CiscoTopologyClient(IRestconfClient restconf, ILogger<CiscoTopologyClient> logger)
    {
        _restconf = restconf;
        _logger = logger;
    }

    private static string BaseUrl(string mgmtIp) => $"https://{mgmtIp}/restconf";

    public async Task<DeviceCard?> DiscoverDeviceAsync(string mgmtIp, CancellationToken ct = default)
    {
        var card = new DeviceCard
        {
            DiscoveredAt = DateTime.UtcNow,
            Health = DeviceHealth.Online,
            Platform = "cisco-restconf",
            Capabilities = new DeviceCapabilities
            {
                Restconf = true,
                Ssh = true,
                Gns3Cli = false,
            },
        };

        try
        {
            var json = await _restconf.GetAsync(BaseUrl(mgmtIp),
                "Cisco-IOS-XE-native:native/hostname", ct);
            var raw = ExtractHostname(json);
            if (!string.IsNullOrWhiteSpace(raw))
                card.Name = HostnameNormalizer.Normalize(raw);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "hostname недоступен на {Ip}", mgmtIp);
            card.Health = DeviceHealth.Degraded;
        }

        if (string.IsNullOrWhiteSpace(card.Name))
        {
            _logger.LogWarning("Устройство {Ip} не отдало hostname — фантом", mgmtIp);
            card.IsPhantom = true;
            return card;
        }


        await PopulateOwnAddressesAsync(card, mgmtIp, ct);

        try
        {
            var json = await _restconf.GetAsync(BaseUrl(mgmtIp),
                "Cisco-IOS-XE-device-hardware-oper:device-hardware-data/device-hardware", ct);
            (card.Platform, card.Version) = ExtractPlatformVersion(json);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "platform/version недоступны"); }

        try
        {
            var json = await _restconf.GetAsync(BaseUrl(mgmtIp),
                "Cisco-IOS-XE-cdp-oper:cdp-neighbor-details", ct);
            card.Neighbors = ParseCdpNeighbors(json);

            if (string.IsNullOrWhiteSpace(card.Platform))
            {
                var neighborPlatform = card.Neighbors
                    .Select(n => n.Platform)
                    .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
                if (!string.IsNullOrWhiteSpace(neighborPlatform))
                    card.Platform = neighborPlatform;
            }

            _logger.LogInformation("{Name} ({Ip}): {Count} CDP-соседей",
                card.Name, mgmtIp, card.Neighbors.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CDP недоступен на {Ip}", mgmtIp);
        }

        return card;
    }


    private async Task PopulateOwnAddressesAsync(DeviceCard card, string mgmtIp, CancellationToken ct)
    {
        try
        {
            var json = await _restconf.GetAsync(BaseUrl(mgmtIp),
                "ietf-interfaces:interfaces", ct);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("ietf-interfaces:interfaces", out var root))
                return;
            if (!root.TryGetProperty("interface", out var ifaces)
                || ifaces.ValueKind != JsonValueKind.Array)
                return;

            foreach (var iface in ifaces.EnumerateArray())
            {
                var ifName = GetStr(iface, "name") ?? "";

                if (iface.TryGetProperty("ietf-ip:ipv4", out var v4)
                    && v4.ValueKind == JsonValueKind.Object
                    && v4.TryGetProperty("address", out var addrs)
                    && addrs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in addrs.EnumerateArray())
                    {
                        var ip = GetStr(a, "ip") ?? "";
                        if (string.IsNullOrWhiteSpace(ip)) continue;
                        if (card.Addresses.Any(x => x.Address == ip)) continue;

                        card.Addresses.Add(new DeviceIpAddress
                        {
                            Address = ip,
                            Interface = ifName,
                            Role = IpRole.Unknown
                        });
                    }
                }
            }

            _logger.LogInformation("{Name}: собственных IP-адресов — {Count} ({Addrs})",
                card.Name, card.Addresses.Count,
                string.Join(", ", card.Addresses.Select(a => $"{a.Address}({a.Interface})")));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ietf-interfaces недоступен на {Ip}, fallback на mgmtIp", mgmtIp);

            if (card.Addresses.Count == 0)
            {
                card.Addresses.Add(new DeviceIpAddress
                {
                    Address = mgmtIp,
                    Role = IpRole.Unknown
                });
            }
        }
    }


    private static string? ExtractHostname(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("Cisco-IOS-XE-native:hostname", out var h)
                && h.ValueKind == JsonValueKind.String)
                return h.GetString();
        }
        catch { }
        return null;
    }

    private static (string platform, string version) ExtractPlatformVersion(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var platform = FindStringRecursive(doc.RootElement, "platform-name")
                        ?? FindStringRecursive(doc.RootElement, "platform") ?? "";
            var version = FindStringRecursive(doc.RootElement, "version")
                       ?? FindStringRecursive(doc.RootElement, "software-version") ?? "";
            return (platform, version);
        }
        catch { }
        return ("", "");
    }

    private static string? FindStringRecursive(JsonElement el, string key)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in el.EnumerateObject())
            {
                if (p.Name.Equals(key, StringComparison.OrdinalIgnoreCase)
                    && p.Value.ValueKind == JsonValueKind.String)
                    return p.Value.GetString();
                var nested = FindStringRecursive(p.Value, key);
                if (nested != null) return nested;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                var nested = FindStringRecursive(item, key);
                if (nested != null) return nested;
            }
        }
        return null;
    }


    private List<DeviceNeighbor> ParseCdpNeighbors(string json)
    {
        var result = new List<DeviceNeighbor>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty(
                    "Cisco-IOS-XE-cdp-oper:cdp-neighbor-details", out var root))
                return result;

            if (!root.TryGetProperty("cdp-neighbor-detail", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                _logger.LogWarning("CDP: массив 'cdp-neighbor-detail' не найден");
                return result;
            }

            foreach (var item in list.EnumerateArray())
            {
                var neighbor = ParseNeighbor(item);
                if (neighbor != null) result.Add(neighbor);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CDP parse error");
        }
        return result;
    }

    private DeviceNeighbor? ParseNeighbor(JsonElement item)
    {
        var rawName = GetStr(item, "device-name");
        if (string.IsNullOrEmpty(rawName)) return null;

        var localIntf = GetStr(item, "local-intf-name") ?? "";
        var remoteIntf = GetStr(item, "port-id") ?? "";

        var mgmtAddr = GetStr(item, "mgmt-address");
        if (string.IsNullOrWhiteSpace(mgmtAddr))
            mgmtAddr = GetStr(item, "ip-address");

        var platformName = GetStr(item, "platform-name") ?? "";
        var version = GetStr(item, "version") ?? "";
        var shortVersion = ExtractShortVersion(version);

        return new DeviceNeighbor
        {
            RawName = rawName,
            NormalizedName = HostnameNormalizer.Normalize(rawName),
            MgmtIp = mgmtAddr ?? "",
            Platform = platformName,
            LocalInterface = localIntf,
            RemoteInterface = remoteIntf,
            Version = shortVersion
        };
    }

    /// <summary>
    /// Из длинной строки версии Cisco IOS XE вытаскивает короткую, например "16.9.7".
    /// </summary>
    private static string ExtractShortVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return "";
        var m = System.Text.RegularExpressions.Regex.Match(
            version, @"Version\s+([0-9][0-9A-Za-z().]*)");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static string? GetStr(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        return obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
    }

    private static string? ExtractIpValue(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                return el.GetString();

            case JsonValueKind.Object:
                foreach (var key in new[] { "address", "ip-address", "ipv4-address" })
                    if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                        return v.GetString();
                return null;

            case JsonValueKind.Array:
                foreach (var entry in el.EnumerateArray())
                {
                    var s = ExtractIpValue(entry);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
                return null;
        }
        return null;
    }
}