// The app icon, drawn by code so the repository holds no binary asset. The same file is compiled twice:
// - into the app (ALLSTATS_APP is defined), for the taskbar, Alt+Tab and the tray at run time;
// - by the build, through RoslynCodeTaskFactory (see Allstats.App.csproj), as the WriteAppIcon task that writes
//   obj\allstats.ico, which the compiler embeds in the .exe for Explorer, the Start menu and the shortcuts.
// The build compiles it against netstandard 2.0 with no implicit usings, hence the block namespace, the explicit usings
// and plain arrays: no newer API, no System.Drawing.
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
#if !ALLSTATS_APP
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
#endif

namespace Allstats.App.Infrastructure
{
    /// <summary>
    /// Paints the icon: a black rounded square with an isometric mesh whose wave lines (grey, the middle one white) shed
    /// grains of sand onto a dotted floor. Black, white and grey only; the alert variant adds a red dot. Small sizes drop
    /// the fine detail (grid, floor, grains) and keep three thicker lines.
    /// </summary>
    internal static class AppIconPainter
    {
        private const double Design = 128;

        private static readonly Rgb Background = new Rgb(0x08, 0x09, 0x0B);
        private static readonly Rgb Border = new Rgb(0x2A, 0x2D, 0x33);
        private static readonly Rgb SmallBorder = new Rgb(0x3A, 0x3E, 0x45);
        private static readonly Rgb Grid = new Rgb(0x2A, 0x2D, 0x33);
        private static readonly Rgb Floor = new Rgb(0x4A, 0x4F, 0x57);
        private static readonly Rgb Sand = new Rgb(0x8A, 0x90, 0x99);
        private static readonly Rgb Line = new Rgb(0x9A, 0xA0, 0xA8);
        private static readonly Rgb Crest = new Rgb(0xFF, 0xFF, 0xFF);
        private static readonly Rgb Alert = new Rgb(0xF8, 0x71, 0x71);

        // The five wave lines of the mesh, back to front, as cubic BÃ©ziers (start, control, control, end) in a 128 grid.
        private static readonly double[][] Waves =
        {
            new[] { 19, 66.8, 35.7, 46.6, 52.3, 53.5, 69, 38.8 },
            new[] { 29, 72.4, 45.7, 34.6, 62.3, 67.9, 79, 44.4 },
            new[] { 39, 78.0, 55.7, 33.5, 72.3, 76.9, 89, 50.0 },
            new[] { 49, 83.6, 65.7, 45.8, 82.3, 79.1, 99, 55.6 },
            new[] { 59, 89.2, 75.7, 69.0, 92.3, 75.9, 109, 61.2 },
        };

        /// <summary>The sizes stored in the .ico, smallest first.</summary>
        public static readonly int[] IconSizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

