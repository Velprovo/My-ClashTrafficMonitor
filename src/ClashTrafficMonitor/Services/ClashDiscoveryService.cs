using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using ClashTrafficMonitor.Models;

namespace ClashTrafficMonitor.Services;

public static class ClashDiscoveryService
{
    public static string ClashVergeDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "io.github.clash-verge-rev.clash-verge-rev");

    public static bool IsClashRunning()
    {
        try
        {
            foreach (var name in new[] { "verge-mihomo", "mihomo", "clash-verge", "clash" })
            {
                var procs = Process.GetProcessesByName(name);
                if (procs.Length > 0)
                {
                    foreach (var p in procs) p.Dispose();
                    return true;
                }
            }
        }
        catch
        {
            // Ignore process enumeration errors
        }

        return EnumerateLiveMihomoPipes().Count > 0;
    }

    public static List<ClashEndpointInfo> DiscoverCandidates(AppSettings? settings = null)
    {
        var list = new List<ClashEndpointInfo>();

        // 1. Manual override
        if (!string.IsNullOrWhiteSpace(settings?.ManualControllerUrl))
        {
            var raw = settings.ManualControllerUrl.Trim();
            if (raw.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new ClashEndpointInfo
                {
                    Kind = EndpointKind.NamedPipe,
                    PipeName = raw[@"\\.\pipe\".Length..],
                    Secret = settings.ManualSecret?.Trim() ?? string.Empty,
                    SourceDescription = "手动指定命名管道"
                });
            }
            else
            {
                var url = raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? raw.TrimEnd('/')
                    : "http://" + raw.TrimEnd('/');
                list.Add(new ClashEndpointInfo
                {
                    Kind = EndpointKind.Http,
                    BaseUrl = url,
                    Secret = settings.ManualSecret?.Trim() ?? string.Empty,
                    SourceDescription = "手动指定 HTTP 地址"
                });
            }
        }

        var (configPipe, configHttp, configSecret) = ReadClashConfigHints();

        // 2. Live Windows named pipes (preferred for Clash Verge Rev service/sidecar mode)
        foreach (var pipeName in EnumerateLiveMihomoPipes())
        {
            list.Add(new ClashEndpointInfo
            {
                Kind = EndpointKind.NamedPipe,
                PipeName = pipeName,
                Secret = configSecret,
                SourceDescription = "自动发现运行中命名管道"
            });
        }

        // 3. Config external-controller-pipe fallback
        if (!string.IsNullOrWhiteSpace(configPipe))
        {
            var cleanPipe = configPipe.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
                ? configPipe[@"\\.\pipe\".Length..]
                : configPipe;
            if (!list.Any(e => e.Kind == EndpointKind.NamedPipe &&
                               string.Equals(e.PipeName, cleanPipe, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(new ClashEndpointInfo
                {
                    Kind = EndpointKind.NamedPipe,
                    PipeName = cleanPipe,
                    Secret = configSecret,
                    SourceDescription = "Clash 配置文件命名管道"
                });
            }
        }

        // 4. Config HTTP external-controller fallback
        if (!string.IsNullOrWhiteSpace(configHttp))
        {
            var normalized = NormalizeHttpController(configHttp);
            if (!string.IsNullOrEmpty(normalized))
            {
                list.Add(new ClashEndpointInfo
                {
                    Kind = EndpointKind.Http,
                    BaseUrl = normalized,
                    Secret = configSecret,
                    SourceDescription = "Clash 配置文件 HTTP 端口"
                });
            }
        }

        // 5. Common default ports
        foreach (var fallback in new[] { "http://127.0.0.1:9097", "http://127.0.0.1:9090" })
        {
            if (!list.Any(e => e.Kind == EndpointKind.Http &&
                               string.Equals(e.BaseUrl, fallback, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(new ClashEndpointInfo
                {
                    Kind = EndpointKind.Http,
                    BaseUrl = fallback,
                    Secret = configSecret,
                    SourceDescription = "默认本地控制端口"
                });
            }
        }

        return list;
    }

    public static List<string> EnumerateLiveMihomoPipes()
    {
        try
        {
            var pipes = Directory.GetFiles(@"\\.\pipe\")
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Cast<string>()
                .Where(n => n.Contains("mihomo", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(n, "clash-verge-service", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n.StartsWith("verge-mihomo-production", StringComparison.OrdinalIgnoreCase) ? 0
                            : n.StartsWith("verge-mihomo-sidecar", StringComparison.OrdinalIgnoreCase) ? 1
                            : n.StartsWith("verge-mihomo-", StringComparison.OrdinalIgnoreCase) ? 2
                            : 3)
                .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return pipes;
        }
        catch
        {
            return [];
        }
    }

    private static (string Pipe, string Http, string Secret) ReadClashConfigHints()
    {
        string pipe = string.Empty;
        string http = string.Empty;
        string secret = string.Empty;

        foreach (var fileName in new[] { "clash-verge.yaml", "config.yaml" })
        {
            var fullPath = Path.Combine(ClashVergeDir, fileName);
            if (!File.Exists(fullPath)) continue;
            try
            {
                foreach (var rawLine in File.ReadLines(fullPath, Encoding.UTF8))
                {
                    var line = rawLine.TrimEnd();
                    if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
                    if (char.IsWhiteSpace(line[0])) continue; // top-level keys only

                    if (string.IsNullOrEmpty(pipe) && TryExtractYamlValue(line, "external-controller-pipe", out var pv))
                        pipe = pv;
                    else if (string.IsNullOrEmpty(http) && TryExtractYamlValue(line, "external-controller", out var hv))
                        http = hv;
                    else if (string.IsNullOrEmpty(secret) && TryExtractYamlValue(line, "secret", out var sv))
                        secret = sv;
                }
            }
            catch
            {
                // Ignore transient file read locks
            }
        }

        return (pipe, http, secret);
    }

    private static bool TryExtractYamlValue(string line, string key, out string value)
    {
        value = string.Empty;
        var prefix = key + ":";
        if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var rest = line[prefix.Length..].Trim();
        // Strip inline comments when unquoted
        if (rest.Length > 0 && rest[0] != '\'' && rest[0] != '"')
        {
            var hashIdx = rest.IndexOf(" #", StringComparison.Ordinal);
            if (hashIdx >= 0) rest = rest[..hashIdx].Trim();
        }
        rest = rest.Trim().Trim('\'', '"');
        if (rest.Equals("null", StringComparison.OrdinalIgnoreCase) || rest == "~")
            rest = string.Empty;
        value = rest;
        return !string.IsNullOrEmpty(value);
    }

    private static string NormalizeHttpController(string raw)
    {
        var value = raw.Trim();
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.StartsWith(':')) value = "127.0.0.1" + value;
        else if (value.StartsWith("0.0.0.0:", StringComparison.Ordinal)) value = "127.0.0.1:" + value[8..];
        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            value = "http://" + value;
        }
        return value.TrimEnd('/');
    }

    public static List<SubscriptionProfile> ReadSubscriptions(string? profilesYamlPath = null)
    {
        var path = profilesYamlPath ?? Path.Combine(ClashVergeDir, "profiles.yaml");
        if (!File.Exists(path)) return [];
        try
        {
            var content = File.ReadAllText(path, Encoding.UTF8);
            return ParseProfilesYaml(content);
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// Pure read-only parser for Clash Verge Rev profiles.yaml.
    /// Intentionally ignores url / token / secret fields so credentials never enter memory.
    /// </summary>
    public static List<SubscriptionProfile> ParseProfilesYaml(string yamlContent)
    {
        var result = new List<SubscriptionProfile>();
        if (string.IsNullOrWhiteSpace(yamlContent)) return result;

        string currentUid = string.Empty;
        bool inItems = false;
        bool inExtra = false;
        int extraIndent = -1;

        string itemUid = string.Empty;
        string itemType = string.Empty;
        string itemName = string.Empty;
        long itemUpdated = 0;
        long extraUpload = 0;
        long extraDownload = 0;
        long extraTotal = 0;
        long extraExpire = 0;
        bool hasItem = false;

        void FlushItem()
        {
            if (hasItem && string.Equals(itemType, "remote", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(itemUid))
            {
                result.Add(new SubscriptionProfile
                {
                    Uid = itemUid,
                    Name = string.IsNullOrWhiteSpace(itemName) || itemName.Equals("null", StringComparison.OrdinalIgnoreCase)
                        ? itemUid
                        : itemName,
                    UploadBytes = extraUpload,
                    DownloadBytes = extraDownload,
                    TotalBytes = extraTotal,
                    ExpireUnix = extraExpire,
                    UpdatedUnix = itemUpdated,
                    IsCurrent = string.Equals(itemUid, currentUid, StringComparison.Ordinal)
                });
            }
            itemUid = string.Empty;
            itemType = string.Empty;
            itemName = string.Empty;
            itemUpdated = 0;
            extraUpload = 0;
            extraDownload = 0;
            extraTotal = 0;
            extraExpire = 0;
            hasItem = false;
            inExtra = false;
            extraIndent = -1;
        }

        var lines = yamlContent.Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            var trimmedStart = line.TrimStart();
            if (trimmedStart.StartsWith('#')) continue;

            int indent = line.Length - trimmedStart.Length;

            if (indent == 0 && !trimmedStart.StartsWith("- ", StringComparison.Ordinal))
            {
                if (TryExtractYamlValue(trimmedStart, "current", out var cur))
                {
                    currentUid = cur;
                    continue;
                }
                if (trimmedStart.StartsWith("items:", StringComparison.OrdinalIgnoreCase))
                {
                    inItems = true;
                    continue;
                }
                if (inItems)
                {
                    FlushItem();
                    inItems = false;
                }
                continue;
            }

            if (!inItems) continue;

            if (indent == 0 && trimmedStart.StartsWith("- ", StringComparison.Ordinal))
            {
                FlushItem();
                hasItem = true;
                var afterDash = trimmedStart[2..].Trim();
                if (TryExtractYamlValue(afterDash, "uid", out var u)) itemUid = u;
                else if (TryExtractYamlValue(afterDash, "type", out var t)) itemType = t;
                else if (TryExtractYamlValue(afterDash, "name", out var n)) itemName = n;
                continue;
            }

            if (!hasItem) continue;

            // Ignore nested list items such as `selected: - name: ...`
            if (indent > 2 && inExtra)
            {
                if (TryExtractLong(trimmedStart, "upload", out var up)) extraUpload = up;
                else if (TryExtractLong(trimmedStart, "download", out var dn)) extraDownload = dn;
                else if (TryExtractLong(trimmedStart, "total", out var tot)) extraTotal = tot;
                else if (TryExtractLong(trimmedStart, "expire", out var exp)) extraExpire = exp;
                continue;
            }

            if (inExtra && indent <= extraIndent)
            {
                inExtra = false;
                extraIndent = -1;
            }

            if (trimmedStart.StartsWith("- ", StringComparison.Ordinal))
                continue;

            // Ignore nested child sections like `selected:` or `option:`
            if (indent > 2)
                continue;

            // Never read url, secret, token, headers
            if (trimmedStart.StartsWith("url:", StringComparison.OrdinalIgnoreCase) ||
                trimmedStart.StartsWith("secret:", StringComparison.OrdinalIgnoreCase) ||
                trimmedStart.StartsWith("token:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (trimmedStart.Equals("extra:", StringComparison.OrdinalIgnoreCase))
            {
                inExtra = true;
                extraIndent = indent;
                continue;
            }

            if (TryExtractYamlValue(trimmedStart, "uid", out var uid)) itemUid = uid;
            else if (TryExtractYamlValue(trimmedStart, "type", out var type)) itemType = type;
            else if (TryExtractYamlValue(trimmedStart, "name", out var name)) itemName = name;
            else if (TryExtractLong(trimmedStart, "updated", out var upd)) itemUpdated = upd;
        }

        FlushItem();

        // Update IsCurrent in case `current:` appeared after `items:`
        if (!string.IsNullOrEmpty(currentUid))
        {
            foreach (var p in result)
                p.IsCurrent = string.Equals(p.Uid, currentUid, StringComparison.Ordinal);
        }

        return result.OrderByDescending(p => p.IsCurrent).ThenByDescending(p => p.UpdatedUnix).ToList();
    }

    private static bool TryExtractLong(string line, string key, out long value)
    {
        value = 0;
        if (!TryExtractYamlValue(line, key, out var raw)) return false;
        raw = Regex.Replace(raw, @"[^\d\-]", "");
        return long.TryParse(raw, out value);
    }
}
