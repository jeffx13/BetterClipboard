using BetterClipboard.App.ViewModels;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace BetterClipboard.App.Views;

public sealed partial class SettingsWindow
{
    private void InitializeShortcutRecording() =>
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Root_PointerPressedForShortcut), handledEventsToo: true);

    private void Root_PreviewKeyDownForShortcut(object sender, KeyRoutedEventArgs e)
    {
        if (ViewModel.RecordingShortcutActionId is null || HotkeyGesture.IsModifierKey((uint)e.Key))
        {
            return;
        }

        var held = (IsDown(VirtualKey.Control) ? HotkeyModifiers.Control : 0)
            | (IsDown(VirtualKey.Menu) ? HotkeyModifiers.Alt : 0)
            | (IsDown(VirtualKey.Shift) ? HotkeyModifiers.Shift : 0);
        e.Handled = true;
        if (e.Key == VirtualKey.Escape && held == HotkeyModifiers.None)
        {
            ViewModel.StopRecordingShortcut();
        }
        else if (HotkeyGesture.TryParseChord(new HotkeyGesture(held, (uint)e.Key).ToString(), out var chord))
        {
            ViewModel.AddPanelChord(chord);
        }
    }

    private void Root_PointerPressedForShortcut(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel.RecordingShortcutActionId is not { } recording)
        {
            return;
        }

        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is Button { Tag: string actionId } && actionId == recording)
            {
                return;
            }
        }

        ViewModel.StopRecordingShortcut();
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void AddPanelChord_Click(object sender, RoutedEventArgs e) => ViewModel.StartRecordingShortcut((string)((FrameworkElement)sender).Tag);

    private void RemovePanelChord_Click(object sender, RoutedEventArgs e)
    {
        var chord = (PanelChordViewModel)((FrameworkElement)sender).Tag;
        ViewModel.RemovePanelChord(chord.ActionId, chord.Text);
    }

    private void ResetPanelShortcut_Click(object sender, RoutedEventArgs e) => ViewModel.ResetPanelShortcut((string)((FrameworkElement)sender).Tag);

    private void ResetAllPanelShortcuts_Click(object sender, RoutedEventArgs e) => ViewModel.ResetAllPanelShortcuts();
}
