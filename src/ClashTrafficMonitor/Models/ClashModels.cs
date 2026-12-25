using System.Text.Json.Serialization;

namespace ClashTrafficMonitor.Models;

public enum TrafficCategory
{
    Proxy = 0,
    Direct = 1,
    Reject = 2
}

public enum EndpointKind
{
    NamedPipe,
    Http
}

public enum MonitorState
{
    WaitingForClash,
    Connected,
    Reconnecting
}

public sealed class MihomoConnectionsResponse
{
    [JsonPropertyName("downloadTotal")]
    public long DownloadTotal { get; set; }

    [JsonPropertyName("uploadTotal")]
    public long UploadTotal { get; set; }

    [JsonPropertyName("connections")]
    public List<MihomoConnection>? Connections { get; set; }
}

public sealed class MihomoConnection
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("metadata")]
    public MihomoMetadata? Metadata { get; set; }

    [JsonPropertyName("upload")]
    public long Upload { get; set; }

    [JsonPropertyName("download")]
    public long Download { get; set; }

    [JsonPropertyName("start")]
    public string? Start { get; set; }

    [JsonPropertyName("chains")]
    public List<string>? Chains { get; set; }

    [JsonPropertyName("rule")]
    public string? Rule { get; set; }

    [JsonPropertyName("rulePayload")]
    public string? RulePayload { get; set; }
}

public sealed class MihomoMetadata
{
    [JsonPropertyName("network")]
    public string? Network { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("sourceIP")]
    public string? SourceIP { get; set; }

    [JsonPropertyName("destinationIP")]
    public string? DestinationIP { get; set; }

    [JsonPropertyName("sourcePort")]
    public string? SourcePort { get; set; }

    [JsonPropertyName("destinationPort")]
    public string? DestinationPort { get; set; }

    [JsonPropertyName("host")]
    public string? Host { get; set; }

    [JsonPropertyName("sniffHost")]
    public string? SniffHost { get; set; }

    [JsonPropertyName("process")]
    public string? Process { get; set; }

    [JsonPropertyName("processPath")]
    public string? ProcessPath { get; set; }

    [JsonPropertyName("remoteDestination")]
    public string? RemoteDestination { get; set; }

    public string ResolveHost()
    {
        if (!string.IsNullOrWhiteSpace(Host)) return Host.Trim();
        if (!string.IsNullOrWhiteSpace(SniffHost)) return SniffHost.Trim();
        if (!string.IsNullOrWhiteSpace(DestinationIP)) return DestinationIP.Trim();
        if (!string.IsNullOrWhiteSpace(RemoteDestination)) return RemoteDestination.Trim();
        return "未知目标";
    }

    public string ResolveProcessName()
    {
        if (!string.IsNullOrWhiteSpace(Process)) return Process.Trim();
        if (!string.IsNullOrWhiteSpace(ProcessPath))
        {
            var fileName = System.IO.Path.GetFileName(ProcessPath.Trim());
            if (!string.IsNullOrWhiteSpace(fileName)) return fileName;
        }
        return "未知进程";
    }
}

public static class TrafficClassifier
{
    public static TrafficCategory Classify(IReadOnlyList<string>? chains)
    {
        if (chains is null || chains.Count == 0)
            return TrafficCategory.Direct;

        var first = chains[0]?.Trim() ?? string.Empty;
        if (first.Length == 0 ||
            string.Equals(first, "DIRECT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(first, "PASS", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(first, "COMPATIBLE", StringComparison.OrdinalIgnoreCase))
        {
            return TrafficCategory.Direct;
        }

        if (first.StartsWith("REJECT", StringComparison.OrdinalIgnoreCase) ||
            first.Equals("DROP", StringComparison.OrdinalIgnoreCase) ||
            first.Equals("BLOCK", StringComparison.OrdinalIgnoreCase))
        {
            return TrafficCategory.Reject;
        }

        for (int i = 0; i < chains.Count; i++)
        {
            if (string.Equals(chains[i]?.Trim(), "DIRECT", StringComparison.OrdinalIgnoreCase))
                return TrafficCategory.Direct;
        }

        return TrafficCategory.Proxy;
    }
}

public sealed class SubscriptionProfile
{
    public string Uid { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long TotalBytes { get; set; }
    public long ExpireUnix { get; set; }
    public long UpdatedUnix { get; set; }
    public bool IsCurrent { get; set; }

    public long UsedBytes => Math.Max(0, UploadBytes) + Math.Max(0, DownloadBytes);
    public long RemainingBytes => TotalBytes > 0 ? Math.Max(0, TotalBytes - UsedBytes) : 0;
    public double UsagePercent => TotalBytes > 0 ? Math.Clamp(UsedBytes * 100.0 / TotalBytes, 0, 100) : 0;
    public string UploadDisplay => Formatters.FormatBytes(UploadBytes);
    public string DownloadDisplay => Formatters.FormatBytes(DownloadBytes);
    public string TotalDisplay => TotalBytes > 0 ? Formatters.FormatBytes(TotalBytes) : "不限";
    public string CurrentDisplay => IsCurrent ? "● 当前" : "";

    public string ExpireDisplay
    {
        get
        {
            if (ExpireUnix <= 0) return "长期有效";
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(ExpireUnix).ToLocalTime().ToString("yyyy-MM-dd");
            }
            catch
            {
                return "未知";
            }
        }
    }

    public string UpdatedDisplay
    {
        get
        {
            if (UpdatedUnix <= 0) return "未知";
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(UpdatedUnix).ToLocalTime().ToString("MM-dd HH:mm");
            }
            catch
            {
                return "未知";
            }
        }
    }
}

public sealed class ClashEndpointInfo
{
    public EndpointKind Kind { get; set; }
    public string PipeName { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty;
    public string SourceDescription { get; set; } = string.Empty;

    public string DisplayEndpoint => Kind == EndpointKind.NamedPipe
        ? $"命名管道: {ShortPipeName}"
        : $"HTTP: {BaseUrl}";

    public string ShortPipeName
    {
        get
        {
            if (string.IsNullOrEmpty(PipeName)) return string.Empty;
            return PipeName.Length > 34 ? PipeName[..31] + "..." : PipeName;
        }
    }
}
