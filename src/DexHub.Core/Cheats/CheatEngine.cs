using DexHub.Core.Models;

namespace DexHub.Core.Cheats;

/// <summary>
/// Hält die eingeschalteten Cheats eines laufenden Spiels in Kraft. Nur aus dem Emulator-Thread benutzen.
/// </summary>
public sealed class CheatEngine(CheatList list, Platform platform, IEnumerable<string> enabled)
{
    private readonly HashSet<string> _enabled = [.. enabled.Where(id => list.Find(id) is { Once: false, Master: false })];
    private Cheat[] _everyFrame = [];

    public CheatList List => list;

    /// <summary>Kopie, damit das Fenster sie gefahrlos lesen kann.</summary>
    public IReadOnlySet<string> Enabled { get; private set; } = new HashSet<string>();

    /// <summary>Nach dem Laden des Spiels: alles einschalten, was beim letzten Mal an war.</summary>
    public void Start(ICheatCore core)
    {
        Publish();
        if (_enabled.Count > 0 && !list.NeedsRestart) ApplyCodes(core);
    }

    /// <summary>Schaltet um und gibt zurück, ob sich etwas geändert hat.</summary>
    public bool SetEnabled(ICheatCore core, string id, bool on)
    {
        if (list.Find(id) is not { Once: false, Master: false } cheat) return false;
        bool changed = on ? _enabled.Add(id) : _enabled.Remove(id);
        if (!changed) return false;
        if (on && cheat.Exclusive)
            _enabled.RemoveWhere(other => other != id && list.Find(other) is { Exclusive: true } o && o.Group == cheat.Group);
        Publish();
        if (!list.NeedsRestart && cheat.Code is not null) ApplyCodes(core);
        return true;
    }

    public void Clear(ICheatCore core)
    {
        bool codes = _enabled.Any(id => list.Find(id)?.Code is not null);
        _enabled.Clear();
        Publish();
        if (codes && !list.NeedsRestart) ApplyCodes(core);
    }

    /// <summary>Einmal-Cheat ausführen. Ergebnis: Grund, warum es nicht ging, sonst null.</summary>
    public string? RunOnce(ICheatMemory memory, string id) =>
        list.Find(id) is { Once: true, Apply: { } apply } ? apply(memory) : "Diesen Cheat gibt es hier nicht.";

    /// <summary>Vor jedem Bild: eigene Cheats in den Spielspeicher schreiben.</summary>
    public void BeforeFrame(ICheatMemory memory)
    {
        foreach (var cheat in _everyFrame) cheat.Apply!(memory);
    }

    /// <summary>Was an ist, in Anzeigereihenfolge; mit dem Grundcode des Spiels vorneweg, falls es einen braucht.</summary>
    public IEnumerable<Cheat> ActiveCodes()
    {
        var active = list.Cheats.Where(c => c.Code is not null && _enabled.Contains(c.Id)).ToList();
        return active.Count == 0 ? [] : list.Cheats.Where(c => c.Master).Concat(active);
    }

    private void Publish()
    {
        Enabled = new HashSet<string>(_enabled);
        _everyFrame = list.Cheats.Where(c => c.Apply is not null && _enabled.Contains(c.Id)).ToArray();
    }

    /// <summary>
    /// Immer alles neu setzen: mGBA beachtet "aus" nicht und wirft alle Codes in einen Topf,
    /// einzeln ausschalten ginge dort also gar nicht.
    /// </summary>
    private void ApplyCodes(ICheatCore core)
    {
        core.CheatReset();
        uint index = 0;
        foreach (var cheat in ActiveCodes()) core.CheatSet(index++, true, CodeFor(platform, cheat.Code!));
    }

    /// <summary>gambatte trennt mehrere Codes mit Strichpunkt, alle anderen mit Plus.</summary>
    internal static string CodeFor(Platform platform, string code) =>
        platform is Platform.GameBoy or Platform.GameBoyColor ? code.Replace('+', ';') : code;
}
