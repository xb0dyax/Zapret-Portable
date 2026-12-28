using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;

// Build the Explorer icon from the same artwork as the tray and main window.
internal static class IconBuilder
{
    static void Main(string[] args)
    {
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
                    using (var graphics = Graphics.FromImage(bitmap)) Art.Logo(graphics, size);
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
