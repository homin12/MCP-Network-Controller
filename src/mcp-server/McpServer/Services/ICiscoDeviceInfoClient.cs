// Services/ICiscoDeviceInfoClient.cs
using McpServer.Models;

namespace McpServer.Services;

public interface ICiscoDeviceInfoClient
{
    Task<DeviceInfo> GetDeviceInfoAsync(string mgmtIp, CancellationToken ct = default);
    Task<List<InterfaceInfo>> GetInterfacesAsync(string mgmtIp, CancellationToken ct = default);
}