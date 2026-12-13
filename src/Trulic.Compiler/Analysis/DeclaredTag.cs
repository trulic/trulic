using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>A tag of a module an analysis reads, with the facts the attribute a tag application emits as needs. A reader
/// outside <c>Analysis/</c> reads these facts, not <see cref="Declaration"/>, which stays the written node until
/// <c>Ast/</c> goes (#1651).</summary>
internal sealed record DeclaredTag(TagDecl Declaration)
{
    public string Name => Declaration.Name;

    public bool Propagates => Declaration.Propagates;

    public IReadOnlyList<string> Blocks => Declaration.Blocks;

    /// <summary>The fields of the tag, by name, in declaration order.</summary>
    public IReadOnlyList<string> FieldNames => [.. Declaration.Fields.Select(declared => declared.Name)];

    /// <summary>The tags <paramref name="modules"/> declare, by name; the first module that declares a name wins.</summary>
    public static IReadOnlyDictionary<string, DeclaredTag> ByName(IEnumerable<ModuleDecl> modules)
    {
        var tags = new Dictionary<string, DeclaredTag>(StringComparer.Ordinal);
        foreach (var tag in modules.SelectMany(module => module.Declarations).OfType<TagDecl>())
            if (!tags.ContainsKey(tag.Name))
                tags.Add(tag.Name, new DeclaredTag(tag));
        return tags;
    }
}
