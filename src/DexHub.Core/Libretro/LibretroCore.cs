using System.Diagnostics;
using System.Runtime.InteropServices;
using DexHub.Core.Cheats;

namespace DexHub.Core.Libretro;

/// <summary>Eine Einstellung, die ein Core anbietet (z. B. Farbkorrektur).</summary>
/// <param name="Key">Interner Name, z. B. "mgba_color_correction".</param>
/// <param name="Description">Beschreibung vom Core (meist Englisch).</param>
/// <param name="Values">Mögliche Werte, der erste ist der Standard.</param>
public sealed record CoreOptionDefinition(string Key, string Description, string[] Values);

/// <summary>Was der Core von seiner Umgebung (dem "Frontend", also uns) braucht.</summary>
public interface ICoreHost
{
    void OnVideoFrame(IntPtr data, int width, int height, int pitch, RetroPixelFormat format);
    void OnAudio(ReadOnlySpan<short> interleavedStereo);
    void PollInput();
    short GetInputState(uint port, uint device, uint index, uint id);
    void OnCoreMessage(string message);
}

/// <summary>
/// Lädt einen libretro-Core (DLL/dylib) und spricht direkt mit ihm.
/// Wichtig: Alle Methoden müssen vom selben Thread aufgerufen werden, und es darf
/// immer nur ein Core gleichzeitig geladen sein (libretro-Cores haben globalen Zustand).
/// </summary>
public sealed unsafe class LibretroCore : ICheatCore, IDisposable
{
    private IntPtr _lib;
    private readonly ICoreHost _host;
    private readonly string _corePath;

    // Funktionen des Cores
    private readonly RetroFn.Void _retroInit, _retroDeinit, _retroRun, _retroReset, _retroUnloadGame;
    private readonly RetroFn.GetSystemInfo _getSystemInfo;
    private readonly RetroFn.GetSystemAvInfo _getAvInfo;
    private readonly RetroFn.LoadGame _loadGame;
    private readonly RetroFn.SetControllerPortDevice _setControllerPortDevice;
    private readonly RetroFn.SerializeSize _serializeSize;
    private readonly RetroFn.Serialize _serialize, _unserialize;
    private readonly RetroFn.GetMemoryData _getMemoryData;
    private readonly RetroFn.GetMemorySize _getMemorySize;

    // Unsere Callbacks. Als Felder gespeichert, damit der Garbage Collector sie nicht wegräumt,
    // solange der Core sie noch aufrufen kann.
    private readonly RetroFn.Environment _environmentCb;
    private readonly RetroFn.VideoRefresh _videoCb;
    private readonly RetroFn.AudioSample _audioSampleCb;
    private readonly RetroFn.AudioSampleBatch _audioBatchCb;
    private readonly RetroFn.InputPoll _inputPollCb;
    private readonly RetroFn.InputState _inputStateCb;

    // Speicher, den wir für den Core angelegt haben und am Ende freigeben müssen
    private readonly List<IntPtr> _allocations = [];
    private readonly Dictionary<string, IntPtr> _stringCache = [];
    private IntPtr _romData;
    private IntPtr _gameInfoExt;
    private readonly HashSet<uint> _loggedUnknown = [];

    // Core-Optionen ("Variablen")
    private readonly Dictionary<string, string> _variables = [];
    private bool _variablesChanged;

    private readonly string _systemDirectory;
    private readonly string _saveDirectory;
    private bool _initialized, _gameLoaded;

    public string LibraryName { get; }
    private string LibraryNameOrPath => LibraryName ?? Path.GetFileName(_corePath);
    public string LibraryVersion { get; }
    public bool NeedFullPath { get; }
    public RetroPixelFormat PixelFormat { get; private set; } = RetroPixelFormat.XRGB1555;
    public RetroSystemAvInfo AvInfo { get; private set; }
    public bool ShutdownRequested { get; private set; }

    /// <summary>Optionen, die wir abweichend vom Standard setzen wollen (vor LoadGame füllen).</summary>
    public Dictionary<string, string> OptionOverrides { get; } = [];

    private readonly int _internalScale;

    private readonly List<CoreOptionDefinition> _optionDefinitions = [];

    /// <summary>Alle Optionen, die der Core angemeldet hat.</summary>
    public IReadOnlyList<CoreOptionDefinition> OptionDefinitions => _optionDefinitions;

    /// <summary>Option während des Spiels ändern (nur aus dem Emulator-Thread aufrufen).</summary>
    public void SetOption(string key, string value)
    {
        OptionOverrides[key] = value;
        _variables[key] = value;
        _variablesChanged = true;
    }

