namespace BetterClipboard.Core.TextView;

/// <summary>Sizes in DIPs.</summary>
public sealed record TextViewStyle(string ProseFont, string CodeFont, double ProseSize, double CodeSize)
{
    /// <summary>
    /// The columns of a table are fitted into it: the control cannot do that itself, and a line that is too long wraps under the
    /// wrong column.
    /// </summary>
    public double TextWidth { get; init; }

    /// <summary>The width of a letter of <see cref="CodeFont"/> in parts of its size, which the columns stand at; 0 when not measured.</summary>
    public double CodeAdvanceEm { get; init; }
}
