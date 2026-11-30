// Services/SshCliClient.cs
using System.Text;
using Microsoft.Extensions.Options;
using Renci.SshNet;
using System.Text.RegularExpressions;
using McpServer.Models;
using ConnectionInfo = Renci.SshNet.ConnectionInfo;
namespace McpServer.Services;

public class SshCliClient : ICliClient
{
    private readonly TopologyDiscoveryOptions _options;
    private readonly ILogger<SshCliClient> _logger;

    public SshCliClient(IOptions<TopologyDiscoveryOptions> options, ILogger<SshCliClient> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<CliResult> ExecuteAsync(string host, string command, CancellationToken ct = default)
    {
        var result = new CliResult { Command = command };

        try
        {
            var connInfo = new ConnectionInfo(
                host, 22,
                _options.Username,
                new PasswordAuthenticationMethod(_options.Username, _options.Password))
            {
                Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds)
            };

            using var client = new SshClient(connInfo);
            await Task.Run(() => client.Connect(), ct);

            using var cmd = client.CreateCommand(command);
            cmd.CommandTimeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds + 10);

            var async = cmd.BeginExecute();
            await Task.Run(() => cmd.EndExecute(async), ct);

            result.Output = cmd.Result ?? "";
            result.Error = cmd.ExtendedOutputStream?.ToString() ?? "";
            result.ExitStatus = cmd.ExitStatus;

            client.Disconnect();
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SSH {Host}: {Cmd}", host, command);
            result.Error = ex.Message;
            result.ExitStatus = -1;
            return result;
        }
    }

    public async Task<CliResult> ExecuteViaShellAsync(string host, string command, CancellationToken ct = default)
    {
        var result = new CliResult { Command = command };

        try
        {
            var connInfo = new ConnectionInfo(
                host, 22,
                _options.Username,
                new PasswordAuthenticationMethod(_options.Username, _options.Password))
            {
                Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds)
            };

            using var client = new SshClient(connInfo);
            await Task.Run(() => client.Connect(), ct);

            using var shell = client.CreateShellStream("vt100", 200, 60, 800, 600, 64 * 1024);

            await Task.Delay(500, ct);
            shell.Read();

            shell.WriteLine("terminal length 0");
            await Task.Delay(300, ct);
            shell.Read();

            shell.WriteLine(command);

            var output = new StringBuilder();
            var deadline = DateTime.UtcNow.AddSeconds(_options.RequestTimeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(200, ct);
                var chunk = shell.Read();
                if (string.IsNullOrEmpty(chunk)) continue;
                output.Append(chunk);
                if (System.Text.RegularExpressions.Regex.IsMatch(output.ToString(), @"[>#]\s*$"))
                    break;
            }

            client.Disconnect();
            result.Output = output.ToString();
            result.ExitStatus = 0;
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SSH shell {Host}: {Cmd}", host, command);
            result.Error = ex.Message;
            result.ExitStatus = -1;
            return result;
        }
    }

    private static readonly Regex AnsiRegex =
    new(@"\x1B\[[0-9;]*[a-zA-Z]", RegexOptions.Compiled);

    private static readonly Regex PromptRegex =
        new(@"[\w\.\-]+\s*[>#]\s*$", RegexOptions.Compiled);

    private static readonly Regex HopStartRegex =
        new(@"^\s*(\d+)\s+(.+)$", RegexOptions.Compiled);

    private static readonly Regex HopHostIpRegex =
        new(@"^(?<host>[\w\.\-]+)\s+\((?<ip>\d+\.\d+\.\d+\.\d+)\)\s+(?<probes>.+)$",
            RegexOptions.Compiled);

    private static readonly Regex HopIpOnlyRegex =
        new(@"^(?<ip>\d+\.\d+\.\d+\.\d+)\s+(?<probes>.+)$", RegexOptions.Compiled);

    private static readonly Regex AllTimeoutsRegex =
        new(@"^\*\s+\*", RegexOptions.Compiled);

    private static readonly Regex ProbeRegex =
        new(@"(\d+)\s*msec|\*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public async Task<TracerouteResult> TracerouteAsync(
    string host, string target,
    int maxHops = 15, int timeoutSec = 1, int probes = 1,
    int breakThreshold = 3, string? source = null,
    CancellationToken ct = default)
    {
        var variants = BuildTracerouteVariants(target, source, probes, timeoutSec, maxHops);
        TracerouteResult lastResult = new()
        {
            Target = target,
            MaxHops = maxHops,
            TimeoutSec = timeoutSec,
            Probes = probes,
            BreakThreshold = breakThreshold,
        };

        foreach (var cmd in variants)
        {
            ct.ThrowIfCancellationRequested();
            var result = await RunTracerouteOnceAsync(
                host, target, cmd, maxHops, timeoutSec, probes, breakThreshold, ct);

            if (result.Success) return result;

            if (result.Error != null && IsSyntaxError(result.Error))
            {
                _logger.LogInformation(
                    "Traceroute syntax rejected on {Host}: '{Cmd}' → {Err}. Пробую другой вариант.",
                    host, cmd, result.Error);
                lastResult = result;
                continue;
            }

            if (result.Hops.Count > 0)
                return result;

            lastResult = result;
        }

        return lastResult;
    }

    private static List<string> BuildTracerouteVariants(
        string target, string? source, int probes, int timeoutSec, int maxHops)
    {
        var variants = new List<string>();
        var commonTail = $"probe {probes} timeout {timeoutSec} max-hops {maxHops}";

        if (!string.IsNullOrWhiteSpace(source))
        {
            variants.Add($"traceroute ip {target} source {source} {commonTail}");
            variants.Add($"traceroute {target} source {source} {commonTail}");
            variants.Add($"traceroute {target} {commonTail} source {source}");
        }

        variants.Add($"traceroute ip {target} {commonTail}");
        variants.Add($"traceroute {target} {commonTail}");

        variants.Add($"traceroute {target}");

        return variants;
    }

    private async Task<TracerouteResult> RunTracerouteOnceAsync(
        string host, string target, string cliCmd,
        int maxHops, int timeoutSec, int probes, int breakThreshold,
        CancellationToken ct)
    {
        var result = new TracerouteResult
        {
            Target = target,
            Command = cliCmd,
            MaxHops = maxHops,
            TimeoutSec = timeoutSec,
            Probes = probes,
            BreakThreshold = breakThreshold,
        };

        SshClient? client = null;
        ShellStream? shell = null;
        var rawBuilder = new System.Text.StringBuilder();

        try
        {
            var connInfo = new ConnectionInfo(
                host, 22, _options.Username,
                new PasswordAuthenticationMethod(_options.Username, _options.Password))
            {
                Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds)
            };

            client = new SshClient(connInfo);
            await Task.Run(() => client.Connect(), ct);

            shell = client.CreateShellStream("vt100", 200, 60, 800, 600, 64 * 1024);

            shell.WriteLine("terminal length 0");
            await Task.Delay(300, ct);
            try { shell.Read(); } catch { }

            _logger.LogInformation("Traceroute on {Host}: {Cmd}", host, cliCmd);
            shell.WriteLine(cliCmd);
            shell.Flush();

            var parsedHops = new List<TracerouteHop>();
            var lineBuffer = new System.Text.StringBuilder();
            int consecutiveTimeouts = 0;
            bool interrupted = false;
            bool promptSeen = false;
            bool seenOutputSinceCmd = false;
            string? errorMessage = null;

            var deadline = DateTime.UtcNow.AddSeconds(
                (maxHops * Math.Max(probes, 1) * Math.Max(timeoutSec, 1)) + 20);

            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                await Task.Delay(150, ct);

                string chunk;
                try { chunk = shell.Read(); }
                catch { break; }

                if (string.IsNullOrEmpty(chunk)) continue;
                rawBuilder.Append(chunk);

                lineBuffer.Append(chunk);
                var lines = lineBuffer.ToString().Split('\n');
                lineBuffer.Clear();
                if (lines.Length > 0) lineBuffer.Append(lines[^1]);

                for (int i = 0; i < lines.Length - 1; i++)
                {
                    var line = StripAnsi(lines[i]).TrimEnd('\r');
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    if (IsSyntaxErrorLine(line))
                    {
                        errorMessage = line.Trim();
                        seenOutputSinceCmd = true;
                        promptSeen = true;
                        break;
                    }

                    if (line.Contains("Tracing the route", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("Type escape sequence", StringComparison.OrdinalIgnoreCase))
                    {
                        seenOutputSinceCmd = true;
                    }

                    var hop = ParseHopLine(line);
                    if (hop != null)
                    {
                        hop.Hop = parsedHops.Count + 1;
                        parsedHops.Add(hop);
                        seenOutputSinceCmd = true;

                        if (hop.Status == "timeout") consecutiveTimeouts++;
                        else consecutiveTimeouts = 0;

                        if (!interrupted && consecutiveTimeouts >= breakThreshold)
                        {
                            _logger.LogInformation(
                                "Traceroute {Host}: {N} consecutive timeouts → Ctrl+C",
                                host, consecutiveTimeouts);
                            try { shell.Write("\x03"); shell.Flush(); interrupted = true; }
                            catch (Exception ex)
                            {
                                _logger.LogWarning("Ctrl+C failed: {Err}", ex.Message);
                            }
                        }
                        continue;
                    }

                    if (PromptRegex.IsMatch(line)
                        && !line.Contains("traceroute", StringComparison.OrdinalIgnoreCase))
                    {
                        if (seenOutputSinceCmd || parsedHops.Count > 0 || interrupted)
                        {
                            promptSeen = true;
                            break;
                        }
                    }
                }

                if (promptSeen) break;
            }

            result.Hops = parsedHops;
            result.Interrupted = interrupted;
            result.RawOutput = rawBuilder.ToString();

            if (errorMessage != null)
            {
                result.Success = false;
                result.Error = errorMessage;
                result.Summary = $"Команда '{cliCmd}' отклонена устройством: {errorMessage}";
                return result;
            }

            if (parsedHops.Count == 0)
            {
                result.Success = false;
                var firstMeaningful = rawBuilder.ToString()
                    .Split('\n')
                    .Select(l => StripAnsi(l).Trim())
                    .FirstOrDefault(l =>
                        !string.IsNullOrEmpty(l)
                        && !l.Contains("traceroute", StringComparison.OrdinalIgnoreCase)
                        && !PromptRegex.IsMatch(l));
                result.Error = firstMeaningful ?? "Устройство не вернуло разборчивого вывода";
                result.Summary = $"Traceroute не дал результата: {result.Error}";
                return result;
            }

            result.Success = true;
            PostProcess(result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Traceroute error on {Host}", host);
            result.Success = false;
            result.Error = ex.Message;
            return result;
        }
        finally
        {
            try { shell?.Dispose(); } catch { }
            try { if (client?.IsConnected == true) client.Disconnect(); client?.Dispose(); } catch { }
        }
    }

    private static bool IsSyntaxError(string message)
        => IsSyntaxErrorLine(message);

    private static bool IsSyntaxErrorLine(string line)
    {
        return line.Contains("% Invalid input", StringComparison.OrdinalIgnoreCase)
            || line.Contains("% Incomplete command", StringComparison.OrdinalIgnoreCase)
            || line.Contains("% Ambiguous command", StringComparison.OrdinalIgnoreCase)
            || line.Contains("% Unknown command", StringComparison.OrdinalIgnoreCase)
            || line.Contains("% Error", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripAnsi(string input)
        => AnsiRegex.Replace(input, "");

    private static TracerouteHop? ParseHopLine(string line)
    {
        var startMatch = HopStartRegex.Match(line);
        if (!startMatch.Success) return null;

        if (!int.TryParse(startMatch.Groups[1].Value, out _)) return null;
        var rest = startMatch.Groups[2].Value.Trim();
        if (string.IsNullOrEmpty(rest)) return null;

        if (AllTimeoutsRegex.IsMatch(rest))
        {
            return new TracerouteHop
            {
                Status = "timeout",
                ProbesMs = new List<int?> { null, null, null },
            };
        }

        var hostIp = HopHostIpRegex.Match(rest);
        if (hostIp.Success)
        {
            var hop = new TracerouteHop
            {
                Hostname = hostIp.Groups["host"].Value,
                Address = hostIp.Groups["ip"].Value,
                Status = "ok",
            };
            hop.ProbesMs = ParseProbes(hostIp.Groups["probes"].Value);
            return hop;
        }

        var ipOnly = HopIpOnlyRegex.Match(rest);
        if (ipOnly.Success)
        {
            var hop = new TracerouteHop
            {
                Address = ipOnly.Groups["ip"].Value,
                Status = "ok",
            };
            hop.ProbesMs = ParseProbes(ipOnly.Groups["probes"].Value);
            return hop;
        }

        return null;
    }

    private static List<int?> ParseProbes(string probesStr)
    {
        var probes = new List<int?>();
        foreach (Match m in ProbeRegex.Matches(probesStr))
        {
            if (m.Value == "*") probes.Add(null);
            else if (int.TryParse(m.Groups[1].Value, out var ms)) probes.Add(ms);
        }
        return probes;
    }

    private static void PostProcess(TracerouteResult result)
    {
        if (result.Hops.Count == 0)
        {
            result.Success = false;
            result.Summary = "Traceroute не дал разборчивого вывода.";
            result.DiagnosticHints.Add(
                "Устройство не ответило на traceroute. Проверьте SSH-доступность, " +
                "корректность target и что traceroute поддерживается.");
            return;
        }

        result.Success = true;

        bool reached = false;
        if (!string.IsNullOrWhiteSpace(result.TargetIp))
        {
            reached = result.Hops.Any(h =>
                h.Status == "ok"
                && !string.IsNullOrEmpty(h.Address)
                && h.Address == result.TargetIp);
        }

        if (!reached)
        {
            var last = result.Hops.LastOrDefault();
            if (last != null && last.Status == "ok" && last.Address != null)
            {
                reached = result.Hops.Count <= result.MaxHops
                    && last.Hop == result.Hops.Count;
            }
        }

        result.Reached = reached;

        result.BreakHop = null;
        if (!reached)
        {
            int consecutive = 0;
            int firstTimeoutIndex = -1;

            for (int i = 0; i < result.Hops.Count; i++)
            {
                if (result.Hops[i].Status == "timeout")
                {
                    if (consecutive == 0) firstTimeoutIndex = i;
                    consecutive++;
                }
                else
                {
                    consecutive = 0;
                    firstTimeoutIndex = -1;
                }

                if (consecutive >= result.BreakThreshold && result.BreakHop == null)
                {
                    result.BreakHop = result.Hops[firstTimeoutIndex].Hop;
                    break;
                }
            }

            if (result.BreakHop == null)
            {
                var firstTimeout = result.Hops.FirstOrDefault(h => h.Status == "timeout");
                if (firstTimeout != null) result.BreakHop = firstTimeout.Hop;
            }
        }

        result.Summary = BuildSummary(result);
        result.DiagnosticHints = BuildHints(result);
    }

    private static string BuildSummary(TracerouteResult r)
    {
        if (r.Reached)
        {
            return $"Target {r.TargetIp ?? r.Target} достигнут за {r.Hops.Count} хоп(ов).";
        }

        if (r.BreakHop == null)
        {
            return $"Target {r.TargetIp ?? r.Target} не достигнут. Точка обрыва не определена.";
        }

        if (r.BreakHop == 1)
        {
            return $"Первый хоп не отвечает — цель {r.TargetIp ?? r.Target} недостижима " +
                   $"или ICMP фильтруется на первом же устройстве.";
        }

        var lastGoodHop = r.Hops.FirstOrDefault(h => h.Hop == r.BreakHop - 1);
        var lastGoodAddr = lastGoodHop?.Address ?? "?";
        return $"Обрыв после хопа {r.BreakHop - 1} ({lastGoodAddr}). " +
               $"Хопы начиная с #{r.BreakHop} не отвечают.";
    }


    public async Task<CliResult> ExecuteWithPromptRepliesAsync(
        string host, string command, int replies = 2, CancellationToken ct = default)
    {
        var result = new CliResult { Command = command };
        SshClient? client = null;
        ShellStream? shell = null;
        var output = new System.Text.StringBuilder();

        try
        {
            var connInfo = new ConnectionInfo(
                host, 22, _options.Username,
                new PasswordAuthenticationMethod(_options.Username, _options.Password))
            {
                Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds)
            };

            client = new SshClient(connInfo);
            await Task.Run(() => client.Connect(), ct);

            shell = client.CreateShellStream("vt100", 200, 60, 800, 600, 64 * 1024);

            shell.WriteLine("terminal length 0");
            await Task.Delay(300, ct);
            try { shell.Read(); } catch { }

            shell.WriteLine(command);
            shell.Flush();

            for (int i = 0; i < replies; i++)
            {
                await Task.Delay(400, ct);
                try { shell.Write("\r"); shell.Flush(); } catch { }
            }

            var deadline = DateTime.UtcNow.AddSeconds(_options.RequestTimeoutSeconds + 10);
            var buffer = new System.Text.StringBuilder();
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                await Task.Delay(150, ct);
                string chunk;
                try { chunk = shell.Read(); } catch { break; }
                if (string.IsNullOrEmpty(chunk)) continue;
                buffer.Append(chunk);
                output.Append(chunk);

                var cleaned = System.Text.RegularExpressions.Regex.Replace(
                    buffer.ToString(), @"\x1B\[[0-9;]*[a-zA-Z]", "");
                var lines = cleaned.Split('\n');
                if (lines.Length > 0 && PromptRegex.IsMatch(lines[^1].TrimEnd('\r')))
                    break;
            }

            result.Output = output.ToString();
            result.ExitStatus = 0;
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ExecuteWithPromptReplies {Host}: {Cmd}", host, command);
            result.Error = ex.Message;
            result.ExitStatus = -1;
            return result;
        }
        finally
        {
            try { shell?.Dispose(); } catch { }
            try { if (client?.IsConnected == true) client.Disconnect(); client?.Dispose(); } catch { }
        }
    }

    private static List<string> BuildHints(TracerouteResult r)
    {
        var hints = new List<string>();

        if (r.Reached)
        {
            hints.Add($"Путь до {r.TargetIp ?? r.Target} полностью доступен.");
            var intermediateTimeouts = r.Hops.Take(r.Hops.Count - 1)
                .Count(h => h.Status == "timeout");
            if (intermediateTimeouts > 0)
            {
                hints.Add(
                    $"{intermediateTimeouts} промежуточных хопа не ответили — это нормально " +
                    $"(ICMP rate-limiting на транзитных маршрутизаторах). " +
                    $"Конечная цель достигнута, обрыва нет.");
            }
            return hints;
        }

        if (r.BreakHop == null)
        {
            hints.Add("Обрыв не локализован — возможно, target достижим, но не отвечает на ICMP, " +
                      "либо на пути срабатывает ACL.");
            hints.Add($"Проверьте политики фильтрации ICMP на пути к {r.TargetIp ?? r.Target}.");
            return hints;
        }

        if (r.BreakHop == 1)
        {
            hints.Add($"Первый хоп не отвечает — цель {r.TargetIp ?? r.Target} не в directly-connected " +
                      $"подсети, либо маршрут отсутствует, либо первый хоп фильтрует ICMP.");
            hints.Add("Рекомендация: cisco-restconf_get_routing_table на источнике — " +
                      "есть ли маршрут к target?");
        }
        else
        {
            var lastGoodHop = r.Hops.FirstOrDefault(h => h.Hop == r.BreakHop - 1);
            var lastGoodAddr = lastGoodHop?.Address ?? "?";
            hints.Add(
                $"Последний ответивший хоп: #{r.BreakHop - 1} ({lastGoodAddr}). " +
                $"Проблема на линке между hop {r.BreakHop - 1} и hop {r.BreakHop}.");
            hints.Add(
                $"Рекомендация: cisco-restconf_get_interface_stats на устройстве " +
                $"{lastGoodHop?.Hostname ?? lastGoodAddr} — проверить интерфейс в сторону target " +
                $"(admin/oper status, errors, discards).");
            hints.Add(
                $"Также проверить routing table на {lastGoodHop?.Hostname ?? lastGoodAddr} — " +
                $"есть ли маршрут к {r.TargetIp ?? r.Target}?");
        }

        if (r.Interrupted)
        {
            hints.Add(
                $"Процесс traceroute прерван после {r.BreakThreshold} подряд идущих timeout — " +
                $"дальнейшие хопы не проверялись, чтобы не тратить время.");
        }

        return hints;
    }
}