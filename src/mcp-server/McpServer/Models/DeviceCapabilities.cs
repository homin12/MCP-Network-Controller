// Models/DeviceCapabilities.cs
namespace McpServer.Models;

public class DeviceCapabilities
{
    public bool Restconf { get; set; }
    public bool Ssh { get; set; }
    public bool Gns3Cli { get; set; }
}