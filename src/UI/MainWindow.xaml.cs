using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ludolog.Core;
using Microsoft.Win32;

namespace Ludolog.UI;

public partial class MainWindow : Window
{
    /// <summary>Ligne d'un classement de l'aperçu.</summary>
    public sealed record Rank(GameItem Game, string Detail, string? Time)
    {
        public Visibility TimeVisibility => Time != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StarsVisibility => Time == null && Game.Rating > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    /// <summary>Programme écarté : jeu ignoré (Game) ou logiciel auquel on a répondu « Non » (Asked).</summary>
    internal sealed record Excluded(string Name, string Path, Game? Game, AskedApp? Asked);

    Library _library = null!;
    GameItem? _detail;
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };

    public MainWindow()
    {
        InitializeComponent();
        DetailStars.Rated += (_, stars) =>
        {
            if (_detail != null) Change(() => Database.RateGame(_detail.Game.Id, stars));
        };
        // L'agent sauvegarde chaque minute sans prévenir : on relit tant qu'une partie est en cours.
        _clock.Tick += (_, _) => { _library = new Library(); ShowPlaying(); };
        Reload();
        UpdateStatus.Text = $"Tu utilises Ludolog {Updater.Current}.";
        Loaded += (_, _) => AutoCheckUpdate();
        Closed += (_, _) => _download?.Cancel();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook((nint hwnd, int msg, nint w, nint l, ref bool handled) =>
        {
            if (msg == (int)Signals.DataChanged && l != Environment.ProcessId) Dispatcher.BeginInvoke(Reload);
            else if (msg == (int)Signals.ShowUi)
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
            }
            return 0;
        });
    }

    // ---- Données
    void Change(Action write)
    {
        write();
        Signals.Post(Signals.DataChanged);
        Reload();
    }

    void Reload()
    {
        _library = new Library();
        ShowPlaying();
        ShowHome();
        ShowGames();
        ShowHistory();
        ShowSettings();
    }

    void ShowPlaying()
    {
        var s = _library.Sessions.Find(x => x.Playing);
        PlayingPanel.Visibility = s != null ? Visibility.Visible : Visibility.Collapsed;
        if (s == null) { _clock.Stop(); return; }
        PlayingName.Text = s.Game.Name;
        PlayingTime.Text = s.TimeText + (s.Session.Paused ? ", en pause" : "");
        _clock.Start();
    }

    void Navigate(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        HomePage.Visibility = On(NavHome);
        GamesPage.Visibility = On(NavGames);
        HistoryPage.Visibility = On(NavHistory);
        SettingsPage.Visibility = On(NavSettings);
        static Visibility On(RadioButton b) => b.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Aperçu
    void ShowHome()
    {
        bool any = _library.Sessions.Count > 0;
        HomeEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        HomeContent.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) return;

        var tomorrow = DateTime.Today.AddDays(1);
        double week = _library.Between(tomorrow.AddDays(-7), tomorrow).Values.Sum();
        double before = _library.Between(tomorrow.AddDays(-14), tomorrow.AddDays(-7)).Values.Sum();
        WeekTotal.Text = Format.Duration((long)week);
        long diff = (long)(week - before);
        WeekCompare.Text = before < 60 ? "Rien sur les 7 jours précédents"
            : Math.Abs(diff) < 60 ? "Autant que les 7 jours précédents"
            : $"{Format.Duration(Math.Abs(diff))} de {(diff > 0 ? "plus" : "moins")} que les 7 jours précédents";

        ShowChart();
        ShowTop();
        var best = _library.Games.Where(g => g.Favorite || g.Rating >= 3)
            .OrderByDescending(g => g.Favorite).ThenByDescending(g => g.Rating).ThenByDescending(g => g.Seconds).Take(6)
            .Select(g => new Rank(g, (g.Favorite ? "Favori, " : "") + g.TimeText, null)).ToList();
        BestList.ItemsSource = best;
        BestEmpty.Visibility = best.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowChart()
    {
        const double plotHeight = 130;
        Chart.Children.Clear();
        ChartLabels.Children.Clear();
        var days = Enumerable.Range(0, 30).Select(i => DateTime.Today.AddDays(i - 29)).Select(d => (Day: d, Games: _library.Day(d))).ToList();
        double max = days.Max(d => d.Games.Values.Sum());
        ChartMax.Text = max > 0 ? $"Maximum : {Format.Duration((long)max)}" : "";
        var accent = (Brush)FindResource("Accent");
        var hover = (Brush)FindResource("SurfaceHover");

        foreach (var (day, games) in days)
        {
            double total = games.Values.Sum();
            var bar = new Border
            {
                Background = accent, CornerRadius = new CornerRadius(4, 4, 0, 0), VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(3, 0, 3, 0), MaxWidth = 24, Height = total <= 0 ? 0 : Math.Max(3, plotHeight * total / max)
            };
            var tip = $"{Library.DayName(day)} : {(total <= 0 ? "pas joué" : Format.Duration((long)total))}"
                + string.Concat(games.OrderByDescending(g => g.Value).Take(6).Select(g => $"\n{g.Key.Name}  {Format.Duration((long)g.Value)}"));
            // Toute la colonne réagit au survol, pas seulement la barre.
            var cell = new Border { Background = Brushes.Transparent, Child = bar, ToolTip = tip };
            ToolTipService.SetInitialShowDelay(cell, 0);
            ToolTipService.SetBetweenShowDelay(cell, 0);
            cell.MouseEnter += (_, _) => cell.Background = hover;
            cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
            Chart.Children.Add(cell);
        }
        for (int i = 0; i < 6; i++) // une date tous les 5 jours
            ChartLabels.Children.Add(new TextBlock { Text = $"{days[i * 5].Day:d MMM}", Style = (Style)FindResource("Dim"), FontSize = 12, Margin = new Thickness(3, 0, 0, 0) });
    }

    void TopPeriodChanged(object sender, SelectionChangedEventArgs e) { if (_library != null) ShowTop(); }
    void ShowTop()
    {
        var to = DateTime.Today.AddDays(1);
        var from = TopPeriod.SelectedIndex switch { 0 => to.AddDays(-30), 1 => to.AddYears(-1), _ => DateTime.MinValue };
        TopList.ItemsSource = _library.Between(from, to).OrderByDescending(g => g.Value).Take(6)
            .Select(g => new Rank(g.Key, g.Key.LastText, Format.Duration((long)g.Value))).ToList();
    }

    // ---- Jeux
    void FilterChanged(object sender, RoutedEventArgs e) { if (_library != null) ShowGames(); }

    void ShowGames()
    {
        string q = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var list = _library.Games.Where(g => g.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        list = SortBox.SelectedIndex switch
        {
            0 => list.OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue),
            1 => list.OrderByDescending(g => g.Seconds),
            2 => list.OrderByDescending(g => g.Rating).ThenByDescending(g => g.Seconds),
            _ => list.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
        };
        var result = list.ToList();
        GamesList.ItemsSource = result;
        GamesEmpty.Text = q.Length > 0 ? $"Aucun jeu ne correspond à « {q} »." : "Tes jeux apparaîtront ici dès que tu y auras joué une minute.";
        GamesEmpty.Visibility = result.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowDetail(_detail == null ? null : _library.Games.Find(g => g.Game.Id == _detail.Game.Id));
    }

    void OpenGame(object sender, RoutedEventArgs e)
    {
        ShowDetail((GameItem)((Button)sender).Tag);
        NavGames.IsChecked = true;
    }
    void CloseDetail(object sender, RoutedEventArgs e) => ShowDetail(null);

    void ShowDetail(GameItem? g)
    {
        bool sameGame = g != null && _detail?.Game.Id == g.Game.Id;
        _detail = g;
        DetailPanel.Visibility = g != null ? Visibility.Visible : Visibility.Collapsed;
        if (g == null) return;
        DetailArt.Content = g;
        if (!sameGame || !DetailName.IsKeyboardFocused) DetailName.Text = g.Name; // ne pas écraser une saisie en cours
        DetailStars.Value = g.Rating;
        int n = g.Sessions.Count;
        DetailStats.Text = n == 0 ? "Jamais joué depuis l'installation de Ludolog"
            : $"{g.TimeText} en {n} partie{(n > 1 ? "s" : "")}, {Format.Duration(g.Seconds / n)} en moyenne\n{g.LastText}\nPremière partie le {g.Sessions.Min(s => s.Start):d MMMM yyyy}";
        FavoriteButton.Content = g.Favorite ? "Retirer des favoris" : "Ajouter aux favoris";
        DetailPath.Text = g.Game.ExePath;
        DetailPath.ToolTip = g.Game.ExePath;
        DetailSessions.ItemsSource = g.Sessions;
    }

    void SaveName(object sender, RoutedEventArgs e)
    {
        string name = DetailName.Text.Trim();
        if (_detail == null || name == _detail.Name) return;
        if (name.Length == 0) { DetailName.Text = _detail.Name; return; }
        long id = _detail.Game.Id;
        Change(() => Database.Rename(id, name));
    }
    void NameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _detail != null) DetailName.Text = _detail.Name;
        if (e.Key is Key.Enter or Key.Escape) Keyboard.ClearFocus();
    }
    void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        if (_detail is { } g) Change(() => Database.SetFavorite(g.Game.Id, !g.Favorite));
    }
    void IgnoreGame(object sender, RoutedEventArgs e)
    {
        if (_detail is { } g) Change(() => Database.SetIgnored(g.Game.Id, true));
    }

    void AddGame(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choisir un jeu", Filter = "Jeux (*.exe, *.jar)|*.exe;*.jar" };
        if (dialog.ShowDialog(this) != true) return;
        Change(() => AddByPath(dialog.FileName));
    }
    static void AddByPath(string path)
    {
        var game = Database.Upsert(new GameClassifier(Database.Games(), Database.GameFolders).IdentifyManual(path));
        Database.SetIgnored(game.Id, false);
        Database.ForgetAskedApp(GameClassifier.Describe(path, 0).Key);
    }

    // ---- Historique
    void ShowHistory()
    {
        HistoryEmpty.Visibility = _library.Sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var view = new ListCollectionView(_library.Sessions);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SessionItem.DayText)));
        HistoryList.ItemsSource = view;
    }

    void HookSessionStars(object sender, RoutedEventArgs e)
    {
        var bar = (StarBar)sender;
        bar.Rated -= RateSession; // Loaded peut se répéter quand la liste recycle ses lignes
        bar.Rated += RateSession;
    }
    void RateSession(StarBar bar, int? stars)
    {
        if (bar.DataContext is SessionItem s) Change(() => Database.RateSession(s.Session.Id, s.Session.GameId, stars));
    }

    void CountIdle(object sender, RoutedEventArgs e)
    {
        var s = (SessionItem)((Button)sender).Tag;
        Change(() => Database.CountIdle(s.Session.Id));
    }

    void DeleteSession(object sender, RoutedEventArgs e)
    {
        var s = (SessionItem)((Button)sender).Tag;
        if (s.Playing)
        {
            MessageBox.Show(this, "Cette partie est en cours. Tu pourras la supprimer une fois le jeu fermé.", "Ludolog");
            return;
        }
        if (MessageBox.Show(this, $"Supprimer cette partie de {s.Game.Name} ({s.TimeText}) ? C'est définitif.", "Ludolog",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Change(() =>
        {
            Database.DeleteSession(s.Session.Id);
            Database.DropGameIfUnused(s.Session.GameId);
        });
    }

    // ---- Réglages
    void ShowSettings()
    {
        OptAutostart.IsChecked = Autostart.Enabled;
        OptStart.IsChecked = Database.NotifyStart;
        OptEnd.IsChecked = Database.NotifyEnd;
        OptAsk.IsChecked = Database.AskUnknown;
        OptIdle.IsChecked = Database.DetectIdle;
        IdleDelayPanel.IsEnabled = OptIdle.IsChecked == true;
        int minutes = Database.IdleMinutes;
        OptIdleMinutes.ItemsSource = new[] { 2, 5, 10, 15 }.Union([minutes]).Order().ToList();
        OptIdleMinutes.SelectedItem = minutes;
        OptUpdates.IsChecked = Database.AutoCheckUpdates;
        FolderList.ItemsSource = Database.GameFolders;
        var excluded = _library.Ignored.Select(g => new Excluded(g.Name, g.ExePath, g, null))
            .Concat(Database.AskedApps().Where(a => a.NotGame).Select(a => new Excluded(a.Name, a.Path, null, a))).ToList();
        IgnoredList.ItemsSource = excluded;
        IgnoredPanel.Visibility = excluded.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DataPath.Text = $"L'historique, les notes et les réglages sont enregistrés dans {AppPaths.DataDir}";
        DefaultFolderButton.Visibility = AppPaths.IsCustom ? Visibility.Visible : Visibility.Collapsed;
    }

    void SettingClicked(object sender, RoutedEventArgs e)
    {
        bool on = ((CheckBox)sender).IsChecked == true;
        Change(() =>
        {
            if (sender == OptAutostart) Autostart.Enabled = on;
            else if (sender == OptStart) Database.NotifyStart = on;
            else if (sender == OptEnd) Database.NotifyEnd = on;
            else if (sender == OptIdle) Database.DetectIdle = on;
            else if (sender == OptUpdates) Database.AutoCheckUpdates = on;
            else Database.AskUnknown = on;
        });
    }

    void IdleMinutesChanged(object sender, SelectionChangedEventArgs e)
    {
        // Déclenché aussi quand ShowSettings remplit la liste.
        if (OptIdleMinutes.SelectedItem is int m && m != Database.IdleMinutes) Change(() => Database.IdleMinutes = m);
    }

    void AddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choisir un dossier de jeux" };
        if (dialog.ShowDialog(this) != true) return;
        // La racine d'un disque ou Windows feraient passer tous les logiciels pour des jeux.
        if (Path.GetPathRoot(dialog.FolderName) == dialog.FolderName || GameClassifier.IsSystem(dialog.FolderName + "\\"))
        {
            MessageBox.Show(this, "Choisis un dossier précis plutôt qu'un disque entier ou le dossier Windows.", "Ludolog");
            return;
        }
        Change(() => Database.GameFolders = [.. Database.GameFolders.Append(dialog.FolderName).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }
    void RemoveFolder(object sender, RoutedEventArgs e)
    {
        var folder = (string)((Button)sender).Tag;
        Change(() => Database.GameFolders = [.. Database.GameFolders.Where(f => f != folder)]);
    }

    void RestoreIgnored(object sender, RoutedEventArgs e)
    {
        var x = (Excluded)((Button)sender).Tag;
        Change(() =>
        {
            if (x.Game != null) Database.SetIgnored(x.Game.Id, false);
            else { AddByPath(x.Path); Database.ForgetAskedApp(x.Asked!.Key); }
        });
    }

    void ChangeDataFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choisir où enregistrer les données de Ludolog" };
        if (dialog.ShowDialog(this) == true) MoveData(dialog.FolderName);
    }
    void UseDefaultFolder(object sender, RoutedEventArgs e) => MoveData(AppPaths.BaseDir);

    void MoveData(string dir)
    {
        if (AppPaths.SameFolder(dir, AppPaths.DataDir)) return;
        if (dir.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(dir)!).DriveType == DriveType.Network)
        {
            Tell("Choisis un dossier sur un disque de ce PC : la base de données n'est pas fiable sur un disque réseau.");
            return;
        }
        try
        {
            if (File.Exists(AppPaths.DatabaseIn(dir)))
            {
                if (_library.Sessions.Any(s => s.Playing))
                {
                    Tell("Ce dossier contient déjà des données Ludolog. Ferme le jeu en cours avant de les utiliser.");
                    return;
                }
                if (MessageBox.Show(this, $"Ce dossier contient déjà des données Ludolog. Les utiliser à la place des données actuelles ?\n\nLes données actuelles resteront dans {AppPaths.DataDir}",
                        "Ludolog", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                Change(() => Database.SwitchTo(dir));
            }
            else Change(() => Database.MoveTo(dir));
        }
        catch (Exception x)
        {
            Log.Error(x);
            Tell($"Le dossier n'a pas été changé, tes données sont toujours dans {AppPaths.DataDir}\n\n{x.Message}");
        }
        void Tell(string text) => MessageBox.Show(this, text, "Ludolog");
    }

    void ExportData(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Exporter les données de Ludolog", FileName = $"Ludolog {DateTime.Today:yyyy-MM-dd}", DefaultExt = ".csv",
            Filter = "Historique pour Excel (*.csv)|*.csv|Toutes les données (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Export.Save(dialog.FileName);
            using var _ = Process.Start("explorer.exe", $"/select,\"{dialog.FileName}\""); // montre le fichier créé
        }
        catch (Exception x)
        {
            Log.Error(x);
            MessageBox.Show(this, $"L'export a échoué. Si le fichier est ouvert dans Excel, ferme-le puis réessaie.\n\n{x.Message}", "Ludolog");
        }
    }

    // ---- Mises à jour
    UpdateInfo? _update;
    CancellationTokenSource? _download;

    /// <summary>Une fois par jour au plus, et sans rien dire s'il n'y a pas de nouvelle version.</summary>
    async void AutoCheckUpdate()
    {
        Updater.CleanUp();
        if (!Database.AutoCheckUpdates || DateTime.UtcNow - Database.LastUpdateCheck < TimeSpan.FromDays(1)) return;
        try { ShowUpdate(await FindUpdate(), false); }
        catch (Exception x) { Log.Error(x); }
    }

    static async Task<UpdateInfo?> FindUpdate()
    {
        var found = await Updater.Check();
        // Une mise à jour trouvée mais pas installée doit être signalée de nouveau à la prochaine ouverture.
        Database.LastUpdateCheck = found == null ? DateTime.UtcNow : DateTime.UnixEpoch;
        return found;
    }

    async void CheckUpdate(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        UpdateStatus.Text = "Vérification…";
        try { ShowUpdate(await FindUpdate(), true); }
        catch (Exception x)
        {
            Log.Error(x);
            UpdateStatus.Text = x is UpdateException ? x.Message : $"La vérification a échoué : {x.Message}";
        }
        finally { CheckButton.IsEnabled = _download == null; }
    }

    void ShowUpdate(UpdateInfo? found, bool asked)
    {
        if (_download != null) return;
        _update = found;
        UpdatePanel.Visibility = InstallButton.Visibility = UpdateBadge.Visibility = found != null ? Visibility.Visible : Visibility.Collapsed;
        if (found != null)
        {
            UpdateStatus.Text = $"Ludolog {found.Version} est disponible ({found.Size / 1048576.0:0} Mo). Tu utilises la version {Updater.Current}.";
            UpdateNotes.Text = found.Notes;
        }
        else if (asked) UpdateStatus.Text = $"Ludolog est à jour (version {Updater.Current}).";
    }

    void OpenUpdate(object sender, RoutedEventArgs e)
    {
        NavSettings.IsChecked = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, SettingsPage.ScrollToEnd);
    }

    async void InstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_download != null) { _download.Cancel(); return; }
        if (_update is not { } update) return;
        const string playing = "Une partie est en cours. Ferme le jeu, puis relance l'installation.";
        if (Playing()) { UpdateStatus.Text = playing; return; }

        _download = new CancellationTokenSource();
        InstallButton.Content = "Annuler";
        CheckButton.IsEnabled = false;
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        string status = "Téléchargement annulé.";
        bool installing = false;
        try
        {
            var progress = new Progress<double>(p =>
            {
                if (_download == null) return;
                UpdateProgress.Value = p;
                UpdateStatus.Text = $"Téléchargement de Ludolog {update.Version} : {p:0 %}";
            });
            string setup = await Updater.Download(update, progress, _download.Token);
            if (Playing()) status = playing; // un jeu a pu être lancé pendant le téléchargement
            else
            {
                Updater.Install(setup);
                installing = true;
                status = "Installation en cours. Ludolog va se fermer, puis se rouvrir.";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception x)
        {
            Log.Error(x);
            status = x is UpdateException ? x.Message : $"La mise à jour a échoué : {x.Message}";
        }
        finally
        {
            _download.Dispose();
            _download = null;
            UpdateStatus.Text = status;
            UpdateProgress.Visibility = Visibility.Collapsed;
            InstallButton.Content = "Télécharger et installer";
            InstallButton.IsEnabled = CheckButton.IsEnabled = !installing;
        }

        static bool Playing() => new Library().Sessions.Any(s => s.Playing);
    }

    void OpenDataFolder(object sender, RoutedEventArgs e)
    {
        using var _ = Process.Start(new ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true });
    }
}
