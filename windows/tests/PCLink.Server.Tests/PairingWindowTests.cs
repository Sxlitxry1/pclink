using PCLink.Server.Control;

namespace PCLink.Server.Tests;

public class PairingWindowTests
{
    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void CorrectCodeWorksOnce()
    {
        var window = new PairingWindow(new FakeTime());
        var code = window.Open();
        Assert.True(window.TryConsume(code));
        Assert.False(window.TryConsume(code));
    }

    [Fact]
    public void ClosedWindowRejectsEverything()
    {
        var window = new PairingWindow(new FakeTime());
        Assert.False(window.TryConsume("000000"));
        var code = window.Open();
        window.Close();
        Assert.False(window.TryConsume(code));
    }

    [Fact]
    public void ExpiredCodeIsRejected()
    {
        var time = new FakeTime();
        var window = new PairingWindow(time);
        var code = window.Open();
        time.Now += PairingWindow.Lifetime;
        Assert.False(window.TryConsume(code));
    }

    [Fact]
    public void TooManyWrongAttemptsClosesWindow()
    {
        var window = new PairingWindow(new FakeTime());
        var code = window.Open();
        var wrong = code == "000000" ? "111111" : "000000";
        for (var i = 0; i < PairingWindow.MaxAttempts; i++) Assert.False(window.TryConsume(wrong));
        Assert.False(window.TryConsume(code));
    }
}