        /// <summary>Paints one size as top-down BGRA pixels with straight (not premultiplied) alpha.</summary>
        public static byte[] Paint(int size, bool alert = false)
        {
            if (size < 8 || size > 1024)
            {
                throw new ArgumentOutOfRangeException(nameof(size));
            }

            var canvas = new Canvas(size);
            double s = size / Design;

            // The square, with a hairline edge so it still shows on a dark taskbar.
            double border = Math.Max(2 * s, 1);
            canvas.RoundedSquare(2 * s, 28 * s, border, Background, size < 32 ? SmallBorder : Border);

            if (size >= 32)
            {
                // From 48 px the whole drawing; at 32 and 40 a little larger, with fewer grains.
                var m = new Mapper(s, size >= 48 ? 1.0 : 1.1);
                double grid = Math.Max(1.5 * s, 0.6);
                canvas.Stroke(m.Points(14, 64, 64, 36, 114, 64, 64, 92, 14, 64), grid, Grid);
                canvas.Stroke(m.Points(26.5, 57, 76.5, 85), grid, Grid);
                canvas.Stroke(m.Points(39, 50, 89, 78), grid, Grid);
                canvas.Stroke(m.Points(51.5, 43, 101.5, 71), grid, Grid);

                double gap = Math.Max(4 * s, 2.2);
                double dot = Math.Max(1 * s, 0.5);
                canvas.Dots(m.Points(14, 84, 64, 56, 114, 84, 64, 112, 14, 84), gap, dot, Floor);

                // Grains falling from the mesh: x, top, bottom of each column.
                double grain = Math.Max(0.8 * s, 0.45);
                double fall = Math.Max(4 * s, 2.4);
                double[] falls = size >= 48
                    ? new double[] { 50, 70, 104, 58, 66, 110, 66, 64, 112, 74, 66, 108, 82, 62, 102, 90, 58, 96 }
                    : new double[] { 54, 70, 106, 70, 66, 110, 86, 60, 100 };
                for (int i = 0; i < falls.Length; i += 3)
                {
                    canvas.Dots(m.Points(falls[i], falls[i + 1], falls[i], falls[i + 2]), fall, grain, Sand);
                }

                double width = Math.Max(2.5 * s, 0.9);
                for (int i = 0; i < Waves.Length; i++)
                {
                    canvas.Stroke(m.Bezier(Waves[i]), width, Line);
                }

                canvas.Stroke(m.Bezier(Waves[2]), Math.Max(4 * s, 1.3), Crest);
            }
            else
            {
                // Too small for grains: the crest and two lines, drawn larger and thicker.
                var m = new Mapper(s, 1.15);
                canvas.Stroke(m.Bezier(Waves[0]), Math.Max(2.5 * s, 1.0), Line);
                canvas.Stroke(m.Bezier(Waves[4]), Math.Max(2.5 * s, 1.0), Line);
                canvas.Stroke(m.Bezier(Waves[2]), Math.Max(4 * s, 1.5), Crest);
            }

            if (alert)
            {
                double r = size * 0.21;
                double cx = size - r - (size * 0.01);
                double cy = r + (size * 0.01);
                canvas.Disc(cx, cy, r + (size * 0.06), Background);
                canvas.Disc(cx, cy, r, Alert);
            }

            return canvas.ToBgra();
        }

        /// <summary>Maps the 128 design grid to pixels, zoomed around the middle of the mesh.</summary>
        private struct Mapper
        {
            private const double CenterX = 64;
            private const double CenterY = 64;
            private readonly double _scale;
            private readonly double _zoom;

            public Mapper(double scale, double zoom)
            {
                _scale = scale;
                _zoom = zoom;
            }

            public double[] Points(params double[] points)
            {
                var result = new double[points.Length];
                for (int i = 0; i + 1 < points.Length; i += 2)
                {
                    result[i] = X(points[i]);
                    result[i + 1] = Y(points[i + 1]);
                }

                return result;
            }

            public double[] Bezier(double[] c)
            {
                const int Steps = 32;
                var points = new double[(Steps + 1) * 2];
                for (int i = 0; i <= Steps; i++)
                {
                    double t = (double)i / Steps;
                    double u = 1 - t;
                    double a = u * u * u;
                    double b = 3 * u * u * t;
                    double d = 3 * u * t * t;
                    double e = t * t * t;
                    points[i * 2] = X((a * c[0]) + (b * c[2]) + (d * c[4]) + (e * c[6]));
                    points[(i * 2) + 1] = Y((a * c[1]) + (b * c[3]) + (d * c[5]) + (e * c[7]));
                }

                return points;
            }

            private double X(double x) => (((x - CenterX) * _zoom) + CenterX) * _scale;

            private double Y(double y) => (((y - CenterY) * _zoom) + CenterY) * _scale;
        }

        private struct Rgb
        {
            public Rgb(byte r, byte g, byte b)
            {
                R = r / 255.0;
                G = g / 255.0;
                B = b / 255.0;
            }

            public double R { get; }

            public double G { get; }

            public double B { get; }
        }

