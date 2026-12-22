using System.Diagnostics;
using System.Text;

namespace BetterClipboard.Core.Diagnostics;

/// <summary>How long a paste takes from the key to the Ctrl+V it sends, stage by stage, for the log.</summary>
public sealed class PasteTimeline
{
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(120);

    private readonly Lock gate = new();
    private readonly StringBuilder stages = new();
    private readonly long started = Stopwatch.GetTimestamp();
    private long last;

    public PasteTimeline() => last = started;

    public TimeSpan Total => Stopwatch.GetElapsedTime(started, last);

    public bool IsSlow => Total >= Slow;

    /// <summary>How long Ctrl stayed down for the other app; null when no key was sent.</summary>
    public TimeSpan? ControlHeld { get; set; }

    /// <summary>The other app read the keys before Ctrl went up.</summary>
    public bool ControlHeldUntilTaken { get; set; }

    /// <summary>Keys typed during the paste, passed on after it.</summary>
    public int KeysHeldBack { get; set; }

    public void Mark(string stage)
    {
        long now = Stopwatch.GetTimestamp();
        lock (gate)
        {
            stages.Append(stages.Length > 0 ? ", " : string.Empty).Append(stage).Append(' ').Append(Milliseconds(Stopwatch.GetElapsedTime(last, now)));
            last = now;
        }
    }

    public override string ToString()
    {
        lock (gate)
        {
            string hold = ControlHeld is { } held ? $"; Ctrl held {Milliseconds(held)}{(ControlHeldUntilTaken ? string.Empty : ", released before the window took the keys")}" : string.Empty;
            string kept = KeysHeldBack > 0 ? $"; {KeysHeldBack} keys typed meanwhile went in after it" : string.Empty;
            return $"{Milliseconds(Total)} ({stages}){hold}{kept}";
        }
    }

    private static string Milliseconds(TimeSpan duration) => $"{duration.TotalMilliseconds:0} ms";
}
