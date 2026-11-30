using System.Text.Json.Serialization;

namespace McpServer.Models;

public class SaveConfigResult
{
    [JsonPropertyName("router")]
    public string Router { get; set; } = "";

    [JsonPropertyName("mgmt_ip")]
    public string MgmtIp { get; set; } = "";

    [JsonPropertyName("command")]
    public string Command { get; set; } = "";

    [JsonPropertyName("method")]
    public string Method { get; set; } = "write-memory";

    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("output")]
    public string? Output { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("verified")]
    public bool? Verified { get; set; }

    [JsonPropertyName("running_hostname")]
    public string? RunningHostname { get; set; }

    [JsonPropertyName("startup_hostname")]
    public string? StartupHostname { get; set; }

    [JsonPropertyName("summary")]
    public string? Summary { get; set; }

    [JsonPropertyName("diagnostic_hints")]
    public List<string> DiagnosticHints { get; set; } = new();
}