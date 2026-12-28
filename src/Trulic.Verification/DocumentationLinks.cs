using System;
using System.Linq;

namespace Trulic.Verification;

/// <summary>Where a page of the documentation is, for a version of the toolchain.</summary>
internal static class DocumentationLinks
{
    private const string Repository = "https://github.com/trulic/trulic/blob/";

    /// <summary>A release has the tag <c>v1.2.3</c>. A build between releases has no tag of
    /// its own, so its links go to <c>main</c>.</summary>
    internal static Uri For(string page, string version)
    {
        var released = version.All(c => char.IsAsciiDigit(c) || c == '.') && version != "0.0.0";
        return new Uri($"{Repository}{(released ? "v" + version : "main")}/{page}");
    }
}
