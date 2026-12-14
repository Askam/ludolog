using System.IO;
using Microsoft.Data.Sqlite;

namespace Ludolog.Core;

/// <summary>Ce qui permet de reconnaître un jeu d'un lancement à l'autre.</summary>
record GameIdentity(string Key, string Name, string ExePath, string Source, long? SteamAppId = null);

class Game
{
    public long Id;
    public string Key = "", Name = "", ExePath = "", Source = "";
    public long? SteamAppId;
    public int? Rating;
    public bool Favorite, Ignored;
}

class Session
{
    public long Id, GameId, Seconds;
    /// <summary>Inactivité, non comprise dans Seconds.</summary>
    public long IdleSeconds;
    public DateTime StartUtc, EndUtc;
    public int? Rating;
    public bool Open, Paused;
}

/// <summary>Logiciel pour lequel on a demandé « est-ce un jeu ? ».</summary>
record AskedApp(string Key, string Name, string Path, int Asks, bool NotGame);

/// <summary>
/// Accès à la base. Chaque opération ouvre et referme sa connexion :
/// l'agent ne garde ainsi rien en mémoire entre deux événements.
/// </summary>
static class Database
{
    static readonly Mutex Gate = new(false, @"Local\Ludolog.Database." + AppPaths.InstanceId);

    /// <summary>Un seul accès à la fois, agent et fenêtre confondus : la base ne peut pas être déplacée pendant une écriture.</summary>
    static T Locked<T>(Func<T> action)
    {
        try { Gate.WaitOne(); }
        catch (AbandonedMutexException) { /* l'autre processus s'est arrêté brutalement ; SQLite garantit l'état de la base */ }
        try { return action(); }
        finally { Gate.ReleaseMutex(); }
    }

