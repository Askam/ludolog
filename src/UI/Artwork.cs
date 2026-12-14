using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ludolog.Core;
using Microsoft.Win32;

namespace Ludolog.UI;

/// <summary>Jaquettes prises dans le cache local de Steam, sinon icône de l'exécutable. Aucun accès réseau.</summary>
static class Artwork
{
    static readonly Dictionary<long, (ImageSource? Image, bool IsCover)> Cache = [];
    static readonly string? SteamCache = SteamCacheDir();

    static string? SteamCacheDir()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return k?.GetValue("SteamPath") is string p ? Path.Combine(p.Replace('/', '\\'), @"appcache\librarycache") : null;
    }

    public static (ImageSource? Image, bool IsCover) For(Game g)
    {
        if (Cache.TryGetValue(g.Id, out var found)) return found;
        try
        {
            if (g.SteamAppId is { } id && SteamCover(id) is { } file) return Cache[g.Id] = (Load(file), true);
            // Pour un .jar, l'icône serait celle de Java : on garde l'initiale du nom.
            if (g.Source != "java" && File.Exists(g.ExePath)) return Cache[g.Id] = (ExeIcon(g.ExePath), false);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException) { }
        return Cache[g.Id] = (null, false);
    }

    static string? SteamCover(long appid)
    {
        if (SteamCache == null) return null;
        string dir = Path.Combine(SteamCache, appid.ToString());
        if (!Directory.Exists(dir)) return null;
        foreach (var name in new[] { "library_600x900.jpg", "library_capsule.jpg" })
            if (Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault() is { } f) return f;
        return null;
    }

    static BitmapImage Load(string file)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.DecodePixelWidth = 300;
        b.UriSource = new Uri(file);
        b.EndInit();
        b.Freeze();
        return b;
    }

    static ImageSource? ExeIcon(string exe)
    {
        nint h = Native.ExtractIcon(exe, 128);
        if (h == 0) return null;
        try
        {
            var s = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            s.Freeze();
            return s;
        }
        finally { Native.DestroyIcon(h); }
    }
}
