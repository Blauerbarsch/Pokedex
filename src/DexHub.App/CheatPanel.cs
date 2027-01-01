using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DexHub.Core.Cheats;
using DexHub.Core.Emulation;

namespace DexHub.App;

/// <summary>
/// Cheatmenü über dem laufenden Spiel. Oben die bekannten Cheats, darunter alle weiteren nach Gruppen.
/// Bedienung mit Maus, Tastatur (Pfeile, Enter, Tippen sucht) und Controller.
/// </summary>
public sealed class CheatPanel : Border
{
    /// <summary>Eine Zeile: Überschrift, Gruppe zum Öffnen oder Cheat.</summary>
    private sealed class Row : INotifyPropertyChanged
    {
        public Cheat? Cheat { get; init; }
        public string? OpensGroup { get; init; }
        public required string Text { get; init; }
        public string Detail { get; init; } = "";
        public bool IsHeader => Cheat is null && OpensGroup is null;

        private string _state = "";
        private bool _on;
        public string State { get => _state; set { _state = value; Changed(nameof(State)); } }
        public bool On { get => _on; set { _on = value; Changed(nameof(On)); } }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
    }

    private const int MaxResults = 300;
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#9AA3B2")), Gold = new SolidColorBrush(Color.Parse("#FFD54F"));

