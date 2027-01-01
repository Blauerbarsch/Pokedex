using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DexHub.Core.Emulation;
using DexHub.Core.Libretro;
using DexHub.Core.Models;
using DexHub.Core.Settings;
using GamePlatform = DexHub.Core.Models.Platform;

namespace DexHub.UI;

/// <summary>Die Einstellungsseiten „Allgemein“, „Bild“ und „Steuerung“.</summary>
public partial class MainView
{
    // ---------- Bausteine ----------

    /// <summary>Karte mit Überschrift für zusammengehörige Einstellungen.</summary>
    private static Border SettingsCard(string title, params Control[] rows)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = title, Classes = { "h2" } });
        panel.Children.AddRange(rows);
        return new Border { Classes = { "card" }, Child = panel };
    }

    /// <summary>Beschriftung links, Auswahl rechts; auf schmalen Bildschirmen untereinander.</summary>
    private Control SettingRow(string label, Control control, int labelWidth = 200)
    {
        if (_compact != true) return LabeledRow(label, control, labelWidth);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel { Spacing = 4, Children = { Text(label), control } };
    }

    // ---------- Allgemein ----------

    private async void OnRomFolderKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SetRomFolderAsync(RomFolderBox.Text);
    }

    /// <summary>Beim Verlassen des Feldes nur übernehmen, was es wirklich gibt; halb Getipptes wird verworfen.</summary>
    private async void OnRomFolderLostFocus(object? sender, RoutedEventArgs e)
    {
        var typed = RomFolderBox.Text?.Trim() ?? "";
        if (typed == _settings.RomFolder) return;
        bool exists = typed.Length > 0 && await Task.Run(() => Directory.Exists(typed)); // Netzlaufwerke können lange brauchen
        if ((RomFolderBox.Text?.Trim() ?? "") != typed) return; // inzwischen weitergetippt oder anders gewählt
        if (exists) await SetRomFolderAsync(typed);
        else RomFolderBox.Text = _settings.RomFolder;
    }

    private async Task SetRomFolderAsync(string? folder)
    {
        folder = folder?.Trim() ?? "";
        if (folder == _settings.RomFolder) return;
        _settings.RomFolder = folder;
        _settings.Save();
        await ScanLibraryAsync();
    }

    private void BuildFoldersPanel()
    {
        FoldersPanel.Children.Clear();
        foreach (var (label, path) in new[]
        {
            ("Spielstände", AppSettings.SavesFolder),
            ("Schnellspeicherungen", AppSettings.StatesFolder),
            ("BIOS und Firmware (optional)", AppSettings.SystemFolder),
        })
        {
            var open = new Button { Content = "Öffnen", IsVisible = !Host.IsMobile, VerticalAlignment = VerticalAlignment.Center };
            open.Click += (_, _) => OpenFolder(path);
            Grid.SetColumn(open, 1);
            FoldersPanel.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { new StackPanel { Children = { Text(label), Text(path, 12, opacity: 0.6) } }, open },
            });
        }

        CoreStatusPanel.Children.Clear();
        CoreStatusPanel.Children.Add(Text("Emulatoren"));
        foreach (var platform in Enum.GetValues<GamePlatform>().Where(p => p != GamePlatform.Unknown))
            CoreStatusPanel.Children.Add(LabeledRow(platform.DisplayName(), Text(
                !CoreCatalog.IsPlatformSupported(platform) ? "kommt später"
                : CoreCatalog.Cores[platform].Replace("_libretro", "") + (CoreCatalog.FindCore(platform) is null ? " fehlt" : " ✓"),
                12, opacity: 0.6), 160));
    }

    // ---------- Bild ----------

    /// <summary>Gezeigte Konsole; null = noch keine gewählt, dann die erste, für die Spiele da sind.</summary>
    private GamePlatform? _videoPlatform;
    private bool _coreOptionsExpanded;

    private void BuildVideoPanel()
    {
        var platforms = CoreCatalog.Cores.Keys.ToList();
        var shown = _videoPlatform ?? platforms.FirstOrDefault(p => _games.Any(g => g.Info.Platform == p), platforms[0]);

        var picker = new ListBox
        {
            ItemsSource = platforms.Select(p => p.DisplayName()).ToList(),
            SelectedIndex = platforms.IndexOf(shown),
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel()),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(picker, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        var page = new ContentControl { Content = BuildVideoPage(shown), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            _videoPlatform = platforms[picker.SelectedIndex];
            page.Content = BuildVideoPage(_videoPlatform.Value);
        };

        VideoPanel.Children.Clear();
        VideoPanel.Children.Add(picker);
        VideoPanel.Children.Add(page);
    }

    private StackPanel BuildVideoPage(GamePlatform platform)
    {
        var video = _settings.VideoFor(platform);
        var core = CoreCatalog.Cores[platform];
        bool highRes = !Host.IsMobile && InternalResolution.Supports(core);
        var rows = new List<Control>();

        if (Host.IsMobile)
        {
            var smooth = new CheckBox { Content = "Weichzeichnen (aus = scharfe Pixel)", IsChecked = video.Smooth };
            smooth.IsCheckedChanged += (_, _) => { video.Smooth = smooth.IsChecked == true; SaveAndApply(); };
            rows.Add(smooth);
        }
        else
        {
            rows.Add(SettingRow("Upscaling",
                Choice(VideoSettings.FilterLabels, (int)video.ActiveFilter, i => video.ActiveFilter = (PixelFilter)i)));
        }
        rows.Add(SettingRow("Bildeffekt",
            Choice(VideoSettings.EffectLabels, (int)video.Effect, i => video.Effect = (OverlayEffect)i)));
        rows.Add(SettingRow("Bildgröße",
            Choice(VideoSettings.ScalingLabels, (int)video.Scaling, i => video.Scaling = (ScalingMode)i)));

        if (highRes)
        {
            rows.Add(SettingRow("Innere Auflösung",
                Choice(VideoSettings.InternalScaleLabels, Math.Max(0, Array.IndexOf(VideoSettings.InternalScales, video.InternalScale)), i =>
                {
                    video.InternalScale = VideoSettings.InternalScales[i];
                    // Sonst ginge ein früher von Hand gesetzter Wert vor
                    if (_settings.CoreOptions.TryGetValue(core, out var own))
                        foreach (var key in InternalResolution.Keys) own.Remove(key);
                    Avalonia.Threading.Dispatcher.UIThread.Post(BuildVideoPanel); // die Emulator-Optionen darunter zeigen sonst noch den alten Wert
                })));
            rows.Add(Text("Die innere Auflösung gilt ab dem nächsten Spielstart. Höher ist schärfer, braucht aber mehr Leistung der Grafikkarte. " +
                (platform == GamePlatform.NintendoDS
                    ? "Kanten glätten wirkt am stärksten bei 1x, ab 2x ändert es nur noch wenig."
                    : "Kanten glätten (xBR) ist für 2D-Spiele gedacht."), 12, opacity: 0.6));
        }
        if (HotkeyHint((HotkeyAction.NextEffect, "Bildeffekt wechseln")) is { } effectHint) rows.Add(effectHint);

        var page = new StackPanel { Spacing = 12, Children = { SettingsCard(platform.DisplayName(), [.. rows]) } };

        if (platform == GamePlatform.NintendoDS)
        {
            var swap = new CheckBox { Content = "Oberen und unteren Bildschirm tauschen", IsChecked = video.DsSwapScreens };
            swap.IsCheckedChanged += (_, _) => { video.DsSwapScreens = swap.IsChecked == true; SaveAndApply(); };
            var ds = new List<Control>
            {
                SettingRow("Anordnung", Choice(VideoSettings.DsLayoutLabels, (int)video.DsLayout, i => video.DsLayout = (DsLayout)i)),
                swap,
            };
            if (HotkeyHint((HotkeyAction.NextDsLayout, "Anordnung wechseln"), (HotkeyAction.SwapDsScreens, "Bildschirme tauschen")) is { } dsHint)
                ds.Add(dsHint);
            page.Children.Add(SettingsCard("Die zwei Bildschirme", [.. ds]));
        }

        page.Children.Add(BuildCoreOptionsExpander(platform, core));
        return page;
    }

    /// <summary>„Im Spiel: F4 = …“ mit den wirklich belegten Tasten; null, wenn keine belegt ist.</summary>
    private TextBlock? HotkeyHint(params (HotkeyAction Action, string Label)[] actions)
    {
        var parts = actions
            .Select(a => (Key: _settings.Input.HotkeyKeyboard.GetValueOrDefault(a.Action, ""), a.Label))
            .Where(a => a.Key.Length > 0)
            .Select(a => $"{InputSettings.KeyLabel(a.Key)} = {a.Label}")
            .ToList();
        return parts.Count == 0 ? null : Text("Im Spiel: " + string.Join(", ", parts), 12, opacity: 0.6);
    }

    /// <summary>Die Einstellungen, die der Emulator selbst anbietet (z. B. Farbkorrektur).</summary>
    private Expander BuildCoreOptionsExpander(GamePlatform platform, string coreName)
    {
        var panel = new StackPanel { Spacing = 8 };
        var definitions = CoreOptionStore.Load(coreName);

        if (definitions.Count == 0)
        {
            panel.Children.Add(Text("Starte einmal ein Spiel dieser Konsole, dann erscheinen hier die Optionen des Emulators.", opacity: 0.7));
        }
        else
        {
            var shared = CoreCatalog.Cores.Where(c => c.Value == coreName && c.Key != platform).Select(c => c.Key.DisplayName()).ToList();
            panel.Children.Add(Text("Für Fortgeschrittene. Manche Optionen wirken erst beim nächsten Spielstart." +
                                    (shared.Count > 0 ? $" Sie gelten auch für {string.Join(" und ", shared)}." : ""), 12, opacity: 0.6));

            var current = _settings.CoreOptions.GetValueOrDefault(coreName) ?? [];
            foreach (var def in definitions.Where(d => d.Values.Length >= 2))
            {
                var values = InternalResolution.Offered(def.Key, def.Values);
                var chosen = current.GetValueOrDefault(def.Key, values[0]);
                if (!values.Contains(chosen) && def.Values.Contains(chosen)) chosen = InternalResolution.DsCompute;
                int index = Math.Max(0, Array.IndexOf(values, chosen));
                var box = new ComboBox { ItemsSource = values, SelectedIndex = index, Width = 260 };
                box.SelectionChanged += (_, _) =>
                {
                    if (box.SelectedIndex >= 0) SetCoreOption(coreName, def.Key, values[box.SelectedIndex]);
                };
                panel.Children.Add(SettingRow(def.Description, box, labelWidth: 380));
            }

            var reset = new Button { Content = "Emulator-Optionen zurücksetzen" };
            reset.Click += (_, _) =>
            {
                _settings.CoreOptions.Remove(coreName);
                _settings.Save();
                SetStatus("Emulator-Optionen zurückgesetzt – wirkt beim nächsten Spielstart.");
                BuildVideoPanel();
            };
            panel.Children.Add(reset);
        }

        var expander = new Expander
        {
            Header = $"Emulator-Optionen ({coreName.Replace("_libretro", "")})",
            Content = panel,
            IsExpanded = _coreOptionsExpanded,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        expander.PropertyChanged += (_, e) =>
        {
            if (e.Property == Expander.IsExpandedProperty) _coreOptionsExpanded = expander.IsExpanded;
        };
        return expander;
    }

    // ---------- Steuerung ----------

    private static readonly (string Title, HotkeyAction[] Actions)[] HotkeyGroups =
    [
        ("Tempo", [HotkeyAction.FastForward, HotkeyAction.Rewind]),
        ("Speichern und Fotos", [HotkeyAction.SaveState, HotkeyAction.LoadState, HotkeyAction.PreviousStateSlot,
            HotkeyAction.NextStateSlot, HotkeyAction.Screenshot]),
        ("Bild und DS", [HotkeyAction.NextEffect, HotkeyAction.NextDsLayout, HotkeyAction.SwapDsScreens, HotkeyAction.Touch]),
        ("Cheats", [HotkeyAction.CheatMenu]),
        ("Shiny-Jagd", [HotkeyAction.HuntPlus, HotkeyAction.HuntMinus]),
    ];

    private void BuildControlsPanel()
    {
        StopPadCapture();
        _keyCapture = null;
        var input = _settings.Input;
        ControlsPanel.Children.Clear();

        // Controller
        var names = Host.Gamepad.ConnectedNames();
        var status = Text(names.Count > 0 ? "Verbunden: " + string.Join(", ", names)
            : Host.Gamepad.InitError is { } err ? "Controller-Unterstützung nicht verfügbar: " + err
            : Host.Gamepad.UnmappedDevices.Count > 0
                ? "Gerät gefunden, aber ohne Tastenzuordnung: " + string.Join(", ", Host.Gamepad.UnmappedDevices)
            : "Kein Controller gefunden.");
        status.VerticalAlignment = VerticalAlignment.Center;
        var rescanButton = new Button { Content = "Controller suchen" };
        rescanButton.Click += (_, _) => BuildControlsPanel();
        Grid.SetColumn(rescanButton, 1);
        var stickBox = new CheckBox
        {
            Content = new TextBlock { Text = "Linker Stick bewegt zusätzlich das Steuerkreuz", TextWrapping = TextWrapping.Wrap },
            IsChecked = input.LeftStickAsDpad,
        };
        stickBox.IsCheckedChanged += (_, _) =>
        {
            input.LeftStickAsDpad = stickBox.IsChecked == true;
            _settings.Save();
        };
        ControlsPanel.Children.Add(SettingsCard("Controller",
            new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { status, rescanButton } }, stickBox));

        // Neue Wörterbücher statt Änderungen an den alten: der Emulator-Thread liest gleichzeitig mit
        ControlsPanel.Children.Add(SettingsCard("Spieltasten", BindingGrid(InputSettings.ButtonLabels.Select(b => new Binding(b.Label,
            input.Keyboard.GetValueOrDefault(b.Button, ""),
            key => { ClearKey(key); input.Keyboard = new(input.Keyboard) { [b.Button] = key }; },
            input.Gamepad.GetValueOrDefault(b.Button, PadControl.None),
            pad => input.Gamepad = new(input.Gamepad) { [b.Button] = pad })))));

        // Aktionen, die keiner Gruppe zugeordnet sind, landen unter „Weitere“
        var rest = Enum.GetValues<HotkeyAction>().Except(HotkeyGroups.SelectMany(g => g.Actions)).ToArray();
        var hotkeys = new List<Control>();
        foreach (var (title, actions) in HotkeyGroups.Append(("Weitere", rest)))
        {
            if (actions.Length == 0) continue;
            hotkeys.Add(new TextBlock { Text = title.ToUpperInvariant(), Classes = { "eyebrow" }, Margin = new Thickness(0, 6, 0, 0) });
            hotkeys.Add(BindingGrid(actions.Select(action => new Binding(InputSettings.HotkeyLabel(action),
                input.HotkeyKeyboard.GetValueOrDefault(action, ""),
                key => { ClearKey(key); input.HotkeyKeyboard = new(input.HotkeyKeyboard) { [action] = key }; },
                input.HotkeyGamepad.GetValueOrDefault(action, PadControl.None),
                pad => input.HotkeyGamepad = new(input.HotkeyGamepad) { [action] = pad })), header: false));
        }
        hotkeys.Add(Text("Fest belegt: P = Pause, F11 = Vollbild, Esc = Vollbild verlassen", 12, opacity: 0.6));
        ControlsPanel.Children.Add(SettingsCard("Kurzbefehle im Spiel", [.. hotkeys]));

        var resetButton = new Button { Content = "Standardbelegung wiederherstellen" };
        resetButton.Click += async (_, _) =>
        {
            if (!await ConfirmAsync("Standardbelegung", "Alle eigenen Belegungen für Tastatur und Controller verwerfen?")) return;
            input.ResetToDefaults();
            SaveBindings();
        };
        ControlsPanel.Children.Add(resetButton);
    }

    private sealed record Binding(string Label, string Key, Action<string> SetKey, PadControl Pad, Action<PadControl> SetPad);

    /// <summary>Tabelle Taste | Tastatur | Controller; auf schmalen Bildschirmen steht die Taste über den Belegungen.</summary>
    private Grid BindingGrid(IEnumerable<Binding> bindings, bool header = true)
    {
        bool compact = _compact == true;
        int first = compact ? 0 : 1; // Spalte der Tastatur-Belegung
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(compact ? "2*,36,3*,36" : "200,2*,44,3*,44") };
        int row = 0;

        void Add(Control control, int column, int span = 1)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            Grid.SetColumnSpan(control, span);
            grid.Children.Add(control);
        }

        void NextRow()
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            row = grid.RowDefinitions.Count - 1;
        }

        void AddSlot(int column, string text, bool assigned, string clearTip, Action clear, Action<Button> capture)
        {
            var button = new Button
            {
                Content = text,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 3, 4, 3),
                Opacity = assigned ? 1 : 0.6,
            };
            button.Click += (_, _) => capture(button);
            Add(button, column);
            if (assigned) Add(ClearButton(clearTip, clear), column + 1);
        }

        if (header)
        {
            NextRow();
            Add(new TextBlock { Text = "TASTATUR", Classes = { "eyebrow" } }, first);
            Add(new TextBlock { Text = "CONTROLLER", Classes = { "eyebrow" } }, first + 2);
        }

        foreach (var b in bindings)
        {
            NextRow();
            var label = Text(b.Label);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = compact ? new Thickness(0, 6, 0, 0) : new Thickness(0, 0, 10, 0);
            Add(label, 0, compact ? 4 : 1);
            if (compact) NextRow();
            AddSlot(first, InputSettings.KeyLabel(b.Key), b.Key.Length > 0, "Tastatur-Belegung löschen",
                () => b.SetKey(""), button => StartKeyCapture(button, b.SetKey));
            AddSlot(first + 2, InputSettings.PadLabel(b.Pad), b.Pad != PadControl.None, "Controller-Belegung löschen",
                () => b.SetPad(PadControl.None), button => StartPadCapture(button, b.SetPad));
        }
        return grid;
    }

    /// <summary>Kleiner ✕-Knopf zum Löschen einer Belegung.</summary>
    private Button ClearButton(string tooltip, Action clear)
    {
        var button = new Button
        {
            Content = "✕",
            Classes = { "flat" },
            Opacity = 0.6,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, 5),
            Width = 30,
        };
        ToolTip.SetTip(button, tooltip);
        button.Click += (_, _) =>
        {
            clear();
            SaveBindings();
        };
        return button;
    }

    /// <summary>Belegung speichern und überall anzeigen (die Seite „Bild“ nennt auch Tasten).</summary>
    private void SaveBindings()
    {
        _settings.Save();
        BuildControlsPanel();
        BuildVideoPanel();
    }
}
