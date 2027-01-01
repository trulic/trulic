using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Trulic.Cli.Compare;

/// <summary>Two hard links have different canonical paths but share a file on the same volume.</summary>
internal readonly record struct SourceFileIdentity(ulong Volume, ulong Index)
{
    internal static SourceFileIdentity Read(string path)
    {
        using var handle = File.OpenHandle(path);
        if (OperatingSystem.IsWindows())
        {
            if (GetFileInformationByHandle(handle, out var file))
                return new(file.Volume, ((ulong)file.High << 32) | file.Low);
        }
        else if (Environment.Is64BitProcess && (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
        {
            var mac = OperatingSystem.IsMacOS();
            var result = mac && RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? MacStat64(handle, out var info) : fstat(handle, out info);
            if (result == 0) return new(mac ? (uint)info.Device : info.Device, info.Inode);
        }
        throw new InvalidDataException("Cannot establish that the policy has independent source files.");
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileInformation
    {
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(44)] public uint High;
        [FieldOffset(48)] public uint Low;
    }

    // The 64-bit Linux and Darwin stat layouts start with the device and inode.
    // Darwin places the mode and link count after its 32-bit device number.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public ulong Device;
        [FieldOffset(8)] public ulong Inode;
    }

    [DllImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int fstat(SafeFileHandle handle, out Stat stat);

    [DllImport("libc", EntryPoint = "fstat$INODE64")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int MacStat64(SafeFileHandle handle, out Stat stat);
}
