using System.Text.RegularExpressions;

namespace BetterClipboard.Core.Tests;

/// <summary>Rules of the app's sources that no compiler checks.</summary>
public sealed partial class SourceTests
{
    /// <summary>What such a callback throws would end the app without a word (<c>UiCallbacks</c>).</summary>
    [Fact]
    public void Callbacks_AreGuarded() => AssertNone(Unguarded(), except: "UiCallbacks.cs");

    /// <summary>A log in the user's language cannot be searched.</summary>
    [Fact]
    public void LogLines_AreEnglish() => AssertNone(Translated(), except: null);

    private static void AssertNone(Regex forbidden, string? except)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "BetterClipboard.sln")))
        {
            folder = folder.Parent ?? throw new InvalidOperationException("The sources are not above the tests.");
        }

        var found =
            from file in Directory.EnumerateFiles(Path.Combine(folder.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            where Path.GetFileName(file) != except && !file.Contains(@"\obj\", StringComparison.Ordinal)
            from line in File.ReadLines(file).Index()
            where forbidden.IsMatch(line.Item)
            select $"{Path.GetFileName(file)}:{line.Index + 1}: {line.Item.Trim()}";
        Assert.Empty(found);
    }

    [GeneratedRegex(@"\.TryEnqueue\(|\+= async |(\.Tick|ppWindow\.(Changed|Closing|Destroying)) \+=(?!.*=> UiCallbacks\.Run\()")]
    private static partial Regex Unguarded();

    [GeneratedRegex(@"AppLog\.\w+\(.*UiText\.(Translate|Format|Plural)\(")]
    private static partial Regex Translated();
}
