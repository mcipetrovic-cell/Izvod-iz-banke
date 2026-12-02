using System.Globalization;
using Izvod.Core;
using Microsoft.Data.Sqlite;

namespace Izvod.Data;

/// <summary>
/// Трајна локална евиденција (SQLite, WAL режим, synchronous=FULL – сваки упис је на диску пре наставка рада).
/// Јединствени индекс (gmail_message_id, part_id) онемогућава двоструки упис истог прилога.
/// </summary>
public sealed class SqliteStore : IStore, IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _lock = new();

    public SqliteStore(string path)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
        _db = new SqliteConnection(cs);
        _db.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA synchronous=FULL;");
        Exec("PRAGMA foreign_keys=ON;");
        Migrate();
    }

    private void Migrate()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS seen_messages (
                gmail_message_id TEXT PRIMARY KEY,
                outcome TEXT NOT NULL,
                seen_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS statements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                bank INTEGER NOT NULL,
                account TEXT, statement_number TEXT, statement_date TEXT, logical_key TEXT,
                received_at TEXT NOT NULL, created_at TEXT NOT NULL,
                gmail_message_id TEXT NOT NULL, part_id TEXT NOT NULL, rfc_message_id TEXT,
                file_name TEXT NOT NULL, sha256 TEXT NOT NULL, size_bytes INTEGER NOT NULL, page_count INTEGER NOT NULL,
                archive_path TEXT, status INTEGER NOT NULL, auth_summary TEXT,
                printer_name TEXT, job_name TEXT, job_id INTEGER, last_job_state TEXT,
                submitted_at TEXT, completed_at TEXT, print_count INTEGER NOT NULL DEFAULT 0, note TEXT,
                UNIQUE (gmail_message_id, part_id));
            CREATE INDEX IF NOT EXISTS ix_statements_sha ON statements (sha256);
            CREATE INDEX IF NOT EXISTS ix_statements_key ON statements (logical_key);
            CREATE INDEX IF NOT EXISTS ix_statements_status ON statements (status);
            CREATE TABLE IF NOT EXISTS activities (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                time TEXT NOT NULL, level TEXT NOT NULL, text TEXT NOT NULL, statement_id INTEGER);
            """);
        var v = Scalar("PRAGMA user_version;");
        if (Convert.ToInt64(v) < 1) Exec("PRAGMA user_version=1;");
    }

    // ------------------------------------------------------------------ settings

    public string? GetSetting(string key)
    {
        lock (_lock)
        {
            using var c = Cmd("SELECT value FROM settings WHERE key=$k", ("$k", key));
            return c.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string? value)
    {
        lock (_lock)
        {
            using var c = Cmd("INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                ("$k", key), ("$v", value));
            c.ExecuteNonQuery();
        }
    }

    public bool IsMessageSeen(string id)
    {
        lock (_lock)
        {
            using var c = Cmd("SELECT 1 FROM seen_messages WHERE gmail_message_id=$i", ("$i", id));
            return c.ExecuteScalar() is not null;
        }
    }

    public void MarkMessageSeen(string id, string outcome)
    {
        lock (_lock)
        {
            using var c = Cmd("INSERT OR REPLACE INTO seen_messages VALUES($i,$o,$t)",
                ("$i", id), ("$o", outcome), ("$t", Iso(DateTimeOffset.Now)));
            c.ExecuteNonQuery();
        }
    }

    // ------------------------------------------------------------------ statements

    private const string Cols = """
        id, bank, account, statement_number, statement_date, logical_key, received_at, created_at,
        gmail_message_id, part_id, rfc_message_id, file_name, sha256, size_bytes, page_count, archive_path,
        status, auth_summary, printer_name, job_name, job_id, last_job_state, submitted_at, completed_at, print_count, note
        """;

    public StatementRecord? Get(long id) => One($"SELECT {Cols} FROM statements WHERE id=$i", ("$i", id));

    public StatementRecord? FindByMessagePart(string m, string p) =>
        One($"SELECT {Cols} FROM statements WHERE gmail_message_id=$m AND part_id=$p", ("$m", m), ("$p", p));

    public StatementRecord? FindBySha(string sha) =>
        One($"SELECT {Cols} FROM statements WHERE sha256=$s AND status NOT IN ({(int)StatementStatus.Duplicate},{(int)StatementStatus.Rejected}) ORDER BY id LIMIT 1",
            ("$s", sha));

    public IReadOnlyList<StatementRecord> FindByLogicalKey(string key) =>
        Many($"SELECT {Cols} FROM statements WHERE logical_key=$k ORDER BY id", ("$k", key));

    public long Insert(StatementRecord r)
    {
        lock (_lock)
        {
            using var c = Cmd("""
                INSERT INTO statements (bank, account, statement_number, statement_date, logical_key, received_at, created_at,
                    gmail_message_id, part_id, rfc_message_id, file_name, sha256, size_bytes, page_count, archive_path,
                    status, auth_summary, printer_name, job_name, job_id, last_job_state, submitted_at, completed_at, print_count, note)
                VALUES ($bank,$account,$no,$sdate,$key,$recv,$created,$gid,$pid,$rfc,$file,$sha,$size,$pages,$arch,
                    $status,$auth,$printer,$job,$jobid,$jstate,$sub,$done,$count,$note);
                SELECT last_insert_rowid();
                """);
            Bind(c, r);
            return (long)c.ExecuteScalar()!;
        }
    }

    public void Update(StatementRecord r)
    {
        lock (_lock)
        {
            using var c = Cmd("""
                UPDATE statements SET bank=$bank, account=$account, statement_number=$no, statement_date=$sdate, logical_key=$key,
                    received_at=$recv, created_at=$created, gmail_message_id=$gid, part_id=$pid, rfc_message_id=$rfc,
                    file_name=$file, sha256=$sha, size_bytes=$size, page_count=$pages, archive_path=$arch, status=$status,
                    auth_summary=$auth, printer_name=$printer, job_name=$job, job_id=$jobid, last_job_state=$jstate,
                    submitted_at=$sub, completed_at=$done, print_count=$count, note=$note
                WHERE id=$id
                """);
            Bind(c, r);
            c.Parameters.AddWithValue("$id", r.Id);
            if (c.ExecuteNonQuery() != 1) throw new InvalidOperationException($"Запис {r.Id} не постоји.");
        }
    }

    public IReadOnlyList<StatementRecord> GetByStatus(params StatementStatus[] statuses)
    {
        if (statuses.Length == 0) return Array.Empty<StatementRecord>();
        var list = string.Join(",", statuses.Select(s => (int)s));
        return Many($"SELECT {Cols} FROM statements WHERE status IN ({list}) ORDER BY id");
    }

    public IReadOnlyList<StatementRecord> Query(StatementQuery q)
    {
        var where = new List<string>();
        var ps = new List<(string, object?)>();
        if (q.Bank is not null) { where.Add("bank=$bank"); ps.Add(("$bank", (int)q.Bank)); }
        if (q.Status is not null) { where.Add("status=$st"); ps.Add(("$st", (int)q.Status)); }
        if (q.ReceivedFrom is not null) { where.Add("received_at >= $rf"); ps.Add(("$rf", Iso(q.ReceivedFrom.Value))); }
        if (q.ReceivedTo is not null) { where.Add("received_at < $rt"); ps.Add(("$rt", Iso(q.ReceivedTo.Value))); }
        if (q.ActiveSince is not null)
        {
            where.Add("(created_at >= $as OR submitted_at >= $as)");
            ps.Add(("$as", Iso(q.ActiveSince.Value)));
        }
        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            where.Add("(file_name LIKE $t OR account LIKE $t OR statement_number LIKE $t OR note LIKE $t)");
            ps.Add(("$t", "%" + q.Text.Trim() + "%"));
        }
        var sql = $"SELECT {Cols} FROM statements {(where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "")} " +
                  $"ORDER BY received_at DESC, id DESC LIMIT {Math.Max(1, q.Limit)}";
        return Many(sql, ps.ToArray());
    }

    // ------------------------------------------------------------------ activities

    public void AddActivity(string level, string text, long? statementId = null)
    {
        lock (_lock)
        {
            using var c = Cmd("INSERT INTO activities(time,level,text,statement_id) VALUES($t,$l,$x,$s)",
                ("$t", Iso(DateTimeOffset.Now)), ("$l", level), ("$x", text), ("$s", statementId));
            c.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<ActivityEntry> RecentActivities(int count)
    {
        lock (_lock)
        {
            using var c = Cmd($"SELECT time, level, text, statement_id FROM activities ORDER BY id DESC LIMIT {Math.Max(1, count)}");
            using var r = c.ExecuteReader();
            var list = new List<ActivityEntry>();
            while (r.Read())
                list.Add(new ActivityEntry(ParseIso(r.GetString(0))!.Value, r.GetString(1), r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetInt64(3)));
            return list;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static void Bind(SqliteCommand c, StatementRecord r)
    {
        void P(string n, object? v) => c.Parameters.AddWithValue(n, v ?? DBNull.Value);
        P("$bank", (int)r.Bank);
        P("$account", r.Account);
        P("$no", r.StatementNumber);
        P("$sdate", r.StatementDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        P("$key", r.LogicalKey);
        P("$recv", Iso(r.ReceivedAt));
        P("$created", Iso(r.CreatedAt));
        P("$gid", r.GmailMessageId);
        P("$pid", r.PartId);
        P("$rfc", r.RfcMessageId);
        P("$file", r.FileName);
        P("$sha", r.Sha256);
        P("$size", r.SizeBytes);
        P("$pages", r.PageCount);
        P("$arch", r.ArchivePath);
        P("$status", (int)r.Status);
        P("$auth", r.AuthSummary);
        P("$printer", r.PrinterName);
        P("$job", r.JobName);
        P("$jobid", r.JobId);
        P("$jstate", r.LastJobState);
        P("$sub", r.SubmittedAt is null ? null : Iso(r.SubmittedAt.Value));
        P("$done", r.CompletedAt is null ? null : Iso(r.CompletedAt.Value));
        P("$count", r.PrintCount);
        P("$note", r.Note);
    }

    private static StatementRecord Read(SqliteDataReader r)
    {
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return new StatementRecord
        {
            Id = r.GetInt64(0),
            Bank = (Bank)r.GetInt32(1),
            Account = S(2),
            StatementNumber = S(3),
            StatementDate = S(4) is { } d ? DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
            LogicalKey = S(5),
            ReceivedAt = ParseIso(S(6))!.Value,
            CreatedAt = ParseIso(S(7))!.Value,
            GmailMessageId = S(8)!,
            PartId = S(9)!,
            RfcMessageId = S(10),
            FileName = S(11)!,
            Sha256 = S(12)!,
            SizeBytes = r.GetInt64(13),
            PageCount = r.GetInt32(14),
            ArchivePath = S(15),
            Status = (StatementStatus)r.GetInt32(16),
            AuthSummary = S(17),
            PrinterName = S(18),
            JobName = S(19),
            JobId = r.IsDBNull(20) ? null : r.GetInt32(20),
            LastJobState = S(21),
            SubmittedAt = ParseIso(S(22)),
            CompletedAt = ParseIso(S(23)),
            PrintCount = r.GetInt32(24),
            Note = S(25),
        };
    }

    // Сва времена се чувају у UTC ISO облику да би поређење текста било исправно.
    private static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseIso(string? s) =>
        s is null ? null : DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToLocalTime();

    private StatementRecord? One(string sql, params (string, object?)[] ps) => Many(sql, ps).FirstOrDefault();

    private IReadOnlyList<StatementRecord> Many(string sql, params (string, object?)[] ps)
    {
        lock (_lock)
        {
            using var c = Cmd(sql, ps);
            using var r = c.ExecuteReader();
            var list = new List<StatementRecord>();
            while (r.Read()) list.Add(Read(r));
            return list;
        }
    }

    private SqliteCommand Cmd(string sql, params (string name, object? value)[] ps)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (n, v) in ps) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return c;
    }

    private void Exec(string sql)
    {
        lock (_lock)
        {
            using var c = Cmd(sql);
            c.ExecuteNonQuery();
        }
    }

    private object? Scalar(string sql)
    {
        lock (_lock)
        {
            using var c = Cmd(sql);
            return c.ExecuteScalar();
        }
    }

    public void Dispose() => _db.Dispose();
}
