using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ludolog.Core;

namespace Ludolog.UI;

/// <summary>Export des données : historique en CSV (tableur) ou ensemble des données en JSON.</summary>
static class Export
{
    static readonly JsonSerializerOptions JsonStyle = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Save(string path)
    {
        bool json = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase);
        // Excel ne reconnaît l'UTF-8 d'un CSV que s'il commence par un BOM ; le JSON n'en veut pas.
        File.WriteAllText(path, json ? Json() : Csv(), new UTF8Encoding(!json));
    }

    /// <summary>Une ligne par partie, avec le séparateur et les décimales de Windows pour s'ouvrir directement dans Excel.</summary>
    static string Csv()
    {
        var culture = CultureInfo.CurrentCulture;
        string separator = culture.TextInfo.ListSeparator;
        var text = new StringBuilder();
        Row("Jeu", "Date", "Début", "Fin", "Durée", "Durée (minutes)", "Note de la partie", "Note du jeu", "Favori", "Inactivité non comptée (minutes)");
        foreach (var s in new Library().Sessions)
        {
            long t = s.Seconds;
            Row(Safe(s.Game.Name), Iso(s.Start, "yyyy-MM-dd"), Iso(s.Start, "HH:mm"), s.Playing ? "en cours" : Iso(s.End, "HH:mm"),
                $"{t / 3600:00}:{t / 60 % 60:00}:{t % 60:00}", (t / 60.0).ToString("0.0", culture),
                s.Session.Rating?.ToString() ?? "", s.Game.Game.Rating?.ToString() ?? "", s.Game.Favorite ? "oui" : "non",
                (s.Session.IdleSeconds / 60.0).ToString("0.0", culture));
        }
        return text.ToString();

        void Row(params string[] cells) => text.Append(string.Join(separator, cells.Select(Quote))).Append("\r\n");
        string Quote(string v) => v.Contains(separator) || v.AsSpan().ContainsAny("\"\r\n") ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        static string Iso(DateTime d, string format) => d.ToString(format, CultureInfo.InvariantCulture);
        // Un nom commençant ainsi serait interprété comme une formule.
        static string Safe(string v) => v.Length > 0 && "=+-@".Contains(v[0]) ? "'" + v : v;
    }

    static string Json()
    {
        var sessions = Database.Sessions().ToLookup(s => s.GameId);
        return JsonSerializer.Serialize(new
        {
            exporte_le = DateTimeOffset.Now,
            jeux = Database.Games().OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => new
            {
                nom = g.Name, chemin = g.ExePath, origine = g.Source, steam_appid = g.SteamAppId, note = g.Rating, favori = g.Favorite, ignore = g.Ignored,
                secondes_jouees = sessions[g.Id].Sum(s => s.Seconds),
                parties = sessions[g.Id].Select(s => new
                {
                    debut = new DateTimeOffset(s.StartUtc).ToLocalTime(), fin = s.Open ? (DateTimeOffset?)null : new DateTimeOffset(s.EndUtc).ToLocalTime(),
                    secondes = s.Seconds, secondes_inactives = s.IdleSeconds, note = s.Rating
                })
            }),
            logiciels_ecartes = Database.AskedApps().Where(a => a.NotGame).Select(a => new { nom = a.Name, chemin = a.Path }),
            reglages = new
            {
                notif_lancement = Database.NotifyStart, notif_fin = Database.NotifyEnd, demander_si_inconnu = Database.AskUnknown,
                detecter_inactivite = Database.DetectIdle, minutes_avant_inactivite = Database.IdleMinutes,
                dossiers_de_jeux = Database.GameFolders
            }
        }, JsonStyle);
    }
}
