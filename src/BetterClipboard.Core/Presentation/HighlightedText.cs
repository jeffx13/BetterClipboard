namespace BetterClipboard.Core.Presentation;

public sealed record HighlightedText(string Text, IReadOnlyList<TextSpan> Spans);
