using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading;

[assembly: AssemblyTitle("局域网投屏")]
[assembly: AssemblyProduct("LanGlass")]
[assembly: AssemblyDescription("局域网桌面投屏")]
[assembly: AssemblyCopyright("Copyright © 2026 CJYue124 · GPL-3.0-only")]
[assembly: AssemblyVersion("0.6.0.0")]
[assembly: AssemblyFileVersion("0.6.0.0")]

namespace LanGlass
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static EventWaitHandle activate;
        internal static bool RequestedActivation() { return activate != null && activate.WaitOne(0); }

        [STAThread]
        private static void Main()
        {
            // A second Start-menu launch should bring back the current session,
            // not start another listener with a different pairing code.
            bool first;
            using (activate = new EventWaitHandle(false, EventResetMode.AutoReset,
                @"Local\LanGlass.DeviceWindow", out first))
            {
                if (!first) { activate.Set(); return; }
                Run();
            }
        }

        private static void Run()
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Load from our embedded resource before any QR types are used.
            Assembly qr;
            using (Stream dll = Assembly.GetExecutingAssembly().GetManifestResourceStream("QRCoder.dll"))
            using (var reader = new BinaryReader(dll))
                qr = Assembly.Load(reader.ReadBytes((int)dll.Length));
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) => args.Name == qr.FullName ? qr : null;
            Application.Run(new MainWindow());
        }
    }
}
