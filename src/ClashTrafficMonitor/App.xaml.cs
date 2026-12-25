using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using ClashTrafficMonitor.Models;
using ClashTrafficMonitor.Services;
using ClashTrafficMonitor.ViewModels;
using ClashTrafficMonitor.Views;

namespace ClashTrafficMonitor;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\ClashTrafficMonitor_SingleInstance_Mutex";
    private const string WakeEventName = @"Local\ClashTrafficMonitor_Wake_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeEvent;
    private CancellationTokenSource? _wakeCts;
    private TrafficDatabase? _database;
    private TrafficCollectorService? _collector;
    private TrayService? _tray;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private bool _isExiting;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);
    private const int ATTACH_PARENT_PROCESS = -1;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            await RunSelfTestAndExitAsync();
            return;
        }

        bool startMinimized = e.Args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "-m", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(WakeEventName);
                evt.Set();
            }
            catch
            {
                // Ignore if primary instance isn't ready yet
            }
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            LogCrash("DispatcherUnhandledException", args.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrash("AppDomainUnhandledException", ex);
        };

        var settings = SettingsService.Load();
        _database = new TrafficDatabase();
        _tray = new TrayService();
        _collector = new TrafficCollectorService(_database, () => _viewModel?.CurrentSettings ?? settings);
        _viewModel = new MainViewModel(_database, _collector, _tray, settings);
        _mainWindow = new MainWindow(_viewModel);

        _tray.OpenRequested += ShowMainWindow;
        _tray.RefreshSubscriptionsRequested += () => Dispatcher.Invoke(() => _viewModel.RefreshSubscriptions());
        _tray.ToggleAlertsRequested += () => Dispatcher.Invoke(() => _viewModel.ToggleAlertsEnabled());
        _tray.ExitRequested += ExitApplication;

        StartWakeListener();
        _collector.Start();

        if (startMinimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Hide();
        }
        else
        {
            _mainWindow.Show();
            _mainWindow.Activate();
        }
    }

    private void StartWakeListener()
    {
        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        _wakeCts = new CancellationTokenSource();
        var token = _wakeCts.Token;

        Task.Run(() =>
        {
            var handles = new WaitHandle[] { _wakeEvent, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    Dispatcher.BeginInvoke(ShowMainWindow);
                }
                else
                {
                    break;
                }
            }
        }, token);
    }

    private void ShowMainWindow()
    {
        if (_isExiting || _mainWindow is null) return;
        if (!_mainWindow.IsVisible)
            _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    public void ExitApplication()
    {
        if (_isExiting) return;
        _isExiting = true;

        try
        {
            _wakeCts?.Cancel();
            _viewModel?.SaveSettingsQuietly();
            _collector?.Stop();
            _collector?.Dispose();
            _tray?.Dispose();
            _database?.Dispose();
            _wakeEvent?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch
        {
            // Clean shutdown
        }
        finally
        {
            _mainWindow?.ForceClose();
            Shutdown(0);
        }
    }

    private static void LogCrash(string kind, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClashTrafficMonitor");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:O}] {kind}: {ex}\r\n");
        }
        catch
        {
            // Ignore logging error
        }
    }

    private async Task RunSelfTestAndExitAsync()
    {
        AttachConsole(ATTACH_PARENT_PROCESS);
        var sb = new StringBuilder();
        sb.AppendLine("=== ClashTrafficMonitor Self-Test ===");
        sb.AppendLine($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"ClashRunning: {ClashDiscoveryService.IsClashRunning()}");

        var settings = SettingsService.Load();
        var candidates = ClashDiscoveryService.DiscoverCandidates(settings);
        sb.AppendLine($"Candidates: {candidates.Count}");

        bool connected = false;
        foreach (var c in candidates)
        {
            sb.AppendLine($"  - [{c.Kind}] {c.DisplayEndpoint} ({c.SourceDescription})");
            if (connected) continue;
            try
            {
                using var client = new MihomoApiClient(c);
                var resp = await client.GetConnectionsAsync();
                if (resp is not null)
                {
                    connected = true;
                    var conns = resp.Connections ?? [];
                    int proxyCnt = conns.Count(x => TrafficClassifier.Classify(x.Chains) == TrafficCategory.Proxy);
                    int directCnt = conns.Count(x => TrafficClassifier.Classify(x.Chains) == TrafficCategory.Direct);
                    int rejectCnt = conns.Count(x => TrafficClassifier.Classify(x.Chains) == TrafficCategory.Reject);

                    sb.AppendLine($"CONNECTED OK => {c.SourceDescription} ({c.DisplayEndpoint})");
                    sb.AppendLine($"  Core Totals: Upload={Formatters.FormatBytes(resp.UploadTotal)}, Download={Formatters.FormatBytes(resp.DownloadTotal)}");
                    sb.AppendLine($"  Active Connections: Total={conns.Count} (Proxy={proxyCnt}, Direct={directCnt}, Reject={rejectCnt})");

                    foreach (var sample in conns.Where(x => TrafficClassifier.Classify(x.Chains) == TrafficCategory.Proxy)
                                                .OrderByDescending(x => x.Upload + x.Download)
                                                .Take(5))
                    {
                        var proc = sample.Metadata?.ResolveProcessName() ?? "?";
                        var host = sample.Metadata?.ResolveHost() ?? "?";
                        var node = sample.Chains?.FirstOrDefault() ?? "?";
                        sb.AppendLine($"    [PROXY] {proc} -> {host} ({node}) Up={Formatters.FormatBytes(sample.Upload)} Dn={Formatters.FormatBytes(sample.Download)}");
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"    (connect failed: {ex.GetType().Name})");
            }
        }

        var subs = ClashDiscoveryService.ReadSubscriptions();
        sb.AppendLine($"Subscriptions parsed: {subs.Count}");
        foreach (var s in subs)
        {
            sb.AppendLine($"  - {(s.IsCurrent ? "[CURRENT] " : "")}{s.Name}: Used={Formatters.FormatBytes(s.UsedBytes)} / Total={Formatters.FormatBytes(s.TotalBytes)} ({s.UsagePercent:0.0}%), Expire={s.ExpireDisplay}");
        }

        // Verify SQLite read/write with temp DB
        var tempDb = Path.Combine(Path.GetTempPath(), $"ctm_selftest_{Guid.NewGuid():N}.db");
        try
        {
            using var db = new TrafficDatabase(tempDb);
            db.UpsertDeltas([new TrafficDeltaRecord
            {
                HourBucket = DateTime.Now.ToString("yyyy-MM-dd HH"),
                Category = TrafficCategory.Proxy,
                ProcessName = "selftest.exe",
                Host = "example.com",
                ProxyNode = "TestNode",
                RuleName = "Match",
                UploadBytes = 1024,
                DownloadBytes = 2048
            }]);
            var sum = db.GetSummary(DateTime.Today, DateTime.Today.AddDays(1));
            sb.AppendLine($"SQLite Check: OK (ProxyUp={sum.ProxyUploadBytes}, ProxyDn={sum.ProxyDownloadBytes})");
        }
        finally
        {
            try { if (File.Exists(tempDb)) File.Delete(tempDb); } catch { }
            try { if (File.Exists(tempDb + "-wal")) File.Delete(tempDb + "-wal"); } catch { }
            try { if (File.Exists(tempDb + "-shm")) File.Delete(tempDb + "-shm"); } catch { }
        }

        var output = sb.ToString();
        try
        {
            var outPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClashTrafficMonitor",
                "selftest.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            File.WriteAllText(outPath, output, Encoding.UTF8);
        }
        catch { }

        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine(output);
        Shutdown(connected ? 0 : 2);
    }
}
