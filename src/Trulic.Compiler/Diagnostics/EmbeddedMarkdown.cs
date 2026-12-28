using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Diagnostics;

/// <summary>A Markdown file of <c>docs/</c> that ships inside an assembly, so a command can
/// print it offline.</summary>
public static class EmbeddedMarkdown
{
    /// <summary>The text of <paramref name="resource"/>, or null when <paramref name="assembly"/>
    /// has none. The flags of a code block address the documentation gates and stay out.</summary>
    public static string? Read(Assembly assembly, string resource)
    {
        if (assembly is null)
            throw new ArgumentNullException(nameof(assembly));
        using var stream = assembly.GetManifestResourceStream(resource);
        if (stream is null)
            return null;
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd().Replace("\r\n", "\n");
        return Regex.Replace(text, "^```trulic .*$", "```trulic", RegexOptions.Multiline);
    }
}
