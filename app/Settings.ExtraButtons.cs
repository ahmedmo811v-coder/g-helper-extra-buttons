using GHelper.Helpers;
using GHelper.UI;

namespace GHelper;

public partial class SettingsForm
{
    private void AddAdrenalinButton()
    {
        AdrenalinButton.AddToFooter(tableButtons, buttonDonate, buttonUpdates, buttonQuit, ex =>
        {
            Logger.WriteLine("AMD Adrenalin launch failed: " + ex.Message);
            MessageBox.Show("Unable to open AMD Adrenalin. " + ex.Message, "AMD Adrenalin",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
    }
}

/// <summary>On-demand application shortcut, independent of the hardware controller.</summary>
internal static class AdrenalinButton
{
    internal static RButton? AddToFooter(TableLayoutPanel footer, RButton donate, RButton updates, RButton quit,
        Action<Exception> reportError)
    {
        // No extra row or device detection on systems without the AMD UI.
        if (AdrenalinLauncher.FindInstalledExecutable() is null) return null;

        var button = new RButton
        {
            Name = "buttonAdrenalin",
            Text = "AMD Adrenalin",
            AccessibleName = "Open AMD Software: Adrenalin Edition",
            Secondary = true,
            BorderRadius = 2,
            BorderColor = Color.Transparent,
            BackColor = SystemColors.ControlLight,
            Dock = DockStyle.Top,
            Height = updates.Height,
            Margin = updates.Margin,
            TextAlign = ContentAlignment.MiddleCenter,
            UseVisualStyleBackColor = false,
            TabIndex = 0
        };
        button.Click += (_, _) =>
        {
            try { AdrenalinLauncher.Launch(); }
            catch (Exception ex) { reportError(ex); }
        };

        footer.SuspendLayout();
        try
        {
            footer.RowCount = 2;
            footer.RowStyles.Clear();
            footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            footer.SetRow(donate, 1);
            footer.SetRow(updates, 1);
            footer.SetRow(quit, 1);
            footer.Controls.Add(button, 0, 0);
            footer.SetColumnSpan(button, 3);
        }
        finally { footer.ResumeLayout(true); }
        return button;
    }
}
