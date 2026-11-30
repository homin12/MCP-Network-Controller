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
public class CreateCheckpointTool
{
    private readonly ICliClient _cli;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<CreateCheckpointTool> _logger;

    private static readonly Regex NameRegex =
        new(@"^[A-Za-z0-9_\-\.]{1,60}$", RegexOptions.Compiled);

    public CreateCheckpointTool(
        ICliClient cli, DeviceRegistry registry, ILogger<CreateCheckpointTool> logger)
    {
        _cli = cli; _registry = registry; _logger = logger;
    }

    [McpServerTool(Name = "cli_create_checkpoint")]
    [Description(
        "Создаёт точку восстановления конфигурации на устройстве. " +
        "Если name задан — выполняется 'copy running-config flash:<name>.cfg' " +
        "(явное имя, файл на flash:). " +
        "Если name пуст — выполняется 'archive config' " +
        "(авто-имя по archive-path, файл подхватывается через 'show archive'). " +
        "Существующий checkpoint с тем же именем НЕ перезаписывается — " +
        "вернётся ошибка, чтобы оператор осознанно выбрал новое имя.")]
    public async Task<IEnumerable<ContentBlock>> CreateCheckpointAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,

        [Description("Имя checkpoint (без .cfg), [A-Za-z0-9_\\-.]{1,60}. " +
                     "Если пусто — создаётся через 'archive config' с авто-именем.")]
        string? name = null)
    {
        if (!_registry.TryResolve(routerName, out var card))
            return Error($"Устройство '{routerName}' не найдено. " +
                         $"Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]");

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        if (string.IsNullOrWhiteSpace(name))
            return await ArchiveConfigAsync(card);

        name = name.Trim();
        if (!NameRegex.IsMatch(name))
            return Error($"Некорректное имя '{name}'. Допустимы A-Z, a-z, 0-9, _, -, . (1..60).");

        var fileName = name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)
            ? name : name + ".cfg";
        var flashPath = $"flash:{fileName}";
        var cmd = $"copy running-config {flashPath}";

        _logger.LogInformation("create_checkpoint on {Router}: {Cmd}", card.Name, cmd);

        try
        {
            var check = await _cli.ExecuteAsync(
                card.MgmtIp, $"show flash: | include {fileName}");
            if ((check.Output ?? "").Contains(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"Checkpoint '{fileName}' уже существует на {card.Name}. " +
                    $"Выберите другое имя или сначала удалите существующий файл " +
                    $"('delete flash:{fileName}').");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pre-check для {File} не удался, продолжаем", fileName);
        }

        CliResult execResult;
        try
        {
            execResult = await _cli.ExecuteWithPromptRepliesAsync(
                card.MgmtIp, cmd, replies: 2);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "create_checkpoint copy failed on {Router}", card.Name);
            return Error(new CreateCheckpointResult
            {
                Router = card.Name,
                MgmtIp = card.MgmtIp,
                Command = cmd,
                CheckpointName = fileName,
                Path = flashPath,
                Source = "manual",
                Success = false,
                Error = ex.Message,
                Summary = $"Ошибка выполнения copy: {ex.Message}"
            });
        }

        var output = execResult.Output ?? "";
        var hasError = output.Contains("% Error", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("% Invalid input", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("No space", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("Permission denied", StringComparison.OrdinalIgnoreCase);

        long? size = null;
        bool verified = false;
        try
        {
            var verify = await _cli.ExecuteAsync(
                card.MgmtIp, $"show flash: | include {fileName}");
            var vOut = verify.Output ?? "";
            verified = vOut.Contains(fileName, StringComparison.OrdinalIgnoreCase);
            var sizeMatch = Regex.Match(vOut, @"(\d+)\s+.*?\." + Regex.Escape(fileName), RegexOptions.IgnoreCase);
            if (sizeMatch.Success && long.TryParse(sizeMatch.Groups[1].Value, out var sz))
                size = sz;
        }
        catch { }

        var result = new CreateCheckpointResult
        {
            Router = card.Name,
            MgmtIp = card.MgmtIp,
            Command = cmd,
            CheckpointName = fileName,
            Path = flashPath,
            Source = "manual",
            SizeBytes = size,
            Output = Truncate(output, 1000),
            Success = !hasError && verified
        };

        if (hasError)
        {
            result.Error = ExtractError(output) ?? "copy завершилась ошибкой";
            result.Summary = $"Checkpoint не создан: {result.Error}";
            result.DiagnosticHints.Add(
                "Проверьте 'dir flash:' и свободное место.");
            return Error(result);
        }
        if (!verified)
        {
            result.Error = "Файл не найден в flash после copy — запись не подтверждена";
            result.Summary = "Checkpoint не подтверждён";
            result.DiagnosticHints.Add(
                "Возможно, NVRAM/flash недоступна для записи. Проверьте 'show file systems'.");
            return Error(result);
        }

        result.Summary = $"Checkpoint '{fileName}' создан и верифицирован " +
                         $"(путь: {flashPath}, размер: {size ?? 0} байт)";
        return Ok(result);
    }


    private async Task<IEnumerable<ContentBlock>> ArchiveConfigAsync(DeviceCard card)
    {
        _logger.LogInformation("create_checkpoint (archive config) on {Router}", card.Name);

        CliResult execResult;
        try
        {
            execResult = await _cli.ExecuteAsync(card.MgmtIp, "archive config");
            if (string.IsNullOrWhiteSpace(execResult.Output))
                execResult = await _cli.ExecuteViaShellAsync(card.MgmtIp, "archive config");
        }
        catch (Exception ex)
        {
            return Error(new CreateCheckpointResult
            {
                Router = card.Name,
                MgmtIp = card.MgmtIp,
                Command = "archive config",
                Source = "archive",
                Success = false,
                Error = ex.Message,
                Summary = $"Ошибка archive config: {ex.Message}"
            });
        }

        var output = execResult.Output ?? "";
        if (output.Contains("Archive is not enabled", StringComparison.OrdinalIgnoreCase))
        {
            return Error(new CreateCheckpointResult
            {
                Router = card.Name,
                MgmtIp = card.MgmtIp,
                Command = "archive config",
                Source = "archive",
                Success = false,
                Error = "archive не сконфигурирован на устройстве",
                Summary = "archive config невозможен — archive не настроен",
                DiagnosticHints =
                {
                    "Сконфигурируйте archive на устройстве или используйте " +
                    "create_checkpoint с явным name (создаст файл через copy)."
                }
            });
        }

        var hasError = output.Contains("% Error", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("% Invalid input", StringComparison.OrdinalIgnoreCase);

        var result = new CreateCheckpointResult
        {
            Router = card.Name,
            MgmtIp = card.MgmtIp,
            Command = "archive config",
            Source = "archive",
            Output = Truncate(output, 1000),
            Success = !hasError
        };

        if (hasError)
        {
            result.Error = ExtractError(output) ?? "archive config завершилась ошибкой";
            result.Summary = $"Archive не создан: {result.Error}";
            return Error(result);
        }

        var m = Regex.Match(output, @"flash:\S+\.cfg", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            result.Path = m.Value;
            result.CheckpointName = Path.GetFileName(m.Value);
        }

        result.Summary = "archive config выполнен. " +
                         "Проверьте 'list_checkpoints' для точного пути.";
        return Ok(result);
    }

    private static string? ExtractError(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            if (t.Contains('%') || t.Contains("error", StringComparison.OrdinalIgnoreCase))
                return t;
        }
        return null;
    }

    private static string Truncate(string? s, int max) =>
        string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max] + "\n... [truncated]";

    private static IEnumerable<ContentBlock> Ok(object payload) =>
        [new TextContentBlock { Text = JsonSerializer.Serialize(payload,
            new JsonSerializerOptions { WriteIndented = true }) }];

    private static IEnumerable<ContentBlock> Error(object payload) =>
        [new TextContentBlock { Text = JsonSerializer.Serialize(
            payload is string s ? new { error = s } : payload,
            new JsonSerializerOptions { WriteIndented = true }) }];
}