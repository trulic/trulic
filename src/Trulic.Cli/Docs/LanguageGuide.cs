using Trulic.Compiler.Diagnostics;
using Trulic.Verification;

namespace Trulic.Cli.Docs;

/// <summary>
/// The language guide that <c>trulic guide</c> prints: the files of <c>docs/guide/language/</c>,
/// embedded, so the text and the compiler have one version. The introduction lists the topics.
/// </summary>
internal static class LanguageGuide
{
    private const string ResourcePrefix = "guide/";
    private const string Introduction = "README";
    private const string TopicLine = "- `trulic guide ";

    internal static IReadOnlyList<string> TopicList { get; } =
        [.. Read(Introduction).Split('\n').Where(line => line.StartsWith(TopicLine, StringComparison.Ordinal))];

    internal static string Overview =>
        $"{Read(Introduction)}\n\nTrulic {TrulicVersion.Current}. The full language reference is online:\n"
        + DocumentationLinks.For("docs/language-reference.md", TrulicVersion.Current);

    /// <summary>The text of <paramref name="topic"/> in any letter case, or null when the guide has no such topic.</summary>
    internal static string? Topic(string topic) =>
        TopicList.Select(line => line[TopicLine.Length..line.IndexOf('`', TopicLine.Length)])
            .FirstOrDefault(name => name.Equals(topic, StringComparison.OrdinalIgnoreCase)) is { } name
            ? $"{Read(name)}\n\nTrulic {TrulicVersion.Current}. For the other topics, run `trulic guide`."
            : null;

    private static string Read(string file) =>
        EmbeddedMarkdown.Read(typeof(LanguageGuide).Assembly, ResourcePrefix + file)?.TrimEnd()
            ?? throw new InvalidOperationException($"the CLI is missing its embedded guide {file}");
}
