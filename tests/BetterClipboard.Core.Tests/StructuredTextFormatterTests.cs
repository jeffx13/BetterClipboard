using BetterClipboard.Core.TextView;

namespace BetterClipboard.Core.Tests;

public sealed class StructuredTextFormatterTests
{
    private static string Format(string text, TextLanguage language) =>
        StructuredTextFormatter.Format(text, language) ?? throw new InvalidOperationException("declined");

    [Fact]
    public void Json_ReindentsMinified() =>
        Assert.Equal(
            "{\n  \"id\": 4711,\n  \"tags\": [\n    \"a\",\n    \"b\"\n  ],\n  \"none\": {},\n  \"list\": [],\n  \"ok\": true\n}",
            Format("{\"id\":4711,\"tags\":[\"a\",\"b\"],\"none\":{},\"list\":[],\"ok\":true}", TextLanguage.Json));

    [Fact]
    public void Json_KeepsTokensExactly() =>
        Assert.Equal(
            "{\n  \"e\": \"caf\\u00e9 \\\"q\\\" \\/\",\n  \"n\": 1.50E+2,\n  \"neg\": -0\n}",
            Format("{\"e\":\"caf\\u00e9 \\\"q\\\" \\/\",\"n\":1.50E+2,\"neg\":-0}", TextLanguage.Json));

    [Fact]
    public void Json_CommentsAndSeveralValues()
    {
        Assert.Equal(
            "{\n  \"a\": 1, // one\n  // own line\n  \"b\": 2 /* two */\n}",
            Format("{\"a\":1, // one\n// own line\n\"b\":2 /* two */}", TextLanguage.Json));
        Assert.Equal("{\n  \"a\": 1\n}\n{\n  \"a\": 2\n}", Format("{\"a\":1}{\"a\":2}", TextLanguage.Json));
    }

    private static string Nested(int depth) => string.Concat(Enumerable.Repeat("<a>", depth)) + string.Concat(Enumerable.Repeat("</a>", depth));

    [Fact]
    public void Declines_WhatItCannotOrNeedNotFormat()
    {
        Assert.Null(StructuredTextFormatter.Format("{\"a\":", TextLanguage.Json));
        Assert.Null(StructuredTextFormatter.Format("{\n  \"a\": 1\n}", TextLanguage.Json));
        Assert.Null(StructuredTextFormatter.Format("int x;", TextLanguage.CSharp));
        Assert.Null(StructuredTextFormatter.Format(string.Empty, TextLanguage.Json));
        Assert.Null(StructuredTextFormatter.Format("<a><b>", TextLanguage.Xml));
        Assert.Null(StructuredTextFormatter.Format(Nested(100_000), TextLanguage.Xml));
        Assert.Null(StructuredTextFormatter.Format("[" + new string(' ', StructuredTextFormatter.MaxChars) + "]", TextLanguage.Json));
    }

    [Fact]
    public void Xml_ReindentsStructureAndKeepsText()
    {
        const string Xml = "<heartbeat><automation_id>watch-nightly</automation_id><instructions>\nLine one.\n   Indented line &amp; more.\n</instructions><empty/></heartbeat>";
        Assert.Equal(
            "<heartbeat>\n  <automation_id>watch-nightly</automation_id>\n  <instructions>\nLine one.\n   Indented line &amp; more.\n</instructions>\n  <empty/>\n</heartbeat>",
            Format(Xml, TextLanguage.Xml));
    }

    [Fact]
    public void Xml_TidyTextIsDeclined() =>
        Assert.Null(StructuredTextFormatter.Format(TextLanguageDetectorTests.HeartbeatXml, TextLanguage.Xml));

    [Fact]
    public void Xml_DeclarationsCommentsAndMixedContent()
    {
        var formatted = Format("<?xml version='1.0'?><!-- c --><r a='1' b=\"&lt;\"><p>Hello <b>you</b> there</p><pre xml:space=\"preserve\"><x>  a</x></pre></r>", TextLanguage.Xml);
        Assert.Equal(
            "<?xml version='1.0'?>\n<!-- c -->\n<r a='1' b=\"&lt;\">\n  <p>Hello <b>you</b> there</p>\n  <pre xml:space=\"preserve\"><x>  a</x></pre>\n</r>",
            formatted);
    }

    /// <summary>An entity could make the app read any file.</summary>
    [Fact]
    public void Xml_ExternalEntitiesAreNeverResolved()
    {
        const string Xxe = "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><x><y>&e;</y></x>";
        Assert.Null(StructuredTextFormatter.Format(Xxe, TextLanguage.Xml));
    }

    [Fact]
    public void Formatting_CanBeCancelled()
    {
        var json = "[" + string.Join(",", Enumerable.Range(0, 200_000).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => StructuredTextFormatter.Format(json, TextLanguage.Json, cancelled.Token));
    }
}
