using System;
using System.Windows.Forms;

namespace EyeUnlock.Setup;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => MessageBox.Show(e.Exception.Message, "Eye Unlock Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Application.Run(new SetupForm());
    }
}
