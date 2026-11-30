using System.Text.Json.Serialization;

namespace McpServer.Models;

public class CheckpointInfo
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    [JsonPropertyName("size_bytes")] public long? SizeBytes { get; set; }
    [JsonPropertyName("modified_at")] public string? ModifiedAt { get; set; }
    [JsonPropertyName("archive_index")] public int? ArchiveIndex { get; set; }
}

public class ListCheckpointsResult
{
    [JsonPropertyName("router")] public string Router { get; set; } = "";
    [JsonPropertyName("mgmt_ip")] public string MgmtIp { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("checkpoints")] public List<CheckpointInfo> Checkpoints { get; set; } = new();
    [JsonPropertyName("archive_configured")] public bool ArchiveConfigured { get; set; }
    [JsonPropertyName("summary")] public string? Summary { get; set; }
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = new();
    [JsonPropertyName("error")] public string? Error { get; set; }
}

public class CreateCheckpointResult
{
    [JsonPropertyName("router")] public string Router { get; set; } = "";
    [JsonPropertyName("mgmt_ip")] public string MgmtIp { get; set; } = "";
    [JsonPropertyName("command")] public string Command { get; set; } = "";
    [JsonPropertyName("checkpoint_name")] public string CheckpointName { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    [JsonPropertyName("size_bytes")] public long? SizeBytes { get; set; }
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("output")] public string? Output { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("summary")] public string? Summary { get; set; }
    [JsonPropertyName("diagnostic_hints")] public List<string> DiagnosticHints { get; set; } = new();
}

public class RollbackResult
{
    [JsonPropertyName("router")] public string Router { get; set; } = "";
    [JsonPropertyName("mgmt_ip")] public string MgmtIp { get; set; } = "";
    [JsonPropertyName("checkpoint_path")] public string CheckpointPath { get; set; } = "";
    [JsonPropertyName("safety_backup_path")] public string SafetyBackupPath { get; set; } = "";
    [JsonPropertyName("rollback_command")] public string RollbackCommand { get; set; } = "";
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("output")] public string? Output { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("summary")] public string? Summary { get; set; }
    [JsonPropertyName("diagnostic_hints")] public List<string> DiagnosticHints { get; set; } = new();
}