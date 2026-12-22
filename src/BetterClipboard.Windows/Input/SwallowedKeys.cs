namespace BetterClipboard.Windows.Input;

/// <summary>The keys that a keyboard hook keeps from other programs.</summary>
internal sealed class SwallowedKeys
{
    private readonly HashSet<uint> down = [];

    public bool Any => down.Count > 0;

    public bool OnKey(uint key, bool isDown, bool take, out bool isPress)
    {
        isPress = isDown && take && down.Add(key);
        return isPress || (isDown ? down.Contains(key) : down.Remove(key));
    }

    public void Clear() => down.Clear();
}
