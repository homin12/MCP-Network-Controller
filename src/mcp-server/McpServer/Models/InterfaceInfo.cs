// Models/InterfaceInfo.cs
namespace McpServer.Models;

public class InterfaceInfo
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Type { get; set; } = "";
    public bool? Enabled { get; set; }
    public string IpAddress { get; set; } = "";
    public string PrefixLength { get; set; } = "";
    public string AdminStatus { get; set; } = "";
    public string OperStatus { get; set; } = "";
}

public class DeviceInfo
{
    public string Name { get; set; } = "";
    public string MgmtIp { get; set; } = "";
    public string Platform { get; set; } = "";
    public string Version { get; set; } = "";
    public List<InterfaceInfo> Interfaces { get; set; } = new();
}