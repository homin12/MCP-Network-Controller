using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

[McpServerToolType]
public class GetDeviceLogsTool
{
    private readonly ICliClient _cli;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<GetDeviceLogsTool> _logger;

    private const int MaxLineLength = 500;
    private const int MaxAllowedLines = 500;

    private static readonly Regex SeverityRegex =
        new(@"%[A-Z_]+-[0-4]-", RegexOptions.Compiled);

    private static readonly Regex PromptRegex =
        new(@"^[\w\.\-]+\s*[>#]\s*$", RegexOptions.Compiled);

    private static readonly Regex MoreRegex =
        new(@"(--More--|----\s+More\s+----)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public GetDeviceLogsTool(
        ICliClient cli,
        DeviceRegistry registry,
        ILogger<GetDeviceLogsTool> logger)
    {
        _cli = cli;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cli_get_device_logs")]
    [Description(
        "Читает логи устройства (show logging) с фильтрацией. " +
        "Фильтры: include_keywords (OR-семантика, строка остаётся если содержит ЛЮБОЕ), " +
        "exclude_keywords (OR-семантика, строка отбрасывается если содержит ЛЮБОЕ), " +
        "only_problem_lines (severity 0-4, line protocol down, error/failed/denied/timeout), " +
        "max_lines (1..500, по умолчанию 100), take_last (по умолчанию true — последние строки)" +
        "raw_filter — escape hatch: сырой pipe для IOS, например 'include OSPF|BGP' " +
        "или 'begin Oct 30 16:00'.")]
    public async Task<IEnumerable<ContentBlock>> GetDeviceLogsAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,

        [Description("Ключевые слова для включения (OR). " +
                     "Например [\"OSPF\",\"BGP\"] — оставить строки с OSPF или BGP.")]
        string[]? includeKeywords = null,

        [Description("Ключевые слова для исключения (OR). " +
                     "Например [\"TRAP\",\"SNMP\"] — убрать строки про TRAP или SNMP.")]
        string[]? excludeKeywords = null,

        [Description("true — только проблемные строки: syslog severity 0..4, " +
                     "line protocol down, explicit error/failed/denied/rejected/timeout/unreachable.")]
        bool onlyProblemLines = false,

        [Description("Максимум возвращаемых строк (1..500, по умолчанию 100).")]
        int maxLines = 100,

        [Description("true — последние N строк (по умолчанию); " +
                     "false — первые N.")]
        bool takeLast = true,

        [Description("Escape hatch: сырой pipe для IOS, например 'include OSPF|BGP' " +
                     "или 'begin Oct 30 16:00'. Перекрывает include_keywords при построении команды.")]
        string? rawFilter = null)
    {
        if (!_registry.TryResolve(routerName, out var card))
            return Error($"Устройство '{routerName}' не найдено. " +
                         $"Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]");

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        includeKeywords = NormalizeKeywords(includeKeywords);
        excludeKeywords = NormalizeKeywords(excludeKeywords);
        maxLines = Math.Clamp(maxLines, 1, MaxAllowedLines);

        var warnings = new List<string>();

        var command = BuildCommand(includeKeywords, excludeKeywords, onlyProblemLines, rawFilter);
        _logger.LogInformation(
            "cli_get_device_logs: {Router} → '{Cmd}' (max={Max}, takeLast={Last})",
            card.Name, command, maxLines, takeLast);

        CliResult execResult;
        try
        {
            execResult = await _cli.ExecuteAsync(card.MgmtIp, command);

            if (CommandFailed(execResult.Output) && command != "show logging")
            {
                warnings.Add(
                    $"Команда '{command}' отклонена устройством, использую 'show logging' + " +
                    $"фильтрацию на стороне MCP-сервера.");
                _logger.LogInformation("Fallback на raw show logging для {Router}", card.Name);

                command = "show logging";
                execResult = await _cli.ExecuteAsync(card.MgmtIp, command);
            }

            if (MoreRegex.IsMatch(execResult.Output ?? ""))
            {
                warnings.Add(
                    "exec-канал вернул '--More--' (пагинация). Повтор через shell " +
                    "с 'terminal length 0'.");
                _logger.LogInformation("Pagination detected, retry via shell for {Router}", card.Name);

                execResult = await _cli.ExecuteViaShellAsync(card.MgmtIp, command);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "get_device_logs exception on {Router}", card.Name);
            return Error(new { router = card.Name, error = ex.Message });
        }

        var allLines = SplitAndClean(execResult.Output);
        var totalFetched = allLines.Count;

        var filtered = ApplyFilters(allLines, includeKeywords, excludeKeywords, onlyProblemLines);
        var matchedCount = filtered.Count;

        bool truncated = matchedCount > maxLines;
        if (truncated)
        {
            filtered = takeLast
                ? filtered.TakeLast(maxLines).ToList()
                : filtered.Take(maxLines).ToList();
        }

        filtered = filtered
            .Select(l => l.Length > MaxLineLength ? l[..MaxLineLength] + "…" : l)
            .ToList();

        if (matchedCount == 0 && totalFetched > 0)
        {
            warnings.Add(
                $"Получено {totalFetched} строк лога, но ни одна не прошла фильтр. " +
                $"Возможно, ключевые слова не совпадают — проверьте 'raw_filter' " +
                $"или уберите 'only_problem_lines'.");
        }

        var result = new GetLogsResult
        {
            Router = card.Name,
            MgmtIp = card.MgmtIp,
            Command = command,
            AppliedFilters = new LogFilters
            {
                IncludeKeywords = includeKeywords,
                ExcludeKeywords = excludeKeywords,
                OnlyProblemLines = onlyProblemLines,
                MaxLines = maxLines,
                TakeLast = takeLast,
                RawFilter = rawFilter,
            },
            TotalLinesFetched = totalFetched,
            MatchedLines = matchedCount,
            ReturnedLines = filtered.Count,
            Truncated = truncated,
            Lines = filtered,
            Warnings = warnings,
        };

        result.Summary = BuildSummary(result);
        return Ok(result);
    }


