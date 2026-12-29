using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SwiftFind
{
    public static class Program
    {
        private const string MutexName = "Global\\SwiftFind_SingleInstance_Mutex_v1";
        private static readonly uint WM_SHOW_SWIFTFIND = RegisterWindowMessage("WM_SHOW_SWIFTFIND_ACTIVATE");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiFlag);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        public static uint ShowMessageId { get { return WM_SHOW_SWIFTFIND; } }

        [STAThread]
        private static void Main()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                {
                    SetProcessDPIAware();
                }
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    PostMessage(HWND_BROADCAST, WM_SHOW_SWIFTFIND, IntPtr.Zero, IntPtr.Zero);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }
}
