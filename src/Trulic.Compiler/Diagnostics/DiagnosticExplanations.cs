using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Diagnostics;

/// <summary>
/// The long texts about diagnostic codes. Each one is a file of
/// <c>docs/explanations/</c>, embedded, so the command line, the editor link and the
/// documentation gates read the same text.
/// </summary>
public static class DiagnosticExplanations
{
    private const string ResourcePrefix = "explanations/";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> Names = new(() =>
        typeof(DiagnosticCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .ToDictionary(field => (string)field.GetRawConstantValue()!, field => field.Name, StringComparer.Ordinal));

    /// <summary>The codes that have a text, in order.</summary>
    public static IReadOnlyList<string> Codes { get; } =
        [.. typeof(DiagnosticExplanations).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(name => name.Substring(ResourcePrefix.Length))
            .OrderBy(code => code, StringComparer.Ordinal)];

    /// <summary>The name of <paramref name="code"/> in the code reference, or null when the
    /// compiler has no such code.</summary>
    public static string? NameOf(string code) =>
        Names.Value.TryGetValue(code, out var name) ? name : null;

    /// <summary>The Markdown text about <paramref name="code"/>, or null when it has none.
    /// The flags of a code block address the documentation gates and stay out.</summary>
    public static string? TextOf(string code)
    {
        using var stream = typeof(DiagnosticExplanations).Assembly.GetManifestResourceStream(ResourcePrefix + code);
        if (stream is null)
            return null;
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd().Replace("\r\n", "\n");
        return Regex.Replace(text, "^```trulic .*$", "```trulic", RegexOptions.Multiline);
    }
}
