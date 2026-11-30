using System.Text.Json.Serialization;

namespace McpServer.Models;

public class OspfNetwork
{
    [JsonPropertyName("ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("mask")]
    public string Mask { get; set; } = "";

    [JsonPropertyName("area")]
    public string Area { get; set; } = "0";
}