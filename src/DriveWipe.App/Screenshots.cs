using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DriveWipe.App;

/// <summary>
/// Renders the README screenshots from demo data. Windows are placed far off-screen and never activated,
/// so nothing appears on the desktop or steals focus.
/// </summary>
static class Screenshots
{
    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    const uint PW_RENDERFULLCONTENT = 2;

    public static void Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var form = new MainForm(demo: true, offscreen: true);
        form.Shown += async (_, _) =>
        {
            try
            {
                await form.Loaded;
                await Settle();

                form.SelectDisk(1);
                await Settle();
                Capture(form, Path.Combine(dir, "main-usb-nvme.png"));

                form.SelectDisk(3);
                await Settle();
                Capture(form, Path.Combine(dir, "sata-ssd.png"));

                form.SelectDisk(4);
                await Settle();
                Capture(form, Path.Combine(dir, "failing-hdd.png"));

                form.SelectDisk(1);
                await Settle();
                using (var dlg = form.CreateConfirmForSelected())
                {
                    dlg.Show();
                    await Settle();
                    Capture(dlg, Path.Combine(dir, "confirm.png"));
                    dlg.Close();
                }

                form.ShowSampleProgress();
                await Settle();
                Capture(form, Path.Combine(dir, "wipe-progress.png"));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
            }
            finally
            {
                // The progress scene leaves the form in its "wipe running" state, which refuses to close; just exit.
                Environment.Exit(Environment.ExitCode);
            }
        };
        Application.Run(form);
    }

    static async Task Settle()
    {
        for (int i = 0; i < 5; i++)
        {
            Application.DoEvents();
            await Task.Delay(80);
        }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    static void Capture(Form f, string path)
    {
        f.Refresh();
        using var bmp = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var hdc = g.GetHdc();
            try { PrintWindow(f.Handle, hdc, PW_RENDERFULLCONTENT); }
            finally { g.ReleaseHdc(hdc); }
        }

        // Crop the invisible resize border / shadow area down to the visible window frame.
        var crop = new Rectangle(0, 0, bmp.Width, bmp.Height);
        if (GetWindowRect(f.Handle, out var wr) &&
            DwmGetWindowAttribute(f.Handle, DWMWA_EXTENDED_FRAME_BOUNDS, out var fr, Marshal.SizeOf<RECT>()) == 0)
        {
            crop = Rectangle.Intersect(crop, new Rectangle(fr.Left - wr.Left, fr.Top - wr.Top, fr.Right - fr.Left, fr.Bottom - fr.Top));
        }
        using var cropped = bmp.Clone(crop, bmp.PixelFormat);
        cropped.Save(path, ImageFormat.Png);
    }
}
