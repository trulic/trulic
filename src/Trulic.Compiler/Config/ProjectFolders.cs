using System.IO;
using System.Runtime.InteropServices;

namespace Trulic.Compiler.Config;

/// <summary>The folder paths that <c>projects</c> and <c>references</c> name (ADR-0050).</summary>
public static class ProjectFolders
{
    /// <summary>The path with <c>/</c> separators and no empty or <c>.</c> segment, or null when it is empty,
    /// rooted or holds a character no path can.</summary>
    public static string? Normalize(string raw)
    {
        var path = raw.Trim().Replace('\\', '/');
        if (path.Length == 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOf('\0') >= 0)
            return null;
        if (path.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(path))
            return null;
        var segments = path.Split('/').Where(s => s.Length > 0 && s != ".").ToList();
        return segments.Count == 0 ? "." : string.Join("/", segments);
    }

    /// <summary>The full path of <paramref name="folder"/>, or null when the operating system refuses it.</summary>
    public static string? Resolve(string configDirectory, string folder)
    {
        try
        {
            return Trim(Path.Combine(configDirectory, folder.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>The full path with every link resolved, so two paths that lead to one folder are equal; the full
    /// path itself when the operating system cannot resolve it.</summary>
    public static string Canonical(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            return (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? FinalPathWindows(full) : RealPath(full)) ?? full;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return full;
        }
    }

    /// <summary>Like <see cref="Canonical"/>, but when <paramref name="path"/> does not exist on disk yet (for
    /// example an in-memory test path under a real temp directory), resolves links on its parent directory.</summary>
    public static string CanonicalOrParent(string path)
    {
        var full = Path.GetFullPath(path);
        var resolved = Canonical(full);
        if (!string.Equals(resolved, full, StringComparison.Ordinal))
            return resolved;
        var parent = Path.GetDirectoryName(full);
        var name = Path.GetFileName(full);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
            return full;
        var resolvedParent = Canonical(parent!);
        return string.Equals(resolvedParent, parent, StringComparison.Ordinal)
            ? full
            : Path.Combine(resolvedParent, name);
    }

    private static string? RealPath(string path)
    {
        var utf8 = System.Text.Encoding.UTF8.GetBytes(path + "\0");
        var resolved = realpath(utf8, IntPtr.Zero);
        if (resolved == IntPtr.Zero)
            return null;
        try
        {
            var length = 0;
            while (Marshal.ReadByte(resolved, length) != 0)
                length++;
            var bytes = new byte[length];
            Marshal.Copy(resolved, bytes, 0, length);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            free(resolved);
        }
    }

    private static string? FinalPathWindows(string path)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        var handle = CreateFileW(path, 0, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (handle == new IntPtr(-1))
            return null;
        try
        {
            var buffer = new char[1024];
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length)
                return null;
            var final = new string(buffer, 0, (int)length);
            return final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + final.Substring(8)
                : final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final.Substring(4)
                : final;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("libc", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern IntPtr realpath(byte[] path, IntPtr resolved);

    [DllImport("libc", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern void free(IntPtr pointer);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CreateFileW(
        string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr file, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>How this platform's default file system compares paths.</summary>
    public static StringComparison Comparison =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    public static StringComparer Comparer =>
        Comparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool SamePath(string a, string b) => string.Equals(Trim(a), Trim(b), Comparison);

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or lies below it.</summary>
    public static bool IsAtOrBelow(string folder, string path)
    {
        var f = Trim(folder);
        var p = Trim(path);
        var prefix = f.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ? f : f + Path.DirectorySeparatorChar;
        return string.Equals(f, p, Comparison) || p.StartsWith(prefix, Comparison);
    }

    /// <summary>The full path with no trailing separator, except a volume root (<c>/</c>, <c>C:\</c>), which
    /// keeps it: <c>C:</c> alone names the current folder of the drive.</summary>
    private static string Trim(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        return !string.IsNullOrEmpty(root) && full.Length <= root!.Length
            ? full
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
