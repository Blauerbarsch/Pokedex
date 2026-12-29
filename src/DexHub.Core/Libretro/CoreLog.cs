using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace DexHub.Core.Libretro;

/// <summary>
/// Protokoll-Schnittstelle für Cores (RETRO_ENVIRONMENT_GET_LOG_INTERFACE). Mupen64Plus-Next ruft sie ohne
/// Prüfung auf und stürzt ohne sie beim Laden ab.
/// Die C-Funktion hat variable Argumente (wie printf). Ganzzahlen und Texte kommen in den ersten Registern an,
/// deshalb genügen vier feste Parameter; was darüber hinausgeht, wird nicht ausgegeben.
/// </summary>
internal static unsafe class CoreLog
{
    private const int LevelWarn = 2;

    public static IntPtr Callback => (IntPtr)(delegate* unmanaged[Cdecl]<int, byte*, nint, nint, nint, nint, void>)&OnLog;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLog(int level, byte* format, nint a, nint b, nint c, nint d)
    {
        if (level < LevelWarn && !LibretroCore.Trace) return;
        try
        {
            var text = Format(Marshal.PtrToStringUTF8((IntPtr)format) ?? "", [a, b, c, d], OperatingSystem.IsWindows()).TrimEnd();
            if (text.Length > 0) Console.WriteLine("[Core] " + text);
        }
        catch
        {
            // Protokoll darf das Spiel nie stören
        }
    }

    /// <summary>Kleines printf für %s %d %i %u %x %p %c; Kommazahlen kommen in anderen Registern an und werden zu "?".</summary>
    internal static string Format(string format, ReadOnlySpan<nint> args, bool floatsUseSlots)
    {
        var result = new StringBuilder();
        int next = 0;
        for (int i = 0; i < format.Length; i++)
        {
            if (format[i] != '%') { result.Append(format[i]); continue; }
            if (++i >= format.Length) break;
            if (format[i] == '%') { result.Append('%'); continue; }

            bool wide = false, starred = false;
            while (i < format.Length && "-+ #0123456789.*lhzjtqI".Contains(format[i]))
            {
                if (format[i] is 'l' or 'z' or 'j' or 't' or 'q') wide = true;
                if (format[i] == '*') starred = true;
                i++;
            }
            if (i >= format.Length) break;
            if (starred) return result.Append('…').ToString(); // Breite als Argument: Zuordnung unsicher
            if (format[i] is 'f' or 'F' or 'g' or 'G' or 'e' or 'E')
            {
                if (floatsUseSlots) next++;
                result.Append('?');
                continue;
            }
            if (next >= args.Length) return result.Append('…').ToString();
            nint value = args[next++];
            result.Append(format[i] switch
            {
                's' => value == 0 ? "(null)" : Marshal.PtrToStringUTF8(value),
                'd' or 'i' => (wide ? value : (int)value).ToString(),
                'u' => wide ? ((nuint)value).ToString() : ((uint)value).ToString(),
                'x' or 'X' => wide ? value.ToString("x") : ((uint)value).ToString("x"),
                'p' => "0x" + value.ToString("x"),
                'c' => ((char)(byte)value).ToString(),
                _ => "?",
            });
        }
        return result.ToString();
    }
}
