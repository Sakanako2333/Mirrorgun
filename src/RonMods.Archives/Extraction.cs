using System.Buffers;
using RonMods.Contracts;

namespace RonMods.Archives;

/// <summary>Copies entry data into the destination with the checks that apply to every kind of source.</summary>
internal sealed class Extraction(Destination destination, ProgressMeter progress, string sourceName, Watch watch)
{
    private const int BufferSize = 128 * 1024;

    public void WriteEmpty(PlanItem item)
    {
        watch.Check();
        destination.Create(item.Path, 0).Dispose();
    }

    /// <summary>
    /// Writes exactly <c>item.Size</c> bytes. The declared size is the limit: an entry that would unpack to
    /// more is how decompression bombs are built, so it stops there instead of filling the disk.
    /// </summary>
    /// <param name="mayHoldMore">The stream ends with the entry, so one more byte proves the entry lied about its size.</param>
    public void Write(Stream source, PlanItem item, uint? expectedCrc, bool mayHoldMore)
    {
        watch.Check();
        progress.Begin(Path.GetFileName(item.Path));
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            using var target = destination.Create(item.Path, item.Size);
            var crc = new Crc32();
            var left = item.Size;
            while (left > 0)
            {
                watch.Check();
                var read = source.Read(buffer, 0, (int)Math.Min(BufferSize, left));
                if (read <= 0) throw Failure.DamagedEntry(sourceName, item.Path, Tr("不完整"));
                try
                {
                    using (watch.Io()) target.Write(buffer, 0, read);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Failure.FromWrite(ex, target.Name, item.Size); }
                crc.Append(buffer.AsSpan(0, read));
                left -= read;
                watch.Progress();
                progress.Advance(read);
            }
            if (mayHoldMore && source.Read(buffer, 0, 1) > 0) throw Failure.DamagedEntry(sourceName, item.Path, Tr("的实际内容比它声明的大"));
            if (expectedCrc is { } expected && expected != crc.Value) throw Failure.DamagedEntry(sourceName, item.Path, Tr("的内容和校验值对不上"));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads and drops data that precedes a wanted file in a solid block. There is no way to seek past it.</summary>
    public void Skip(Stream source, long bytes)
    {
        if (bytes <= 0) return;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (bytes > 0)
            {
                watch.Check();
                var read = source.Read(buffer, 0, (int)Math.Min(BufferSize, bytes));
                if (read <= 0) throw Failure.Damaged(sourceName);
                bytes -= read;
                watch.Progress();
                progress.Advance(read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
