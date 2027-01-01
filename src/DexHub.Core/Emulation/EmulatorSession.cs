using System.Runtime.CompilerServices;
using System.Numerics;
using System.Collections.Concurrent;
using System.Diagnostics;
using DexHub.Core.Cheats;
using DexHub.Core.Libretro;
using DexHub.Core.Models;
using DexHub.Core.Settings;

namespace DexHub.Core.Emulation;

/// <summary>
/// Ein laufendes Spiel. Der Emulator läuft in einem eigenen Thread;
/// die Oberfläche holt sich nur die fertigen Bilder ab und gibt Tasten weiter.
/// </summary>
public sealed unsafe class EmulatorSession : ICoreHost, IDisposable
{
    public GameEntry Game { get; }
    private readonly string _corePath;
    private IAudioSink _audio;

    private Thread? _thread;
    private volatile bool _stopRequested;
    private volatile bool _paused;
    private volatile int _stateRequest; // 0 = nichts, 1 = speichern, 2 = laden

    // ---------- Ereignisse (kommen aus dem Emulator-Thread!) ----------
    /// <summary>Kurze Meldung für die Anzeige im Spielfenster.</summary>
    public event Action<string>? Message;
    /// <summary>Spiel konnte nicht gestartet werden oder ist abgestürzt.</summary>
    public event Action<string>? Failed;
    /// <summary>Der Spielstand wurde auf die Festplatte geschrieben (Pfad).</summary>
    public event Action<string>? SaveWritten;
    /// <summary>Emulator-Thread ist beendet.</summary>
    public event Action? Stopped;
    /// <summary>Select + Start wurden eine Sekunde gehalten: Spiel beenden (für reine Controller-Bedienung).</summary>
    public event Action? QuitRequested;
    private int _quitComboFrames;
    /// <summary>Eine Zusatztaste auf dem Controller wurde gedrückt, die das Fenster erledigen muss (z. B. DS-Layout).</summary>
    public event Action<HotkeyAction>? HotkeyPressed;

    /// <summary>Name des Cores, z. B. "melondsds_libretro" – Schlüssel für die Emulator-Optionen.</summary>
    public string CoreName => Path.GetFileNameWithoutExtension(_corePath);

    /// <summary>Eigene Werte für Emulator-Optionen, werden vor dem Spielstart gesetzt.</summary>
    public Dictionary<string, string> CoreOptions { get; set; } = [];

    /// <summary>Innere Auflösung der 3D-Konsolen als Vielfaches des Originals, 0 = Standard des Emulators.</summary>
    public int InternalScale { get; set; }

    private readonly ConcurrentQueue<(string Key, string Value)> _optionChanges = new();

    /// <summary>Emulator-Option während des Spiels ändern (wird vor dem nächsten Bild übernommen).</summary>
    public void RequestOptionChange(string key, string value) => _optionChanges.Enqueue((key, value));

    public EmulatorSession(GameEntry game, string corePath, IAudioSink audio)
    {
        Game = game;
        _corePath = corePath;
        _audio = audio;
    }

    public string SaveRamPath => Path.Combine(AppSettings.SavesFolder,
        Path.GetFileNameWithoutExtension(Game.RomPath) + ".srm");

    /// <summary>Schnellspeicher-Platz 0–9 (Platz 0 = ".state", wie früher).</summary>
    public int StateSlot
    {
        get => _stateSlot;
        set => _stateSlot = (value % 10 + 10) % 10;
    }
    private volatile int _stateSlot;

    public string StatePath => Path.Combine(AppSettings.StatesFolder,
        Path.GetFileNameWithoutExtension(Game.RomPath) + (_stateSlot == 0 ? ".state" : $".state{_stateSlot}"));

    /// <summary>Gibt es auf dem aktuellen Platz schon eine Schnellspeicherung?</summary>
    public bool StateSlotUsed => File.Exists(StatePath);

    /// <summary>Automatische Sicherung beim Schließen, wird beim nächsten Start geladen.</summary>
    public string AutoStatePath => Path.Combine(AppSettings.StatesFolder,
        Path.GetFileNameWithoutExtension(Game.RomPath) + ".auto.state");

    /// <summary>Beim Start dort weitermachen, wo zuletzt aufgehört wurde.</summary>
    public bool AutoResume { get; set; } = true;

    // =====================================================================
    // Steuerung von außen (UI-Thread)
    // =====================================================================

    public void Start()
    {
        if (_thread is not null) return;
        if (InputProvider is not null) InputProvider.StickAsDpad = !HasAnalogStick;
        Volatile.Write(ref _heartbeat, Stopwatch.GetTimestamp()); // auch Hänger beim Laden bemerken
        _thread = new Thread(RunLoop) { IsBackground = true, Name = "Emulator" };
        _thread.Start();
    }

    /// <summary>Zusätzliche Eingabequelle, z. B. Controller. Wird im Emulator-Thread abgefragt.</summary>
    public IInputProvider? InputProvider { get; set; }

