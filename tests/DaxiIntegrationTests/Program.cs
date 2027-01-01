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
    private static T Invoke<T>(object instance, string name, params object[] args) => (T)instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, args)!;
    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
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
            if (args.Contains("--modal-only"))
            {
                ModalDialogs(temp, args.Contains("--simulate175"));
                File.WriteAllLines(Path.Combine(output, "modal-results.txt"), Results);
                return 0;
            }
            SourceChecks.Run(Path.Combine(output, "source-checks.txt"));
            Pass("Reused Daxi protocol, Extra/wheel isolation, profiles, shortcut and pointer-speed tests.");
            Migration(temp);
            WindowPlacement();
            if (!coreOnly)
            {
                MenuDisposeAndMtaPicker();
                RuntimeAndUi(temp, output, args.Contains("--dark"), args.Contains("--simulate175"));
                ModalDialogs(temp, args.Contains("--simulate175"));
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
            Capture(form, Path.Combine(output, "initial.png"));
            File.WriteAllLines(Path.Combine(output, "layout.txt"), new[] { $"Form: {form.Bounds}, client {form.ClientSize}, DPI {form.DeviceDpi}" }.Concat(Descendants(form).Select(c => $"{c.GetType().Name}: {c.Text.ReplaceLineEndings(" ")} bounds {c.Bounds}, preferred {c.PreferredSize}, visible {c.Visible}")));
            Check(Field<ListBox>(form, "_buttons").ItemHeight * 8 <= Field<ListBox>(form, "_buttons").ClientSize.Height,
                "Supported mouse buttons require scrolling at the default size.");
            Check(form.RectangleToScreen(form.ClientRectangle).Contains(Field<RButton>(form, "_advanced").RectangleToScreen(Field<RButton>(form, "_advanced").ClientRectangle)),
                "Footer is clipped at the default size or after changing DPI.");
            profileCombo.SelectedIndex = 0; Application.DoEvents();
            Check(!Field<RButton>(form, "_linkedApps").Enabled, "Default profile allows app links.");
            Check(mouse.ActiveProfile.Profile.Id == app.Id && speed == 15 && writes == writesBeforeUi, "Editing profile changed runtime profile or speed.");
            Field<RCheckBox>(form, "_replace").Checked = true;
            Call(form, "Commit", "Keyboard shortcut", "Ctrl+Shift+T");
            Check(ProfileStore.GetDefault(mouse.Document).Bindings[0].Target == "Ctrl+Shift+T", "UI did not save shortcut.");
            Call(form, "ShortcutKeyDown", Field<RTextBox>(form, "_shortcut"), new KeyEventArgs(Keys.Delete));
            Check(ProfileStore.GetDefault(mouse.Document).Bindings[0].Target == "Delete", "Delete was not recorded as shortcut.");
            profileCombo.SelectedIndex = 1; Application.DoEvents();
            Check(Field<RButton>(form, "_linkedApps").Enabled, "Linked apps unavailable for the editing app profile.");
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
            Dialogs(form, mouse, app.Id, output, dark);
            mouse.SetIdentifying(true);
            mouse.SimulateInput("Hw:0400", true); mouse.SimulateInput("Hw:0400", false); Application.DoEvents();
            Check(Field<string>(form, "_token") == "Hw:0400", "Identifying the physical Extra button selected the wrong row/editor.");
            mouse.SetIdentifying(false);
            Field<ListBox>(form, "_buttons").SelectedIndex = 0; Application.DoEvents();
            for (int tab = 0; tab < 4; tab++)
            {
                Call(form, "ShowTab", tab); Application.DoEvents();
                if (tab == 0)
                {
                    var page = Field<Panel[]>(form, "_pages")[0];
                    var last = Field<Dictionary<string, RButton>>(form, "_presets")["Disable button"];
                    Check(page.RectangleToScreen(page.ClientRectangle).Contains(last.RectangleToScreen(last.ClientRectangle)), "Shortcut grid clipped at default size.");
                }
                var imagePath = Path.Combine(output, $"{(dark ? "dark" : "light")}-tab-{tab}.png");
                Capture(form, imagePath);
            }
            form.Size = form.MinimumSize; Application.DoEvents();
            Capture(form, Path.Combine(output, $"{(dark ? "dark" : "light")}-minimum.png"));
            Check(Field<RComboBox>(form, "_profiles").Width > 0 && Field<RTextBox>(form, "_target").Width > 0, "Layout collapsed.");
            Check(mouse.ViewCount == 1, "View subscription missing.");
            form.Close(); Application.DoEvents();
        }
        Check(mouse.ViewCount == 0 && speed == 15 && mouse.Running, "Closing settings stopped runtime or leaked view.");
        PlacementWithHost(mouse);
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

    private static void WindowPlacement()
    {
        var area = new Rectangle(0, 0, 2560, 1400);
        var host = new Rectangle(1900, 250, 550, 800);
        var desired = new Size(1100, 750); var minimum = new Size(800, 580);
        var left = DaxiMouseSettings.PlaceWindow(desired, minimum, host, [area], 14);
        Check(left.Right == host.Left - 14 && area.Contains(left), "Window does not open to the left with the required gap.");
        var rightHost = new Rectangle(0, 100, 550, 800);
        var right = DaxiMouseSettings.PlaceWindow(desired, minimum, rightHost, [area], 14);
        Check(right.Left == rightHost.Right + 14 && area.Contains(right), "Right-hand fallback overlaps the host.");
        var cramped = new Rectangle(0, 0, 900, 700);
        var external = new Rectangle(-1920, 0, 1920, 1080);
        var alternate = DaxiMouseSettings.PlaceWindow(desired, minimum, new Rectangle(250, 50, 550, 600), [cramped, external], 24);
        Check(external.Contains(alternate), "Available second monitor was not used.");
        var saved = new Rectangle(100, 120, 950, 680);
        Check(DaxiMouseSettings.PlaceWindow(desired, minimum, host, [area], 14, saved) == saved, "Valid saved bounds were not restored.");
        var unplugged = DaxiMouseSettings.PlaceWindow(desired, minimum, host, [area], 14, new Rectangle(-1900, 0, 1100, 750));
        Check(area.Contains(unplugged) && !unplugged.IntersectsWith(host), "Off-screen saved position was not recovered.");
        var tiny = new Rectangle(0, 0, 640, 460);
        Check(tiny.Contains(DaxiMouseSettings.PlaceWindow(desired, minimum, null, [tiny], 14)), "Small screen loses access to the window.");
        Pass("Window placement: left/right, monitor fallback, saved bounds, unplugged display and small working area.");
    }

    private static void Dialogs(DaxiMouseSettings form, DaxiMouse mouse, string profileId, string output, bool dark)
    {
        var bounds = form.Bounds;
        string token = Field<string>(form, "_token");
        ushort mask = mouse.DesiredMask;
        using (var advanced = Invoke<RForm>(form, "CreateAdvancedDialog"))
        {
            advanced.Show(form); Application.DoEvents();
            if (form.DeviceDpi == 168) ChangeDpi(advanced, 168);
            Check(form.Bounds == bounds && mouse.DesiredMask == mask, "Advanced resized the main form or touched hardware routing.");
            Check(Descendants(advanced).OfType<RCheckBox>().Single().Checked == mouse.StandardFallback, "Advanced shows the wrong fallback mode.");
            Check(Descendants(advanced).OfType<Label>().Any(l => l.Text == "Button redirection: " + mouse.RedirectionSummary), "Advanced fabricated connection confirmation.");
            Capture(advanced, Path.Combine(output, (dark ? "dark" : "light") + "-advanced.png"));
            advanced.Close();
        }
        mouse.SaveDocument(ProfileStore.LinkApp(mouse.Document, profileId, @"C:\Apps\removable.exe", false));
        using (var linked = Invoke<RForm>(form, "CreateLinkedAppsDialog"))
        {
            linked.Show(form); Application.DoEvents();
            if (form.DeviceDpi == 168) ChangeDpi(linked, 168);
            Check(form.Bounds == bounds && Field<string>(form, "_token") == token, "Linked apps changed the editor context or bounds.");
            Check(Descendants(linked).OfType<Label>().Any(l => l.Text == @"C:\Apps\editor.exe"), "Linked apps lost the full executable path.");
            var remove = Descendants(linked).OfType<RButton>().Single(b => b.AccessibleName == "Remove removable");
            remove.PerformClick(); Application.DoEvents();
            Check(!ProfileStore.GetByIdOrDefault(mouse.Document, profileId).LinkedApps.Contains(@"C:\Apps\removable.exe"), "Per-row Remove did not persist to the editing profile.");
            Check(mouse.ActiveProfile.Profile.Id == profileId, "Linked apps switched the active profile merely by editing links.");
            Capture(linked, Path.Combine(output, (dark ? "dark" : "light") + "-linked-apps.png"));
            linked.Close();
        }
        Check(form.Bounds == bounds && Field<string>(form, "_token") == token && Field<string>(form, "_editingId") == profileId, "Dialogs did not preserve editing context.");
        Pass("Advanced and Linked apps preserve bounds, hardware state and editing context; per-app removal persists.");
    }

    private static void Capture(Form form, string path)
    {
        using var image = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
        image.Save(path);
    }

    private static void ModalDialogs(string temp, bool simulate175)
    {
        using var mouse = new DaxiMouse(Path.Combine(temp, "modal.json"), Path.Combine(temp, "none"),
            new PointerSpeedController(() => 10, _ => throw new Exception("Dialog test changed pointer speed.")), testMode: true);
        var created = ProfileStore.CreateProfile(mouse.Document, "Modal test", null);
        mouse.SaveDocument(created.Document);
        foreach (bool topMost in new[] { false, true })
        {
            using var form = new DaxiMouseSettings(mouse) { TopMost = topMost };
            form.Show(); Application.DoEvents();
            if (simulate175) ChangeDpi(form, 168);
            Field<RComboBox>(form, "_profiles").SelectedIndex = 1;
            var bounds = form.Bounds;
            ExerciseModal(form, Field<RButton>(form, "_linkedApps"), "Linked apps");
            ExerciseModal(form, Field<RButton>(form, "_advanced"), "Advanced settings", advanced =>
                ExerciseModal(advanced, Descendants(advanced).OfType<RButton>().Single(b => b.Text == "Diagnostics..."), "Daxi diagnostics"));
            Check(form.Enabled && form.Bounds == bounds && form.TopMost == topMost, "Closing a modal did not restore the mouse window.");
            Check(mouse.ViewCount == 1 && !mouse.HasInputReceiver && !mouse.HasFallbackHook, "Modal dialogs changed runtime resources.");
            form.Close(); Application.DoEvents();
            Pass($"Actual modal dialogs stay above their owners and close through Done (always on top: {topMost}).");
        }
    }

    private static void ExerciseModal(Form owner, RButton open, string title, Action<Form>? inspect = null)
    {
        Exception? failure = null;
        bool observed = false;
        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Visible && f.Text == title);
            if (dialog == null) return;
            timer.Stop(); observed = true;
            try
            {
                bool nativeTopMost = (GetWindowLongPtrW(dialog.Handle, -20).ToInt64() & 8) != 0;
                Console.WriteLine($"Modal {title}: owner topmost={owner.TopMost}, child topmost={dialog.TopMost}, native child topmost={nativeTopMost}, above owner={IsAbove(dialog.Handle, owner.Handle)}");
                Check(dialog.Modal && !IsWindowEnabled(owner.Handle) && IsWindowEnabled(dialog.Handle), title + " is not an interactive modal.");
                Check(dialog.Owner == owner && GetWindow(dialog.Handle, 4) == owner.Handle, title + " has the wrong managed/native owner.");
                Check(IsAbove(dialog.Handle, owner.Handle), title + " is hidden behind its disabled owner.");
                Check(dialog.TopMost == owner.TopMost && nativeTopMost == owner.TopMost, title + " does not inherit its owner's always-on-top state.");
                inspect?.Invoke(dialog);
                Descendants(dialog).OfType<RButton>().Single(b => b.Text == "Done").PerformClick();
            }
            catch (Exception ex) { failure = ex; }
            finally { if (!dialog.IsDisposed && dialog.Visible) dialog.Close(); }
        };
        timer.Start();
        open.PerformClick();
        timer.Stop();
        if (failure != null) throw new Exception(title + " modal regression.", failure);
        Check(observed && IsWindowEnabled(owner.Handle), title + " did not open and return control to its owner.");
    }

    private static bool IsAbove(IntPtr window, IntPtr owner)
    {
        for (IntPtr previous = GetWindow(owner, 3); previous != IntPtr.Zero; previous = GetWindow(previous, 3))
            if (previous == window) return true;
        return false;
    }

    private static void PlacementWithHost(DaxiMouse mouse)
    {
        string previous = AppConfig.GetString("daxi_window_bounds") ?? "";
        var area = Screen.PrimaryScreen!.WorkingArea;
        using var host = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(area.Right - 390, area.Top + 60, 360, 530) };
        try
        {
            AppConfig.Set("daxi_window_bounds", ""); host.Show(); Application.DoEvents();
            Rectangle saved;
            using (var view = new DaxiMouseSettings(mouse, host))
            {
                view.Show(); Application.DoEvents();
                Check(view.Right <= host.Left - (int)Math.Round(14 * view.DeviceDpi / 96d) && area.Contains(view.Bounds), "Native settings placement overlaps G-Helper or leaves the working area.");
                view.Width -= 20; view.Height -= 20; view.Top += 10; Application.DoEvents();
                saved = view.Bounds; view.Close();
            }
            using (var reopened = new DaxiMouseSettings(mouse, host))
            {
                reopened.Show(); Application.DoEvents();
                Check(reopened.Bounds == saved, "Last chosen size/position were not restored on reopening.");
                reopened.Close();
            }
            Pass("Native adjacent-window placement and saved size/position survive close/reopen.");
        }
        finally { host.Close(); AppConfig.Set("daxi_window_bounds", previous); }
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
            using (var advanced = Invoke<RForm>(view, "CreateAdvancedDialog")) { references.Add(new WeakReference(advanced)); _ = advanced.Handle; }
            using (var linked = Invoke<RForm>(view, "CreateLinkedAppsDialog")) { references.Add(new WeakReference(linked)); _ = linked.Handle; }
            _ = view.Handle; view.Close();
        }
        return references;
    }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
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
        using var one = new Form { Text = "Profile resolver test A", TopMost = true, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(60, 70, 280, 150) };
        using var two = new Form { Text = "Profile resolver test B", TopMost = true, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(390, 70, 280, 150) };
        try
        {
            one.Show(); two.Show(); two.Activate(); Application.DoEvents();
            var point = one.PointToScreen(new Point(35, 40));
            // Resolve a fixed point so real mouse movement during an interactive
            // test run cannot move the target to another application.
            var ready = Stopwatch.StartNew();
            var resolved = CursorAppResolver.ResolveAtPoint(point);
            while (resolved.RootWindow != one.Handle && ready.ElapsedMilliseconds < 1000)
            {
                Application.DoEvents(); Thread.Sleep(10);
                resolved = CursorAppResolver.ResolveAtPoint(point);
            }
            Check(resolved.RootWindow == one.Handle && resolved.ExePath?.EndsWith("DaxiIntegrationTests.exe", StringComparison.OrdinalIgnoreCase) == true, "Resolver followed foreground instead of cursor.");
            Pass("Native point resolver follows a non-focused window and preserves the local resolver implementation.");
        }
        finally { one.Close(); two.Close(); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string? className, string? windowName);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    private static void MenuDisposeAndMtaPicker()
    {
        // 1. Clicking a CustomContextMenu item must run its handler and dispose later without ObjectDisposedException.
        using (var owner = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(40, 40, 300, 200) })
        {
            var anchor = new Button { Text = "Running apps..." };
            owner.Controls.Add(anchor);
            owner.Show(); Application.DoEvents();
            bool clicked = false;
            var menu = new CustomContextMenu();
            menu.Items.Add("notepad.exe").Click += (_, _) => clicked = true;
            DaxiMouseSettings.DisposeOnClose(menu);
            menu.Show(anchor, new Point(0, anchor.Height));
            menu.Items[0].PerformClick();
            Application.DoEvents();
            Check(clicked, "Menu item click handler did not run.");
            Check(menu.IsDisposed, "Menu was not disposed after closing.");

            // Closing without clicking must also dispose cleanly without crashing ModalMenuFilter.
            var menu2 = new CustomContextMenu();
            menu2.Items.Add("app.exe");
            DaxiMouseSettings.DisposeOnClose(menu2);
            menu2.Show(anchor, new Point(0, anchor.Height));
            Application.DoEvents();
            menu2.Close();
            Application.DoEvents();
            Check(menu2.IsDisposed, "Menu closed programmatically was not disposed.");
            owner.Close();
        }

        // 2. Match GHelper.Program.Main (MTA UI thread) and confirm PickFileAsync opens/closes OpenFileDialog without hanging.
        Exception? mtaFailure = null;
        var mta = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                using var owner = new Form { Text = "MTA Picker Owner", StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(40, 40, 300, 200) };
                owner.Show();
                Application.DoEvents();
                Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "MTA test thread was not MTA.");
                var pickTask = DaxiMouseSettings.PickFileAsync(owner, "Applications (*.exe)|*.exe");
                Check(!owner.Enabled, "Owner was not disabled while file picker is open.");
                var deadline = Stopwatch.StartNew();
                bool closed = false;
                uint selfPid = (uint)Environment.ProcessId;
                while (!pickTask.IsCompleted && deadline.ElapsedMilliseconds < 10000)
                {
                    Application.DoEvents();
                    if (!closed)
                    {
                        IntPtr dialogHwnd = FindWindowW("#32770", "Open");
                        if (dialogHwnd != IntPtr.Zero)
                        {
                            GetWindowThreadProcessId(dialogHwnd, out uint pid);
                            if (pid == selfPid)
                            {
                                PostMessageW(dialogHwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                                closed = true;
                            }
                        }
                    }
                    Thread.Sleep(25);
                }
                Check(closed && pickTask.IsCompleted, "OpenFileDialog did not open and close promptly from an MTA thread.");
                Check(pickTask.GetAwaiter().GetResult() == null, "Cancelled file picker did not return null.");
                Check(owner.Enabled, "Owner was not re-enabled after cancelling file picker.");
                owner.Close();
            }
            catch (Exception ex) { mtaFailure = ex; }
        });
        mta.SetApartmentState(ApartmentState.MTA);
        mta.Start();
        mta.Join();
        if (mtaFailure != null) throw new Exception("MTA file picker regression.", mtaFailure);

        Pass("CustomContextMenu deferred disposal and MTA-safe STA OpenFileDialog helper.");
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
