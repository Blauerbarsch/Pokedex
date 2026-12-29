using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DexHub.Core.Emulation;
using DexHub.Core.Models;

namespace DexHub.UI;

/// <summary>Automatische Sicherungen auswählen und Hinweise nach einem Absturz.</summary>
public partial class MainView
{
    private async Task ShowBackupsAsync(GameEntry game)
    {
        var profile = _settings.CurrentProfile;
        var backups = StateBackups.List(StateBackups.FolderFor(profile, game.RomPath));
        if (backups.Count == 0)
        {
            await ShowMessageAsync("Sicherungen", $"Für {game.Title} gibt es noch keine. Beim Spielen entsteht alle 5 Minuten eine, die letzten {StateBackups.Keep} bleiben.");
            return;
        }

        StateBackup? selected = null;
        var tiles = new WrapPanel();
        foreach (var backup in backups)
        {
            var content = new StackPanel { Spacing = 6, Width = 150 };
            content.Children.Add(new Border
            {
                Height = 150, CornerRadius = new CornerRadius(6), ClipToBounds = true,
                Background = Brushes.Black,
                Child = File.Exists(backup.PreviewPath)
                    ? new Image { Source = new Bitmap(backup.PreviewPath), Stretch = Stretch.Uniform }
                    : new TextBlock { Text = "kein Bild", Opacity = 0.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            content.Children.Add(new TextBlock { Text = BackupTimeText(backup.Time), HorizontalAlignment = HorizontalAlignment.Center });

            var tile = new Button
            {
                Content = content, Margin = new Thickness(4), Padding = new Thickness(8),
                BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
            };
            tile.Click += (_, _) =>
            {
                selected = backup;
                foreach (var other in tiles.Children.OfType<Button>()) other.BorderBrush = other == tile ? SelectedBrush : Brushes.Transparent;
            };
            tiles.Children.Add(tile);
        }

        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                DialogText("Wähle, wohin du zurückwillst. Alles danach ist dann nicht mehr dabei, auch Speichern im Spiel und Tauschen. " +
                           "Dein jetziger Spielstand wird vorher im Ordner „backups“ aufgehoben."),
                new ScrollViewer { MaxHeight = 420, Content = tiles },
            },
        };
        bool load = await ShowDialogAsync($"Sicherungen: {game.Title}", body, [("Abbrechen", false, false), ("Laden", true, true)], false);
        if (!load) return;
        if (selected is null)
        {
            SetStatus("Keine Sicherung ausgewählt.");
            return;
        }
        await LaunchGameAsync(game, options: new Dictionary<string, string> { [EmulatorSession.LoadBackup] = selected.Path });
    }

    private static string BackupTimeText(DateTime time) =>
        time.Date == DateTime.Today ? $"Heute {time:HH:mm}"
        : time.Date == DateTime.Today.AddDays(-1) ? $"Gestern {time:HH:mm}"
        : $"{time:dd.MM.yyyy HH:mm}";

    private async Task ReportCrashAsync(GameEntry game, string profile)
    {
        var newest = StateBackups.List(StateBackups.FolderFor(profile, game.RomPath)).FirstOrDefault();
        var text = $"{game.Title} ({profile}) wurde unerwartet beendet.\n\n" +
                   (newest is null ? "" : $"Die letzte automatische Sicherung ist von {BackupTimeText(newest.Time)}. ") +
                   "Stürzt es gleich beim Start wieder ab, hilft oft ein Start ohne Fortsetzen.";
        var choice = await ShowDialogAsync("Spiel abgestürzt", DialogText(text),
            [("Schließen", 0, false), ("Ohne Fortsetzen starten", 1, false), ("Nochmal starten", 2, true)], 0);
        if (choice != 0 && profile == _settings.CurrentProfile) await LaunchGameAsync(game, resume: choice == 2);
    }
}
