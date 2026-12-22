using System.Runtime.CompilerServices;
using BetterClipboard.Core.Localization;

namespace BetterClipboard.Windows.Tests;

/// <summary>The tests expect English on every PC.</summary>
internal static class TestLanguage
{
    /// <summary>Selects English before any test runs.</summary>
    [ModuleInitializer]
    internal static void Initialize() => UiText.Language = UiText.EnglishTag;
}
