using PCLink.Server.Audio;

namespace PCLink.Server.Tests;

public class FrameAssemblerTests
{
    [Fact]
    public void CutsArbitraryBuffersIntoWholeFrames()
    {
        var frames = new List<float[]>();
        var assembler = new FrameAssembler(f => frames.Add(f.ToArray()));
        var input = Enumerable.Range(0, AudioProtocol.FrameFloats * 2 + 100).Select(i => (float)i).ToArray();

        assembler.Push(input.AsSpan(0, 333));
        assembler.Push(input.AsSpan(333));

        Assert.Equal(2, frames.Count);
        Assert.Equal(input[..AudioProtocol.FrameFloats], frames[0]);
        Assert.Equal(input[AudioProtocol.FrameFloats..(AudioProtocol.FrameFloats * 2)], frames[1]);
    }

    [Fact]
    public void SilenceProducesZeroFrames()
    {
        var frames = new List<float[]>();
        var assembler = new FrameAssembler(f => frames.Add(f.ToArray()));
        assembler.Push(Enumerable.Repeat(1f, 10).ToArray());
        assembler.PushSilence(AudioProtocol.FrameFloats - 10);

        var frame = Assert.Single(frames);
        Assert.All(frame[..10], v => Assert.Equal(1f, v));
        Assert.All(frame[10..], v => Assert.Equal(0f, v));
    }
}
