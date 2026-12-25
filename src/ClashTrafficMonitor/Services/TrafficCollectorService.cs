using ClashTrafficMonitor.Models;

namespace ClashTrafficMonitor.Services;

public sealed class ConnectionDeltaTracker
{
    private readonly Dictionary<string, (long Upload, long Download)> _tracked = new(StringComparer.Ordinal);
    private bool _isFirstSnapshot = true;

    public bool IsFirstSnapshot => _isFirstSnapshot;

    public void Reset()
    {
        _tracked.Clear();
        _isFirstSnapshot = true;
    }

    /// <summary>
    /// Computes exact per-connection upload/download deltas since the previous snapshot.
    /// The very first snapshot after connecting only seeds state and emits zero deltas so
    /// restarting the monitor never double-counts pre-existing connections.
    /// </summary>
    public List<(MihomoConnection Connection, TrafficCategory Category, long DeltaUp, long DeltaDown)> ProcessSnapshot(
        IReadOnlyList<MihomoConnection> connections)
    {
        var results = new List<(MihomoConnection, TrafficCategory, long, long)>(connections.Count);
        var aliveIds = new HashSet<string>(connections.Count, StringComparer.Ordinal);

        if (_isFirstSnapshot)
        {
            foreach (var conn in connections)
            {
                if (string.IsNullOrEmpty(conn.Id)) continue;
                aliveIds.Add(conn.Id);
                _tracked[conn.Id] = (Math.Max(0, conn.Upload), Math.Max(0, conn.Download));
                results.Add((conn, TrafficClassifier.Classify(conn.Chains), 0, 0));
            }
            _isFirstSnapshot = false;
            return results;
        }

        foreach (var conn in connections)
        {
            if (string.IsNullOrEmpty(conn.Id)) continue;
            aliveIds.Add(conn.Id);

            long curUp = Math.Max(0, conn.Upload);
            long curDn = Math.Max(0, conn.Download);
            long dUp;
            long dDn;

            if (_tracked.TryGetValue(conn.Id, out var prev))
            {
                dUp = curUp >= prev.Upload ? curUp - prev.Upload : curUp;
                dDn = curDn >= prev.Download ? curDn - prev.Download : curDn;
            }
            else
            {
                dUp = curUp;
                dDn = curDn;
            }

            _tracked[conn.Id] = (curUp, curDn);
            results.Add((conn, TrafficClassifier.Classify(conn.Chains), dUp, dDn));
        }

        // Remove closed connections so memory stays bounded
        if (_tracked.Count > aliveIds.Count)
        {
            var dead = _tracked.Keys.Where(id => !aliveIds.Contains(id)).ToList();
            foreach (var id in dead) _tracked.Remove(id);
        }

        return results;
    }
}

public sealed class SpikeDetector
{
    private readonly record struct Sample(DateTime Timestamp, string ProcessName, string Host, long UpBytes, long DownBytes);

    private readonly Queue<Sample> _samples = new();
    private readonly Dictionary<string, DateTime> _lastAlertByProcess = new(StringComparer.OrdinalIgnoreCase);

    public void Reset()
    {
        _samples.Clear();
        _lastAlertByProcess.Clear();
    }

