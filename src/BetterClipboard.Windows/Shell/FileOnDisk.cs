namespace BetterClipboard.Windows.Shell;

public enum FilePresence
{
    OnDisk,

    Missing,

    Unknown,
}

/// <summary>
/// Whether a file or folder is still there, without waiting for a slow drive: the panel's menu asks while it opens. Network,
/// optical and unknown drives are not touched, because a dead one blocks for tens of seconds.
/// </summary>
public static class FileOnDisk
{
    public static FilePresence Check(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return FilePresence.Missing;
        }

        string? root;
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                return FilePresence.Missing;
            }

            root = Path.GetPathRoot(path);
        }
        catch (ArgumentException)
        {
            return FilePresence.Missing;
        }

        // UNC and device paths (\\server\share, \\?\…): never touched from here.
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return FilePresence.Unknown;
        }

        DriveType type;
        try
        {
            // GetDriveType only asks the mount manager: no I/O on the drive itself, so it is fast even for a dead share.
            type = new DriveInfo(root).DriveType;
        }
        catch (ArgumentException)
        {
            return FilePresence.Unknown;
        }

        switch (type)
        {
            case DriveType.NoRootDirectory:
                return FilePresence.Missing; // the drive letter is not there at all (an unplugged USB drive)
            case DriveType.Fixed or DriveType.Removable or DriveType.Ram:
                try
                {
                    return Path.Exists(path) ? FilePresence.OnDisk : FilePresence.Missing;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return FilePresence.Unknown;
                }

            default:
                return FilePresence.Unknown; // network, optical, or a kind Windows does not know
        }
    }
}
