using System.Globalization;

namespace BetterClipboard.Core.Services;

/// <param name="IsFull">Whether the oldest entries go already; otherwise the history is only nearly full.</param>
public sealed record HistoryBudgetWarning(bool IsFull, long BudgetBytes);

/// <summary>Decides when to tell the user that the history runs out of room: once when it is nearly full and once when it is full.</summary>
/// <param name="state">What <see cref="State"/> was when the app closed.</param>
public sealed class HistoryBudgetWarnings(string? state)
{
    public const string StateName = "history_budget.warned";
    private const int NearlyFull = 90;
    public const int Full = 100;

    /// <summary>Deleting the oldest entries leaves a full history just below its limit, so it still counts as full there.</summary>
    private const double StillFull = 99.5;

    /// <summary>Below this the warnings may come again.</summary>
    private const double Relaxed = 88;

    private (int Level, long Budget) told = Parse(state);

    public string State => told.Level == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{told.Level}@{told.Budget}");

    public HistoryBudgetWarning? Check(long usedBytes, long budgetBytes, bool removedForSize)
    {
        double percent = 100.0 * usedBytes / budgetBytes;
        int level = removedForSize || percent >= StillFull ? Full : percent >= NearlyFull ? NearlyFull : 0;
        bool warn = level > told.Level;
        if (warn || percent < Relaxed || budgetBytes != told.Budget)
        {
            told = (level, budgetBytes);
        }

        return warn ? new HistoryBudgetWarning(level == Full, budgetBytes) : null;
    }

    private static (int Level, long Budget) Parse(string? state) =>
        state?.Split('@') is [var level, var budget]
        && int.TryParse(level, NumberStyles.None, CultureInfo.InvariantCulture, out int known)
        && long.TryParse(budget, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes)
            ? (known, bytes)
            : (0, 0);
}