    public List<TrafficAlertRecord> Evaluate(
        DateTime now,
        IEnumerable<(string ProcessName, string Host, TrafficCategory Category, long DeltaUp, long DeltaDown)> deltas,
        AppSettings settings)
    {
        var alerts = new List<TrafficAlertRecord>();
        int windowMinutes = Math.Max(1, settings.AlertWindowMinutes);
        int cooldownMinutes = Math.Max(1, settings.AlertCooldownMinutes);
        long uploadThreshold = (long)(Math.Max(0, settings.AlertUploadThresholdMB) * 1024 * 1024);
        long totalThreshold = (long)(Math.Max(0, settings.AlertTotalThresholdMB) * 1024 * 1024);

        var cutoff = now.AddMinutes(-windowMinutes);
        while (_samples.Count > 0 && _samples.Peek().Timestamp < cutoff)
            _samples.Dequeue();

        foreach (var d in deltas)
        {
            // Only alert on airport PROXY traffic (ignore DIRECT/REJECT)
            if (d.Category != TrafficCategory.Proxy) continue;
            if (d.DeltaUp <= 0 && d.DeltaDown <= 0) continue;
            _samples.Enqueue(new Sample(now, d.ProcessName, d.Host, d.DeltaUp, d.DeltaDown));
        }

        if (!settings.AlertEnabled || (uploadThreshold <= 0 && totalThreshold <= 0))
            return alerts;

        var byProcess = new Dictionary<string, (long Up, long Dn, Dictionary<string, long> Hosts)>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _samples)
        {
            if (!byProcess.TryGetValue(s.ProcessName, out var agg))
            {
                agg = (0, 0, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));
            }
            agg.Up += s.UpBytes;
            agg.Dn += s.DownBytes;
            agg.Hosts[s.Host] = agg.Hosts.GetValueOrDefault(s.Host) + s.UpBytes + s.DownBytes;
            byProcess[s.ProcessName] = agg;
        }

        foreach (var (proc, agg) in byProcess)
        {
            long total = agg.Up + agg.Dn;
            bool uploadHit = uploadThreshold > 0 && agg.Up >= uploadThreshold;
            bool totalHit = totalThreshold > 0 && total >= totalThreshold;
            if (!uploadHit && !totalHit) continue;

            if (_lastAlertByProcess.TryGetValue(proc, out var lastTs) &&
                (now - lastTs).TotalMinutes < cooldownMinutes)
            {
                continue;
            }

            _lastAlertByProcess[proc] = now;
            var topHost = agg.Hosts.OrderByDescending(h => h.Value).Select(h => h.Key).FirstOrDefault() ?? "";
            var reason = uploadHit
                ? $"上传 {Formatters.FormatBytes(agg.Up)}（阈值 {settings.AlertUploadThresholdMB:0.#} MB）"
                : $"总流量 {Formatters.FormatBytes(total)}（阈值 {settings.AlertTotalThresholdMB:0.#} MB）";

            alerts.Add(new TrafficAlertRecord
            {
                Timestamp = now,
                ProcessName = proc,
                TopHost = topHost,
                WindowMinutes = windowMinutes,
                UploadBytes = agg.Up,
                TotalBytes = total,
                Message = $"{proc} 在 {windowMinutes} 分钟内机场代理{reason}，主要目标：{topHost}",
                IsRead = false
            });
        }

        return alerts;
    }
}

public sealed class TrafficCollectorService : IDisposable
{
    private readonly TrafficDatabase _database;
    private readonly Func<AppSettings> _settingsProvider;
    private readonly ConnectionDeltaTracker _deltaTracker = new();
    private readonly SpikeDetector _spikeDetector = new();

    private readonly Dictionary<string, TrafficDeltaRecord> _pendingBuffer = new(StringComparer.Ordinal);
    private readonly object _bufferLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private MihomoApiClient? _client;
    private DateTime _lastFlush = DateTime.UtcNow;
    private DateTime _lastSampleTime = DateTime.MinValue;
    private int _consecutiveFailures;

    public MonitorState CurrentState { get; private set; } = MonitorState.WaitingForClash;
    public ClashEndpointInfo? CurrentEndpoint { get; private set; }

    public event Action<CollectorSnapshot>? SnapshotUpdated;
    public event Action<TrafficAlertRecord>? AlertTriggered;

    public TrafficCollectorService(TrafficDatabase database, Func<AppSettings> settingsProvider)
    {
        _database = database;
        _settingsProvider = settingsProvider;
    }

