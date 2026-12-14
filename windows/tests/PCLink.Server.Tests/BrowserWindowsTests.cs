using System.Diagnostics;
using PCLink.Server.Apps;

namespace PCLink.Server.Tests;

/// <summary>Opens a real window briefly; closes only that test process's window.</summary>
[Trait("Category", "Device")]
public class BrowserWindowsTests
{
    [Fact]
    public async Task ClosesWindowsOfMatchingProcessGracefully()
    {
        using var process = Process.Start(new ProcessStartInfo("powershell.exe",
            "-NoProfile -WindowStyle Hidden -Command \"Add-Type -AssemblyName System.Windows.Forms; " +
            "$f = New-Object System.Windows.Forms.Form; $f.Text = 'PCLink test'; [void]$f.ShowDialog()\"")
        { UseShellExecute = false })!;
        try
        {
            var closed = 0;
            for (var i = 0; i < 50 && closed == 0; i++)
            {
                await Task.Delay(200);
                closed = BrowserWindows.CloseTopLevelWindows(id => id == process.Id);
            }
            Assert.Equal(1, closed);
            Assert.True(process.WaitForExit(5000), "window did not close");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
