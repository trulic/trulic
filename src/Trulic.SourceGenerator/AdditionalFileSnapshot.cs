using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Trulic.SourceGenerator;

internal sealed class AdditionalFileSnapshot
{
    private AdditionalFileSnapshot(string path, SourceText? text, string? content, bool isDefaultItem)
    {
        Path = path;
        Text = text;
        Content = content;
        IsDefaultItem = isDefaultItem;
    }

    public string Path { get; }

    /// <summary>
    /// Whether the package props added the file through the default
    /// <c>**/*.trulic</c> glob, so the root's exclude list applies to it.
    /// </summary>
    public bool IsDefaultItem { get; }
    public SourceText? Text { get; }
    public string? Content { get; }

    public static AdditionalFileSnapshot Read(
        AdditionalText file, CancellationToken cancellationToken, bool isDefaultItem = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = file.GetText(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var content = text?.ToString();
        cancellationToken.ThrowIfCancellationRequested();
        return new AdditionalFileSnapshot(file.Path, text, content, isDefaultItem);
    }
}

internal sealed class AdditionalFileSnapshotComparer : IEqualityComparer<AdditionalFileSnapshot>
{
    public static AdditionalFileSnapshotComparer Instance { get; } = new();

    public bool Equals(AdditionalFileSnapshot? left, AdditionalFileSnapshot? right) =>
        ReferenceEquals(left, right) || left is not null && right is not null
            && string.Equals(left.Path, right.Path, StringComparison.Ordinal)
            && left.IsDefaultItem == right.IsDefaultItem
            && string.Equals(left.Content, right.Content, StringComparison.Ordinal);

    public int GetHashCode(AdditionalFileSnapshot snapshot) => StringComparer.Ordinal.GetHashCode(snapshot.Path);
}
