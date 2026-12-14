using System.Diagnostics;
using Ludolog.Core;
using Timer = System.Windows.Forms.Timer;

namespace Ludolog.Agent;

/// <summary>
/// Détecte que le joueur ne joue plus : ni clavier, ni souris, ni manette dans le jeu depuis un certain temps.
/// Le clavier et la souris ne comptent que si le jeu est la fenêtre active ; une manette compte toujours.
/// Windows donne l'heure de la dernière entrée clavier ou souris, sans dire laquelle : aucune touche n'est lue.
/// Ne tourne que pendant une partie, si l'option est activée.
/// Les heures sont en secondes hors mise en veille (Native.AwakeSeconds), comme la durée des parties.
/// </summary>
sealed class IdleMonitor : IDisposable
{
    /// <summary>Délai entre deux vérifications, et silence du clavier et de la souris avant d'écouter les manettes.</summary>
    const double CheckSeconds = 20;

    readonly Timer _timer = new();
    readonly Func<bool> _gameInFront;
    Controllers? _controllers;
    double _threshold, _last, _lastCheck;
    uint _lastTick;
    bool _running, _wasInFront;

    public bool Idle { get; private set; }

    /// <summary>Inactivité atteinte ; donne l'heure de la dernière action, et vrai si le jeu est en arrière-plan.</summary>
    public event Action<double, bool>? Left;
    public event Action? Back;

    public IdleMonitor(Func<bool> gameInFront)
    {
        _gameInFront = gameInFront;
        _timer.Tick += (_, _) =>
        {
            try { Check(); }
            catch (Exception e) { Log.Error(e); }
        };
    }

    /// <summary>Démarre, ou change seulement le délai si la surveillance est déjà en cours.</summary>
    public void Start(double thresholdSeconds)
    {
        _threshold = thresholdSeconds;
        if (_running) return;
        _running = true;
        _lastTick = Native.LastInputTick();
        _last = _lastCheck = Native.AwakeSeconds();
        _wasInFront = _gameInFront();
        _controllers = new Controllers();
        _controllers.Used += MarkActive;
        Schedule(CheckSeconds);
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _timer.Stop();
        _controllers!.Dispose();
        _controllers = null;
        EndIdle();
    }

    /// <summary>Le joueur est là : il l'a dit, ou vient d'agir.</summary>
    public void MarkActive()
    {
        if (!_running) return;
        _last = Native.AwakeSeconds();
        _controllers!.Listen(false); // une manette en cours d'utilisation n'est réécoutée qu'à la prochaine vérification
        Schedule(CheckSeconds);
        EndIdle();
    }

    /// <summary>La fenêtre active a changé.</summary>
    public void WindowChanged()
    {
        if (_running && _gameInFront() != _wasInFront) Check();
    }

    void EndIdle()
    {
        if (!Idle) return;
        Idle = false;
        Back?.Invoke();
    }

    void Check()
    {
        double now = Native.AwakeSeconds();
        uint tick = Native.LastInputTick();
        bool inFront = _gameInFront();
        // L'action qui fait quitter le jeu, ou y revenir, compte aussi.
        bool counts = tick != _lastTick && (inFront || _wasInFront);
        _lastTick = tick;
        _wasInFront = inFront;
        if (counts)
        {
            // L'horloge de Windows compte aussi la veille : l'action ne peut pas dater d'avant la vérification précédente.
            _last = Math.Max(_last, Math.Max(_lastCheck, now - (Native.GetTickCount() - tick) / 1000.0));
            if (Idle) MarkActive();
        }
        _lastCheck = now;
        if (Idle) return;

        double silence = now - _last;
        if (silence >= _threshold)
        {
            if (InVr()) { MarkActive(); return; }
            _controllers!.Listen(true);
            Schedule(1);
            Idle = true;
            Left?.Invoke(_last, !inFront);
            return;
        }
        _controllers!.Listen(silence >= CheckSeconds - 1);
        Schedule(Math.Min(CheckSeconds, _threshold - silence));
    }

    void Schedule(double seconds)
    {
        _timer.Stop();
        _timer.Interval = Math.Max(100, (int)(seconds * 1000));
        _timer.Start();
    }

    /// <summary>Les manettes de réalité virtuelle sont invisibles pour Windows : tant qu'un casque sert, on ne conclut rien.</summary>
    static bool InVr()
    {
        foreach (var name in new[] { "vrserver", "OculusDash" }) // SteamVR, Meta Link
        {
            var found = Process.GetProcessesByName(name);
            foreach (var p in found) p.Dispose();
            if (found.Length > 0) return true;
        }
        return false;
    }

    public void Dispose()
    {
        Left = null;
        Back = null;
        Stop();
        _timer.Dispose();
    }
}
