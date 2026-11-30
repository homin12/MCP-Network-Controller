using System.Text.Json.Serialization;

namespace McpServer.Models;

public class TracerouteHop
{
    [JsonPropertyName("hop")]
    public int Hop { get; set; }

    [JsonPropertyName("address")]
    public string? Address { get; set; }

    [JsonPropertyName("hostname")]
    public string? Hostname { get; set; }

    [JsonPropertyName("probes_ms")]
    public List<int?> ProbesMs { get; set; } = new();

    [JsonPropertyName("status")]
    public string Status { get; set; } = "ok";

    [JsonPropertyName("rtt_avg_ms")]
    public double? RttAvgMs
    {
        get
        {
            var valid = ProbesMs.Where(p => p.HasValue).Select(p => p!.Value).ToList();
            return valid.Count > 0 ? Math.Round(valid.Average(), 2) : null;
        }
    }
}

public class TracerouteResult
{
    [JsonPropertyName("target")]
    public string Target { get; set; } = "";

    [JsonPropertyName("target_ip")]
    public string? TargetIp { get; set; }

    [JsonPropertyName("command")]
    public string? Command { get; set; }

    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("reached")]
    public bool Reached { get; set; }

    [JsonPropertyName("interrupted")]
    public bool Interrupted { get; set; }

    [JsonPropertyName("break_hop")]
    public int? BreakHop { get; set; }

    [JsonPropertyName("hop_count")]
    public int HopCount => Hops.Count;

    [JsonPropertyName("hops")]
    public List<TracerouteHop> Hops { get; set; } = new();

    [JsonPropertyName("summary")]
    public string? Summary { get; set; }

    [JsonPropertyName("diagnostic_hints")]
    public List<string> DiagnosticHints { get; set; } = new();

    [JsonPropertyName("raw_output")]
    public string? RawOutput { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonIgnore]
    public int MaxHops { get; set; } = 15;
    [JsonIgnore]
    public int TimeoutSec { get; set; } = 1;
    [JsonIgnore]
    public int Probes { get; set; } = 1;
    [JsonIgnore]
    public int BreakThreshold { get; set; } = 3;
}