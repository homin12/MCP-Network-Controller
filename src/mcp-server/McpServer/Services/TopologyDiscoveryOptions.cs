// Services/TopologyDiscoveryOptions.cs
namespace McpServer.Services;

public class TopologyDiscoveryOptions
{
    public List<string> SeedDevices { get; set; } = new();
    public string Username { get; set; } = "admin";
    public string Password { get; set; } = "123";
    public bool VerifySsl { get; set; } = false;
    public int MaxDepth { get; set; } = 5;
    public int MaxDevices { get; set; } = 50;
    public int RequestTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Подсеть management. IP из неё помечаются как Management, остальные — как DataPlane.
    /// Обход идёт только по Management-адресам (data-plane не обходится отдельно).
    /// </summary>
    public string ManagementCidr { get; set; } = "192.168.156.0/24";

    /// <summary>
    /// Если true — устройства без hostname не добавляются в реестр (устраняет фантомы).
    /// </summary>
    public bool SkipUnidentifiedDevices { get; set; } = true;

    public bool SubnetScanEnabled { get; set; } = false;
    public string SubnetScanCidr { get; set; } = "";
}