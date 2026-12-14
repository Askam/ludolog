using System.Globalization;
using System.Windows;
using Ludolog.Core;

namespace Ludolog.UI;

static class UiHost
{
    public static void Run()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture =
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        if (!Database.Available && !Recover()) return;
        Database.Initialize();
        var app = new Application { ThemeMode = ThemeMode.Dark };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Error(e.Exception);
            e.Handled = app.MainWindow?.IsLoaded == true; // une erreur au démarrage doit fermer, pas laisser un processus invisible
        };
        Quit.Listen(() => app.Dispatcher.BeginInvoke(() => app.Shutdown()));
        app.Run(new MainWindow());
    }

    /// <summary>Le dossier des données est introuvable : laisse choisir, sans jamais repartir de zéro en silence.</summary>
    static bool Recover()
    {
        while (!Database.Available)
        {
            var choice = MessageBox.Show($"Tes données Ludolog sont introuvables dans :\n{AppPaths.DataDir}\n\n"
                + "Si le disque est débranché, clique sur Annuler, rebranche-le puis rouvre Ludolog.\n\n"
                + "Oui : indiquer où se trouvent les données\nNon : revenir au dossier par défaut",
                "Ludolog", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (choice == MessageBoxResult.Cancel) return false;
            string dir = AppPaths.BaseDir;
            if (choice == MessageBoxResult.Yes)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Dossier contenant ludolog.db" };
                if (dialog.ShowDialog() != true) continue;
                dir = dialog.FolderName;
            }
            try { Database.SwitchTo(dir); }
            catch (Exception e) { Log.Error(e); MessageBox.Show(e.Message, "Ludolog"); }
        }
        return true;
    }
}
