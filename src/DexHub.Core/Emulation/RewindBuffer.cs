namespace DexHub.Core.Emulation;

/// <summary>
/// Merkt sich viele aufeinanderfolgende Zustände für das Zurückspulen. Nur der neueste liegt ganz im Speicher,
/// von den älteren bloß die Blöcke, die sich zum jeweils nächsten unterscheiden – das ist meist sehr wenig.
/// </summary>
public sealed class RewindBuffer(int maxStates, long maxBytes)
{
    private const int BlockSize = 64;

    /// <summary>Was zurückgeschrieben werden muss, um vom nächsten Zustand zu diesem zu kommen.</summary>
    private readonly record struct Step(int[] Blocks, byte[] Old)
    {
        public long Bytes => Blocks.Length * sizeof(int) + Old.Length;
    }

    private readonly LinkedList<Step> _steps = new();
    private byte[] _newest = [];
    private bool _hasNewest;
    private long _bytes;
    private readonly List<int> _changed = [];

    public int Count => _hasNewest ? _steps.Count + 1 : 0;
    public long Bytes => _bytes + _newest.Length;

    public void Clear()
    {
        _steps.Clear();
        _bytes = 0;
        _hasNewest = false;
    }

    public void Push(ReadOnlySpan<byte> state)
    {
        if (!_hasNewest || state.Length != _newest.Length)
        {
            Clear();
            _newest = state.ToArray();
            _hasNewest = true;
            return;
        }

        _changed.Clear();
        for (int at = 0, block = 0; at < state.Length; at += BlockSize, block++)
        {
            int length = Math.Min(BlockSize, state.Length - at);
            if (!state.Slice(at, length).SequenceEqual(_newest.AsSpan(at, length))) _changed.Add(block);
        }

        var old = new byte[_changed.Count * BlockSize];
        for (int n = 0; n < _changed.Count; n++)
        {
            int at = _changed[n] * BlockSize, length = Math.Min(BlockSize, state.Length - at);
            _newest.AsSpan(at, length).CopyTo(old.AsSpan(n * BlockSize));
            state.Slice(at, length).CopyTo(_newest.AsSpan(at));
        }
        var step = new Step([.. _changed], old);
        _steps.AddLast(step);
        _bytes += step.Bytes;

        while (_steps.Count > 0 && (_steps.Count >= maxStates || Bytes > maxBytes))
        {
            _bytes -= _steps.First!.Value.Bytes;
            _steps.RemoveFirst();
        }
    }

    /// <summary>Einen Zustand zurückgehen. Der Puffer gilt nur bis zum nächsten Aufruf. null = weiter zurück geht es nicht.</summary>
    public byte[]? StepBack()
    {
        if (!_hasNewest || _steps.Last is not { } last) return null;
        var (blocks, old) = last.Value;
        for (int n = 0; n < blocks.Length; n++)
        {
            int at = blocks[n] * BlockSize, length = Math.Min(BlockSize, _newest.Length - at);
            old.AsSpan(n * BlockSize, length).CopyTo(_newest.AsSpan(at));
        }
        _bytes -= last.Value.Bytes;
        _steps.RemoveLast();
        return _newest;
    }
}
