#nullable enable
using GHelper.Input;
using GHelper.Peripherals.Mouse.Models.Daxi;
using GHelper.UI;

namespace GHelper;

internal sealed partial class DaxiMouseSettings : RForm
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
        new("Hw:0100", "Side wheel up"), new("Hw:0200", "Side wheel down"), new("Hw:0400", "Extra / Show Desktop")
    ];

    private readonly DaxiMouse _mouse;
    private readonly Form? _host;
    private readonly ToolTip _tips = new();
    private readonly RButton _more = Button("More ⋯");
    private readonly RButton _newProfile = Button("+ New");
    private readonly RButton _linkedApps = Button("Linked apps...");
    private readonly RButton _advanced = Button("Advanced...");
    private readonly Label _buttonHeader = Caption("Button");
    private readonly Label _actionHeader = Caption("Assigned action");
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16) };
    private readonly TableLayoutPanel _body = new() { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 6, Margin = new Padding(0) };
    private readonly Font _editorFont = new("Segoe UI", 9f);
    private Font _headingFont = new("Segoe UI", 9f, FontStyle.Bold);
    private readonly Label _connection = Caption("");
    private readonly Label _live = Caption("");
    private readonly Label _message = Caption("");
    private readonly RButton _active = Button("Active");
    private readonly RButton _identify = Button("Identify Button on Mouse");
    private readonly RComboBox _profiles = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, DisplayMember = "Name", NativeHeight = true };
    private readonly RCheckBox _customSpeed = new() { Text = "Custom Windows pointer speed", AutoSize = true };
    private readonly RTrackBar _speed = new() { Minimum = 1, Maximum = 20, Value = 10, TickStyle = TickStyle.None, AutoSize = false, Height = 30, Width = 235, AccessibleName = "Windows pointer speed for the editing profile" };
    private readonly Label _speedValue = Caption("Windows");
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
    private readonly RButton _apply = Button("Apply");
    private readonly RButton _test = Button("Test action");
    private readonly RButton _reset = Button("Reset button");
    private readonly RButton _stopVendor = Button("Stop Mouse Assistant");
    private readonly Dictionary<string, RButton> _presets = new(StringComparer.Ordinal);
    private ProfileDocument? _shownDocument;
    private string _editingId = ProfileStore.DefaultId;
    private string _token = "Mouse:Middle";
    private bool _loading, _recording, _detached, _testing, _runtimeWarning;
    private string? _modifier;
    private int _tab;
    private int _hoverIndex = -1;
    private UserProfile Editing => ProfileStore.GetByIdOrDefault(_mouse.Document, _editingId);
    private Slot? Binding => Editing.Bindings.FirstOrDefault(b => DaxiMouse.NormalizeToken(b.Trigger) == _token);

    internal DaxiMouseSettings(DaxiMouse mouse, Form? host = null)
    {
        _mouse = mouse;
        _host = host;
        Text = "Daxi MX Pro 1 · G-Helper";
        Icon = Properties.Resources.standard;
        Font = _editorFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1100, 710);
        MinimumSize = new Size(800, 580);
        StartPosition = FormStartPosition.Manual;
        if (_host is { Visible: true, IsDisposed: false }) Location = _host.Location;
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
        DpiChanged += (_, _) => BeginInvoke(() => { ApplyListTheme(); ConfigureTarget(); ResizeCaptions(); });
        Load += (_, _) => RestoreWindowBounds();
        FormClosing += (_, e) => { if (!e.Cancel) SaveWindowBounds(); };
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 6, 3, 6), UseMnemonic = false };
    private static RButton Button(string text) => new() { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(68, 30), Padding = new Padding(6, 3, 6, 3), Margin = new Padding(3), UseMnemonic = false };
    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, WrapContents = false, Margin = new Padding(0) };
        flow.Controls.AddRange(controls);
        return flow;
    }
    private static TableLayoutPanel Column()
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0), Padding = new Padding(0) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return panel;
    }
    private static void AddRow(TableLayoutPanel table, Control control)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(control, 0, row);
    }
    private static Panel Divider() => new() { Dock = DockStyle.Top, Height = 1, BackColor = borderMain, Margin = new Padding(0, 8, 0, 8), Tag = "divider" };

    private void BuildLayout()
    {
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++)
            _body.RowStyles.Add(new RowStyle(i == 2 ? SizeType.Percent : SizeType.AutoSize, i == 2 ? 100 : 0));
        _scroll.Controls.Add(_body); Controls.Add(_scroll);

        var header = Column();
        var refresh = Button("Refresh");
        refresh.Click += (_, _) => { _mouse.CheckConflicts(); _mouse.RefreshDevices(); };
        AddRow(header, Flow(Caption("Daxi MX Pro 1"), _active, _connection, refresh));
        AddRow(header, _live);
        AddRow(header, _stopVendor);
        _newProfile.Click += (_, _) => CreateProfile(false);
        AddRow(header, Flow(Caption("Editing profile"), _profiles, _newProfile, _more, _linkedApps));
        _tips.SetToolTip(_profiles, "Choose a profile to edit. The active profile follows the application under the cursor.");
        AddRow(header, Flow(_customSpeed, _speed, _speedValue, Caption("Applies to all pointing devices")));
        _tips.SetToolTip(_customSpeed, "Windows pointer speed, separate from hardware DPI. The original speed is restored when paused or exiting.");
        _body.Controls.Add(header, 0, 0);
        _body.Controls.Add(Divider(), 0, 1);

        var studio = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0) };
        studio.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        studio.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66));
        studio.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 0, 16, 0) };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _identify.Dock = DockStyle.Top;
        _identify.Text = "Identify Button on Mouse";
        var headings = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = new Padding(0) };
        headings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        headings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        headings.Controls.Add(_buttonHeader, 0, 0); headings.Controls.Add(_actionHeader, 1, 0);
        left.Controls.Add(_identify, 0, 0); left.Controls.Add(headings, 0, 1); left.Controls.Add(_buttons, 0, 2);
        studio.Controls.Add(left, 0, 0);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = new Padding(0) };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++) right.RowStyles.Add(new RowStyle(i == 4 ? SizeType.Percent : SizeType.AutoSize, i == 4 ? 100 : 0));
        right.Controls.Add(_selected, 0, 0); right.Controls.Add(_summary, 0, 1);
        _selected.Font = _headingFont;
        right.Controls.Add(Flow(_replace), 0, 2);
        var tabs = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 4, Margin = new Padding(0, 6, 0, 8) };
        string[] names = ["Shortcuts", "Mouse && Scroll", "Media && OS", "App / URL / Text"];
        var pages = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            _tabs[i] = Button(names[i].Replace("&&", "&"));
            _tabs[i].Dock = DockStyle.Fill; _tabs[i].MinimumSize = new Size(0, 34);
            _tabs[i].Click += (_, _) => ShowTab(index); tabs.Controls.Add(_tabs[i], i, 0);
            _pages[i] = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Visible = i == 0, Margin = new Padding(0) };
            pages.Controls.Add(_pages[i]);
        }
        right.Controls.Add(tabs, 0, 3); right.Controls.Add(pages, 0, 4);
        studio.Controls.Add(right, 1, 0); _body.Controls.Add(studio, 0, 2);
        _body.Controls.Add(Divider(), 0, 3);
        _body.Controls.Add(Flow(_test, _reset, _advanced, _scopeNote), 0, 4);
        _message.Visible = false; _body.Controls.Add(_message, 0, 5);

        var shortcuts = Column();
        var record = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = new Padding(0, 0, 0, 6) };
        record.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); record.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var clear = Button("Clear");
        clear.Click += (_, _) => { _recording = false; _modifier = null; _shortcut.Clear(); _identify.Focus(); };
        _shortcut.Dock = DockStyle.Fill; _shortcut.Margin = new Padding(3, 6, 6, 3);
        record.Controls.Add(_shortcut, 0, 0); record.Controls.Add(clear, 1, 0);
        AddRow(shortcuts, record);
        AddRow(shortcuts, PresetGrid(["Copy", "Paste", "Cut", "Undo", "Redo", "Select all", "Home", "End", "Insert", "Page Up", "Page Down", "PrintScreen", "Win", "Menu", "Disable button"], 3));
        _pages[0].Controls.Add(shortcuts);
        _pages[1].Controls.Add(PresetGrid(["Left click", "Double click", "Right click", "Middle click", "Back click", "Forward click", "Scroll up", "Scroll down", "Scroll left", "Scroll right"], 3));
        _pages[2].Controls.Add(PresetGrid(["Play / Pause", "Volume up", "Volume down", "Mute", "Next track", "Previous track", "Task View", "Next desktop", "Previous desktop", "Show desktop", "Screenshot", "Close window"], 3));
        var custom = Column();
        _customAction.Items.AddRange(["Launch file or app", "Open URL", "Type text"]); _customAction.SelectedIndex = 0;
        AddRow(custom, Flow(_customAction, _browse)); AddRow(custom, _target);
        _apply.Click += (_, _) => Commit((string)_customAction.SelectedItem!, _target.Text);
        AddRow(custom, Flow(_apply)); _pages[3].Controls.Add(custom);
        ConfigureTarget(); ShowTab(0);
    }

    private Control PresetGrid(string[] actions, int columns)
    {
        var grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = columns, RowCount = (actions.Length + columns - 1) / columns, Margin = new Padding(0) };
        for (int i = 0; i < columns; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        for (int i = 0; i < actions.Length; i++)
        {
            string action = actions[i];
            var button = Button(action); button.Dock = DockStyle.Fill;
            button.Click += (_, _) =>
            {
                var target = PresetTarget(action);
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
        _more.Click += (_, _) => ShowProfileMenu();
        _linkedApps.Click += (_, _) => { using var dialog = CreateLinkedAppsDialog(); dialog.ShowDialog(this); };
        _advanced.Click += (_, _) => { using var dialog = CreateAdvancedDialog(); dialog.ShowDialog(this); };
        _buttons.MouseMove += (_, e) =>
        {
            int index = _buttons.IndexFromPoint(e.Location);
            if (index == _hoverIndex) return;
            _hoverIndex = index;
            var item = index >= 0 ? (ButtonItem)_buttons.Items[index] : null;
            var binding = item == null ? null : Editing.Bindings.FirstOrDefault(b => DaxiMouse.NormalizeToken(b.Trigger) == item.Token);
            _tips.SetToolTip(_buttons, item == null ? "" : item.Title + " - " + DescribeBinding(binding));
        };
        _test.Click += async (_, _) =>
        {
            if (Binding is not { } binding) return;
            _testing = true; _test.Enabled = false; SetMessage("Move the cursor to the target window. Testing in 2 seconds...");
            await Task.Delay(2000);
            if (IsDisposed) return;
            try { await Task.Run(() => Actions.Run(binding)); SetMessage("Action sent."); }
            catch (Exception ex) { SetMessage(ex.Message); }
            _testing = false; if (!IsDisposed) UpdateState();
        };
        _reset.Click += (_, _) => Guard(() =>
        {
            _mouse.SaveDocument(ProfileStore.UpdateBindings(_mouse.Document, Editing.Id, Editing.Bindings.Where(b => DaxiMouse.NormalizeToken(b.Trigger) != _token).ToList()));
        });
        _browse.Click += async (_, _) =>
        {
            if (!_browse.Enabled) return;
            _browse.Enabled = false;
            try
            {
                string? file = await PickFileAsync(this, "Files|*.*");
                if (!IsDisposed && file != null) _target.Text = file;
            }
            catch (Exception ex) { SetMessage(ex.Message); }
            finally { if (!IsDisposed) _browse.Enabled = true; }
        };
        _customAction.SelectedIndexChanged += (_, _) => ConfigureTarget();
        _target.TextChanged += (_, _) => UpdateApplyState();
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
        _tips.SetToolTip(_summary, DescribeBinding(binding));
        _summary.Text = summary.Length <= 120 ? summary : summary[..117] + "...";
        _summary.MaximumSize = new Size(Math.Max(300, ClientSize.Width * 2 / 3 - 50), 0);
        _replace.Checked = binding?.Replace ?? Profile.DefaultReplaceFor(_token);
        _shortcut.Text = binding?.Action == "Keyboard shortcut" ? binding.Target : "";
        if (binding != null && binding.Action is "Launch file or app" or "Open URL" or "Type text")
        {
            _customAction.SelectedItem = binding.Action; _target.Text = binding.Target;
        }
        else _target.Clear();
        foreach (var pair in _presets) pair.Value.Activated = binding?.Action == pair.Key
            || binding?.Action == "Keyboard shortcut" && !Profile.Actions.Contains(pair.Key)
            && Profile.NormalizeTarget("Keyboard shortcut", PresetTarget(pair.Key)) == binding.Target;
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
        _connection.Text = _mouse.Connected ? _mouse.ConnectionSummary : "Disconnected";
        _connection.ForeColor = _mouse.Running ? colorEco : darkTheme ? Color.Silver : Color.DimGray;
        _live.Text = _mouse.ProfileStatus;
        _active.Text = _mouse.Active ? "Active" : "Paused"; _active.Activated = _mouse.Active;
        _identify.Text = _mouse.Identifying ? "Press a button (Esc to cancel)" : "Identify Button on Mouse";
        _identify.Activated = _mouse.Identifying;
        _identify.Enabled = (_mouse.Connected || _mouse.StandardFallback) && !_mouse.StandaloneRunning && !_mouse.VendorRunning;
        _more.Enabled = _newProfile.Enabled = !_mouse.ReadOnly;
        _linkedApps.Enabled = !Editing.IsDefault && !_mouse.ReadOnly;
        _tips.SetToolTip(_linkedApps, Editing.IsDefault ? "Default is the fallback for Desktop, Taskbar and unlinked applications." : "Manage applications linked to " + Editing.Name);
        _tips.SetToolTip(_linkedApps.Parent!, Editing.IsDefault ? "Default is the fallback for Desktop, Taskbar and unlinked applications." : "");
        _tips.SetToolTip(_profiles, Editing.Id == _mouse.ActiveProfile.Profile.Id && _mouse.Running
            ? "This profile is currently active on the mouse."
            : "Editing only. The mouse follows the application under the cursor.");
        _tips.SetToolTip(_connection, _mouse.ConnectionStatus);
        _customSpeed.Enabled = !_mouse.ReadOnly; _speed.Enabled = _customSpeed.Checked && !_mouse.ReadOnly;
        _speedValue.Text = _customSpeed.Checked ? _speed.Value + " / 20" : "Windows";
        _stopVendor.Visible = _mouse.VendorRunning;
        _replace.Enabled = !_mouse.ReadOnly;
        _test.Enabled = Binding is { Enabled: true, Action: not "None" } && _mouse.Running && !_mouse.Identifying && !_testing;
        _reset.Enabled = Binding != null && !_mouse.ReadOnly;
        _scopeNote.Text = _mouse.InputModeSummary;
        _tips.SetToolTip(_scopeNote, _token.StartsWith("Key:", StringComparison.Ordinal)
            ? "Daxi key input only; keyboard suppression is disabled." : _mouse.ConnectionStatus);
        foreach (var page in _pages) page.Enabled = !_mouse.ReadOnly;
        UpdateApplyState();
        string? warning = _mouse.Error ?? (_mouse.StandaloneRunning || _mouse.VendorRunning ? _mouse.ConnectionStatus : null);
        if (warning != null) { SetMessage(warning); _runtimeWarning = true; }
        else if (_runtimeWarning) { _runtimeWarning = false; SetMessage(""); }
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
    private string? AskName(string title, string initial)
    {
        using var dialog = Dialog(title, new Size(380, 110));
        dialog.Padding = new Padding(12);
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
    private void SetMessage(string text) { if (!IsDisposed) { _message.Text = text; _message.Visible = text.Length > 0; ResizeCaptions(); } }
    private void ConfigureTarget()
    {
        bool text = _customAction.SelectedIndex == 2;
        _browse.Visible = _customAction.SelectedIndex == 0;
        _target.Multiline = text;
        _target.ScrollBars = text ? ScrollBars.Vertical : ScrollBars.None;
        _target.Height = text ? (int)(100 * DeviceDpi / 96d) : _target.PreferredHeight;
        _target.PlaceholderText = _customAction.SelectedIndex switch { 0 => "Choose a file or application", 1 => "https://example.com", _ => "Text to type" };
        UpdateApplyState();
    }
    private void UpdateApplyState()
    {
        if (_customAction.SelectedItem is not string action) return;
        try
        {
            string target = Profile.NormalizeTarget(action, _target.Text);
            Profile.Validate([new Slot("Selected button", Trigger: _token, Action: action, Target: target)]);
            _apply.Enabled = !_mouse.ReadOnly;
        }
        catch { _apply.Enabled = false; }
    }
    private static string DescribeBinding(Slot? binding) => binding == null || binding.Action == "None" ? "Factory default"
        : (binding.Enabled ? "" : "Paused: ") + binding.Action + (Profile.NeedsTarget(binding.Action) ? " - " + binding.Target : "");
    private static string PresetTarget(string action) => action switch { "Page Up" => "PageUp", "Page Down" => "PageDown", "Menu" => "MenuKey", _ => action };
    private void ApplyListTheme()
    {
        if (_headingFont.SizeInPoints != Font.SizeInPoints)
        {
            var previous = _headingFont;
            _headingFont = new Font(Font, FontStyle.Bold); _selected.Font = _headingFont;
            previous.Dispose();
        }
        foreach (var combo in new[] { _profiles, _customAction }) combo.ItemHeight = combo.Font.Height + 8;
        _buttons.BackColor = buttonMain; _buttons.ForeColor = foreMain;
        _buttons.ItemHeight = (int)Math.Round(39 * DeviceDpi / 96d);
        foreach (var button in _tabs.Concat(_presets.Values).Concat([_active, _identify])) button.BorderColor = colorStandard;
        _buttonHeader.ForeColor = _actionHeader.ForeColor = darkTheme ? Color.Silver : Color.DimGray;
        void ThemeDividers(Control parent)
        {
            foreach (Control control in parent.Controls)
            {
                if (control.Tag is "divider") control.BackColor = borderMain;
                ThemeDividers(control);
            }
        }
        ThemeDividers(this); _buttons.Invalidate();
    }
    private void ResizeCaptions()
    {
        if (_body.RowCount == 0) return;
        int pad = _scroll.Padding.Horizontal;
        int minHeight = (int)Math.Round(580 * DeviceDpi / 96d);
        _body.Height = Math.Max(minHeight, _scroll.ClientSize.Height - _scroll.Padding.Vertical);
        _body.Width = Math.Max((int)(740 * DeviceDpi / 96d), _scroll.ClientSize.Width - pad);
        int width = Math.Max(100, _body.Width - 12);
        _message.MaximumSize = new Size(width, 0);
        _summary.MaximumSize = new Size(Math.Max(100, (int)(width * .66) - 24), Font.Height * 2 + 12);
        _scopeNote.MaximumSize = new Size(width / 3, 0);
    }
    private void DrawButton(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _buttons.Items[e.Index] is not ButtonItem item) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var background = new SolidBrush(selected ? borderMain : buttonMain);
        e.Graphics.FillRectangle(background, e.Bounds);
        int pad = Math.Max(5, (int)(8 * DeviceDpi / 96d));
        if (selected)
        {
            using var accent = new SolidBrush(colorStandard);
            e.Graphics.FillRectangle(accent, e.Bounds.X, e.Bounds.Y, Math.Max(2, pad / 3), e.Bounds.Height);
        }
        int split = (int)(e.Bounds.Width * .55);
        var title = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, split - pad * 2, e.Bounds.Height);
        var action = new Rectangle(e.Bounds.X + split + pad / 2, e.Bounds.Y, e.Bounds.Width - split - pad, e.Bounds.Height);
        var binding = Editing.Bindings.FirstOrDefault(b => DaxiMouse.NormalizeToken(b.Trigger) == item.Token);
        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(e.Graphics, item.Title, Font, title, foreMain, flags);
        TextRenderer.DrawText(e.Graphics, DescribeBinding(binding), Font, action, darkTheme ? Color.Silver : Color.DimGray, flags);
        e.DrawFocusRectangle();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_detached)
        {
            _detached = true;
            _mouse.Changed -= RuntimeChanged; _mouse.ButtonPressed -= MouseButtonPressed;
            _mouse.DetachView();
            _tips.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) { _editorFont.Dispose(); _headingFont.Dispose(); }
    }
}
