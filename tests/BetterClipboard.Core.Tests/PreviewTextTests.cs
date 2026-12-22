using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

/// <summary>The words the app puts into a preview are translated; the same words in a copied text are not.</summary>
[Collection(InterfaceLanguage.Name)]
public sealed class PreviewTextTests : IDisposable
{
    private static readonly string[] Text = [ClipFormatNames.UnicodeText];
    private static readonly string[] Files = [ClipFormatNames.HDrop];
    private static readonly string AllNames = string.Join('\n', Enumerable.Range(1, ContentClassifier.PreviewMaxFiles).Select(i => $"file{i}.txt"));

    public static TheoryData<ClipKind, string, string[]> Copied => new()
    {
        { ClipKind.Text, "Image · 1 × 1", Text },
        { ClipKind.Text, "Formatted content", Text },
        { ClipKind.RichText, "Formatted content", [ClipFormatNames.UnicodeText, ClipFormatNames.Html] },
        { ClipKind.Text, "a\nb\nc\nd\ne\n+3 more", Text },
        { ClipKind.Text, "(whitespace · 3 chars) is what the card said", Text },
        { ClipKind.Link, "(whitespace · 3 chars)", Text },
        { ClipKind.Files, "a.txt\nb.txt", Files },
        { ClipKind.Files, AllNames + "\nfile41.txt", Files },
        { ClipKind.Files, AllNames + "\nf\n+3 more", Files },
        { ClipKind.Color, "#3366FF", Text },
    };

    public void Dispose() => UiText.Language = UiText.EnglishTag;

    [Theory]
    [MemberData(nameof(Copied))]
    public void WhatWasCopied_StaysAsItIs(ClipKind kind, string preview, string[] formats)
    {
        UiText.Language = "zh-Hans";
        Assert.Equal(preview, PreviewText.Display(kind, preview, formats));
    }

    [Fact]
    public void TheAppsOwnWords_AreTranslated()
    {
        var formatted = ContentClassifier.Classify(new ClipCapture { Formats = [new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes("<b>a</b>"))] })!;
        var files = ContentClassifier.DescribeFiles([.. Enumerable.Range(1, ContentClassifier.PreviewMaxFiles + 3).Select(i => $@"C:\file{i}.txt")]);
        UiText.Language = "zh-Hans";

        Assert.Equal("带格式内容", PreviewText.Display(formatted.Kind, formatted.Preview, [ClipFormatNames.Html]));
        Assert.Equal("（全是空白 · 3 个字符）", PreviewText.Display(ClipKind.Text, ContentClassifier.BuildTextPreview("   "), Text));
        Assert.Equal("图片 · 1920 × 1080", PreviewText.Display(ClipKind.Image, ContentClassifier.DescribeImage(1920, 1080), []));
        Assert.Equal("图片", PreviewText.Display(ClipKind.Image, ContentClassifier.DescribeImage(null, null), []));
        Assert.Equal(AllNames + "\n还有 3 项", PreviewText.Display(ClipKind.Files, files, Files));
    }
}
