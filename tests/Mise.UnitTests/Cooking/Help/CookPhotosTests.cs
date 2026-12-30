using System.Text;
using Foyer.Tests;
using Mise.Server.Cooking.Help;
using SkiaSharp;

namespace Mise.UnitTests.Cooking.Help;

public class CookPhotosTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<CookedPhoto> MakeAsync(byte[] file, int side = 1280)
    {
        var (photo, problem) = await CookPhotos.ReadAsync(file, side, Ct);
        Assert.Null(problem);
        return photo!;
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public async Task Any_of_the_three_becomes_a_smaller_jpeg(SKEncodedImageFormat format)
    {
        var photo = await MakeAsync(TestPhotos.Dough(3000, 2000, format));
        Assert.Equal((1280, 853), (photo.Width, photo.Height));
        using var read = SKBitmap.Decode(photo.Jpeg);
        Assert.Equal((1280, 853), (read.Width, read.Height));
        Assert.Equal([0xFF, 0xD8, 0xFF], photo.Jpeg[..3]);
    }

    [Fact]
    public async Task A_small_one_isnt_made_larger() => Assert.Equal((200, 100), await MakeAsync(TestPhotos.Dough(200, 100)) is var p ? (p.Width, p.Height) : default);

    [Fact]
    public async Task Where_when_and_what_took_it_stay_behind()
    {
        var taken = TestPhotos.WithPlace(TestPhotos.Dough());
        Assert.Contains(TestPhotos.Phone, Encoding.Latin1.GetString(taken), StringComparison.Ordinal);
        Assert.Contains((byte)0xE1, TestPhotos.Segments(taken));

        var photo = await MakeAsync(taken);
        var text = Encoding.Latin1.GetString(photo.Jpeg);
        foreach (var gone in new[] { TestPhotos.Phone, "Exif", "2026:12:30", "ICC_PROFILE", "http" }) Assert.DoesNotContain(gone, text, StringComparison.Ordinal);
        // Not one segment that could say anything: no APP1 to APP15, and no comment.
        Assert.DoesNotContain(TestPhotos.Segments(photo.Jpeg), s => s is (>= 0xE1 and <= 0xEF) or 0xFE);
    }

    /// <summary>Where the red corner ends up, for each way a camera can be held.</summary>
    [Theory]
    [InlineData(1, false, false, false)]
    [InlineData(2, false, true, false)]
    [InlineData(3, false, true, true)]
    [InlineData(4, false, false, true)]
    [InlineData(5, true, false, false)]
    [InlineData(6, true, true, false)]
    [InlineData(7, true, true, true)]
    [InlineData(8, true, false, true)]
    public async Task It_comes_out_the_right_way_up(short orientation, bool turned, bool right, bool bottom)
    {
        var photo = await MakeAsync(TestPhotos.WithPlace(TestPhotos.Dough(1600, 1200), orientation), 800);
        Assert.Equal(turned ? (600, 800) : (800, 600), (photo.Width, photo.Height));
        using var read = SKBitmap.Decode(photo.Jpeg);
        var corner = read.GetPixel(right ? photo.Width - 10 : 10, bottom ? photo.Height - 10 : 10);
        Assert.True(corner.Red > 200 && corner.Green < 80, $"{corner}");
    }

    [Fact]
    public async Task What_isnt_a_photo_is_said_plainly_and_nothing_large_is_unpacked()
    {
        var bomb = TestPhotos.Bomb();
        Assert.True(bomb.Length < 2000);
        var before = GC.GetTotalAllocatedBytes();
        Assert.Equal((null, CookPhotos.TooManyPixels), await CookPhotos.ReadAsync(bomb, 1280, Ct));
        Assert.True(GC.GetTotalAllocatedBytes() - before < 5_000_000);

        foreach (var not in new[] { "MZ not a photo at all"u8.ToArray(), "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), "%PDF-1.7"u8.ToArray(), [], [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 1, 2, 3], TestPhotos.Dough()[..4000] })
            Assert.Equal((null, CookPhotos.NotAPhoto), await CookPhotos.ReadAsync(not, 1280, Ct));
        Assert.Equal((null, CookPhotos.Heic), await CookPhotos.ReadAsync(TestPhotos.Heic(), 1280, Ct));
    }
}
