namespace ShiftManager.Services.Housekeeping;

/// <summary>PT-27/30 (Q28): free space of the drive a path lives on. A seam so that a test (or a drive that cannot be read) controls it.</summary>
public interface IDiskSpace
{
    /// <summary>Bytes available to this process on the drive that holds <paramref name="path"/>; null when the drive cannot be read (a UNC share, a missing drive).</summary>
    long? GetFreeBytes(string path);
}

/// <summary>The real thing: <see cref="DriveInfo.AvailableFreeSpace"/> of the path's drive.</summary>
public sealed class DriveDiskSpace : IDiskSpace
{
    public long? GetFreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
                return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
