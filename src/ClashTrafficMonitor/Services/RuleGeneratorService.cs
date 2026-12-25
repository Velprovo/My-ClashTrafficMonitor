using System.IO;
using System.Net;
using System.Text;

namespace ClashTrafficMonitor.Services;

public static class RuleGeneratorService
{
    private static readonly HashSet<string> TwoPartTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.cn", "net.cn", "org.cn", "gov.cn", "edu.cn", "ac.cn",
        "co.uk", "org.uk", "ac.uk", "gov.uk",
        "co.jp", "ne.jp", "or.jp", "ac.jp",
        "com.hk", "org.hk", "com.tw", "org.tw",
        "com.au", "net.au", "co.kr", "com.sg", "com.br"
    };

    public static string GenerateProcessRule(string processName, string policy = "DIRECT")
    {
        var clean = processName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(clean)) return string.Empty;
        return $"PROCESS-NAME,{clean},{policy}";
    }

    public static string GenerateDomainRule(string host, string policy = "DIRECT")
    {
        var clean = NormalizeHost(host);
        if (string.IsNullOrEmpty(clean)) return string.Empty;

        if (IPAddress.TryParse(clean, out var ip))
        {
            var prefix = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
            var ruleType = prefix == 32 ? "IP-CIDR" : "IP-CIDR6";
            return $"{ruleType},{ip}/{prefix},{policy},no-resolve";
        }

        return $"DOMAIN,{clean},{policy}";
    }

    public static string GenerateDomainSuffixRule(string host, string policy = "DIRECT")
    {
        var clean = NormalizeHost(host);
        if (string.IsNullOrEmpty(clean)) return string.Empty;

        if (IPAddress.TryParse(clean, out _))
            return GenerateDomainRule(clean, policy);

        var suffix = ExtractRegistrableSuffix(clean);
        return $"DOMAIN-SUFFIX,{suffix},{policy}";
    }

    public static string ExtractRegistrableSuffix(string host)
    {
        var clean = NormalizeHost(host);
        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2) return clean;

        var lastTwo = $"{parts[^2]}.{parts[^1]}";
        if (TwoPartTlds.Contains(lastTwo) && parts.Length >= 3)
            return $"{parts[^3]}.{parts[^2]}.{parts[^1]}";

        return lastTwo;
    }

    public static string GenerateClashVergeMergeSnippet(IEnumerable<string> rules)
    {
        var distinct = rules
            .Select(r => r?.Trim())
            .Where(r => !string.IsNullOrEmpty(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("# 粘贴到 Clash Verge Rev「订阅」→ 右键当前配置「编辑扩展配置(Merge)」或全局覆写");
        sb.AppendLine("prepend-rules:");
        foreach (var rule in distinct)
        {
            sb.Append("  - ").AppendLine(rule);
        }
        return sb.ToString();
    }

    private static string NormalizeHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return string.Empty;
        var clean = host.Trim().TrimEnd('.');
        if (clean == "未知目标") return string.Empty;
        if (clean.StartsWith('[') && clean.EndsWith(']'))
            clean = clean[1..^1];
        return clean;
    }
}