    public void Start()
    {
        if (_loopTask is not null) return;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
            _loopTask?.Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Ignore cancellation/wait exceptions
        }
        finally
        {
            FlushPendingBuffer();
            _client?.Dispose();
            _client = null;
            _cts?.Dispose();
            _cts = null;
            _loopTask = null;
        }
    }

    public void RequestReconnect()
    {
        _consecutiveFailures = 99;
    }

    public async Task<bool> CloseConnectionAsync(string connectionId)
    {
        var client = _client;
        if (client is null) return false;
        return await client.CloseConnectionAsync(connectionId).ConfigureAwait(false);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var settings = _settingsProvider();

            if (_client is null)
            {
                CurrentState = MonitorState.WaitingForClash;
                var connected = await TryConnectAsync(settings, ct).ConfigureAwait(false);
                if (!connected)
                {
                    SnapshotUpdated?.Invoke(new CollectorSnapshot
                    {
                        State = MonitorState.WaitingForClash,
                        StatusMessage = ClashDiscoveryService.IsClashRunning()
                            ? "检测到 Clash 进程，等待控制接口就绪..."
                            : "等待 Clash 启动（低功耗待机中）",
                        CapturedAt = DateTime.Now
                    });
                    await SafeDelay(3000, ct).ConfigureAwait(false);
                    continue;
                }
            }

            try
            {
                var response = await _client!.GetConnectionsAsync(ct).ConfigureAwait(false);
                if (response is null)
                {
                    _consecutiveFailures++;
                    if (_consecutiveFailures >= 3)
                    {
                        HandleDisconnect();
                        continue;
                    }
                    await SafeDelay(settings.PollIntervalMs, ct).ConfigureAwait(false);
                    continue;
                }

                _consecutiveFailures = 0;
                CurrentState = MonitorState.Connected;
                ProcessResponse(response, settings);

                if ((DateTime.UtcNow - _lastFlush).TotalSeconds >= 5)
                    FlushPendingBuffer();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                _consecutiveFailures++;
                if (_consecutiveFailures >= 3)
                {
                    HandleDisconnect();
                    continue;
                }
                CurrentState = MonitorState.Reconnecting;
            }

            await SafeDelay(Math.Clamp(settings.PollIntervalMs, 500, 5000), ct).ConfigureAwait(false);
        }
    }

    private async Task<bool> TryConnectAsync(AppSettings settings, CancellationToken ct)
    {
        var candidates = ClashDiscoveryService.DiscoverCandidates(settings);
        foreach (var candidate in candidates)
        {
            if (ct.IsCancellationRequested) return false;
            MihomoApiClient? trial = null;
            try
            {
                trial = new MihomoApiClient(candidate);
                var resp = await trial.GetConnectionsAsync(ct).ConfigureAwait(false);
                if (resp is not null)
                {
                    _client = trial;
                    CurrentEndpoint = candidate;
                    CurrentState = MonitorState.Connected;
                    _consecutiveFailures = 0;
                    _deltaTracker.Reset();
                    _spikeDetector.Reset();
                    _lastSampleTime = DateTime.MinValue;
                    _lastFlush = DateTime.UtcNow;

                    // Seed initial snapshot silently without double counting
                    ProcessResponse(resp, settings);
                    return true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                trial?.Dispose();
                return false;
            }
            catch
            {
                // Try next candidate
            }
            trial?.Dispose();
        }
        return false;
    }

    private void HandleDisconnect()
    {
        FlushPendingBuffer();
        _client?.Dispose();
        _client = null;
        CurrentEndpoint = null;
        _deltaTracker.Reset();
        _spikeDetector.Reset();
        _lastSampleTime = DateTime.MinValue;
        _consecutiveFailures = 0;
        CurrentState = MonitorState.WaitingForClash;
    }

    private void ProcessResponse(MihomoConnectionsResponse response, AppSettings settings)
    {
        var now = DateTime.Now;
        var hourBucket = now.ToString("yyyy-MM-dd HH");
        var elapsedSec = _lastSampleTime == DateTime.MinValue
            ? 1.0
            : Math.Max(0.25, (now - _lastSampleTime).TotalSeconds);
        _lastSampleTime = now;

        var connections = response.Connections ?? [];
        var deltas = _deltaTracker.ProcessSnapshot(connections);

        long proxyUpDelta = 0, proxyDnDelta = 0;
        long directUpDelta = 0, directDnDelta = 0;
        int proxyConns = 0, directConns = 0;

        var liveRows = new List<LiveConnectionRow>(deltas.Count);
        var spikeInputs = new List<(string ProcessName, string Host, TrafficCategory Category, long DeltaUp, long DeltaDown)>();

        lock (_bufferLock)
        {
            foreach (var (conn, cat, dUp, dDn) in deltas)
            {
                var meta = conn.Metadata;
                var procName = meta?.ResolveProcessName() ?? "未知进程";
                var procPath = meta?.ProcessPath?.Trim() ?? string.Empty;
                var host = meta?.ResolveHost() ?? "未知目标";
                var port = meta?.DestinationPort?.Trim() ?? string.Empty;
                var net = (meta?.Network ?? string.Empty).ToUpperInvariant();
                var proxyNode = conn.Chains is { Count: > 0 } ? conn.Chains[0] ?? string.Empty : string.Empty;
                var proxyGroup = conn.Chains is { Count: > 1 } ? conn.Chains[^1] ?? string.Empty : string.Empty;
                var ruleName = conn.Rule?.Trim() ?? string.Empty;
                var ruleDisplay = string.IsNullOrWhiteSpace(conn.RulePayload)
                    ? ruleName
                    : $"{ruleName}({conn.RulePayload})";

                if (cat == TrafficCategory.Proxy)
                {
                    proxyConns++;
                    proxyUpDelta += dUp;
                    proxyDnDelta += dDn;
                }
                else if (cat == TrafficCategory.Direct)
                {
                    directConns++;
                    directUpDelta += dUp;
                    directDnDelta += dDn;
                }

                if (dUp > 0 || dDn > 0)
                {
                    var key = $"{hourBucket}|{(int)cat}|{procName}|{host}|{proxyNode}|{ruleName}";
                    if (_pendingBuffer.TryGetValue(key, out var existing))
                    {
                        existing.UploadBytes += dUp;
                        existing.DownloadBytes += dDn;
                        if (string.IsNullOrEmpty(existing.ProcessPath) && !string.IsNullOrEmpty(procPath))
                            existing.ProcessPath = procPath;
                    }
                    else
                    {
                        _pendingBuffer[key] = new TrafficDeltaRecord
                        {
                            HourBucket = hourBucket,
                            Category = cat,
                            ProcessName = procName,
                            ProcessPath = procPath,
                            Host = host,
                            ProxyNode = proxyNode,
                            ProxyGroup = proxyGroup,
                            RuleName = ruleName,
                            UploadBytes = dUp,
                            DownloadBytes = dDn
                        };
                    }

                    if (cat == TrafficCategory.Proxy)
                        spikeInputs.Add((procName, host, cat, dUp, dDn));
                }

                liveRows.Add(new LiveConnectionRow
                {
                    Id = conn.Id,
                    ProcessName = procName,
                    Host = host,
                    Port = port,
                    Network = net,
                    Category = cat,
                    ProxyNode = proxyNode,
                    RuleDisplay = ruleDisplay,
                    UploadBytes = Math.Max(0, conn.Upload),
                    DownloadBytes = Math.Max(0, conn.Download),
                    UploadSpeed = (long)(dUp / elapsedSec),
                    DownloadSpeed = (long)(dDn / elapsedSec),
                    StartTime = FormatStartTime(conn.Start)
                });
            }
        }

        if (spikeInputs.Count > 0)
        {
            var triggered = _spikeDetector.Evaluate(now, spikeInputs, settings);
            foreach (var alert in triggered)
            {
                _database.InsertAlert(alert);
                AlertTriggered?.Invoke(alert);
            }
        }

        liveRows.Sort((a, b) =>
        {
            int speedCmp = (b.UploadSpeed + b.DownloadSpeed).CompareTo(a.UploadSpeed + a.DownloadSpeed);
            if (speedCmp != 0) return speedCmp;
            return (b.UploadBytes + b.DownloadBytes).CompareTo(a.UploadBytes + a.DownloadBytes);
        });

        SnapshotUpdated?.Invoke(new CollectorSnapshot
        {
            State = MonitorState.Connected,
            Endpoint = CurrentEndpoint,
            ProxyUploadSpeed = (long)(proxyUpDelta / elapsedSec),
            ProxyDownloadSpeed = (long)(proxyDnDelta / elapsedSec),
            DirectUploadSpeed = (long)(directUpDelta / elapsedSec),
            DirectDownloadSpeed = (long)(directDnDelta / elapsedSec),
            ActiveProxyConnections = proxyConns,
            ActiveDirectConnections = directConns,
            ActiveTotalConnections = liveRows.Count,
            CoreUploadTotal = response.UploadTotal,
            CoreDownloadTotal = response.DownloadTotal,
            StatusMessage = $"监控中 · {CurrentEndpoint?.SourceDescription ?? "已连接"}",
            LiveConnections = liveRows,
            CapturedAt = now
        });
    }

    public void FlushPendingBuffer()
    {
        List<TrafficDeltaRecord> snapshot;
        lock (_bufferLock)
        {
            if (_pendingBuffer.Count == 0) return;
            snapshot = _pendingBuffer.Values.ToList();
            _pendingBuffer.Clear();
        }

        try
        {
            _database.UpsertDeltas(snapshot);
            _lastFlush = DateTime.UtcNow;
        }
        catch
        {
            // Keep silent on transient lock; next poll will continue
        }
    }

    private static string FormatStartTime(string? isoStart)
    {
        if (string.IsNullOrWhiteSpace(isoStart)) return string.Empty;
        return DateTimeOffset.TryParse(isoStart, out var dto)
            ? dto.ToLocalTime().ToString("HH:mm:ss")
            : isoStart;
    }

    private static async Task SafeDelay(int ms, CancellationToken ct)
    {
        try
        {
            await Task.Delay(ms, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Exit promptly
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
