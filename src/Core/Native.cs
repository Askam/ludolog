using System.Runtime.InteropServices;

namespace Ludolog.Core;

static unsafe class Native
{
    public const nint HWND_BROADCAST = 0xFFFF;
    const uint QUERY_LIMITED = 0x1000, SYNCHRONIZE = 0x100000;

    public delegate void WinEventProc(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time);
    public delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32")] public static extern nint SetWinEventHook(uint min, uint max, nint mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32")] static extern bool EnumWindows(EnumWindowsProc proc, nint lParam);
    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint hwnd, char* text, int max);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool PostMessage(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32")] public static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, out nint icon, nint id, uint n, uint flags);
    [DllImport("user32")] public static extern bool DestroyIcon(nint icon);
    [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    [DllImport("kernel32")] static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] public static extern bool CloseHandle(nint h);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint h, uint flags, char* name, ref int size);
    [DllImport("kernel32")] static extern bool GetProcessTimes(nint h, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32")] static extern bool GetExitCodeProcess(nint h, out uint code);
    [DllImport("kernel32")] static extern bool QueryUnbiasedInterruptTime(out ulong time);
    [DllImport("ntdll")] static extern int NtQueryInformationProcess(nint h, int cls, void* info, int len, out int ret);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern char** CommandLineToArgvW(string cmd, out int argc);
    [DllImport("kernel32")] static extern nint LocalFree(nint p);

    [StructLayout(LayoutKind.Sequential)]
    public struct RawInputDevice { public ushort Page, Usage; public uint Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size, Tick; }

    [DllImport("user32")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("kernel32")] public static extern uint GetTickCount();
    [DllImport("user32", SetLastError = true)] public static extern bool RegisterRawInputDevices(RawInputDevice* devices, uint count, uint size);
    [DllImport("user32")] public static extern uint GetRawInputData(nint input, uint command, void* data, ref uint size, uint headerSize);
    [DllImport("user32")] public static extern uint GetRawInputDeviceInfoW(nint device, uint command, void* data, ref uint size);

    public const int HidSuccess = 0x00110000;
    [DllImport("hid")] public static extern int HidP_GetCaps(void* description, ushort* caps);
    [DllImport("hid")] public static extern int HidP_GetButtonCaps(int type, void* caps, ref ushort count, void* description);
    [DllImport("hid")] public static extern int HidP_GetValueCaps(int type, void* caps, ref ushort count, void* description);
    [DllImport("hid")] public static extern int HidP_GetData(int type, void* data, ref uint count, void* description, void* report, uint length);

    /// <summary>Heure (GetTickCount) de la dernière action au clavier ou à la souris, tous programmes confondus.</summary>
    public static uint LastInputTick()
    {
        var info = new LastInput { Size = 8 };
        GetLastInputInfo(ref info);
        return info.Tick;
    }

    /// <summary>Secondes écoulées depuis le démarrage, hors mise en veille du PC.</summary>
    public static double AwakeSeconds()
    {
        QueryUnbiasedInterruptTime(out ulong t);
        return t / 1e7;
    }

    /// <summary>
    /// Ouvre un processus avec les droits minimaux (aucune lecture de sa mémoire : neutre pour les anti-triche).
    /// canWait est faux si Windows refuse de nous prévenir de sa fermeture.
    /// </summary>
    public static nint OpenForTracking(int pid, out bool canWait)
    {
        nint h = OpenProcess(QUERY_LIMITED | SYNCHRONIZE, false, pid);
        canWait = h != 0;
        return h != 0 ? h : OpenProcess(QUERY_LIMITED, false, pid);
    }

    public static bool HasExited(nint h) => !GetExitCodeProcess(h, out uint code) || code != 259; // STILL_ACTIVE

    public static DateTime StartTimeUtc(nint h) =>
        GetProcessTimes(h, out long c, out _, out _, out _) ? DateTime.FromFileTimeUtc(c) : DateTime.UtcNow;

    public static DateTime? StartTimeUtc(int pid)
    {
        nint h = OpenProcess(QUERY_LIMITED, false, pid);
        if (h == 0) return null;
        try { return StartTimeUtc(h); }
        finally { CloseHandle(h); }
    }

    public static string? ProcessPath(int pid)
    {
        nint h = OpenProcess(QUERY_LIMITED, false, pid);
        if (h == 0) return null;
        try
        {
            char* buffer = stackalloc char[2048];
            int size = 2048;
            return QueryFullProcessImageNameW(h, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    public static string[] CommandLine(int pid)
    {
        nint h = OpenProcess(QUERY_LIMITED, false, pid);
        if (h == 0) return [];
        try
        {
            const int ProcessCommandLineInformation = 60;
            NtQueryInformationProcess(h, ProcessCommandLineInformation, null, 0, out int len);
            if (len <= 0) return [];
            var buffer = new byte[len];
            fixed (byte* p = buffer)
            {
                if (NtQueryInformationProcess(h, ProcessCommandLineInformation, p, len, out _) != 0) return [];
                int chars = *(ushort*)p / 2; // UNICODE_STRING { Length, MaximumLength, Buffer }
                if (chars == 0) return [];
                char** argv = CommandLineToArgvW(new string(*(char**)(p + 8), 0, chars), out int argc);
                if (argv == null) return [];
                var result = new string[argc];
                for (int i = 0; i < argc; i++) result[i] = new string(argv[i]);
                LocalFree((nint)argv);
                return result;
            }
        }
        finally { CloseHandle(h); }
    }

    public static string WindowTitle(nint hwnd)
    {
        char* buffer = stackalloc char[256];
        return new string(buffer, 0, GetWindowTextW(hwnd, buffer, 256));
    }

    /// <summary>Fenêtres principales visibles, une par processus.</summary>
    public static List<(nint Hwnd, int Pid)> VisibleWindows()
    {
        var seen = new HashSet<int>();
        var list = new List<(nint, int)>();
        EnumWindows((hwnd, _) =>
        {
            const uint GW_OWNER = 4;
            if (IsWindowVisible(hwnd) && GetWindow(hwnd, GW_OWNER) == 0 && WindowTitle(hwnd).Length > 0)
            {
                GetWindowThreadProcessId(hwnd, out int pid);
                if (seen.Add(pid)) list.Add((hwnd, pid));
            }
            return true;
        }, 0);
        return list;
    }

    /// <summary>Icône d'un exécutable (0 si absente) ; à libérer avec DestroyIcon.</summary>
    public static nint ExtractIcon(string file, int size) =>
        PrivateExtractIcons(file, 0, size, size, out nint icon, 0, 1, 0) is > 0 and < uint.MaxValue ? icon : 0;
}
