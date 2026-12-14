using System.Runtime.CompilerServices;
using Ludolog.Agent;
using Ludolog.Core;

namespace Ludolog;

/// <summary>
/// Un seul exécutable, deux rôles :
///   Ludolog.exe --background : l'agent (zone de notification), léger, toujours actif ;
///   Ludolog.exe --ui         : la fenêtre, dans un processus à part qui rend sa mémoire à la fermeture ;
///   Ludolog.exe --quit       : ferme les deux (utilisé par l'installateur) ;
///   Ludolog.exe              : démarre l'agent si besoin, et ouvre la fenêtre.
/// </summary>
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--quit")) return Quit.Run();
        if (args.Contains("--ui")) { RunUi(); return 0; }

        using var mutex = new Mutex(true, Quit.AgentMutex, out bool first);
        if (!args.Contains("--background")) Launch.Ui();
        if (first) RunAgent();
        GC.KeepAlive(mutex);
        return 0;
    }

    // Séparés de Main pour que l'agent ne charge jamais WPF, et que la fenêtre ne charge pas WinForms.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunAgent() => AgentContext.Run();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunUi()
    {
        using var mutex = new Mutex(true, Quit.UiMutex, out bool first);
        if (!first)
        {
            Native.AllowSetForegroundWindow(-1);
            Signals.Post(Signals.ShowUi);
            return;
        }
        UI.UiHost.Run();
        GC.KeepAlive(mutex);
    }
}
