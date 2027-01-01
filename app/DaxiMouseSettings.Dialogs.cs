#nullable enable
using System.Diagnostics;
using GHelper.Input;
using GHelper.Peripherals.Mouse.Models.Daxi;
using GHelper.UI;

namespace GHelper;

internal sealed partial class DaxiMouseSettings
{
    private void ShowProfileMenu()
    {
        var menu = new CustomContextMenu();
        void Item(string title, bool enabled, Action action)
        {
            var item = menu.Items.Add(title); item.Enabled = enabled;
            item.Click += (_, _) => Guard(action);
        }
        Item("Copy...", !_mouse.ReadOnly, () => CreateProfile(true));
        Item("Rename...", !Editing.IsDefault && !_mouse.ReadOnly, () =>
        {
            string? name = AskName("Rename profile", Editing.Name);
            if (name != null) _mouse.SaveDocument(ProfileStore.RenameProfile(_mouse.Document, Editing.Id, name));
        });
        Item("Reset...", !_mouse.ReadOnly, () =>
        {
            if (MessageBox.Show(this, $"Reset all assignments and pointer speed in '{Editing.Name}'? App links are kept.", "Reset profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var doc = ProfileStore.UpdateBindings(_mouse.Document, Editing.Id, []);
            _mouse.SaveDocument(ProfileStore.UpdatePointerSpeed(doc, Editing.Id, null));
        });
        menu.Items.Add(new ToolStripSeparator());
        Item("Delete...", !Editing.IsDefault && !_mouse.ReadOnly, () =>
        {
            if (MessageBox.Show(this, $"Delete '{Editing.Name}' and its app links?", "Delete profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                _mouse.SaveDocument(ProfileStore.DeleteProfile(_mouse.Document, Editing.Id));
        });
        DisposeOnClose(menu);
        menu.Show(_more, new Point(0, _more.Height));
    }

    internal static void DisposeOnClose(ToolStripDropDown menu)
    {
        menu.Closed += (_, _) =>
        {
            if (menu.IsDisposed) return;
            if (menu.IsHandleCreated)
                menu.BeginInvoke(() => { if (!menu.IsDisposed) menu.Dispose(); });
            else
                menu.Dispose();
        };
    }

    // GHelper.Program.Main runs on an MTA thread; OpenFileDialog hangs unless hosted on an STA thread.
    internal static async Task<string?> PickFileAsync(Form owner, string filter)
    {
        bool topMost = owner.TopMost;
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var pickerOwner = new Form
                {
                    TopMost = topMost,
                    ShowInTaskbar = false,
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-32000, -32000),
                    Size = new Size(1, 1),
                    Opacity = 0
                };
                pickerOwner.Show();
                using var picker = new OpenFileDialog { Filter = filter, CheckFileExists = true };
                tcs.TrySetResult(picker.ShowDialog(pickerOwner) == DialogResult.OK ? picker.FileName : null);
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        bool wasEnabled = owner.Enabled;
        if (wasEnabled) owner.Enabled = false;
        try { return await tcs.Task; }
        finally
        {
            if (!owner.IsDisposed)
            {
                if (wasEnabled) owner.Enabled = true;
                owner.Activate();
            }
        }
    }

    private RForm Dialog(string title, Size size, Form? owner = null)
    {
        owner ??= this;
        return new RForm
        {
            // InitTheme creates the native handle. Establish the owner and z-order
            // band first, or an already-created modal can stay behind a topmost owner.
            Owner = owner, TopMost = owner.TopMost,
            Text = title, Icon = Icon, Font = _editorFont, ClientSize = size,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            MinimizeBox = false, MaximizeBox = false, Padding = new Padding(16),
            FormBorderStyle = FormBorderStyle.FixedDialog
        };
    }

    private RForm CreateAdvancedDialog()
    {
        var dialog = Dialog("Advanced settings", new Size(460, 310));
        var content = Column();
        var fallback = new RCheckBox { Text = "Standard Mouse Mode (all mice)", AutoSize = true, Checked = _mouse.StandardFallback };
        var connection = Caption(""); var redirection = Caption("");
        var diagnostics = Button("Diagnostics..."); var done = Button("Done");
        done.DialogResult = DialogResult.OK; dialog.AcceptButton = done; dialog.CancelButton = done;
        AddRow(content, Caption("Input mode")); AddRow(content, Flow(fallback));
        AddRow(content, Caption("Affects middle / side buttons on other mice."));
        AddRow(content, Divider()); AddRow(content, connection); AddRow(content, redirection);
        AddRow(content, Flow(diagnostics)); AddRow(content, Divider()); AddRow(content, Flow(done));
        dialog.Controls.Add(content);
        bool refreshing = false;
        void Refresh()
        {
            if (dialog.IsDisposed) return;
            refreshing = true;
            fallback.Checked = _mouse.StandardFallback; fallback.Enabled = !_mouse.ReadOnly;
            connection.Text = "Connection: " + _mouse.ConnectionSummary;
            redirection.Text = "Button redirection: " + _mouse.RedirectionSummary;
            refreshing = false;
        }
        fallback.CheckedChanged += (_, _) => { if (!refreshing) Guard(() => _mouse.SetStandardFallback(fallback.Checked)); };
        diagnostics.Click += (_, _) =>
        {
            using var details = Dialog("Daxi diagnostics", new Size(590, 345), dialog);
            var text = new RTextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Text = _mouse.GetConnectionDiagnostics() };
            var close = Button("Done"); close.DialogResult = DialogResult.OK;
            var copy = Button("Copy"); copy.Click += (_, _) => { try { Clipboard.SetText(text.Text); } catch (Exception ex) { MessageBox.Show(details, ex.Message, "Copy diagnostics"); } };
            var footer = Flow(copy, close); footer.Dock = DockStyle.Bottom;
            details.Controls.Add(text); details.Controls.Add(footer);
            details.AcceptButton = close; details.CancelButton = close; details.InitTheme(); details.ShowDialog(dialog);
        };
        _mouse.Changed += Refresh;
        dialog.Disposed += (_, _) => _mouse.Changed -= Refresh;
        Refresh(); dialog.InitTheme();
        return dialog;
    }

    private RForm CreateLinkedAppsDialog()
    {
        var profileId = Editing.Id;
        var dialog = Dialog("Linked apps", new Size(650, 420));
        var nameFont = new Font(_editorFont, FontStyle.Bold);
        var pathFont = new Font(_editorFont.FontFamily, 8f);
        void ResizeFonts()
        {
            var oldName = nameFont; var oldPath = pathFont;
            nameFont = new Font(dialog.Font, FontStyle.Bold);
            pathFont = new Font(dialog.Font.FontFamily, dialog.Font.SizeInPoints * .9f);
            void Style(Control parent)
            {
                foreach (Control control in parent.Controls)
                {
                    if (control.Tag is "appName" or "appPath")
                    {
                        control.Font = control.Tag is "appName" ? nameFont : pathFont;
                        control.Height = control.Font.Height + (int)(6 * dialog.DeviceDpi / 96d);
                    }
                    Style(control);
                }
            }
            Style(dialog); oldName.Dispose(); oldPath.Dispose();
        }
        dialog.FontChanged += (_, _) => ResizeFonts();
        dialog.FormBorderStyle = FormBorderStyle.Sizable;
        dialog.MinimumSize = new Size(440, 300);
        var title = Caption("Applications linked to " + Editing.Name); title.Dock = DockStyle.Top;
        var list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 8, 0, 8) };
        var rows = Column(); list.Controls.Add(rows);
        var add = Button("+ Add .exe..."); var running = Button("Running apps..."); var done = Button("Done");
        var error = Caption(""); error.Visible = false; error.Dock = DockStyle.Bottom;
        done.DialogResult = DialogResult.OK;
        var footer = Flow(add, running, done); footer.Dock = DockStyle.Bottom;
        dialog.Controls.Add(list); dialog.Controls.Add(error); dialog.Controls.Add(footer); dialog.Controls.Add(title);
        dialog.AcceptButton = done; dialog.CancelButton = done;
        var tips = new ToolTip();
        ProfileDocument? shown = null;
        void Edit(Action edit)
        {
            try { edit(); error.Visible = false; }
            catch (Exception ex) { error.Text = ex.Message; error.MaximumSize = new Size(dialog.ClientSize.Width - 40, 0); error.Visible = true; }
        }
        void Link(string path) => Edit(() =>
        {
            var profile = ProfileStore.GetByIdOrDefault(_mouse.Document, profileId);
            if (profile.Id != profileId || profile.IsDefault || _mouse.ReadOnly) return;
            var conflict = ProfileStore.CheckAppConflict(_mouse.Document, profileId, path);
            if (conflict != null && MessageBox.Show(dialog, $"This app belongs to '{conflict.ExistingProfileName}'. Move it to '{profile.Name}'?", "Move application link", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _mouse.SaveDocument(ProfileStore.LinkApp(_mouse.Document, profileId, path, conflict != null));
        });
        void Refresh()
        {
            if (dialog.IsDisposed || ReferenceEquals(shown, _mouse.Document)) return;
            shown = _mouse.Document;
            var profile = ProfileStore.GetByIdOrDefault(shown, profileId);
            bool editable = profile.Id == profileId && !profile.IsDefault && !_mouse.ReadOnly;
            title.Text = "Applications linked to " + profile.Name;
            add.Enabled = running.Enabled = editable;
            rows.SuspendLayout();
            try
            {
                tips.RemoveAll();
                while (rows.Controls.Count > 0) { var row = rows.Controls[0]; rows.Controls.RemoveAt(0); row.Dispose(); }
                rows.RowStyles.Clear(); rows.RowCount = 0;
                if (profile.IsDefault || profile.LinkedApps.Count == 0)
                {
                    AddRow(rows, Caption(profile.IsDefault ? "Default is the fallback for unlinked applications." : "No linked applications. Add an .exe or choose a running app."));
                }
                else foreach (string path in profile.LinkedApps)
                {
                    var row = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Margin = new Padding(0, 4, 0, 4), Padding = new Padding(6) };
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                    var image = new PictureBox { Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 4, 8, 0) };
                    string name = Path.GetFileNameWithoutExtension(path);
                    // Inspect local metadata only when the dialog is requested.
                    try
                    {
                        if (File.Exists(path))
                        {
                            using var icon = Icon.ExtractAssociatedIcon(path);
                            image.Image = icon?.ToBitmap();
                            var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                            if (!string.IsNullOrWhiteSpace(description)) name = description;
                        }
                    }
                    catch { /* Removed or inaccessible executables keep their path and link. */ }
                    image.Disposed += (_, _) => image.Image?.Dispose();
                    var labels = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0) };
                    labels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    var appName = new Label { Text = name, Font = nameFont, Tag = "appName", Dock = DockStyle.Top, AutoEllipsis = true, Height = nameFont.Height + 6, UseMnemonic = false };
                    var fullPath = new Label { Text = path, Font = pathFont, Tag = "appPath", Dock = DockStyle.Top, AutoEllipsis = true, Height = pathFont.Height + 6, UseMnemonic = false,
                        ForeColor = dialog.darkTheme ? Color.Silver : Color.DimGray };
                    tips.SetToolTip(appName, name); tips.SetToolTip(fullPath, path);
                    labels.Controls.Add(appName, 0, 0); labels.Controls.Add(fullPath, 0, 1);
                    var remove = Button("Remove"); remove.Enabled = editable;
                    remove.AccessibleName = "Remove " + name;
                    remove.Click += (_, _) => Edit(() => _mouse.SaveDocument(ProfileStore.UnlinkApp(_mouse.Document, profileId, path)));
                    row.Controls.Add(image, 0, 0); row.Controls.Add(labels, 1, 0); row.Controls.Add(remove, 2, 0);
                    AddRow(rows, row);
                }
            }
            finally { rows.ResumeLayout(true); }
            ControlHelper.Adjust(dialog);
        }
        bool picking = false;
        add.Click += async (_, _) =>
        {
            if (picking) return;
            picking = true;
            try
            {
                string? file = await PickFileAsync(dialog, "Applications (*.exe)|*.exe");
                if (!dialog.IsDisposed && file != null) Link(file);
            }
            catch (Exception ex)
            {
                if (!dialog.IsDisposed)
                {
                    error.Text = ex.Message;
                    error.MaximumSize = new Size(dialog.ClientSize.Width - 40, 0);
                    error.Visible = true;
                }
            }
            finally { picking = false; }
        };
        running.Click += (_, _) =>
        {
            var menu = new CustomContextMenu();
            foreach (string path in CursorAppResolver.GetRunningWindowedExecutables())
            {
                var entry = menu.Items.Add(Path.GetFileName(path) + " · " + path);
                entry.Click += (_, _) => Link(path);
            }
            if (menu.Items.Count == 0) menu.Items.Add("No windowed applications found").Enabled = false;
            DisposeOnClose(menu); menu.Show(running, new Point(0, running.Height));
        };
        _mouse.Changed += Refresh;
        dialog.Disposed += (_, _) => { _mouse.Changed -= Refresh; tips.Dispose(); nameFont.Dispose(); pathFont.Dispose(); };
        dialog.InitTheme(); Refresh();
        return dialog;
    }
}
