using DexHub.Core.Libretro;

namespace DexHub.Core.Emulation;

/// <summary>Was eine Controller-Taste in einem Menü über dem Spiel bedeutet.</summary>
public enum MenuKey { Up, Down, PageUp, PageDown, Select, Close }

public static class MenuKeys
{
    private const short StickThreshold = 16000;

    /// <summary>Steuerkreuz oder linker Stick, sonst dieselben Tasten wie A, B, L und R im Spiel. Links/rechts blättern auch.</summary>
    public static MenuKey? From(InputSnapshot pad)
    {
        bool Has(JoypadButton b) => (pad.Buttons & (1 << (int)b)) != 0;
        if (Has(JoypadButton.Up) || pad.LeftY < -StickThreshold) return MenuKey.Up;
        if (Has(JoypadButton.Down) || pad.LeftY > StickThreshold) return MenuKey.Down;
        if (Has(JoypadButton.L) || Has(JoypadButton.Left)) return MenuKey.PageUp;
        if (Has(JoypadButton.R) || Has(JoypadButton.Right)) return MenuKey.PageDown;
        if (Has(JoypadButton.A)) return MenuKey.Select;
        if (Has(JoypadButton.B)) return MenuKey.Close;
        return null;
    }
}
