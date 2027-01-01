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
            if (ReadStat(handle, out var info) == 0)
                return new(mac ? (uint)info.Device : info.Device, info.Inode);
        }
        throw new InvalidDataException("Cannot establish that the policy has independent source files.");
    }

    private static int ReadStat(SafeFileHandle handle, out Stat stat)
    {
        if (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            return MacStat64(handle, out stat);
        try { return fstat(handle, out stat); }
        catch (EntryPointNotFoundException) when (OperatingSystem.IsLinux())
        {
            // glibc before 2.33 exports the versioned call only. The Linux stat layout is version 1 on x64 and 0 on arm64.
            return LinuxStat(RuntimeInformation.ProcessArchitecture == Architecture.X64 ? 1 : 0, handle, out stat);
        }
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

    [DllImport("libc", EntryPoint = "__fxstat")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int LinuxStat(int version, SafeFileHandle handle, out Stat stat);

    [DllImport("libc", EntryPoint = "fstat$INODE64")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int MacStat64(SafeFileHandle handle, out Stat stat);
}
