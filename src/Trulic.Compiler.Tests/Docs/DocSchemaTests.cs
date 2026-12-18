using System.Reflection;
using Trulic.Compiler.Docs;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.Docs;

/// <summary>
/// The doc model is the one contract of every docs format (#1381): the
/// committed schema is the one its records generate, and no emitter reads
/// the source.
/// </summary>
public class DocSchemaTests
{
    [Fact]
    public void DeclarationKinds_AreClosedAndModuleRelationsAreDescribed()
    {
        using var schema = System.Text.Json.JsonDocument.Parse(DocSchema.Generate());
        var defs = schema.RootElement.GetProperty("$defs");
        foreach (var name in new[] { "declarationTarget", "referenceEdge" })
            Assert.Equal(new[] { "alias", "trait", "union", "enum", "error", "shape", "entity", "function", "const" },
                defs.GetProperty(name).GetProperty("properties").GetProperty("kind").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        foreach (var name in new[] { "usedBy", "declarationLinks" })
            Assert.False(string.IsNullOrWhiteSpace(defs.GetProperty("module").GetProperty("properties").GetProperty(name).GetProperty("description").GetString()));
    }

    [Fact]
    public void CommittedSchema_IsTheOneTheModelGenerates()
    {
        var path = Path.Combine(GoldenFile.RepoRoot(), "docs", "spec", "doc-artifact.schema.json");
        GoldenFile.AssertMatches(path, DocSchema.Generate(),
            "docs/spec/doc-artifact.schema.json differs from the schema the DocSystem records generate. "
            + "A change of the model bumps DocSystem.ArtifactVersion and adds an entry to docs/spec/doc-artifact.CHANGELOG.md.");
    }

    public static TheoryData<Type> Emitters() =>
    [
        typeof(DocumentationMarkdownEmitter),
        typeof(DocumentationJsonEmitter),
        typeof(DocumentationHtmlEmitter),
        typeof(MermaidEmitter),
    ];

    /// <summary>The namespaces of the source: its syntax tree, its analysis and its configuration.</summary>
    private static readonly string[] SourceNamespaces = ["Trulic.Compiler.Syntax", "Trulic.Compiler.Analysis", "Trulic.Compiler.Config", "Trulic.Compiler.Hir"];

    [Theory]
    [MemberData(nameof(Emitters))]
    public void Emitter_ReadsTheModelOnly(Type emitter)
    {
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var types = new[] { emitter }.Concat(emitter.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
        var found = new List<string>();
        foreach (var type in types)
        {
            foreach (var method in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
            {
                foreach (var parameter in method.GetParameters())
                    if (FromSource(parameter.ParameterType) is { } source)
                        found.Add($"{type.Name}.{method.Name}({parameter.Name}: {source.Name})");
                if (method is MethodInfo { ReturnType: var returned } && FromSource(returned) is { } result)
                    found.Add($"{type.Name}.{method.Name} returns {result.Name}");
            }
            foreach (var field in type.GetFields(flags))
                if (FromSource(field.FieldType) is { } source)
                    found.Add($"{type.Name}.{field.Name}: {source.Name}");
        }
        Assert.True(found.Count == 0,
            $"{emitter.Name} reads the source; a docs format reads the DocSystem only (#1381):\n" + string.Join("\n", found));
    }

    [Theory]
    [MemberData(nameof(Emitters))]
    public void EmitterSource_ImportsNoSourceNamespace(Type emitter)
    {
        // The signatures cannot see a local or a static call; the source
        // text can. Each file of the emitter, partial files included.
        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "CodeGen");
        var files = Directory.GetFiles(directory, emitter.Name + ".cs")
            .Concat(Directory.GetFiles(directory, emitter.Name + ".*.cs"))
            .ToList();
        Assert.NotEmpty(files);
        var found = (from file in files
                     from line in File.ReadLines(file).Select((text, index) => (text, index))
                     where SourceNamespaces.Any(ns => line.text.Contains(ns, StringComparison.Ordinal))
                     select $"{Path.GetFileName(file)}:{line.index + 1}: {line.text.Trim()}").ToList();
        Assert.True(found.Count == 0,
            $"{emitter.Name} names the source; a docs format reads the DocSystem only (#1381):\n" + string.Join("\n", found));
    }

    /// <summary>
    /// Redaction belongs to the model (#1392, ADR-0017): the builder makes a
    /// redacted value, and a docs format only decides how to show one. An
    /// emitter that named the policy could redact, or fail to, on its own.
    /// </summary>
    [Theory]
    [MemberData(nameof(Emitters))]
    public void EmitterSource_LeavesRedactionToTheModel(Type emitter)
    {
        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "CodeGen");
        var files = Directory.GetFiles(directory, emitter.Name + ".cs")
            .Concat(Directory.GetFiles(directory, emitter.Name + ".*.cs"))
            .ToList();
        Assert.NotEmpty(files);
        var found = (from file in files
                     from line in File.ReadLines(file).Select((text, index) => (text, index))
                     where line.text.Contains(nameof(DocRedaction), StringComparison.Ordinal)
                         || line.text.Contains(nameof(DocTaggedFields), StringComparison.Ordinal)
                     select $"{Path.GetFileName(file)}:{line.index + 1}: {line.text.Trim()}").ToList();
        Assert.True(found.Count == 0,
            $"{emitter.Name} applies redaction; the model builder does (#1392):\n" + string.Join("\n", found));
    }

    /// <summary>The type of the source that <paramref name="type"/> names, itself or as an element or argument.</summary>
    private static Type? FromSource(Type type)
    {
        if (type.HasElementType)
            return FromSource(type.GetElementType()!);
        if (type.Namespace is { } ns && SourceNamespaces.Any(source => ns == source || ns.StartsWith(source + ".", StringComparison.Ordinal)))
            return type;
        return type.IsGenericType ? type.GetGenericArguments().Select(FromSource).FirstOrDefault(found => found is not null) : null;
    }
}
