#nullable enable
using GHelper.Input;
using GHelper.Peripherals.Mouse.Models.Daxi;
using GHelper.UI;

namespace GHelper;

internal sealed class DaxiMouseSettings : RForm
{
    private sealed record ButtonItem(string Token, string Title)
    {
        public override string ToString() => Title;
    }
    private sealed record ProfileItem(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private static readonly ButtonItem[] Buttons =
    [
        new("Mouse:Middle", "Middle button"), new("Mouse:X1", "Back button"), new("Mouse:X2", "Forward button"),
        new("Hw:0020", "Wheel tilt left"), new("Hw:0040", "Wheel tilt right"),
        new("Hw:0400", "Extra / Show Desktop"), new("Hw:0100", "Side wheel up"), new("Hw:0200", "Side wheel down")
    ];

    private readonly DaxiMouse _mouse;
    private readonly Font _editorFont = new("Segoe UI", 9f);
    private readonly Label _connection = Caption("");
    private readonly Label _live = Caption("");
    private readonly Label _message = Caption("");
    private readonly Label _editingNote = Caption("");
    private readonly RButton _active = Button("Active");
    private readonly RButton _identify = Button("Identify Button on Mouse");
    private readonly RComboBox _profiles = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, DisplayMember = "Name", NativeHeight = true };
    private readonly RButton _rename = Button("Rename...");
    private readonly RButton _delete = Button("Delete");
    private readonly RButton _resetProfile = Button("Reset...");
    private readonly ListBox _apps = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly RButton _addApp = Button("Add .exe...");
    private readonly RButton _runningApp = Button("Running...");
    private readonly RButton _removeApp = Button("Remove");
    private readonly RCheckBox _customSpeed = new() { Text = "Custom Windows pointer speed", AutoSize = true };
    private readonly RTrackBar _speed = new() { Minimum = 1, Maximum = 20, Value = 10, TickStyle = TickStyle.None, AutoSize = false, Height = 30, Width = 235, AccessibleName = "Windows pointer speed for the editing profile" };
    private readonly Label _speedValue = Caption("Windows");
    private readonly RCheckBox _fallback = new() { Text = "Use Standard Mouse Mode (all mice)", AutoSize = true };
    private readonly ListBox _buttons = new() { Dock = DockStyle.Fill, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, BorderStyle = BorderStyle.None };
    private readonly Label _selected = Caption("");
    private readonly Label _summary = Caption("");
    private readonly RCheckBox _replace = new() { Text = "Replace original button action", AutoSize = true, Checked = true };
    private readonly Label _scopeNote = Caption("");
    private readonly RButton[] _tabs = new RButton[4];
    private readonly Panel[] _pages = new Panel[4];
    private readonly RTextBox _shortcut = new() { ReadOnly = true, Dock = DockStyle.Top, PlaceholderText = "Click here, then press a key or shortcut" };
    private readonly RComboBox _customAction = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, NativeHeight = true };
    private readonly RTextBox _target = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Top, Height = 76 };
    private readonly RButton _browse = Button("Browse...");
    private readonly RButton _test = Button("Test action");
    private readonly RButton _reset = Button("Reset button");
    private readonly RButton _stopVendor = Button("Stop Mouse Assistant");
    private readonly Dictionary<string, RButton> _presets = new(StringComparer.Ordinal);
    private ProfileDocument? _shownDocument;
    private string _editingId = ProfileStore.DefaultId;
    private string _token = "Mouse:Middle";
    private bool _loading, _recording, _detached;
    private string? _modifier;
    private int _tab;
    private UserProfile Editing => ProfileStore.GetByIdOrDefault(_mouse.Document, _editingId);
    private Slot? Binding => Editing.Bindings.FirstOrDefault(b => DaxiMouse.NormalizeToken(b.Trigger) == _token);

    internal DaxiMouseSettings(DaxiMouse mouse)
    {
        _mouse = mouse;
        Text = "Daxi MX Pro 1 · G-Helper";
        Icon = Properties.Resources.standard;
        Font = _editorFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1030, 940);
        MinimumSize = new Size(840, 610);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        BuildLayout();
        WireEvents();
        InitTheme();
        ApplyListTheme();
        RefreshDocument();
        Resize += (_, _) => ResizeCaptions();
        ResizeCaptions();
        _mouse.Changed += RuntimeChanged;
        _mouse.ButtonPressed += MouseButtonPressed;
        _mouse.AttachView();
        Activated += (_, _) => { InitTheme(); ApplyListTheme(); _mouse.CheckConflicts(); };
        DpiChanged += (_, _) => BeginInvoke(ApplyListTheme);
        Shown += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(Width, area.Width - 24), Math.Min(Height, area.Height - 24));
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        };
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 6, 3, 6), UseMnemonic = false };
    private static RButton Button(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(68, 30), Padding = new Padding(6, 3, 6, 3), Margin = new Padding(3), UseMnemonic = false };
    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, Margin = new Padding(0) };
        flow.Controls.AddRange(controls);
        return flow;
    }
    private static TableLayoutPanel Column()
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0), Padding = new Padding(0) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return panel;
    }
    private static void AddRow(TableLayoutPanel table, Control control)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(control, 0, row);
    }
    private static GroupBox Group(string title, Control content)
    {
        var box = new GroupBox { Text = title, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(10), Margin = new Padding(0, 5, 0, 5) };
        box.Controls.Add(content);
        return box;
    }

    private void BuildLayout()
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(14) };
        var body = Column();
        scroll.Controls.Add(body); Controls.Add(scroll);

        var refresh = Button("Refresh"); refresh.Click += (_, _) => { _mouse.CheckConflicts(); _mouse.RefreshDevices(); };
        AddRow(body, Flow(Caption("Daxi MX Pro 1"), _active, refresh, _connection));
        AddRow(body, _live);
        AddRow(body, _stopVendor);

        var profiles = Column();
        var create = Button("New..."); var copy = Button("Copy...");
        create.Click += (_, _) => CreateProfile(false); copy.Click += (_, _) => CreateProfile(true);
        AddRow(profiles, Flow(Caption("Editing profile"), _profiles, create, copy, _rename, _resetProfile, _delete));
        AddRow(profiles, _editingNote);
        var links = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Top, Height = 62, Margin = new Padding(0) };
        links.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); links.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        links.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        links.Controls.Add(_apps, 0, 0);
        var appButtons = Flow(_addApp, _runningApp, _removeApp);
        appButtons.WrapContents = false;
        links.Controls.Add(appButtons, 1, 0);
        AddRow(profiles, links);
        AddRow(profiles, Flow(_customSpeed, _speed, _speedValue));
        AddRow(profiles, Caption("Windows speed applies to all pointing devices. This is separate from hardware DPI."));
        AddRow(body, Group("Profiles and applications", profiles));

        var studio = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Height = 355, Dock = DockStyle.Top, Margin = new Padding(0, 8, 0, 4) };
        studio.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29)); studio.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 71));
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, 12, 0) };
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize)); left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _identify.Dock = DockStyle.Top;
        _identify.AutoSize = false;
        _identify.Height = 48;
        left.Controls.Add(_identify, 0, 0); left.Controls.Add(_buttons, 0, 1);
        studio.Controls.Add(left, 0, 0);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = new Padding(0) };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) right.RowStyles.Add(new RowStyle(i == 4 ? SizeType.Percent : SizeType.AutoSize, i == 4 ? 100 : 0));
        right.Controls.Add(_selected, 0, 0); right.Controls.Add(_summary, 0, 1);
        right.Controls.Add(Flow(_replace), 0, 2);
        var tabs = Flow();
        string[] names = ["Shortcuts", "Mouse & Scroll", "Media & OS", "App / URL / Text"];
        var pages = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            _tabs[i] = Button(names[i]); _tabs[i].Click += (_, _) => ShowTab(index);
            tabs.Controls.Add(_tabs[i]);
            _pages[i] = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Visible = i == 0 };
            pages.Controls.Add(_pages[i]);
        }
        right.Controls.Add(tabs, 0, 3); right.Controls.Add(pages, 0, 4);
        right.Controls.Add(Flow(_test, _reset, _scopeNote), 0, 5);
        studio.Controls.Add(right, 1, 0);
        AddRow(body, studio);

        var shortcuts = Column();
        AddRow(shortcuts, _shortcut);
        var clear = Button("Clear");
        clear.Click += (_, _) => { _recording = false; _modifier = null; _shortcut.Clear(); _identify.Focus(); };
        AddRow(shortcuts, Flow(clear, Caption("Shortcuts and presets save immediately.")));
        AddRow(shortcuts, PresetGrid(["Copy", "Paste", "Cut", "Undo", "Redo", "Select all", "Home", "End", "Insert", "Page Up", "Page Down", "Win", "Menu", "PrintScreen", "Disable button"], 3));
        _pages[0].Controls.Add(shortcuts);
        _pages[1].Controls.Add(PresetGrid(["Left click", "Double click", "Right click", "Middle click", "Back click", "Forward click", "Scroll up", "Scroll down", "Scroll left", "Scroll right"], 3));
        _pages[2].Controls.Add(PresetGrid(["Play / Pause", "Volume up", "Volume down", "Mute", "Next track", "Previous track", "Task View", "Next desktop", "Previous desktop", "Show desktop", "Screenshot", "Close window"], 3));

        var custom = Column();
        _customAction.Items.AddRange(["Launch file or app", "Open URL", "Type text"]); _customAction.SelectedIndex = 0;
        AddRow(custom, Flow(_customAction, _browse)); AddRow(custom, _target);
        var apply = Button("Apply"); apply.Click += (_, _) => Commit((string)_customAction.SelectedItem!, _target.Text);
        AddRow(custom, Flow(apply));
        _pages[3].Controls.Add(custom);
        AddRow(body, _fallback);
        AddRow(body, Caption("Direct mode is limited to Daxi. Standard Mouse Mode intercepts middle / side buttons on all mice; keyboard keys remain native."));
        _message.MaximumSize = new Size(980, 0);
        AddRow(body, _message);
        ShowTab(0);
    }

    private Control PresetGrid(string[] actions, int columns)
    {
        var grid = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = columns, RowCount = (actions.Length + columns - 1) / columns, Margin = new Padding(0) };
        for (int i = 0; i < columns; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        for (int i = 0; i < actions.Length; i++)
        {
            string action = actions[i];
            var button = Button(action); button.Dock = DockStyle.Fill;
            button.Click += (_, _) =>
            {
                var target = action switch { "Page Up" => "PageUp", "Page Down" => "PageDown", "Menu" => "MenuKey", _ => action };
                bool shortcut = !Profile.Actions.Contains(action);
                Commit(shortcut ? "Keyboard shortcut" : action, shortcut ? target : "");
            };
            _presets[action] = button;
            grid.Controls.Add(button, i % columns, i / columns);
        }
        return grid;
    }

    private void WireEvents()
    {
        _active.Click += (_, _) => _mouse.SetActive(!_mouse.Active);
        _identify.Click += (_, _) => _mouse.SetIdentifying(!_mouse.Identifying);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && _mouse.Identifying) { _mouse.SetIdentifying(false); e.Handled = true; } };
        _profiles.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _profiles.SelectedItem is not ProfileItem item) return;
            _editingId = item.Id; RefreshDocument();
        };
        _buttons.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _buttons.SelectedItem is not ButtonItem item) return;
            _token = item.Token; RefreshBinding();
        };
        _buttons.DrawItem += DrawButton;
        _replace.CheckedChanged += (_, _) => { if (!_loading && Binding is { } binding) Commit(binding.Action, binding.Target); };
        _customSpeed.CheckedChanged += (_, _) => SaveSpeed();
        _speed.ValueChanged += (_, _) => SaveSpeed();
        _fallback.CheckedChanged += (_, _) => { if (!_loading) _mouse.SetStandardFallback(_fallback.Checked); };
        _rename.Click += (_, _) => Guard(() =>
        {
            string? name = AskName("Rename profile", Editing.Name);
            if (name != null) _mouse.SaveDocument(ProfileStore.RenameProfile(_mouse.Document, Editing.Id, name));
        });
        _delete.Click += (_, _) => Guard(() =>
        {
            if (MessageBox.Show(this, $"Delete '{Editing.Name}' and its app links?", "Delete profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                _mouse.SaveDocument(ProfileStore.DeleteProfile(_mouse.Document, Editing.Id));
        });
        _resetProfile.Click += (_, _) => Guard(() =>
        {
            if (MessageBox.Show(this, $"Reset all assignments and pointer speed in '{Editing.Name}'? App links are kept.", "Reset profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var doc = ProfileStore.UpdateBindings(_mouse.Document, Editing.Id, []);
            _mouse.SaveDocument(ProfileStore.UpdatePointerSpeed(doc, Editing.Id, null));
        });
        _addApp.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "Applications (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) LinkApp(dialog.FileName);
        };
        _runningApp.Click += (_, _) =>
        {
            var menu = new CustomContextMenu();
            foreach (string path in CursorAppResolver.GetRunningWindowedExecutables())
            {
                var entry = menu.Items.Add(Path.GetFileName(path) + " · " + path);
                entry.Click += (_, _) => LinkApp(path);
            }
            if (menu.Items.Count == 0) menu.Items.Add("No windowed applications found").Enabled = false;
            menu.Closed += (_, _) => menu.Dispose();
            menu.Show(_runningApp, new Point(0, _runningApp.Height));
        };
        _removeApp.Click += (_, _) => Guard(() =>
        {
            if (_apps.SelectedItem is string path) _mouse.SaveDocument(ProfileStore.UnlinkApp(_mouse.Document, Editing.Id, path));
        });
        _test.Click += async (_, _) =>
        {
            if (Binding is not { } binding) return;
            _test.Enabled = false; SetMessage("Move the cursor to the target window. Testing in 2 seconds...");
            await Task.Delay(2000);
            if (IsDisposed) return;
            try { await Task.Run(() => Actions.Run(binding)); SetMessage("Action sent."); }
            catch (Exception ex) { SetMessage(ex.Message); }
            if (!IsDisposed) _test.Enabled = true;
        };
        _reset.Click += (_, _) => Guard(() =>
        {
            _mouse.SaveDocument(ProfileStore.UpdateBindings(_mouse.Document, Editing.Id, Editing.Bindings.Where(b => DaxiMouse.NormalizeToken(b.Trigger) != _token).ToList()));
        });
        _browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { CheckFileExists = true, Filter = "Files|*.*" };
            if (dialog.ShowDialog(this) == DialogResult.OK) _target.Text = dialog.FileName;
        };
        _customAction.SelectedIndexChanged += (_, _) => _browse.Visible = _customAction.SelectedIndex == 0;
        _shortcut.Enter += (_, _) => { _recording = true; _modifier = null; };
        _shortcut.Leave += (_, _) => { _recording = false; _modifier = null; };
        _shortcut.PreviewKeyDown += (_, e) => e.IsInputKey = true;
        _shortcut.KeyDown += ShortcutKeyDown;
        _shortcut.KeyUp += (_, e) =>
        {
            if (_recording && _modifier != null && ShortcutParser.TryNormalizeModifierKey(e.KeyCode, out string released) && released == _modifier)
            {
                e.SuppressKeyPress = true; _recording = false; _modifier = null;
                Commit("Keyboard shortcut", released);
            }
        };
        _stopVendor.Click += (_, _) => Guard(() =>
        {
            if (!DaxiHardware.StopVendorSoftware()) throw new InvalidOperationException("Mouse Assistant could not be stopped.");
            _mouse.CheckConflicts(); _mouse.RefreshDevices();
        });
    }

    private void ShortcutKeyDown(object? sender, KeyEventArgs e)
    {
        _recording = true; e.Handled = true; e.SuppressKeyPress = true;
        if (ShortcutParser.TryNormalizeModifierKey(e.KeyCode, out string modifier)) { _modifier ??= modifier; return; }
        _modifier = null;
        if (ShortcutParser.TryRecordKeyEvent(e, InputHook.IsWinKeyDown(), out string recorded))
        {
            _recording = false;
            Commit("Keyboard shortcut", recorded);
        }
    }

    private void RefreshDocument()
    {
        _loading = true;
        var editing = Editing; _editingId = editing.Id;
        _profiles.Items.Clear();
        foreach (var profile in _mouse.Document.Profiles) _profiles.Items.Add(new ProfileItem(profile.Id, profile.IsDefault ? "Default (Fallback)" : profile.Name));
        _profiles.SelectedIndex = _mouse.Document.Profiles.FindIndex(p => p.Id == _editingId);
        _apps.Items.Clear();
        if (editing.IsDefault) _apps.Items.Add("Fallback for Desktop, Taskbar and unlinked applications");
        else foreach (var app in editing.LinkedApps) _apps.Items.Add(app);
        _apps.Enabled = !editing.IsDefault;
        _customSpeed.Checked = editing.PointerSpeed.HasValue; _speed.Value = editing.PointerSpeed ?? 10;
        _buttons.Items.Clear();
        foreach (var item in Buttons.Concat(editing.Bindings.Where(b => Buttons.All(c => c.Token != DaxiMouse.NormalizeToken(b.Trigger)))
            .Select(b => new ButtonItem(b.Trigger, b.Label)))) _buttons.Items.Add(item);
        _buttons.SelectedIndex = _buttons.Items.Cast<ButtonItem>().ToList().FindIndex(b => b.Token == _token);
        _shownDocument = _mouse.Document;
        _loading = false;
        RefreshBinding(); UpdateState();
    }

    private void RefreshBinding()
    {
        _loading = true;
        var binding = Binding;
        _selected.Text = Buttons.FirstOrDefault(b => b.Token == _token)?.Title ?? _token;
        string summary = binding == null ? "Factory default · choose an action below" : binding.Action + (Profile.NeedsTarget(binding.Action) ? " · " + binding.Target.ReplaceLineEndings(" ") : "");
        _summary.Text = summary.Length <= 120 ? summary : summary[..117] + "...";
        _summary.MaximumSize = new Size(Math.Max(300, ClientSize.Width * 2 / 3 - 50), 0);
        _replace.Checked = binding?.Replace ?? Profile.DefaultReplaceFor(_token);
        _shortcut.Text = binding?.Action == "Keyboard shortcut" ? binding.Target : "";
        if (binding != null && binding.Action is "Launch file or app" or "Open URL" or "Type text")
        {
            _customAction.SelectedItem = binding.Action; _target.Text = binding.Target;
        }
        else _target.Clear();
        foreach (var pair in _presets) pair.Value.Activated = binding?.Action == pair.Key || binding?.Action == "Keyboard shortcut" && pair.Key == binding.Target;
        if (binding != null) ShowTab(binding.Action switch
        {
            "Launch file or app" or "Open URL" or "Type text" => 3,
            var a when a.Contains("click", StringComparison.OrdinalIgnoreCase) || a.StartsWith("Scroll", StringComparison.Ordinal) => 1,
            "Keyboard shortcut" or "Copy" or "Paste" or "Cut" or "Undo" or "Redo" or "Select all" or "Disable button" => 0,
            _ => 2
        });
        _loading = false; UpdateState();
        _buttons.Invalidate();
    }

    private void UpdateState()
    {
        _loading = true;
        _connection.Text = _mouse.ConnectionStatus; _live.Text = _mouse.ProfileStatus;
        _active.Text = _mouse.Active ? "Active" : "Paused"; _active.Activated = _mouse.Active;
        _identify.Text = _mouse.Identifying ? "Press a mouse button...\n(Esc to cancel)" : "Identify Button\non Mouse";
        _identify.Enabled = (_mouse.Connected || _mouse.StandardFallback) && !_mouse.StandaloneRunning && !_mouse.VendorRunning;
        _editingNote.Text = Editing.Id == _mouse.ActiveProfile.Profile.Id && _mouse.Running ? "This profile is currently active on the mouse." : "Editing only. The mouse follows the application under the cursor.";
        _rename.Enabled = _delete.Enabled = !Editing.IsDefault && !_mouse.ReadOnly;
        _resetProfile.Enabled = !_mouse.ReadOnly;
        _addApp.Enabled = _runningApp.Enabled = _removeApp.Enabled = !Editing.IsDefault && !_mouse.ReadOnly;
        _customSpeed.Enabled = !_mouse.ReadOnly; _speed.Enabled = _customSpeed.Checked && !_mouse.ReadOnly;
        _speedValue.Text = _customSpeed.Checked ? _speed.Value + " / 20" : "Windows";
        _fallback.Checked = _mouse.StandardFallback;
        _stopVendor.Visible = _mouse.VendorRunning;
        _replace.Enabled = !_mouse.ReadOnly;
        _test.Enabled = Binding != null && !_mouse.Identifying;
        _reset.Enabled = Binding != null && !_mouse.ReadOnly;
        _scopeNote.Text = _token.StartsWith("Key:", StringComparison.Ordinal) ? "Daxi key input only; keyboard suppression is disabled."
            : !_mouse.Connected && _mouse.StandardFallback ? "Fallback applies to all mice." : "Direct hardware replacement";
        if (_mouse.Error != null) SetMessage(_mouse.Error);
        _loading = false;
    }

    private void RuntimeChanged()
    {
        if (IsDisposed) return;
        if (!ReferenceEquals(_shownDocument, _mouse.Document)) RefreshDocument(); else UpdateState();
    }
    private void MouseButtonPressed(string token)
    {
        if (IsDisposed) return;
        int index = _buttons.Items.Cast<ButtonItem>().ToList().FindIndex(b => b.Token == token);
        if (index < 0) index = _buttons.Items.Add(new ButtonItem(token, token));
        _buttons.SelectedIndex = index;
    }
    private void ShowTab(int tab)
    {
        _tab = tab;
        for (int i = 0; i < 4; i++) { _pages[i].Visible = i == tab; _tabs[i].Activated = i == tab; }
        _pages[tab].BringToFront();
    }
    private void Commit(string action, string target) => Guard(() =>
    {
        string label = Buttons.FirstOrDefault(b => b.Token == _token)?.Title ?? _token;
        var binding = new Slot(label, Trigger: _token, Action: action, Target: target, Replace: _replace.Checked);
        var bindings = Editing.Bindings.Where(b => DaxiMouse.NormalizeToken(b.Trigger) != _token).ToList();
        _mouse.SaveDocument(ProfileStore.UpdateBindings(_mouse.Document, Editing.Id, Bindings.Upsert(bindings, binding)));
        SetMessage($"Saved for '{Editing.Name}': {label} → {action}");
    });
    private void SaveSpeed()
    {
        if (_loading) return;
        Guard(() => _mouse.SaveDocument(ProfileStore.UpdatePointerSpeed(_mouse.Document, Editing.Id, _customSpeed.Checked ? _speed.Value : null)));
    }
    private void CreateProfile(bool copy) => Guard(() =>
    {
        string suggested = copy ? ProfileStore.SuggestCopyName(_mouse.Document, Editing.Name) : "New profile";
        string? name = AskName(copy ? "Copy profile" : "New empty profile", suggested);
        if (name == null) return;
        var result = ProfileStore.CreateProfile(_mouse.Document, name, copy ? Editing.Id : null);
        _editingId = result.Created.Id; _mouse.SaveDocument(result.Document);
    });
    private void LinkApp(string path) => Guard(() =>
    {
        var conflict = ProfileStore.CheckAppConflict(_mouse.Document, Editing.Id, path);
        bool replace = conflict != null && MessageBox.Show(this, $"This app belongs to '{conflict.ExistingProfileName}'. Move it to '{Editing.Name}'?", "Move application link", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        if (conflict != null && !replace) return;
        _mouse.SaveDocument(ProfileStore.LinkApp(_mouse.Document, Editing.Id, path, replace));
    });
    private string? AskName(string title, string initial)
    {
        using var dialog = new RForm { Text = title, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(380, 110), AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, Padding = new Padding(12) };
        var name = new RTextBox { Text = initial, Dock = DockStyle.Top };
        var ok = Button("OK"); ok.DialogResult = DialogResult.OK;
        var cancel = Button("Cancel"); cancel.DialogResult = DialogResult.Cancel;
        var content = Column(); AddRow(content, name); AddRow(content, Flow(ok, cancel));
        dialog.Controls.Add(content); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        dialog.InitTheme(); name.SelectAll();
        return dialog.ShowDialog(this) == DialogResult.OK ? name.Text : null;
    }
    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { SetMessage(ex.Message); }
    }
    private void SetMessage(string text) { if (!IsDisposed) _message.Text = text; }
    private void ApplyListTheme()
    {
        foreach (var combo in new[] { _profiles, _customAction }) combo.ItemHeight = combo.Font.Height + 8;
        foreach (var list in new[] { _buttons, _apps }) { list.BackColor = buttonMain; list.ForeColor = foreMain; }
        _buttons.ItemHeight = (int)Math.Round(48 * DeviceDpi / 96d);
        _buttons.Invalidate();
    }
    private void ResizeCaptions()
    {
        int width = Math.Max(200, ClientSize.Width - 60);
        void Adjust(Control parent)
        {
            foreach (Control control in parent.Controls)
            {
                if (control is Label label) label.MaximumSize = new Size(width, 0);
                Adjust(control);
            }
        }
        Adjust(this);
        _summary.MaximumSize = new Size(Math.Max(200, width * 2 / 3 - 30), 0);
        _scopeNote.MaximumSize = new Size(Math.Max(200, width * 2 / 3 - 30), 0);
    }
    private void DrawButton(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _buttons.Items[e.Index] is not ButtonItem item) return;
        using var background = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? borderMain : buttonMain);
        e.Graphics.FillRectangle(background, e.Bounds);
        var binding = Editing.Bindings.FirstOrDefault(b => DaxiMouse.NormalizeToken(b.Trigger) == item.Token);
        int pad = Math.Max(4, (int)(6 * DeviceDpi / 96d));
        var title = new Rectangle(e.Bounds.X + pad, e.Bounds.Y + pad / 2, e.Bounds.Width - pad * 2, e.Bounds.Height / 2);
        var summary = new Rectangle(title.X, e.Bounds.Y + e.Bounds.Height / 2, title.Width, e.Bounds.Height / 2 - 2);
        TextRenderer.DrawText(e.Graphics, item.Title, Font, title, foreMain, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(e.Graphics, binding?.Action ?? "Factory default", Font, summary, foreMain, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        e.DrawFocusRectangle();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_detached)
        {
            _detached = true;
            _mouse.Changed -= RuntimeChanged; _mouse.ButtonPressed -= MouseButtonPressed;
            _mouse.DetachView();
        }
        base.Dispose(disposing);
        if (disposing) _editorFont.Dispose();
    }
}
