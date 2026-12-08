using System.Drawing;
using System.Drawing.Drawing2D;

namespace ErpPos.ServerTray;

/// <summary>The app icon with a coloured status dot: green running, amber busy, red stopped, grey not installed.</summary>
internal static class TrayIcons
{
    private static readonly Dictionary<ServerState, Icon> Cache = [];

    public static Icon For(ServerState state)
    {
        if (Cache.TryGetValue(state, out var icon))
        {
            return icon;
        }

        var colour = state switch
        {
            ServerState.Running => Color.FromArgb(22, 163, 74),
            ServerState.Busy => Color.FromArgb(217, 119, 6),
            ServerState.Stopped => Color.FromArgb(220, 38, 38),
            _ => Color.FromArgb(120, 120, 120),
        };

        using var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream;
        using var baseIcon = new Icon(stream, 32, 32);
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawIcon(baseIcon, new Rectangle(0, 0, 32, 32));
            using var ring = new SolidBrush(Color.White);
            using var dot = new SolidBrush(colour);
            g.FillEllipse(ring, 15, 15, 17, 17);
            g.FillEllipse(dot, 17, 17, 13, 13);
        }

        icon = Icon.FromHandle(bitmap.GetHicon());
        Cache[state] = icon;
        return icon;
    }
}
