namespace BetterClipboard.Core.Presentation;

public readonly record struct FloatRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

public static class FloatLayout
{
    public const double MinZoom = 0.1;
    public const double MaxZoom = 20;
    public const int MaxTextChars = 100_000;

    private const double PictureShare = 0.5;
    private const double TextWidthShare = 0.4;
    private const double TextHeightShare = 0.6;
    private const double MinWidthDip = 96;
    private const double MinHeightDip = 64;
    private const double GapDip = 12;
    private const double CascadeDip = 32;
    private const int CascadeSteps = 8;
    private const int DecodeStep = 128;

    public static (int Width, int Height) MinimumPixels(double scale) =>
        ((int)Math.Ceiling(MinWidthDip * scale), (int)Math.Ceiling(MinHeightDip * scale));

    public static (string Shown, bool Cut) LimitText(string text)
    {
        if (text.Length <= MaxTextChars)
        {
            return (text, false);
        }

        int end = char.IsHighSurrogate(text[MaxTextChars - 1]) ? MaxTextChars - 1 : MaxTextChars;
        return (text[..end], true);
    }

    public static int DecodeWidth(int imageWidth, int imageHeight, double viewportWidth, double viewportHeight, double zoom)
    {
        if (viewportWidth <= 0 || viewportHeight <= 0)
        {
            return 0;
        }

        double width = Math.Max(1, imageWidth);
        double height = Math.Max(1, imageHeight);
        double shown = width * Math.Min(viewportWidth / width, viewportHeight / height) * ClampZoom(zoom);
        int stepped = (int)Math.Ceiling(shown / DecodeStep) * DecodeStep;
        return (int)Math.Min(width, Math.Max(DecodeStep, stepped));
    }

    public static (int Width, int Height) PictureSize(int imageWidth, int imageHeight, FloatRect workArea, double scale)
    {
        double width = Math.Max(1, imageWidth);
        double height = Math.Max(1, imageHeight);
        double fit = Math.Min(1.0, Math.Min(workArea.Width * PictureShare / width, workArea.Height * PictureShare / height));
        return Bounded(width * fit, height * fit, workArea, scale, workArea.Width * PictureShare, workArea.Height * PictureShare);
    }

    public static (int Width, int Height) TextSize(double contentWidth, double contentHeight, FloatRect workArea, double scale) =>
        Bounded(contentWidth, contentHeight, workArea, scale, workArea.Width * TextWidthShare, workArea.Height * TextHeightShare);

    public static int MaxTextWidth(FloatRect workArea) => (int)(workArea.Width * TextWidthShare);

    public static double ClampZoom(double zoom) => double.IsNaN(zoom) ? 1 : Math.Clamp(zoom, MinZoom, MaxZoom);

    public static double ZoomStep(double zoom, int wheelDelta) => ClampZoom(zoom * Math.Pow(1.1, wheelDelta / 120.0));

    public static double ZoomAround(double offset, double oldZoom, double newZoom, double pointer) =>
        pointer - ((pointer - offset) * newZoom / oldZoom);

    public static double ConstrainOffset(double offset, double viewport, double zoom) =>
        zoom >= 1 ? Math.Clamp(offset, viewport * (1 - zoom), 0) : viewport * (1 - zoom) / 2;

    public static FloatRect Place(FloatRect workArea, FloatRect anchor, int width, int height, int alreadyOpen, double scale)
    {
        width = Math.Min(width, workArea.Width);
        height = Math.Min(height, workArea.Height);
        int gap = (int)Math.Round(GapDip * scale);
        int x = anchor.Right + gap;
        if (x + width > workArea.Right)
        {
            x = anchor.Left - gap - width;
        }

        if (x < workArea.Left)
        {
            x = anchor.Left;
        }

        int shift = (int)Math.Round(alreadyOpen % CascadeSteps * CascadeDip * scale);
        return new FloatRect(
            Math.Clamp(x + shift, workArea.Left, workArea.Right - width),
            Math.Clamp(anchor.Top + shift, workArea.Top, workArea.Bottom - height),
            width,
            height);
    }

    private static (int Width, int Height) Bounded(double width, double height, FloatRect workArea, double scale, double maxWidth, double maxHeight)
    {
        int w = (int)Math.Ceiling(Math.Clamp(width, MinWidthDip * scale, Math.Max(MinWidthDip * scale, maxWidth)));
        int h = (int)Math.Ceiling(Math.Clamp(height, MinHeightDip * scale, Math.Max(MinHeightDip * scale, maxHeight)));
        return (Math.Min(w, workArea.Width), Math.Min(h, workArea.Height));
    }
}