    /// <summary>Lautstärke 0.0 – 1.0</summary>
    public float Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0f, 1f);
    }
    private volatile float _volume = 0.8f;

    /// <summary>Faktor für den Schnellvorlauf, 0 = so schnell wie möglich.</summary>
    public int FastForwardSpeed { get; set; } = 3;

    /// <summary>Halten oder Umschalten.</summary>
    public FastForwardMode FastForwardMode { get; set; } = FastForwardMode.Hold;

    private volatile bool _fastForwardKey;
    private bool _fastForwardPressedBefore, _fastForwardToggled;

    /// <summary>Zustand der Schnellvorlauf-Taste (Tastatur). Was das bedeutet, hängt vom Modus ab.</summary>
    public void SetFastForward(bool pressed) => _fastForwardKey = pressed;

    /// <summary>Berechnet, ob gerade vorgespult wird (einmal pro Bild im Emulator-Thread).</summary>
    private bool ResolveFastForward(bool pressed)
    {
        bool risingEdge = pressed && !_fastForwardPressedBefore;
        _fastForwardPressedBefore = pressed;

        if (FastForwardMode == FastForwardMode.Hold)
        {
            _fastForwardToggled = false;
            return pressed;
        }

        if (risingEdge)
        {
            _fastForwardToggled = !_fastForwardToggled;
            Log(_fastForwardToggled ? "Schnellvorlauf an" : "Schnellvorlauf aus");
            Message?.Invoke(_fastForwardToggled ? "Schnellvorlauf an" : "Schnellvorlauf aus");
        }
        return _fastForwardToggled;
    }

    /// <summary>Das Spiel ist geladen und die Schleife läuft (oder sollte laufen).</summary>
    public bool IsLoaded => _loaded;
    private volatile bool _loaded;

    /// <summary>Wie lange der Emulator schon kein Bild mehr fertig bekommen hat (Pause zählt nicht als Hänger).</summary>
    public TimeSpan Stalled => Volatile.Read(ref _heartbeat) is var beat and not 0 ? Stopwatch.GetElapsedTime(beat) : TimeSpan.Zero;
    private long _heartbeat;

    public bool IsPaused => _paused;
    public void TogglePause() => _paused = !_paused;
    public void RequestSaveState() => _stateRequest = 1;
    public void RequestLoadState() => _stateRequest = 2;

    public void Dispose()
    {
        _stopRequested = true;
        // Großzügig warten: ein 3D-Core, der mitten im Aufräumen abgewürgt wird, kann den Grafiktreiber mitreißen.
        _thread?.Join(TimeSpan.FromSeconds(12));
    }

    // ---------- Eingabe ----------
    private int _buttons;          // Tastatur, Bitmaske, Bit n = JoypadButton n
    private int _effectiveButtons; // Tastatur + Controller, gilt für das aktuelle Bild
    private volatile short _pointerX, _pointerY;
    private volatile bool _pointerPressed;

    public void SetButton(JoypadButton button, bool pressed)
    {
        int bit = 1 << (int)button;
        int old, updated;
        do
        {
            old = _buttons;
            updated = pressed ? old | bit : old & ~bit;
        } while (Interlocked.CompareExchange(ref _buttons, updated, old) != old);
    }

    /// <summary>Touchscreen/Maus. x und y von 0 bis 1 über das ganze Bild.</summary>
    public void SetPointer(double x, double y, bool pressed)
    {
        _pointerX = ToPointerCoord(x);
        _pointerY = ToPointerCoord(y);
        _pointerPressed = pressed;
    }

    private static short ToPointerCoord(double v) =>
        (short)Math.Clamp((v * 2 - 1) * 0x7FFF, -0x7FFF, 0x7FFF);

    // ---------- Bild ----------
    private readonly object _frameLock = new();
    private uint[] _front = [], _back = [];
    private int _frontW, _frontH;
    private long _frameId;

    public (int Width, int Height) FrameSize
    {
        get { lock (_frameLock) return (_frontW, _frontH); }
    }

    /// <summary>
    /// Kopiert das neueste Bild (BGRA, 32 Bit) nach dst, falls es neu ist und die Größe passt.
    /// </summary>
    /// <param name="rgba">true: Ziel ist RGBA statt BGRA (Android/OpenGL ES kann BGRA-Bilder oft nicht hochladen)</param>
    public bool CopyFrame(ref long lastFrameId, IntPtr dst, int dstRowBytes, int width, int height, bool rgba = false)
    {
        uint[] frame;
        lock (_frameLock)
        {
            if (_frameId == lastFrameId || _frontW != width || _frontH != height) return false;
            lastFrameId = _frameId;
            _reading = frame = _front; // OnVideoFrame lässt dieses Bild in Ruhe, bis wir fertig sind
        }

        // Ohne Sperre kopieren, sonst müsste der Emulator bei großen Bildern jedes Mal ein paar Millisekunden warten
        fixed (uint* src = frame)
        {
            for (int y = 0; y < height; y++)
            {
                if (!rgba)
                {
                    Buffer.MemoryCopy(src + y * width, (byte*)dst + y * dstRowBytes, dstRowBytes, width * 4);
                    continue;
                }
                var s = src + y * width;
                var d = (uint*)((byte*)dst + y * dstRowBytes);
                for (int x = 0; x < width; x++)
                {
                    uint p = s[x];
                    d[x] = (p & 0xFF00FF00) | ((p >> 16) & 0xFF) | ((p & 0xFF) << 16);
                }
            }
        }
        lock (_frameLock) _reading = null;
        return true;
    }

    private uint[]? _reading;    // wird gerade vom Fenster kopiert
    private uint[] _spare = [];  // Ersatz, falls das Fenster noch am vorletzten Bild liest

    // =====================================================================
    // Emulator-Thread
    // =====================================================================

    private LibretroCore? _core;
    private byte[]? _lastWrittenSram;

    /// <summary>Pseudo-Optionen für den Transfer Pak (gehen nicht an den Core).</summary>
    public const string TransferPakPrefix = "dexhub:transferpak-";
    public const string TransferPakRom = TransferPakPrefix + "rom", TransferPakRam = TransferPakPrefix + "ram";
    /// <summary>Pseudo-Option: diese Sicherung beim Start laden (Pfad aus <see cref="StateBackups"/>).</summary>
    public const string LoadBackup = "dexhub:sicherung";
    private const string PseudoOptionPrefix = "dexhub:";
    private const uint TransferPakGameType = 2; // mupen64plus-next: RETRO_GAME_TYPE_TRANSFERPAK

    private void RunLoop()
    {
        try
        {
            CoreCatalog.EnsureSystemFiles(CoreName);
            PrepareCheats();
            if (LibretroCore.Trace) Log("Trace: lade Core");
            _core = new LibretroCore(_corePath, this, AppSettings.SystemFolder, AppSettings.SavesFolder,
                CoreOptions.Where(o => !o.Key.StartsWith(PseudoOptionPrefix, StringComparison.Ordinal)), InternalScale);
            if (LibretroCore.Trace) Log("Trace: Core geladen");

            // N64 mit Transfer Pak (Pokémon Stadium): Game-Boy-Spiel und -Spielstand einstecken
            if (CoreOptions.TryGetValue(TransferPakRom, out var gbRom) && CoreOptions.TryGetValue(TransferPakRam, out var gbRam))
            {
                _core.OptionOverrides["mupen64plus-pak1"] = "transfer";
                _core.LoadGameSpecial(TransferPakGameType, [gbRam, gbRom, Game.RomPath]);
                Message?.Invoke("Transfer Pak: " + Path.GetFileNameWithoutExtension(gbRom));
            }
            else _core.LoadGame(Game.RomPath);
            CoreOptionStore.Save(CoreName, _core.OptionDefinitions);
            LoadSram();
            StartCheats();

            var timing = _core.AvInfo.Timing;
            if (LibretroCore.Trace) Log("Trace: Spiel geladen, öffne Ton");
            OpenAudio(timing.SampleRate);
            if (LibretroCore.Trace) Log("Trace: Ton offen");

            double fps = timing.Fps > 1 ? timing.Fps : 60;
            long ticksPerFrame = (long)(Stopwatch.Frequency / fps);
            var clock = Stopwatch.StartNew();
            long nextFrame = clock.ElapsedTicks;
            int frameCounter = 0;
            double MillisecondsLeft() => (nextFrame + ticksPerFrame - clock.ElapsedTicks) * 1000.0 / Stopwatch.Frequency;
            Func<double> millisecondsLeft = MillisecondsLeft;

            Message?.Invoke($"{Game.Title} gestartet ({_core.LibraryName})");
            StartBackups();
            Log($"Core {_core.LibraryName} {_core.LibraryVersion}, {fps:0.##} fps");

            _loaded = true;
            while (!_stopRequested && !_core.ShutdownRequested)
            {
                Volatile.Write(ref _heartbeat, Stopwatch.GetTimestamp());
                // Manche Spiele schalten unterwegs zwischen 50 und 60 Hz um (z. B. europäische GameCube-Spiele)
                if (_core.AvInfo.Timing.Fps is > 1 and var current && current != fps)
                {
                    Log($"Bildrate gewechselt: {fps:0.##} -> {current:0.##}");
                    fps = current;
                    ticksPerFrame = (long)(Stopwatch.Frequency / fps);
                }
                HandleStateRequest();
                while (_optionChanges.TryDequeue(out var change)) _core.SetOption(change.Key, change.Value);

                HandleCheatRequests();
                if (_menuOpen) HandleMenuPad(PollInputProvider());

                if (_paused || _menuOpen)
                {
                    _core.FinishPicture(TimeSpan.FromSeconds(1));
                    BackupIfDue(millisecondsLeft);
                    Thread.Sleep(16);
                    nextFrame = clock.ElapsedTicks;
                    _stats?.Restart(nextFrame);
                    continue;
                }

                // Eingaben sammeln: Tastatur (vom UI-Thread) + Controller
                var pad = WithoutMenuButtons(PollInputProvider());
                Volatile.Write(ref _effectiveButtons, Volatile.Read(ref _buttons) | pad.Buttons);
                _analog = (pad.LeftX, pad.LeftY, pad.RightX, pad.RightY);
                bool fastForward = ResolveFastForward(_fastForwardKey || pad.Has(HotkeyAction.FastForward));
                UpdateTouchCursor(pad, frameCounter);
                HandlePadHotkeys(pad);
                CheckQuitCombo();

                if (Rewind(_rewindKey || pad.Has(HotkeyAction.Rewind)))
                {
                    nextFrame += ticksPerFrame;
                    if (clock.ElapsedTicks - nextFrame > ticksPerFrame * 5) nextFrame = clock.ElapsedTicks;
                    WaitUntil(clock, nextFrame);
                    _stats?.Restart(clock.ElapsedTicks);
                    continue;
                }
                RememberForRewind(frameCounter);

                _cheats?.BeforeFrame(_core);
                if (LibretroCore.Trace && frameCounter < 3) Log($"Trace: Bild {frameCounter}");
                _core.RunFrame();
                if (LibretroCore.Trace && frameCounter < 3) Log($"Trace: Bild {frameCounter} fertig");
                FlushAudio(fastForward);
                if (_pendingState is not null) TryPendingState();
                if (frameCounter is 5 or 6 && BackupInterval > TimeSpan.Zero) WarmUpBackup();
                BackupIfDue(millisecondsLeft);

                // Etwa alle 5 Sekunden prüfen, ob das Spiel gespeichert hat
                if (++frameCounter % 300 == 0) WriteSramIfChanged();

                // Etwa alle 2 Sekunden den Pokédex direkt aus dem Arbeitsspeicher lesen
                if (frameCounter % 120 == 60) UpdateLiveDex();

                // Takt halten: auf den Zeitpunkt des nächsten Bildes warten
                if (fastForward)
                    nextFrame += FastForwardSpeed > 0 ? ticksPerFrame / FastForwardSpeed : 0;
                else
                    nextFrame += ticksPerFrame;
                long now = clock.ElapsedTicks;
                long due = nextFrame, pictureBefore = _core.PictureTicks;
                if (now - nextFrame > ticksPerFrame * 5) nextFrame = now; // zu weit hinterher -> neu anfangen
                _core.FinishPicture(Stopwatch.GetElapsedTime(now, nextFrame));
                bool blockDone = _stats is not null && !fastForward && _stats.Add(now + _core.PictureTicks - pictureBefore, due);
                WaitUntil(clock, nextFrame);
                if (_stats is null) continue;
                if (blockDone) ReportStats();
                if (blockDone || fastForward) _stats.Restart(clock.ElapsedTicks);
                else _stats.NextFrame(clock.ElapsedTicks);
            }

            WriteSramIfChanged();
            Live.LiveDexStore.Delete(AppSettings.ActiveProfile, Game.RomPath);
            var finalSram = _core.SaveRam;
            if (!finalSram.IsEmpty)
                Log($"Spielstand beim Beenden: Prüfsumme {Checksum(finalSram)}");
            _backupWriter?.Wait(5000);
            if (frameCounter > 60 && WriteAutoState()) // nicht sichern, wenn das Spiel gar nicht richtig lief
                StateBackups.ClearRunning(BackupFolder);
        }
        catch (Exception ex)
        {
            Log("Spiel abgebrochen: " + ex);
            Volatile.Write(ref _heartbeat, 0); // kein Hänger, sondern ein gemeldeter Fehler
            Failed?.Invoke(ex.Message);
        }
        finally
        {
            _core?.Dispose();
            _core = null;
            _audio.Dispose();
            Stopped?.Invoke();
        }
    }

    private Live.LiveDexReader? _liveDex;
    private string _lastLive = "";

    private void UpdateLiveDex()
    {
        if (_core is null || !Live.LiveDexReader.IsSupported(Game.Info.SaveFormat)) return;
        _liveDex ??= new Live.LiveDexReader(Game);
        var progress = _liveDex.Read(_core);
        if (progress is null) return;

        var key = $"{progress.Caught.Count}/{progress.Seen.Count}/{string.Join(",", progress.Caught.Order())}";
        if (key == _lastLive) return;
        _lastLive = key;
        Live.LiveDexStore.Write(AppSettings.ActiveProfile, Game.RomPath, progress);
    }

    private static void WaitUntil(Stopwatch clock, long targetTicks)
    {
        while (true)
        {
            long remaining = targetTicks - clock.ElapsedTicks;
            if (remaining <= 0) return;
            double ms = remaining * 1000.0 / Stopwatch.Frequency;
            if (ms > 2) Thread.Sleep((int)ms - 1); // grob schlafen …
            else Thread.SpinWait(100);             // … und den Rest genau abwarten
        }
    }

    private void OpenAudio(double sampleRate)
    {
        int rate = (int)Math.Round(sampleRate > 0 ? sampleRate : 44100);
        Log($"Core-Tonrate: {sampleRate:0.##} Hz");
        try
        {
            _audio.Open(rate);
            Log("Ton: " + _audio.Description);
        }
        catch (Exception ex)
        {
            Log("Ton fehlgeschlagen: " + ex);
            _audio.Dispose();
            _audio = new NullAudioSink();
            Message?.Invoke("Kein Ton: " + ex.Message);
        }
    }

    private void HandleStateRequest()
    {
        var request = Interlocked.Exchange(ref _stateRequest, 0);
        if (request == 0 || _core is null) return;

        if (request == 1)
        {
            var state = _core.SaveState();
            if (state is null) { Message?.Invoke("Schnellspeichern wird von diesem Core nicht unterstützt."); return; }
            Directory.CreateDirectory(AppSettings.StatesFolder);
            File.WriteAllBytes(StatePath, state);
            Message?.Invoke($"Gesichert auf Platz {_stateSlot}");
        }
        else if (File.Exists(StatePath))
        {
            Message?.Invoke(_core.LoadState(File.ReadAllBytes(StatePath))
                ? $"Platz {_stateSlot} geladen"
                : "Schnellspeicherung konnte nicht geladen werden");
        }
        else
        {
            Message?.Invoke($"Platz {_stateSlot} ist noch leer");
        }
    }

    // ---------- Automatisch fortsetzen ----------

    private void TryAutoResume()
    {
        if (!AutoResume || _core is null || !File.Exists(AutoStatePath)) return;
        LoadWhenReady(File.ReadAllBytes(AutoStatePath), "Fortgesetzt, wo du aufgehört hast", "Fortsetzen ging nicht, das Spiel startet normal");
    }

    private (byte[] State, string Success, string Failure)? _pendingState;
    private int _pendingTries;

    /// <summary>Manche Cores (Dolphin) nehmen einen Zustand erst an, wenn das Spiel schon läuft: dann nach jedem Bild erneut versuchen.</summary>
    private void LoadWhenReady(byte[] state, string success, string failure)
    {
        _pendingState = (state, success, failure);
        _pendingTries = 0;
        TryPendingState();
    }

    private void TryPendingState()
    {
        if (_pendingState is not { } pending || _core is null) return;
        if (_core.LoadState(pending.State))
        {
            _pendingState = null;
            Log(pending.Success);
            Message?.Invoke(pending.Success);
        }
        else if (++_pendingTries > 120)
        {
            _pendingState = null;
            Log(pending.Failure);
            Message?.Invoke(pending.Failure);
        }
    }

    private bool WriteAutoState()
    {
        try
        {
            var state = _core?.SaveState();
            if (state is null) return false;
            var tmp = AutoStatePath + ".tmp";
            File.WriteAllBytes(tmp, state);
            File.Move(tmp, AutoStatePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log("Automatische Sicherung fehlgeschlagen: " + ex.Message);
            return false;
        }
    }

    // ---------- Cheats ----------

    private volatile CheatEngine? _cheats;
    private readonly ConcurrentQueue<(string? Id, bool On)> _cheatRequests = new();
    private readonly ConcurrentQueue<(IReadOnlyList<Cheat> Own, string? TurnOn)> _ownCheatRequests = new();

    /// <summary>Alle Cheats dieses Spiels, null solange das Spiel noch lädt.</summary>
    public CheatList? Cheats => _cheats?.List;

    /// <summary>Kennungen der eingeschalteten Cheats.</summary>
    public IReadOnlySet<string> EnabledCheats => _cheats?.Enabled ?? new HashSet<string>();

    /// <summary>Ein Cheat wurde umgeschaltet oder ausgeführt: Kennung und Grund, warum es nicht ging (sonst null).</summary>
    public event Action<string, string?>? CheatDone;

    /// <summary>Eigene Cheats wurden gespeichert: Grund, falls es nicht ging.</summary>
    public event Action<string?>? OwnCheatsChanged;

    public void RequestCheat(string id, bool on) => _cheatRequests.Enqueue((id, on));
    /// <summary>Die Liste der eigenen Cheats ersetzen (neu, geändert oder gelöscht).</summary>
    public void RequestOwnCheats(IReadOnlyList<Cheat> own, string? turnOn) => _ownCheatRequests.Enqueue((own, turnOn));
    public void RequestCheatsOff() => _cheatRequests.Enqueue((null, false));

    /// <summary>Vor dem Laden: Citra und Dolphin lesen ihre Cheat-Datei beim Spielstart.</summary>
    private void PrepareCheats()
    {
        try
        {
            var list = CheatCatalog.Load(Game);
            if (OwnCheats.Read(AppSettings.ActiveProfile, Game.RomPath) is { Count: > 0 } own)
                list = new CheatList([.. list.Cheats, .. own], list.Note, list.NeedsRestart) { GameId = list.GameId };
            _cheats = new CheatEngine(list, Game.Info.Platform, CheatStore.Read(AppSettings.ActiveProfile, Game.RomPath));
            WriteCheatFile();
        }
        catch (Exception ex) // ohne Cheats lässt sich trotzdem spielen
        {
            Log("Cheats nicht geladen: " + ex);
            _cheats = new CheatEngine(new CheatList([], "Die Cheats konnten nicht geladen werden."), Game.Info.Platform, []);
        }
    }

    private void StartCheats()
    {
        if (_cheats is not { } cheats) return;
        cheats.Start(_core!);
        if (cheats.Enabled.Count > 0)
            Message?.Invoke(cheats.Enabled.Count == 1 ? "1 Cheat ist an" : $"{cheats.Enabled.Count} Cheats sind an");
    }

    private void WriteCheatFile()
    {
        if (_cheats is not { List.NeedsRestart: true } cheats) return;
        bool citra = Game.Info.Platform == Platform.Nintendo3DS;
        var active = cheats.List.Cheats.Where(c => cheats.Enabled.Contains(c.Id)).ToList();
        if (!citra && active.Count > 0) CoreOptions["dolphin_cheats_enabled"] = "enabled";
        CheatFiles.Write(citra ? Path.Combine(AppSettings.SavesFolder, "Citra", "cheats") : Path.Combine(AppSettings.SavesFolder, "User", "GameSettings"),
            cheats.List, citra ? "3ds" : "gcn", active);
    }

    private void HandleCheatRequests()
    {
        while (_cheats is { } cheats && _core is not null && _ownCheatRequests.TryDequeue(out var change))
        {
            string? problem = null;
            try
            {
                BackupBeforeFirstCheat();
                OwnCheats.Write(AppSettings.ActiveProfile, Game.RomPath, change.Own);
                cheats.ReplaceOwn(_core, change.Own, change.TurnOn);
                CheatStore.Write(AppSettings.ActiveProfile, Game.RomPath, cheats.Enabled);
                WriteCheatFile();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = "Nicht gespeichert: " + ex.Message;
            }
            OwnCheatsChanged?.Invoke(problem);
        }
        while (_cheats is { } cheats && _core is not null && _cheatRequests.TryDequeue(out var request))
        {
            string? problem = null;
            try
            {
                BackupBeforeFirstCheat();
                if (request.Id is null) cheats.Clear(_core);
                else if (cheats.List.Find(request.Id) is { Once: true }) problem = cheats.RunOnce(_core, request.Id);
                else cheats.SetEnabled(_core, request.Id, request.On);
                CheatStore.Write(AppSettings.ActiveProfile, Game.RomPath, cheats.Enabled);
                WriteCheatFile();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = "Nicht gespeichert: " + ex.Message;
            }
            CheatDone?.Invoke(request.Id ?? "", problem);
        }
    }

    /// <summary>Cheats können einen Spielstand verderben: den jetzigen aufheben, bevor in diesem Spiel zum ersten Mal einer benutzt wird.</summary>
    private void BackupBeforeFirstCheat()
    {
        if (CheatStore.Exists(AppSettings.ActiveProfile, Game.RomPath) || !File.Exists(SaveRamPath)) return;
        CopySaveToBackups("vor-Cheats_");
    }

    private void CopySaveToBackups(string note = "") =>
        File.Copy(SaveRamPath, Path.Combine(AppSettings.BackupsFolder,
            $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{note}{AppSettings.SafeName(AppSettings.ActiveProfile)}_{Path.GetFileName(SaveRamPath)}"), overwrite: true);

    // ---------- Menü über dem Spiel (Cheats) ----------

    private volatile bool _menuOpen;
    private bool _menuButtonsHeld;
    private MenuKey? _menuKey;
    private long _menuRepeat;

    /// <summary>Solange ein Menü offen ist, steht das Spiel und der Controller steuert das Menü.</summary>
    public bool MenuOpen
    {
        get => _menuOpen;
        set => _menuOpen = value;
    }

    /// <summary>Controller-Taste im Menü (aus dem Emulator-Thread).</summary>
    public event Action<MenuKey>? MenuPressed;

    private void HandleMenuPad(InputSnapshot pad)
    {
        bool toggle = (pad.Hotkeys & ~_previousPadHotkeys & (1 << (int)HotkeyAction.CheatMenu)) != 0;
        _previousPadHotkeys = pad.Hotkeys;

        var key = toggle ? MenuKey.Close : MenuKeys.From(pad);
        long now = Stopwatch.GetTimestamp();
        if (!_menuButtonsHeld)
        {
            // Die Taste, mit der das Menü geöffnet wurde, zählt erst nach dem Loslassen
            (_menuButtonsHeld, _menuKey, _menuRepeat) = (true, key, long.MaxValue);
            return;
        }
        if (key is null) { _menuKey = null; return; }
        bool repeats = key is MenuKey.Up or MenuKey.Down or MenuKey.PageUp or MenuKey.PageDown;
        if (key == _menuKey && !(repeats && now >= _menuRepeat)) return;
        _menuRepeat = now + (long)((key == _menuKey ? 0.07 : 0.4) * Stopwatch.Frequency);
        _menuKey = key;
        MenuPressed?.Invoke(key.Value);
    }

    /// <summary>Nach dem Schließen: Was noch gedrückt ist, gehört zum Menü und nicht ins Spiel.</summary>
    private InputSnapshot WithoutMenuButtons(InputSnapshot pad)
    {
        if (!_menuButtonsHeld) return pad;
        if (MenuKeys.From(pad) is null && pad.Hotkeys == 0) { _menuButtonsHeld = false; return pad; }
        _previousPadHotkeys = pad.Hotkeys;
        return default;
    }

    // ---------- Zurückspulen ----------

    /// <summary>Wie weit man zurückspulen kann. 0 = aus. Nur für Game Boy, Color und Advance (kleine, schnelle Zustände).</summary>
    public int RewindSeconds { get; set; }

    private const int RewindEveryFrames = 2; // ein Zustand je zwei Bilder: zurück geht es doppelt so schnell
    private const long RewindMaxBytes = 128L << 20;
    private volatile bool _rewindKey;
    private RewindBuffer? _rewind;
    private byte[] _rewindState = [];
    private bool _rewinding;

    /// <summary>Zustand der Zurückspul-Taste (Tastatur).</summary>
    public void SetRewind(bool pressed) => _rewindKey = pressed;

    /// <summary>Beim Linkkabel nicht: Das andere Spiel würde nicht mit zurückgehen.</summary>
    private bool CanRewind => RewindSeconds > 0
        && Game.Info.Platform is Platform.GameBoy or Platform.GameBoyColor or Platform.GameBoyAdvance
        && !CoreOptions.Any(o => o.Key.Contains("link", StringComparison.OrdinalIgnoreCase) && o.Key.StartsWith("gambatte", StringComparison.Ordinal));

    private void RememberForRewind(int frame)
    {
        if (frame % RewindEveryFrames != 0 || _core is null || RewindSeconds <= 0) return;
        if (_rewind is null)
        {
            if (!CanRewind) { RewindSeconds = 0; return; }
            _rewind = new RewindBuffer(RewindSeconds * 60 / RewindEveryFrames, RewindMaxBytes);
        }
        int size = _core.SaveStateInto(ref _rewindState);
        if (size > 0) _rewind.Push(_rewindState.AsSpan(0, size));
    }

    /// <summary>Taste gehalten: einen Schritt zurück und dieses Bild zeigen. true = dieses Bild ist erledigt.</summary>
    private bool Rewind(bool pressed)
    {
        if (!pressed || _rewind is null || _core is null)
        {
            if (_rewinding) Message?.Invoke("Weiter geht’s");
            _rewinding = false;
            return false;
        }
        if (!_rewinding) Message?.Invoke("◀◀ Zurückspulen");
        _rewinding = true;

        if (_rewind.StepBack() is not { } state) return true; // Anfang erreicht: Bild steht, bis losgelassen wird
        _core.LoadState(state);
        Volatile.Write(ref _effectiveButtons, 0);
        _analog = default;
        _core.RunFrame();
        _audioCount = 0; // rückwärts kein Ton
        return true;
    }

    // ---------- Bildschirmfoto ----------

    private int _photoBusy;

    /// <summary>Speichert das aktuelle Spielbild in Originalauflösung (im Hintergrund, darf von jedem Thread kommen).</summary>
    public void TakeScreenshot()
    {
        uint[] pixels;
        int width, height;
        lock (_frameLock)
        {
            (width, height) = (_frontW, _frontH);
            if (width == 0 || height == 0 || Interlocked.Exchange(ref _photoBusy, 1) != 0) return;
            pixels = _front.AsSpan(0, width * height).ToArray();
        }
        var folder = Screenshots.FolderFor(AppSettings.ActiveProfile, Game.RomPath);
        var time = DateTime.Now;
        Task.Run(() =>
        {
            try
            {
                Screenshots.Write(folder, pixels, width, height, time);
                Message?.Invoke("Bildschirmfoto gespeichert (Rechtsklick auf das Spiel: Fotos)");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Message?.Invoke("Bildschirmfoto fehlgeschlagen: " + ex.Message);
            }
            finally { Volatile.Write(ref _photoBusy, 0); }
        });
    }

    // ---------- Diagnose ----------

    /// <summary>
    /// DEXHUB_DUMP=Ordner: alle 300 Bilder ein PNG und die gemessene Bildrate ausgeben.
    /// DEXHUB_STATS=1: nur die Messwerte, ohne PNG.
    /// </summary>
    private static readonly string? DumpFolder = Environment.GetEnvironmentVariable("DEXHUB_DUMP") is { Length: > 0 } dir ? dir : null;
    private readonly FrameStats? _stats =
        DumpFolder is not null || Environment.GetEnvironmentVariable("DEXHUB_STATS") == "1" ? new() : null;
    private int _dumpNumber, _reportedLatePictures;
    private long _reportedPictureTicks;
    private uint[] _dumpBuffer = [];
    private Task? _dumpWriter;

    private void ReportStats()
    {
        Log($"Diagnose: {_stats!.FramesPerSecond:0.0} Bilder/s, {_frontW}x{_frontH}, {_stats.Late} von {_stats.Frames} zu spät, längstes {_stats.LongestMs:0.0} ms" +
            (_core!.UsesHardwareRendering ? $", Bild holen im Schnitt {(_core.PictureTicks - _reportedPictureTicks) * 1000.0 / Stopwatch.Frequency / _stats.Frames:0.0} ms, {_core.LatePictures - _reportedLatePictures} erst beim nächsten Bild" : ""));
        (_reportedPictureTicks, _reportedLatePictures) = (_core.PictureTicks, _core.LatePictures);
        if (DumpFolder is null || _frontW == 0 || _dumpWriter is { IsCompleted: false }) return;

        // Nur die Kopie hier, das Packen dauert bei 4x länger als mehrere Bilder
        int width, height;
        lock (_frameLock)
        {
            (width, height) = (_frontW, _frontH);
            if (_dumpBuffer.Length < width * height) _dumpBuffer = new uint[width * height];
            Array.Copy(_front, _dumpBuffer, width * height);
        }
        var (pixels, path) = (_dumpBuffer, Path.Combine(DumpFolder, $"{CoreName}-{++_dumpNumber:000}.png"));
        _dumpWriter = Task.Run(() =>
        {
            try { MiniPng.Write(path, pixels, width, height); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log("Diagnosebild: " + ex.Message); }
        });
    }

    // ---------- Sicherung alle paar Minuten ----------

    /// <summary>Abstand der automatischen Sicherungen. 0 = aus. Zum Testen änderbar mit DEXHUB_BACKUP_SECONDS.</summary>
    public TimeSpan BackupInterval { get; set; } =
        int.TryParse(Environment.GetEnvironmentVariable("DEXHUB_BACKUP_SECONDS"), out var s)
            ? TimeSpan.FromSeconds(s) : TimeSpan.FromMinutes(5);

    public string BackupFolder => StateBackups.FolderFor(AppSettings.ActiveProfile, Game.RomPath);

    private byte[] _backupBuffer = [];
    private Task? _backupWriter;
    private long _nextBackup;

    // ---------- Unauffälliger Moment für langsame Abzüge ----------

    private static readonly TimeSpan SlowBackup = TimeSpan.FromMilliseconds(9);
    private TimeSpan _backupTook;
    private uint _lastFrameHash;
    private int _stillFrames, _idleFrames, _flatFrames;

    /// <summary>
    /// Kurz nach dem Start zweimal abziehen: Das erste Mal belegt den Speicher (dauert am längsten, fällt hier
    /// aber nicht auf), das zweite Mal zeigt, wie lange es bei diesem Core wirklich dauert.
    /// </summary>
    private void WarmUpBackup()
    {
        long start = Stopwatch.GetTimestamp();
        _core!.SaveStateInto(ref _backupBuffer);
        _backupTook = Stopwatch.GetElapsedTime(start);
        BackupPreview(); // der erste Aufruf dauert länger, also auch jetzt
    }

    private (uint[] Pixels, int Width, int Height) BackupPreview()
    {
        lock (_frameLock)
            return _frontW > 0 && _frontH > 0 ? MiniPng.Shrink(_front, _frontW, _frontH, 320) : ([], 0, 0);
    }

    private (uint[] Pixels, int Width, int Height) _goodPreview = ([], 0, 0);
    private long _nextPreview;

    /// <summary>
    /// Kurz vor einer Sicherung einmal pro Sekunde ein Vorschaubild zurücklegen: Gesichert wird gern in einer
    /// Schwarzblende, und davon hätte man in der Auswahl nichts.
    /// </summary>
    private void RememberPreview()
    {
        long now = Stopwatch.GetTimestamp();
        if (now < _nextPreview || now < _nextBackup - 5 * Stopwatch.Frequency) return;
        _nextPreview = now + Stopwatch.Frequency;
        var preview = BackupPreview();
        if (MiniPng.ShowsSomething(preview.Pixels)) _goodPreview = preview;
    }

    /// <summary>
    /// Pause, Fenster im Hintergrund, stehendes Bild (Ladebildschirm, Textbox) oder einfarbiges Bild (Schwarzblende). Kommt das 2 Minuten lang
    /// nicht vor, reicht eine Sekunde ohne Tastendruck; nach 5 Minuten wird auf jeden Fall gesichert.
    /// </summary>
    private bool IsQuietMoment()
    {
        if (_paused || !_acceptControllerInput) return true;

        uint hash = 17, different = 0;
        lock (_frameLock)
            for (int i = 0; i < _frontW * _frontH; i += 61)
            {
                hash = hash * 31 + _front[i];
                different |= _front[i] ^ _front[0];
            }
        _flatFrames = (different & 0xFFFFFF) == 0 ? _flatFrames + 1 : 0;
        _stillFrames = hash == _lastFrameHash ? _stillFrames + 1 : 0;
        _lastFrameHash = hash;
        _idleFrames = Volatile.Read(ref _effectiveButtons) == 0 && _analog == default && !_pointerPressed ? _idleFrames + 1 : 0;
        if (_stillFrames >= 20 || _flatFrames >= 3) return true;

        var late = Stopwatch.GetElapsedTime(_nextBackup);
        return late > TimeSpan.FromMinutes(2) && _idleFrames >= 60 || late > TimeSpan.FromMinutes(5);
    }

    /// <summary>Beim Start: gewünschte Sicherung laden, nach einem Absturz die neueste, sonst normal fortsetzen.</summary>
    private void StartBackups()
    {
        _nextBackup = Stopwatch.GetTimestamp() + (long)(BackupInterval.TotalSeconds * Stopwatch.Frequency);
        try
        {
            if (CoreOptions.TryGetValue(LoadBackup, out var wanted))
            {
                // Der Zustand enthält auch den Spielstand von damals: den jetzigen vorher aufheben
                if (File.Exists(SaveRamPath))
                    CopySaveToBackups();
                LoadWhenReady(StateBackups.Read(wanted), "Sicherung geladen", "Sicherung konnte nicht geladen werden");
            }
            else if (AutoResume && StateBackups.AfterCrash(BackupFolder, SaveRamPath) is { } crash)
            {
                // Ohne eigenen Spielstand-Speicher (GameCube, Wii, 3DS) wissen wir nicht, ob danach noch im
                // Spiel gespeichert wurde – dann nur darauf hinweisen
                if (_core!.SaveRam.IsEmpty)
                {
                    Message?.Invoke($"Nicht sauber beendet. Sicherung von {crash.Time:HH:mm} Uhr: Rechtsklick auf das Spiel");
                    TryAutoResume();
                }
                else
                {
                    LoadWhenReady(StateBackups.Read(crash.Path), $"Nach Absturz fortgesetzt: Sicherung von {crash.Time:HH:mm} Uhr",
                        "Sicherung konnte nicht geladen werden");
                    return; // Merkdatei bleibt, falls es gleich wieder abstürzt
                }
            }
            else TryAutoResume();
            StateBackups.MarkRunning(BackupFolder);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log("Sicherung laden: " + ex.Message);
        }
    }

    /// <summary>
    /// Nur der Abzug aus dem Core läuft hier im Emulator-Thread, direkt nach einem Bild (also in der freien Zeit
    /// bis zum nächsten). Packen, Schreiben und Aufräumen passieren im Hintergrund.
    /// </summary>
    /// <remarks>
    /// Bei langsamen Cores (Wii, GameCube) dauert der Abzug länger als ein Bild. Dort auf einen Moment warten,
    /// in dem das niemand sieht – siehe IsQuietMoment.
    /// </remarks>
    private void BackupIfDue(Func<double> millisecondsLeft)
    {
        if (BackupInterval <= TimeSpan.Zero || _core is null) return;
        RememberPreview();
        if (Stopwatch.GetTimestamp() < _nextBackup) return;
        if (_backupTook > SlowBackup && !IsQuietMoment()) return;
        if (_backupWriter is { IsCompleted: false }) return; // Platte noch beschäftigt: beim nächsten Bild wieder schauen
        _nextBackup = Stopwatch.GetTimestamp() + (long)(BackupInterval.TotalSeconds * Stopwatch.Frequency);

        WriteSramIfChanged(); // sonst sähe der Spielstand später neuer aus als die Sicherung
        _core.FinishPicture(TimeSpan.FromSeconds(1)); // steht das Bild gleich kurz, dann wenigstens das neueste
        long start = Stopwatch.GetTimestamp();
        int size = _core.SaveStateInto(ref _backupBuffer);
        var took = Stopwatch.GetElapsedTime(start);
        // Gleich klein abgreifen: das volle Bild wäre bei 4x über 20 MB groß
        var preview = BackupPreview();
        if (_goodPreview.Pixels.Length > 0 && !MiniPng.ShowsSomething(preview.Pixels)) preview = _goodPreview;
        _goodPreview = ([], 0, 0);
        double left = millisecondsLeft(); // Zeit bis zum nächsten Bild; negativ = Bild kam zu spät
        _backupTook = took;
        _stillFrames = _flatFrames = 0;
        if (size == 0) return;

        var core = _core;
        var (buffer, folder, time) = (_backupBuffer, BackupFolder, DateTime.Now);
        _backupWriter = Task.Factory.StartNew(() =>
        {
            var priority = Thread.CurrentThread.Priority;
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.Lowest;
                size = core.UsedLength(buffer.AsSpan(0, size));
                var path = StateBackups.Write(folder, buffer.AsSpan(0, size), time, file =>
                {
                    if (preview.Pixels.Length > 0) MiniPng.Write(file, preview.Pixels, preview.Width, preview.Height);
                });
                Log($"Sicherung: {Path.GetFileName(path)}, Abzug {took.TotalMilliseconds:0.0} ms (danach {left:0.0} ms Luft), {size / 1024} KB, gepackt {new FileInfo(path).Length / 1024} KB");
            }
            catch (Exception ex)
            {
                Log("Sicherung fehlgeschlagen: " + ex.Message);
            }
            finally
            {
                Thread.CurrentThread.Priority = priority;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    // ---------- Spielstand (SRAM) ----------

    private void LoadSram()
    {
        var sram = _core!.SaveRam;
        if (sram.IsEmpty) return;

        // Eigener Spielstand, sonst einen vorhandenen übernehmen (z. B. .sav neben der ROM)
        var source = File.Exists(SaveRamPath) ? SaveRamPath : Saves.SaveLocator.Find(Game);
        if (source is null)
        {
            // Noch kein Spielstand: den leeren Anfangszustand merken, damit erst dann eine Datei
            // entsteht, wenn das Spiel wirklich speichert
            _lastWrittenSram = sram.ToArray();
            return;
        }

        var data = File.ReadAllBytes(source);
        data.AsSpan(0, Math.Min(data.Length, sram.Length)).CopyTo(sram);
        _lastWrittenSram = sram.ToArray();
        Log($"Spielstand übernommen aus {source} ({data.Length} Bytes), Prüfsumme {Checksum(sram)}");
    }

    /// <summary>Kurze Prüfsumme für die Diagnose: ändert sich, sobald sich der Spielstand ändert.</summary>
    private static string Checksum(ReadOnlySpan<byte> data)
    {
        uint hash = 2166136261;
        foreach (var b in data) hash = (hash ^ b) * 16777619;
        return hash.ToString("X8");
    }

    private bool _loggedNoSram;

    private void WriteSramIfChanged()
    {
        if (_core is null) return;
        var sram = _core.SaveRam;
        if (sram.IsEmpty) // dieser Core verwaltet Spielstände selbst
        {
            if (!_loggedNoSram) Log("Core stellt keinen Spielstand-Speicher bereit");
            _loggedNoSram = true;
            return;
        }
        if (_lastWrittenSram is not null && sram.SequenceEqual(_lastWrittenSram)) return;

        var copy = sram.ToArray();
        Directory.CreateDirectory(AppSettings.SavesFolder);
        var tmp = SaveRamPath + ".tmp";
        File.WriteAllBytes(tmp, copy);
        File.Move(tmp, SaveRamPath, overwrite: true);
        _lastWrittenSram = copy;
        Log($"Spielstand geschrieben: {SaveRamPath} ({copy.Length} Bytes, Prüfsumme {Checksum(copy)})");
        SaveWritten?.Invoke(SaveRamPath);
    }

    // =====================================================================
    // ICoreHost – wird vom Core während RunFrame() aufgerufen
    // =====================================================================

    public void OnVideoFrame(IntPtr data, int width, int height, int pitch, RetroPixelFormat format)
    {
        int count = width * height;
        lock (_frameLock)
            if (ReferenceEquals(_back, _reading)) (_back, _spare) = (_spare, _back);
        if (_back.Length != count) _back = new uint[count];

        var srcBase = (byte*)data;
        fixed (uint* dstBase = _back)
        {
            for (int y = 0; y < height; y++)
            {
                var dst = dstBase + y * width;
                var row = srcBase + (nint)y * pitch;
                switch (format)
                {
                    case RetroPixelFormat.XRGB8888:
                        var src32 = (uint*)row;
                        int i = 0;
                        for (var opaque = new Vector<uint>(0xFF000000); i <= width - Vector<uint>.Count; i += Vector<uint>.Count)
                            Unsafe.WriteUnaligned(dst + i, Unsafe.ReadUnaligned<Vector<uint>>(src32 + i) | opaque);
                        for (; i < width; i++) dst[i] = src32[i] | 0xFF000000;
                        break;

                    case RetroPixelFormat.RGB565:
                        var src565 = (ushort*)row;
                        for (int x = 0; x < width; x++)
                        {
                            uint p = src565[x];
                            uint r = (p >> 11) & 0x1F, g = (p >> 5) & 0x3F, b = p & 0x1F;
                            dst[x] = 0xFF000000 | ((r << 3 | r >> 2) << 16) | ((g << 2 | g >> 4) << 8) | (b << 3 | b >> 2);
                        }
                        break;

                    default: // XRGB1555
                        var src555 = (ushort*)row;
                        for (int x = 0; x < width; x++)
                        {
                            uint p = src555[x];
                            uint r = (p >> 10) & 0x1F, g = (p >> 5) & 0x1F, b = p & 0x1F;
                            dst[x] = 0xFF000000 | ((r << 3 | r >> 2) << 16) | ((g << 3 | g >> 2) << 8) | (b << 3 | b >> 2);
                        }
                        break;
                }
            }
        }

        // Fertiges Bild nach vorne tauschen
        lock (_frameLock)
        {
            (_front, _back) = (_back, _front);
            _frontW = width;
            _frontH = height;
            _frameId++;
        }
    }

    private short[] _audioBuffer = new short[8192];
    private int _audioCount;

    public void OnAudio(ReadOnlySpan<short> samples)
    {
        if (_audioCount + samples.Length > _audioBuffer.Length)
            Array.Resize(ref _audioBuffer, Math.Max(_audioBuffer.Length * 2, _audioCount + samples.Length));
        samples.CopyTo(_audioBuffer.AsSpan(_audioCount));
        _audioCount += samples.Length;
    }

    private void FlushAudio(bool fastForward)
    {
        var samples = _audioBuffer.AsSpan(0, _audioCount);
        _audioCount = 0;
        if (samples.IsEmpty) return;

        if (fastForward)
        {
            // Beim Vorspulen nur jedes n-te Sample abspielen: der Ton läuft schneller (und höher),
            // passt aber zur Geschwindigkeit des Bildes – wie bei einer schnell abgespielten Kassette.
            int factor = FastForwardSpeed > 0 ? FastForwardSpeed : 4;
            int frames = samples.Length / 2, kept = 0;
            for (int f = 0; f < frames; f += factor, kept++)
            {
                samples[kept * 2] = samples[f * 2];
                samples[kept * 2 + 1] = samples[f * 2 + 1];
            }
            samples = samples[..(kept * 2)];

            // Bei "unbegrenzt" läuft das Bild evtl. noch schneller: dann einfach Überschuss verwerfen
            if (_audio.QueuedSeconds > 0.1) return;
        }
        else if (_audio.QueuedSeconds > 0.15)
        {
            // Liegt schon zu viel Ton in der Warteschlange: verwerfen, damit der Ton nicht hinterherhinkt
            return;
        }

        float volume = _volume;
        if (volume < 0.999f)
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (short)(samples[i] * volume);

        _audio.Push(samples);
    }

    // ---------- Touch-Zeiger für Controller (DS) ----------

    /// <summary>Touch-Zeiger per rechtem Stick einschalten (für DS-Spiele).</summary>
    public bool UseTouchCursor { get; set; }

    /// <summary>
    /// Bereich, in dem sich der Zeiger bewegen darf (0–1 über das ganze Bild).
    /// Standard: untere Bildhälfte = unterer DS-Bildschirm.
    /// </summary>
    public double TouchAreaTop { get; set; } = 0.5;

    private double _cursorX = 0.5, _cursorY = 0.75;
    private volatile bool _cursorVisible, _cursorPressed;
    private bool _padTouching;
    private int _cursorLastMovedFrame = -1000;

    /// <summary>Position des Controller-Zeigers für die Anzeige im Spielfenster.</summary>
    public (double X, double Y, bool Visible, bool Pressed) TouchCursor =>
        (Volatile.Read(ref _cursorX), Volatile.Read(ref _cursorY), _cursorVisible, _cursorPressed);

    private volatile bool _keyboardTouch;
    /// <summary>Touch-Taste auf der Tastatur (tippt an der Stelle des Controller-Zeigers).</summary>
    public void SetKeyboardTouch(bool pressed) => _keyboardTouch = pressed;

    private void UpdateTouchCursor(InputSnapshot pad, int frame)
    {
        if (!UseTouchCursor) return;

        const float deadzone = 0.2f;
        const double speed = 0.015; // Anteil des Bildes pro Bild bei voll ausgelenktem Stick

        float sx = Math.Abs(pad.CursorX) > deadzone ? pad.CursorX : 0;
        float sy = Math.Abs(pad.CursorY) > deadzone ? pad.CursorY : 0;
        if (sx != 0 || sy != 0)
        {
            // Quadratische Kennlinie: kleine Auslenkung = feine Bewegung
            Volatile.Write(ref _cursorX, Math.Clamp(_cursorX + Math.Sign(sx) * sx * sx * speed, 0, 1));
            Volatile.Write(ref _cursorY, Math.Clamp(_cursorY + Math.Sign(sy) * sy * sy * speed, TouchAreaTop, 1));
            _cursorLastMovedFrame = frame;
        }

        bool touch = pad.Has(HotkeyAction.Touch) || _keyboardTouch;
        if (touch)
        {
            SetPointer(_cursorX, _cursorY, true);
            _padTouching = true;
            _cursorLastMovedFrame = frame;
        }
        else if (_padTouching)
        {
            SetPointer(_cursorX, _cursorY, false); // loslassen
            _padTouching = false;
        }

        _cursorPressed = touch;
        _cursorVisible = frame - _cursorLastMovedFrame < 180; // nach ca. 3 s ohne Bewegung ausblenden
    }

    private void CheckQuitCombo()
    {
        int combo = (1 << (int)JoypadButton.Select) | (1 << (int)JoypadButton.Start);
        if ((Volatile.Read(ref _effectiveButtons) & combo) == combo)
        {
            if (++_quitComboFrames == 60) QuitRequested?.Invoke(); // ca. 1 Sekunde
        }
        else
        {
            _quitComboFrames = 0;
        }
    }

    private int _previousPadHotkeys;

    /// <summary>Speichern/Laden per Controller: nur beim Drücken auslösen, nicht solange gehalten.</summary>
    private void HandlePadHotkeys(InputSnapshot pad)
    {
        int newlyPressed = pad.Hotkeys & ~_previousPadHotkeys;
        _previousPadHotkeys = pad.Hotkeys;
        if ((newlyPressed & (1 << (int)HotkeyAction.SaveState)) != 0) RequestSaveState();
        if ((newlyPressed & (1 << (int)HotkeyAction.LoadState)) != 0) RequestLoadState();
        if ((newlyPressed & (1 << (int)HotkeyAction.Screenshot)) != 0) TakeScreenshot();

        foreach (var action in new[] { HotkeyAction.NextDsLayout, HotkeyAction.SwapDsScreens, HotkeyAction.NextEffect,
                                       HotkeyAction.PreviousStateSlot, HotkeyAction.NextStateSlot,
                                       HotkeyAction.HuntPlus, HotkeyAction.HuntMinus, HotkeyAction.CheatMenu })
            if ((newlyPressed & (1 << (int)action)) != 0) HotkeyPressed?.Invoke(action);
    }

    /// <summary>
    /// Controller nur auswerten, wenn das Spielfenster vorne ist – sonst würden bei mehreren
    /// gleichzeitig laufenden Spielen alle auf denselben Controller reagieren.
    /// </summary>
    public bool AcceptControllerInput
    {
        get => _acceptControllerInput;
        set => _acceptControllerInput = value;
    }
    private volatile bool _acceptControllerInput = true;

    private (short LX, short LY, short RX, short RY) _analog;

    /// <summary>Konsole mit Analog-Stick: Pfeiltasten steuern dann (ohne Controller) den Stick.</summary>
    public bool HasAnalogStick => Game.Info.Platform is Platform.Nintendo64 or Platform.GameCube or Platform.Wii or Platform.Nintendo3DS;

    private InputSnapshot PollInputProvider()
    {
        if (InputProvider is null || !_acceptControllerInput) return default;
        try
        {
            return InputProvider.Poll();
        }
        catch (Exception ex)
        {
            InputProvider = null; // kaputter Controller-Treiber soll das Spiel nicht stören
            Log("Controller deaktiviert: " + ex.Message);
            Message?.Invoke("Controller deaktiviert: " + ex.Message);
            return default;
        }
    }

    /// <summary>Diagnose-Ausgabe im Terminal.</summary>
    private static void Log(string text) => Console.WriteLine("[DexHub] " + text);

    public void PollInput() { }

    public short GetInputState(uint port, uint device, uint index, uint id)
    {
        if (port != 0) return 0;
        switch (device & 0xFF)
        {
            case Retro.DeviceJoypad:
                int buttons = Volatile.Read(ref _effectiveButtons);
                if (id == Retro.JoypadMask) return (short)(buttons & 0xFFFF);
                return (short)((buttons >> (int)id) & 1);

            // Analog-Sticks (N64, GameCube …). Ohne Controller: Steuerkreuz/Pfeiltasten als voller Ausschlag
            case Retro.DeviceAnalog:
                var (lx, ly, rx, ry) = _analog;
                int held = Volatile.Read(ref _effectiveButtons);
                bool Has(JoypadButton b) => (held & (1 << (int)b)) != 0;
                if (index == 0)
                {
                    if (lx == 0 && ly == 0 && !HasAnalogStick)
                        return 0;
                    if (lx == 0 && ly == 0)
                    {
                        // Tastatur: Pfeiltasten bewegen den Stick
                        if (id == 0) return (short)((Has(JoypadButton.Right) ? 0x7FFF : 0) - (Has(JoypadButton.Left) ? 0x7FFF : 0));
                        return (short)((Has(JoypadButton.Down) ? 0x7FFF : 0) - (Has(JoypadButton.Up) ? 0x7FFF : 0));
                    }
                    return id == 0 ? lx : ly;
                }
                if (index == 1) return id == 0 ? rx : ry;
                if (index == 2) return (short)((held >> (int)id & 1) != 0 ? 0x7FFF : 0); // analoge Tasten (Schultertasten)
                return 0;

            case Retro.DevicePointer when index == 0:
                return id switch
                {
                    0 => _pointerX,
                    1 => _pointerY,
                    2 => (short)(_pointerPressed ? 1 : 0),
                    _ => (short)0,
                };

            default:
                return 0;
        }
    }

    public void OnCoreMessage(string message) => Message?.Invoke(message);
}
