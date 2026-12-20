using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace XisoGUI
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            ApplicationConfiguration.Initialize();

            // Catch every unhandled error: write the full details to a log file and show a readable message,
            // instead of the generic WinForms "unhandled exception" window.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => ReportCrash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash(e.ExceptionObject as Exception);

            Application.Run(new MainForm());
        }

        internal static string ErrorLogPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XisoGUI", "error.log");

        private static void ReportCrash(Exception? ex)
        {
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] XisoGUI {Application.ProductVersion}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ErrorLogPath)!);
                File.AppendAllText(ErrorLogPath, text);
            }
            catch { /* nothing more we can do */ }

            try
            {
                MessageBox.Show(
                    "An unexpected error occurred:\n\n" + (ex?.Message ?? "unknown error") +
                    "\n\nThe full details were saved to:\n" + ErrorLogPath,
                    "XisoGUI error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }
}
