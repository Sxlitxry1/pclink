using System.Runtime.InteropServices;

namespace PCLink.Server.Apps;

internal static class Workstation
{
    /// <summary>Shows the Windows lock screen. SendInput cannot send Win+L, so this uses the API.</summary>
    public static void Lock() => LockWorkStation();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();
}
