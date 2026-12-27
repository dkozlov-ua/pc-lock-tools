using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PcLockTools.Services
{
    /// <summary>What PC lock tools is doing, as the tray icon shows it.</summary>
    public enum LockState
    {
        Off,
        On,
        /// <summary>On, but something keeps it from working as it should.</summary>
        Attention,
    }

    /// <summary>
    /// Draws the tray icon: a rounded tile with a padlock, closed or open. Drawn at run time, at each
    /// size from the same geometry so the 16 px one stays sharp, and packed as an .ico of 32-bit
    /// DIBs, which System.Drawing.Icon (what the tray takes) reads. scripts\New-AppIcon.ps1
    /// draws the app's own icon from the same geometry.
    /// </summary>
    internal static class TrayIconRenderer
    {
        /// <summary>The padlock's body with its keyhole, on a 16-unit square. F0 (even-odd fill) cuts the keyhole out.</summary>
        private const string BodyPath = "M 4.6,7 H 11.4 C 12.1,7 12.6,7.5 12.6,8.2 V 12.6 C 12.6,13.3 12.1,13.8 11.4,13.8 H 4.6 C 3.9,13.8 3.4,13.3 3.4,12.6 V 8.2 C 3.4,7.5 3.9,7 4.6,7 Z M 7.2,9.2 V 11.6 H 8.8 V 9.2 Z";

        /// <summary>The closed padlock. New-AppIcon.ps1 repeats it: TrayIconTests pins the two.</summary>
        internal const string ClosedPath = "F0 M 4.8,7 V 5.2 C 4.8,3.3 6.1,2 8,2 C 9.9,2 11.2,3.3 11.2,5.2 V 7 H 9.5 V 5.2 C 9.5,4.2 8.9,3.6 8,3.6 C 7.1,3.6 6.5,4.2 6.5,5.2 V 7 Z " + BodyPath;

        /// <summary>The same with its shackle up and out of the body on one side.</summary>
        internal const string OpenPath = "F0 M 4.8,7 V 4.2 C 4.8,2.3 6.1,1 8,1 C 9.9,1 11.2,2.3 11.2,4.2 V 5 H 9.5 V 4.2 C 9.5,3.2 8.9,2.6 8,2.6 C 7.1,2.6 6.5,3.2 6.5,4.2 V 7 Z " + BodyPath;

        private static readonly Geometry Closed = Freeze(Geometry.Parse(ClosedPath));
        private static readonly Geometry Open = Freeze(Geometry.Parse(OpenPath));

        private static (Color Tile, Brush Glyph, Geometry Lock) Look(LockState state) => state switch
        {
            LockState.On => (Color.FromRgb(0x4F, 0x46, 0xE5), Brushes.White, Closed),
            LockState.Off => (Color.FromRgb(0x64, 0x74, 0x8B), Brushes.White, Open),
            _ => (Color.FromRgb(0xF5, 0x9E, 0x0B), Brushes.Black, Closed),
        };

        /// <summary>The icon at <paramref name="size"/> px (and the sizes around it, for the shell to pick from).</summary>
        public static System.Drawing.Icon CreateIcon(LockState state, int size)
        {
            byte[] ico = RenderIco(state, [16, 20, 24, 32, 40, 48, 64, size]);
            using var stream = new MemoryStream(ico);
            return new System.Drawing.Icon(stream, size, size);
        }

        /// <summary>The tile at <paramref name="size"/> px, straight-alpha BGRA.</summary>
        public static BitmapSource Render(LockState state, int size)
        {
            var (tile, glyph, padlock) = Look(state);
            var fill = Freeze(new SolidColorBrush(tile));

            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                double radius = size * 0.22;
                dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, size, size), radius, radius);
                dc.PushTransform(new ScaleTransform(size / 16.0, size / 16.0));
                dc.DrawGeometry(glyph, null, padlock);
                dc.Pop();
            }

            var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var straight = new FormatConvertedBitmap(target, PixelFormats.Bgra32, null, 0);
            straight.Freeze();
            return straight;
        }

        /// <summary>An .ico holding the tile at each of <paramref name="sizes"/>, as 32-bit DIBs.</summary>
        public static byte[] RenderIco(LockState state, IEnumerable<int> sizes)
        {
            var images = new List<(int Size, byte[] Dib)>();
            var seen = new HashSet<int>();
            foreach (int size in sizes)
            {
                if (size is < 1 or > 255 || !seen.Add(size)) continue;
                images.Add((size, Dib(Render(state, size))));
            }

            using var ico = new MemoryStream();
            using var writer = new BinaryWriter(ico);
            writer.Write((ushort)0); // reserved
            writer.Write((ushort)1); // icon
            writer.Write((ushort)images.Count);
            int offset = 6 + 16 * images.Count;
            foreach (var (size, dib) in images)
            {
                writer.Write((byte)size);
                writer.Write((byte)size);
                writer.Write((byte)0);   // palette
                writer.Write((byte)0);   // reserved
                writer.Write((ushort)1); // planes
                writer.Write((ushort)32);
                writer.Write(dib.Length);
                writer.Write(offset);
                offset += dib.Length;
            }
            foreach (var (_, dib) in images) writer.Write(dib);
            writer.Flush();
            return ico.ToArray();
        }

        /// <summary>BITMAPINFOHEADER, the pixels bottom-up, and an empty AND mask (the alpha says it all).</summary>
        private static byte[] Dib(BitmapSource image)
        {
            int size = image.PixelWidth;
            int stride = size * 4;
            var pixels = new byte[stride * size];
            image.CopyPixels(pixels, stride, 0);
            int maskStride = (size + 31) / 32 * 4;

            using var dib = new MemoryStream();
            using var writer = new BinaryWriter(dib);
            writer.Write(40);           // biSize
            writer.Write(size);         // biWidth
            writer.Write(size * 2);     // biHeight: colour and mask
            writer.Write((ushort)1);    // biPlanes
            writer.Write((ushort)32);   // biBitCount
            writer.Write(0);            // BI_RGB
            writer.Write(stride * size + maskStride * size);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            for (int row = size - 1; row >= 0; row--) writer.Write(pixels, row * stride, stride);
            writer.Write(new byte[maskStride * size]);
            writer.Flush();
            return dib.ToArray();
        }

        private static T Freeze<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }
    }
}
