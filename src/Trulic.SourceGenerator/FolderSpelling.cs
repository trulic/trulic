using System;
using System.IO;
using Trulic.Compiler.Config;

namespace Trulic.SourceGenerator;

/// <summary>The one spelling the generator reads a project's files in. In a folder that a link leads to, MSBuild writes an
/// absolute path as the user opened the folder, and the compiler writes a relative item below the folder the link leads to.
/// <see cref="Of"/> gives the second path the spelling of the first.</summary>
internal sealed class FolderSpelling
{
    private readonly string? _opened;
    private readonly string? _resolved;

    public FolderSpelling(string? projectDir)
    {
        if (projectDir is null || !Path.IsPathRooted(projectDir))
            return;
        var opened = WithoutSeparator(Path.GetFullPath(projectDir));
        var resolved = WithoutSeparator(ProjectFolders.Canonical(opened));
        if (ProjectFolders.SamePath(opened, resolved))
            return;
        // The link can be a folder above the project, where the items `../Shared/*.trulic` lead.
        while (Path.GetDirectoryName(opened) is { } above && Path.GetDirectoryName(resolved) is { } resolvedAbove
            && ProjectFolders.Comparer.Equals(Path.GetFileName(opened), Path.GetFileName(resolved))
            && ProjectFolders.SamePath(ProjectFolders.Canonical(above), resolvedAbove))
        {
            (opened, resolved) = (above, resolvedAbove);
        }
        (_opened, _resolved) = (opened, resolved);
    }

    public bool IsIdentity => _opened is null;

    public string Of(string path) =>
        _opened is null || !Path.IsPathRooted(path)
            || ProjectFolders.IsAtOrBelow(_opened, path) || !ProjectFolders.IsAtOrBelow(_resolved!, path)
                ? path
                // A link to a volume root resolves to a path that ends in a separator.
                : Path.Combine(_opened, Path.GetFullPath(path).Substring(_resolved!.Length).TrimStart(Separators));

    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private static string WithoutSeparator(string path) =>
        path.Length == Path.GetPathRoot(path)?.Length ? path : path.TrimEnd(Separators);
}
