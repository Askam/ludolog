using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Ludolog.Core;

/// <summary>
/// Décide si un programme est un jeu, et lequel, à partir de son chemin, de sa ligne de commande
/// et des bibliothèques installées (Steam, Epic, GOG, Xbox, liste de jeux de Windows).
/// </summary>
class GameClassifier
{
    // Programmes qui accompagnent les jeux sans en être.
    static readonly string[] DeniedFragments =
        ["launcher", "crashhandler", "crashreport", "crashpad", "crashsender", "setup", "unins", "redist", "install", "updater",
         "easyanticheat", "battleye", "beservice", "start_protected_game", "webhelper", "cefprocess", "subprocess",
         "unrealeditor", "ue4editor", "godot", "battle.net", "riotclient", "riot client"];
    static readonly HashSet<string> DeniedNames = new(StringComparer.OrdinalIgnoreCase)
        { "steam", "steamservice", "agent", "eadesktop", "origin", "ubisoftconnect", "upc", "uplay", "galaxyclient", "playnite.desktopapp",
          "unity", "unity hub", "vrserver", "vrmonitor", "vrcompositor", "chrome", "firefox", "msedge", "msedgewebview2", "opera", "brave",
          "discord", "whatsapp.root", "spotify", "slack", "ms-teams", "code", "devenv", "idea64", "rider64", "obs64", "vlc", "explorer",
          "winrar", "7zfm", "notepad", "notepad++", "cmd", "powershell", "pwsh", "windowsterminal", "nvidia overlay", "nvidia app",
          "winword", "excel", "powerpnt", "outlook", "onenote", "acrobat", "acrord32", "blender", "photoshop", "ludolog" };
    // Outils distribués par Steam : redistribuables, Wallpaper Engine, SteamVR, Soundpad, Blender, OBS.
    static readonly HashSet<long> DeniedSteamApps = [228980, 431960, 250820, 629520, 365670, 1905180];
    static readonly HashSet<string> Emulators = new(StringComparer.OrdinalIgnoreCase)
        { "dolphin", "pcsx2", "pcsx2-qt", "rpcs3", "retroarch", "cemu", "ryujinx", "duckstation-qt-x64-releaseltcg", "ppssppwindows64", "xemu", "xenia", "melonds", "mgba" };
    // Dossiers d'installation connus : le sous-dossier direct est le jeu.
    static readonly HashSet<string> Containers = new(StringComparer.OrdinalIgnoreCase)
        { "Riot Games", "XboxGames", "GOG Games", "Epic Games", "EA Games", "Origin Games" };
    // Sous-dossiers de rangement fréquents dans un dossier de jeux.
    static readonly HashSet<string> SubContainers = new(Containers, StringComparer.OrdinalIgnoreCase)
        { "VR", "GamePass", "Epic", "Steam", "GOG", "Xbox", "Jeu", "Jeux", "Games" };

    static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\";

    readonly string[] _folders;
    readonly Dictionary<string, Game> _known;

    public GameClassifier(IEnumerable<Game> known, string[] gameFolders)
    {
        _known = known.ToDictionary(g => g.Key);
        _folders = gameFolders;
    }

    public bool IsIgnored(string key) => _known.TryGetValue(key, out var g) && g.Ignored;

