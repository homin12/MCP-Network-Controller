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
public class RollbackCheckpointTool
{
    private readonly ICliClient _cli;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<RollbackCheckpointTool> _logger;

    private static readonly Regex PathRegex =
        new(@"^(flash:[^\s]+\.cfg|\S+:\S+\.cfg)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] SuccessMarkers =
    {
        "Rollback Done",
        "Total number of passes",
        "Rollback complete",
        "configure replace.*success"
    };

    private static readonly string[] FailureMarkers =
    {
        "% Invalid input",
        "% Error",
        "% Incomplete command",
        "Cannot open",
        "File not found",
        "load failed"
    };

    public RollbackCheckpointTool(
        ICliClient cli, DeviceRegistry registry, ILogger<RollbackCheckpointTool> logger)
    {
        _cli = cli; _registry = registry; _logger = logger;
    }

    [McpServerTool(Name = "cli_rollback_checkpoint")]
    [Description(
        "Откатывает running-config к сохранённой точке восстановления " +
        "через 'configure replace <path> force'. " +
        "ПЕРЕЗАПИСЫВАЕТ всю текущую конфигурацию устройства. " +
        "Перед откатом автоматически создаёт safety-backup " +
        "'flash:rollback-pre-<UTC timestamp>.cfg' — чтобы оператор мог вернуться к " +
        "исходному состоянию, если откат окажется неверным. ")]
    public async Task<IEnumerable<ContentBlock>> RollbackCheckpointAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,

        [Description("Полный путь к checkpoint из list_checkpoints, " +
                     "например 'flash:backup-before-ospf.cfg' или " +
                     "'flash:/archive/Router-A-Oct-30-16-30-45.cfg'.")]
        string checkpointPath)
    {
        if (!_registry.TryResolve(routerName, out var card))
            return Error($"Устройство '{routerName}' не найдено. " +
                         $"Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]");

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");


        var path = checkpointPath.Trim();
        var result = new RollbackResult
        {
            Router = card.Name,
            MgmtIp = card.MgmtIp,
            CheckpointPath = path,
        };

        var fileName = Path.GetFileName(path);
        try
        {
            var check = await _cli.ExecuteAsync(
                card.MgmtIp, $"show flash: | include {fileName}");
            if (!(check.Output ?? "").Contains(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return Error(new
                {
                    error = $"Checkpoint '{fileName}' не найден в flash: на {card.Name}. " +
                            $"Используйте list_checkpoints для актуального списка."
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось проверить наличие {File}", fileName);
        }

        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var safetyName = $"rollback-pre-{timestamp}.cfg";
        var safetyPath = $"flash:{safetyName}";

        _logger.LogInformation(
            "rollback on {Router}: safety backup → {Safety}, target → {Target}",
            card.Name, safetyPath, path);

        try
        {
            await _cli.ExecuteWithPromptRepliesAsync(
                card.MgmtIp, $"copy running-config {safetyPath}", replies: 2);
            result.SafetyBackupPath = safetyPath;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не удалось создать safety backup, откат отменён");
            return Error(new RollbackResult
            {
                Router = card.Name,
                MgmtIp = card.MgmtIp,
                CheckpointPath = path,
                SafetyBackupPath = "",
                Success = false,
                Error = $"Safety backup не создан: {ex.Message}. Откат отменён из соображений безопасности.",
                Summary = "Rollback отменён: safety backup не удалось создать",
                DiagnosticHints =
                {
                    "Убедитесь, что flash: доступна для записи ('dir flash:').",
                    "Проверьте свободное место на flash."
                }
            });
        }

        var cmd = $"configure replace {path} force";
        result.RollbackCommand = cmd;

        _logger.LogInformation("rollback on {Router}: {Cmd}", card.Name, cmd);

        CliResult execResult;
        try
        {
            execResult = await _cli.ExecuteAsync(card.MgmtIp, cmd);
            if (string.IsNullOrWhiteSpace(execResult.Output))
                execResult = await _cli.ExecuteViaShellAsync(card.MgmtIp, cmd);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "rollback exception on {Router}", card.Name);
            return Error(new RollbackResult
            {
                Router = card.Name,
                MgmtIp = card.MgmtIp,
                CheckpointPath = path,
                SafetyBackupPath = safetyPath,
                RollbackCommand = cmd,
                Success = false,
                Error = ex.Message,
                Summary = $"Ошибка выполнения configure replace: {ex.Message}",
                DiagnosticHints = { $"Safety backup сохранён: {safetyPath} — можно откатиться вручную." }
            });
        }

        var output = execResult.Output ?? "";
        result.Output = output.Length <= 2000 ? output : output[..2000] + "\n... [truncated]";

        var hasError = FailureMarkers.Any(m =>
            Regex.IsMatch(output, m, RegexOptions.IgnoreCase));
        var hasSuccess = SuccessMarkers.Any(m =>
            Regex.IsMatch(output, m, RegexOptions.IgnoreCase));

        if (hasError)
        {
            result.Success = false;
            result.Error = ExtractErrorLine(output) ?? "configure replace завершился ошибкой";
            result.Summary = $"Rollback не выполнен: {result.Error}";
            result.DiagnosticHints.Add(
                $"Safety backup сохранён: {safetyPath} — можно откатиться вручную.");
            return Error(result);
        }

        if (!hasSuccess)
        {
            result.Success = true;
            result.Summary = "configure replace выполнен. Явный маркер успеха " +
                             "отсутствует в выводе — верифицируйте через show running-config.";
            result.DiagnosticHints.Add(
                "Проверьте 'show running-config | include hostname' или другой маркер, " +
                "который был в checkpoint.");
        }
        else
        {
            result.Success = true;
            result.Summary = $"Rollback успешно выполнен. Safety backup сохранён: {safetyPath}";
        }

        result.DiagnosticHints.Add(
            $"Safety backup: {safetyPath} — для отмены rollback выполните " +
            $"cli_rollback_checkpoint с этим путём.");
        return Ok(result);
    }

    private static string? ExtractErrorLine(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            if (FailureMarkers.Any(m => Regex.IsMatch(t, m, RegexOptions.IgnoreCase)))
                return t;
        }
        return null;
    }

    private static IEnumerable<ContentBlock> Ok(object payload) =>
        [new TextContentBlock { Text = JsonSerializer.Serialize(payload,
            new JsonSerializerOptions { WriteIndented = true }) }];

    private static IEnumerable<ContentBlock> Error(object payload) =>
        [new TextContentBlock { Text = JsonSerializer.Serialize(
            payload is string s ? new { error = s } : payload,
            new JsonSerializerOptions { WriteIndented = true }) }];
}