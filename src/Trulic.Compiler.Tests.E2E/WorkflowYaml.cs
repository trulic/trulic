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
    /// <summary>One workflow document, given as text.</summary>
    public static YamlMappingNode Parse(string yaml)
    {
        var stream = new YamlStream();
        using var reader = new StringReader(yaml);
        stream.Load(reader);
        return (YamlMappingNode)stream.Documents[0].RootNode;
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
}