        /// <summary>A float RGBA buffer with anti-aliased shapes measured by distance from each pixel centre.</summary>
        private sealed class Canvas
        {
            private readonly int _size;
            private readonly double[] _r;
            private readonly double[] _g;
            private readonly double[] _b;
            private readonly double[] _a;

            public Canvas(int size)
            {
                _size = size;
                _r = new double[size * size];
                _g = new double[size * size];
                _b = new double[size * size];
                _a = new double[size * size];
            }

            public void RoundedSquare(double inset, double radius, double border, Rgb fill, Rgb edge)
            {
                double c = _size / 2.0;
                double half = c - inset;
                for (int y = 0; y < _size; y++)
                {
                    for (int x = 0; x < _size; x++)
                    {
                        double qx = Math.Abs(x + 0.5 - c) - (half - radius);
                        double qy = Math.Abs(y + 0.5 - c) - (half - radius);
                        double outside = Math.Sqrt((Math.Max(qx, 0) * Math.Max(qx, 0)) + (Math.Max(qy, 0) * Math.Max(qy, 0)));
                        double d = outside + Math.Min(Math.Max(qx, qy), 0) - radius;
                        Blend(x, y, fill, Clamp(0.5 - d));
                        Blend(x, y, edge, Clamp((border / 2) + 0.5 - Math.Abs(d + (border / 2))) * Clamp(0.5 - d));
                    }
                }
            }

            /// <summary>Strokes a polyline (x, y pairs) with round ends, blending each pixel once.</summary>
            public void Stroke(double[] points, double width, Rgb color)
            {
                double half = width / 2;
                Bounds(points, half + 1, out int x0, out int y0, out int x1, out int y1);
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        double px = x + 0.5;
                        double py = y + 0.5;
                        double d = double.MaxValue;
                        for (int i = 0; i + 3 < points.Length; i += 2)
                        {
                            d = Math.Min(d, Segment(px, py, points[i], points[i + 1], points[i + 2], points[i + 3]));
                        }

                        Blend(x, y, color, Coverage(d, half));
                    }
                }
            }

            /// <summary>Places round dots every <paramref name="gap"/> pixels along a polyline.</summary>
            public void Dots(double[] points, double gap, double radius, Rgb color)
            {
                double carry = 0;
                for (int i = 0; i + 3 < points.Length; i += 2)
                {
                    double dx = points[i + 2] - points[i];
                    double dy = points[i + 3] - points[i + 1];
                    double length = Math.Sqrt((dx * dx) + (dy * dy));
                    double at = carry;
                    while (at <= length)
                    {
                        Disc(points[i] + (dx * at / length), points[i + 1] + (dy * at / length), radius, color);
                        at += gap;
                    }

                    carry = at - length;
                }
            }

