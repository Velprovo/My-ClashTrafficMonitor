using System.IO;
using ClashTrafficMonitor.Models;
using Microsoft.Data.Sqlite;

namespace ClashTrafficMonitor.Services;

public sealed class TrafficDatabase : IDisposable
{
    static TrafficDatabase()
    {
        SQLitePCL.Batteries_V2.Init();
    }

    private readonly string _connectionString;
    private readonly object _lock = new();
    private SqliteConnection? _sharedMemoryConn;

    public string DbPath { get; }

    public static string DefaultDbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ClashTrafficMonitor",
        "traffic.db");

    public TrafficDatabase(string? dbPath = null)
    {
        DbPath = dbPath ?? DefaultDbPath;
        if (DbPath == ":memory:")
        {
            _connectionString = $"Data Source=ctm_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            _sharedMemoryConn = new SqliteConnection(_connectionString);
            _sharedMemoryConn.Open();
        }
        else
        {
            var dir = Path.GetDirectoryName(DbPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            _connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = DbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared
            }.ToString();
        }

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS traffic_hourly (
                    hour_bucket TEXT NOT NULL,
                    category INTEGER NOT NULL,
                    process_name TEXT NOT NULL,
                    process_path TEXT NOT NULL DEFAULT '',
                    host TEXT NOT NULL,
                    proxy_node TEXT NOT NULL DEFAULT '',
                    proxy_group TEXT NOT NULL DEFAULT '',
                    rule_name TEXT NOT NULL DEFAULT '',
                    upload_bytes INTEGER NOT NULL DEFAULT 0,
                    download_bytes INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (hour_bucket, category, process_name, host, proxy_node, rule_name)
                );

                CREATE INDEX IF NOT EXISTS idx_traffic_hour_cat
                    ON traffic_hourly (hour_bucket, category);

                CREATE INDEX IF NOT EXISTS idx_traffic_proc_hour
                    ON traffic_hourly (process_name, hour_bucket);

                CREATE TABLE IF NOT EXISTS alerts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp TEXT NOT NULL,
                    process_name TEXT NOT NULL,
                    top_host TEXT NOT NULL DEFAULT '',
                    window_minutes INTEGER NOT NULL,
                    upload_bytes INTEGER NOT NULL,
                    total_bytes INTEGER NOT NULL,
                    message TEXT NOT NULL,
                    is_read INTEGER NOT NULL DEFAULT 0
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public void UpsertDeltas(IEnumerable<TrafficDeltaRecord> deltas)
    {
        var list = deltas.Where(d => d.UploadBytes > 0 || d.DownloadBytes > 0).ToList();
        if (list.Count == 0) return;

        lock (_lock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO traffic_hourly
                    (hour_bucket, category, process_name, process_path, host, proxy_node, proxy_group, rule_name, upload_bytes, download_bytes)
                VALUES
                    ($hour, $cat, $proc, $path, $host, $node, $grp, $rule, $up, $dn)
                ON CONFLICT(hour_bucket, category, process_name, host, proxy_node, rule_name)
                DO UPDATE SET
                    upload_bytes = upload_bytes + excluded.upload_bytes,
                    download_bytes = download_bytes + excluded.download_bytes,
                    process_path = CASE WHEN excluded.process_path <> '' THEN excluded.process_path ELSE traffic_hourly.process_path END,
                    proxy_group = CASE WHEN excluded.proxy_group <> '' THEN excluded.proxy_group ELSE traffic_hourly.proxy_group END;
                """;

            var pHour = cmd.Parameters.Add("$hour", SqliteType.Text);
            var pCat = cmd.Parameters.Add("$cat", SqliteType.Integer);
            var pProc = cmd.Parameters.Add("$proc", SqliteType.Text);
            var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
            var pHost = cmd.Parameters.Add("$host", SqliteType.Text);
            var pNode = cmd.Parameters.Add("$node", SqliteType.Text);
            var pGrp = cmd.Parameters.Add("$grp", SqliteType.Text);
            var pRule = cmd.Parameters.Add("$rule", SqliteType.Text);
            var pUp = cmd.Parameters.Add("$up", SqliteType.Integer);
            var pDn = cmd.Parameters.Add("$dn", SqliteType.Integer);

            foreach (var d in list)
            {
                pHour.Value = d.HourBucket;
                pCat.Value = (int)d.Category;
                pProc.Value = d.ProcessName;
                pPath.Value = d.ProcessPath;
                pHost.Value = d.Host;
                pNode.Value = d.ProxyNode;
                pGrp.Value = d.ProxyGroup;
                pRule.Value = d.RuleName;
                pUp.Value = d.UploadBytes;
                pDn.Value = d.DownloadBytes;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public TrafficSummary GetSummary(DateTime fromLocal, DateTime toLocal)
    {
        var summary = new TrafficSummary();
        var (fromKey, toKey) = ToHourRange(fromLocal, toLocal);

        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT category, SUM(upload_bytes), SUM(download_bytes)
                FROM traffic_hourly
                WHERE hour_bucket >= $from AND hour_bucket <= $to
                GROUP BY category;
                """;
            cmd.Parameters.AddWithValue("$from", fromKey);
            cmd.Parameters.AddWithValue("$to", toKey);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var cat = (TrafficCategory)reader.GetInt32(0);
                var up = reader.IsDBNull(1) ? 0L : reader.GetInt64(1);
                var dn = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
                switch (cat)
                {
                    case TrafficCategory.Proxy:
                        summary.ProxyUploadBytes = up;
                        summary.ProxyDownloadBytes = dn;
                        break;
                    case TrafficCategory.Direct:
                        summary.DirectUploadBytes = up;
                        summary.DirectDownloadBytes = dn;
                        break;
                    case TrafficCategory.Reject:
                        summary.RejectUploadBytes = up;
                        summary.RejectDownloadBytes = dn;
                        break;
                }
            }
        }

        return summary;
    }

    public List<ProcessUsageRow> GetTopProcesses(DateTime fromLocal, DateTime toLocal, TrafficCategory? filter, int limit = 100)
    {
        var rows = new List<ProcessUsageRow>();
        var (fromKey, toKey) = ToHourRange(fromLocal, toLocal);

        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            var catClause = filter.HasValue ? "AND category = $cat" : string.Empty;
            cmd.CommandText = $"""
                SELECT process_name,
                       MAX(process_path) AS ppath,
                       SUM(upload_bytes) AS up,
                       SUM(download_bytes) AS dn,
                       COUNT(DISTINCT host) AS host_cnt,
                       (SELECT proxy_node FROM traffic_hourly t2
                        WHERE t2.process_name = t1.process_name AND t2.hour_bucket >= $from AND t2.hour_bucket <= $to {(filter.HasValue ? "AND t2.category = $cat" : "")}
                        GROUP BY proxy_node ORDER BY SUM(upload_bytes + download_bytes) DESC LIMIT 1) AS top_node,
                       (SELECT rule_name FROM traffic_hourly t3
                        WHERE t3.process_name = t1.process_name AND t3.hour_bucket >= $from AND t3.hour_bucket <= $to {(filter.HasValue ? "AND t3.category = $cat" : "")}
                        GROUP BY rule_name ORDER BY SUM(upload_bytes + download_bytes) DESC LIMIT 1) AS top_rule
                FROM traffic_hourly t1
                WHERE hour_bucket >= $from AND hour_bucket <= $to {catClause}
                GROUP BY process_name
                ORDER BY (up + dn) DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$from", fromKey);
            cmd.Parameters.AddWithValue("$to", toKey);
            cmd.Parameters.AddWithValue("$limit", limit);
            if (filter.HasValue) cmd.Parameters.AddWithValue("$cat", (int)filter.Value);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new ProcessUsageRow
                {
                    ProcessName = reader.GetString(0),
                    ProcessPath = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    UploadBytes = reader.IsDBNull(2) ? 0L : reader.GetInt64(2),
                    DownloadBytes = reader.IsDBNull(3) ? 0L : reader.GetInt64(3),
                    HostCount = reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                    TopNode = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                    TopRule = reader.IsDBNull(6) ? string.Empty : reader.GetString(6)
                });
            }
        }

        long grandTotal = rows.Sum(r => r.TotalBytes);
        if (grandTotal > 0)
        {
            foreach (var r in rows) r.SharePercent = r.TotalBytes * 100.0 / grandTotal;
        }
        return rows;
    }

    public List<HostUsageRow> GetHostsForProcess(DateTime fromLocal, DateTime toLocal, TrafficCategory? filter, string processName, int limit = 60)
    {
        var rows = new List<HostUsageRow>();
        var (fromKey, toKey) = ToHourRange(fromLocal, toLocal);

        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            var catClause = filter.HasValue ? "AND category = $cat" : string.Empty;
            cmd.CommandText = $"""
                SELECT host,
                       SUM(upload_bytes) AS up,
                       SUM(download_bytes) AS dn,
                       MAX(proxy_node) AS node,
                       MAX(rule_name) AS rule_n
                FROM traffic_hourly
                WHERE hour_bucket >= $from AND hour_bucket <= $to AND process_name = $proc {catClause}
                GROUP BY host
                ORDER BY (up + dn) DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$from", fromKey);
            cmd.Parameters.AddWithValue("$to", toKey);
            cmd.Parameters.AddWithValue("$proc", processName);
            cmd.Parameters.AddWithValue("$limit", limit);
            if (filter.HasValue) cmd.Parameters.AddWithValue("$cat", (int)filter.Value);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new HostUsageRow
                {
                    Host = reader.GetString(0),
                    ProcessSummary = processName,
                    UploadBytes = reader.IsDBNull(1) ? 0L : reader.GetInt64(1),
                    DownloadBytes = reader.IsDBNull(2) ? 0L : reader.GetInt64(2),
                    ProxyNode = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    RuleName = reader.IsDBNull(4) ? string.Empty : reader.GetString(4)
                });
            }
        }

        long grandTotal = rows.Sum(r => r.TotalBytes);
        if (grandTotal > 0)
        {
            foreach (var r in rows) r.SharePercent = r.TotalBytes * 100.0 / grandTotal;
        }
        return rows;
    }

    public List<HostUsageRow> GetTopHosts(DateTime fromLocal, DateTime toLocal, TrafficCategory? filter, string? search = null, int limit = 150)
    {
        var rows = new List<HostUsageRow>();
        var (fromKey, toKey) = ToHourRange(fromLocal, toLocal);

        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            var catClause = filter.HasValue ? "AND category = $cat" : string.Empty;
            var searchClause = !string.IsNullOrWhiteSpace(search) ? "AND (host LIKE $q OR process_name LIKE $q)" : string.Empty;
            cmd.CommandText = $"""
                SELECT host,
                       GROUP_CONCAT(DISTINCT process_name) AS procs,
                       SUM(upload_bytes) AS up,
                       SUM(download_bytes) AS dn,
                       MAX(proxy_node) AS node,
                       MAX(rule_name) AS rule_n
                FROM traffic_hourly
                WHERE hour_bucket >= $from AND hour_bucket <= $to {catClause} {searchClause}
                GROUP BY host
                ORDER BY (up + dn) DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$from", fromKey);
            cmd.Parameters.AddWithValue("$to", toKey);
            cmd.Parameters.AddWithValue("$limit", limit);
            if (filter.HasValue) cmd.Parameters.AddWithValue("$cat", (int)filter.Value);
            if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("$q", $"%{search.Trim()}%");

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new HostUsageRow
                {
                    Host = reader.GetString(0),
                    ProcessSummary = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    UploadBytes = reader.IsDBNull(2) ? 0L : reader.GetInt64(2),
                    DownloadBytes = reader.IsDBNull(3) ? 0L : reader.GetInt64(3),
                    ProxyNode = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                    RuleName = reader.IsDBNull(5) ? string.Empty : reader.GetString(5)
                });
            }
        }

        long grandTotal = rows.Sum(r => r.TotalBytes);
        if (grandTotal > 0)
        {
            foreach (var r in rows) r.SharePercent = r.TotalBytes * 100.0 / grandTotal;
        }
        return rows;
    }

    public List<NodeRuleUsageRow> GetNodeAndRuleBreakdown(DateTime fromLocal, DateTime toLocal, TrafficCategory? filter)
    {
        var result = new List<NodeRuleUsageRow>();
        var (fromKey, toKey) = ToHourRange(fromLocal, toLocal);

        lock (_lock)
        {
            using var conn = OpenConnection();
            var nodes = QueryGrouped(conn, fromKey, toKey, filter, "proxy_node", "节点");
            var rules = QueryGrouped(conn, fromKey, toKey, filter, "rule_name", "规则");
            result.AddRange(nodes);
            result.AddRange(rules);
        }

        return result;
    }

    private static List<NodeRuleUsageRow> QueryGrouped(SqliteConnection conn, string fromKey, string toKey, TrafficCategory? filter, string column, string kind)
    {
        var list = new List<NodeRuleUsageRow>();
        using var cmd = conn.CreateCommand();
        var catClause = filter.HasValue ? "AND category = $cat" : string.Empty;
        cmd.CommandText = $"""
            SELECT CASE WHEN {column} = '' THEN '未标记' ELSE {column} END AS grp,
                   SUM(upload_bytes) AS up,
                   SUM(download_bytes) AS dn
            FROM traffic_hourly
            WHERE hour_bucket >= $from AND hour_bucket <= $to {catClause}
            GROUP BY grp
            ORDER BY (up + dn) DESC
            LIMIT 25;
            """;
        cmd.Parameters.AddWithValue("$from", fromKey);
        cmd.Parameters.AddWithValue("$to", toKey);
        if (filter.HasValue) cmd.Parameters.AddWithValue("$cat", (int)filter.Value);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new NodeRuleUsageRow
            {
                Name = reader.GetString(0),
                Kind = kind,
                UploadBytes = reader.IsDBNull(1) ? 0L : reader.GetInt64(1),
                DownloadBytes = reader.IsDBNull(2) ? 0L : reader.GetInt64(2)
            });
        }

        long total = list.Sum(x => x.TotalBytes);
        if (total > 0)
        {
            foreach (var x in list) x.SharePercent = x.TotalBytes * 100.0 / total;
        }
        return list;
    }

    public List<TrendBucketPoint> GetTrend(DateTime fromLocal, DateTime toLocal, TrafficCategory? filter, bool groupByDay)
    {
        var (fromKey, toKey) = ToHourRange(fromLocal, toLocal);
        var map = new Dictionary<string, (long Up, long Dn)>(StringComparer.Ordinal);

        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            var catClause = filter.HasValue ? "AND category = $cat" : string.Empty;
            var keyExpr = groupByDay ? "substr(hour_bucket, 1, 10)" : "hour_bucket";
            cmd.CommandText = $"""
                SELECT {keyExpr} AS bkey, SUM(upload_bytes), SUM(download_bytes)
                FROM traffic_hourly
                WHERE hour_bucket >= $from AND hour_bucket <= $to {catClause}
                GROUP BY bkey
                ORDER BY bkey ASC;
                """;
            cmd.Parameters.AddWithValue("$from", fromKey);
            cmd.Parameters.AddWithValue("$to", toKey);
            if (filter.HasValue) cmd.Parameters.AddWithValue("$cat", (int)filter.Value);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var k = reader.GetString(0);
                var up = reader.IsDBNull(1) ? 0L : reader.GetInt64(1);
                var dn = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
                map[k] = (up, dn);
            }
        }

        var points = new List<TrendBucketPoint>();
        if (!groupByDay)
        {
            // Fill 24 hourly buckets for today
            var dayStart = fromLocal.Date;
            for (int h = 0; h < 24; h++)
            {
                var dt = dayStart.AddHours(h);
                var key = dt.ToString("yyyy-MM-dd HH");
                map.TryGetValue(key, out var val);
                points.Add(new TrendBucketPoint
                {
                    BucketKey = key,
                    Label = $"{h:00}时",
                    UploadBytes = val.Up,
                    DownloadBytes = val.Dn
                });
            }
        }
        else
        {
            var spanDays = (toLocal.Date - fromLocal.Date).TotalDays;
            if (spanDays <= 35 && spanDays >= 0)
            {
                for (var d = fromLocal.Date; d <= toLocal.Date; d = d.AddDays(1))
                {
                    var key = d.ToString("yyyy-MM-dd");
                    map.TryGetValue(key, out var val);
                    points.Add(new TrendBucketPoint
                    {
                        BucketKey = key,
                        Label = d.ToString("MM/dd"),
                        UploadBytes = val.Up,
                        DownloadBytes = val.Dn
                    });
                }
            }
            else
            {
                foreach (var kv in map.OrderBy(k => k.Key))
                {
                    points.Add(new TrendBucketPoint
                    {
                        BucketKey = kv.Key,
                        Label = kv.Key.Length >= 10 ? kv.Key[5..] : kv.Key,
                        UploadBytes = kv.Value.Up,
                        DownloadBytes = kv.Value.Dn
                    });
                }
            }
        }

        return points;
    }

    public long InsertAlert(TrafficAlertRecord alert)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO alerts (timestamp, process_name, top_host, window_minutes, upload_bytes, total_bytes, message, is_read)
                VALUES ($ts, $proc, $host, $win, $up, $tot, $msg, $read);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$ts", alert.Timestamp.ToString("O"));
            cmd.Parameters.AddWithValue("$proc", alert.ProcessName);
            cmd.Parameters.AddWithValue("$host", alert.TopHost);
            cmd.Parameters.AddWithValue("$win", alert.WindowMinutes);
            cmd.Parameters.AddWithValue("$up", alert.UploadBytes);
            cmd.Parameters.AddWithValue("$tot", alert.TotalBytes);
            cmd.Parameters.AddWithValue("$msg", alert.Message);
            cmd.Parameters.AddWithValue("$read", alert.IsRead ? 1 : 0);
            var id = (long)(cmd.ExecuteScalar() ?? 0L);
            alert.Id = id;
            return id;
        }
    }

    public List<TrafficAlertRecord> GetRecentAlerts(int limit = 50)
    {
        var list = new List<TrafficAlertRecord>();
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, timestamp, process_name, top_host, window_minutes, upload_bytes, total_bytes, message, is_read
                FROM alerts
                ORDER BY id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                DateTime.TryParse(reader.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind, out var ts);
                list.Add(new TrafficAlertRecord
                {
                    Id = reader.GetInt64(0),
                    Timestamp = ts == default ? DateTime.Now : ts.ToLocalTime(),
                    ProcessName = reader.GetString(2),
                    TopHost = reader.GetString(3),
                    WindowMinutes = reader.GetInt32(4),
                    UploadBytes = reader.GetInt64(5),
                    TotalBytes = reader.GetInt64(6),
                    Message = reader.GetString(7),
                    IsRead = reader.GetInt32(8) != 0
                });
            }
        }
        return list;
    }

    public void MarkAllAlertsRead()
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE alerts SET is_read = 1 WHERE is_read = 0;";
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearAllData()
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM traffic_hourly; DELETE FROM alerts; VACUUM;";
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        _sharedMemoryConn?.Dispose();
        _sharedMemoryConn = null;
    }

    private static (string FromKey, string ToKey) ToHourRange(DateTime fromLocal, DateTime toLocal) =>
        (fromLocal.ToString("yyyy-MM-dd HH"), toLocal.ToString("yyyy-MM-dd HH"));
}
