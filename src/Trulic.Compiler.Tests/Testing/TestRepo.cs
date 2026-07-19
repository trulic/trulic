using System;
using System.IO;

namespace Trulic.Testing;

/// <summary>
/// Locates the repository root from a test's output directory by walking up to
/// the directory containing both <c>src</c> and <c>vscode-extension</c>. Shared
/// by tests that must read source-tree files which are deliberately not copied
/// into the test bin — chiefly the VS Code <c>trulic.schema.json</c> and the
/// committed repo-root <c>trulic.json</c>. One walker, many callers: this file
/// is <c>Compile</c>-linked into every test project that needs it, so the walk
/// (and its markers) live in exactly one place.
/// </summary>
internal static class TestRepo
{
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "vscode-extension")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate repo root (a directory containing both 'src' and 'vscode-extension').");
    }
}
