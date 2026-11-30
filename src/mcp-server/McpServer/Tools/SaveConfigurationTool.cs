using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Text.Json;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>
/// Сохраняет running-config в startup-config (NVRAM) через SSH/CLI.
/// По умолчанию — write memory + верификация через сверку hostname.
/// </summary>
[McpServerToolType]
public class SaveConfigurationTool
{
    private readonly ICliClient _cli;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<SaveConfigurationTool> _logger;

    private static readonly Regex HostnameLineRegex =
        new(@"^hostname\s+(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex OkMarkerRegex =
        new(@"\[OK\]", RegexOptions.IgnoreCase);

    private static readonly string[] ErrorMarkers =
    {
        "% Error",
        "% Invalid input",
        "% Incomplete command",
        "% Ambiguous command",
        "% Unknown command",
        "Permission denied",
        "No space left",
        "read-only"
    };

    public SaveConfigurationTool(
        ICliClient cli,
        DeviceRegistry registry,
        ILogger<SaveConfigurationTool> logger)
    {
        _cli = cli;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cli_save_configuration")]
    [Description(
        "Сохраняет running-config в startup-config (NVRAM) на устройстве Cisco IOS. " +
        "Методы: 'write-memory' (по умолчанию, write memory — неинтерактивный) " +
        "или 'copy-run-start' (copy running-config startup-config). ")]
    public async Task<IEnumerable<ContentBlock>> SaveConfigurationAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,

        [Description("Метод сохранения: 'write-memory' (по умолчанию) | 'copy-run-start'")]
        string? method = null,

        [Description("true — после сохранения сверить hostname из running и startup " +
                     "конфигураций. По умолчанию true.")]
        bool verify = true)
    {
        if (!_registry.TryResolve(routerName, out var card))
            return Error($"Устройство '{routerName}' не найдено. " +
                         $"Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]");

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        method = (method ?? "write-memory").Trim().ToLowerInvariant();
        if (method != "write-memory" && method != "copy-run-start")
            return Error($"method должен быть 'write-memory' или 'copy-run-start', получено '{method}'.");

        var cliCommand = method switch
        {
            "write-memory" => "write memory",
            "copy-run-start" => "copy running-config startup-config",
            _ => "write memory"
        };

        var result = new SaveConfigResult
        {
            Router = card.Name,
            MgmtIp = card.MgmtIp,
            Command = cliCommand,
            Method = method
        };

        _logger.LogInformation(
            "cli_save_configuration: {Router} via '{Cmd}', verify={Verify}",
            card.Name, cliCommand, verify);

        string? runningHostname = null;
        if (verify)
        {
            runningHostname = await TryReadHostnameAsync(
                card.MgmtIp, "show running-config | include ^hostname");
            result.RunningHostname = runningHostname;
        }

        CliResult execResult;
        try
        {
            execResult = await _cli.ExecuteAsync(card.MgmtIp, cliCommand);

            if (string.IsNullOrWhiteSpace(execResult.Output) && string.IsNullOrWhiteSpace(execResult.Error))
            {
                _logger.LogInformation("exec-канал пуст, используем shell для {Router}", card.Name);
                execResult = await _cli.ExecuteViaShellAsync(card.MgmtIp, cliCommand);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "save_configuration exception on {Router}", card.Name);
            result.Success = false;
            result.Error = ex.Message;
            result.Summary = $"Ошибка выполнения '{cliCommand}': {ex.Message}";
            return Error(result);
        }

        result.Output = Truncate(execResult.Output, 2000);

        var output = execResult.Output ?? "";
        var hasError = ErrorMarkers.Any(m =>
            output.Contains(m, StringComparison.OrdinalIgnoreCase));

        var hasOk = OkMarkerRegex.IsMatch(output)
            || output.Contains("Building configuration", StringComparison.OrdinalIgnoreCase);

        if (hasError)
        {
            result.Success = false;
            result.Error = ExtractErrorLine(output) ?? "Устройство вернуло ошибку сохранения";
            result.Summary = $"Сохранение не выполнено: {result.Error}";
            result.DiagnosticHints.AddRange(BuildFailureHints(output));
            _logger.LogWarning("save_configuration failed on {Router}: {Err}", card.Name, result.Error);
            return Error(result);
        }

        result.Success = hasOk || verify;
        if (!hasOk && !verify)
        {
            result.Success = false;
            result.Error = "Нет маркера [OK] в выводе; верификация отключена — статус неопределён";
            result.DiagnosticHints.Add(
                "Включите verify=true для сверки hostname из startup-config " +
                "или проверьте вывод вручную.");
            return Error(result);
        }

        if (verify)
        {
            await Task.Delay(500);

            var startupHostname = await TryReadHostnameAsync(
                card.MgmtIp, "show startup-config | include ^hostname");
            result.StartupHostname = startupHostname;

            if (string.IsNullOrEmpty(startupHostname))
            {
                result.Verified = false;
                result.Success = false;
                result.Error = "startup-config пуст или недоступен после сохранения";
                result.DiagnosticHints.Add(
                    "Возможно, NVRAM недоступна для записи, или файл startup-config не создан. " +
                    "Проверьте вывод 'dir nvram:' на устройстве.");
                return Error(result);
            }

            if (!string.IsNullOrEmpty(runningHostname)
                && !string.Equals(runningHostname, startupHostname, StringComparison.OrdinalIgnoreCase))
            {
                result.Verified = false;
                result.Success = false;
                result.Error = $"hostname не совпадает: running='{runningHostname}', " +
                               $"startup='{startupHostname}'";
                result.DiagnosticHints.Add(
                    "running-config и startup-config разошлись. Возможно, между сохранениями " +
                    "кто-то изменил running-config. Повторите write memory.");
                return Error(result);
            }

            result.Verified = true;
        }

        result.Summary = verify
            ? $"Конфигурация сохранена и верифицирована " +
              $"(hostname='{result.StartupHostname}')"
            : "Команда сохранения выполнена (верификация отключена)";

        _logger.LogInformation("save_configuration success on {Router}", card.Name);
        return Ok(result);
    }


    private async Task<string?> TryReadHostnameAsync(string host, string command)
    {
        try
        {
            var r = await _cli.ExecuteAsync(host, command);
            if (string.IsNullOrWhiteSpace(r.Output))
                r = await _cli.ExecuteViaShellAsync(host, command);

            var m = HostnameLineRegex.Match(r.Output ?? "");
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось прочитать hostname через '{Cmd}'", command);
            return null;
        }
    }


    private static string? ExtractErrorLine(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            if (ErrorMarkers.Any(m => t.Contains(m, StringComparison.OrdinalIgnoreCase)))
                return t;
        }
        return null;
    }

    private static IEnumerable<string> BuildFailureHints(string output)
    {
        var hints = new List<string>();
        var lower = output.ToLowerInvariant();

        if (lower.Contains("permission denied"))
            hints.Add("Запись в NVRAM запрещена. Проверьте права и режим 'enable'.");
        if (lower.Contains("no space") || lower.Contains("read-only"))
            hints.Add("NVRAM недоступна для записи (no space / read-only). " +
                      "Проверьте 'show file systems' и 'dir nvram:'.");
        if (lower.Contains("% invalid input"))
            hints.Add("Команда отклонена устройством. Попробуйте другой method: " +
                      "'copy-run-start' вместо 'write-memory'.");
        if (!hints.Any())
            hints.Add("Проверьте вывод 'dir nvram:' и 'show startup-config' на устройстве.");
        return hints;
    }

    private static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s[..max] + "\n... [truncated]";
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
            Text = JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true })
        }];
}