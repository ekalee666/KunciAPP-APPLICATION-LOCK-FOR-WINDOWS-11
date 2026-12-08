using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DrawingBrush = System.Drawing.Brush;
using DrawingColor = System.Drawing.Color;
using DrawingPen = System.Drawing.Pen;

namespace KunciApp.Assets;

/// <summary>
/// Generates crisp programmatic vector/bitmap icons for KunciApp windows, tray icon, and fallback app badges.
/// </summary>
public static class AppIconProvider
{
    private static ImageSource? _cachedWindowIcon;
    private static Icon? _cachedTrayActiveIcon;
    private static Icon? _cachedTrayPausedIcon;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static ImageSource GetWindowIcon()
    {
        if (_cachedWindowIcon is not null)
        {
            return _cachedWindowIcon;
        }

        using Bitmap bmp = RenderLogoBitmap(64, isProtectionActive: true);
        IntPtr hBitmap = bmp.GetHbitmap();
        try
        {
            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            _cachedWindowIcon = source;
            return source;
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    public static Icon GetTrayIcon(bool isProtectionActive)
    {
        if (isProtectionActive && _cachedTrayActiveIcon is not null)
        {
            return _cachedTrayActiveIcon;
        }

        if (!isProtectionActive && _cachedTrayPausedIcon is not null)
        {
            return _cachedTrayPausedIcon;
        }

        using Bitmap bmp = RenderLogoBitmap(32, isProtectionActive);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            Icon cloned = (Icon)temp.Clone();
            if (isProtectionActive)
            {
                _cachedTrayActiveIcon = cloned;
            }
            else
            {
                _cachedTrayPausedIcon = cloned;
            }

            return cloned;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    /// <summary>
    /// Ensures a reusable .ico file exists under Assets if needed for shortcuts.
    /// </summary>
    public static void SaveIconFileIfNeeded(string targetPath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            Icon icon = GetTrayIcon(isProtectionActive: true);
            using var fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write);
            icon.Save(fs);
        }
        catch
        {
            // Best effort only.
        }
    }

    private static Bitmap RenderLogoBitmap(int size, bool isProtectionActive)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(DrawingColor.Transparent);

        float scale = size / 64f;
        g.ScaleTransform(scale, scale);

        // Rounded indigo/slate shield background
        DrawingColor topColor = isProtectionActive
            ? DrawingColor.FromArgb(255, 99, 102, 241)   // Indigo-500
            : DrawingColor.FromArgb(255, 217, 119, 6);   // Amber-600
        DrawingColor bottomColor = isProtectionActive
            ? DrawingColor.FromArgb(255, 67, 56, 202)    // Indigo-700
            : DrawingColor.FromArgb(255, 146, 64, 14);   // Amber-800

        using var bgPath = CreateRoundedRectPath(4f, 4f, 56f, 56f, 14f);
        using var bgBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
            new PointF(4f, 4f),
            new PointF(60f, 60f),
            topColor,
            bottomColor);
        g.FillPath(bgBrush, bgPath);

        using var borderPen = new DrawingPen(DrawingColor.FromArgb(90, 255, 255, 255), 2f);
        g.DrawPath(borderPen, bgPath);

        // Padlock shackle
        using var shacklePen = new DrawingPen(DrawingColor.White, 4.5f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawArc(shacklePen, 21f, 14f, 22f, 22f, 180f, 180f);
        g.DrawLine(shacklePen, 21f, 25f, 21f, 30f);
        g.DrawLine(shacklePen, 43f, 25f, 43f, 30f);

        // Padlock body
        using var lockBodyPath = CreateRoundedRectPath(16f, 28f, 32f, 22f, 6f);
        using DrawingBrush whiteBrush = new SolidBrush(DrawingColor.FromArgb(245, 248, 250, 252));
        g.FillPath(whiteBrush, lockBodyPath);

        // Keyhole dot + slot
        DrawingColor keyColor = isProtectionActive
            ? DrawingColor.FromArgb(255, 67, 56, 202)
            : DrawingColor.FromArgb(255, 146, 64, 14);
        using var keyBrush = new SolidBrush(keyColor);
        g.FillEllipse(keyBrush, 29f, 34f, 6f, 6f);
        g.FillRectangle(keyBrush, 30.5f, 38f, 3f, 6f);

        // Small status dot at bottom-right
        DrawingColor dotColor = isProtectionActive
            ? DrawingColor.FromArgb(255, 16, 185, 129) // Emerald-500
            : DrawingColor.FromArgb(255, 251, 191, 36); // Amber-400
        using var dotRingBrush = new SolidBrush(DrawingColor.FromArgb(255, 15, 23, 42));
        using var dotBrush = new SolidBrush(dotColor);
        g.FillEllipse(dotRingBrush, 45f, 45f, 15f, 15f);
        g.FillEllipse(dotBrush, 47.5f, 47.5f, 10f, 10f);

        return bmp;
    }

    private static GraphicsPath CreateRoundedRectPath(float x, float y, float width, float height, float radius)
    {
        float diameter = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(x, y, diameter, diameter, 180, 90);
        path.AddArc(x + width - diameter, y, diameter, diameter, 270, 90);
        path.AddArc(x + width - diameter, y + height - diameter, diameter, diameter, 0, 90);
        path.AddArc(x, y + height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}
