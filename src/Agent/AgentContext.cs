using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Ludolog.Core;

namespace Ludolog.Agent;

/// <summary>Icône de la zone de notification, menu et notifications.</summary>
sealed class AgentContext : ApplicationContext
{
    readonly NotifyIcon _tray;
    readonly SessionTracker _tracker;
    readonly SignalWindow _signals;
    Toast? _idleToast;
    Action? _showIdle; // réaffiche la notification d'inactivité si elle a disparu

    public static void Run()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => Log.Error(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) Log.Error(x); };
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        // Données sur un disque pas encore branché : on attend son retour (la fenêtre propose aussi d'en changer).
        while (!Database.Available) if (Quit.Wait(15_000)) return;
        Application.Run(new AgentContext());
    }

    AgentContext()
    {
        Database.Initialize();
        _tracker = new SessionTracker();
        _tracker.Started += OnStarted;
        _tracker.Ended += OnEnded;
        _tracker.UnknownLaunched += app => Toast.ShowQuestion(app.Name, app.Path, app.Window, answer => _tracker.Answer(app, answer));
        _tracker.IdleStarted += (game, window, background) =>
        {
            _idleToast?.Close();
            Show();
            _showIdle = background ? Show : null;

            void Show()
            {
                var toast = _idleToast = Toast.ShowIdle(game, window, background, _tracker.CountLastPause);
                toast.FormClosed += (_, _) => { if (_idleToast == toast) _idleToast = null; };
            }
        };
        _tracker.IdleEnded += seconds =>
        {
            if (seconds == 0) _idleToast?.Close();
            else
            {
                if (_idleToast == null) _showIdle?.Invoke();
                _idleToast?.ShowReturn(seconds);
            }
            _showIdle = null;
        };
        _signals = new SignalWindow(this);
        var ui = SynchronizationContext.Current!;
        Quit.Listen(() => ui.Post(_ => ExitThread(), null));

        using var ico = typeof(AgentContext).Assembly.GetManifestResourceStream("ludolog.ico")!;
        var menu = new ContextMenuStrip();
        menu.Items.Add("…"); // un menu vide ne s'ouvre pas
        menu.Opening += (_, _) => Fill(menu);
        _tray = new NotifyIcon { Icon = new Icon(ico, SystemInformation.SmallIconSize), Text = "Ludolog", ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Launch.Ui(); };
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
    }

    void Fill(ContextMenuStrip menu)
    {
        while (menu.Items.Count > 0) menu.Items[0].Dispose();
        foreach (var (name, seconds) in _tracker.Current)
            menu.Items.Add(new ToolStripMenuItem($"En cours : {Escape(name)} ({Format.Duration(seconds)})") { Enabled = false });
        if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Ouvrir Ludolog", null, (_, _) => Launch.Ui());

        var follow = new ToolStripMenuItem("Suivre une application ouverte");
        foreach (var (title, path, pid) in _tracker.UntrackedApps())
        {
            string label = title.Length > 45 ? title[..45] + "…" : title;
            follow.DropDownItems.Add($"{Escape(label)}  ({Path.GetFileName(path)})", null, (_, _) => _tracker.AddManually(path, pid));
        }
        follow.Enabled = follow.DropDownItems.Count > 0;
        menu.Items.Add(follow);
        menu.Items.Add(new ToolStripSeparator());

        Toggle("Notification au lancement", Database.NotifyStart, v => Database.NotifyStart = v);
        Toggle("Notification de fin de partie", Database.NotifyEnd, v => Database.NotifyEnd = v);
        Toggle("Demander pour les logiciels inconnus", Database.AskUnknown, v => Database.AskUnknown = v);
        Toggle("Détecter l'inactivité", Database.DetectIdle, v => { Database.DetectIdle = v; _tracker.UpdateIdleMonitor(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => ExitThread());

        void Toggle(string text, bool value, Action<bool> set) =>
            menu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => { set(!value); Signals.Post(Signals.DataChanged); }) { Checked = value });
    }
    static string Escape(string s) => s.Replace("&", "&&");

    static void OnStarted(Game game, nint window)
    {
        if (Database.NotifyStart) Toast.ShowStart(game, window);
    }

    void OnEnded(Game game, long sessionId, long seconds, nint window)
    {
        _idleToast?.Close();
        if (!Database.NotifyEnd) return;
        Toast.ShowEnd(game, seconds, window, stars =>
        {
            Database.RateSession(sessionId, game.Id, stars);
            Signals.Post(Signals.DataChanged);
        });
    }

    protected override void ExitThreadCore()
    {
        _tracker.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _signals.DestroyHandle();
        base.ExitThreadCore();
    }

    /// <summary>Fenêtre invisible : reçoit les messages de l'interface et l'arrêt de Windows.</summary>
    sealed class SignalWindow : NativeWindow
    {
        readonly AgentContext _owner;
        public SignalWindow(AgentContext owner) { _owner = owner; CreateHandle(new CreateParams { Caption = "Ludolog.Agent" }); }

        protected override void WndProc(ref Message m)
        {
            const int WM_ENDSESSION = 0x16;
            try
            {
                if (m.Msg == (int)Signals.DataChanged && m.LParam != Environment.ProcessId) _owner._tracker.ReloadKnownGames();
                else if (m.Msg == WM_ENDSESSION && m.WParam != 0) _owner._tracker.Save();
            }
            catch (Exception e) { Log.Error(e); }
            base.WndProc(ref m);
        }
    }
}
