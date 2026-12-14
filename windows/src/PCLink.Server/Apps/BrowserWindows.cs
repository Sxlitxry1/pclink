using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCLink.Server.Apps;

/// <summary>
/// Closes browser windows the way clicking X does (WM_CLOSE), so the browser can save its
/// session and restore tabs later. Never force-kills.
/// </summary>
internal static class BrowserWindows
{
    private static readonly string[] ProcessNames = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi"];

    private const uint WmClose = 0x0010;
    private const uint GwOwner = 4;

    /// <summary>Returns the number of windows asked to close.</summary>
    public static int CloseAll()
    {
        var ids = new HashSet<uint>();
        foreach (var name in ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process) ids.Add((uint)process.Id);
            }
        }
        return ids.Count == 0 ? 0 : CloseTopLevelWindows(ids.Contains);
    }

    /// <summary>Posts WM_CLOSE to every visible, unowned top-level window of the matching processes.</summary>
    internal static int CloseTopLevelWindows(Func<uint, bool> ownedBy)
    {
        var windows = new List<nint>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindow(hwnd, GwOwner) == 0)
            {
                GetWindowThreadProcessId(hwnd, out var processId);
                if (ownedBy(processId)) windows.Add(hwnd);
            }
            return true;
        }, 0);

        foreach (var hwnd in windows) PostMessage(hwnd, WmClose, 0, 0);
        return windows.Count;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
