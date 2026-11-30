// Services/ICliClient.cs
using McpServer.Models;

namespace McpServer.Services;

public class CliResult
{
    public string Command { get; set; } = "";
    public string Output { get; set; } = "";
    public string Error { get; set; } = "";
    public int? ExitStatus { get; set; }
    public bool Success => ExitStatus == 0 && string.IsNullOrEmpty(Error);
}

public interface ICliClient
{
    Task<CliResult> ExecuteAsync(string host, string command, CancellationToken ct = default);
    Task<CliResult> ExecuteViaShellAsync(string host, string command, CancellationToken ct = default);

    /// <summary>
    /// Выполняет интерактивную команду через shell, автоматически отправляя
    /// N пустых Enter для подтверждения дефолтных ответов на prompt'ы
    /// (например, 'Destination filename?' и 'Overwrite? [confirm]').
    /// </summary>
    Task<CliResult> ExecuteWithPromptRepliesAsync(
        string host, string command, int replies = 2, CancellationToken ct = default);

    /// <summary>
    /// Выполняет traceroute с ранним прерыванием при устойчивом обрыве.
    /// </summary>
    Task<TracerouteResult> TracerouteAsync(
        string host,
        string target,
        int maxHops = 15,
        int timeoutSec = 1,
        int probes = 1,
        int breakThreshold = 3,
        string? source = null,
        CancellationToken ct = default);
}