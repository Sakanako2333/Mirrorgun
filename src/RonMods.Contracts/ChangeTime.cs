using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RonMods.Contracts;

/// <summary>
/// When anything about a file last changed: content, times, attributes or its name. Unlike the other times no ordinary program sets it, so it tells
/// without reading a file that nobody has touched it since.
/// </summary>
public static class ChangeTime
{
    /// <summary>Null when the drive has none (FAT, exFAT), and off Windows.</summary>
    public static long? Of(SafeFileHandle file) =>
        OperatingSystem.IsWindows() && GetFileInformationByHandleEx(file, 0, out var info, Marshal.SizeOf<FileBasicInfo>()) && info.Change > 0 ? info.Change : null;

    /// <summary>Also on the systems the program is developed on, so that what depends on it can be tried there. Null as well when the file cannot be opened now.</summary>
    public static long? Of(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Of(file);
            }
            // struct stat with 64 bits: seconds, then nanoseconds. Intel macOS keeps an older one under this name.
            var at = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 64 : OperatingSystem.IsLinux() ? 104 : -1;
            var buffer = new byte[512];
            return at < 0 || stat(path, buffer) != 0 ? null : (BitConverter.ToInt64(buffer, at) * 1_000_000_000) + BitConverter.ToInt64(buffer, at + 8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EntryPointNotFoundException or DllNotFoundException) { return null; }
    }

    /// <summary>FILE_BASIC_INFO: 40 bytes with the padding at the end.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo
    {
        public long Creation, LastAccess, LastWrite, Change;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileBasicInfo info, int size);

    [DllImport("libc", SetLastError = true)]
    private static extern int stat(string path, byte[] buffer);
}
