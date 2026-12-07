using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

// 用法: ShotTool <输出.png> [窗口标题关键字]
// 不传窗口标题则截全屏；传标题则截取该窗口区域（找不到回退全屏）。
internal static class Program
{
    private static int Main(string[] args)
    {
        string outPath = args.Length > 0 ? args[0] : "shot.png";
        string? title = args.Length > 1 ? args[1] : null;
        bool maximize = args.Any(a => a == "--max");
        // --crop=x,y,w,h,scale（可选，截取子区域并放大）
        var cropArg = args.FirstOrDefault(a => a.StartsWith("--crop=", StringComparison.Ordinal));
        (int cx, int cy, int cw, int ch, double cs) crop = (0, 0, 0, 0, 1);
        if (cropArg != null)
        {
            var parts = cropArg["--crop=".Length..].Split(',').Select(int.Parse).ToArray();
            crop = (parts[0], parts[1], parts[2], parts[3], parts.Length > 4 ? parts[4] : 1);
        }

        Rectangle rect;
        if (title is not null)
        {
            var hwnd = Native.FindWindowByTitle(title);
            if (hwnd != IntPtr.Zero)
            {
                if (maximize) Native.ShowWindow(hwnd, 3 /*SW_MAXIMIZE*/);
                Native.SetForegroundWindow(hwnd);
                Thread.Sleep(400);
                if (Native.GetWindowRect(hwnd, out var r) && r.Right > r.Left && r.Bottom > r.Top)
                    rect = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                else
                    rect = Native.VirtualScreen;
            }
            else
                rect = Native.VirtualScreen;
        }
        else
        {
            rect = Native.VirtualScreen;
        }

        using var bmp = new Bitmap(rect.Width, rect.Height);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(rect.Left, rect.Top, 0, 0, bmp.Size);
        if (crop.cw > 0)
        {
            int cw = Math.Min(crop.cw, bmp.Width - crop.cx);
            int ch = Math.Min(crop.ch, bmp.Height - crop.cy);
            using var src = bmp.Clone(new Rectangle(crop.cx, crop.cy, cw, ch), bmp.PixelFormat);
            using var scaled = new Bitmap((int)(cw * crop.cs), (int)(ch * crop.cs));
            using (var g2 = Graphics.FromImage(scaled))
            {
                g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g2.DrawImage(src, 0, 0, scaled.Width, scaled.Height);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            scaled.Save(outPath, ImageFormat.Png);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            bmp.Save(outPath, ImageFormat.Png);
        }
        Console.WriteLine($"saved {outPath} ({rect.Width}x{rect.Height})");
        return 0;
    }
}

internal static class Native
{
    public static Rectangle VirtualScreen => new(
        GetSystemMetrics(76), GetSystemMetrics(77),   // SM_XVIRTUALSCREEN / SM_YVIRTUALSCREEN
        GetSystemMetrics(78), GetSystemMetrics(79));  // SM_CXVIRTUALSCREEN / SM_CYVIRTUALSCREEN

    public static IntPtr FindWindowByTitle(string keyword)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) =>
        {
            if (!IsWindowVisible(h)) return true;
            int len = GetWindowTextLength(h);
            if (len == 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            if (sb.ToString().Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);

    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
}

internal struct RECT { public int Left, Top, Right, Bottom; }
