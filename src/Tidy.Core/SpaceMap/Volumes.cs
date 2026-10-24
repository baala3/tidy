using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tidy.Core.SpaceMap;

/// <summary>What Tidy needs to know about a drive before mapping it.</summary>
public static class Volumes
{
    /// <summary>Whether the drive at <paramref name="root"/> is NTFS, the only kind whose file table Tidy can read.</summary>
    public static bool IsNtfs(string root)
    {
        try
        {
            return string.Equals(new DriveInfo(root).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// True for a spinning disk, where listing many folders at once makes its head jump back
    /// and forth and is slower than one at a time. Null when Windows won't say.
    /// </summary>
    public static bool? HasSeekPenalty(string root)
    {
        var drive = Path.GetPathRoot(root);
        if (drive is null || drive.Length < 2 || drive[1] != ':') return null;
        // Asking about the device needs no access to its contents, so no administrator rights.
        using var handle = CreateFileW(@"\\.\" + drive[..2], 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        var query = new STORAGE_PROPERTY_QUERY { PropertyId = StorageDeviceSeekPenaltyProperty, QueryType = PropertyStandardQuery };
        if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, ref query, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
            out var result, Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(), out _, IntPtr.Zero))
        {
            return null;
        }
        return result.IncursSeekPenalty != 0;
    }

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;
    private const int PropertyStandardQuery = 0;
    private const uint FILE_SHARE_READ = 1;
    private const uint FILE_SHARE_WRITE = 2;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_SEEK_PENALTY_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        public byte IncursSeekPenalty;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref STORAGE_PROPERTY_QUERY input, int inputSize,
        out DEVICE_SEEK_PENALTY_DESCRIPTOR output, int outputSize, out int returned, IntPtr overlapped);
}
