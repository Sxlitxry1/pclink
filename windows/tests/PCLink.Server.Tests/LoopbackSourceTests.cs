using System.Diagnostics;
using PCLink.Server.Audio;

namespace PCLink.Server.Tests;

/// <summary>Uses this PC's real default output device. Skip with: dotnet test --filter "Category!=Device"</summary>
[Trait("Category", "Device")]
public class LoopbackSourceTests
{
    [Fact]
    public async Task DeliversSteadyFramesEvenWhenNothingPlays()
    {
        using var source = new LoopbackSource();
        var frames = 0;
        var clock = Stopwatch.StartNew();
        var arrivals = new List<double>();
        source.FrameReady += _ =>
        {
            Interlocked.Increment(ref frames);
            lock (arrivals) arrivals.Add(clock.Elapsed.TotalMilliseconds);
        };

        source.Start();
        await Task.Delay(1000);
        source.Stop();
        var perSecond = frames / clock.Elapsed.TotalSeconds;

        // 10 ms frames: ~100/s. The silent keep-alive stream must keep them coming.
        Assert.InRange(perSecond, 80, 110);

        // Frames must arrive evenly, not in bursts: a long gap is latency the phone must buffer for.
        // Skip the first 100 ms while the device starts.
        var steady = arrivals.Where(t => t > 100).ToList();
        var maxGap = steady.Zip(steady.Skip(1), (a, b) => b - a).Max();
        Assert.True(maxGap < 30, $"max gap between frames {maxGap:0.0} ms");
    }
}
