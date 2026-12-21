using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace BetterClipboard.App.Controls;

public sealed partial class ArrowCursorButton : Button
{
    public ArrowCursorButton() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
}

public sealed partial class ArrowCursorToggleButton : ToggleButton
{
    public ArrowCursorToggleButton() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
}

public sealed partial class ArrowCursorGrid : Grid
{
    public ArrowCursorGrid() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
}
