using System.Globalization;

namespace DexHub.Core.Cheats;

/// <summary>
/// Findet die Speicheradressen von Gen 1 und 2 in jeder Sprachversion. Bekannt sind sie nur für die amerikanischen
/// Spiele; in den europäischen sind sie um ein paar Byte verschoben. Statt die Verschiebung zu raten, wird die ROM
/// selbst gefragt: Jede Stelle, an der das Programm eine Adresse anspricht, steht als Befehl darin. Das Muster, wie oft
/// benachbarte Adressen vorkommen, ist in allen Sprachen fast gleich – dort, wo es am besten passt, liegt die Variable.
/// Passt nichts eindeutig, gibt es keine Adresse: lieber kein Cheat als einer, der den falschen Speicher überschreibt.
/// </summary>
public sealed class GameBoyAddressFinder
{
    private const int Base = 0xC000, Size = 0x2000, MaxShift = 24;
    // ld a,[nn] · ld [nn],a · ld hl,nn · ld de,nn · ld bc,nn
    private static readonly byte[] Opcodes = [0xFA, 0xEA, 0x21, 0x11, 0x01];

    private readonly Dictionary<string, int> _names = [];
    private readonly SortedDictionary<int, int[]> _expected = [];
    private readonly int[][] _found = new int[Opcodes.Length][];

    /// <param name="table">adressen/*.tsv aus der Cheat-Sammlung (siehe scripts/BuildCheats.cs).</param>
    public GameBoyAddressFinder(ReadOnlySpan<byte> rom, string table)
    {
        foreach (var line in table.Split('\n'))
        {
            var p = line.Split('\t');
            if (p.Length < 2) continue;
            int address = int.Parse(p[1], NumberStyles.HexNumber);
            if (p[0].Length > 0) _names[p[0]] = address;
            else _expected[address] = [.. p.Skip(2).Select(int.Parse)];
        }

        for (int k = 0; k < Opcodes.Length; k++) _found[k] = new int[Size];
        for (int i = 0; i + 2 < rom.Length; i++)
        {
            int k = Opcodes.AsSpan().IndexOf(rom[i]);
            if (k < 0) continue;
            int address = (rom[i + 1] | rom[i + 2] << 8) - Base;
            if (address is >= 0 and < Size) _found[k][address]++;
        }
    }

    /// <summary>Adresse der Variable in diesem Spiel, null = nicht sicher gefunden.</summary>
    public int? Find(string name)
    {
        if (!_names.TryGetValue(name, out int address)) return null;

        // So viel Umgebung nehmen, dass es genug Vergleichsstellen gibt
        for (int radius = 0x40; radius <= 0x200; radius *= 2)
        {
            var around = _expected.Where(e => Math.Abs(e.Key - address) <= radius).ToList();
            if (around.Count < 12) continue;

            var scores = new double[2 * MaxShift + 1];
            for (int shift = -MaxShift; shift <= MaxShift; shift++) scores[shift + MaxShift] = Similarity(around, shift);
            int best = Array.IndexOf(scores, scores.Max());
            double second = scores.Where((_, i) => i != best).Max();
            if (scores[best] >= 0.75 && scores[best] - second >= 0.2) return address + best - MaxShift;
        }
        return null;
    }

    /// <summary>1 = die Häufigkeiten passen genau, 0 = gar nicht (Kosinus der gedämpften Anzahlen).</summary>
    private double Similarity(List<KeyValuePair<int, int[]>> around, int shift)
    {
        double both = 0, expected = 0, found = 0;
        foreach (var (address, counts) in around)
            for (int k = 0; k < Opcodes.Length; k++)
            {
                int i = address + shift - Base;
                double e = Math.Sqrt(counts[k]), f = i is >= 0 and < Size ? Math.Sqrt(_found[k][i]) : 0;
                both += e * f;
                expected += e * e;
                found += f * f;
            }
        return expected == 0 || found == 0 ? 0 : both / Math.Sqrt(expected * found);
    }
}
