using System.IO;
using Ludolog.Core;
using Microsoft.Win32.SafeHandles;
using Timer = System.Windows.Forms.Timer;

namespace Ludolog.Agent;

/// <summary>
/// Suit les parties. Tout est événementiel : Windows signale les changements de fenêtre active et la fin des
/// processus. Un minuteur ne tourne que pendant une partie, pour sauvegarder la durée chaque minute
/// (et IdleMonitor, si la détection d'inactivité est activée).
/// Toutes les méthodes s'exécutent sur le fil principal de l'agent.
/// </summary>
sealed class SessionTracker : IDisposable
{
    const int MinSessionSeconds = 60;
    const int MaxAsks = 3;
    static readonly TimeSpan NegativeCache = TimeSpan.FromMinutes(10);

    sealed class Running
    {
        public required Game Game;
        public long SessionId;
        public DateTime StartUtc, EndUtc;
        public double BaseSeconds, ClockStart;
        public long FinalSeconds, FinalIdle;
        /// <summary>Inactivité des pauses terminées, durée de la dernière, et début de celle en cours.</summary>
        public double Idle, LastPause;
        public double? PauseStart;
        public nint Window;
        public readonly Dictionary<int, Watched> Processes = [];
        public Timer? Grace;
        double LiveIdle => Idle + (PauseStart is { } p ? Native.AwakeSeconds() - p : 0);
        public long IdleSeconds => Grace != null ? FinalIdle : (long)LiveIdle;
        public long Seconds => Grace != null ? FinalSeconds : (long)(BaseSeconds + Native.AwakeSeconds() - ClockStart - LiveIdle);
    }
    sealed class Watched
    {
        public nint Handle;
        public WaitHandle? Wait;
        public RegisteredWaitHandle? Registration;
    }
    sealed class ProcessWait : WaitHandle { public ProcessWait(nint h) => SafeWaitHandle = new SafeWaitHandle(h, false); }

    readonly SynchronizationContext _main;
    readonly Native.WinEventProc _callback; // gardé en champ : Windows l'appelle, le GC ne doit pas le libérer
    readonly nint _hook;
    readonly Dictionary<string, Running> _running = [];
    readonly Dictionary<string, DateTime> _notGames = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _askedNow = [];
    readonly Timer _save = new() { Interval = 60_000 };
    readonly Timer _poll = new() { Interval = 5_000 };
    readonly IdleMonitor _idle;
    GameClassifier _classifier = null!;
    List<Session> _orphans;
    bool _disposed;

    public event Action<Game, nint>? Started;
    public event Action<Game, long, long, nint>? Ended; // jeu, session, secondes, fenêtre
    public event Action<UnknownApp>? UnknownLaunched;
    public event Action<Game, nint, bool>? IdleStarted; // vrai si le jeu est en arrière-plan
    public event Action<long>? IdleEnded; // secondes non comptées ; 0 si la partie est finie

    public record UnknownApp(string Key, string Name, string Path, int Pid, nint Window);

    public IEnumerable<(string Name, long Seconds)> Current => _running.Values.Select(r => (r.Game.Name, r.Seconds));

    public SessionTracker()
    {
        _main = SynchronizationContext.Current!;
        _save.Tick += (_, _) => Guard(Save);
        _poll.Tick += (_, _) => Guard(PollUnwaitable);
        _idle = new IdleMonitor(() =>
        {
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out int pid);
            return IsTracked(pid);
        });
        _idle.Left += OnIdle;
        _idle.Back += OnBack;
        _orphans = Database.OpenSessions();
        ReloadKnownGames();

        // Parties déjà en cours, y compris celles d'avant un redémarrage de l'agent
        foreach (var (hwnd, pid) in Native.VisibleWindows()) Guard(() => Inspect(hwnd, pid, false));
        foreach (var s in _orphans) Close(s.Id, s.GameId, s.EndUtc, s.Seconds, s.IdleSeconds);
        _orphans = [];
        _notGames.Clear();

