using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The YAML reading the workflow gates share: a document, a mapping's child,
/// and a mapping's scalar.
/// </summary>
/// <remarks>
/// One reader rather than one per gate, for the reason
/// <see cref="TestingDocuments"/> gives for the documents beside it: gates
/// asking the same question separately give different answers, and the
/// narrowest goes quiet without saying so.
/// <para>
/// Through the representation model rather than a deserializer: <c>on</c> is a
/// YAML 1.1 boolean, and a typed load hands back <c>True</c> as the key.
/// </para>
/// </remarks>
internal static class WorkflowYaml
{
    /// <summary>Normalize fixture text before edits that use LF-delimited patterns.</summary>
    public static string Fixture(string source) => source.ReplaceLineEndings("\n");

    /// <summary>
    /// One workflow document, given as text. Null when the text is not a single
    /// YAML mapping.
    /// </summary>
    /// <remarks>
    /// Returning null rather than throwing keeps every unreadable shape on the
    /// same path: a caller that catches only the parser's own exception type
    /// would still crash on an empty document or a sequence at the root, and a
    /// gate that crashes reports nothing rather than refusing by name.
    /// </remarks>
    public static YamlMappingNode? Parse(string yaml, out string? unreadable)
    {
        var stream = new YamlStream();

        try
        {
            using var reader = new StringReader(yaml);
            stream.Load(reader);
        }
        catch (YamlDotNet.Core.YamlException error)
        {
            unreadable = error.Message;
            return null;
        }

        if (stream.Documents.Count != 1)
        {
            unreadable = $"the text holds {stream.Documents.Count} YAML documents; a workflow is one";
            return null;
        }

        if (stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            unreadable = "the document's root is not a mapping";
            return null;
        }

        unreadable = null;
        return root;
    }

    public static YamlStream Stream(string workflowPath)
    {
        var yaml = new YamlStream();
        using var reader = new StreamReader(TestingDocuments.PathOf(workflowPath));
        yaml.Load(reader);
        return yaml;
    }

    public static YamlMappingNode Root(string workflowPath) =>
        (YamlMappingNode)Stream(workflowPath).Documents[0].RootNode;

    public static YamlNode? Child(YamlNode? node, string key) =>
        node is YamlMappingNode mapping
        && mapping.Children.TryGetValue(new YamlScalarNode(key), out var value)
            ? value
            : null;

    public static string? Scalar(YamlNode? node, string key) =>
        Child(node, key) is YamlScalarNode scalar ? scalar.Value : null;

    /// <summary>
    /// Every workflow file in <c>.github/workflows/</c> under the repo root, in
    /// both extensions GitHub loads.
    /// </summary>
    public static IReadOnlyList<(string Workflow, string Yaml)> ReadWorkflows(string repoRoot) =>
        Directory
            .EnumerateFiles(Path.Combine(repoRoot, ".github", "workflows"))
            .Where(file => Path.GetExtension(file) is ".yml" or ".yaml")
            .OrderBy(file => file, StringComparer.Ordinal)
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file, System.Text.Encoding.UTF8)))
            .ToList();
}