    static SqliteConnection Open(string dir, bool create)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = AppPaths.DatabaseIn(dir), Pooling = false, ForeignKeys = true,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try { c.Open(); return c; }
        catch { c.Dispose(); throw; }
    }

    /// <summary>Faux si les données ont été placées dans un dossier devenu inaccessible (disque débranché, dossier renommé).</summary>
    public static bool Available => !AppPaths.IsCustom || File.Exists(AppPaths.DatabaseIn(AppPaths.DataDir));

    /// <summary>Déplace les données. L'ancienne base n'est supprimée qu'une fois la copie vérifiée et adoptée.</summary>
    public static void MoveTo(string dir) => Locked(() =>
    {
        string from = AppPaths.DataDir, target = AppPaths.DatabaseIn(dir);
        if (AppPaths.SameFolder(from, dir)) return 0;
        Directory.CreateDirectory(dir);
        if (File.Exists(target)) throw new IOException("Ce dossier contient déjà des données Ludolog.");
        try
        {
            using (var source = Open(from, false))
            using (var cmd = source.CreateCommand())
            {
                cmd.CommandText = "VACUUM INTO $target";
                cmd.Parameters.AddWithValue("$target", target);
                cmd.ExecuteNonQuery();
            }
            Check(dir);
            AppPaths.DataDir = dir;
        }
        catch
        {
            DeleteFiles(target);
            throw;
        }
        DeleteFiles(AppPaths.DatabaseIn(from));
        return 0;
    });

    /// <summary>Utilise les données déjà présentes dans un dossier ; celles du dossier actuel y restent intactes.</summary>
    public static void SwitchTo(string dir)
    {
        Locked(() =>
        {
            if (File.Exists(AppPaths.DatabaseIn(dir))) Check(dir);
            else if (!AppPaths.SameFolder(dir, AppPaths.BaseDir)) throw new IOException("Ce dossier ne contient pas de données Ludolog.");
            AppPaths.DataDir = dir;
            return 0;
        });
        Initialize();
    }

    static void Check(string dir)
    {
        using var c = Open(dir, false);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA quick_check";
        if (cmd.ExecuteScalar() as string != "ok") throw new IOException("La base de données de ce dossier est endommagée.");
        cmd.CommandText = "SELECT (SELECT COUNT(*) FROM games) + (SELECT COUNT(*) FROM sessions)";
        cmd.ExecuteScalar();
    }

    static void DeleteFiles(string database)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(database + suffix); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error(e); }
    }

    public static void Initialize()
    {
        if (!AppPaths.IsCustom) Directory.CreateDirectory(AppPaths.BaseDir);
        Exec("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS games(
                id INTEGER PRIMARY KEY,
                key TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL,
                exe_path TEXT NOT NULL,
                source TEXT NOT NULL,
                steam_appid INTEGER,
                rating INTEGER,
                favorite INTEGER NOT NULL DEFAULT 0,
                ignored INTEGER NOT NULL DEFAULT 0,
                added_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS sessions(
                id INTEGER PRIMARY KEY,
                game_id INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                start_utc INTEGER NOT NULL,
                end_utc INTEGER NOT NULL,
                seconds INTEGER NOT NULL,
                rating INTEGER,
                open INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS ix_sessions_game ON sessions(game_id);
            CREATE TABLE IF NOT EXISTS asked_apps(
                key TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                path TEXT NOT NULL,
                asks INTEGER NOT NULL DEFAULT 0,
                not_game INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);
        AddColumn("sessions", "idle_seconds", "INTEGER NOT NULL DEFAULT 0");
        AddColumn("sessions", "paused", "INTEGER NOT NULL DEFAULT 0");
    }

    /// <summary>Complète une base créée par une version précédente.</summary>
    static void AddColumn(string table, string column, string type) => Run("SELECT COUNT(*) FROM pragma_table_info($t) WHERE name=$c", cmd =>
    {
        if ((long)cmd.ExecuteScalar()! > 0) return 0;
        cmd.Parameters.Clear();
        cmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type}";
        return cmd.ExecuteNonQuery();
    }, [("$t", table), ("$c", column)]);

    static long Unix(DateTime utc) => new DateTimeOffset(utc).ToUnixTimeSeconds();
    static DateTime FromUnix(long s) => DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime;

    static T Run<T>(string sql, Func<SqliteCommand, T> action, (string, object?)[] args) => Locked(() =>
    {
        // Hors du dossier par défaut, ne jamais recréer une base vide à la place d'une base introuvable.
        using var c = Open(AppPaths.DataDir, !AppPaths.IsCustom);
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return action(cmd);
    });
    static int Exec(string sql, params (string, object?)[] args) => Run(sql, c => c.ExecuteNonQuery(), args);
    static object? Scalar(string sql, params (string, object?)[] args) => Run(sql, c => c.ExecuteScalar(), args);
    static List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args) => Run(sql, c =>
    {
        using var r = c.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }, args);

    // ---- Jeux
    public static List<Game> Games() => Query(
        "SELECT id,key,name,exe_path,source,steam_appid,rating,favorite,ignored FROM games",
        r => new Game
        {
            Id = r.GetInt64(0), Key = r.GetString(1), Name = r.GetString(2), ExePath = r.GetString(3), Source = r.GetString(4),
            SteamAppId = r.IsDBNull(5) ? null : r.GetInt64(5), Rating = r.IsDBNull(6) ? null : r.GetInt32(6),
            Favorite = r.GetBoolean(7), Ignored = r.GetBoolean(8)
        });

    /// <summary>Crée le jeu, ou met à jour son chemin. Le nom, éventuellement modifié par l'utilisateur, est conservé.</summary>
    public static Game Upsert(GameIdentity g)
    {
        Exec("""
            INSERT INTO games(key,name,exe_path,source,steam_appid,added_at) VALUES($k,$n,$e,$s,$a,$t)
            ON CONFLICT(key) DO UPDATE SET exe_path=excluded.exe_path
            """, ("$k", g.Key), ("$n", g.Name), ("$e", g.ExePath), ("$s", g.Source), ("$a", g.SteamAppId), ("$t", Unix(DateTime.UtcNow)));
        return Games().First(x => x.Key == g.Key);
    }
    public static void Rename(long id, string name) => Exec("UPDATE games SET name=$n WHERE id=$i", ("$n", name), ("$i", id));
    public static void SetFavorite(long id, bool v) => Exec("UPDATE games SET favorite=$v WHERE id=$i", ("$v", v), ("$i", id));
    public static void SetIgnored(long id, bool v) => Exec("UPDATE games SET ignored=$v WHERE id=$i", ("$v", v), ("$i", id));
    public static void RateGame(long id, int? stars) => Exec("UPDATE games SET rating=$r WHERE id=$i", ("$r", stars), ("$i", id));

    // ---- Sessions
    static Session MapSession(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0), GameId = r.GetInt64(1), StartUtc = FromUnix(r.GetInt64(2)), EndUtc = FromUnix(r.GetInt64(3)),
        Seconds = r.GetInt64(4), Rating = r.IsDBNull(5) ? null : r.GetInt32(5), Open = r.GetBoolean(6),
        IdleSeconds = r.GetInt64(7), Paused = r.GetBoolean(8)
    };
    const string SessionColumns = "SELECT id,game_id,start_utc,end_utc,seconds,rating,open,idle_seconds,paused FROM sessions ";

    public static List<Session> Sessions() => Query(SessionColumns + "ORDER BY start_utc DESC", MapSession);
    public static List<Session> OpenSessions() => Query(SessionColumns + "WHERE open=1", MapSession);

    public static long StartSession(long gameId, DateTime startUtc, long seconds) => (long)Scalar("""
        INSERT INTO sessions(game_id,start_utc,end_utc,seconds,open) VALUES($g,$s,$e,$d,1) RETURNING id
        """, ("$g", gameId), ("$s", Unix(startUtc)), ("$e", Unix(DateTime.UtcNow)), ("$d", seconds))!;

    public static void UpdateSession(long id, DateTime endUtc, long seconds, long idleSeconds, bool open, bool paused = false) => Exec(
        "UPDATE sessions SET end_utc=$e,seconds=$d,idle_seconds=$n,open=$o,paused=$p WHERE id=$i",
        ("$e", Unix(endUtc)), ("$d", seconds), ("$n", idleSeconds), ("$o", open), ("$p", paused), ("$i", id));

    /// <summary>Compte comme du temps de jeu l'inactivité d'une partie terminée.</summary>
    public static void CountIdle(long id) => Exec("UPDATE sessions SET seconds=seconds+idle_seconds,idle_seconds=0 WHERE id=$i AND open=0", ("$i", id));

    public static void DeleteSession(long id) => Exec("DELETE FROM sessions WHERE id=$i", ("$i", id));

    /// <summary>Retire un jeu détecté automatiquement qui n'a finalement ni session ni réglage de l'utilisateur.</summary>
    public static void DropGameIfUnused(long gameId) => Exec("""
        DELETE FROM games WHERE id=$i AND source<>'manual' AND rating IS NULL AND favorite=0 AND ignored=0
        AND NOT EXISTS(SELECT 1 FROM sessions WHERE game_id=$i)
        """, ("$i", gameId));

    /// <summary>Note une session ; la note de la session la plus récente devient celle du jeu.</summary>
    public static void RateSession(long sessionId, long gameId, int? stars) => Exec("""
        UPDATE sessions SET rating=$r WHERE id=$s;
        UPDATE games SET rating=(SELECT rating FROM sessions WHERE game_id=$g AND rating IS NOT NULL ORDER BY start_utc DESC LIMIT 1) WHERE id=$g;
        """, ("$r", stars), ("$s", sessionId), ("$g", gameId));

    // ---- Logiciels inconnus
    public static List<AskedApp> AskedApps() => Query("SELECT key,name,path,asks,not_game FROM asked_apps ORDER BY name COLLATE NOCASE",
        r => new AskedApp(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4)));

    public static AskedApp? FindAskedApp(string key) => AskedApps().Find(a => a.Key == key);

    public static void CountAsk(string key, string name, string path) => Exec("""
        INSERT INTO asked_apps(key,name,path,asks) VALUES($k,$n,$p,1) ON CONFLICT(key) DO UPDATE SET asks=asks+1, path=$p
        """, ("$k", key), ("$n", name), ("$p", path));

    public static void MarkNotGame(string key) => Exec("UPDATE asked_apps SET not_game=1 WHERE key=$k", ("$k", key));
    public static void ForgetAskedApp(string key) => Exec("DELETE FROM asked_apps WHERE key=$k", ("$k", key));

    // ---- Réglages
    static string? Get(string key) => Scalar("SELECT value FROM settings WHERE key=$k", ("$k", key)) as string;
    static void Set(string key, string value) => Exec(
        "INSERT INTO settings VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$k", key), ("$v", value));

    public static bool NotifyStart { get => Get("notify_start") != "0"; set => Set("notify_start", value ? "1" : "0"); }
    public static bool NotifyEnd { get => Get("notify_end") != "0"; set => Set("notify_end", value ? "1" : "0"); }
    public static bool AskUnknown { get => Get("ask_unknown") != "0"; set => Set("ask_unknown", value ? "1" : "0"); }

    public static bool DetectIdle { get => Get("detect_idle") == "1"; set => Set("detect_idle", value ? "1" : "0"); }
    /// <summary>Minutes sans action avant de ne plus compter le temps.</summary>
    public static int IdleMinutes
    {
        get => int.TryParse(Get("idle_minutes"), out int m) && m > 0 ? m : 5;
        set => Set("idle_minutes", value.ToString());
    }

    public static bool AutoCheckUpdates { get => Get("check_updates") != "0"; set => Set("check_updates", value ? "1" : "0"); }
    public static DateTime LastUpdateCheck
    {
        get => long.TryParse(Get("last_update_check"), out long t) ? FromUnix(t) : DateTime.UnixEpoch;
        set => Set("last_update_check", Unix(value).ToString());
    }

    /// <summary>Dossiers dont tout programme est considéré comme un jeu. Par défaut : X:\Jeu, X:\Jeux, X:\Games.</summary>
    public static string[] GameFolders
    {
        get => Get("game_folders") is { } v
            ? v.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : [.. from d in DriveInfo.GetDrives()
                  where d.DriveType == DriveType.Fixed && d.IsReady
                  from n in new[] { "Jeu", "Jeux", "Games" }
                  let p = Path.Combine(d.RootDirectory.FullName, n)
                  where Directory.Exists(p)
                  select p];
        set => Set("game_folders", string.Join('\n', value));
    }
}
