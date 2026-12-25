using ClashTrafficMonitor.Models;
using ClashTrafficMonitor.Services;
using Xunit;

namespace ClashTrafficMonitor.Tests;

public sealed class CoreLogicTests
{
    [Theory]
    [InlineData(new[] { "★ 日本¹", "SampleProxyA" }, TrafficCategory.Proxy)]
    [InlineData(new[] { "DIRECT" }, TrafficCategory.Direct)]
    [InlineData(new[] { "direct" }, TrafficCategory.Direct)]
    [InlineData(new[] { "DIRECT", "SampleProxyA" }, TrafficCategory.Direct)]
    [InlineData(new[] { "REJECT" }, TrafficCategory.Reject)]
    [InlineData(new[] { "REJECT-DROP" }, TrafficCategory.Reject)]
    [InlineData(new[] { "COMPATIBLE" }, TrafficCategory.Direct)]
    public void TrafficClassifier_ClassifiesChainsCorrectly(string[] chains, TrafficCategory expected)
    {
        var actual = TrafficClassifier.Classify(chains);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TrafficClassifier_EmptyOrNull_IsDirect()
    {
        Assert.Equal(TrafficCategory.Direct, TrafficClassifier.Classify(null));
        Assert.Equal(TrafficCategory.Direct, TrafficClassifier.Classify([]));
    }

    [Fact]
    public void ConnectionDeltaTracker_SeedsFirstSnapshotWithoutDoubleCounting()
    {
        var tracker = new ConnectionDeltaTracker();

        // First snapshot already has 10 MB uploaded - should emit 0 delta
        var first = tracker.ProcessSnapshot([
            new MihomoConnection
            {
                Id = "c1",
                Upload = 10_000_000,
                Download = 5_000_000,
                Chains = ["JP1", "SampleProxyA"]
            }
        ]);

        Assert.Single(first);
        Assert.Equal(0, first[0].DeltaUp);
        Assert.Equal(0, first[0].DeltaDown);

        // Second snapshot: c1 grows, c2 is brand new
        var second = tracker.ProcessSnapshot([
            new MihomoConnection { Id = "c1", Upload = 10_500_000, Download = 5_200_000, Chains = ["JP1", "SampleProxyA"] },
            new MihomoConnection { Id = "c2", Upload = 1_000, Download = 2_000, Chains = ["DIRECT"] }
        ]);

        var c1 = second.Single(x => x.Connection.Id == "c1");
        Assert.Equal(500_000, c1.DeltaUp);
        Assert.Equal(200_000, c1.DeltaDown);
        Assert.Equal(TrafficCategory.Proxy, c1.Category);

        var c2 = second.Single(x => x.Connection.Id == "c2");
        Assert.Equal(1_000, c2.DeltaUp);
        Assert.Equal(2_000, c2.DeltaDown);
        Assert.Equal(TrafficCategory.Direct, c2.Category);

        // Third snapshot: c1 closed, counter reset on c2 handled safely
        var third = tracker.ProcessSnapshot([
            new MihomoConnection { Id = "c2", Upload = 500, Download = 600, Chains = ["DIRECT"] }
        ]);

        var c2Reset = third.Single(x => x.Connection.Id == "c2");
        Assert.Equal(500, c2Reset.DeltaUp);
        Assert.Equal(600, c2Reset.DeltaDown);
    }

    [Fact]
    public void SpikeDetector_TriggersOnlyForProxyAndRespectsCooldown()
    {
        var detector = new SpikeDetector();
        var settings = new AppSettings
        {
            AlertEnabled = true,
            AlertWindowMinutes = 5,
            AlertUploadThresholdMB = 50,
            AlertTotalThresholdMB = 200,
            AlertCooldownMinutes = 10
        };

        var t0 = new DateTime(2026, 12, 25, 16, 0, 0);

        // Huge DIRECT traffic must NOT trigger
        var directAlerts = detector.Evaluate(t0, [
            ("Weixin.exe", "120.0.0.1", TrafficCategory.Direct, 100L * 1024 * 1024, 0)
        ], settings);
        Assert.Empty(directAlerts);

        // Proxy traffic below threshold
        var below = detector.Evaluate(t0.AddSeconds(10), [
            ("language_server.exe", "daily-cloudcode-pa.googleapis.com", TrafficCategory.Proxy, 30L * 1024 * 1024, 1024)
        ], settings);
        Assert.Empty(below);

        // Crosses 50 MB upload threshold within 5-minute window
        var hit = detector.Evaluate(t0.AddMinutes(1), [
            ("language_server.exe", "play.googleapis.com", TrafficCategory.Proxy, 25L * 1024 * 1024, 1024)
        ], settings);
        Assert.Single(hit);
        Assert.Equal("language_server.exe", hit[0].ProcessName);
        Assert.Equal("daily-cloudcode-pa.googleapis.com", hit[0].TopHost);

        // Within cooldown window -> suppressed
        var suppressed = detector.Evaluate(t0.AddMinutes(3), [
            ("language_server.exe", "play.googleapis.com", TrafficCategory.Proxy, 10L * 1024 * 1024, 0)
        ], settings);
        Assert.Empty(suppressed);

        // After cooldown expires -> triggers again
        var afterCooldown = detector.Evaluate(t0.AddMinutes(12), [
            ("language_server.exe", "daily-cloudcode-pa.googleapis.com", TrafficCategory.Proxy, 60L * 1024 * 1024, 0)
        ], settings);
        Assert.Single(afterCooldown);
    }

    [Fact]
    public void ParseProfilesYaml_ExtractsCurrentAndChineseNamesAndIgnoresUrls()
    {
        const string sampleYaml = """
            current: R1ajZ2cYaaGm
            items:
            - uid: Merge
              type: merge
              name: null
              file: Merge.yaml
              updated: 1778737606
            - uid: R4uPMVw1FLqq
              type: remote
              name: 示例机场B
              file: R4uPMVw1FLqq.yaml
              url: https://secret.example.com/sub?token=MUST_NOT_APPEAR
              extra:
                upload: 100
                download: 200
                total: 1000
                expire: 0
              updated: 1798161915
            - uid: R1ajZ2cYaaGm
              type: remote
              name: SampleProxyA
              file: R1ajZ2cYaaGm.yaml
              url: https://another.example.com/api?token=SECRET
              selected:
              - name: SampleProxyA
                now: ★ 日本¹
              - name: GLOBAL
                now: ★ 日本⁴ | 住宅
              extra:
                upload: 23417045267
                download: 59577117866
                total: 107374182400
                expire: 1798517077
              updated: 1798161912
            """;

        var profiles = ClashDiscoveryService.ParseProfilesYaml(sampleYaml);
        Assert.Equal(2, profiles.Count);
        Assert.True(profiles[0].IsCurrent);
        Assert.Equal("SampleProxyA", profiles[0].Name);
        Assert.Equal(23417045267, profiles[0].UploadBytes);
        Assert.Equal(59577117866, profiles[0].DownloadBytes);
        Assert.Equal(107374182400, profiles[0].TotalBytes);

        Assert.False(profiles[1].IsCurrent);
        Assert.Equal("示例机场B", profiles[1].Name);
        Assert.Equal(300, profiles[1].UsedBytes);
        Assert.Equal("长期有效", profiles[1].ExpireDisplay);
    }

    [Fact]
    public void RuleGeneratorService_GeneratesExpectedClashRules()
    {
        Assert.Equal("PROCESS-NAME,SampleApp.exe,DIRECT",
            RuleGeneratorService.GenerateProcessRule("SampleApp.exe"));
        Assert.Equal("DOMAIN,www.sample-app.ai,DIRECT",
            RuleGeneratorService.GenerateDomainRule("www.sample-app.ai"));
        Assert.Equal("DOMAIN-SUFFIX,sample-app.ai,DIRECT",
            RuleGeneratorService.GenerateDomainSuffixRule("www.sample-app.ai"));
        Assert.Equal("DOMAIN-SUFFIX,baidu.com.cn,DIRECT",
            RuleGeneratorService.GenerateDomainSuffixRule("map.sub.baidu.com.cn"));
        Assert.Equal("IP-CIDR,203.0.113.10/32,DIRECT,no-resolve",
            RuleGeneratorService.GenerateDomainSuffixRule("203.0.113.10"));

        var yaml = RuleGeneratorService.GenerateClashVergeMergeSnippet([
            "PROCESS-NAME,SampleApp.exe,DIRECT",
            "DOMAIN-SUFFIX,sample-app.ai,DIRECT",
            "DOMAIN-SUFFIX,sample-app.ai,DIRECT"
        ]);
        Assert.Contains("prepend-rules:", yaml);
        Assert.Contains("  - PROCESS-NAME,SampleApp.exe,DIRECT", yaml);
        Assert.Equal(1, yaml.Split("DOMAIN-SUFFIX,sample-app.ai,DIRECT").Length - 1);
    }

    [Fact]
    public void TrafficDatabase_UpsertsFiltersDrillsDownAndTracksAlerts()
    {
        using var db = new TrafficDatabase(":memory:");
        var now = DateTime.Today.AddHours(10);
        var hourKey = now.ToString("yyyy-MM-dd HH");

        db.UpsertDeltas([
            new TrafficDeltaRecord
            {
                HourBucket = hourKey,
                Category = TrafficCategory.Proxy,
                ProcessName = "language_server.exe",
                Host = "daily-cloudcode-pa.googleapis.com",
                ProxyNode = "JP1",
                RuleName = "DomainKeyword",
                UploadBytes = 1000,
                DownloadBytes = 200
            },
            new TrafficDeltaRecord
            {
                HourBucket = hourKey,
                Category = TrafficCategory.Proxy,
                ProcessName = "language_server.exe",
                Host = "play.googleapis.com",
                ProxyNode = "JP1",
                RuleName = "DomainKeyword",
                UploadBytes = 500,
                DownloadBytes = 50
            },
            new TrafficDeltaRecord
            {
                HourBucket = hourKey,
                Category = TrafficCategory.Direct,
                ProcessName = "Weixin.exe",
                Host = "120.233.22.121",
                ProxyNode = "DIRECT",
                RuleName = "GeoIP",
                UploadBytes = 300,
                DownloadBytes = 9000
            }
        ]);

        // Second upsert accumulates onto existing primary key row
        db.UpsertDeltas([
            new TrafficDeltaRecord
            {
                HourBucket = hourKey,
                Category = TrafficCategory.Proxy,
                ProcessName = "language_server.exe",
                Host = "daily-cloudcode-pa.googleapis.com",
                ProxyNode = "JP1",
                RuleName = "DomainKeyword",
                UploadBytes = 2000,
                DownloadBytes = 300
            }
        ]);

        var from = DateTime.Today;
        var to = DateTime.Today.AddHours(23);

        var summary = db.GetSummary(from, to);
        Assert.Equal(3500, summary.ProxyUploadBytes);
        Assert.Equal(550, summary.ProxyDownloadBytes);
        Assert.Equal(300, summary.DirectUploadBytes);
        Assert.Equal(9000, summary.DirectDownloadBytes);

        var proxyProcs = db.GetTopProcesses(from, to, TrafficCategory.Proxy);
        Assert.Single(proxyProcs);
        Assert.Equal("language_server.exe", proxyProcs[0].ProcessName);
        Assert.Equal(2, proxyProcs[0].HostCount);

        var drill = db.GetHostsForProcess(from, to, TrafficCategory.Proxy, "language_server.exe");
        Assert.Equal(2, drill.Count);
        Assert.Equal("daily-cloudcode-pa.googleapis.com", drill[0].Host);
        Assert.Equal(3000, drill[0].UploadBytes);

        var trend = db.GetTrend(from, to, TrafficCategory.Proxy, groupByDay: false);
        Assert.Equal(24, trend.Count);
        Assert.Equal(3500, trend[10].UploadBytes);

        db.InsertAlert(new TrafficAlertRecord
        {
            Timestamp = now,
            ProcessName = "language_server.exe",
            TopHost = "daily-cloudcode-pa.googleapis.com",
            WindowMinutes = 5,
            UploadBytes = 3500,
            TotalBytes = 4050,
            Message = "Test alert",
            IsRead = false
        });

        var alerts = db.GetRecentAlerts();
        Assert.Single(alerts);
        Assert.False(alerts[0].IsRead);
        db.MarkAllAlertsRead();
        Assert.True(db.GetRecentAlerts()[0].IsRead);
    }
}
