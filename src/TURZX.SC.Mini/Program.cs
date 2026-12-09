namespace TURZX.StarCitizen.Mini;

// Star Citizen screen straight to the 3.5-inch displays: one tray exe, nothing else needed (see README.md).
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, @"Local\TURZX.SC.Mini", out bool first);
        if (!first)
        {
            MessageBox.Show("TURZX SC Mini läuft schon (Tray-Symbol).", "TURZX SC Mini", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MiniTray(MiniSettings.Load()));
    }
}
