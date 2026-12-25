using System.Reflection;
using GHelper.UI;
using System.Diagnostics;

static class Smoke
{
    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        var type = typeof(RButton).Assembly.GetType("GHelper.AdrenalinButton", throwOnError: true)!;
        var add = type.GetMethod("AddToFooter", BindingFlags.NonPublic | BindingFlags.Static)!;
        using var form = new Form { Text = "Adrenalin launcher smoke test", Width = 440, Height = 180 };
        using var footer = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, RowCount = 1, AutoSize = true };
        for(int i=0;i<3;i++) footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f/3));
        var donate = new RButton { Text = "Donate", Height = 32, Dock = DockStyle.Top };
        var updates = new RButton { Text = "Updates", Height = 32, Dock = DockStyle.Top };
        var quit = new RButton { Text = "Quit", Height = 32, Dock = DockStyle.Top };
        footer.Controls.Add(donate, 0, 0); footer.Controls.Add(updates, 1, 0); footer.Controls.Add(quit, 2, 0);
        form.Controls.Add(footer);
        Exception? failure = null;
        var button = (RButton?)add.Invoke(null, new object[] { footer, donate, updates, quit, (Action<Exception>)(ex => failure = ex) });
        if (button == null) { Console.WriteLine("SKIP: AMD software is not installed."); return 2; }
        if(footer.GetRow(button)!=0 || footer.GetColumnSpan(button)!=3 || footer.GetRow(donate)!=1 || footer.GetRow(updates)!=1 || footer.GetRow(quit)!=1)
            throw new Exception("Footer layout incorrect.");
        if(button.AccessibleName != "Open AMD Software: Adrenalin Edition") throw new Exception("Accessibility label missing.");
        Console.WriteLine("PASS: AMD button, accessible label, full-width row and original footer buttons.");
        if(args.Contains("--launch"))
        {
            form.Show(); Application.DoEvents();
            button.PerformClick(); Application.DoEvents(); form.Hide();
            if(failure != null) throw failure;
            Console.WriteLine("PASS: Click invoked actual Adrenalin launch callback.");
        }
        return 0;
    }
}
