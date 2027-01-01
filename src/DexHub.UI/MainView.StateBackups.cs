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

    // ---------- Bildschirmfotos ----------

    private const string PhotoDelete = "löschen", PhotoFolder = "ordner", PhotoBack = "zurück";

    private async Task ShowPhotosAsync(GameEntry game)
    {
        var folder = Screenshots.FolderFor(_settings.CurrentProfile, game.RomPath);
        while (true)
        {
            var photos = Screenshots.List(folder);
            if (photos.Count == 0)
            {
                await ShowMessageAsync("Fotos", $"Für {game.Title} gibt es noch keine. Im Spiel macht F12 ein Foto (änderbar im Tab Steuerung).");
                return;
            }

            var clicked = new TaskCompletionSource<string>();
            var tiles = new WrapPanel();
            foreach (var photo in photos)
            {
                var content = new StackPanel { Spacing = 6, Width = 150 };
                content.Children.Add(new Border
                {
                    Height = 150, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = Brushes.Black,
                    Child = new Image { Source = LoadPhoto(photo, 300), Stretch = Stretch.Uniform },
                });
                content.Children.Add(new TextBlock { Text = BackupTimeText(Screenshots.TimeOf(photo)), HorizontalAlignment = HorizontalAlignment.Center });
                var tile = new Button { Content = content, Margin = new Thickness(4), Padding = new Thickness(8) };
                tile.Click += (_, _) => clicked.TrySetResult(photo);
                tiles.Children.Add(tile);
            }

            var choice = await ShowDialogAsync($"Fotos: {game.Title}", new ScrollViewer { MaxHeight = 460, Content = tiles },
                [("Ordner öffnen", PhotoFolder, false), ("Schließen", "", true)], "", closeWith: clicked.Task);
            if (choice == PhotoFolder) OpenFolder(folder);
            if (choice is "" or PhotoFolder) return;

            var large = new Image { Source = LoadPhoto(choice, null), Stretch = Stretch.Uniform, MaxHeight = 480, MinHeight = 320 };
            RenderOptions.SetBitmapInterpolationMode(large, BitmapInterpolationMode.None);
            var action = await ShowDialogAsync(BackupTimeText(Screenshots.TimeOf(choice)), large,
                [("Löschen", PhotoDelete, false), ("Zurück", PhotoBack, true)], PhotoBack);
            if (action == PhotoDelete && await ConfirmAsync("Foto löschen", "Dieses Foto endgültig löschen?")) File.Delete(choice);
        }
    }

    /// <summary>Beschädigte Dateien sollen die Galerie nicht verhindern.</summary>
    private static Bitmap? LoadPhoto(string path, int? width)
    {
        try
        {
            using var file = File.OpenRead(path);
            return width is { } w ? Bitmap.DecodeToWidth(file, w, BitmapInterpolationMode.MediumQuality) : new Bitmap(file);
        }
        catch (Exception) { return null; }
    }

    private async Task ReportCrashAsync(GameEntry game, string profile)
    {
        var newest = StateBackups.List(StateBackups.FolderFor(profile, game.RomPath)).FirstOrDefault();
        var text = $"{game.Title} ({profile}) wurde unerwartet beendet.\n\n" +
                   (newest is null ? "" : $"Letzte automatische Sicherung: {BackupTimeText(newest.Time)} Uhr. ") +
                   "Stürzt es gleich beim Start wieder ab, hilft oft ein Start ohne Fortsetzen.";
        var choice = await ShowDialogAsync("Spiel abgestürzt", DialogText(text),
            [("Schließen", 0, false), ("Ohne Fortsetzen starten", 1, false), ("Nochmal starten", 2, true)], 0);
        if (choice != 0 && profile == _settings.CurrentProfile) await LaunchGameAsync(game, resume: choice == 2);
    }
}