    private static string BuildCommand(
        string[] includeKeywords, string[] excludeKeywords,
        bool onlyProblemLines, string? rawFilter)
    {
        if (!string.IsNullOrWhiteSpace(rawFilter))
            return $"show logging | {rawFilter.Trim()}";

        if (includeKeywords.Length == 1
            && excludeKeywords.Length == 0
            && !onlyProblemLines)
        {
            return $"show logging | include {includeKeywords[0]}";
        }

        return "show logging";
    }


    private static List<string> ApplyFilters(
        List<string> lines,
        string[] includeKeywords,
        string[] excludeKeywords,
        bool onlyProblemLines)
    {
        IEnumerable<string> q = lines;

        if (includeKeywords.Length > 0)
            q = q.Where(l => includeKeywords.Any(kw =>
                l.Contains(kw, StringComparison.OrdinalIgnoreCase)));

        if (excludeKeywords.Length > 0)
            q = q.Where(l => !excludeKeywords.Any(kw =>
                l.Contains(kw, StringComparison.OrdinalIgnoreCase)));

        if (onlyProblemLines)
            q = q.Where(IsProblemLine);

        return q.ToList();
    }

    private static bool IsProblemLine(string line)
    {
        if (SeverityRegex.IsMatch(line)) return true;

        if (line.Contains("changed state to down", StringComparison.OrdinalIgnoreCase)) return true;
        if (line.Contains("changed state to administratively down", StringComparison.OrdinalIgnoreCase)) return true;

        var l = line.ToLowerInvariant();
        if (l.Contains("error") || l.Contains("failed") || l.Contains("denied")
            || l.Contains("rejected") || l.Contains("timeout") || l.Contains("unreachable"))
            return true;

        return false;
    }


    private static List<string> SplitAndClean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();

        var result = new List<string>();
        foreach (var rawLine in raw.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (PromptRegex.IsMatch(line)) continue;                       // prompt
            if (line.Contains("terminal length", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("show logging", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Equals("Log Buffer (4096 bytes):", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(line);
        }
        return result;
    }

    private static bool CommandFailed(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        return output.Contains("% Invalid input", StringComparison.OrdinalIgnoreCase)
            || output.Contains("% Incomplete command", StringComparison.OrdinalIgnoreCase)
            || output.Contains("% Ambiguous command", StringComparison.OrdinalIgnoreCase)
            || output.Contains("% Unknown command", StringComparison.OrdinalIgnoreCase);
    }

    private static string[] NormalizeKeywords(string[]? keywords)
        => (keywords ?? Array.Empty<string>())
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();


    private static string BuildSummary(GetLogsResult r)
    {
        if (r.ReturnedLines == 0)
        {
            return r.TotalLinesFetched == 0
                ? "Логи устройства пусты."
                : $"Из {r.TotalLinesFetched} строк лога ни одна не прошла фильтр.";
        }

        var parts = new List<string>();
        parts.Add($"{r.ReturnedLines} строк");
        if (r.Truncated) parts.Add($"из {r.MatchedLines} подходящих");
        parts.Add($"из {r.TotalLinesFetched} всего");

        if (r.AppliedFilters.IncludeKeywords.Length > 0)
            parts.Add($"включая [{string.Join(", ", r.AppliedFilters.IncludeKeywords)}]");
        if (r.AppliedFilters.ExcludeKeywords.Length > 0)
            parts.Add($"исключая [{string.Join(", ", r.AppliedFilters.ExcludeKeywords)}]");
        if (r.AppliedFilters.OnlyProblemLines) parts.Add("только проблемные");

        return string.Join(' ', parts);
    }


    private static IEnumerable<ContentBlock> Ok(object payload) =>
        [new TextContentBlock
        {
            Text = JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true })
        }];

    private static IEnumerable<ContentBlock> Error(object payload) =>
        [new TextContentBlock
        {
            Text = JsonSerializer.Serialize(
                payload is string s ? new { error = s } : payload,
                new JsonSerializerOptions { WriteIndented = true })
        }];
}