# My-ClashTrafficMonitor

一款类似微软电脑管家风格的原生 Windows 11 桌面 + 系统托盘软件（C# / WPF `.NET 10` + SQLite），专门用于监控 **Clash Verge Rev / Mihomo** 的**机场代理流量去向**（自动过滤 `DIRECT` 与 `REJECT`）。

## 核心功能

1. **极轻后台驻留，随 Clash 自动接入**
   - 自动发现 Clash Verge Rev 正在运行的 Windows 命名管道（`\\.\pipe\verge-mihomo-production-*`）或 HTTP 控制端口，无需修改 Clash 本体，Clash 升级不失效。
   - Clash 未运行时自动进入低功耗休眠等待状态；Clash 启动后自动接入开始采集；Clash 退出后自动落盘并回到待机状态。
2. **精准分离机场流量与直连流量**
   - 基于连接链路（`chains`）严格区分 `Proxy`（机场代理）、`Direct`（直连，不扣机场流量）、`Reject`（拦截）。
   - 默认全局聚焦「仅机场代理」，同时提供「全部流量」和「仅直连」切换。
3. **本地 SQLite 持久化历史统计**
   - 按小时/天/月持久存储于 `%LOCALAPPDATA%\ClashTrafficMonitor\traffic.db`（WAL 模式），重启不丢记录。
   - 支持 **今天 / 近 7 天 / 近 30 天 / 全部** 时间维度查询与趋势柱状图（上传/下载堆叠）。
4. **进程与域名下钻分析**
   - 进程去向页面支持点击任意进程查看其真实访问域名明细（上传/下载/占比/节点/规则）。
   - 域名与节点页面支持搜索、排序，并展示各**代理节点**与**命中规则**流量占比，快速定位误走 `Match` 的流量。
5. **异常上传/流量暴增提醒**
   - 滑动时间窗口实时监控单进程机场代理上传量及总流量，超过阈值触发系统托盘弹窗预警并记录到预警日志（含冷却时间防刷屏）。
6. **联动显示机场订阅额度**
   - 只读解析 Clash Verge Rev `profiles.yaml` 中的订阅名称、已用上传/下载、总量与到期时间（绝不读取、存储或展示订阅 URL/Token/Secret）。
7. **一键复制/导出分流规则**
   - 一键复制 `PROCESS-NAME`、`DOMAIN`、`DOMAIN-SUFFIX`（或 IPv4 的 `IP-CIDR`）规则。
   - 支持加入导出清单，一键生成可直接粘贴到 Clash Verge Rev 全局覆写（Merge）的 `prepend-rules:` YAML 片段。

## 直接下载运行（推荐）

前往 [GitHub Releases](https://github.com/Velprovo/My-ClashTrafficMonitor/releases) 下载对应版本，无需拉取源码或编译：

- **`ClashTrafficMonitor-v*-win-x64-standalone.exe`（推荐）**：独立单文件版，已内置 .NET 运行时，下载后直接双击运行，无需安装任何环境。
- **`ClashTrafficMonitor-v*-win-x64-lite.exe`**：轻量单文件版（体积更小），需本机已安装 `.NET 10 Desktop Runtime`。

## 构建与运行

需要 `.NET 10 SDK`（Windows）。

```powershell
# 构建
dotnet build ClashTrafficMonitor.sln -c Release

# 运行单元测试
dotnet test ClashTrafficMonitor.sln -c Release

# 运行只读联调自检（验证管道发现、实时连接、订阅解析、SQLite）
.\src\ClashTrafficMonitor\bin\Release\net10.0-windows\ClashTrafficMonitor.exe --self-test

# 启动桌面监控软件
.\src\ClashTrafficMonitor\bin\Release\net10.0-windows\ClashTrafficMonitor.exe
```

## 命名管道发现优先级

1. 设置中手动指定的控制地址（如 `127.0.0.1:9097`）与可选 Secret。
2. 实时枚举 `\\.\pipe\` 中的 `verge-mihomo-*` 管道（优先 `verge-mihomo-production-*`，其次 `verge-mihomo-sidecar-*`，排除 `clash-verge-service`）。
3. 读取 `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\clash-verge.yaml` 或 `config.yaml` 中的 `external-controller-pipe`。
4. 读取上述配置中的 `external-controller`，并回退尝试 `127.0.0.1:9097` / `127.0.0.1:9090`。