    public static bool IsSystem(string path) => path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase);

    /// <summary>Logiciel courant ou utilitaire de jeu, pour lequel il est inutile de poser la question.</summary>
    public static bool IsKnownSoftware(string path)
    {
        string exe = Path.GetFileNameWithoutExtension(path);
        return IsSystem(path) || DeniedNames.Contains(exe) || DeniedFragments.Any(f => exe.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    public GameIdentity? Identify(string path, int pid = 0)
    {
        // 1. Choix explicite de l'utilisateur
        if (_known.TryGetValue(ExeKey(path), out var chosen)) return new(chosen.Key, chosen.Name, path, chosen.Source);
        if (IsKnownSoftware(path)) return null;

        // 2. Bibliothèques
        if (path.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)) return FromSteam(path);
        if (FromEpic(path, out var epic)) return epic;
        if (FromGog(path) is { } gog) return gog;

        // 3. Java : c'est le .jar qui compte, pas java.exe
        if (IsJava(path)) return pid == 0 ? null : FromJava(path, Native.CommandLine(pid));

        // 4. Dossiers de jeux
        if (FromFolders(path) is { } folder) return folder;

        // 5. Jeux reconnus par Windows, puis moteurs de jeu et émulateurs
        string exe = Path.GetFileNameWithoutExtension(path);
        if (InWindowsGameList(path)) return FromExe(path, "windows");
        if (Emulators.Contains(exe) || LooksLikeGameEngine(path, exe)) return FromExe(path, "engine");
        return null;
    }

    /// <summary>Identité d'un programme désigné comme jeu par l'utilisateur.</summary>
    public GameIdentity IdentifyManual(string path, int pid = 0)
    {
        if (Identify(path, pid) is { } known) return known;
        if (Describe(path, pid) is { Jar: { } jar } d) return new(JarKey(jar), d.Name, jar, "manual");
        return new(ExeKey(path), DisplayName(path), path, "manual");
    }

    /// <summary>Nom et clé stable d'un logiciel inconnu (la clé ignore les numéros de version du chemin).</summary>
    public static (string Key, string Name, string? Jar) Describe(string path, int pid)
    {
        string? jar = path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? path
            : IsJava(path) && pid != 0 ? JarOf(Native.CommandLine(pid)) : null;
        if (jar != null) return (JarKey(jar), Path.GetFileNameWithoutExtension(jar), jar);
        return (Regex.Replace(ExeKey(path), @"\d+(\.\d+)+", "*"), DisplayName(path), null);
    }

    public static bool IsJava(string path) => Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is "java" or "javaw";
    static string ExeKey(string path) => "exe:" + path.ToLowerInvariant();
    static string JarKey(string jar) => "jar:" + Path.GetFileName(jar).ToLowerInvariant();

    // ---- Steam
    static GameIdentity? FromSteam(string path)
    {
        const string marker = @"\steamapps\common\";
        int start = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase) + marker.Length;
        int end = path.IndexOf('\\', start);
        if (end < 0) return null;
        string dir = path[start..end];
        string steamapps = path[..(start - @"\common\".Length)];
        if (Directory.Exists(steamapps))
            foreach (var file in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                string text;
                try { text = File.ReadAllText(file); } catch (IOException) { continue; }
                if (!dir.Equals(Vdf(text, "installdir"), StringComparison.OrdinalIgnoreCase)) continue;
                if (!long.TryParse(Vdf(text, "appid"), out long appid)) continue;
                if (DeniedSteamApps.Contains(appid)) return null;
                return new($"steam:{appid}", Clean(Vdf(text, "name") ?? dir), path, "steam", appid);
            }
        return new("dir:" + path[..end].ToLowerInvariant(), dir, path, "steam");
    }
    static string? Vdf(string text, string key) =>
        Regex.Match(text, $"\"{key}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : null;

    // ---- Epic : renvoie vrai avec game=null pour les outils (Unreal Engine…)
    static bool FromEpic(string path, out GameIdentity? game)
    {
        game = null;
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir)) return false;
        bool tool = false;
        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                var r = json.RootElement;
                string location = (r.GetProperty("InstallLocation").GetString() ?? "").Replace('/', '\\').TrimEnd('\\') + "\\";
                if (location.Length < 4 || !path.StartsWith(location, StringComparison.OrdinalIgnoreCase)) continue;
                if (r.GetProperty("AppCategories").EnumerateArray().Any(c => c.GetString() == "games"))
                {
                    game = new("epic:" + r.GetProperty("AppName").GetString(), Clean(r.GetProperty("DisplayName").GetString() ?? ""), path, "epic");
                    return true;
                }
                tool = true;
            }
            catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return tool;
    }

    // ---- GOG
    static GameIdentity? FromGog(string path)
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (root == null) return null;
        foreach (var id in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(id);
            if (k?.GetValue("path") is string p && p.Length > 3 && k.GetValue("gameName") is string name
                && path.StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return new("gog:" + id, Clean(name), path, "gog");
        }
        return null;
    }

    // ---- Java
    GameIdentity? FromJava(string java, string[] args)
    {
        string all = string.Join(' ', args).Replace('\\', '/').ToLowerInvariant();
        string? jar = JarOf(args);
        if (jar != null && _known.TryGetValue(JarKey(jar), out var chosen)) return new(chosen.Key, chosen.Name, jar, chosen.Source);

        bool server = all.Contains("minecraft.server") || all.Contains("nogui") || all.Contains("bundler.main");
        if (!server && (all.Contains("net.minecraft.") || all.Contains("net.fabricmc.loader") || all.Contains("cpw.mods.")
            || all.Contains("org.prismlauncher.entrypoint") || all.Contains("org.multimc.entrypoint") || all.Contains("/.minecraft/")))
            return new("minecraft", "Minecraft", java, "java");

        if (jar == null || jar.Contains("launcher", StringComparison.OrdinalIgnoreCase)) return null;
        bool isGame = all.Contains("lwjgl") || all.Contains("libgdx")
            || _folders.Any(f => jar.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            || JarBundlesGameLibrary(jar);
        return isGame ? new(JarKey(jar), Path.GetFileNameWithoutExtension(jar), jar, "java") : null;
    }
    static string? JarOf(string[] args)
    {
        int i = Array.IndexOf(args, "-jar");
        return i >= 0 && i + 1 < args.Length ? args[i + 1].Replace('/', '\\') : null;
    }
    static bool JarBundlesGameLibrary(string jar)
    {
        if (!Path.IsPathFullyQualified(jar) || !File.Exists(jar)) return false;
        try
        {
            using var zip = ZipFile.OpenRead(jar);
            return zip.Entries.Any(e => e.FullName.StartsWith("org/lwjgl/") || e.FullName.StartsWith("com/badlogic/gdx/")
                || e.FullName.StartsWith("com/jme3/"));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    // ---- Dossiers
    GameIdentity? FromFolders(string path)
    {
        foreach (var f in _folders)
        {
            string root = f.TrimEnd('\\') + "\\";
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return Below(path, root.Length);
        }
        for (int start = path.IndexOf('\\') + 1; path.IndexOf('\\', start) is var end and >= 0; start = end + 1)
            if (Containers.Contains(path[start..end])) return Below(path, end + 1);
        return null;

        static GameIdentity Below(string path, int start)
        {
            for (; path.IndexOf('\\', start) is var end and >= 0; start = end + 1)
            {
                string name = path[start..end];
                if (!SubContainers.Contains(name)) return new("dir:" + path[..end].ToLowerInvariant(), Clean(name), path, "folder");
            }
            return FromExe(path, "folder");
        }
    }

    // ---- Windows tient sa propre liste de jeux (Game Bar / mode Jeu)
    static bool InWindowsGameList(string path)
    {
        using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
        if (root == null) return false;
        foreach (var name in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(name);
            if (path.Equals(k?.GetValue("MatchedExeFullPath") as string, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    static bool LooksLikeGameEngine(string path, string exe)
    {
        string dir = Path.GetDirectoryName(path)!;
        bool Has(string file) => File.Exists(Path.Combine(dir, file));
        return exe.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase)                // Unreal
            || Has("UnityPlayer.dll")                                                              // Unity
            || Has(exe + ".pck")                                                                   // Godot
            || Has("data.win")                                                                     // GameMaker
            || Has(@"js\rpg_core.js") || Has(@"www\js\rpg_core.js") || Has(@"js\rmmz_core.js")     // RPG Maker
            || Directory.Exists(Path.Combine(dir, "renpy"))                                        // Ren'Py
            || Has("steam_api64.dll") || Has("steam_api.dll");
    }

    static GameIdentity FromExe(string path, string source)
    {
        // Jeu du Microsoft Store : le dossier contient le numéro de version, exclu de l'identité.
        if (Regex.Match(path, @"\\WindowsApps\\([^\\_]+)_[^\\]*__([^\\]+)\\", RegexOptions.IgnoreCase) is { Success: true } appx)
            return new($"appx:{appx.Groups[1].Value}_{appx.Groups[2].Value}".ToLowerInvariant(),
                ProductName(path) ?? appx.Groups[1].Value.Split('.')[^1], path, source);

        // Unreal : <Jeu>\<Projet>\Binaries\Win64\x.exe
        if (Regex.Match(path, @"^(.+\\([^\\]+))\\[^\\]+\\Binaries\\Win(64|GDK)\\[^\\]+$", RegexOptions.IgnoreCase) is { Success: true } ue)
            return new("dir:" + ue.Groups[1].Value.ToLowerInvariant(), Clean(ue.Groups[2].Value), path, source);

        return new(ExeKey(path), DisplayName(path), path, source);
    }

    static string DisplayName(string path) => ProductName(path) ?? Path.GetFileNameWithoutExtension(path);

    static string? ProductName(string path)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            foreach (var n in new[] { v.ProductName, v.FileDescription })
                if (Clean(n ?? "") is { Length: > 1 } name && !name.Contains("Unreal", StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) && name != "BootstrapPackagedGame") return name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    static string Clean(string name) => Regex.Replace(Regex.Replace(name, "[®™©\0]", " "), @"\s+", " ").Trim();
}
