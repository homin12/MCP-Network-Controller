// Models/DeviceCard.cs
namespace McpServer.Models;

public enum DeviceHealth { Unknown, Online, Offline, Degraded }
public enum IpRole { Management, DataPlane, Unknown }

public class DeviceIpAddress
{
    public string Address { get; set; } = "";
    public IpRole Role { get; set; } = IpRole.Unknown;
    public string Interface { get; set; } = "";
}

public class DeviceCard
{
    public string Name { get; set; } = "";
    public List<DeviceIpAddress> Addresses { get; set; } = new();

    // Удобный shortcut для основного management IP.
    public string MgmtIp => Addresses
        .FirstOrDefault(a => a.Role == IpRole.Management)?.Address
        ?? Addresses.FirstOrDefault()?.Address
        ?? "";

    public string Platform { get; set; } = "";
    public string Version { get; set; } = "";
    public List<DeviceNeighbor> Neighbors { get; set; } = new();
    public DateTime DiscoveredAt { get; set; }
    public DeviceHealth Health { get; set; } = DeviceHealth.Unknown;
    public bool IsPhantom { get; set; } = false; 
    public string ContainerId { get; set; } = "";
    public DeviceCapabilities Capabilities { get; set; } = new();
}

public class DeviceNeighbor
{
    public string RawName { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public string MgmtIp { get; set; } = "";
    public string LocalInterface { get; set; } = "";
    public string RemoteInterface { get; set; } = "";
    public string Platform { get; set; } = "";
    public string Version { get; set; } = "";
    public bool IsManagementAddress { get; set; } = false;
}