    /// <param name="options">Eigene Werte für Optionen. Schon hier nötig: Dolphin liest sie, bevor ein Spiel geladen ist.</param>
    /// <param name="internalScale">Innere Auflösung, 0 = Standard des Cores. Werte in <paramref name="options"/> gehen vor.</param>
    public LibretroCore(string corePath, ICoreHost host, string systemDirectory, string saveDirectory,
        IEnumerable<KeyValuePair<string, string>>? options = null, int internalScale = 0)
    {
        foreach (var (key, value) in options ?? []) OptionOverrides[key] = value;
        _internalScale = internalScale;
        _corePath = corePath;
        _host = host;
        _systemDirectory = systemDirectory;
        _saveDirectory = saveDirectory;
        Directory.CreateDirectory(systemDirectory);
        Directory.CreateDirectory(saveDirectory);

        _lib = NativeLibrary.Load(corePath);
        try
        {
            var apiVersion = Bind<RetroFn.ApiVersion>("retro_api_version")();
            if (apiVersion != 1)
                throw new InvalidOperationException($"Unbekannte libretro-API-Version {apiVersion}.");

            _retroInit = Bind<RetroFn.Void>("retro_init");
            _retroDeinit = Bind<RetroFn.Void>("retro_deinit");
            _retroRun = Bind<RetroFn.Void>("retro_run");
            _retroReset = Bind<RetroFn.Void>("retro_reset");
            _retroUnloadGame = Bind<RetroFn.Void>("retro_unload_game");
            _getSystemInfo = Bind<RetroFn.GetSystemInfo>("retro_get_system_info");
            _getAvInfo = Bind<RetroFn.GetSystemAvInfo>("retro_get_system_av_info");
            _loadGame = Bind<RetroFn.LoadGame>("retro_load_game");
            _setControllerPortDevice = Bind<RetroFn.SetControllerPortDevice>("retro_set_controller_port_device");
            _serializeSize = Bind<RetroFn.SerializeSize>("retro_serialize_size");
            _serialize = Bind<RetroFn.Serialize>("retro_serialize");
            _unserialize = Bind<RetroFn.Serialize>("retro_unserialize");
            _getMemoryData = Bind<RetroFn.GetMemoryData>("retro_get_memory_data");
            _getMemorySize = Bind<RetroFn.GetMemorySize>("retro_get_memory_size");

            _environmentCb = OnEnvironment;
            _videoCb = OnVideoRefresh;
            _audioSampleCb = OnAudioSample;
            _audioBatchCb = OnAudioSampleBatch;
            _inputPollCb = () => _host.PollInput();
            _inputStateCb = (port, device, index, id) => _host.GetInputState(port, device, index, id);

            // Laut libretro-Spezifikation: Environment VOR retro_init setzen
            Bind<RetroFn.SetCallback>("retro_set_environment")(Marshal.GetFunctionPointerForDelegate(_environmentCb));
            Bind<RetroFn.SetCallback>("retro_set_video_refresh")(Marshal.GetFunctionPointerForDelegate(_videoCb));
            Bind<RetroFn.SetCallback>("retro_set_audio_sample")(Marshal.GetFunctionPointerForDelegate(_audioSampleCb));
            Bind<RetroFn.SetCallback>("retro_set_audio_sample_batch")(Marshal.GetFunctionPointerForDelegate(_audioBatchCb));
            Bind<RetroFn.SetCallback>("retro_set_input_poll")(Marshal.GetFunctionPointerForDelegate(_inputPollCb));
            Bind<RetroFn.SetCallback>("retro_set_input_state")(Marshal.GetFunctionPointerForDelegate(_inputStateCb));

            _retroInit();
            _initialized = true;

            var info = new RetroSystemInfo();
            _getSystemInfo(ref info);
            LibraryName = Marshal.PtrToStringUTF8(info.LibraryName) ?? "?";
            LibraryVersion = Marshal.PtrToStringUTF8(info.LibraryVersion) ?? "?";
            NeedFullPath = info.NeedFullpath != 0;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private T Bind<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_lib, name));

    // =====================================================================
    // Öffentliche Steuerung
    // =====================================================================

    public void LoadGame(string romPath)
    {
        var game = new RetroGameInfo { Path = Utf8(romPath) };

        // Manche Cores wollen den Pfad, andere die Daten im Speicher
        if (!NeedFullPath)
        {
            var bytes = File.ReadAllBytes(romPath);
            _romData = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, _romData, bytes.Length);
            game.Data = _romData;
            game.Size = (nuint)bytes.Length;
        }

