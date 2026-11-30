using System.Text.Json.Serialization;

namespace McpServer.Models;

public class StaticRouteRequest
{
    [JsonPropertyName("prefix")]
    public string Prefix { get; set; } = "";

    [JsonPropertyName("mask")]
    public string Mask { get; set; } = "";

    [JsonPropertyName("next_hop")]
    public string NextHop { get; set; } = "";

    [JsonPropertyName("distance")]
    public int? Distance { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }
}