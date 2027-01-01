# Hinweise zu fremder Software

## xBR

Das Verfahren zur Kantenglättung in `src/DexHub.App/Video/ScreenShaders.cs` folgt dem Shader „xBR level 2“
von Hyllian. Der Code ist für DexHub neu in SkSL geschrieben, Regeln und Gewichte stammen aus dem Original.

> Hyllian's xBR-lv2 Shader
>
> Copyright (C) 2011-2016 Hyllian - sergiogdb@gmail.com
>
> Permission is hereby granted, free of charge, to any person obtaining a copy
> of this software and associated documentation files (the "Software"), to deal
> in the Software without restriction, including without limitation the rights
> to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
> copies of the Software, and to permit persons to whom the Software is
> furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in
> all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
> IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
> FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
> LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
> OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
> THE SOFTWARE.

## Emulatorkerne

Die libretro-Cores werden unverändert vom libretro-Buildserver übernommen. Ihre Lizenzen (meist GPL) stehen in den jeweiligen Projekten.

## Cheats

Die eingebaute Cheat-Sammlung (`src/DexHub.Core/Cheats/cheats.zip`) ist aus diesen Quellen zusammengestellt, umsortiert und teilweise übersetzt; das Skript dazu ist `scripts/BuildCheats.cs`. Die Sammlung ist eine eigene Datendatei und steht unter den Lizenzen ihrer Quellen:

- Game Boy, Game Boy Advance, Nintendo 64 und Nintendo DS: [libretro-database](https://github.com/libretro/libretro-database), [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/)
- Nintendo 3DS: [Sharkive](https://github.com/FlagBrew/Sharkive) von FlagBrew, [GPL-3.0](https://www.gnu.org/licenses/gpl-3.0.html)
- GameCube: europäische Action-Replay-Codes, gesammelt auf [Almar’s Guides](https://almarsguides.com), dazu Spieldateien von [Dolphin](https://github.com/dolphin-emu/dolphin), [GPL-2.0 oder neuer](https://www.gnu.org/licenses/old-licenses/gpl-2.0.html)
- Deutsche Namen und Nummern von Pokémon, Items und Attacken: [PokeAPI](https://github.com/PokeAPI/pokeapi)
- Speicheradressen von Gen 1 bis 3: Dokumentation der [pret-Projekte](https://github.com/pret) (nur Adressen, kein Code)
