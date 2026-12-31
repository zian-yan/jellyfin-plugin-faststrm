using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.MediaSegments;

namespace FastSTRM.IntroOutro;

internal sealed class IntroOutroFetchContext
{
    private readonly AsyncLocal<BaseItem?> _current = new();

    public BaseItem? Current => _current.Value;

    public IDisposable Begin(BaseItem item)
    {
        var previous = _current.Value;
        _current.Value = item;
        return new IntroOutroFetchLease(this, previous);
    }

    private void Restore(BaseItem? previous) => _current.Value = previous;

    private sealed class IntroOutroFetchLease : IDisposable
    {
        private IntroOutroFetchContext? _owner;
        private readonly BaseItem? _previous;

        public IntroOutroFetchLease(IntroOutroFetchContext owner, BaseItem? previous)
        {
            _owner = owner;
            _previous = previous;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Restore(_previous);
        }
    }
}

internal sealed class IntroOutroClearContext
{
    private readonly AsyncLocal<IntroOutroClearScope?> _current = new();

    public IntroOutroClearScope? Current => _current.Value;

    public IntroOutroClearLease Begin()
    {
        var previous = _current.Value;
        var scope = new IntroOutroClearScope();
        _current.Value = scope;
        return new IntroOutroClearLease(this, previous, scope);
    }

    private void Restore(IntroOutroClearScope? previous) => _current.Value = previous;

    internal sealed class IntroOutroClearLease : IDisposable
    {
        private IntroOutroClearContext? _owner;
        private readonly IntroOutroClearScope? _previous;

        public IntroOutroClearLease(
            IntroOutroClearContext owner,
            IntroOutroClearScope? previous,
            IntroOutroClearScope scope)
        {
            _owner = owner;
            _previous = previous;
            Scope = scope;
        }

        public IntroOutroClearScope Scope { get; }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Restore(_previous);
        }
    }
}

internal sealed class IntroOutroClearScope
{
    private int _itemsWithSegments;
    private int _segments;

    public int ItemsWithSegments => Volatile.Read(ref _itemsWithSegments);

    public int Segments => Volatile.Read(ref _segments);

    public void RecordExisting(IReadOnlyList<MediaSegmentDto> existingSegments)
    {
        if (existingSegments.Count == 0)
        {
            return;
        }

        Interlocked.Increment(ref _itemsWithSegments);
        Interlocked.Add(ref _segments, existingSegments.Count);
    }
}

internal sealed class IntroOutroOperationGate : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IDisposable? TryEnter()
        => _gate.Wait(0) ? new Releaser(_gate) : null;

    public void Dispose() => _gate.Dispose();

    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim? _gate;

        public Releaser(SemaphoreSlim gate)
        {
            _gate = gate;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _gate, null)?.Release();
        }
    }
}
