using System;
using System.Windows.Forms;

#if !NET && !NETFRAMEWORK
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
#endif

namespace ElectroForge.Desktop
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 2 && args[0] == "--ui-smoke")
                using (var workspace = new Workspace(false)) return workspace.RunUiSmoke(args[1]);
            if (args.Length == 2 && args[0] == "--bench-2d")
                return Workspace.RunBench2D(args[1]);
            if (args.Length == 2 && args[0] == "--record-demos")
                using (var workspace = new Workspace(false)) return workspace.RecordRealDesktopDemos(args[1]);
            Application.Run(new Workspace(true));
            return 0;
        }
    }
}
