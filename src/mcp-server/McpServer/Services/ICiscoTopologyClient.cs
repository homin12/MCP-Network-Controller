using McpServer.Models;

namespace McpServer.Services;

public interface ICiscoTopologyClient
{
    Task<DeviceCard?> DiscoverDeviceAsync(string mgmtIp, CancellationToken ct = default);
}