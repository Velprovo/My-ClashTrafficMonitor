using System.Text.Json.Serialization;

namespace ClashTrafficMonitor.Models;

public enum TimeRangePreset
{
    Today,
    Last7Days,
    Last30Days,
    All
}

public enum TrafficScopeFilter
{
    ProxyOnly,
    All,
    DirectOnly
}

public sealed class TrafficDeltaRecord
{
    public string HourBucket { get; set; } = string.Empty;
    public TrafficCategory Category { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string ProcessPath { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string ProxyNode { get; set; } = string.Empty;
    public string ProxyGroup { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
}

public sealed class TrafficSummary
{
    public long ProxyUploadBytes { get; set; }
    public long ProxyDownloadBytes { get; set; }
    public long DirectUploadBytes { get; set; }
    public long DirectDownloadBytes { get; set; }
    public long RejectUploadBytes { get; set; }
    public long RejectDownloadBytes { get; set; }

    public long ProxyTotalBytes => ProxyUploadBytes + ProxyDownloadBytes;
    public long DirectTotalBytes => DirectUploadBytes + DirectDownloadBytes;
    public long RejectTotalBytes => RejectUploadBytes + RejectDownloadBytes;
    public long AllUploadBytes => ProxyUploadBytes + DirectUploadBytes + RejectUploadBytes;
    public long AllDownloadBytes => ProxyDownloadBytes + DirectDownloadBytes + RejectDownloadBytes;
    public long AllTotalBytes => ProxyTotalBytes + DirectTotalBytes + RejectTotalBytes;
}

public sealed class ProcessUsageRow
{
    public string ProcessName { get; set; } = string.Empty;
    public string ProcessPath { get; set; } = string.Empty;
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long TotalBytes => UploadBytes + DownloadBytes;
    public double SharePercent { get; set; }
    public double UploadRatioPercent => TotalBytes > 0 ? UploadBytes * 100.0 / TotalBytes : 0;
    public string TopNode { get; set; } = string.Empty;
    public string TopRule { get; set; } = string.Empty;
    public int HostCount { get; set; }

    public string UploadDisplay => Formatters.FormatBytes(UploadBytes);
    public string DownloadDisplay => Formatters.FormatBytes(DownloadBytes);
    public string TotalDisplay => Formatters.FormatBytes(TotalBytes);
    public string ShareDisplay => $"{SharePercent:0.0}%";
    public string UploadRatioDisplay => $"{UploadRatioPercent:0}%";
}

public sealed class HostUsageRow
{
    public string Host { get; set; } = string.Empty;
    public string ProcessSummary { get; set; } = string.Empty;
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long TotalBytes => UploadBytes + DownloadBytes;
    public double SharePercent { get; set; }
    public string ProxyNode { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;

    public string UploadDisplay => Formatters.FormatBytes(UploadBytes);
    public string DownloadDisplay => Formatters.FormatBytes(DownloadBytes);
    public string TotalDisplay => Formatters.FormatBytes(TotalBytes);
    public string ShareDisplay => $"{SharePercent:0.0}%";
}

public sealed class NodeRuleUsageRow
{
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long TotalBytes => UploadBytes + DownloadBytes;
    public double SharePercent { get; set; }

    public string UploadDisplay => Formatters.FormatBytes(UploadBytes);
    public string DownloadDisplay => Formatters.FormatBytes(DownloadBytes);
    public string TotalDisplay => Formatters.FormatBytes(TotalBytes);
    public string ShareDisplay => $"{SharePercent:0.0}%";
}

public sealed class LiveConnectionRow
{
    public string Id { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string Port { get; set; } = string.Empty;
    public string Network { get; set; } = string.Empty;
    public TrafficCategory Category { get; set; }
    public string ProxyNode { get; set; } = string.Empty;
    public string RuleDisplay { get; set; } = string.Empty;
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long UploadSpeed { get; set; }
    public long DownloadSpeed { get; set; }
    public string StartTime { get; set; } = string.Empty;

    public string HostWithPort => string.IsNullOrEmpty(Port) ? Host : $"{Host}:{Port}";
    public string CategoryDisplay => Category switch
    {
        TrafficCategory.Proxy => "机场代理",
        TrafficCategory.Direct => "直连",
        _ => "拦截"
    };
    public string UploadDisplay => Formatters.FormatBytes(UploadBytes);
    public string DownloadDisplay => Formatters.FormatBytes(DownloadBytes);
    public string UploadSpeedDisplay => Formatters.FormatSpeed(UploadSpeed);
    public string DownloadSpeedDisplay => Formatters.FormatSpeed(DownloadSpeed);
}

public sealed class TrendBucketPoint
{
    public string Label { get; set; } = string.Empty;
    public string BucketKey { get; set; } = string.Empty;
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long TotalBytes => UploadBytes + DownloadBytes;
}

public sealed class TrafficAlertRecord
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string TopHost { get; set; } = string.Empty;
    public int WindowMinutes { get; set; }
    public long UploadBytes { get; set; }
    public long TotalBytes { get; set; }
    public string Message { get; set; } = string.Empty;
    public bool IsRead { get; set; }

    public string TimeDisplay => Timestamp.ToString("MM-dd HH:mm:ss");
    public string UploadDisplay => Formatters.FormatBytes(UploadBytes);
    public string TotalDisplay => Formatters.FormatBytes(TotalBytes);
}

public sealed class AppSettings
{
    public bool AlertEnabled { get; set; } = true;
    public int AlertWindowMinutes { get; set; } = 5;
    public double AlertUploadThresholdMB { get; set; } = 50;
    public double AlertTotalThresholdMB { get; set; } = 200;
    public int AlertCooldownMinutes { get; set; } = 10;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public string ManualControllerUrl { get; set; } = string.Empty;
    public string ManualSecret { get; set; } = string.Empty;
    public int PollIntervalMs { get; set; } = 1000;

    public AppSettings Clone() => new()
    {
        AlertEnabled = AlertEnabled,
        AlertWindowMinutes = AlertWindowMinutes,
        AlertUploadThresholdMB = AlertUploadThresholdMB,
        AlertTotalThresholdMB = AlertTotalThresholdMB,
        AlertCooldownMinutes = AlertCooldownMinutes,
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        StartWithWindows = StartWithWindows,
        ManualControllerUrl = ManualControllerUrl,
        ManualSecret = ManualSecret,
        PollIntervalMs = PollIntervalMs
    };
}

public sealed class CollectorSnapshot
{
    public MonitorState State { get; set; } = MonitorState.WaitingForClash;
    public ClashEndpointInfo? Endpoint { get; set; }
    public long ProxyUploadSpeed { get; set; }
    public long ProxyDownloadSpeed { get; set; }
    public long DirectUploadSpeed { get; set; }
    public long DirectDownloadSpeed { get; set; }
    public int ActiveProxyConnections { get; set; }
    public int ActiveDirectConnections { get; set; }
    public int ActiveTotalConnections { get; set; }
    public long CoreUploadTotal { get; set; }
    public long CoreDownloadTotal { get; set; }
    public string StatusMessage { get; set; } = "等待 Clash 启动...";
    public List<LiveConnectionRow> LiveConnections { get; set; } = [];
    public DateTime CapturedAt { get; set; } = DateTime.Now;
}

public static class Formatters
{
    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unitIndex = 0;
        while (value >= 1024.0 && unitIndex < units.Length - 1)
        {
            value /= 1024.0;
            unitIndex++;
        }
        return unitIndex switch
        {
            0 => $"{value:0} B",
            1 => value >= 100 ? $"{value:0} KB" : $"{value:0.0} KB",
            _ => value >= 100 ? $"{value:0.0} {units[unitIndex]}" : $"{value:0.00} {units[unitIndex]}"
        };
    }

    public static string FormatSpeed(long bytesPerSecond) =>
        bytesPerSecond <= 0 ? "0 B/s" : $"{FormatBytes(bytesPerSecond)}/s";
}
