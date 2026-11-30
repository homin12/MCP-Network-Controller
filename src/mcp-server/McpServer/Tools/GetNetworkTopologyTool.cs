using System.ComponentModel;
using System.Text.Json;
using McpServer.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpServer.Tools;

[McpServerToolType]
public class GetNetworkTopologyTool
{
    private readonly ITopologyDiscoveryService _discovery;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<GetNetworkTopologyTool> _logger;

    public GetNetworkTopologyTool(
        ITopologyDiscoveryService discovery,
        DeviceRegistry registry,
        ILogger<GetNetworkTopologyTool> logger)
    {
        _discovery = discovery;
        _registry = registry;
        _logger = logger;
    }


    [McpServerTool(Name = "cisco-restconf_get_network_topology")]
    [Description("Обнаруживает топологию сети CDP. " +
        "Возвращает список устройств и связей между ними.")]
    public async Task<CallToolResult> GetTopologyAsync(
        [Description("Если true — выполнить discovery заново (иначе — вернуть кэш, если есть).")]
        bool refresh = true)
    {
        try
        {
            if (refresh || _registry.All().Count == 0)
            {
                var result = await _discovery.DiscoverAsync();
                return new CallToolResult
                {
                    IsError = false,
                    Content = [new TextContentBlock { Text = JsonSerializer.Serialize(BuildTopologyPayload(result),
                new JsonSerializerOptions { WriteIndented = true }) }]
                };
            }

            var cached = new DiscoveryResult { Devices = _registry.All().ToList() };
            return new CallToolResult
            {
                IsError = false,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(BuildTopologyPayload(cached),
                new JsonSerializerOptions { WriteIndented = true }) }]
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ошибка discovery");
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"Discovery failed: {ex.Message}" }]
            };
        }
    }

    private static string BuildTopologyPayload(DiscoveryResult result)
    {
        var payload = new
        {
            timestamp = result.Timestamp.ToString("O"),
            device_count = result.Devices.Count,
            devices = result.Devices.Select(d => new
            {
                name = d.Name,
                mgmt_ip = d.MgmtIp,
                all_addresses = d.Addresses.Select(a => new
                {
                    address = a.Address,
                    role = a.Role.ToString().ToLowerInvariant(),
                    @interface = a.Interface
                }),
                platform = d.Platform,
                version = d.Version,
                health = d.Health.ToString().ToLowerInvariant(),
                neighbors = d.Neighbors.Select(n => new
                {
                    name = n.NormalizedName,
                    raw_name = n.RawName,
                    mgmt_ip = n.MgmtIp,
                    local_interface = n.LocalInterface,
                    remote_interface = n.RemoteInterface,
                    platform = n.Platform,
                    is_management = n.IsManagementAddress
                })
            }),
            skipped_data_plane_ips = result.SkippedDataPlaneIps,
            phantom_ips = result.PhantomIps,
            failed_ips = result.FailedIps
        };

        return JsonSerializer.Serialize(payload,
            new JsonSerializerOptions { WriteIndented = true });
    }
}