    private readonly EmulatorSession _session;
    private readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _note = new() { Foreground = Muted, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _result = new() { Foreground = Gold, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox _search = new() { Watermark = "Suchen, z. B. Geld, Meisterball, Mew" };
    private readonly ListBox _list = new() { Background = Brushes.Transparent, MinHeight = 60 };
    private readonly Button _off = new() { Content = "Alle ausschalten" };
    private string? _group;
    private bool _building;

    public event Action? CloseRequested;

    public CheatPanel(EmulatorSession session)
    {
        _session = session;
        Background = new SolidColorBrush(Color.Parse("#F51A1D23"));
        BorderBrush = new SolidColorBrush(Color.Parse("#DC0A2D"));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(18);
        IsVisible = false;

        var close = new Button { Content = "Schließen" };
        close.Click += (_, _) => CloseRequested?.Invoke();
        _off.Click += (_, _) => _session.RequestCheatsOff();
        _search.TextChanged += (_, _) => { if (!_building) Build(); };
        _list.ItemTemplate = new FuncDataTemplate<Row>((row, _) => row is null ? null : CreateRow(row), supportsRecycling: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.Tapped += (_, e) => { if ((e.Source as Visual)?.DataContextOf<Row>() is { } row) Activate(row); };

        var buttons = new WrapPanel { Children = { _off, close } };
        _off.Margin = new Thickness(0, 0, 8, 0);
        var help = new TextBlock
        {
            Text = "↑ ↓ und Enter, oder Steuerkreuz und A · Blättern: Bild ↑ ↓ oder L/R · Zurück: Esc oder B",
            Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { _result, _note, buttons, help } };
        var top = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 10), Children = { _title, _search } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Child = new DockPanel { Children = { top, bottom, _list } };

        session.CheatDone += (id, problem) => Dispatcher.UIThread.Post(() => ShowResult(id, problem));
        session.MenuPressed += key => Dispatcher.UIThread.Post(() => { if (IsVisible) Press(key); });
    }

    private static Control CreateRow(Row row)
    {
        var name = new TextBlock
        {
            Text = row.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Foreground = row.IsHeader ? Muted : Brushes.White, FontWeight = row.IsHeader ? FontWeight.SemiBold : FontWeight.Normal,
        };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name } };
        if (row.Detail.Length > 0) texts.Children.Add(new TextBlock { Text = row.Detail, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });

        var state = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), FontWeight = FontWeight.SemiBold };
        state.Bind(TextBlock.TextProperty, new Binding(nameof(Row.State)));
        state.Bind(TextBlock.ForegroundProperty, new Binding(nameof(Row.On)) { Converter = new Avalonia.Data.Converters.FuncValueConverter<bool, IBrush>(on => on ? Gold : Muted) });
        DockPanel.SetDock(state, Dock.Right);
        return new DockPanel { Background = Brushes.Transparent, Children = { state, texts } };
    }

    // ---------- Öffnen ----------

    public void Open()
    {
        _group = null;
        _result.IsVisible = false;
        _building = true;
        _search.Text = "";
        _building = false;
        IsVisible = true;
        Build();
        _search.Focus();
    }

    /// <summary>Eine Ebene zurück: Suche leeren, Gruppe verlassen, sonst schließen.</summary>
    private void Back()
    {
        if (!string.IsNullOrEmpty(_search.Text)) { _search.Text = ""; return; }
        if (_group is null) { CloseRequested?.Invoke(); return; }
        var left = _group;
        _group = null;
        Build();
        Select(_list.Items.OfType<Row>().FirstOrDefault(r => r.OpensGroup == left));
    }

    private void Build()
    {
        var list = _session.Cheats;
        var enabled = _session.EnabledCheats;
        var rows = new List<Row>();
        string filter = _search.Text?.Trim() ?? "";
        var note = list is null ? "Das Spiel lädt noch." : list.Note ?? "";
        if (list?.NeedsRestart == true && list.Cheats.Count > 0)
            note = "Dieser Emulator liest Cheats nur beim Start: Änderungen wirken, wenn du das Spiel schließt und neu startest. " + note;

        var visible = Visible(list, filter, out var title, out bool tooMany);
        rows.AddRange(visible.Select(c => CheatRow(c, enabled, showGroup: filter.Length > 0)));
        if (tooMany) note = $"Nur die ersten {MaxResults} Treffer. Tippe mehr ein, um weiter einzugrenzen.";
        if (filter.Length == 0 && _group is null && list is not null)
        {
            var groups = list.Cheats.Where(c => !c.Master && c.Group != CheatCatalog.KnownGroup).GroupBy(c => c.Group).ToList();
            if (groups.Count > 0 && rows.Count > 0) rows.Add(new Row { Text = "Weitere" });
            foreach (var g in groups)
            {
                int on = g.Count(c => enabled.Contains(c.Id));
                rows.Add(new Row { Text = g.Key, OpensGroup = g.Key, State = on > 0 ? $"{on} an  ›" : $"{g.Count()}  ›", On = on > 0 });
            }
        }

        _result.IsVisible = false; // gehörte zur vorigen Ansicht
        _title.Text = title;
        _note.Text = note.Trim();
        _note.IsVisible = _note.Text.Length > 0;
        _off.IsVisible = enabled.Count > 0;
        _list.ItemsSource = rows;
        Select(rows.FirstOrDefault(r => !r.IsHeader));
    }

    private IEnumerable<Cheat> Visible(CheatList? list, string filter, out string title, out bool tooMany)
    {
        tooMany = false;
        title = _group ?? "Cheats";
        if (list is null) return [];
        if (filter.Length == 0) return list.Cheats.Where(c => !c.Master && c.Group == (_group ?? CheatCatalog.KnownGroup));

        var words = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = list.Cheats.Where(c => !c.Master && words.All(w => (c.Name + " " + c.Group).Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .Take(MaxResults + 1).ToList();
        title = hits.Count == 0 ? "Nichts gefunden" : "Suche";
        tooMany = hits.Count > MaxResults;
        return hits.Take(MaxResults);
    }

    private static Row CheatRow(Cheat c, IReadOnlySet<string> enabled, bool showGroup)
    {
        var detail = c.Keys.Length == 0 ? "" : c.Keys == "verschiedene" ? "Wirkt mit Tastenkombinationen" : "Im Spiel halten: " + c.Keys;
        if (showGroup) detail = detail.Length == 0 ? c.Group : c.Group + " · " + detail;
        var row = new Row { Cheat = c, Text = c.Name, Detail = detail };
        Refresh(row, enabled);
        return row;
    }

    private static void Refresh(Row row, IReadOnlySet<string> enabled)
    {
        if (row.Cheat is not { } c) return;
        row.On = enabled.Contains(c.Id);
        row.State = c.Once ? "Ausführen" : row.On ? "AN" : "aus";
    }

    // ---------- Bedienung ----------

    /// <summary>Tastatur, solange das Menü offen ist. false = nicht verbraucht, geht ans Suchfeld.</summary>
    public bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Up: Press(MenuKey.Up); return true;
            case Key.Down: Press(MenuKey.Down); return true;
            case Key.PageUp: Press(MenuKey.PageUp); return true;
            case Key.PageDown: Press(MenuKey.PageDown); return true;
            case Key.Enter: Press(MenuKey.Select); return true;
            case Key.Escape: Back(); return true;
            default:
                if (!_search.IsFocused) _search.Focus(); // nach einem Mausklick weitertippen
                return false;
        }
    }

    private void Press(MenuKey key)
    {
        switch (key)
        {
            case MenuKey.Up: Move(-1); break;
            case MenuKey.Down: Move(1); break;
            case MenuKey.PageUp: Move(-10); break;
            case MenuKey.PageDown: Move(10); break;
            case MenuKey.Select: if (_list.SelectedItem is Row row) Activate(row); break;
            case MenuKey.Close: Back(); break;
        }
    }

    private void Move(int by)
    {
        if (_list.ItemsSource is not List<Row> rows || rows.Count == 0) return;
        int i = Math.Clamp(_list.SelectedIndex + by, 0, rows.Count - 1), step = Math.Sign(by);
        while (i >= 0 && i < rows.Count && rows[i].IsHeader) i += step; // Überschriften überspringen
        if (i >= 0 && i < rows.Count) Select(rows[i]);
    }

    private void Select(Row? row)
    {
        _list.SelectedItem = row;
        if (row is not null) _list.ScrollIntoView(row);
    }

    private void Activate(Row row)
    {
        if (row.OpensGroup is { } group) { _group = group; Build(); }
        else if (row.Cheat is { } cheat) _session.RequestCheat(cheat.Id, !_session.EnabledCheats.Contains(cheat.Id));
    }

    private void ShowResult(string id, string? problem)
    {
        var enabled = _session.EnabledCheats;
        _off.IsVisible = enabled.Count > 0;
        if (_list.ItemsSource is List<Row> rows)
            foreach (var row in rows)
            {
                Refresh(row, enabled);
                if (row.Cheat is { Once: true } c && c.Id == id && problem is null) row.State = "✓ erledigt";
            }
        if (id.Length == 0 && _group is null) Build(); // "Alle ausschalten": auch die Zahlen an den Gruppen
        _result.Text = problem;
        _result.IsVisible = problem is not null;
    }
}

internal static class VisualExtensions
{
    public static T? DataContextOf<T>(this Visual visual) where T : class => (visual as StyledElement)?.DataContext as T;
}
