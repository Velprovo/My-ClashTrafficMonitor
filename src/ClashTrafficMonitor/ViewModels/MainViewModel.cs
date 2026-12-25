using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using ClashTrafficMonitor.Models;
using ClashTrafficMonitor.Services;

namespace ClashTrafficMonitor.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly TrafficDatabase _database;
    private readonly TrafficCollectorService _collector;
    private readonly TrayService _tray;
    private readonly DispatcherTimer _dbRefreshTimer;
    private readonly DispatcherTimer _toastTimer;
    private AppSettings _settings;

    public AppSettings CurrentSettings => _settings;

    // Navigation (0=Overview, 1=Processes, 2=Domains, 3=Live, 4=Alerts&Settings)
    private int _selectedTabIndex;
    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            if (SetProperty(ref _selectedTabIndex, value))
            {
                OnPropertyChanged(nameof(IsOverviewTab));
                OnPropertyChanged(nameof(IsProcessesTab));
                OnPropertyChanged(nameof(IsDomainsTab));
                OnPropertyChanged(nameof(IsLiveTab));
                OnPropertyChanged(nameof(IsSettingsTab));
                if (value == 4) MarkAlertsRead();
                RefreshAnalytics();
            }
        }
    }

    public bool IsOverviewTab { get => _selectedTabIndex == 0; set { if (value) SelectedTabIndex = 0; } }
    public bool IsProcessesTab { get => _selectedTabIndex == 1; set { if (value) SelectedTabIndex = 1; } }
    public bool IsDomainsTab { get => _selectedTabIndex == 2; set { if (value) SelectedTabIndex = 2; } }
    public bool IsLiveTab { get => _selectedTabIndex == 3; set { if (value) SelectedTabIndex = 3; } }
    public bool IsSettingsTab { get => _selectedTabIndex == 4; set { if (value) SelectedTabIndex = 4; } }

    // Time range & scope filters
    private TimeRangePreset _timeRange = TimeRangePreset.Today;
    public TimeRangePreset TimeRange
    {
        get => _timeRange;
        set
        {
            if (SetProperty(ref _timeRange, value))
            {
                OnPropertyChanged(nameof(IsToday));
                OnPropertyChanged(nameof(IsLast7Days));
                OnPropertyChanged(nameof(IsLast30Days));
                OnPropertyChanged(nameof(IsAllTime));
                RefreshAnalytics();
            }
        }
    }
    public bool IsToday { get => _timeRange == TimeRangePreset.Today; set { if (value) TimeRange = TimeRangePreset.Today; } }
    public bool IsLast7Days { get => _timeRange == TimeRangePreset.Last7Days; set { if (value) TimeRange = TimeRangePreset.Last7Days; } }
    public bool IsLast30Days { get => _timeRange == TimeRangePreset.Last30Days; set { if (value) TimeRange = TimeRangePreset.Last30Days; } }
    public bool IsAllTime { get => _timeRange == TimeRangePreset.All; set { if (value) TimeRange = TimeRangePreset.All; } }

    private TrafficScopeFilter _scopeFilter = TrafficScopeFilter.ProxyOnly;
    public TrafficScopeFilter ScopeFilter
    {
        get => _scopeFilter;
        set
        {
            if (SetProperty(ref _scopeFilter, value))
            {
                OnPropertyChanged(nameof(IsScopeProxy));
                OnPropertyChanged(nameof(IsScopeAll));
                OnPropertyChanged(nameof(IsScopeDirect));
                OnPropertyChanged(nameof(ScopeTitleLabel));
                RefreshAnalytics();
                ApplyLiveConnectionsFilter();
            }
        }
    }
    public bool IsScopeProxy { get => _scopeFilter == TrafficScopeFilter.ProxyOnly; set { if (value) ScopeFilter = TrafficScopeFilter.ProxyOnly; } }
    public bool IsScopeAll { get => _scopeFilter == TrafficScopeFilter.All; set { if (value) ScopeFilter = TrafficScopeFilter.All; } }
    public bool IsScopeDirect { get => _scopeFilter == TrafficScopeFilter.DirectOnly; set { if (value) ScopeFilter = TrafficScopeFilter.DirectOnly; } }
    public string ScopeTitleLabel => _scopeFilter switch
    {
        TrafficScopeFilter.ProxyOnly => "仅机场代理",
        TrafficScopeFilter.DirectOnly => "仅直连",
        _ => "全部流量"
    };

    // Connection status & live speeds
    private MonitorState _monitorState = MonitorState.WaitingForClash;
    public MonitorState MonitorState { get => _monitorState; set => SetProperty(ref _monitorState, value); }

    private string _statusBadgeText = "等待 Clash 启动";
    public string StatusBadgeText { get => _statusBadgeText; set => SetProperty(ref _statusBadgeText, value); }

    private static readonly System.Windows.Media.SolidColorBrush OnlineBrush = CreateFrozenBrush("#10B981");
    private static readonly System.Windows.Media.SolidColorBrush OfflineBrush = CreateFrozenBrush("#64748B");

    private System.Windows.Media.SolidColorBrush _statusBrush = OfflineBrush;
    public System.Windows.Media.SolidColorBrush StatusBrush { get => _statusBrush; set => SetProperty(ref _statusBrush, value); }

    private static System.Windows.Media.SolidColorBrush CreateFrozenBrush(string hex)
    {
        var b = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private string _endpointText = "尚未连接";
    public string EndpointText { get => _endpointText; set => SetProperty(ref _endpointText, value); }

    private string _proxyUpSpeedText = "0 B/s";
    public string ProxyUpSpeedText { get => _proxyUpSpeedText; set => SetProperty(ref _proxyUpSpeedText, value); }

    private string _proxyDownSpeedText = "0 B/s";
    public string ProxyDownSpeedText { get => _proxyDownSpeedText; set => SetProperty(ref _proxyDownSpeedText, value); }

    private string _activeConnSummary = "代理 0 / 直连 0";
    public string ActiveConnSummary { get => _activeConnSummary; set => SetProperty(ref _activeConnSummary, value); }

    // Summary KPIs
    private string _proxyTotalText = "0 B";
    public string ProxyTotalText { get => _proxyTotalText; set => SetProperty(ref _proxyTotalText, value); }

    private string _proxyBreakdownText = "↑ 0 B   ↓ 0 B";
    public string ProxyBreakdownText { get => _proxyBreakdownText; set => SetProperty(ref _proxyBreakdownText, value); }

    private string _directTotalText = "0 B";
    public string DirectTotalText { get => _directTotalText; set => SetProperty(ref _directTotalText, value); }

    private string _directBreakdownText = "↑ 0 B   ↓ 0 B";
    public string DirectBreakdownText { get => _directBreakdownText; set => SetProperty(ref _directBreakdownText, value); }

    private string _coreTotalHint = "内核累计: —";
    public string CoreTotalHint { get => _coreTotalHint; set => SetProperty(ref _coreTotalHint, value); }

    // Subscription KPI
    private SubscriptionProfile? _currentSubscription;
    public SubscriptionProfile? CurrentSubscription
    {
        get => _currentSubscription;
        set
        {
            if (SetProperty(ref _currentSubscription, value))
            {
                OnPropertyChanged(nameof(SubNameText));
                OnPropertyChanged(nameof(SubUsageText));
                OnPropertyChanged(nameof(SubPercent));
                OnPropertyChanged(nameof(SubMetaText));
            }
        }
    }
    public string SubNameText => _currentSubscription?.Name ?? "未检测到订阅";
    public string SubUsageText => _currentSubscription is null
        ? "—"
        : _currentSubscription.TotalBytes > 0
            ? $"{Formatters.FormatBytes(_currentSubscription.UsedBytes)} / {Formatters.FormatBytes(_currentSubscription.TotalBytes)}"
            : Formatters.FormatBytes(_currentSubscription.UsedBytes);
    public double SubPercent => _currentSubscription?.UsagePercent ?? 0;
    public string SubMetaText => _currentSubscription is null
        ? "自动读取 Clash Verge 订阅信息"
        : $"剩余 {Formatters.FormatBytes(_currentSubscription.RemainingBytes)} · 到期 {_currentSubscription.ExpireDisplay} · 同步 {_currentSubscription.UpdatedDisplay}";

    // Collections
    public ObservableCollection<ProcessUsageRow> TopProcesses6 { get; } = [];
    public ObservableCollection<HostUsageRow> TopHosts6 { get; } = [];
    public ObservableCollection<ProcessUsageRow> Processes { get; } = [];
    public ObservableCollection<HostUsageRow> SelectedProcessHosts { get; } = [];
    public ObservableCollection<HostUsageRow> Hosts { get; } = [];
    public ObservableCollection<NodeRuleUsageRow> NodeBreakdown { get; } = [];
    public ObservableCollection<NodeRuleUsageRow> RuleBreakdown { get; } = [];
    public ObservableCollection<LiveConnectionRow> LiveConnections { get; } = [];
    public ObservableCollection<TrafficAlertRecord> Alerts { get; } = [];
    public ObservableCollection<SubscriptionProfile> Subscriptions { get; } = [];
    public ObservableCollection<string> RuleBasket { get; } = [];

    private IReadOnlyList<TrendBucketPoint> _trendPoints = [];
    public IReadOnlyList<TrendBucketPoint> TrendPoints
    {
        get => _trendPoints;
        set => SetProperty(ref _trendPoints, value);
    }

    private ProcessUsageRow? _selectedProcess;
    public ProcessUsageRow? SelectedProcess
    {
        get => _selectedProcess;
        set
        {
            if (SetProperty(ref _selectedProcess, value))
            {
                LoadHostsForSelectedProcess();
                OnPropertyChanged(nameof(SelectedProcessTitle));
            }
        }
    }
    public string SelectedProcessTitle => _selectedProcess is null
        ? "点击左侧进程查看其真实访问域名明细"
        : $"{_selectedProcess.ProcessName} 访问的域名明细（共 {_selectedProcess.HostCount} 个）";

    private string _domainSearchText = string.Empty;
    public string DomainSearchText
    {
        get => _domainSearchText;
        set
        {
            if (SetProperty(ref _domainSearchText, value))
                RefreshDomainsOnly();
        }
    }

    private bool _pauseLiveRefresh;
    public bool PauseLiveRefresh
    {
        get => _pauseLiveRefresh;
        set => SetProperty(ref _pauseLiveRefresh, value);
    }

    private List<LiveConnectionRow> _latestRawLiveConnections = [];

    private int _unreadAlertCount;
    public int UnreadAlertCount
    {
        get => _unreadAlertCount;
        set
        {
            if (SetProperty(ref _unreadAlertCount, value))
                OnPropertyChanged(nameof(HasUnreadAlerts));
        }
    }
    public bool HasUnreadAlerts => _unreadAlertCount > 0;

    // Toast notification
    private string _toastText = string.Empty;
    public string ToastText { get => _toastText; set => SetProperty(ref _toastText, value); }
    private bool _isToastVisible;
    public bool IsToastVisible { get => _isToastVisible; set => SetProperty(ref _isToastVisible, value); }

    // Settings bindings
    public bool AlertEnabled
    {
        get => _settings.AlertEnabled;
        set { if (_settings.AlertEnabled != value) { _settings.AlertEnabled = value; OnPropertyChanged(); SaveSettingsQuietly(); UpdateTrayFromCurrentState(); } }
    }
    public int AlertWindowMinutes
    {
        get => _settings.AlertWindowMinutes;
        set { _settings.AlertWindowMinutes = Math.Clamp(value, 1, 120); OnPropertyChanged(); }
    }
    public double AlertUploadThresholdMB
    {
        get => _settings.AlertUploadThresholdMB;
        set { _settings.AlertUploadThresholdMB = Math.Max(0, value); OnPropertyChanged(); }
    }
    public double AlertTotalThresholdMB
    {
        get => _settings.AlertTotalThresholdMB;
        set { _settings.AlertTotalThresholdMB = Math.Max(0, value); OnPropertyChanged(); }
    }
    public int AlertCooldownMinutes
    {
        get => _settings.AlertCooldownMinutes;
        set { _settings.AlertCooldownMinutes = Math.Clamp(value, 1, 180); OnPropertyChanged(); }
    }
    public bool MinimizeToTrayOnClose
    {
        get => _settings.MinimizeToTrayOnClose;
        set { _settings.MinimizeToTrayOnClose = value; OnPropertyChanged(); SaveSettingsQuietly(); }
    }
    public bool StartWithWindows
    {
        get => _settings.StartWithWindows;
        set
        {
            if (SettingsService.SetStartWithWindows(value))
            {
                _settings.StartWithWindows = value;
                OnPropertyChanged();
                SaveSettingsQuietly();
                ShowToast(value ? "已开启开机静默自启（随 Clash 自动接入）" : "已关闭开机自启");
            }
            else
            {
                ShowToast("写入启动项失败，请检查系统权限");
            }
        }
    }
    public string ManualControllerUrl
    {
        get => _settings.ManualControllerUrl;
        set { _settings.ManualControllerUrl = value; OnPropertyChanged(); }
    }
    public string ManualSecret
    {
        get => _settings.ManualSecret;
        set { _settings.ManualSecret = value; OnPropertyChanged(); }
    }
    public string RuleBasketSummary => RuleBasket.Count == 0
        ? "导出清单为空"
        : $"已收集 {RuleBasket.Count} 条规则";

    // Commands
    public RelayCommand RefreshNowCommand { get; }
    public RelayCommand RefreshSubscriptionsCommand { get; }
    public RelayCommand CopyProcessDirectRuleCommand { get; }
    public RelayCommand CopyDomainDirectRuleCommand { get; }
    public RelayCommand CopyDomainSuffixRuleCommand { get; }
    public RelayCommand AddProcessToBasketCommand { get; }
    public RelayCommand AddDomainToBasketCommand { get; }
    public RelayCommand ExportBasketCommand { get; }
    public RelayCommand ClearBasketCommand { get; }
    public RelayCommand CloseConnectionCommand { get; }
    public RelayCommand SaveSettingsCommand { get; }
    public RelayCommand TestAlertCommand { get; }
    public RelayCommand ClearHistoryCommand { get; }
    public RelayCommand ReconnectCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }

    public MainViewModel(TrafficDatabase database, TrafficCollectorService collector, TrayService tray, AppSettings settings)
    {
        _database = database;
        _collector = collector;
        _tray = tray;
        _settings = settings;

        RefreshNowCommand = new RelayCommand(() => { _collector.FlushPendingBuffer(); RefreshAnalytics(); RefreshSubscriptions(); ShowToast("已刷新最新流量数据"); });
        RefreshSubscriptionsCommand = new RelayCommand(() => { RefreshSubscriptions(); ShowToast("已重新读取 Clash Verge 订阅信息"); });
        CopyProcessDirectRuleCommand = new RelayCommand(p => CopyProcessRule(p as string, addToBasket: false));
        CopyDomainDirectRuleCommand = new RelayCommand(p => CopyDomainRule(p as string, suffix: false, addToBasket: false));
        CopyDomainSuffixRuleCommand = new RelayCommand(p => CopyDomainRule(p as string, suffix: true, addToBasket: false));
        AddProcessToBasketCommand = new RelayCommand(p => CopyProcessRule(p as string, addToBasket: true));
        AddDomainToBasketCommand = new RelayCommand(p => CopyDomainRule(p as string, suffix: true, addToBasket: true));
        ExportBasketCommand = new RelayCommand(ExportRuleBasket);
        ClearBasketCommand = new RelayCommand(() => { RuleBasket.Clear(); OnPropertyChanged(nameof(RuleBasketSummary)); ShowToast("已清空规则导出清单"); });
        CloseConnectionCommand = new RelayCommand(async p => await CloseLiveConnectionAsync(p as LiveConnectionRow));
        SaveSettingsCommand = new RelayCommand(() => { SaveSettingsQuietly(); ShowToast("预警与连接设置已保存"); });
        TestAlertCommand = new RelayCommand(SendTestAlert);
        ClearHistoryCommand = new RelayCommand(ClearHistoryData);
        ReconnectCommand = new RelayCommand(() => { SaveSettingsQuietly(); _collector.RequestReconnect(); ShowToast("正在重新探测 Clash 控制接口..."); });
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);

        _collector.SnapshotUpdated += OnCollectorSnapshot;
        _collector.AlertTriggered += OnCollectorAlert;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); IsToastVisible = false; };

        _dbRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _dbRefreshTimer.Tick += (_, _) =>
        {
            if (System.Windows.Application.Current?.MainWindow?.IsVisible == true)
                RefreshAnalytics();
        };
        _dbRefreshTimer.Start();

        RefreshSubscriptions();
        RefreshAlerts();
        RefreshAnalytics();
    }

    private void OnCollectorSnapshot(CollectorSnapshot snap)
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            MonitorState = snap.State;
            if (snap.State == MonitorState.Connected)
            {
                StatusBadgeText = "正在监控 Clash";
                StatusBrush = OnlineBrush;
                EndpointText = snap.Endpoint?.DisplayEndpoint ?? "已连接";
                ProxyUpSpeedText = Formatters.FormatSpeed(snap.ProxyUploadSpeed);
                ProxyDownSpeedText = Formatters.FormatSpeed(snap.ProxyDownloadSpeed);
                ActiveConnSummary = $"代理 {snap.ActiveProxyConnections} / 直连 {snap.ActiveDirectConnections}";
                CoreTotalHint = $"内核累计: ↑ {Formatters.FormatBytes(snap.CoreUploadTotal)} · ↓ {Formatters.FormatBytes(snap.CoreDownloadTotal)}";

                var tip = $"Clash 流量监控\n↑ {ProxyUpSpeedText}  ↓ {ProxyDownSpeedText}";
                _tray.UpdateStatus(
                    UnreadAlertCount > 0 ? TrayStatusVisual.Alert : TrayStatusVisual.Monitoring,
                    tip,
                    $"状态: 监控中 (代理连接 {snap.ActiveProxyConnections})",
                    _settings.AlertEnabled);
            }
            else
            {
                StatusBadgeText = "等待 Clash 启动";
                StatusBrush = OfflineBrush;
                EndpointText = snap.StatusMessage;
                ProxyUpSpeedText = "0 B/s";
                ProxyDownSpeedText = "0 B/s";
                ActiveConnSummary = "待机中";
                _tray.UpdateStatus(
                    TrayStatusVisual.Waiting,
                    "Clash 流量监控 · 等待 Clash 启动",
                    "状态: 等待 Clash 启动",
                    _settings.AlertEnabled);
            }

            _latestRawLiveConnections = snap.LiveConnections;
            if (!PauseLiveRefresh && IsLiveTab)
                ApplyLiveConnectionsFilter();
        });
    }

    private void OnCollectorAlert(TrafficAlertRecord alert)
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            Alerts.Insert(0, alert);
            while (Alerts.Count > 100) Alerts.RemoveAt(Alerts.Count - 1);
            UnreadAlertCount = Alerts.Count(a => !a.IsRead);
            _tray.ShowAlertNotification("机场代理流量预警", alert.Message);
        });
    }

    public void RefreshSubscriptions()
    {
        var list = ClashDiscoveryService.ReadSubscriptions();
        Subscriptions.Clear();
        foreach (var item in list) Subscriptions.Add(item);
        CurrentSubscription = list.FirstOrDefault(x => x.IsCurrent) ?? list.FirstOrDefault();
    }

    public void ToggleAlertsEnabled()
    {
        AlertEnabled = !AlertEnabled;
        ShowToast(AlertEnabled ? "已启用异常流量预警" : "已暂停异常流量预警");
    }

    public void SaveSettingsQuietly() => SettingsService.Save(_settings);

    private void UpdateTrayFromCurrentState()
    {
        if (MonitorState == MonitorState.Connected)
        {
            _tray.UpdateStatus(
                UnreadAlertCount > 0 ? TrayStatusVisual.Alert : TrayStatusVisual.Monitoring,
                $"Clash 流量监控\n↑ {ProxyUpSpeedText}  ↓ {ProxyDownSpeedText}",
                $"状态: 监控中 ({ActiveConnSummary})",
                _settings.AlertEnabled);
        }
        else
        {
            _tray.UpdateStatus(
                TrayStatusVisual.Waiting,
                "Clash 流量监控 · 等待 Clash 启动",
                "状态: 等待 Clash 启动",
                _settings.AlertEnabled);
        }
    }

    public void RefreshAnalytics()
    {
        var (from, to, groupByDay) = GetDateRange();
        TrafficCategory? category = _scopeFilter switch
        {
            TrafficScopeFilter.ProxyOnly => TrafficCategory.Proxy,
            TrafficScopeFilter.DirectOnly => TrafficCategory.Direct,
            _ => null
        };

        var summary = _database.GetSummary(from, to);
        ProxyTotalText = Formatters.FormatBytes(summary.ProxyTotalBytes);
        ProxyBreakdownText = $"↑ {Formatters.FormatBytes(summary.ProxyUploadBytes)}   ↓ {Formatters.FormatBytes(summary.ProxyDownloadBytes)}";
        DirectTotalText = Formatters.FormatBytes(summary.DirectTotalBytes);
        DirectBreakdownText = $"↑ {Formatters.FormatBytes(summary.DirectUploadBytes)}   ↓ {Formatters.FormatBytes(summary.DirectDownloadBytes)}";

        TrendPoints = _database.GetTrend(from, to, category, groupByDay);

        var procs = _database.GetTopProcesses(from, to, category, 100);
        string? prevSelectedProcName = SelectedProcess?.ProcessName;
        Processes.Clear();
        TopProcesses6.Clear();
        for (int i = 0; i < procs.Count; i++)
        {
            Processes.Add(procs[i]);
            if (i < 6) TopProcesses6.Add(procs[i]);
        }

        if (!string.IsNullOrEmpty(prevSelectedProcName))
            SelectedProcess = Processes.FirstOrDefault(p => p.ProcessName == prevSelectedProcName) ?? Processes.FirstOrDefault();
        else if (Processes.Count > 0)
            SelectedProcess = Processes[0];

        var topHostsAll = _database.GetTopHosts(from, to, category, null, 6);
        TopHosts6.Clear();
        foreach (var h in topHostsAll) TopHosts6.Add(h);

        RefreshDomainsOnly();

        var nr = _database.GetNodeAndRuleBreakdown(from, to, category);
        NodeBreakdown.Clear();
        RuleBreakdown.Clear();
        foreach (var item in nr)
        {
            if (item.Kind == "节点") NodeBreakdown.Add(item);
            else RuleBreakdown.Add(item);
        }
    }

    private void RefreshDomainsOnly()
    {
        var (from, to, _) = GetDateRange();
        TrafficCategory? category = _scopeFilter switch
        {
            TrafficScopeFilter.ProxyOnly => TrafficCategory.Proxy,
            TrafficScopeFilter.DirectOnly => TrafficCategory.Direct,
            _ => null
        };
        var hosts = _database.GetTopHosts(from, to, category, _domainSearchText, 150);
        Hosts.Clear();
        foreach (var h in hosts) Hosts.Add(h);
    }

    private void LoadHostsForSelectedProcess()
    {
        SelectedProcessHosts.Clear();
        if (_selectedProcess is null) return;
        var (from, to, _) = GetDateRange();
        TrafficCategory? category = _scopeFilter switch
        {
            TrafficScopeFilter.ProxyOnly => TrafficCategory.Proxy,
            TrafficScopeFilter.DirectOnly => TrafficCategory.Direct,
            _ => null
        };
        foreach (var h in _database.GetHostsForProcess(from, to, category, _selectedProcess.ProcessName, 60))
            SelectedProcessHosts.Add(h);
    }

    private void ApplyLiveConnectionsFilter()
    {
        var filtered = _scopeFilter switch
        {
            TrafficScopeFilter.ProxyOnly => _latestRawLiveConnections.Where(c => c.Category == TrafficCategory.Proxy),
            TrafficScopeFilter.DirectOnly => _latestRawLiveConnections.Where(c => c.Category == TrafficCategory.Direct),
            _ => _latestRawLiveConnections
        };

        LiveConnections.Clear();
        foreach (var c in filtered.Take(200))
            LiveConnections.Add(c);
    }

    private void RefreshAlerts()
    {
        Alerts.Clear();
        foreach (var a in _database.GetRecentAlerts(100))
            Alerts.Add(a);
        UnreadAlertCount = Alerts.Count(a => !a.IsRead);
    }

    private void MarkAlertsRead()
    {
        if (UnreadAlertCount == 0) return;
        _database.MarkAllAlertsRead();
        foreach (var a in Alerts) a.IsRead = true;
        UnreadAlertCount = 0;
    }

    private void CopyProcessRule(string? processName, bool addToBasket)
    {
        var rule = RuleGeneratorService.GenerateProcessRule(processName ?? string.Empty, "DIRECT");
        if (string.IsNullOrEmpty(rule)) return;
        TryCopyClipboard(rule);
        if (addToBasket) AddRuleToBasket(rule);
        ShowToast(addToBasket ? $"已加入导出清单并复制: {rule}" : $"已复制直连规则: {rule}");
    }

    private void CopyDomainRule(string? host, bool suffix, bool addToBasket)
    {
        var rule = suffix
            ? RuleGeneratorService.GenerateDomainSuffixRule(host ?? string.Empty, "DIRECT")
            : RuleGeneratorService.GenerateDomainRule(host ?? string.Empty, "DIRECT");
        if (string.IsNullOrEmpty(rule)) return;
        TryCopyClipboard(rule);
        if (addToBasket) AddRuleToBasket(rule);
        ShowToast(addToBasket ? $"已加入导出清单并复制: {rule}" : $"已复制直连规则: {rule}");
    }

    private void AddRuleToBasket(string rule)
    {
        if (!RuleBasket.Contains(rule, StringComparer.OrdinalIgnoreCase))
        {
            RuleBasket.Add(rule);
            OnPropertyChanged(nameof(RuleBasketSummary));
        }
    }

    private void ExportRuleBasket()
    {
        if (RuleBasket.Count == 0)
        {
            ShowToast("请先点击规则行的「+清单」添加要直连的域名或进程");
            return;
        }
        var snippet = RuleGeneratorService.GenerateClashVergeMergeSnippet(RuleBasket);
        TryCopyClipboard(snippet);
        ShowToast($"已复制 Clash Verge 覆写 YAML（共 {RuleBasket.Count} 条规则）");
    }

    private async Task CloseLiveConnectionAsync(LiveConnectionRow? row)
    {
        if (row is null) return;
        bool ok = await _collector.CloseConnectionAsync(row.Id);
        ShowToast(ok ? $"已断开连接: {row.ProcessName} -> {row.Host}" : "断开连接失败（连接可能已关闭）");
    }

    private void SendTestAlert()
    {
        var testAlert = new TrafficAlertRecord
        {
            Timestamp = DateTime.Now,
            ProcessName = "测试进程.exe",
            TopHost = "test.example.com",
            WindowMinutes = _settings.AlertWindowMinutes,
            UploadBytes = (long)(Math.Max(1, _settings.AlertUploadThresholdMB) * 1024 * 1024),
            TotalBytes = (long)(Math.Max(1, _settings.AlertUploadThresholdMB) * 1024 * 1024),
            Message = $"这是一条测试预警：当单进程 {_settings.AlertWindowMinutes} 分钟内机场上传超过 {_settings.AlertUploadThresholdMB:0.#} MB 时将触发此提醒。",
            IsRead = true
        };
        _tray.ShowAlertNotification("Clash 流量预警（测试）", testAlert.Message);
        ShowToast("已发送系统托盘测试弹窗通知");
    }

    private void ClearHistoryData()
    {
        var res = System.Windows.MessageBox.Show(
            "确定要清空所有本地历史流量统计与预警记录吗？此操作不可撤销。",
            "清空历史数据",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (res != MessageBoxResult.Yes) return;

        _database.ClearAllData();
        Alerts.Clear();
        UnreadAlertCount = 0;
        RefreshAnalytics();
        ShowToast("已清空全部历史统计数据");
    }

    private void OpenDataFolder()
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(TrafficDatabase.DefaultDbPath);
            if (!string.IsNullOrEmpty(dir))
            {
                System.IO.Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            ShowToast("打开数据目录失败");
        }
    }

    private (DateTime From, DateTime To, bool GroupByDay) GetDateRange()
    {
        var today = DateTime.Today;
        var endOfToday = today.AddHours(23);
        return _timeRange switch
        {
            TimeRangePreset.Today => (today, endOfToday, false),
            TimeRangePreset.Last7Days => (today.AddDays(-6), endOfToday, true),
            TimeRangePreset.Last30Days => (today.AddDays(-29), endOfToday, true),
            _ => (new DateTime(2020, 1, 1), endOfToday, true)
        };
    }

    private void ShowToast(string message)
    {
        ToastText = message;
        IsToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private static void TryCopyClipboard(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
        }
        catch
        {
            // Ignore transient clipboard lock
        }
    }

    public void Dispose()
    {
        _dbRefreshTimer.Stop();
        _toastTimer.Stop();
        _collector.SnapshotUpdated -= OnCollectorSnapshot;
        _collector.AlertTriggered -= OnCollectorAlert;
    }
}
