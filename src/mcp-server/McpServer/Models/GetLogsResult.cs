using System.Text.Json.Serialization;

namespace McpServer.Models;

public class GetLogsResult
{
    [JsonPropertyName("router")]
    public string Router { get; set; } = "";

    [JsonPropertyName("mgmt_ip")]
    public string MgmtIp { get; set; } = "";

    [JsonPropertyName("command")]
    public string Command { get; set; } = "";

    [JsonPropertyName("filters")]
    public LogFilters AppliedFilters { get; set; } = new();

    [JsonPropertyName("total_lines_fetched")]
    public int TotalLinesFetched { get; set; }

    [JsonPropertyName("matched_lines")]
    public int MatchedLines { get; set; }

    [JsonPropertyName("returned_lines")]
    public int ReturnedLines { get; set; }

    [JsonPropertyName("truncated")]
    public bool Truncated { get; set; }

    [JsonPropertyName("lines")]
    public List<string> Lines { get; set; } = new();

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = "";

    [JsonPropertyName("warnings")]
    public List<string> Warnings { get; set; } = new();

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public class LogFilters
{
    [JsonPropertyName("include_keywords")]
    public string[] IncludeKeywords { get; set; } = Array.Empty<string>();

    [JsonPropertyName("exclude_keywords")]
    public string[] ExcludeKeywords { get; set; } = Array.Empty<string>();

    [JsonPropertyName("only_problem_lines")]
    public bool OnlyProblemLines { get; set; }

    [JsonPropertyName("max_lines")]
    public int MaxLines { get; set; }

    [JsonPropertyName("take_last")]
    public bool TakeLast { get; set; }

    [JsonPropertyName("raw_filter")]
    public string? RawFilter { get; set; }
}