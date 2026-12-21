using Microsoft.UI.Xaml.Media.Imaging;

namespace BetterClipboard.App.Views;

public sealed record FloatPicture(int Width, int Height, byte[]? Encoded, BitmapImage? Decoded);
