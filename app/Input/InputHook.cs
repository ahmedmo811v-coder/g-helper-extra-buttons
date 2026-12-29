#nullable enable
using System.Runtime.InteropServices;
using GHelper.Peripherals.Mouse.Models.Daxi;

namespace GHelper.Input;

internal sealed record HookTriggeredEvent(
    Slot Binding,
    UserProfile Profile,
    string? MatchedExePath,
    string CanonicalTrigger);

internal sealed class InputHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;

    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MBUTTONUP = 0x0208;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_XBUTTONUP = 0x020C;
    private const int WM_MOUSEHWHEEL = 0x020E;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseLowLevelHookStruct
    {
        public WinPoint Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardLowLevelHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private sealed class ProfileBindingMap
    {
        public required UserProfile Profile { get; init; }
        public required Dictionary<string, Slot> MouseBindings { get; init; }
        public required Dictionary<ushort, Slot> SuppressedKeyBindings { get; init; }
    }

    private sealed record HookRoutingSnapshot(
        bool Active,
        bool Detecting,
        ProfileBindingMap DefaultMap,
        Dictionary<string, ProfileBindingMap> AppMaps,
        HashSet<ushort> AnySuppressedKeys);

    // Keep delegate references alive for the entire lifetime of the hooks so GC never collects them.
    private readonly HookProc _mouseProc;
    private readonly HookProc _keyboardProc;
    private readonly Action<string> _onDetected;
    private readonly Action<HookTriggeredEvent> _onTriggered;
    private readonly Action? _onCursorMoved;
    private readonly Action? _onActivityAfterIdle;
    private readonly object _sync = new();
    private readonly HashSet<string> _suppressedMouseDown = new(StringComparer.Ordinal);
    private readonly HashSet<ushort> _suppressedKeyDown = [];

    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private volatile HookRoutingSnapshot _snapshot = CreateEmptySnapshot();
    private long _lastAnyMouseActivityTickMs = Environment.TickCount64;
    private long _lastMoveTickMs;
    private int _lastMoveX;
    private int _lastMoveY;
    private int _moveNotifyQueued;
    private bool _disposed;

    internal bool IsInstalled => _mouseHook != IntPtr.Zero;

    internal InputHook(
        Action<string> onDetected,
        Action<HookTriggeredEvent> onTriggered,
        Action? onCursorMoved = null,
        Action? onActivityAfterIdle = null)
    {
        _onDetected = onDetected;
        _onTriggered = onTriggered;
        _onCursorMoved = onCursorMoved;
        _onActivityAfterIdle = onActivityAfterIdle;
        _mouseProc = MouseCallback;
        _keyboardProc = KeyboardCallback;
    }

    private static HookRoutingSnapshot CreateEmptySnapshot()
    {
        var emptyProfile = new UserProfile(ProfileStore.DefaultId, ProfileStore.DefaultName, true, [], []);
        var emptyMap = new ProfileBindingMap
        {
            Profile = emptyProfile,
            MouseBindings = new Dictionary<string, Slot>(StringComparer.Ordinal),
            SuppressedKeyBindings = []
        };
        return new HookRoutingSnapshot(false, false, emptyMap, new Dictionary<string, ProfileBindingMap>(StringComparer.OrdinalIgnoreCase), []);
    }

    internal static bool IsWinKeyDown() =>
        (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;

    internal void Install(bool keyboard = false)
    {
        if (_disposed)
            return;

        if (_mouseHook == IntPtr.Zero)
            _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, _mouseProc, IntPtr.Zero, 0);

        if (keyboard && _keyboardHook == IntPtr.Zero)
            _keyboardHook = SetWindowsHookExW(WH_KEYBOARD_LL, _keyboardProc, IntPtr.Zero, 0);
    }

    internal void ConfigureProfiles(bool active, bool detecting, ProfileDocument document)
    {
        var anyKeys = new HashSet<ushort>();
        var appMaps = new Dictionary<string, ProfileBindingMap>(StringComparer.OrdinalIgnoreCase);
        ProfileBindingMap? defaultMap = null;

        foreach (var profile in document.Profiles)
        {
            var map = BuildProfileMap(profile, anyKeys);
            if (profile.IsDefault)
            {
                defaultMap = map;
            }
            else
            {
                foreach (string exePath in profile.LinkedApps)
                    appMaps[exePath] = map;
            }
        }

        defaultMap ??= CreateEmptySnapshot().DefaultMap;
        _snapshot = new HookRoutingSnapshot(active, detecting, defaultMap, appMaps, anyKeys);

        if (!active && !detecting)
        {
            lock (_sync)
            {
                _suppressedMouseDown.Clear();
                _suppressedKeyDown.Clear();
            }
        }
    }

    private static ProfileBindingMap BuildProfileMap(UserProfile profile, HashSet<ushort> anyKeys)
    {
        var mouseMap = new Dictionary<string, Slot>(StringComparer.Ordinal);
        var keyMap = new Dictionary<ushort, Slot>();

        foreach (var s in profile.Bindings)
        {
            if (!s.Enabled || s.Action == "None")
                continue;

            string canonical = CanonicalizeMouseOrTiltTrigger(s.Trigger);
            if (IsHookMouseTrigger(canonical))
            {
                mouseMap[canonical] = s;
            }
            else if (s.Replace
                && s.Trigger.StartsWith("Key:", StringComparison.Ordinal)
                && ushort.TryParse(s.Trigger.AsSpan(4), System.Globalization.NumberStyles.HexNumber, null, out ushort vk))
            {
                keyMap[vk] = s;
                anyKeys.Add(vk);
            }
        }

        return new ProfileBindingMap
        {
            Profile = profile,
            MouseBindings = mouseMap,
            SuppressedKeyBindings = keyMap
        };
    }

    private static string CanonicalizeMouseOrTiltTrigger(string trigger) => Bindings.NormalizeTrigger(trigger);

    private static bool IsHookMouseTrigger(string canonical) =>
        canonical is "Mouse:Middle" or "Mouse:X1" or "Mouse:X2" or "Hw:0100" or "Hw:0200";

    private static ProfileBindingMap ResolveMapAtPoint(
        HookRoutingSnapshot state,
        int x,
        int y,
        out string? matchedExePath)
    {
        matchedExePath = null;
        if (state.AppMaps.Count == 0)
            return state.DefaultMap;

        var cursorApp = CursorAppResolver.ResolveAtPoint(x, y);
        if (!cursorApp.IsDesktopOrTaskbar
            && !string.IsNullOrEmpty(cursorApp.ExePath)
            && state.AppMaps.TryGetValue(cursorApp.ExePath, out var matchedMap))
        {
            matchedExePath = cursorApp.ExePath;
            return matchedMap;
        }

        return state.DefaultMap;
    }

    internal bool HandlesKeyTriggerForProfile(string token, UserProfile activeProfile)
    {
        if (_keyboardHook == IntPtr.Zero || !token.StartsWith("Key:", StringComparison.Ordinal))
            return false;

        return activeProfile.Bindings.Any(s =>
            s.Enabled
            && s.Replace
            && string.Equals(s.Trigger, token, StringComparison.OrdinalIgnoreCase));
    }

    internal (UserProfile Profile, Slot? Binding, string? MatchedExePath) ResolveMouseTriggerAtPoint(
        string canonicalTrigger,
        int x,
        int y)
    {
        var state = _snapshot;
        if (!state.Active)
            return (state.DefaultMap.Profile, null, null);

        var map = ResolveMapAtPoint(state, x, y, out string? matchedExe);
        map.MouseBindings.TryGetValue(canonicalTrigger, out var slot);
        return (map.Profile, slot, matchedExe);
    }

    private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            var info = Marshal.PtrToStructure<MouseLowLevelHookStruct>(lParam);

            if ((info.Flags & 1) != 0 || (nuint)info.ExtraInfo == Actions.InjectedTag)
                return CallNextHookEx(_mouseHook, nCode, wParam, lParam);

            if (_onActivityAfterIdle != null)
            {
                long nowTick = Environment.TickCount64;
                long prevTick = Interlocked.Exchange(ref _lastAnyMouseActivityTickMs, nowTick);
                if (nowTick - prevTick >= 3000)
                {
                    Action callback = _onActivityAfterIdle;
                    ThreadPool.QueueUserWorkItem(_ => callback());
                }
            }

            if (msg == WM_MOUSEMOVE)
            {
                NotifyCursorMovedThrottled(info.Pt.X, info.Pt.Y);
                return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }

            if ((nuint)info.ExtraInfo != Actions.InjectedTag)
            {
                string? token = DecodeMouseToken(msg, info.MouseData, out bool isDown, out bool isUp);
                if (token != null)
                {
                    if (isUp)
                    {
                        bool suppressUp;
                        lock (_sync)
                        {
                            suppressUp = _suppressedMouseDown.Remove(token);
                        }
                        if (suppressUp)
                            return (IntPtr)1;
                    }
                    else
                    {
                        var state = _snapshot;
                        if (state.Detecting)
                        {
                            if (isDown)
                            {
                                lock (_sync)
                                {
                                    _suppressedMouseDown.Add(token);
                                }
                            }
                            string captured = token;
                            ThreadPool.QueueUserWorkItem(_ => _onDetected(captured));
                            return (IntPtr)1;
                        }

                        if (state.Active)
                        {
                            // Resolve the exact profile under the cursor coordinates of this click so fast window transitions never use a stale profile.
                            var map = ResolveMapAtPoint(state, info.Pt.X, info.Pt.Y, out string? matchedExe);
                            if (map.MouseBindings.TryGetValue(token, out var slot))
                            {
                                var evt = new HookTriggeredEvent(slot, map.Profile, matchedExe, token);
                                ThreadPool.QueueUserWorkItem(_ => _onTriggered(evt));

                                if (slot.Replace)
                                {
                                    if (isDown)
                                    {
                                        lock (_sync)
                                        {
                                            _suppressedMouseDown.Add(token);
                                        }
                                    }
                                    return (IntPtr)1;
                                }
                            }
                        }
                    }
                }
            }
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void NotifyCursorMovedThrottled(int x, int y)
    {
        if (_onCursorMoved == null)
            return;

        var state = _snapshot;
        if (!state.Active || state.AppMaps.Count == 0)
            return;

        if (Math.Abs(x - _lastMoveX) + Math.Abs(y - _lastMoveY) < 4)
            return;

        long now = Environment.TickCount64;
        if (now - _lastMoveTickMs < 28)
            return;

        _lastMoveX = x;
        _lastMoveY = y;
        _lastMoveTickMs = now;

        if (Interlocked.CompareExchange(ref _moveNotifyQueued, 1, 0) == 0)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    _onCursorMoved();
                }
                finally
                {
                    Interlocked.Exchange(ref _moveNotifyQueued, 0);
                }
            });
        }
    }

    private static string? DecodeMouseToken(int msg, uint mouseData, out bool isDown, out bool isUp)
    {
        isDown = false;
        isUp = false;

        switch (msg)
        {
            case WM_MBUTTONDOWN:
                isDown = true;
                return "Mouse:Middle";
            case WM_MBUTTONUP:
                isUp = true;
                return "Mouse:Middle";
            case WM_XBUTTONDOWN:
                isDown = true;
                return ((ushort)(mouseData >> 16)) switch { 1 => "Mouse:X1", 2 => "Mouse:X2", _ => null };
            case WM_XBUTTONUP:
                isUp = true;
                return ((ushort)(mouseData >> 16)) switch { 1 => "Mouse:X1", 2 => "Mouse:X2", _ => null };
            case WM_MOUSEHWHEEL:
                short delta = (short)(mouseData >> 16);
                return delta < 0 ? "Hw:0200" : delta > 0 ? "Hw:0100" : null;
            default:
                return null;
        }
    }

    private IntPtr KeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var state = _snapshot;
            if (state.Active && state.AnySuppressedKeys.Count > 0)
            {
                var info = Marshal.PtrToStructure<KeyboardLowLevelHookStruct>(lParam);
                if ((nuint)info.ExtraInfo != Actions.InjectedTag)
                {
                    int msg = (int)wParam;
                    ushort vk = (ushort)info.VkCode;

                    if (msg is WM_KEYUP or WM_SYSKEYUP)
                    {
                        bool suppressUp;
                        lock (_sync)
                        {
                            suppressUp = _suppressedKeyDown.Remove(vk);
                        }
                        if (suppressUp)
                            return (IntPtr)1;
                    }
                    else if ((msg is WM_KEYDOWN or WM_SYSKEYDOWN) && state.AnySuppressedKeys.Contains(vk))
                    {
                        var cursorApp = CursorAppResolver.ResolveAtCurrentCursor();
                        ProfileBindingMap map = state.DefaultMap;
                        string? matchedExe = null;
                        if (!cursorApp.IsDesktopOrTaskbar
                            && !string.IsNullOrEmpty(cursorApp.ExePath)
                            && state.AppMaps.TryGetValue(cursorApp.ExePath, out var appMap))
                        {
                            map = appMap;
                            matchedExe = cursorApp.ExePath;
                        }

                        if (map.SuppressedKeyBindings.TryGetValue(vk, out var slot))
                        {
                            bool firstPress;
                            lock (_sync)
                            {
                                firstPress = _suppressedKeyDown.Add(vk);
                            }
                            if (firstPress)
                            {
                                var evt = new HookTriggeredEvent(slot, map.Profile, matchedExe, $"Key:{vk:X2}");
                                ThreadPool.QueueUserWorkItem(_ => _onTriggered(evt));
                            }
                            return (IntPtr)1;
                        }
                    }
                }
            }
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
    }
}
