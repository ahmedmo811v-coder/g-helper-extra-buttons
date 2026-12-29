using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using GHelper;
using GHelper.Input;
using GHelper.Peripherals.Mouse.Models.Daxi;
using GHelper.UI;

internal static class Tests
{
    private static readonly List<string> Results = [];
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    private static void Call(object instance, string name, params object[] args) => instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, args);
    private static void Pass(string result) { Results.Add("PASS: " + result); Console.WriteLine(Results[^1]); }

    [STAThread]
    private static int Main(string[] args)
    {
        var output = Path.GetFullPath(args.FirstOrDefault(a => a.StartsWith("--output="))?[9..] ?? "build/daxi-tests");
        Directory.CreateDirectory(output);
        var temp = Path.Combine(Path.GetTempPath(), "ghelper-daxi-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            bool coreOnly = args.Contains("--core-only");
            // RForm reads only this test executable's config, never the user's real one.
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "config.json"),
                args.Contains("--dark") ? "{\"ui_mode\":\"dark\"}" : "{\"ui_mode\":\"light\"}");
            Application.SetHighDpiMode(args.Contains("--simulate175") ? HighDpiMode.PerMonitorV2 : HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            SourceChecks.Run(Path.Combine(output, "source-checks.txt"));
            Pass("Reused Daxi protocol, Extra/wheel isolation, profiles, shortcut and pointer-speed tests.");
            Migration(temp);
            if (!coreOnly)
            {
                RuntimeAndUi(temp, output, args.Contains("--dark"), args.Contains("--simulate175"));
                CursorResolver();
                if (args.Contains("--inspect-device")) InspectDevice(temp);
            }
            File.WriteAllLines(Path.Combine(output, args.Contains("--dark") ? "dark-results.txt" : "results.txt"), Results);
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex);
            File.WriteAllText(Path.Combine(output, "failure.txt"), ex.ToString());
            return 1;
        }
        finally
        {
            // Only files created in this uniquely named test directory are removed.
            Directory.Delete(temp, recursive: true);
        }
    }

    private static void Migration(string temp)
    {
        string legacy = Path.Combine(temp, "original"); Directory.CreateDirectory(legacy);
        var doc = ProfileStore.CreateDefaultDocument([new Slot("Back", Trigger: "Mouse:X1", Action: "Copy")]);
        var (withApp, app) = ProfileStore.CreateProfile(doc, "Browser", null);
        withApp = ProfileStore.LinkApp(withApp, app.Id, @"C:\Apps\browser.exe", false);
        withApp = ProfileStore.UpdatePointerSpeed(withApp, app.Id, 17);
        ProfileStore.Save(Path.Combine(legacy, "profiles.json"), withApp);
        Bindings.SaveSettings(new AppSettings(Active: false), Path.Combine(legacy, "settings.json"));
        string original = File.ReadAllText(Path.Combine(legacy, "profiles.json"));
        string destination = Path.Combine(temp, "imported.json");
        var imported = DaxiSettings.LoadOrImport(destination, legacy);
        Check(imported.Active == false && imported.Document.Profiles.Count == 2, "Import lost active state or profiles.");
        Check(ProfileStore.ResolveForExecutable(imported.Document, @"C:\Apps\browser.exe").Profile.PointerSpeed == 17, "Import lost app link or speed.");
        Check(File.ReadAllText(Path.Combine(legacy, "profiles.json")) == original, "Import modified original data.");
        ProfileStore.Save(Path.Combine(legacy, "profiles.json"), doc);
        Check(DaxiSettings.LoadOrImport(destination, legacy).Document.Profiles.Count == 2, "Existing destination was imported twice.");
        File.WriteAllText(destination, "{damaged");
        bool rejected = false;
        try { DaxiSettings.LoadOrImport(destination, legacy); } catch { rejected = true; }
        Check(rejected && File.ReadAllText(destination) == "{damaged", "Damaged destination was overwritten.");

        File.WriteAllText(Path.Combine(legacy, "profiles.json"), "{bad source");
        string second = Path.Combine(temp, "bad-import.json");
        rejected = false;
        try { DaxiSettings.LoadOrImport(second, legacy); } catch { rejected = true; }
        Check(rejected && !File.Exists(second), "Invalid source produced an empty destination.");
        File.Delete(Path.Combine(legacy, "profiles.json"));
        Bindings.Save(Path.Combine(legacy, "bindings.json"), [new Slot("Back", Trigger: "Mouse:X1", Action: "Paste")]);
        Check(ProfileStore.GetDefault(DaxiSettings.LoadOrImport(second, legacy).Document).Bindings[0].Action == "Paste", "Legacy bindings did not migrate.");
        File.Delete(second);
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{broken settings");
        rejected = false;
        try { DaxiSettings.LoadOrImport(second, legacy); } catch { rejected = true; }
        Check(rejected && !File.Exists(second), "Damaged settings were silently discarded.");
        var aliases = ProfileStore.ValidateAndNormalize(ProfileStore.CreateDefaultDocument(
            [new Slot("Legacy middle", Trigger: "Hw:0004", Action: "Copy")]));
        Check(ProfileStore.GetDefault(aliases).Bindings[0].Trigger == "Mouse:Middle", "Legacy alias was not normalized.");
        var routing = ProfileStore.CreateDefaultDocument();
        var (routingDoc, routed) = ProfileStore.CreateProfile(routing, "Click profile", null);
        routingDoc = ProfileStore.UpdateBindings(routingDoc, routed.Id,
            [new Slot("Middle", Trigger: "Mouse:Middle", Action: "Copy", Replace: false),
             new Slot("Side", Trigger: "Hw:0100", Action: "Paste")]);
        Check(DaxiHardware.ComputeRoutingMask(routingDoc, ProfileStore.GetDefault(routingDoc), true, false) == 0x0104,
            "Replayable controls are not stable across profiles or original+custom mode.");
        Pass("One-time full import, paused state, legacy bindings and corrupt-file preservation.");
    }

    private static void RuntimeAndUi(string temp, string output, bool dark, bool simulate175)
    {
        int speed = 11;
        int writes = 0;
        string store = Path.Combine(temp, "runtime.json");
        var sent = new List<(Slot? Binding, string? Native)>();
        using var mouse = new DaxiMouse(store, Path.Combine(temp, "missing"),
            new PointerSpeedController(() => speed, s => { speed = s; writes++; }), testMode: true,
            testAction: (slot, native) => sent.Add((slot, native)));
        var doc = ProfileStore.UpdatePointerSpeed(mouse.Document, ProfileStore.DefaultId, 7);
        var (withApp, app) = ProfileStore.CreateProfile(doc, "Editor", null);
        withApp = ProfileStore.LinkApp(withApp, app.Id, @"C:\Apps\editor.exe", false);
        withApp = ProfileStore.UpdatePointerSpeed(withApp, app.Id, 15);
        withApp = ProfileStore.UpdateBindings(withApp, app.Id, [new Slot("Extra", Trigger: "Hw:0400", Action: "Copy")]);
        mouse.SaveDocument(withApp);
        Check(speed == 11 && !mouse.WatchingProfiles && !mouse.HasInputReceiver, "Disconnected device started runtime work.");
        mouse.SimulateConnection(true);
        Check(speed == 7 && mouse.WatchingProfiles, "Connected default profile not applied.");
        mouse.SimulateCursor(@"C:\Apps\editor.exe");
        Check(speed == 15 && mouse.ActiveProfile.Profile.Id == app.Id, "Cursor profile did not switch.");
        int writesBeforeUi = writes;
        using (var form = new DaxiMouseSettings(mouse))
        {
            form.Show(); Application.DoEvents();
            ShowWindow(form.Handle, 5);
            SetWindowPos(form.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
            Application.DoEvents();
            if (simulate175) ChangeDpi(form, 168);
            int testedDpi = form.DeviceDpi;
            Console.WriteLine($"UI DPI: {testedDpi}; screen {Screen.FromControl(form).WorkingArea}");
            if (simulate175) Check(testedDpi == 168, "Simulated DPI change did not reach 175%.");
            Check(form.darkTheme == dark, "Theme did not follow G-Helper settings.");
            var profileCombo = Field<RComboBox>(form, "_profiles");
            Check(profileCombo.Text.Length > 0, "Editing profile name is blank.");
            var appList = Field<ListBox>(form, "_apps");
            var speedControl = Field<RTrackBar>(form, "_speed");
            Check(appList.RectangleToScreen(appList.ClientRectangle).Bottom <= speedControl.PointToScreen(Point.Empty).Y,
                "Linked apps overlap pointer speed controls.");
            profileCombo.SelectedIndex = 0; Application.DoEvents();
            Check(mouse.ActiveProfile.Profile.Id == app.Id && speed == 15 && writes == writesBeforeUi, "Editing profile changed runtime profile or speed.");
            Field<RCheckBox>(form, "_replace").Checked = true;
            Call(form, "Commit", "Keyboard shortcut", "Ctrl+Shift+T");
            Check(ProfileStore.GetDefault(mouse.Document).Bindings[0].Target == "Ctrl+Shift+T", "UI did not save shortcut.");
            Call(form, "ShortcutKeyDown", Field<RTextBox>(form, "_shortcut"), new KeyEventArgs(Keys.Delete));
            Check(ProfileStore.GetDefault(mouse.Document).Bindings[0].Target == "Delete", "Delete was not recorded as shortcut.");
            profileCombo.SelectedIndex = 1; Application.DoEvents();
            var presets = Field<Dictionary<string, RButton>>(form, "_presets");
            presets["Copy"].PerformClick(); Application.DoEvents();
            Check(mouse.ActiveProfile.Profile.Bindings.Any(b => b.Action == "Copy"), "Preset did not save instantly.");
            Call(form, "Commit", "Type text", "Arabic العربية\nsecond line");
            Check(mouse.ActiveProfile.Profile.Bindings.Any(b => b.Target == "Arabic العربية\nsecond line"), "Multiline text lost content.");
            // Run every action through validation/persistence without synthesizing OS input.
            foreach (string action in Profile.Actions.Where(a => a != "None"))
            {
                string target = action switch { "Keyboard shortcut" => "Ctrl+Shift+T", "Type text" => "Text", "Open URL" => "https://example.com", "Launch file or app" => @"C:\Windows\notepad.exe", _ => "" };
                Call(form, "Commit", action, target);
                Check(mouse.ActiveProfile.Profile.Bindings.Any(b => b.Action == action), "Action not supported in merged UI: " + action);
            }
            Call(form, "Commit", "Keyboard shortcut", "Ctrl+C");
            for (int tab = 0; tab < 4; tab++)
            {
                Call(form, "ShowTab", tab); Application.DoEvents();
                var imagePath = Path.Combine(output, $"{(dark ? "dark" : "light")}-tab-{tab}.png");
                using var image = new Bitmap(form.Width, form.Height);
                using (var graphics = Graphics.FromImage(image)) graphics.CopyFromScreen(form.Location, Point.Empty, image.Size);
                image.Save(imagePath);
            }
            form.Size = form.MinimumSize; Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height))
            {
                using (var graphics = Graphics.FromImage(image)) graphics.CopyFromScreen(form.Location, Point.Empty, image.Size);
                image.Save(Path.Combine(output, $"{(dark ? "dark" : "light")}-minimum.png"));
            }
            Check(Field<RComboBox>(form, "_profiles").Width > 0 && Field<RTextBox>(form, "_target").Width > 0, "Layout collapsed.");
            Check(mouse.ViewCount == 1, "View subscription missing.");
            form.Close(); Application.DoEvents();
        }
        Check(mouse.ViewCount == 0 && speed == 15 && mouse.Running, "Closing settings stopped runtime or leaked view.");
        using var process = Process.GetCurrentProcess();
        CycleViews(mouse, 12);
        CollectUi(); process.Refresh();
        int handlesBefore = process.HandleCount;
        int userBefore = GetGuiResources(process.Handle, 1), gdiBefore = GetGuiResources(process.Handle, 0);
        var closedViews = CycleViews(mouse, 24);
        Check(mouse.ViewCount == 0 && mouse.Running, "Repeated view lifecycle leaked subscriptions.");
        CollectUi(); process.Refresh();
        Console.WriteLine($"Lifecycle resources: process handles {handlesBefore} -> {process.HandleCount}; USER {userBefore} -> {GetGuiResources(process.Handle, 1)}; GDI {gdiBefore} -> {GetGuiResources(process.Handle, 0)}");
        int userAfter = GetGuiResources(process.Handle, 1), gdiAfter = GetGuiResources(process.Handle, 0);
        CycleViews(mouse, 24);
        CollectUi();
        Console.WriteLine($"Steady-state resources: USER {userAfter} -> {GetGuiResources(process.Handle, 1)}; GDI {gdiAfter} -> {GetGuiResources(process.Handle, 0)}; previous views alive {closedViews.Count(v => v.IsAlive)}");
        Check(closedViews.All(v => !v.IsAlive), "Disposed settings windows were retained.");
        Check(GetGuiResources(process.Handle, 1) <= userAfter + 2 && GetGuiResources(process.Handle, 0) <= gdiAfter + 2,
            "Settings lifecycle leaked USER/GDI resources.");
        int count = sent.Count;
        mouse.SimulateInput("Hw:0400", true);
        mouse.SimulateInput("Hw:0400", false);
        Check(sent.Count == count + 1 && sent[^1].Binding?.Action == "Copy", "Cross-source dispatch ran twice or selected stale profile.");
        mouse.SimulateCursor(null);
        Check(speed == 7, "Desktop/Taskbar fallback lost Default speed.");
        Thread.Sleep(30);
        mouse.SimulateInput("Hw:0400", true);
        Check(sent[^1].Binding == null && sent[^1].Native == "Hw:0400", "Unassigned Extra lost native replay.");
        mouse.SetActive(false);
        Check(speed == 11 && !mouse.WatchingProfiles, "Pause did not restore speed or stop watching.");
        mouse.SetActive(true); mouse.SimulateCursor(@"C:\Apps\editor.exe");
        mouse.SimulateConnection(false);
        Check(speed == 11 && !mouse.WatchingProfiles && !mouse.HasFallbackHook, "Disconnect retained runtime resources.");
        mouse.SimulateConnection(true);
        Check(speed == 15, "Reconnect did not recover active profile.");
        mouse.Suspend();
        Check(speed == 11 && !mouse.WatchingProfiles, "Suspend did not restore state.");
        mouse.Dispose(); Check(speed == 11, "Dispose lost Windows baseline.");
        Pass($"Runtime profile separation, pause/disconnect/reconnect/suspend, native replay, deduplication and every UI action ({(dark ? "dark" : "light")}, {(simulate175 ? "175% simulated DPI change" : "native display DPI")}).");
        Pass("Repeated settings disposal leaves the runtime active with zero view subscriptions.");
        IdleMeasurement(temp, output);
    }

    private static void IdleMeasurement(string temp, string output)
    {
        using var process = Process.GetCurrentProcess();
        static void Pump()
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 1500) { Application.DoEvents(); Thread.Sleep(20); }
        }
        Pump(); process.Refresh(); var before = process.TotalProcessorTime;
        Pump(); process.Refresh(); double baseline = (process.TotalProcessorTime - before).TotalMilliseconds;
        using var mouse = new DaxiMouse(Path.Combine(temp, "idle.json"), Path.Combine(temp, "idle-source"),
            new PointerSpeedController(() => 10, _ => throw new Exception("Idle runtime changed speed.")), testMode: true);
        process.Refresh(); before = process.TotalProcessorTime;
        Pump(); process.Refresh(); double idle = (process.TotalProcessorTime - before).TotalMilliseconds;
        Check(!mouse.HasInputReceiver && !mouse.HasFallbackHook && !mouse.WatchingProfiles, "Disconnected runtime retained active input work.");
        File.WriteAllText(Path.Combine(output, "idle-measurement.txt"), $"Isolated test process, 1.5 seconds per sample; includes UI message pumping.\nBaseline CPU time: {baseline:F2} ms\nDisconnected Daxi runtime CPU time: {idle:F2} ms\nRaw registration: false; hooks: false; profile timer: false.\nThis is not a whole-GHelper CPU/RAM benchmark.\n");
        Pass($"Disconnected runtime has no receiver/hooks/profile timer; isolated idle CPU {idle:F2} ms over 1.5 s (baseline {baseline:F2} ms).");
    }

    private static void CollectUi()
    {
        Application.DoEvents();
        GC.Collect(); GC.WaitForPendingFinalizers();
        GC.Collect(); GC.WaitForPendingFinalizers();
        Application.DoEvents();
    }

    // A separate stack frame prevents the JIT's last loop local from retaining a
    // disposed form during measurement and looking like a native-resource leak.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> CycleViews(DaxiMouse mouse, int count)
    {
        var references = new List<WeakReference>();
        for (int i = 0; i < count; i++)
        {
            using var view = new DaxiMouseSettings(mouse);
            references.Add(new WeakReference(view));
            _ = view.Handle; view.Close();
        }
        return references;
    }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hwnd, int msg, IntPtr wparam, ref NativeRect rect);
    private static void ChangeDpi(Form form, int dpi)
    {
        var area = Screen.FromControl(form).WorkingArea;
        double factor = dpi / (double)form.DeviceDpi;
        var rect = new NativeRect { Left = area.Left + 8, Top = area.Top + 8,
            Right = area.Left + 8 + Math.Min(area.Width - 16, (int)(form.Width * factor)),
            Bottom = area.Top + 8 + Math.Min(area.Height - 16, (int)(form.Height * factor)) };
        SendMessageW(form.Handle, 0x02E0, new IntPtr(dpi | dpi << 16), ref rect);
        Application.DoEvents();
    }
    private static void CursorResolver()
    {
        Point previous = Cursor.Position;
        using var one = new Form { Text = "Profile resolver test A", StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(60, 70, 280, 150) };
        using var two = new Form { Text = "Profile resolver test B", StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(390, 70, 280, 150) };
        try
        {
            one.Show(); two.Show(); two.Activate(); Application.DoEvents();
            var point = one.PointToScreen(new Point(35, 40));
            SetCursorPos(point.X, point.Y); Application.DoEvents();
            var resolved = CursorAppResolver.ResolveAtCurrentCursor();
            Check(resolved.RootWindow == one.Handle && resolved.ExePath?.EndsWith("DaxiIntegrationTests.exe", StringComparison.OrdinalIgnoreCase) == true, "Resolver followed foreground instead of cursor.");
            Pass("Native cursor resolver follows a non-focused window and preserves the local resolver implementation.");
        }
        finally { SetCursorPos(previous.X, previous.Y); one.Close(); two.Close(); }
    }

    private static void InspectDevice(string temp)
    {
        string userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaxiControl");
        string profiles = Path.Combine(userData, "profiles.json");
        if (File.Exists(profiles))
        {
            byte[] original = File.ReadAllBytes(profiles);
            var imported = DaxiSettings.LoadOrImport(Path.Combine(temp, "actual-user-import.json"), userData);
            Check(File.ReadAllBytes(profiles).SequenceEqual(original), "Real source profiles changed during import.");
            Pass($"Existing user data imports into an isolated destination: {imported.Document.Profiles.Count} profiles; original file unchanged.");
        }
        // Discovery only. The running standalone application blocks all writes/hooks.
        var source = Process.GetProcessesByName("DaxiControl");
        bool sourceRunning = source.Length > 0; foreach (var process in source) process.Dispose();
        if (!sourceRunning) { Results.Add("SKIP: Read-only live discovery requires Daxi Control running as an ownership guard."); return; }
        using var mouse = new DaxiMouse(Path.Combine(temp, "discovery.json"), Path.Combine(temp, "none"),
            new PointerSpeedController(() => 10, _ => throw new Exception("Live discovery changed pointer speed.")));
        mouse.CheckConflicts(); mouse.RefreshDevices();
        var deadline = Stopwatch.StartNew();
        while (!mouse.Connected && deadline.ElapsedMilliseconds < 15000) { Application.DoEvents(); Thread.Sleep(20); }
        Check(mouse.Connected && mouse.StandaloneRunning, "Connected Daxi device not discovered or ownership guard missing.");
        Check(!mouse.HasInputReceiver && !mouse.HasFallbackHook && mouse.DesiredMask == 0, "Read-only discovery installed input routing or modified mask.");
        Pass("Connected Daxi hardware discovered while standalone ownership blocks writes, raw registration and hooks.");
    }
}
