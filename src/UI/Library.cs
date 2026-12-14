using System.Windows;
using System.Windows.Media;
using Ludolog.Core;

namespace Ludolog.UI;

/// <summary>Un jeu et ses statistiques, prêt à afficher.</summary>
public sealed class GameItem
{
    internal Game Game { get; }
    internal List<SessionItem> Sessions { get; } = [];
    internal GameItem(Game g) => Game = g;

    public string Name => Game.Name;
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public int Rating => Game.Rating ?? 0;
    public bool Favorite => Game.Favorite;
    public Visibility FavoriteVisibility => Favorite ? Visibility.Visible : Visibility.Collapsed;
    public long Seconds => Sessions.Sum(s => s.Seconds);
    public string TimeText => Format.Duration(Seconds);
    public DateTime? LastPlayed => Sessions.Count > 0 ? Sessions.Max(s => s.Start) : null;
    public string LastText => LastPlayed is { } d ? "Joué " + Library.RelativeDay(d) : "Jamais joué";
    public bool Playing => Sessions.Any(s => s.Playing);

    public ImageSource? Cover => Artwork.For(Game) is (var i, true) ? i : null;
    public ImageSource? Icon => Artwork.For(Game) is (var i, false) ? i : null;
    public Visibility InitialVisibility => Artwork.For(Game).Image == null ? Visibility.Visible : Visibility.Collapsed;
}

public sealed class SessionItem
{
    internal Session Session { get; }
    internal SessionItem(Session s, GameItem g) { Session = s; Game = g; Start = s.StartUtc.ToLocalTime(); End = s.EndUtc.ToLocalTime(); }

    public GameItem Game { get; }
    public DateTime Start { get; }
    public DateTime End { get; }
    /// <summary>L'agent met les parties en cours à jour chaque minute ; au-delà, c'est une session interrompue.</summary>
    public bool Playing => Session.Open && DateTime.UtcNow - Session.EndUtc < TimeSpan.FromMinutes(2);
    public long Seconds => Session.Seconds + (Playing && !Session.Paused ? Math.Max(0, (long)(DateTime.UtcNow - Session.EndUtc).TotalSeconds) : 0);
    public string IdleText => "+ " + Format.Duration(Session.IdleSeconds);
    public string IdleTip => $"{Format.Duration(Session.IdleSeconds)} d'inactivité non comptées. Cliquer pour les ajouter au temps de jeu.";
    public Visibility IdleVisibility => Session.IdleSeconds >= 60 && !Session.Open ? Visibility.Visible : Visibility.Collapsed;
    public int Rating => Session.Rating ?? 0;
    public string TimeText => Format.Duration(Seconds);
    public string HoursText => $"{Start:HH:mm} – {(Playing ? "en cours" : End.ToString("HH:mm"))}";
    public string DayText => Library.DayName(Start);
    public string DateText => $"{Start:d MMM yyyy}, {HoursText}";
}

/// <summary>Toutes les données affichées, relues d'un bloc à chaque changement.</summary>
sealed class Library
{
    public List<GameItem> Games { get; }
    public List<SessionItem> Sessions { get; }
    public List<Game> Ignored { get; }

    public Library()
    {
        var all = Database.Games();
        Ignored = [.. all.Where(g => g.Ignored).OrderBy(g => g.Name)];
        var items = all.Where(g => !g.Ignored).ToDictionary(g => g.Id, g => new GameItem(g));
        Sessions = [];
        foreach (var s in Database.Sessions())
            if (items.TryGetValue(s.GameId, out var g))
            {
                var item = new SessionItem(s, g);
                g.Sessions.Add(item);
                Sessions.Add(item);
            }
        Games = [.. items.Values];
    }

    /// <summary>Temps de jeu d'un jour, par jeu. Une session à cheval sur minuit est répartie entre les deux jours.</summary>
    public Dictionary<GameItem, double> Day(DateTime day) => Between(day, day.AddDays(1));

    public Dictionary<GameItem, double> Between(DateTime from, DateTime to)
    {
        var result = new Dictionary<GameItem, double>();
        foreach (var s in Sessions)
        {
            var end = s.Playing ? DateTime.Now : s.End;
            double wall = (end - s.Start).TotalSeconds;
            double inside = ((end < to ? end : to) - (s.Start > from ? s.Start : from)).TotalSeconds;
            if (inside < 0 || s.Start >= to) continue;
            double share = wall <= 0 ? s.Seconds : s.Seconds * inside / wall;
            if (share > 0) result[s.Game] = result.GetValueOrDefault(s.Game) + share;
        }
        return result;
    }

    public static string RelativeDay(DateTime d) => (DateTime.Today - d.Date).Days switch
    {
        <= 0 => "aujourd'hui",
        1 => "hier",
        < 7 and var n => $"il y a {n} jours",
        _ => d.Year == DateTime.Today.Year ? $"le {d:d MMMM}" : $"le {d:d MMM yyyy}"
    };

    public static string DayName(DateTime d) => (DateTime.Today - d.Date).Days switch
    {
        0 => "Aujourd'hui",
        1 => "Hier",
        _ => char.ToUpper($"{d:dddd}"[0]) + (d.Year == DateTime.Today.Year ? $"{d:dddd d MMMM}" : $"{d:dddd d MMMM yyyy}")[1..]
    };
}
