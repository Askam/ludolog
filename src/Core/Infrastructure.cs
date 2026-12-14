using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Ludolog.Core;

static class AppPaths
{
    /// <summary>
    /// Dossier par défaut. Il contient toujours location.txt (si les données sont ailleurs) et error.log.
    /// LUDOLOG_DATA permet d'utiliser un dossier isolé (tests).
    /// </summary>
    public static readonly string BaseDir = Path.GetFullPath(
        Environment.GetEnvironmentVariable("LUDOLOG_DATA") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ludolog"));

    static readonly string LocationFile = Path.Combine(BaseDir, "location.txt");

    /// <summary>Dossier des données. Relu à chaque accès : la fenêtre peut le changer pendant que l'agent tourne.</summary>
    public static string DataDir
    {
        get => File.Exists(LocationFile) && File.ReadAllText(LocationFile).Trim() is { Length: > 0 } custom ? custom : BaseDir;
        set
        {
            Directory.CreateDirectory(BaseDir);
            if (SameFolder(value, BaseDir)) File.Delete(LocationFile);
            else
            {
                // Écriture puis remplacement : le fichier n'est jamais à moitié écrit.
                File.WriteAllText(LocationFile + ".tmp", value);
                File.Move(LocationFile + ".tmp", LocationFile, true);
            }
        }
    }

    public static bool IsCustom => !SameFolder(DataDir, BaseDir);
    public static string DatabaseIn(string dir) => Path.Combine(dir, "ludolog.db");

    public static bool SameFolder(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Distingue les instances de test de la vraie ; ne dépend pas de l'emplacement des données.</summary>
    public static readonly string InstanceId =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(BaseDir.ToLowerInvariant())), 0, 6);
}

/// <summary>Messages Windows échangés entre l'agent et la fenêtre (aucune interrogation périodique).</summary>
static class Signals
{
    public static readonly uint DataChanged = Native.RegisterWindowMessage("Ludolog.DataChanged." + AppPaths.InstanceId);
    public static readonly uint ShowUi = Native.RegisterWindowMessage("Ludolog.ShowUi." + AppPaths.InstanceId);

    public static void Post(uint message) => Native.PostMessage(Native.HWND_BROADCAST, message, 0, Environment.ProcessId);
}

static class Launch
{
    public static void Ui() => Start("--ui");
    static void Start(string arg)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arg) { UseShellExecute = false }); }
        catch (Exception e) { Log.Error(e); }
    }
}

static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Enabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue("Ludolog") is string;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("Ludolog", $"\"{Environment.ProcessPath}\" --background");
            else k.DeleteValue("Ludolog", false);
        }
    }
}

static class Log
{
    public static void Error(Exception e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.BaseDir);
            var file = new FileInfo(Path.Combine(AppPaths.BaseDir, "error.log"));
            if (file.Exists && file.Length > 512 * 1024) file.Delete();
            File.AppendAllText(file.FullName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {e}\n\n");
        }
        catch { /* le journal ne doit jamais faire tomber l'application */ }
    }
}

static class Format
{
    public static string Duration(long seconds)
    {
        long minutes = seconds / 60;
        if (minutes < 1) return seconds <= 0 ? "0 min" : "< 1 min";
        return minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60:00}";
    }
}
