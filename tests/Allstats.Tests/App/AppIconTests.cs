using Allstats.App.Infrastructure;

namespace Allstats.Tests.App;

public class AppIconTests
{
    private static byte Alpha(byte[] bgra, int size, int x, int y) => bgra[((y * size) + x) * 4 + 3];

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(256)]
    public void Paint_fills_the_square_and_leaves_the_corners_clear(int size)
    {
        byte[] pixels = AppIconPainter.Paint(size);

        Assert.Equal(size * size * 4, pixels.Length);
        Assert.Equal(0, Alpha(pixels, size, 0, 0));
        Assert.Equal(0, Alpha(pixels, size, size - 1, size - 1));
        Assert.Equal(255, Alpha(pixels, size, size / 2, size / 2));
    }

    [Fact]
    public void Paint_is_black_white_and_grey_without_alert()
    {
        byte[] pixels = AppIconPainter.Paint(64);

        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] == 255)
            {
                // Cool greys (#8A9099 at most 15 apart) are fine; the red dot is over 100 apart.
                Assert.True(Math.Abs(pixels[i + 2] - pixels[i]) <= 16, $"pixel {i / 4} is coloured");
            }
        }
    }

    [Fact]
    public void Alert_adds_a_red_dot_in_the_top_right_corner()
    {
        const int Size = 32;
        byte[] plain = AppIconPainter.Paint(Size);
        byte[] alert = AppIconPainter.Paint(Size, alert: true);

        int i = ((7 * Size) + (Size - 8)) * 4;
        Assert.True(alert[i + 2] > 200 && alert[i + 1] < 140, "no red dot");
        Assert.NotEqual(plain[i + 2] - plain[i + 1], alert[i + 2] - alert[i + 1]);
        Assert.Equal(AppIconPainter.Paint(Size, alert: true), alert);
    }

    [Fact]
    public void Ico_file_lists_every_size_with_its_bitmap()
    {
        int[] sizes = AppIconPainter.IconSizes;
        byte[] ico = AppIconFile.Create(sizes);
        using var reader = new BinaryReader(new MemoryStream(ico));

        Assert.Equal(0, reader.ReadUInt16());
        Assert.Equal(1, reader.ReadUInt16());
        Assert.Equal(sizes.Length, reader.ReadUInt16());

        int end = 6 + (16 * sizes.Length);
        foreach (int size in sizes)
        {
            Assert.Equal(size >= 256 ? 0 : size, reader.ReadByte());
            Assert.Equal(size >= 256 ? 0 : size, reader.ReadByte());
            reader.ReadBytes(4);
            Assert.Equal(32, reader.ReadUInt16());
            int length = reader.ReadInt32();
            int offset = reader.ReadInt32();
            Assert.Equal(end, offset);
            end += length;

            Assert.Equal(40, BitConverter.ToInt32(ico, offset));
            Assert.Equal(size, BitConverter.ToInt32(ico, offset + 4));
            Assert.Equal(size * 2, BitConverter.ToInt32(ico, offset + 8));
            Assert.Equal(40 + (size * size * 4) + ((size + 31) / 32 * 4 * size), length);
        }

        Assert.Equal(ico.Length, end);
    }

    [Fact]
    public void Windows_reads_the_tray_icon_and_the_window_icon()
    {
        using System.Drawing.Icon tray = AppIcon.CreateIcon(16, alert: true);
        Assert.Equal(16, tray.Width);

        System.Windows.Media.Imaging.BitmapSource window = AppIcon.CreateImage();
        Assert.True(window.IsFrozen);
        Assert.True(window.PixelWidth >= 16);
    }
}
