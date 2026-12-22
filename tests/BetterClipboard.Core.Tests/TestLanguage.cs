using System.Runtime.CompilerServices;
using BetterClipboard.Core.Localization;

namespace BetterClipboard.Core.Tests;

internal static class TestLanguage
{
    /// <summary>The tests expect English on every PC.</summary>
    [ModuleInitializer]
    internal static void Initialize() => UiText.Language = UiText.EnglishTag;
}

/// <summary>Tests that change the interface language: all others share it, so nothing runs beside them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class InterfaceLanguage
{
    public const string Name = "Interface language";
}
