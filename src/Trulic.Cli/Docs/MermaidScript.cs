using System.Reflection;

namespace Trulic.Cli.Docs;

internal static class MermaidScript
{
    private const string ScriptResource = "Trulic.Cli.Docs.mermaid.min.js";
    private const string VersionResource = "Trulic.Cli.Docs.mermaid.VERSION";

    private static readonly Lazy<byte[]> Bytes = new(() => Read(ScriptResource));

    internal static ReadOnlySpan<byte> Raw => Bytes.Value;

    internal static string Text => System.Text.Encoding.UTF8.GetString(Bytes.Value);

    internal static IReadOnlyDictionary<string, string> Version { get; } =
        System.Text.Encoding.UTF8.GetString(Read(VersionResource))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);

    private static byte[] Read(string resource)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"the CLI is missing its embedded resource {resource}");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
