// Resources/PlatformListResource.cs
using System.ComponentModel;
using System.Text.Json;
using McpServer.Services;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace McpServer.Resources;

[McpServerResourceType]
public class PlatformListResource
{
    private readonly DeviceRegistry _registry;

    public PlatformListResource(DeviceRegistry registry) => _registry = registry;

    [McpServerResource(Name = "network://platforms")]
    [Description("Список доступных платформ и устройств на них.")]
    public string GetPlatforms()
    {
        var grouped = _registry.All()
            .GroupBy(d => string.IsNullOrEmpty(d.Platform) ? "unknown" : d.Platform)
            .Select(g => new
            {
                id = g.Key,
                name = MapToFriendlyName(g.Key),
                device_count = g.Count(),
                devices = g.Select(d => new
                {
                    name = d.Name,
                    mgmt_ip = d.MgmtIp,
                    capabilities = new
                    {
                        restconf = d.Capabilities.Restconf,
                        ssh = d.Capabilities.Ssh,
                        gns3_cli = d.Capabilities.Gns3Cli
                    },
                    nodeId = d.ContainerId
                }),
            }).ToList();

        return JsonSerializer.Serialize(
            new { platforms = grouped },
            new JsonSerializerOptions { WriteIndented = true });
    }

    private static string MapToFriendlyName(string platform) => platform switch
    {
        "gns3" => "GNS3 (CLI)",
        "cisco-restconf" => "Cisco (RESTCONF)",
        "unknown" => "unknown (no platform set!)",
        _ => platform
    };
}