            public void Disc(double cx, double cy, double radius, Rgb color)
            {
                Bounds(new[] { cx, cy }, radius + 1, out int x0, out int y0, out int x1, out int y1);
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        double dx = x + 0.5 - cx;
                        double dy = y + 0.5 - cy;
                        Blend(x, y, color, Coverage(Math.Sqrt((dx * dx) + (dy * dy)), radius));
                    }
                }
            }

            public byte[] ToBgra()
            {
                var pixels = new byte[_size * _size * 4];
                for (int i = 0; i < _a.Length; i++)
                {
                    pixels[i * 4] = ToByte(_b[i]);
                    pixels[(i * 4) + 1] = ToByte(_g[i]);
                    pixels[(i * 4) + 2] = ToByte(_r[i]);
                    pixels[(i * 4) + 3] = ToByte(_a[i]);
                }

                return pixels;
            }

            // A shape of half-width h at distance d: a full pixel inside, a ramp over the edge pixel. Shapes thinner than a
            // pixel fade instead of thinning, so a hairline stays a hairline.
            private static double Coverage(double d, double h)
            {
                return h >= 0.5 ? Clamp(h + 0.5 - d) : Clamp(1 - d) * 2 * h;
            }

            private static double Segment(double px, double py, double ax, double ay, double bx, double by)
            {
                double vx = bx - ax;
                double vy = by - ay;
                double lengthSquared = (vx * vx) + (vy * vy);
                double t = lengthSquared == 0 ? 0 : Clamp((((px - ax) * vx) + ((py - ay) * vy)) / lengthSquared);
                double dx = px - (ax + (t * vx));
                double dy = py - (ay + (t * vy));
                return Math.Sqrt((dx * dx) + (dy * dy));
            }

            private void Bounds(double[] points, double pad, out int x0, out int y0, out int x1, out int y1)
            {
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                for (int i = 0; i + 1 < points.Length; i += 2)
                {
                    minX = Math.Min(minX, points[i]);
                    maxX = Math.Max(maxX, points[i]);
                    minY = Math.Min(minY, points[i + 1]);
                    maxY = Math.Max(maxY, points[i + 1]);
                }

                x0 = Math.Max(0, (int)Math.Floor(minX - pad));
                y0 = Math.Max(0, (int)Math.Floor(minY - pad));
                x1 = Math.Min(_size - 1, (int)Math.Ceiling(maxX + pad));
                y1 = Math.Min(_size - 1, (int)Math.Ceiling(maxY + pad));
            }

            private void Blend(int x, int y, Rgb color, double alpha)
            {
                if (alpha <= 0)
                {
                    return;
                }

                int i = (y * _size) + x;
                double keep = _a[i] * (1 - alpha);
                double a = alpha + keep;
                _r[i] = ((color.R * alpha) + (_r[i] * keep)) / a;
                _g[i] = ((color.G * alpha) + (_g[i] * keep)) / a;
                _b[i] = ((color.B * alpha) + (_b[i] * keep)) / a;
                _a[i] = a;
            }

            private static double Clamp(double value)
            {
                return value < 0 ? 0 : value > 1 ? 1 : value;
            }

            private static byte ToByte(double value)
            {
                return (byte)Math.Round(Clamp(value) * 255);
            }
        }
    }

    /// <summary>Writes a Windows .ico: one 32-bit BMP image per size, with straight alpha and an empty AND mask.</summary>
    internal static class AppIconFile
    {
        /// <summary>The .ico bytes for the given sizes, each painted by <see cref="AppIconPainter"/>.</summary>
        public static byte[] Create(IReadOnlyList<int> sizes, bool alert = false)
        {
            var images = new List<byte[]>();
            foreach (int size in sizes)
            {
                images.Add(Bitmap(size, AppIconPainter.Paint(size, alert)));
            }

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Count);
            int offset = 6 + (16 * sizes.Count);
            for (int i = 0; i < sizes.Count; i++)
            {
                byte side = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
                writer.Write(side);
                writer.Write(side);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }

            foreach (byte[] image in images)
            {
                writer.Write(image);
            }

            writer.Flush();
            return stream.ToArray();
        }

        private static byte[] Bitmap(int size, byte[] bgra)
        {
            int maskStride = ((size + 31) / 32) * 4;
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(40);
            writer.Write(size);
            writer.Write(size * 2);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write((size * size * 4) + (maskStride * size));
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);

            // BMP rows go bottom-up.
            for (int y = size - 1; y >= 0; y--)
            {
                writer.Write(bgra, y * size * 4, size * 4);
            }

            writer.Write(new byte[maskStride * size]);
            writer.Flush();
            return stream.ToArray();
        }
    }

#if !ALLSTATS_APP
    /// <summary>The build task that writes the icon embedded in the .exe (see Allstats.App.csproj).</summary>
    public sealed class WriteAppIcon : Task
    {
        /// <summary>Where to write the .ico.</summary>
        [Required]
        public string OutputPath { get; set; } = string.Empty;

        /// <inheritdoc />
        public override bool Execute()
        {
            string? folder = Path.GetDirectoryName(Path.GetFullPath(OutputPath));
            if (folder != null)
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllBytes(OutputPath, AppIconFile.Create(AppIconPainter.IconSizes));
            return true;
        }
    }
#endif
}
