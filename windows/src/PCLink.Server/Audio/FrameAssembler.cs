namespace PCLink.Server.Audio;

/// <summary>Cuts interleaved stereo capture buffers of any size into 10 ms frames.</summary>
internal sealed class FrameAssembler(FrameHandler frameReady)
{
    private readonly float[] _frame = new float[AudioProtocol.FrameFloats];
    private int _filled; // floats

    public void Push(ReadOnlySpan<float> stereo)
    {
        while (!stereo.IsEmpty)
        {
            var n = Math.Min(stereo.Length, _frame.Length - _filled);
            stereo[..n].CopyTo(_frame.AsSpan(_filled));
            _filled += n;
            stereo = stereo[n..];
            if (_filled == _frame.Length)
            {
                frameReady(_frame);
                _filled = 0;
            }
        }
    }

    public void PushSilence(int floats)
    {
        while (floats > 0)
        {
            var n = Math.Min(floats, _frame.Length - _filled);
            _frame.AsSpan(_filled, n).Clear();
            _filled += n;
            floats -= n;
            if (_filled == _frame.Length)
            {
                frameReady(_frame);
                _filled = 0;
            }
        }
    }

    public void Reset() => _filled = 0;
}
