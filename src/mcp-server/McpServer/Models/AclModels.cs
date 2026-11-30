using System.Text.Json.Serialization;

namespace McpServer.Models;

public class AclRuleInput
{
    [JsonPropertyName("sequence")]
    public int Sequence { get; set; }

    [JsonPropertyName("action")]
    public string Action { get; set; } = "deny";

    [JsonPropertyName("protocol")]
    public string Protocol { get; set; } = "ip";

    [JsonPropertyName("source_type")]
    public string SourceType { get; set; } = "any";

    [JsonPropertyName("source_value")]
    public string? SourceValue { get; set; } 

    [JsonPropertyName("dest_type")]
    public string DestType { get; set; } = "any";

    [JsonPropertyName("dest_value")]
    public string? DestValue { get; set; }

    [JsonPropertyName("dest_port")]
    public int? DestPort { get; set; }

    [JsonPropertyName("log")]
    public bool? Log { get; set; }

    /// <summary>
    /// Escape-hatch: произвольные поля, мержатся поверх ace-rule
    /// (например, "dst-port": {"eq": "22"} или "established": [null]).
    /// </summary>
    [JsonPropertyName("extra_fields")]
    public Dictionary<string, object?>? ExtraFields { get; set; }
}