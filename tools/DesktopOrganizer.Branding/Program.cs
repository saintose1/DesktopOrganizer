using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
    private static readonly int[] Sizes = [16, 20, 24, 32, 48, 64, 128, 256];

    [STAThread]
    private static void Main(string[] args)
    {
        var directory = Path.GetFullPath(args.Length == 1 ? args[0] : "src/DesktopOrganizer.App/Assets/Branding");
        Directory.CreateDirectory(directory);
        var main = Sizes.Select(size => Render(size, dc => DrawApplication(dc, size))).ToArray();
        var tray = Sizes.Select(size => Render(size, dc => DrawTrayBadge(dc, size))).ToArray();
        WriteIcon(Path.Combine(directory, "application.ico"), main);
        WriteIcon(Path.Combine(directory, "tray.ico"), tray);
        File.WriteAllBytes(Path.Combine(directory, "tray-preview.png"), tray[5]);
        File.WriteAllBytes(Path.Combine(directory, "application-preview.png"), main[^1]);
        Console.WriteLine("Generated application.ico / tray.ico: " + string.Join(", ", Sizes));
    }

    private static byte[] Render(int size, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) { dc.PushTransform(new ScaleTransform(size / 64.0, size / 64.0)); draw(dc); dc.Pop(); }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }

    /// <summary>
    /// Neutral Graphite Application Icon (EXE, desktop shortcut, taskbar, window, installer).
    /// Architectural 3-Fence mark inside a refined matte deep-graphite squircle tile.
    /// </summary>
    private static void DrawApplication(DrawingContext dc, int size)
    {
        var small = size <= 24;
        var tileRect = small ? new Rect(2, 2, 60, 60) : new Rect(2.5, 2.5, 59, 59);
        var tileRadius = small ? 11 : 13;

        // Subtle single-neutral vertical depth (no hue gradient, no glow)
        var tileFill = new LinearGradientBrush(
            Color.FromRgb(0x21, 0x21, 0x25),
            Color.FromRgb(0x11, 0x11, 0x14),
            new Point(0.5, 0), new Point(0.5, 1));
        var rimBrush = new LinearGradientBrush(
            Color.FromRgb(0x3F, 0x3F, 0x47),
            Color.FromRgb(0x23, 0x23, 0x29),
            new Point(0.5, 0), new Point(0.5, 1));

        dc.DrawRoundedRectangle(tileFill, new Pen(rimBrush, small ? 2.4 : 1.25), tileRect, tileRadius, tileRadius);

        // Signature 3-Fence asymmetric grid mark (crisp architectural proportions, sharp nested radii)
        var bright = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF5));
        var muted  = new SolidColorBrush(Color.FromRgb(0x7C, 0x7C, 0x86));

        var pad = small ? 13.0 : 14.0;
        var gap = small ? 5.0 : 4.2;
        var inner = 64.0 - pad * 2;
        var colW = (inner - gap) / 2.0;
        var rowH = (inner - gap) / 2.0;
        var r = small ? 2.6 : 3.0;

        // Left tall Fence
        dc.DrawRoundedRectangle(bright, null, new Rect(pad, pad, colW, inner), r, r);
        // Top-right secondary Fence (architectural mid-graphite step)
        dc.DrawRoundedRectangle(muted, null, new Rect(pad + colW + gap, pad, colW, rowH), r, r);
        // Bottom-right Fence (crisp off-white)
        dc.DrawRoundedRectangle(bright, null, new Rect(pad + colW + gap, pad + rowH + gap, colW, rowH), r, r);
    }

    /// <summary>
    /// Primary Tray Icon (Option A — Compact Graphite Badge):
    /// Crisp rounded dark graphite badge with refined neutral rim & bold bright 3-Fence glyph.
    /// Reads cleanly on both dark (#1C1C1F) and light (#F3F3F6) Windows 11 taskbars.
    /// </summary>
    private static void DrawTrayBadge(DrawingContext dc, int size)
    {
        var small = size <= 24;
        var rect = small ? new Rect(2, 2, 60, 60) : new Rect(2.5, 2.5, 59, 59);
        var radius = small ? 12 : 13;
        var fill = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x1A));
        var rim = new SolidColorBrush(Color.FromRgb(0x56, 0x56, 0x60));
        dc.DrawRoundedRectangle(fill, new Pen(rim, small ? 3.2 : 1.75), rect, radius, radius);

        var bright = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF7));
        var muted  = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x94));

        var pad = small ? 13.0 : 14.0;
        var gap = small ? 5.5 : 4.5;
        var inner = 64.0 - pad * 2;
        var colW = (inner - gap) / 2.0;
        var rowH = (inner - gap) / 2.0;
        var r = small ? 2.4 : 2.8;

        dc.DrawRoundedRectangle(bright, null, new Rect(pad, pad, colW, inner), r, r);
        dc.DrawRoundedRectangle(muted, null, new Rect(pad + colW + gap, pad, colW, rowH), r, r);
        dc.DrawRoundedRectangle(bright, null, new Rect(pad + colW + gap, pad + rowH + gap, colW, rowH), r, r);
    }

    private static void WriteIcon(string path, byte[][] images)
    {
        using var stream = File.Create(path); using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)Sizes.Length);
        var offset = 6 + Sizes.Length * 16;
        for (var i = 0; i < Sizes.Length; i++)
        {
            writer.Write((byte)(Sizes[i] == 256 ? 0 : Sizes[i])); writer.Write((byte)(Sizes[i] == 256 ? 0 : Sizes[i]));
            writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1); writer.Write((ushort)32);
            writer.Write(images[i].Length); writer.Write(offset); offset += images[i].Length;
        }
        foreach (var image in images) writer.Write(image);
    }
}
