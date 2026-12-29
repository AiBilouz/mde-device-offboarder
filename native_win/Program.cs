using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MdeDeviceOffboarder
{
    public static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        private const int ATTACH_PARENT_PROCESS = -1;

        [STAThread]
        public static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            try { SetProcessDPIAware(); } catch { }

            bool selfTest = false;
            bool demoMode = false;
            string screenshotPath = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--self-test", StringComparison.OrdinalIgnoreCase))
                    {
                        selfTest = true;
                    }
                    else if (string.Equals(args[i], "--demo", StringComparison.OrdinalIgnoreCase))
                    {
                        demoMode = true;
                    }
                    else if (string.Equals(args[i], "--screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        screenshotPath = args[++i];
                    }
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (selfTest)
            {
                try { AttachConsole(ATTACH_PARENT_PROCESS); } catch { }
                try
                {
                    return SelfTest.Run();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("NATIVE_EXE_SELF_TEST_FAILED: " + ex);
                    Console.Error.Flush();
                    return 1;
                }
            }

            if (!string.IsNullOrWhiteSpace(screenshotPath))
            {
                return CaptureScreenshot(demoMode, screenshotPath);
            }

            Application.Run(new MainForm(demoMode));
            return 0;
        }

        private static int CaptureScreenshot(bool demoMode, string outputPath)
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using (MainForm form = new MainForm(demoMode))
            {
                form.Show();
                form.Activate();

                DateTime waitUntil = DateTime.UtcNow.AddMilliseconds(700);
                while (DateTime.UtcNow < waitUntil)
                {
                    Application.DoEvents();
                    Thread.Sleep(25);
                    if (demoMode && form.AllMachines.Count > 0 && DateTime.UtcNow > waitUntil.AddMilliseconds(-300))
                    {
                        break;
                    }
                }
                form.Refresh();
                Application.DoEvents();

                Rectangle bounds = form.Bounds;
                using (Bitmap bmp = new Bitmap(bounds.Width, bounds.Height))
                {
                    bool captured = false;
                    try
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                        }
                        captured = true;
                    }
                    catch
                    {
                    }
                    if (!captured)
                    {
                        form.DrawToBitmap(bmp, new Rectangle(Point.Empty, bounds.Size));
                    }
                    bmp.Save(outputPath, ImageFormat.Png);
                }

                form.Close();
            }

            return 0;
        }
    }
}
