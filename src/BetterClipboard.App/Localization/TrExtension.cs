using BetterClipboard.Core.Localization;
using Microsoft.UI.Xaml.Markup;

namespace BetterClipboard.App.Localization;

/// <summary>A translated text in markup: <c>{l:Tr Text='Paste'}</c>. It is read when the control is made.</summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public string Text { get; set; } = string.Empty;

    protected override object ProvideValue() => UiText.Translate(Text);
}
