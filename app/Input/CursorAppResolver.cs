#nullable enable
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace GHelper.Input;

internal sealed record CursorAppInfo(
    string? ExePath,
    bool IsDesktopOrTaskbar,
    IntPtr RootWindow)
{
    internal string? ExeName =>
        string.IsNullOrEmpty(ExePath) ? null : Path.GetFileName(ExePath);
}

/// <summary>
/// Resolves the owning executable (.exe full path) of the window directly underneath a screen coordinate
/// (even when another window is the foreground active window).
/// Excludes the Windows Desktop and Taskbar so they deterministically resolve to the Default profile.
/// Fast enough (~5-25 microseconds) for synchronous lookup on button press and mouse movement.
/// </summary>
internal static class CursorAppResolver
{
    private const uint GA_ROOT = 2;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const long PidCacheTtlMs = 4000;

    [StructLayout(LayoutKind.Sequential)]
    internal struct WinPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out WinPoint lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(WinPoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowExW(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    private sealed record CachedPidPath(string? Path, long TimestampMs);

    private static readonly ConcurrentDictionary<uint, CachedPidPath> PidCache = new();

    internal static CursorAppInfo ResolveAtCurrentCursor()
    {
        if (!GetCursorPos(out var pt))
            return new CursorAppInfo(null, false, IntPtr.Zero);

        return ResolveAtPoint(pt.X, pt.Y);
    }

    internal static CursorAppInfo ResolveAtPoint(Point pt) =>
        ResolveAtPoint(pt.X, pt.Y);

    internal static CursorAppInfo ResolveAtPoint(int x, int y)
    {
        IntPtr hit = WindowFromPoint(new WinPoint { X = x, Y = y });
        if (hit == IntPtr.Zero)
            return new CursorAppInfo(null, false, IntPtr.Zero);

        IntPtr root = GetAncestor(hit, GA_ROOT);
        if (root == IntPtr.Zero)
            root = hit;

        if (IsShellDesktopOrTaskbar(root, hit))
            return new CursorAppInfo(null, IsDesktopOrTaskbar: true, root);

        _ = GetWindowThreadProcessId(root, out uint rootPid);
        if (rootPid == 0)
            return new CursorAppInfo(null, false, root);

        string? exePath = QueryProcessExePathCached(rootPid);

        // Unwrap UWP ApplicationFrameHost windows if the hit child window belongs to the hosted UWP process
        if (exePath != null
            && hit != root
            && exePath.EndsWith(@"\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            _ = GetWindowThreadProcessId(hit, out uint childPid);
            if (childPid != 0 && childPid != rootPid)
            {
                string? childExe = QueryProcessExePathCached(childPid);
                if (!string.IsNullOrEmpty(childExe))
                    exePath = childExe;
            }
        }

        return new CursorAppInfo(exePath, IsDesktopOrTaskbar: false, root);
    }

    private static bool IsShellDesktopOrTaskbar(IntPtr rootHwnd, IntPtr hitHwnd)
    {
        string rootClass = GetWindowClass(rootHwnd);
        if (rootClass is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman")
            return true;

        // Windows wallpaper / desktop icons host window is a WorkerW containing SHELLDLL_DefView
        if (rootClass == "WorkerW")
        {
            if (FindWindowExW(rootHwnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                return true;

            string hitClass = hitHwnd == rootHwnd ? rootClass : GetWindowClass(hitHwnd);
            if (hitClass is "SysListView32" or "SHELLDLL_DefView")
                return true;
        }

        // Windows 11 overflow / system tray flyouts
        if (rootClass is "TopLevelWindowForOverflowXamlIsland" or "XamlExplorerHostIslandWindow")
            return true;

        return false;
    }

    private static string GetWindowClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(96);
        int len = GetClassNameW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : "";
    }

    internal static string? QueryProcessExePathCached(uint pid)
    {
        long now = Environment.TickCount64;
        if (PidCache.TryGetValue(pid, out var cached) && (now - cached.TimestampMs) < PidCacheTtlMs)
            return cached.Path;

        string? resolved = QueryProcessExePathDirect(pid);
        if (PidCache.Count > 256)
            PidCache.Clear();

        PidCache[pid] = new CachedPidPath(resolved, now);
        return resolved;
    }

    private static string? QueryProcessExePathDirect(uint pid)
    {
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
            return null;

        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (!QueryFullProcessImageNameW(hProc, 0, sb, ref size) || size == 0)
                return null;

            string raw = sb.ToString(0, (int)size);
            return Path.IsPathFullyQualified(raw) ? Path.GetFullPath(raw) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    /// <summary>
    /// Lists full executable paths of currently visible top-level application windows for convenient 1-click linking.
    /// </summary>
    internal static List<string> GetRunningWindowedExecutables()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int selfPid = Environment.ProcessId;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindowTextLengthW(hwnd) <= 0)
                return true;

            if (IsShellDesktopOrTaskbar(hwnd, hwnd))
                return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == (uint)selfPid)
                return true;

            string? path = QueryProcessExePathDirect(pid);
            if (!string.IsNullOrEmpty(path)
                && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(@"\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                seen.Add(path);
            }
            return true;
        }, IntPtr.Zero);

        return seen.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