        // Erweiterte Infos für Cores, die danach fragen (z. B. melonDS DS für den Spielstand-Namen)
        var ext = new RetroGameInfoExt
        {
            FullPath = game.Path,
            Dir = Utf8(Path.GetDirectoryName(romPath) ?? ""),
            Name = Utf8(Path.GetFileNameWithoutExtension(romPath)),
            Ext = Utf8(Path.GetExtension(romPath).TrimStart('.').ToLowerInvariant()),
            Data = game.Data,
            Size = game.Size,
            PersistentData = (byte)(game.Data != IntPtr.Zero ? 1 : 0), // unser ROM-Speicher bleibt gültig
        };
        _gameInfoExt = Marshal.AllocHGlobal(Marshal.SizeOf<RetroGameInfoExt>());
        Marshal.StructureToPtr(ext, _gameInfoExt, false);

        if (!_loadGame(ref game))
            throw new InvalidOperationException($"Der Core „{LibraryName}“ konnte das Spiel nicht laden.");
        AfterLoad();
    }

    /// <summary>
    /// Mehrere Dateien zusammen laden ("Subsystem"), z. B. N64-Spiel + Game-Boy-Spiel im Transfer Pak.
    /// Die Dateien liest der Core selbst (nur Pfade).
    /// </summary>
    public void LoadGameSpecial(uint gameType, string[] paths)
    {
        if (!NativeLibrary.TryGetExport(_lib, "retro_load_game_special", out var fn))
            throw new InvalidOperationException($"Der Core „{LibraryName}“ kann keine Zusatz-Module laden.");
        var load = Marshal.GetDelegateForFunctionPointer<RetroFn.LoadGameSpecial>(fn);

        int size = Marshal.SizeOf<RetroGameInfo>();
        var array = Marshal.AllocHGlobal(size * paths.Length);
        _allocationsHGlobal.Add(array);
        for (int i = 0; i < paths.Length; i++)
            Marshal.StructureToPtr(new RetroGameInfo { Path = Utf8(paths[i]) }, array + i * size, false);

        if (!load(gameType, array, (nuint)paths.Length))
            throw new InvalidOperationException($"Der Core „{LibraryName}“ konnte die Spiele nicht laden.");
        AfterLoad();
    }

    private readonly List<IntPtr> _allocationsHGlobal = [];

    private void AfterLoad()
    {
        _gameLoaded = true;

        var av = new RetroSystemAvInfo();
        _getAvInfo(ref av);
        AvInfo = av;

        _setControllerPortDevice(0, Retro.DeviceJoypad);
        StartHwRendering();
    }

    /// <summary>Emuliert genau ein Bild (bei Game Boy also ca. 1/60 Sekunde).</summary>
    public void RunFrame() => _retroRun();

    public void Reset() => _retroReset();

    /// <summary>Direkter Zugriff auf einen Speicherbereich des Spiels, z. B. den Spielstand (SRAM).</summary>
    public Span<byte> GetMemory(uint id)
    {
        var ptr = _getMemoryData(id);
        var size = (int)_getMemorySize(id);
        return ptr == IntPtr.Zero || size <= 0 ? Span<byte>.Empty : new Span<byte>((void*)ptr, size);
    }

    /// <summary>
    /// Spielstand-Speicher. Bewusst jedes Mal beim Core abfragen: Manche Cores (z. B. melonDS DS)
    /// legen den Speicher neu an oder gleichen ihn erst bei dieser Abfrage ab.
    /// </summary>
    public Span<byte> SaveRam => GetMemory(Retro.MemorySaveRam);
    public Span<byte> SystemRam => GetMemory(Retro.MemorySystemRam);

    // ---------- Speicher per Adresse (vom Core gemeldete Speicherbereiche) ----------

    private readonly List<(IntPtr Ptr, ulong Offset, ulong Start, ulong Select, ulong Len)> _memoryMap = [];

    private void ReadMemoryMaps(IntPtr data)
    {
        if (data == IntPtr.Zero) return;
        var map = Marshal.PtrToStructure<RetroMemoryMap>(data);
        _memoryMap.Clear();
        int size = Marshal.SizeOf<RetroMemoryDescriptor>();
        for (int i = 0; i < map.NumDescriptors && i < 256; i++)
        {
            var d = Marshal.PtrToStructure<RetroMemoryDescriptor>(map.Descriptors + i * size);
            if (d.Ptr == IntPtr.Zero || d.Len == 0) continue;
            _memoryMap.Add((d.Ptr, d.Offset, d.Start, d.Select, d.Len));
        }
    }

    /// <summary>
    /// Liest Speicher an einer Adresse des emulierten Systems (z. B. 0x03005D90 beim GBA).
    /// false, wenn der Bereich nicht bekannt ist.
    /// </summary>
    public bool ReadAddress(ulong address, Span<byte> destination)
    {
        var memory = At(address, destination.Length);
        if (memory.IsEmpty) return false;
        memory.CopyTo(destination);
        return true;
    }

    /// <summary>Schreibt Speicher an einer Adresse des emulierten Systems. false, wenn der Bereich nicht bekannt ist.</summary>
    public bool WriteAddress(ulong address, ReadOnlySpan<byte> source)
    {
        var memory = At(address, source.Length);
        if (memory.IsEmpty) return false;
        source.CopyTo(memory);
        return true;
    }

    private Span<byte> At(ulong address, int length)
    {
        foreach (var (ptr, offset, start, select, len) in _memoryMap)
        {
            bool inside = select == 0
                ? address >= start && address + (ulong)length <= start + len
                : (address & select) == (start & select) && address - start + (ulong)length <= len;
            if (inside) return new Span<byte>((void*)(ptr + (nint)(offset + address - start)), length);
        }
        return default;
    }

    // ---------- Cheats ----------

    /// <summary>Alle Cheats des Cores ausschalten.</summary>
    public void CheatReset()
    {
        if (NativeLibrary.TryGetExport(_lib, "retro_cheat_reset", out var fn)) Marshal.GetDelegateForFunctionPointer<RetroFn.Void>(fn)();
    }

    public void CheatSet(uint index, bool enabled, string code)
    {
        if (!NativeLibrary.TryGetExport(_lib, "retro_cheat_set", out var fn)) return;
        var text = Marshal.StringToCoTaskMemUTF8(code);
        try { Marshal.GetDelegateForFunctionPointer<RetroFn.CheatSet>(fn)(index, enabled, text); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    /// <summary>
    /// Dolphin wartet in retro_serialize_size auf seinen CPU-Thread – im Einzelkern-Modus ist das der aufrufende
    /// Thread selbst, das Spiel bleibt für immer stehen. Der Abzug selbst hat das Problem nicht. Deshalb dort
    /// nicht fragen, sondern großzügig Platz anbieten (Wii: 88 MB Arbeitsspeicher plus Grafikdaten).
    /// </summary>
    private const int DolphinStateSize = 256 * 1024 * 1024;
    private bool IsDolphin => Path.GetFileName(_corePath).StartsWith("dolphin", StringComparison.Ordinal);

    public byte[]? SaveState()
    {
        byte[] buffer = [];
        int size = SaveStateInto(ref buffer);
        return size == 0 ? null : buffer.AsSpan(0, UsedLength(buffer.AsSpan(0, size))).ToArray();
    }

    /// <summary>
    /// Wie SaveState, aber in einen wiederverwendeten Puffer – ohne neuen Speicher, damit es beim Spielen nicht ruckelt.
    /// </summary>
    /// <returns>Größe des Zustands, 0 = nicht möglich.</returns>
    public int SaveStateInto(ref byte[] buffer)
    {
        int size = IsDolphin ? DolphinStateSize : (int)_serializeSize();
        if (size <= 0) return 0;
        if (buffer.Length < size) buffer = GC.AllocateArray<byte>(size + (IsDolphin ? 0 : size / 8), pinned: true);
        fixed (byte* p = buffer)
            return _serialize((IntPtr)p, (nuint)size) ? size : 0;
    }

    /// <summary>Dolphin füllt den angebotenen Platz nicht aus: die Nullen am Ende weglassen. LoadState ergänzt sie wieder.</summary>
    public int UsedLength(ReadOnlySpan<byte> state) =>
        IsDolphin ? state.LastIndexOfAnyExcept((byte)0) + 1 : state.Length;

    public bool LoadState(byte[] state)
    {
        if (IsDolphin && state.Length < DolphinStateSize) Array.Resize(ref state, DolphinStateSize);
        fixed (byte* p = state)
            return _unserialize((IntPtr)p, (nuint)state.Length);
    }

    // =====================================================================
    // Callbacks vom Core
    // =====================================================================

    private void OnVideoRefresh(IntPtr data, uint width, uint height, nuint pitch)
    {
        // 3D-Cores: das Bild liegt in unserem OpenGL-Framebuffer
        if (data == HwFrameBufferValid)
        {
            if (_hwFramebuffer is null || width == 0 || height == 0) return;
            _pictureReader ??= (pixels, w, h, rowBytes) => _host.OnVideoFrame(pixels, w, h, rowBytes, RetroPixelFormat.XRGB8888);
            if (_hwFramebuffer.Pending) { LatePictures++; CollectPicture(); } // voriges Bild wurde nicht rechtzeitig fertig

            long start = Stopwatch.GetTimestamp();
            _hwFramebuffer.Request((int)width, (int)height, _hwCallback.BottomLeftOrigin, _pictureReader);
            PictureTicks += Stopwatch.GetTimestamp() - start;
            if (ReadDirectly) CollectPicture();
            return;
        }
        // data == 0 heißt: Bild ist unverändert ("dupe")
        if (data != IntPtr.Zero)
            _host.OnVideoFrame(data, (int)width, (int)height, (int)pitch, PixelFormat);
    }

    /// <summary>DEXHUB_SYNC_READ=1: Bild wie früher sofort abholen und dabei auf die Grafikkarte warten (zum Vergleichen).</summary>
    private static readonly bool ReadDirectly = Environment.GetEnvironmentVariable("DEXHUB_SYNC_READ") == "1";
    private HwFramebuffer.PictureReader? _pictureReader;

    /// <summary>Rechenzeit für das Zurückholen der 3D-Bilder, fortlaufend (Stopwatch-Ticks). Warten in FinishPicture zählt nicht.</summary>
    public long PictureTicks { get; private set; }

    /// <summary>Wie viele 3D-Bilder erst beim nächsten Bild fertig waren, fortlaufend.</summary>
    public int LatePictures { get; private set; }

    /// <summary>
    /// Holt das zuletzt gezeichnete 3D-Bild ab. In der freien Zeit bis zum nächsten Bild aufrufen: So wartet niemand
    /// auf die Grafikkarte, und das Bild erscheint trotzdem, sobald sie fertig ist.
    /// </summary>
    /// <param name="limit">So lange höchstens warten. Ist es dann nicht fertig, kommt es beim nächsten Bild mit.</param>
    public void FinishPicture(TimeSpan limit)
    {
        if (_hwFramebuffer is { Pending: true } && _hwFramebuffer.WaitReady(limit)) CollectPicture();
    }

    private void CollectPicture()
    {
        long start = Stopwatch.GetTimestamp();
        _hwFramebuffer!.Collect(_hwCallback.BottomLeftOrigin, _pictureReader!);
        PictureTicks += Stopwatch.GetTimestamp() - start;
    }

    // =====================================================================
    // 3D-Grafik (OpenGL) – für N64, GameCube, 3DS
    // =====================================================================

    private const uint HwContextOpenGl = 1, HwContextOpenGlCore = 3;
    private static readonly IntPtr HwFrameBufferValid = -1;

    private RetroHwRenderCallback _hwCallback;
    private bool _hwRequested;
    private IGlContext? _gl;
    private HwFramebuffer? _hwFramebuffer;
    private RetroFn.GetCurrentFramebuffer? _getFramebufferCb;
    private RetroFn.GetProcAddress? _getProcAddressCb;

    /// <summary>Ob dieser Core 3D-Grafik nutzt (dann läuft ein OpenGL-Kontext mit).</summary>
    public bool UsesHardwareRendering => _hwRequested;

    private bool AcceptHwRender(IntPtr data)
    {
        if (GlContextFactory.Create is null || data == IntPtr.Zero) return false;
        var cb = Marshal.PtrToStructure<RetroHwRenderCallback>(data);
        if (cb.ContextType is not (HwContextOpenGl or HwContextOpenGlCore))
        {
            Console.WriteLine($"[DexHub] {LibraryNameOrPath} möchte Grafik-Schnittstelle {cb.ContextType} – nur OpenGL wird unterstützt");
            return false;
        }

        _getFramebufferCb ??= () => (nuint)(_hwFramebuffer?.Framebuffer ?? 0);
        _getProcAddressCb ??= name => _gl?.GetProcAddress(Marshal.PtrToStringUTF8(name) ?? "") ?? IntPtr.Zero;
        cb.GetCurrentFramebuffer = Marshal.GetFunctionPointerForDelegate(_getFramebufferCb);
        cb.GetProcAddress = Marshal.GetFunctionPointerForDelegate(_getProcAddressCb);
        Marshal.StructureToPtr(cb, data, false);

        _hwCallback = cb;
        _hwRequested = true;
        Console.WriteLine($"[DexHub] {LibraryNameOrPath}: OpenGL {(cb.ContextType == HwContextOpenGlCore ? "Core " : "")}{cb.VersionMajor}.{cb.VersionMinor}");
        return true;
    }

    /// <summary>Nach dem Laden des Spiels: Kontext anlegen und dem Core Bescheid geben (context_reset).</summary>
    private void StartHwRendering()
    {
        if (!_hwRequested || GlContextFactory.Create is null) return;
        _gl = GlContextFactory.Create();
        if (!_gl.Create((int)_hwCallback.VersionMajor, (int)_hwCallback.VersionMinor,
                _hwCallback.ContextType == HwContextOpenGlCore, _hwCallback.DebugContext))
            throw new InvalidOperationException("OpenGL konnte nicht gestartet werden (Grafiktreiber?).");
        _gl.MakeCurrent();
        Console.WriteLine("[DexHub] OpenGL: " + _gl.Description);

        var g = AvInfo.Geometry;
        _hwFramebuffer = new HwFramebuffer(_gl, (int)Math.Max(g.MaxWidth, g.BaseWidth), (int)Math.Max(g.MaxHeight, g.BaseHeight),
            _hwCallback.Depth, _hwCallback.Stencil);

        if (_hwCallback.ContextReset != IntPtr.Zero)
            Marshal.GetDelegateForFunctionPointer<RetroFn.Void>(_hwCallback.ContextReset)();
    }

    private void ResizeHwFramebuffer()
    {
        if (_hwFramebuffer is null) return;
        var g = AvInfo.Geometry;
        int w = (int)Math.Max(g.MaxWidth, g.BaseWidth), h = (int)Math.Max(g.MaxHeight, g.BaseHeight);
        if (w > _hwFramebuffer.Width || h > _hwFramebuffer.Height)
            _hwFramebuffer.Resize(Math.Max(w, _hwFramebuffer.Width), Math.Max(h, _hwFramebuffer.Height));
    }

    private void StopHwRendering()
    {
        if (_gl is null) return;
        try
        {
            _gl.MakeCurrent();
            if (_hwCallback.ContextDestroy != IntPtr.Zero)
                Marshal.GetDelegateForFunctionPointer<RetroFn.Void>(_hwCallback.ContextDestroy)();
            _hwFramebuffer?.Dispose();
        }
        catch (Exception ex) { Console.WriteLine("[DexHub] OpenGL beenden: " + ex.Message); }
    }

    private void OnAudioSample(short left, short right)
    {
        short* s = stackalloc short[2];
        s[0] = left;
        s[1] = right;
        _host.OnAudio(new ReadOnlySpan<short>(s, 2));
    }

    private nuint OnAudioSampleBatch(IntPtr data, nuint frames)
    {
        _host.OnAudio(new ReadOnlySpan<short>((void*)data, (int)frames * 2));
        return frames;
    }

    /// <summary>
    /// Der Core fragt hierüber alles Mögliche ab oder teilt Dinge mit.
    /// Rückgabe false = "kenne ich nicht / kann ich nicht". Das ist für unbekannte Befehle in Ordnung.
    /// </summary>
    /// <summary>Ausführliches Protokoll aller Aufrufe (zur Fehlersuche, z. B. im automatischen Android-Test).</summary>
    public static bool Trace { get; set; } = Environment.GetEnvironmentVariable("DEXHUB_TRACE") == "1";

    private bool OnEnvironment(uint cmd, IntPtr data)
    {
        if (Trace && (cmd & ~Retro.Experimental) is not (15 or 17)) Console.WriteLine($"[DexHub] env {cmd & ~Retro.Experimental} data=0x{data:X}");
        try
        {
            switch (cmd & ~Retro.Experimental)
            {
                case Retro.EnvGetCanDupe:
                    *(byte*)data = 1;
                    return true;

                case Retro.EnvSetHwRender:
                    return AcceptHwRender(data);

                case Retro.EnvGetPreferredHwRender:
                    if (GlContextFactory.Create is null) return false;
                    *(uint*)data = HwContextOpenGl;
                    return true;

                case Retro.EnvSetPixelFormat:
                    var fmt = *(int*)data;
                    if (fmt is < 0 or > 2) return false;
                    PixelFormat = (RetroPixelFormat)fmt;
                    return true;

                case Retro.EnvGetSystemDirectory:
                case Retro.EnvGetCoreAssetsDirectory:
                    *(IntPtr*)data = Utf8(_systemDirectory);
                    return true;

                case Retro.EnvGetSaveDirectory:
                    *(IntPtr*)data = Utf8(_saveDirectory);
                    return true;

                case Retro.EnvGetLibretroPath:
                    *(IntPtr*)data = Utf8(_corePath);
                    return true;

                case Retro.EnvGetUsername:
                    *(IntPtr*)data = Utf8("Spieler");
                    return true;

                case Retro.EnvGetLanguage:
                    *(uint*)data = Retro.LanguageGerman;
                    return true;

                case Retro.EnvSetVariables:
                    RegisterVariables((RetroVariable*)data);
                    return true;

                case Retro.EnvGetVariable:
                    return GetVariable((RetroVariable*)data);

                case Retro.EnvSetVariable:
                    if (data == IntPtr.Zero) return true;
                    var sv = (RetroVariable*)data;
                    if (Marshal.PtrToStringUTF8(sv->Key) is { } k && Marshal.PtrToStringUTF8(sv->Value) is { } val)
                    {
                        _variables[k] = val;
                        _variablesChanged = true;
                    }
                    return true;

                case Retro.EnvGetVariableUpdate:
                    *(byte*)data = (byte)(_variablesChanged ? 1 : 0);
                    _variablesChanged = false;
                    return true;

                case Retro.EnvGetCoreOptionsVersion:
                    // false -> der Core fällt auf das einfache SET_VARIABLES zurück
                    return false;

                case Retro.EnvSetGeometry:
                    var av = AvInfo;
                    av.Geometry = *(RetroGameGeometry*)data;
                    AvInfo = av;
                    ResizeHwFramebuffer();
                    return true;

                case Retro.EnvSetSystemAvInfo:
                    AvInfo = *(RetroSystemAvInfo*)data;
                    ResizeHwFramebuffer();
                    return true;

                case Retro.EnvGetInputBitmasks:
                    return true;

                case Retro.EnvGetAudioVideoEnable:
                    if (data != IntPtr.Zero) *(int*)data = 3; // Bild + Ton
                    return true;

                case Retro.EnvGetFastForwarding:
                    if (data != IntPtr.Zero) *(byte*)data = 0;
                    return true;

                case Retro.EnvGetTargetRefreshRate:
                    *(float*)data = 60f;
                    return true;

                case Retro.EnvSetMessage:
                    // struct retro_message { const char* msg; unsigned frames; }
                    if (Marshal.PtrToStringUTF8(*(IntPtr*)data) is { } msg) _host.OnCoreMessage(msg);
                    return true;

                case Retro.EnvGetLogInterface:
                    *(IntPtr*)data = CoreLog.Callback;
                    return true;

                case Retro.EnvGetGameInfoExt:
                    if (_gameInfoExt == IntPtr.Zero) return false;
                    *(IntPtr*)data = _gameInfoExt;
                    return true;

                case Retro.EnvShutdown:
                    ShutdownRequested = true;
                    return true;

                // Eigener Fall, nicht mit den folgenden zusammenlegen: Deren Daten sind keine Speicherkarte.
                // Als solche gelesen, hing der DS-Core schon vor dem ersten Bild.
                case Retro.EnvSetMemoryMaps:
                    ReadMemoryMaps(data);
                    return true;

                // Diese Meldungen nehmen wir zur Kenntnis, brauchen sie aber (noch) nicht
                case Retro.EnvSetRotation:
                case Retro.EnvSetPerformanceLevel:
                case Retro.EnvSetInputDescriptors:
                case Retro.EnvSetSupportNoGame:
                case Retro.EnvSetSubsystemInfo:
                case Retro.EnvSetControllerInfo:
                case Retro.EnvSetSupportAchievements:
                case Retro.EnvSetSerializationQuirks:
                case Retro.EnvSetCoreOptionsDisplay:
                case Retro.EnvSetMinimumAudioLatency:
                case Retro.EnvSetFastForwardingOverride:
                case Retro.EnvSetContentInfoOverride:
                case Retro.EnvSetCoreOptionsUpdateDisplayCallback:
                    return true;

                default:
                    // Alles andere (z. B. Hardware-3D-Rendering) unterstützen wir noch nicht.
                    // Einmal pro Befehl ins Terminal schreiben – hilft bei der Fehlersuche.
                    if (_loggedUnknown.Add(cmd))
                        Console.WriteLine($"[DexHub] Core {LibraryNameOrPath} fragt nach nicht unterstützter Funktion {cmd & ~Retro.Experimental}");
                    return false;
            }
        }
        catch
        {
            // Exceptions dürfen niemals in den nativen Code zurücklaufen
            return false;
        }
    }

    /// <summary>Format: key = "melonds_xyz", value = "Beschreibung; Standard|Option2|Option3".</summary>
    private void RegisterVariables(RetroVariable* vars)
    {
        if (vars == null) return;
        for (var v = vars; v->Key != IntPtr.Zero; v++)
        {
            var key = Marshal.PtrToStringUTF8(v->Key)!;
            var desc = Marshal.PtrToStringUTF8(v->Value) ?? "";
            var semicolon = desc.IndexOf(';');
            var options = semicolon >= 0 ? desc[(semicolon + 1)..] : desc;
            var values = options.Split('|').Select(o => o.Trim()).Where(o => o.Length > 0).ToArray();
            var defaultValue = values.Length > 0 ? values[0] : "";
            _variables[key] = OptionOverrides.GetValueOrDefault(key, InternalResolution.Choose(key, values, _internalScale) ?? defaultValue);
            if (key == InternalResolution.DsRenderer && values.Contains(InternalResolution.DsCompute)
                && _variables[key] is InternalResolution.DsCompute or InternalResolution.DsOpenGl)
            {
                _dsGpuRenderer = SupportsOpenGl(4, 3) ? InternalResolution.DsCompute : InternalResolution.DsOpenGl;
                if (_dsGpuRenderer != _variables[key])
                    Console.WriteLine(_dsGpuRenderer == InternalResolution.DsCompute
                        ? "[DexHub] DS zeichnet mit „compute“ statt „opengl“: gleiche Auflösung, aber ohne schwarze Punkte"
                        : "[DexHub] Diese Grafikkarte kann kein OpenGL 4.3, DS zeichnet mit „opengl“ statt „compute“");
            }

            var description = semicolon >= 0 ? desc[..semicolon].Trim() : key;
            _optionDefinitions.RemoveAll(d => d.Key == key);
            _optionDefinitions.Add(new CoreOptionDefinition(key, description, values));
        }
    }

    /// <summary>Welcher der beiden Grafikkarten-Zeichner des DS-Cores hier läuft. null = (noch) nicht gebraucht.</summary>
    private string? _dsGpuRenderer;

    /// <summary>Probiert es mit einem kurz angelegten Kontext aus, denn vor dem Laden des Spiels gibt es noch keinen.</summary>
    private static bool SupportsOpenGl(int major, int minor)
    {
        if (GlContextFactory.Create is null) return false;
        using var probe = GlContextFactory.Create();
        return probe.Create(major, minor, coreProfile: true, debug: false);
    }

    private bool GetVariable(RetroVariable* v)
    {
        if (v == null) return false;
        var key = Marshal.PtrToStringUTF8(v->Key);
        if (key is not null &&
            (OptionOverrides.TryGetValue(key, out var value) || _variables.TryGetValue(key, out value)))
        {
            // Auch wenn während des Spiels umgestellt wird
            if (key == InternalResolution.DsRenderer && value is InternalResolution.DsCompute or InternalResolution.DsOpenGl)
                value = _dsGpuRenderer ?? value;
            v->Value = Utf8(value);
            return true;
        }
        v->Value = IntPtr.Zero;
        return false;
    }

    /// <summary>Erzeugt einen C-String, der bis zum Entladen des Cores gültig bleibt.</summary>
    private IntPtr Utf8(string s)
    {
        if (_stringCache.TryGetValue(s, out var ptr)) return ptr;
        ptr = Marshal.StringToCoTaskMemUTF8(s);
        _stringCache[s] = ptr;
        _allocations.Add(ptr);
        return ptr;
    }

    // =====================================================================
    // Aufräumen
    // =====================================================================

    public void Dispose()
    {
        StopHwRendering();
        if (_gameLoaded) { _retroUnloadGame(); _gameLoaded = false; }
        if (_initialized) { _retroDeinit(); _initialized = false; }
        _gl?.Dispose();
        _gl = null;
        if (_lib != IntPtr.Zero) { NativeLibrary.Free(_lib); _lib = IntPtr.Zero; }

        foreach (var p in _allocations) Marshal.FreeCoTaskMem(p);
        _allocations.Clear();
        _stringCache.Clear();
        if (_romData != IntPtr.Zero) { Marshal.FreeHGlobal(_romData); _romData = IntPtr.Zero; }
        if (_gameInfoExt != IntPtr.Zero) { Marshal.FreeHGlobal(_gameInfoExt); _gameInfoExt = IntPtr.Zero; }
        foreach (var p in _allocationsHGlobal) Marshal.FreeHGlobal(p);
        _allocationsHGlobal.Clear();
    }
}
