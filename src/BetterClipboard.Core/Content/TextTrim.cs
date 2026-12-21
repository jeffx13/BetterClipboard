namespace BetterClipboard.Core.Content;

public static class TextTrim
{
    public static string TrimEnds(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        int end = text.Length;
        while (end > 0 && text[end - 1] != '\t' && char.IsWhiteSpace(text[end - 1]))
            end--;

        int start = 0;
        for (int i = 0; i < end && char.IsWhiteSpace(text[i]); i++)
        {
            if (text[i] == '\n')
                start = i + 1;
        }

        return start == 0 && end == text.Length ? text : text[start..end];
    }
}
