using McpServer.Models;

namespace McpServer.Services;

public class DiscoveryResult
{
    public List<DeviceCard> Devices { get; set; } = new();
    public List<string> VisitedIps { get; set; } = new();
    public List<string> SkippedDataPlaneIps { get; set; } = new();
    public List<string> FailedIps { get; set; } = new();
    public List<string> PhantomIps { get; set; } = new();
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

public interface ITopologyDiscoveryService
{
    Task<DiscoveryResult> DiscoverAsync(CancellationToken ct = default);
}