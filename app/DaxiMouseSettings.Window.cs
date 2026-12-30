#nullable enable
using GHelper.UI;

namespace GHelper;

internal sealed partial class DaxiMouseSettings
{
    private void RestoreWindowBounds()
    {
        Rectangle? saved = null;
        string[] parts = (AppConfig.GetString("daxi_window_bounds") ?? "").Split(',');
        if (parts.Length == 5 && parts.All(p => int.TryParse(p, out _)))
        {
            int[] values = parts.Select(int.Parse).ToArray();
            if (values[2] > 0 && values[3] > 0 && values[4] is >= 48 and <= 768)
            {
                double scale = DeviceDpi / (double)values[4];
                saved = new Rectangle(values[0], values[1],
                    (int)Math.Min(int.MaxValue, values[2] * scale), (int)Math.Min(int.MaxValue, values[3] * scale));
            }
        }
        Rectangle? host = _host is { Visible: true, IsDisposed: false } ? _host.Bounds : null;
        var screen = _host is { IsDisposed: false } ? Screen.FromControl(_host) : Screen.FromControl(this);
        var areas = new[] { screen.WorkingArea }.Concat(Screen.AllScreens.Where(s => s.DeviceName != screen.DeviceName).Select(s => s.WorkingArea)).ToArray();
        double dpiScale = DeviceDpi / 96d;
        var desired = new Size((int)Math.Round(1100 * dpiScale), (int)Math.Round(750 * dpiScale));
        var minimum = new Size((int)Math.Round(800 * dpiScale), (int)Math.Round(580 * dpiScale));
        var bounds = PlaceWindow(desired, minimum, host, areas, (int)Math.Round(14 * dpiScale), saved);
        // Small working areas still have access to every control through scrolling.
        MinimumSize = new Size(Math.Min(minimum.Width, bounds.Width), Math.Min(minimum.Height, bounds.Height));
        Bounds = bounds;
        ResizeCaptions();
    }

    private void SaveWindowBounds()
    {
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (bounds.Width > 0 && bounds.Height > 0)
            AppConfig.Set("daxi_window_bounds", $"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height},{DeviceDpi}");
    }

    internal static Rectangle PlaceWindow(Size desired, Size minimum, Rectangle? host, IReadOnlyList<Rectangle> areas, int gap, Rectangle? saved = null)
    {
        if (areas.Count == 0) throw new ArgumentException("A working area is required.", nameof(areas));
        if (saved is { Width: > 0, Height: > 0 } previous)
        {
            foreach (var area in areas)
            {
                var size = new Size(Math.Min(area.Width, Math.Max(minimum.Width, previous.Width)), Math.Min(area.Height, Math.Max(minimum.Height, previous.Height)));
                var restored = new Rectangle(Math.Clamp(previous.X, area.Left, area.Right - size.Width), Math.Clamp(previous.Y, area.Top, area.Bottom - size.Height), size.Width, size.Height);
                if (area.IntersectsWith(previous) && (!host.HasValue || !Rectangle.Inflate(host.Value, gap, gap).IntersectsWith(restored))) return restored;
            }
        }
        var spaces = new List<(Rectangle Area, bool Left)>();
        foreach (var area in areas)
        {
            if (host is not { } owner || !area.IntersectsWith(owner)) { spaces.Add((area, false)); continue; }
            // Prefer the left, then the right, without moving G-Helper itself.
            spaces.Add((Rectangle.FromLTRB(area.Left, area.Top, Math.Max(area.Left, owner.Left - gap), area.Bottom), true));
            spaces.Add((Rectangle.FromLTRB(Math.Min(area.Right, owner.Right + gap), area.Top, area.Right, area.Bottom), false));
        }
        if (host is { } h)
        {
            foreach (var area in areas.Where(a => a.IntersectsWith(h)))
            {
                spaces.Add((Rectangle.FromLTRB(area.Left, area.Top, area.Right, Math.Max(area.Top, h.Top - gap)), false));
                spaces.Add((Rectangle.FromLTRB(area.Left, Math.Min(area.Bottom, h.Bottom + gap), area.Right, area.Bottom), false));
            }
        }
        var chosen = spaces.FirstOrDefault(s => s.Area.Width >= minimum.Width && s.Area.Height >= minimum.Height);
        if (chosen.Area.IsEmpty)
            chosen = spaces.OrderByDescending(s => (long)s.Area.Width * s.Area.Height).First();
        // With no usable space around a host occupying the whole desktop, keep the
        // settings reachable in the working area; overlapping is then unavoidable.
        if (chosen.Area.Width <= 0 || chosen.Area.Height <= 0) chosen = (areas[0], false);
        var available = chosen.Area;
        var fitted = new Size(Math.Min(desired.Width, available.Width), Math.Min(desired.Height, available.Height));
        int x = chosen.Left ? available.Right - fitted.Width : available.Left;
        int y = host is { } anchor ? Math.Clamp(anchor.Top, available.Top, available.Bottom - fitted.Height)
            : available.Top + (available.Height - fitted.Height) / 2;
        if (!host.HasValue) x = available.Left + (available.Width - fitted.Width) / 2;
        return new Rectangle(x, y, fitted.Width, fitted.Height);
    }
}