        const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_SKIPOWNPROCESS = 2;
        _callback = (_, _, hwnd, _, _, _, _) => Guard(() =>
        {
            Native.GetWindowThreadProcessId(hwnd, out int pid);
            Inspect(hwnd, pid, true);
            _idle.WindowChanged();
        });
        _hook = Native.SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _callback, 0, 0, WINEVENT_SKIPOWNPROCESS);
        if (_hook == 0) throw new InvalidOperationException("Impossible de s'abonner aux changements de fenêtre.");
    }

    static void Guard(Action a) { try { a(); } catch (Exception e) { Log.Error(e); } }

    public void ReloadKnownGames()
    {
        var games = Database.Games();
        _classifier = new GameClassifier(games, Database.GameFolders);
        _notGames.Clear();
        foreach (var r in _running.Values.ToList())
        {
            var g = games.Find(x => x.Id == r.Game.Id);
            if (g is null or { Ignored: true }) Abandon(r);
            else r.Game = g;
        }
        UpdateIdleMonitor();
    }

    /// <summary>Surveille l'activité si l'option est activée et qu'un jeu tourne.</summary>
    public void UpdateIdleMonitor()
    {
        if (_running.Count > 0 && Database.DetectIdle) _idle.Start(Database.IdleMinutes * 60);
        else _idle.Stop();
    }

    void OnIdle(double since, bool background)
    {
        Running? shown = null;
        foreach (var r in _running.Values.Where(r => r.Grace == null))
        {
            r.PauseStart = Math.Max(since, r.ClockStart);
            shown = r;
        }
        if (shown == null) return;
        IdleStarted?.Invoke(shown.Game, shown.Window, background);
        Save();
        Signals.Post(Signals.DataChanged);
    }

    void OnBack()
    {
        double longest = 0;
        foreach (var r in _running.Values)
        {
            if (r.PauseStart is not { } start) continue;
            r.LastPause = Native.AwakeSeconds() - start;
            r.Idle += r.LastPause;
            r.PauseStart = null;
            if (r.Grace == null) longest = Math.Max(longest, r.LastPause);
        }
        IdleEnded?.Invoke((long)longest);
        if (longest == 0) return;
        Save();
        Signals.Post(Signals.DataChanged);
    }

    /// <summary>Le joueur dit qu'il n'était pas inactif : la dernière pause est rendue au temps de jeu.</summary>
    public void CountLastPause()
    {
        _idle.MarkActive();
        foreach (var r in _running.Values.Where(r => r.Grace == null))
        {
            r.Idle -= r.LastPause;
            r.LastPause = 0;
        }
        Save();
        Signals.Post(Signals.DataChanged);
    }

    /// <summary>Programmes ouverts qui ne sont pas reconnus comme des jeux.</summary>
    public List<(string Title, string Path, int Pid)> UntrackedApps() =>
        [.. from w in Native.VisibleWindows()
            where w.Pid != Environment.ProcessId && !IsTracked(w.Pid)
            let path = Native.ProcessPath(w.Pid)
            where path != null && !GameClassifier.IsSystem(path) && path != Environment.ProcessPath
            select (Native.WindowTitle(w.Hwnd), path, w.Pid)];

    bool IsTracked(int pid) => _running.Values.Any(r => r.Processes.ContainsKey(pid));

    /// <summary>L'utilisateur désigne un programme ouvert comme un jeu : il est suivi depuis son lancement.</summary>
    public void AddManually(string path, int pid, nint window = 0)
    {
        // Le programme a pu se fermer entre la question et la réponse, et Windows réutiliser son numéro.
        bool alive = Native.ProcessPath(pid) == path;
        var game = Database.Upsert(_classifier.IdentifyManual(path, alive ? pid : 0));
        Database.SetIgnored(game.Id, false);
        Database.ForgetAskedApp(GameClassifier.Describe(path, alive ? pid : 0).Key);
        ReloadKnownGames();
        if (alive) Inspect(window, pid, false);
        Signals.Post(Signals.DataChanged);
    }

    /// <param name="launched">Vrai si la fenêtre vient de passer au premier plan (et non lors du relevé initial).</param>
    void Inspect(nint hwnd, int pid, bool launched)
    {
        if (_disposed || pid == 0 || pid == Environment.ProcessId || IsTracked(pid)) return;
        if (Native.ProcessPath(pid) is not { } path || GameClassifier.IsSystem(path)) return;

        // Les .jar partagent le même java.exe : pas de cache pour eux.
        if (!GameClassifier.IsJava(path) && _notGames.TryGetValue(path, out var until) && DateTime.UtcNow < until) return;

        if (_classifier.Identify(path, pid) is { } id)
        {
            if (!_classifier.IsIgnored(id.Key)) Attach(id, hwnd, pid);
            return;
        }
        _notGames[path] = DateTime.UtcNow + NegativeCache;
        if (!launched || GameClassifier.IsKnownSoftware(path)) return;
        if (Native.StartTimeUtc(pid) is not { } start || DateTime.UtcNow - start > TimeSpan.FromMinutes(1)) return;

        // Windows peut mettre quelques secondes à inscrire un nouveau jeu dans sa liste :
        // on vérifie une seconde fois avant de poser la question.
        var t = new Timer { Interval = 8_000 };
        t.Tick += (_, _) =>
        {
            t.Dispose();
            Guard(() =>
            {
                if (_disposed || Native.ProcessPath(pid) != path) return;
                _notGames.Remove(path);
                Inspect(hwnd, pid, false);
                if (!IsTracked(pid)) AskIfGame(path, pid, hwnd);
            });
        };
        t.Start();
    }

    void AskIfGame(string path, int pid, nint hwnd)
    {
        if (!Database.AskUnknown || _classifier.Identify(path, pid) != null) return; // non nul : jeu ignoré
        var (key, name, jar) = GameClassifier.Describe(path, pid);
        if (jar == null && GameClassifier.IsJava(path)) return; // rien ne distingue ce programme d'un autre programme Java
        if (Database.FindAskedApp(key) is { } seen && (seen.NotGame || seen.Asks >= MaxAsks)) return;
        if (!_askedNow.Add(key)) return; // question déjà affichée
        Database.CountAsk(key, name, jar ?? path);
        UnknownLaunched?.Invoke(new UnknownApp(key, name, path, pid, hwnd));
    }

    /// <summary>Réponse à « est-ce un jeu ? » ; null si la notification a expiré sans réponse.</summary>
    public void Answer(UnknownApp app, bool? isGame)
    {
        _askedNow.Remove(app.Key);
        if (isGame == true) AddManually(app.Path, app.Pid, app.Window);
        else if (isGame == false)
        {
            Database.MarkNotGame(app.Key);
            Signals.Post(Signals.DataChanged);
        }
    }

    void Attach(GameIdentity id, nint hwnd, int pid)
    {
        nint handle = Native.OpenForTracking(pid, out bool canWait);
        if (handle == 0) return;
        if (!_running.TryGetValue(id.Key, out var run))
        {
            try { run = Begin(id, Native.StartTimeUtc(handle), hwnd); }
            catch { Native.CloseHandle(handle); throw; }
            _running[id.Key] = run;
            _save.Start();
            if (_idle.Idle) run.PauseStart = run.ClockStart;
            UpdateIdleMonitor();
        }
        else
        {
            run.Grace?.Dispose();
            run.Grace = null;
            run.Window = hwnd;
        }

        var w = new Watched { Handle = handle };
        run.Processes[pid] = w;
        if (canWait)
        {
            w.Wait = new ProcessWait(handle);
            w.Registration = ThreadPool.RegisterWaitForSingleObject(w.Wait,
                (_, _) => _main.Post(_ => Guard(() => OnExit(run, pid, w)), null), null, Timeout.Infinite, true);
        }
        else _poll.Start();
    }

    Running Begin(GameIdentity id, DateTime processStart, nint hwnd)
    {
        var now = DateTime.UtcNow;
        var game = Database.Upsert(id);
        var run = new Running { Game = game, ClockStart = Native.AwakeSeconds(), Window = hwnd };

        // L'agent a été relancé pendant la partie : on reprend la même session.
        if (_orphans.Find(s => s.GameId == game.Id && processStart <= s.EndUtc.AddSeconds(5)) is { } o)
        {
            _orphans.Remove(o);
            run.SessionId = o.Id;
            run.StartUtc = o.StartUtc;
            double gap = Math.Max(0, (now - o.EndUtc).TotalSeconds);
            run.Idle = o.IdleSeconds + (o.Paused ? gap : 0);
            run.BaseSeconds = o.Seconds + o.IdleSeconds + gap;
            return run;
        }
        run.StartUtc = processStart < now ? processStart : now;
        run.BaseSeconds = (now - run.StartUtc).TotalSeconds;
        run.SessionId = Database.StartSession(game.Id, run.StartUtc, run.Seconds);
        Signals.Post(Signals.DataChanged);
        Started?.Invoke(game, hwnd);
        return run;
    }

    void OnExit(Running run, int pid, Watched w)
    {
        if (!run.Processes.TryGetValue(pid, out var current) || current != w) return;
        Release(w);
        run.Processes.Remove(pid);
        if (run.Processes.Count > 0) return;

        run.EndUtc = DateTime.UtcNow;
        run.FinalSeconds = run.Seconds;
        run.FinalIdle = run.IdleSeconds;
        // Beaucoup de jeux démarrent par un petit programme qui lance le vrai : on attend un éventuel relais.
        run.Grace = new Timer { Interval = run.FinalSeconds < MinSessionSeconds ? 30_000 : 4_000 };
        run.Grace.Tick += (_, _) => Guard(() => Finish(run));
        run.Grace.Start();
    }

    void Finish(Running run)
    {
        run.Grace?.Dispose(); // Grace reste non nul : la durée est figée
        Remove(run);
        bool kept = Close(run.SessionId, run.Game.Id, run.EndUtc, run.FinalSeconds, run.FinalIdle);
        Signals.Post(Signals.DataChanged);
        if (kept) Ended?.Invoke(run.Game, run.SessionId, run.FinalSeconds, run.Window);
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
    }

    /// <summary>Termine une session ; celles de moins d'une minute (lancement raté, mauvaise manip) sont oubliées.</summary>
    static bool Close(long sessionId, long gameId, DateTime endUtc, long seconds, long idleSeconds)
    {
        if (seconds + idleSeconds >= MinSessionSeconds)
        {
            Database.UpdateSession(sessionId, endUtc, seconds, idleSeconds, false);
            return true;
        }
        Database.DeleteSession(sessionId);
        Database.DropGameIfUnused(gameId);
        return false;
    }

    /// <summary>L'utilisateur a ignoré le jeu en cours de partie : le temps déjà joué est conservé.</summary>
    void Abandon(Running run)
    {
        long seconds = run.Seconds, idle = run.IdleSeconds;
        run.Grace?.Dispose();
        foreach (var w in run.Processes.Values) Release(w);
        run.Processes.Clear();
        Remove(run);
        Close(run.SessionId, run.Game.Id, DateTime.UtcNow, seconds, idle);
    }

    void Remove(Running run)
    {
        _running.Remove(run.Game.Key);
        if (_running.Count == 0) { _save.Stop(); _poll.Stop(); _idle.Stop(); }
    }

    static void Release(Watched w)
    {
        w.Registration?.Unregister(null);
        w.Wait?.Dispose();
        Native.CloseHandle(w.Handle);
    }

    void PollUnwaitable()
    {
        foreach (var run in _running.Values.ToList())
            foreach (var (pid, w) in run.Processes.ToList())
                if (w.Wait == null && Native.HasExited(w.Handle)) OnExit(run, pid, w);
    }

    /// <summary>Sauvegarde les parties en cours (chaque minute, et à l'arrêt de Windows ou de l'agent).</summary>
    public void Save()
    {
        foreach (var r in _running.Values)
            Database.UpdateSession(r.SessionId, r.Grace == null ? DateTime.UtcNow : r.EndUtc, r.Seconds, r.IdleSeconds, true, r.PauseStart != null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Native.UnhookWinEvent(_hook);
        Guard(Save); // sessions laissées ouvertes : reprises ou clôturées au prochain démarrage
        _idle.Dispose();
        _save.Dispose();
        _poll.Dispose();
    }
}
