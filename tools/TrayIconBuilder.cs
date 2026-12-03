using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class TrayIconBuilder
{
    public static int Main(string[] args)
    {
        int[] sizes = { 16, 20, 24, 32, 48, 64, 128, 256 };
        var frames = new byte[sizes.Length][];
        for (int index = 0; index < sizes.Length; index++)
        {
            using (var bitmap = DrawClock(sizes[index]))
            {
                frames[index] = CreateFrame(bitmap);
                if (sizes[index] == 16 && args.Length > 1) bitmap.Save(args[1], ImageFormat.Png);
            }
        }
        using (var writer = new BinaryWriter(File.Create(args[0])))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int index = 0; index < sizes.Length; index++)
            {
                writer.Write((byte)(sizes[index] == 256 ? 0 : sizes[index]));
                writer.Write((byte)(sizes[index] == 256 ? 0 : sizes[index]));
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(frames[index].Length);
                writer.Write(offset);
                offset += frames[index].Length;
            }
            foreach (byte[] frame in frames) writer.Write(frame);
        }
        return 0;
    }

    private static Bitmap DrawClock(int size)
    {
        var canvas = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(canvas))
        using (var tile = new SolidBrush(Color.FromArgb(31, 41, 57)))
        using (var dial = new Pen(Color.FromArgb(131, 211, 249), 2.65f))
        using (var hands = new Pen(Color.FromArgb(252, 252, 255), 2.45f))
        using (var accent = new SolidBrush(Color.FromArgb(255, 208, 125)))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 32f, size / 32f);
            using (var outline = new GraphicsPath())
            {
                outline.AddArc(1, 1, 13, 13, 180, 90);
                outline.AddArc(18, 1, 13, 13, 270, 90);
                outline.AddArc(18, 18, 13, 13, 0, 90);
                outline.AddArc(1, 18, 13, 13, 90, 90);
                outline.CloseFigure();
                graphics.FillPath(tile, outline);
            }
            graphics.DrawEllipse(dial, 6.3f, 7.7f, 19.4f, 19.4f);
            graphics.FillRectangle(accent, 13.1f, 3.4f, 5.8f, 2.5f);
            hands.StartCap = hands.EndCap = LineCap.Round;
            hands.LineJoin = LineJoin.Round;
            graphics.DrawLines(hands, new[] {
                new PointF(16, 11.7f), new PointF(16, 17.5f), new PointF(20.2f, 17.5f)
            });
        }
        return canvas;
    }

    private static byte[] CreateFrame(Bitmap bitmap)
    {
        int size = bitmap.Width;
        int maskStride = ((size + 31) / 32) * 4;
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(40);
            writer.Write(size);
            writer.Write(size * 2);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write(size * (size * 4 + maskStride));
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);

            for (int y = size - 1; y >= 0; y--)
                for (int x = 0; x < size; x++)
                {
                    Color color = bitmap.GetPixel(x, y);
                    writer.Write(color.B);
                    writer.Write(color.G);
                    writer.Write(color.R);
                    writer.Write(color.A);
                }

            for (int y = size - 1; y >= 0; y--)
            {
                byte[] mask = new byte[maskStride];
                for (int x = 0; x < size; x++)
                    if (bitmap.GetPixel(x, y).A == 0) mask[x / 8] |= (byte)(0x80 >> (x % 8));
                writer.Write(mask);
            }
            return stream.ToArray();
        }
    }
}
