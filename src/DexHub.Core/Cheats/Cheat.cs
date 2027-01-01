namespace DexHub.Core.Cheats;

/// <summary>Speicher des laufenden Spiels, angesprochen mit den Adressen der Konsole.</summary>
public interface ICheatMemory
{
    /// <summary>false, wenn der Bereich nicht bekannt ist.</summary>
    bool ReadAddress(ulong address, Span<byte> destination);
    bool WriteAddress(ulong address, ReadOnlySpan<byte> source);
    Span<byte> SaveRam { get; }
}

/// <summary>Was die Cheats vom Emulator-Core brauchen. Nur aus dem Emulator-Thread aufrufen.</summary>
public interface ICheatCore : ICheatMemory
{
    void CheatReset();
    void CheatSet(uint index, bool enabled, string code);
}

/// <summary>Ein Cheat: entweder ein Code für den Emulator-Core oder eine eigene Funktion, die in den Spielspeicher schreibt.</summary>
public sealed class Cheat
{
    /// <summary>Gruppe und Name – damit merkt sich DexHub, was eingeschaltet ist.</summary>
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }

    /// <summary>Tasten, die man im Spiel halten muss ("L+R"), leer = wirkt von allein.</summary>
    public string Keys { get; init; } = "";

    /// <summary>Gehört zu den bekannten Cheats, die ganz oben stehen.</summary>
    public bool Known { get; init; }

    /// <summary>Grundcode, den alle anderen Codes dieses Spiels brauchen. Läuft unsichtbar mit.</summary>
    public bool Master { get; init; }

    /// <summary>Wirkt einmal beim Auswählen (z. B. Item geben), statt eingeschaltet zu bleiben.</summary>
    public bool Once { get; init; }

    /// <summary>Aus dieser Gruppe kann immer nur ein Cheat an sein (z. B. "Wildes Pokémon aussuchen").</summary>
    public bool Exclusive { get; init; }

    public string? Code { get; init; }

    /// <summary>Eigene Funktion; läuft vor jedem Bild, bei <see cref="Once"/> einmal. Ergebnis: Grund, warum es nicht ging.</summary>
    public Func<ICheatMemory, string?>? Apply { get; init; }
}

/// <summary>Alle Cheats eines Spiels.</summary>
/// <param name="Cheats">In Anzeigereihenfolge, nach Gruppen sortiert.</param>
/// <param name="Note">Hinweis für das Menü, z. B. warum es nichts gibt.</param>
/// <param name="NeedsRestart">Der Emulator liest Cheats nur beim Spielstart.</param>
public sealed record CheatList(IReadOnlyList<Cheat> Cheats, string? Note = null, bool NeedsRestart = false)
{
    /// <summary>Kennung des Spiels beim Emulator (GameCube, 3DS), für dessen Cheat-Datei.</summary>
    public string GameId { get; init; } = "";

    private Dictionary<string, Cheat>? _byId;
    public Cheat? Find(string id) => (_byId ??= Cheats.ToDictionary(c => c.Id)).GetValueOrDefault(id);
}
