namespace Trulic.Lsp.Refactoring;

/// <summary>
/// The string comparison for file-system path and file-name checks: Windows and
/// macOS file systems are case-insensitive by default, Linux is case-sensitive.
/// Centralized so the platform branch exists exactly once.
/// </summary>
public static class PathComparison
{
    public static StringComparison ForPaths { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
}
