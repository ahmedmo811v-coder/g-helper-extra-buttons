#nullable enable
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GHelper.Input;

namespace GHelper.Peripherals.Mouse.Models.Daxi;

/// <summary>One device runtime owned by G-Helper, independently of its settings window.</summary>
internal sealed class DaxiMouse : IPeripheral, IDisposable
{
    private sealed class InputWindow : NativeWindow, IDisposable
    {
        private const int Dispatch = 0x8000 + 91;
        private readonly ConcurrentQueue<Action> _pending = new();
        private readonly DaxiMouse _owner;
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam);
        internal InputWindow(DaxiMouse owner)
        {
            _owner = owner;
            CreateHandle(new CreateParams { Caption = "GHelper Daxi input", Parent = new IntPtr(-3) });
        }
        internal void Post(Action action)
        {
            if (Handle == IntPtr.Zero || _owner._disposed) return;
            _pending.Enqueue(action);
            PostMessageW(Handle, Dispatch, IntPtr.Zero, IntPtr.Zero);
        }
        protected override void WndProc(ref Message m)
        {
            try
            {
                if (m.Msg == Dispatch)
                {
                    while (!_owner._disposed && _pending.TryDequeue(out var action)) action();
                }
                else if (m.Msg == RawInput.WM_INPUT && _owner._registered) _owner.Receive(m.LParam);
            }
            catch (Exception ex) { _owner.Report("Mouse input: " + ex.Message); }
            finally { base.WndProc(ref m); }
        }
        public void Dispose() { while (_pending.TryDequeue(out _)) { } DestroyHandle(); }
    }

    private readonly InputWindow _window;
    private readonly DaxiHardware _hardware;
    private readonly PointerSpeedController _speed;
    private readonly System.Windows.Forms.Timer _profileWatch = new() { Interval = 800 };
    private readonly System.Windows.Forms.Timer _conflictWatch = new() { Interval = 3000 };
    private readonly SemaphoreSlim _discovery = new(1, 1);
    private readonly Dictionary<IntPtr, RawInput.Endpoint> _endpoints = [];
    private readonly HashSet<string> _down = [];
    private readonly Dictionary<string, (long Time, bool Vendor)> _recent = new(StringComparer.Ordinal);
    private readonly string _profilesPath;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly bool _testMode;
    private readonly Action<Slot?, string?>? _testAction;
    private readonly Action _mouseActivity;
    private InputHook? _fallbackHook;
    private ProfileDocument _document = ProfileStore.CreateDefaultDocument();
    private ResolvedProfile _resolution;
    private bool _registered, _keyboardRegistered, _engaged, _suspended, _refreshPending;
    private volatile bool _disposed;
    private int _viewCount;
    private long _lastMove, _lastActivity;
    private volatile int _generation;
    private readonly ConcurrentQueue<(Slot? Binding, string? Native, int Generation)> _actions = new();
    private int _actionWorker;
    private string? _testExe;

    internal event Action? Changed;
    internal event Action<string>? ButtonPressed;
    internal event Action? ConnectionChanged;
    internal ProfileDocument Document => _document;
    internal ResolvedProfile ActiveProfile => _resolution;
    internal bool Active { get; private set; }
    internal bool Connected { get; private set; }
    internal bool StandardFallback { get; private set; }
    internal bool Identifying { get; private set; }
    internal bool ReadOnly { get; private set; }
    internal bool StandaloneRunning { get; private set; }
    internal bool VendorRunning { get; private set; }
    internal string? Error { get; private set; }
    internal bool HasInputReceiver => _registered;
    internal bool HasFallbackHook => _fallbackHook?.IsInstalled == true;
    internal bool WatchingProfiles => _profileWatch.Enabled;
    internal int ViewCount => _viewCount;
    internal ushort DesiredMask => _hardware.CurrentMask;
    internal bool Running => Active && !_suspended && !ReadOnly && !StandaloneRunning && !VendorRunning && (Connected || StandardFallback);
    // Read-only presentation data; opening settings must not perform device I/O.
    internal string ConnectionSummary => _hardware.IsConnected ? _hardware.ConnectedTransportsSummary + " · Direct HID"
        : Connected ? "Daxi · standard input" : "Disconnected";
    internal string RedirectionSummary => _hardware.HasConfirmedEndpoint ? "Confirmed"
        : _hardware.IsConnected ? "Awaiting confirmation" : "Unavailable";
    internal string InputModeSummary => StandardFallback ? "Standard Mouse Mode"
        : _hardware.IsConnected ? "Direct hardware" : Connected ? "Standard input" : "Disconnected";
    internal string GetConnectionDiagnostics() => string.Join(Environment.NewLine,
        "Connection: " + ConnectionSummary,
        "Status: " + ConnectionStatus,
        "Button redirection: " + RedirectionSummary,
        $"HID endpoints: {_hardware.EndpointCount}; input endpoints: {_endpoints.Count}",
        $"Requested mask: 0x{_hardware.CurrentMask:X4}; confirmed mask: 0x{_hardware.ConfirmedMask:X4}",
        "Input mode: " + InputModeSummary,
        "Input receiver: " + HasInputReceiver + "; fallback hook: " + HasFallbackHook,
        ProfileStatus,
        "Read-only: " + ReadOnly,
        "Last error: " + (Error ?? "None"));
    internal string ConnectionStatus => StandaloneRunning ? "Daxi Control is running — close it, then Refresh"
        : VendorRunning ? "Mouse Assistant is running — it can overwrite mouse assignments"
        : _hardware.HasConfirmedEndpoint ? "Direct Hardware Active · " + _hardware.ConnectedTransportsSummary
        : _hardware.IsConnected ? "Direct Hardware Connected · awaiting confirmation"
        : Connected ? "Daxi Mouse Connected · standard input"
        : StandardFallback ? "Standard Mouse Mode · applies to all mice"
        : "Daxi mouse disconnected";
    internal string ProfileStatus => !Running ? "Current profile: Paused"
        : "Current profile: " + _resolution.Profile.Name + (_resolution.MatchedExeName is { } exe ? " · " + exe : "");

    internal DaxiMouse(string? profilesPath = null, string? legacyDirectory = null,
        PointerSpeedController? speed = null, bool testMode = false, Action<Slot?, string?>? testAction = null)
    {
        _testMode = testMode;
        _testAction = testAction;
        _profilesPath = profilesPath ?? ProfileStore.PathName;
        _speed = speed ?? new PointerSpeedController();
        _window = new InputWindow(this);
        _hardware = new DaxiHardware((ok, text) => _window.Post(() =>
        {
            if (ok && !ReadOnly) Error = null;
            if (!ok && Running) Report(text);
            Changed?.Invoke();
        }));
        _mouseActivity = OnMouseActivity;
        _resolution = new(ProfileStore.GetDefault(_document), null);
        try
        {
            var loaded = DaxiSettings.LoadOrImport(_profilesPath, legacyDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaxiControl"));
            _document = loaded.Document;
            Active = testMode ? loaded.Active ?? true : AppConfig.Get("daxi_active", (loaded.Active ?? true) ? 1 : 0) == 1;
            if (!testMode && loaded.Active.HasValue && AppConfig.Get("daxi_active") < 0)
                AppConfig.Set("daxi_active", Active ? 1 : 0);
        }
        catch (Exception ex)
        {
            ReadOnly = true;
            Error = "Could not load Daxi profiles; original files were preserved. " + ex.Message;
        }
        StandardFallback = !testMode && AppConfig.Is("daxi_standard_fallback");
        _resolution = new(ProfileStore.GetDefault(_document), null);
        _profileWatch.Tick += (_, _) => RefreshProfile();
        _conflictWatch.Tick += (_, _) => CheckConflicts();
    }

    internal void RefreshDevices() => _window.Post(() => { _refreshPending = true; _ = RefreshDevicesAsync(); });

    private async Task RefreshDevicesAsync()
    {
        if (_disposed || _testMode) return;
        if (!await _discovery.WaitAsync(0)) return;
        _refreshPending = false;
        try
        {
            var found = await Task.Run(() =>
            {
                var endpoints = RawInput.Enumerate();
                bool direct = _hardware.Discover(enableSync: _engaged);
                return (endpoints, direct);
            });
            if (_disposed) return;
            bool wasConnected = Connected;
            _endpoints.Clear(); _down.Clear(); _recent.Clear();
            foreach (var endpoint in found.endpoints.Where(RawInput.IsSupported)) _endpoints[endpoint.Handle] = endpoint;
            foreach (var handle in _hardware.RawDeviceHandles)
                _endpoints[handle] = new(handle, 2, "Daxi MX Pro 1", true, DaxiHardware.VendorUsagePage, DaxiHardware.VendorUsage);
            Connected = found.direct || _endpoints.Count > 0;
            if (wasConnected != Connected) _generation++;
            Identifying = Identifying && (Connected || StandardFallback);
            CheckConflicts();
            RefreshProfile(force: true);
            if (wasConnected != Connected) ConnectionChanged?.Invoke();
            Changed?.Invoke();
        }
        catch (Exception ex) { Report("Device check failed: " + ex.Message); }
        finally
        {
            _discovery.Release();
            if (_refreshPending && !_disposed) _window.Post(() => _ = RefreshDevicesAsync());
        }
    }

    internal void CheckConflicts()
    {
        if (_testMode || _disposed) return;
        bool standalone = IsProcessRunning("DaxiControl");
        bool vendor = DaxiHardware.IsVendorSoftwareRunning();
        if (standalone != StandaloneRunning || vendor != VendorRunning)
        {
            StandaloneRunning = standalone; VendorRunning = vendor;
            Identifying = false;
            Sync(); Changed?.Invoke();
        }
    }

    private static bool IsProcessRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        bool running = processes.Length != 0;
        foreach (var process in processes) process.Dispose();
        return running;
    }

    internal void AttachView() { _viewCount++; if (!_testMode) { CheckConflicts(); _conflictWatch.Start(); } }
    internal void DetachView()
    {
        if (_viewCount > 0) _viewCount--;
        if (_viewCount == 0) { _conflictWatch.Stop(); SetIdentifying(false); }
    }

    internal void SaveDocument(ProfileDocument document)
    {
        if (ReadOnly) throw new InvalidOperationException("Profiles could not be loaded. Recover the file before editing.");
        var validated = ProfileStore.ValidateAndNormalize(document);
        ProfileStore.Save(_profilesPath, validated);
        _document = validated;
        _fallbackHook?.ConfigureProfiles(Running, Identifying, _document);
        RefreshProfile(force: true);
        Changed?.Invoke();
    }

    internal void SetActive(bool active)
    {
        if (_disposed) return;
        Active = active; Identifying = false;
        if (!_testMode) { AppConfig.Set("daxi_active", active ? 1 : 0); CheckConflicts(); }
        _generation++;
        RefreshProfile(force: true); Changed?.Invoke();
    }

    internal void SetStandardFallback(bool enabled)
    {
        StandardFallback = enabled; Identifying = false; _generation++;
        if (!_testMode) AppConfig.Set("daxi_standard_fallback", enabled ? 1 : 0);
        RefreshProfile(force: true); Changed?.Invoke();
    }

    internal void SetIdentifying(bool identify)
    {
        Identifying = identify && !_suspended && !StandaloneRunning && !VendorRunning && (Connected || StandardFallback);
        _down.Clear(); _hardware.ResetHeldState();
        Sync(); Changed?.Invoke();
    }

    internal void Suspend()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread) { _window.Post(Suspend); return; }
        _suspended = true; Identifying = false; _generation++;
        Sync(); Changed?.Invoke();
    }

    internal void Resume()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread) { _window.Post(Resume); return; }
        _suspended = false;
        RefreshDevices();
    }

    private void OnMouseActivity()
    {
        long now = Environment.TickCount64;
        if (now - _lastActivity >= 3000 && _engaged) _hardware.NotifyActivityAfterIdle();
        _lastActivity = now;
        if (_profileWatch.Enabled && now - _lastMove >= 40)
        {
            _lastMove = now;
            RefreshProfile();
        }
    }

    internal void RefreshProfile(bool force = false)
    {
        ResolvedProfile resolved;
        if (_testMode) resolved = ProfileStore.ResolveForExecutable(_document, _testExe);
        else if (!_document.Profiles.Any(p => p.LinkedApps.Count > 0)) resolved = new(ProfileStore.GetDefault(_document), null);
        else
        {
            var app = CursorAppResolver.ResolveAtCurrentCursor();
            resolved = ProfileStore.ResolveForExecutable(_document, app.IsDesktopOrTaskbar ? null : app.ExePath);
        }
        bool changed = resolved != _resolution;
        _resolution = resolved;
        if (changed || force) { Sync(); Changed?.Invoke(); }
    }

    private void Sync()
    {
        if (_disposed) return;
        try { SyncInputEngine(); }
        catch (Exception ex)
        {
            // A failed optional device must not take down laptop controls or leave
            // redirected buttons without a receiver during an interrupted setup.
            _profileWatch.Stop();
            _fallbackHook?.Dispose(); _fallbackHook = null;
            try { if (_engaged) _hardware.RestoreFactoryState(); } catch { }
            _engaged = false;
            try { if (_registered) RawInput.Unregister(_keyboardRegistered); } catch { }
            _registered = false;
            try { _speed.Restore(); } catch { }
            Report("Daxi input setup failed: " + ex.Message);
        }
    }

    private void SyncInputEngine()
    {
        if (_disposed) return;
        bool hasBindings = _document.Profiles.Any(p => p.Bindings.Any(b => b.Enabled && b.Action != "None"));
        bool hasSpeed = _document.Profiles.Any(p => p.PointerSpeed.HasValue);
        bool input = Identifying || Running && (hasBindings || hasSpeed && _document.Profiles.Any(p => p.LinkedApps.Count > 0));
        bool profileWatch = Running && (hasBindings || hasSpeed) && _document.Profiles.Any(p => p.LinkedApps.Count > 0);
        _profileWatch.Enabled = profileWatch;
        try { _speed.Apply(_resolution.Profile.PointerSpeed, Running); }
        catch (Exception ex) { Report(ex.Message); }
        if (_testMode) return;

        // Fallback interception is explicit and mouse-only. Normal Daxi mode never
        // installs a global keyboard or mouse hook that could remap another device.
        bool fallback = StandardFallback && !_hardware.IsConnected && input;
        if (!fallback && _fallbackHook != null) { _fallbackHook.Dispose(); _fallbackHook = null; }
        if (fallback)
        {
            bool installed = _fallbackHook != null;
            _fallbackHook ??= new InputHook(token => _window.Post(() => Capture(token)), evt =>
                _window.Post(() => Dispatch(evt.CanonicalTrigger, false)),
                () => _window.Post(OnMouseActivity));
            _fallbackHook.ConfigureProfiles(Running, Identifying, _document);
            _fallbackHook.Install(keyboard: false);
            // Standard fallback receives only mouse packets; never unrelated keyboards.
            if (!installed)
                foreach (var endpoint in RawInput.Enumerate().Where(e => e.Type == 0)) _endpoints[endpoint.Handle] = endpoint;
        }
        else
        {
            foreach (var key in _endpoints.Where(p => !p.Value.Daxi).Select(p => p.Key).ToArray()) _endpoints.Remove(key);
        }

        bool keyboard = Identifying || _document.Profiles.Any(p => p.Bindings.Any(b => b.Enabled && b.Trigger.StartsWith("Key:", StringComparison.Ordinal)));
        if (_registered && (!input || keyboard != _keyboardRegistered))
        {
            // Reset before unregistering so redirected reports cannot lose their receiver.
            if (!input && _engaged) { _hardware.RestoreFactoryState(); _engaged = false; }
            RawInput.Unregister(_keyboardRegistered); _registered = false;
        }
        if (input && !_registered)
        {
            RawInput.Register(_window.Handle, background: true, keyboard);
            _registered = true; _keyboardRegistered = keyboard;
        }
        if (_hardware.IsConnected && input)
        {
            _hardware.Enable();
            _hardware.SetButtonMaskAsync(DaxiHardware.ComputeRoutingMask(_document, _resolution.Profile, Running, Identifying));
            _engaged = true;
        }
        else if (_engaged) { _hardware.RestoreFactoryState(); _engaged = false; }
    }

    private void Receive(IntPtr input)
    {
        var tokens = RawInput.Decode(input, _endpoints, _down, _hardware, out bool wake, out bool vendor,
            includeMouseButtons: !HasFallbackHook, onMouseActivity: _mouseActivity);
        if (wake && _engaged) _hardware.ReapplyMaskOnWake();
        foreach (var raw in tokens)
        {
            string token = NormalizeToken(raw);
            if (Identifying) { Capture(token); break; }
            Dispatch(token, vendor);
        }
    }

    private void Capture(string token)
    {
        if (!Identifying) return;
        SetIdentifying(false);
        ButtonPressed?.Invoke(NormalizeToken(token));
    }

    internal static string NormalizeToken(string token) => Bindings.NormalizeTrigger(token);

    private void Dispatch(string token, bool vendor)
    {
        RefreshProfile();
        var binding = Running ? _resolution.Profile.Bindings.FirstOrDefault(s => s.Enabled && s.Trigger == token && s.Action != "None") : null;
        long now = Environment.TickCount64;
        if (_recent.TryGetValue(token, out var previous) && previous.Vendor != vendor && now - previous.Time < 28) return;
        _recent[token] = (now, vendor);
        if (_recent.Count > 128) _recent.Clear();
        if (binding != null) QueueAction(binding, vendor && !binding.Replace ? token : null);
        else if (vendor) QueueAction(null, token);
        if (_viewCount > 0) ButtonPressed?.Invoke(token);
    }

    private void QueueAction(Slot? binding, string? native)
    {
        if (_testMode) { _testAction?.Invoke(binding, native); return; }
        _actions.Enqueue((binding, native, _generation));
        StartActionWorker();
    }

    private void StartActionWorker()
    {
        if (Interlocked.CompareExchange(ref _actionWorker, 1, 0) != 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                while (_actions.TryDequeue(out var action))
                {
                    if (_disposed || action.Generation != _generation) continue;
                    try
                    {
                        if (action.Binding != null) Actions.Run(action.Binding);
                        if (action.Native != null) Actions.RunNativeFallback(action.Native);
                    }
                    catch (Exception ex) { _window.Post(() => Report("Mouse action failed: " + ex.Message)); }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _actionWorker, 0);
                if (!_disposed && !_actions.IsEmpty) StartActionWorker();
            }
        });
    }

    private void Report(string text) { Error = text; Changed?.Invoke(); }

    // Isolated tests exercise the runtime without registering input or writing hardware.
    internal void SimulateConnection(bool connected) { if (!_testMode) throw new InvalidOperationException(); Connected = connected; RefreshProfile(true); }
    internal void SimulateCursor(string? executable) { if (!_testMode) throw new InvalidOperationException(); _testExe = executable; RefreshProfile(); }
    internal void SimulateInput(string token, bool vendor) { if (!_testMode) throw new InvalidOperationException(); Dispatch(NormalizeToken(token), vendor); }

    public bool IsDeviceReady => Connected;
    public int Battery => 0;
    public bool Charging => false;
    public bool CanExport() => false;
    public byte[] Export() => [];
    public bool Import(byte[] blob) => false;
    public PeripheralType DeviceType() => PeripheralType.Mouse;
    public string GetDisplayName() => "Daxi MX Pro 1";
    public bool HasBattery() => false;
    public void SynchronizeDevice() { }
    public void ReadBattery() { }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _generation++;
        _profileWatch.Dispose(); _conflictWatch.Dispose();
        _fallbackHook?.Dispose(); _fallbackHook = null;
        if (!_engaged) _hardware.DisableDirectHardware();
        _hardware.Dispose();
        try { _speed.Restore(); } catch (Exception ex) { Logger.WriteLine("Daxi pointer speed restore: " + ex.Message); }
        try { if (_registered) RawInput.Unregister(_keyboardRegistered); }
        catch (Exception ex) { Logger.WriteLine("Daxi raw input cleanup: " + ex.Message); }
        finally { _registered = false; _window.Dispose(); }
    }
}
