using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using BetterClipboard.Windows.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace BetterClipboard.Windows.Tests;

public sealed class PictureTextTests
{
    private static bool HasChinese => PictureText.CreateChineseEngine() is not null;

    private static bool HasLatin => PictureText.CreateLatinEngine() is not null;

    private static bool HasEngine => HasChinese || HasLatin;

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public async Task Recognize_ReadsAnEnglishLine()
    {
        Assert.SkipUnless(HasEngine, "Windows has no text recognition language installed for this user.");
        var text = await PictureText.RecognizeAsync(Fixture("ocr-english.png"), TestContext.Current.CancellationToken);
        Assert.Equal("Quickbrownfoxjumps", Regex.Replace(text, @"\s+", string.Empty));
    }

    [Fact]
    public async Task Recognize_ReadsHelloWithoutDigitLookalikes()
    {
        Assert.SkipUnless(HasLatin, "No English or profile-language text recognition engine is installed on this machine.");
        var text = await PictureText.RecognizeAsync(Fixture("ocr-hello.png"), TestContext.Current.CancellationToken);
        Assert.Equal("HelloWorld", Regex.Replace(text, @"\s+", string.Empty));
    }

    [Fact]
    public async Task Recognize_ReadsAChineseLineWithoutSpaces()
    {
        Assert.SkipUnless(HasChinese, "The Simplified Chinese (zh-Hans-CN) text recognition language is not installed on this machine.");
        var text = await PictureText.RecognizeAsync(Fixture("ocr-chinese.png"), TestContext.Current.CancellationToken);
        Assert.Equal("你好世界剪贴板", text);
    }

    [Fact]
    public async Task Recognize_ReadsBothScriptsOfAMixedPicture()
    {
        Assert.SkipUnless(HasChinese && HasLatin, "Both the Simplified Chinese (zh-Hans-CN) and an English or profile-language text recognition engine must be installed.");
        var text = await PictureText.RecognizeAsync(Fixture("ocr-mixed.png"), TestContext.Current.CancellationToken);
        var lines = text.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Equal("HelloWorld", Regex.Replace(lines[0], @"\s+", string.Empty));
        Assert.Equal("你好世界剪贴板", lines[1]);
    }

    [Fact]
    public async Task Recognize_ScalesDownAPictureThatIsTooLarge()
    {
        Assert.SkipUnless(HasEngine, "Windows has no text recognition language installed for this user.");
        uint width = OcrEngine.MaxImageDimension + 400;
        const uint Height = 120;
        var white = new byte[width * Height * 4];
        Array.Fill(white, (byte)0xFF);
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, Height, 96, 96, white);
        await encoder.FlushAsync();
        stream.Seek(0);
        var buffer = await stream.ReadAsync(new global::Windows.Storage.Streams.Buffer((uint)stream.Size), (uint)stream.Size, InputStreamOptions.None);

        var text = await PictureText.RecognizeAsync(buffer.ToArray(), TestContext.Current.CancellationToken);
        Assert.Equal(string.Empty, text);
    }

    [Fact]
    public async Task Recognize_ThrowsForBytesThatAreNotAPicture()
    {
        Assert.SkipUnless(HasEngine, "Windows has no text recognition language installed for this user.");
        await Assert.ThrowsAnyAsync<Exception>(() => PictureText.RecognizeAsync([1, 2, 3], TestContext.Current.CancellationToken));
    }
}
