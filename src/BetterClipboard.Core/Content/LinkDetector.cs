namespace BetterClipboard.Core.Content;

/// <summary><c>Uri</c> also takes "C:\path" and "foo:bar", so only known schemes count.</summary>
public static class LinkDetector
{
    private static readonly HashSet<string> AllowedSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        Uri.UriSchemeHttp, Uri.UriSchemeHttps, Uri.UriSchemeFtp, Uri.UriSchemeMailto,
    };

    public static bool TryGetLink(string? text, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096)
        {
            return false;
        }

        var trimmed = text.Trim();
        foreach (var c in trimmed)
        {
            if (char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        if (trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4)
        {
            trimmed = "https://" + trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) || !AllowedSchemes.Contains(parsed.Scheme))
        {
            return false;
        }

        // "http://" alone parses on some runtimes with an empty host; a link without a host is not a link.
        if (parsed.Scheme != Uri.UriSchemeMailto && string.IsNullOrEmpty(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }
}
