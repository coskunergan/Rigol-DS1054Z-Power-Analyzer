using System;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("Rigol Power Analyzer")]
[assembly: AssemblyCompany("Fırat Deveci")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace RigolPower
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // An unexpected error shall neither end the program nor open the long window of .NET.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); MainForm form = null;
            Application.ThreadException += (s, e) => { if (form == null) Failure.Keep(e.Exception); else form.Report(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { Exception error = e.ExceptionObject as Exception; if (error != null) Failure.Keep(error); };
            form = new MainForm(); Application.Run(form);
        }
    }
}
