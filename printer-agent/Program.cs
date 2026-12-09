namespace PosPrinterAgent;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // One agent per Windows user: two running copies would claim the same jobs and print slips twice
        // (e.g. "Start with Windows" plus a click on the desktop shortcut).
        using var single = new Mutex(initiallyOwned: true, @"Local\PosPrinterAgent.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            var startInTrayOnly = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
            if (!startInTrayOnly)
            {
                MessageBox.Show("POS Printer Agent is already running. Open it from the tray icon next to the clock.",
                    "POS Printer Agent", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            return;
        }

        ApplicationConfiguration.Initialize();
        var startInTray = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
        Application.Run(new MainForm(startInTray));
        GC.KeepAlive(single);
    }
}
