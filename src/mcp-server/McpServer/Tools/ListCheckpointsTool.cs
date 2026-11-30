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
public class ListCheckpointsTool
{
    private readonly ICliClient _cli;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<ListCheckpointsTool> _logger;

    private static readonly Regex ArchiveLineRegex = new(
        @"^\s*(\d+)\s+(\S+:\S+)\s*$",
    RegexOptions.Multiline | RegexOptions.IgnoreCase);

    private static readonly Regex FlashLineRegex = new(
        @"^\s*\d+\s+[-d][rwx\-]+\s+(\d+)\s+.+?\s+(\S+)\s*$",
    RegexOptions.Multiline | RegexOptions.IgnoreCase);

    public ListCheckpointsTool(
        ICliClient cli, DeviceRegistry registry, ILogger<ListCheckpointsTool> logger)
    {
        _cli = cli; _registry = registry; _logger = logger;
    }

    [McpServerTool(Name = "cli_list_checkpoints")]
    [Description(
    "Читает список точек восстановления конфигурации на устройстве. " +
    "Возвращает объединённый список из 'show archive' (авто-архивы) " +
    "и 'show flash: | include .cfg' + 'show flash:' (ручные копии). " +
    "Каждая точка помечена source='archive' или source='manual'.")]
    public async Task<IEnumerable<ContentBlock>> ListCheckpointsAsync(
    [Description("Бизнес-имя устройства, например Router-A")]
    string routerName,
    [Description("Фильтр по подстроке в имени файла (опционально)")]
    string? nameFilter = null)
    {
        if (!_registry.TryResolve(routerName, out var card))
            return Error($"Устройство '{routerName}' не найдено. " +
                         $"Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]");

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        var warnings = new List<string>();
        var checkpoints = new List<CheckpointInfo>();
        bool archiveConfigured = false;

        string? archiveRaw = null;
        try
        {
            var r = await _cli.ExecuteAsync(card.MgmtIp, "show archive");
            if (string.IsNullOrWhiteSpace(r.Output))
                r = await _cli.ExecuteViaShellAsync(card.MgmtIp, "show archive");
            archiveRaw = r.Output;

            if (!string.IsNullOrWhiteSpace(archiveRaw))
            {
                if (archiveRaw.Contains("Archive is not enabled", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add("Archive не включён (archive not enabled). " +
                                 "Используются только файлы из flash:, созданные вручную.");
                }
                else if (archiveRaw.Contains("Archive #", StringComparison.OrdinalIgnoreCase))
                {
                    archiveConfigured = true;

                    foreach (Match m in ArchiveLineRegex.Matches(archiveRaw))
                    {
                        var path = m.Groups[2].Value.Trim();
                        var fileName = Path.GetFileName(path);
                        if (string.IsNullOrEmpty(fileName)) continue;

                        if (!string.IsNullOrEmpty(nameFilter)
                            && !fileName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                            continue;

                        checkpoints.Add(new CheckpointInfo
                        {
                            Name = fileName,
                            Path = path,
                            Source = "archive",
                            ArchiveIndex = int.TryParse(m.Groups[1].Value, out var idx) ? idx : null
                        });
                    }

                    if (checkpoints.Count == 0)
                    {
                        warnings.Add(
                            "Archive сконфигурирован, но ни одна строка не распарсилась. " +
                            $"Сырой вывод 'show archive' (первые 800 символов): " +
                            $"{Truncate(archiveRaw, 800)}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "show archive failed on {Router}", card.Name);
            warnings.Add($"Не удалось выполнить 'show archive': {ex.Message}");
        }

        string? flashRaw = null;
        try
        {
            var r = await _cli.ExecuteAsync(card.MgmtIp, "show flash: | include .cfg");
            if (string.IsNullOrWhiteSpace(r.Output))
                r = await _cli.ExecuteViaShellAsync(card.MgmtIp, "show flash: | include .cfg");
            flashRaw = r.Output;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "show flash: | include .cfg failed on {Router}", card.Name);
            warnings.Add($"Не удалось выполнить 'show flash: | include .cfg': {ex.Message}");
        }

        string? flashFullRaw = null;
        try
        {
            var r = await _cli.ExecuteAsync(card.MgmtIp, "show flash:");
            if (string.IsNullOrWhiteSpace(r.Output))
                r = await _cli.ExecuteViaShellAsync(card.MgmtIp, "show flash:");
            flashFullRaw = r.Output;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "show flash: failed on {Router}", card.Name);
            warnings.Add($"Не удалось выполнить 'show flash:': {ex.Message}");
        }

        var flashSources = new[] { flashRaw, flashFullRaw };
        foreach (var flashOut in flashSources)
        {
            if (string.IsNullOrWhiteSpace(flashOut)) continue;

            foreach (Match m in FlashLineRegex.Matches(flashOut))
            {
                var fileName = m.Groups[2].Value.Trim();

                if (fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".lic", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".smb", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.IsNullOrEmpty(nameFilter)
                    && !fileName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (checkpoints.Any(c =>
                    string.Equals(c.Name, fileName, StringComparison.OrdinalIgnoreCase)))
                    continue;

                checkpoints.Add(new CheckpointInfo
                {
                    Name = fileName,
                    Path = $"flash:{fileName}",
                    Source = "manual",
                    SizeBytes = long.TryParse(m.Groups[1].Value, out var sz) ? sz : null
                });
            }
        }

        var result = new ListCheckpointsResult
        {
            Router = card.Name,
            MgmtIp = card.MgmtIp,
            Count = checkpoints.Count,
            Checkpoints = checkpoints,
            ArchiveConfigured = archiveConfigured,
            Warnings = warnings
        };

        result.Summary = checkpoints.Count == 0
            ? (archiveConfigured
                ? "Archive включён, но точек восстановления не найдено. " +
                  "Проверьте warnings на предмет нераспознанного формата."
                : "Точек восстановления не найдено.")
            : $"Найдено {checkpoints.Count} точ(ек): " +
              $"{checkpoints.Count(c => c.Source == "archive")} из archive, " +
              $"{checkpoints.Count(c => c.Source == "manual")} из flash.";

        return Ok(result);
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max] + "…";

    private static IEnumerable<ContentBlock> Ok(object payload) =>
        [new TextContentBlock { Text = JsonSerializer.Serialize(payload,
            new JsonSerializerOptions { WriteIndented = true }) }];

    private static IEnumerable<ContentBlock> Error(string message) =>
        [new TextContentBlock { Text = JsonSerializer.Serialize(new { error = message },
            new JsonSerializerOptions { WriteIndented = true }) }];
}