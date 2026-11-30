namespace McpServer.Services;

public interface IRestconfClient
{
    Task<string> GetAsync(string baseUrl, string dataPath, CancellationToken ct = default);
    Task<string> PatchAsync(string baseUrl, string dataPath, string jsonPayload, CancellationToken ct = default);
    Task<string> PutAsync(string baseUrl, string dataPath, string jsonPayload, CancellationToken ct = default);
    Task<string> DeleteAsync(string baseUrl, string dataPath, CancellationToken ct = default);
}