// Services/TopologyDiscoveryService.cs
using McpServer.Models;
using McpServer.Utilities;
using Microsoft.Extensions.Options;

namespace McpServer.Services;

public class TopologyDiscoveryService : ITopologyDiscoveryService
{
    private readonly ICiscoTopologyClient _cisco;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<TopologyDiscoveryService> _logger;
    private readonly TopologyDiscoveryOptions _options;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public TopologyDiscoveryService(
        ICiscoTopologyClient cisco,
        DeviceRegistry registry,
        ILogger<TopologyDiscoveryService> logger,
        IOptions<TopologyDiscoveryOptions> options)
    {
        _cisco = cisco;
        _registry = registry;
        _logger = logger;
        _options = options.Value;
    }

    public async Task<DiscoveryResult> DiscoverAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try { return await DiscoverInternalAsync(ct); }
        finally { _lock.Release(); }
    }

    private async Task<DiscoveryResult> DiscoverInternalAsync(CancellationToken ct)
    {
        var result = new DiscoveryResult();
        var visitedIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedHostnames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string ip, int depth)>();

        foreach (var seed in _options.SeedDevices)
            queue.Enqueue((seed, 0));

        _logger.LogInformation("Discovery от seed: {Seeds}", string.Join(", ", _options.SeedDevices));

        while (queue.Count > 0 && result.Devices.Count < _options.MaxDevices)
        {
            ct.ThrowIfCancellationRequested();

            var (ip, depth) = queue.Dequeue();
            if (visitedIps.Contains(ip)) continue;
            visitedIps.Add(ip);
            result.VisitedIps.Add(ip);

            if (depth > _options.MaxDepth) continue;

            DeviceCard? card = null;
            try { card = await _cisco.DiscoverDeviceAsync(ip, ct); }
            catch (Exception ex) { _logger.LogWarning(ex, "Ошибка discovery {Ip}", ip); }

            if (card == null || string.IsNullOrWhiteSpace(card.Name))
            {
                result.PhantomIps.Add(ip);
                _logger.LogWarning("Устройство {Ip} не идентифицировано (hostname пуст) — пропущено", ip);
                if (_options.SkipUnidentifiedDevices) continue;
            }

            var hostname = HostnameNormalizer.Normalize(card.Name);
            if (string.IsNullOrWhiteSpace(hostname))
            {
                result.PhantomIps.Add(ip);
                continue;
            }

            if (visitedHostnames.Contains(hostname))
            {
                _logger.LogInformation(
                    "IP {Ip} соответствует уже известному устройству {Hostname} — пропущено",
                    ip, hostname);
                continue;
            }
            visitedHostnames.Add(hostname);

            ClassifyAddresses(card);

            foreach (var n in card.Neighbors)
            {
                n.NormalizedName = HostnameNormalizer.Normalize(n.RawName);
                n.IsManagementAddress = IsManagementIp(n.MgmtIp);

                if (string.IsNullOrWhiteSpace(n.MgmtIp))
                {
                    _logger.LogDebug("Сосед {Name} без IP — пропущено", n.NormalizedName);
                    continue;
                }

                if (!n.IsManagementAddress)
                {
                    result.SkippedDataPlaneIps.Add(n.MgmtIp);
                    _logger.LogDebug(
                        "Сосед {Name} ({Ip}) — data-plane, не обходим отдельно",
                        n.NormalizedName, n.MgmtIp);
                    continue;
                }

                if (visitedIps.Contains(n.MgmtIp)) continue;
                if (visitedHostnames.Contains(n.NormalizedName)) continue;

                queue.Enqueue((n.MgmtIp, depth + 1));
            }

            result.Devices.Add(card);
        }

        FillMissingNeighborIps(result.Devices);

        _registry.ReplaceByPlatform("cisco-restconf", result.Devices);

        _logger.LogInformation(
            "Discovery завершён: устройств={Count}, визитов={Visited}, " +
            "фантомов={Phantom}, data-plane пропущено={Dp}, ошибок={Fail}",
            result.Devices.Count, result.VisitedIps.Count,
            result.PhantomIps.Count, result.SkippedDataPlaneIps.Count, result.FailedIps.Count);

        return result;
    }

    private void ClassifyAddresses(DeviceCard card)
    {
        if (card.Addresses.Count == 0 && !string.IsNullOrEmpty(card.MgmtIp))
        {
            card.Addresses.Add(new DeviceIpAddress
            {
                Address = card.MgmtIp,
                Role = IsManagementIp(card.MgmtIp) ? IpRole.Management : IpRole.DataPlane
            });
        }

        foreach (var addr in card.Addresses)
        {
            if (addr.Role == IpRole.Unknown)
                addr.Role = IsManagementIp(addr.Address) ? IpRole.Management : IpRole.DataPlane;
        }
    }

    private bool IsManagementIp(string ip) =>
        !string.IsNullOrWhiteSpace(_options.ManagementCidr)
        && HostnameNormalizer.IsInSubnet(ip, _options.ManagementCidr);

    private void FillMissingNeighborIps(List<DeviceCard> devices)
    {
        var hostnameToMgmt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in devices)
        {
            if (!string.IsNullOrEmpty(d.MgmtIp))
                hostnameToMgmt[d.Name] = d.MgmtIp;
        }

        foreach (var d in devices)
        {
            foreach (var n in d.Neighbors)
            {
                if (string.IsNullOrEmpty(n.MgmtIp)
                    && !string.IsNullOrEmpty(n.NormalizedName)
                    && hostnameToMgmt.TryGetValue(n.NormalizedName, out var ip))
                {
                    n.MgmtIp = ip;
                    n.IsManagementAddress = true;
                }
            }
        }
    }
}