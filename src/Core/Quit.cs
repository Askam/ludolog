using System.Diagnostics;

namespace Ludolog.Core;

/// <summary>Arrêt propre de l'agent et de la fenêtre, demandé par l'installateur (Ludolog.exe --quit).</summary>
static class Quit
{
    static readonly EventWaitHandle Requested = new(false, EventResetMode.ManualReset, @"Local\Ludolog.Quit." + AppPaths.InstanceId);

    public static string AgentMutex => @"Local\Ludolog.Agent." + AppPaths.InstanceId;
    public static string UiMutex => @"Local\Ludolog.Ui." + AppPaths.InstanceId;

    /// <summary>Appelle <paramref name="action"/>, sur un autre fil, quand l'arrêt est demandé.</summary>
    public static void Listen(Action action) =>
        ThreadPool.RegisterWaitForSingleObject(Requested, (_, _) => action(), null, Timeout.Infinite, true);

    /// <summary>Attend ; vrai si l'arrêt a été demandé entre-temps.</summary>
    public static bool Wait(int milliseconds) => Requested.WaitOne(milliseconds);

    /// <summary>Demande l'arrêt et attend qu'il soit effectif. 0 si tout est fermé.</summary>
    public static int Run()
    {
        Requested.Set();
        try
        {
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 20_000; Thread.Sleep(100))
                if (!Exists(AgentMutex) && !Exists(UiMutex)) return 0;
            return 1;
        }
        finally { Requested.Reset(); }
    }

    static bool Exists(string mutex)
    {
        if (!Mutex.TryOpenExisting(mutex, out var m)) return false;
        m.Dispose();
        return true;
    }
}
