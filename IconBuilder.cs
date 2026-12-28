using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// Build the Explorer icon from the same artwork as the tray and main window.
internal static class IconBuilder
{
    // Keep the installed app's icon plain. Mark only the installer with a download arrow.
    static void SetupIcon(Graphics g, int size)
    {
        g.ScaleTransform(size / 100f, size / 100f);
        Art.Logo(g, 89, false);
        using (var mint = new SolidBrush(Color.FromArgb(119, 251, 215)))
        using (var ink = new Pen(Color.FromArgb(14, 33, 69), 5f))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(mint, 55, 55, 44, 44);
            ink.StartCap = ink.EndCap = LineCap.Round;
            ink.LineJoin = LineJoin.Round;
            g.DrawLine(ink, 77, 66, 77, 87);
            g.DrawLines(ink, new[] { new Point(68, 78), new Point(77, 87), new Point(86, 78) });
        }
    }

    static void WizardImages(string directory)
    {
        using (var header = new Bitmap(220, 220))
        {
            using (var g = Graphics.FromImage(header))
            {
                g.TranslateTransform(22, 22);
                Art.Logo(g, 176);
            }
            header.Save(Path.Combine(directory, "header.png"), ImageFormat.Png);
        }

        using (var panel = new Bitmap(656, 1256))
        {
            using (var g = Graphics.FromImage(panel))
            using (var background = new LinearGradientBrush(new Rectangle(0, 0, 164, 314),
                Color.FromArgb(12, 18, 33), Color.FromArgb(25, 53, 105), 70f))
            using (var title = new Font("Segoe UI", 26, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var subtitle = new Font("Segoe UI", 9, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var light = new SolidBrush(Color.FromArgb(191, 216, 255)))
            using (var center = new StringFormat { Alignment = StringAlignment.Center })
            {
                g.ScaleTransform(4, 4);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.FillRectangle(background, 0, 0, 164, 314);
                for (int i = 0; i < 22; i++)
                {
                    using (var wave = new Pen(Color.FromArgb(130 - i * 4, 89, 154, 255), 0.7f))
                        g.DrawBezier(wave, -8, 226 + i * 2, 75, 299 + i * 3, 104, 158 + i * 6, 175, 212 + i * 3);
                }
                var state = g.Save();
                g.TranslateTransform(50, 67);
                Art.Logo(g, 64);
                g.Restore(state);
                g.DrawString("Zapret", title, Brushes.White, 82, 138, center);
                g.DrawString("P O R T A B L E", subtitle, light, 82, 173, center);
            }
            panel.Save(Path.Combine(directory, "panel.png"), ImageFormat.Png);
        }
    }

    static void Main(string[] args)
    {
        bool setup = args.Length == 2 && args[1] == "--setup";
        if (setup) WizardImages(Path.GetDirectoryName(Path.GetFullPath(args[0])));
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        using (var writer = new BinaryWriter(File.Open(args[0], FileMode.CreateNew)))
        using (var images = new MemoryStream())
        {
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)sizes.Length);
            foreach (int size in sizes)
            {
                using (var bitmap = new Bitmap(size, size))
                using (var buffer = new MemoryStream())
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        if (setup) SetupIcon(graphics, size);
                        else Art.Logo(graphics, size);
                    }
                    bitmap.Save(buffer, ImageFormat.Png);
                    writer.Write((byte)size);
                    writer.Write((byte)size);
                    writer.Write((short)0);
                    writer.Write((short)1);
                    writer.Write((short)32);
                    writer.Write((int)buffer.Length);
                    writer.Write((int)(6 + sizes.Length * 16 + images.Length));
                    buffer.Position = 0;
                    buffer.CopyTo(images);
                }
            }
            writer.Write(images.ToArray());
        }
    }
}
