using System.Text;
using PCLink.Server.Control;

namespace PCLink.Server.Tests;

public class ClientMessageParserTests
{
    private static ClientMessage Parse(string json) => ClientMessageParser.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void ParsesKnownMessages()
    {
        Assert.Equal(new PairRequest("123456", "iPhone"), Parse("""{"t":"pair","code":"123456","deviceName":" iPhone "}"""));
        var id = Guid.NewGuid().ToString();
        Assert.Equal(new Hello(1, id, "tok"), Parse($$"""{"t":"hello","v":1,"deviceId":"{{id}}","token":"tok"}"""));
        Assert.Equal(new Ping(7, 99), Parse("""{"t":"ping","id":7,"ts":99}"""));
        Assert.Equal(new MediaCommand(MediaAction.Previous), Parse("""{"t":"media","action":"prev"}"""));
        Assert.Equal(new MediaSeek(90_500), Parse("""{"t":"media.seek","positionMs":90500}"""));
        Assert.IsType<CloseBrowserAndLock>(Parse("""{"t":"browser.closeAndLock"}"""));
    }

    [Theory]
    [InlineData("not json", "invalid_json")]
    [InlineData("[]", "invalid_message")]
    [InlineData("""{"t":"shell","cmd":"x"}""", "unknown_type")]
    [InlineData("""{"t":"pair","code":"12a456","deviceName":"x"}""", "invalid_code")]
    [InlineData("""{"t":"pair","code":"123456","deviceName":"  "}""", "invalid_deviceName")]
    [InlineData("""{"t":"hello","v":1,"deviceId":"nope","token":"x"}""", "invalid_deviceId")]
    [InlineData("""{"t":"ping","id":"1","ts":0}""", "missing_id")]
    [InlineData("""{"t":"media","action":"shutdown"}""", "invalid_action")]
    [InlineData("""{"t":"media.seek","positionMs":-1}""", "invalid_positionMs")]
    public void RejectsInvalidMessages(string json, string error)
    {
        var ex = Assert.Throws<ProtocolException>(() => Parse(json));
        Assert.Equal(error, ex.Message);
    }
}
