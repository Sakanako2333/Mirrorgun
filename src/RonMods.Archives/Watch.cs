using System.Diagnostics;

namespace RonMods.Archives;

/// <summary>
/// Keeps a broken archive from freezing the caller. SharpCompress has loops that never end on bad input
/// and it knows nothing about cancellation, so everything it does is watched from two sides: its reads
/// and seeks go through <see cref="GuardedStream"/>, and <see cref="Supervisor"/> watches the clock.
/// </summary>
internal sealed class Watch(CancellationToken token)
{
    private const int MaxEmptyReads = 10_000;
    private long _lastActivity = Stopwatch.GetTimestamp();
    private int _inFlight;
    private volatile bool _abandoned;
    private long _spent;
    private int _emptyReads;

    public CancellationToken Token => token;

    /// <summary>Input the library may consume without producing anything before it counts as running in circles.</summary>
    public long Allowance { get; set; } = long.MaxValue;

    /// <summary>Time since the worker last did anything observable. Zero while it waits for the disk.</summary>
    public TimeSpan Idle => Volatile.Read(ref _inFlight) > 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(Volatile.Read(ref _lastActivity));

    /// <summary>Called on every stream access: the only places where a library loop can be stopped.</summary>
    public void Check()
    {
        if (_abandoned) throw new OperationCanceledException("The operation was given up.");
        token.ThrowIfCancellationRequested();
        Volatile.Write(ref _lastActivity, Stopwatch.GetTimestamp());
    }

    /// <summary>Output was produced, so whatever was read led somewhere.</summary>
    public void Progress()
    {
        _spent = 0;
        _emptyReads = 0;
        Volatile.Write(ref _lastActivity, Stopwatch.GetTimestamp());
    }

    public void Spend(long bytesRead)
    {
        if (bytesRead <= 0 && ++_emptyReads > MaxEmptyReads) throw new InvalidDataException("The archive is read past its end over and over.");
        _spent += Math.Max(1, bytesRead);
        if (_spent > Allowance) throw new InvalidDataException("The archive is read over and over without result.");
    }

    /// <summary>Marks a call that may legitimately block for long (a sleeping disk, a network share).</summary>
    public IoScope Io()
    {
        Interlocked.Increment(ref _inFlight);
        return new IoScope(this);
    }

    /// <summary>From now on every stream access of the worker fails, so it unwinds if it ever comes back.</summary>
    public void Abandon() => _abandoned = true;

    public readonly struct IoScope(Watch watch) : IDisposable
    {
        public void Dispose()
        {
            Volatile.Write(ref watch._lastActivity, Stopwatch.GetTimestamp());
            Interlocked.Decrement(ref watch._inFlight);
        }
    }
}

/// <summary>The archive file as SharpCompress sees it.</summary>
internal sealed class GuardedStream(FileStream inner, Watch watch) : Stream
{
    // Honest use asks a few times per read or seek, and once per volume when positioning in a split archive.
    private const int MaxLengthCallsInARow = 10_000;
    private readonly long _length = inner.Length;
    private int _lengthCallsInARow;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;

    /// <summary>
    /// The root of the known hangs: when a header sends the library to a position past the end, its
    /// SourceStream.Seek walks towards it in steps of the file length, looking for a next volume that does
    /// not exist. A small file and a 4 GB offset make millions of steps, and then it lands at a wrapped
    /// position inside the file, so no out-of-range seek ever arrives here. Each step asks for the length,
    /// which is the one place the loop can be seen and stopped.
    /// </summary>
    public override long Length
    {
        get
        {
            if (++_lengthCallsInARow > MaxLengthCallsInARow)
            {
                watch.Check();
                throw new InvalidDataException("The archive refers to data far outside the file.");
            }
            return _length;
        }
    }

    public override long Position
    {
        get => inner.Position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        watch.Check();
        _lengthCallsInARow = 0;
        int read;
        using (watch.Io()) read = inner.Read(buffer);
        if (buffer.Length > 0) watch.Spend(read);
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        watch.Check();
        _lengthCallsInARow = 0;
        watch.Spend(1);
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => inner.Position + offset,
            _ => _length + offset,
        };
        // A header that points outside the file is how the library gets sent into endless loops.
        if (target < 0 || target > _length) throw new InvalidDataException("The archive refers to data outside the file.");
        using (watch.Io()) return inner.Seek(target, SeekOrigin.Begin);
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}

internal static class Supervisor
{
    /// <summary>How long the worker may compute without reading, writing or reporting before it is given up.</summary>
    public static readonly TimeSpan DefaultStallLimit = TimeSpan.FromSeconds(60);

    /// <summary>How long a cancelled worker gets to notice before the caller is released anyway.</summary>
    public static readonly TimeSpan DefaultCancelGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Runs the work on a pool thread and always comes back. A loop inside the library that touches no stream
    /// cannot be interrupted (.NET has no safe way to stop a thread); in that case the thread is left
    /// behind, still spinning, and the caller gets its answer. That costs a CPU core until the program
    /// exits, which is the price for not freezing.
    /// </summary>
    /// <param name="onAbandon">Runs before returning when the worker was given up.</param>
    /// <param name="stalled">Creates the exception for a worker that stopped making progress.</param>
    public static async Task<T> Run<T>(Func<T> work, Watch watch, Action onAbandon, Func<Exception> stalled, TimeSpan stallLimit, TimeSpan cancelGrace)
    {
        watch.Token.ThrowIfCancellationRequested();
        var task = Task.Run(work);
        long? cancelSeen = null;
        while (await Task.WhenAny(task, Task.Delay(100)).ConfigureAwait(false) != task)
        {
            Exception? giveUp = null;
            if (watch.Token.IsCancellationRequested)
            {
                cancelSeen ??= Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(cancelSeen.Value) > cancelGrace) giveUp = new OperationCanceledException(watch.Token);
            }
            else if (watch.Idle > stallLimit)
            {
                giveUp = stalled();
            }
            if (giveUp is null) continue;
            watch.Abandon();
            _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            onAbandon();
            throw giveUp;
        }
        return await task.ConfigureAwait(false);
    }
}
