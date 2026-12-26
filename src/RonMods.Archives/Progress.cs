using System.Diagnostics;
using RonMods.Contracts;

namespace RonMods.Archives;

/// <summary>Counts bytes and passes them on at most a few times per second, so thousands of small files do not flood the UI.</summary>
internal sealed class ProgressMeter(IProgress<OperationProgress>? sink, long total)
{
    private const long IntervalMs = 100;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastReport = -IntervalMs;
    private long _done;
    private string _message = Tr("正在准备解压");

    public long Total { get; } = total;

    public void Begin(string fileName)
    {
        _message = Trf($"正在解压：{fileName}");
        Report(force: false);
    }

    public void Advance(long bytes)
    {
        _done += bytes;
        Report(force: false);
    }

    public void Finish()
    {
        _done = Total;
        _message = Tr("解压完成");
        Report(force: true);
    }

    private void Report(bool force)
    {
        if (sink is null) return;
        var now = _clock.ElapsedMilliseconds;
        if (!force && now - _lastReport < IntervalMs) return;
        _lastReport = now;
        sink.Report(new OperationProgress(_message, Math.Min(_done, Total), Total));
    }
}
