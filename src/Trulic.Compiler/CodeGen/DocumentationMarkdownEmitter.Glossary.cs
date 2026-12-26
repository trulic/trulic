using System.Text;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static partial class DocumentationMarkdownEmitter
{
    /// <summary>One row for each type, trait, shape and entity that a module exports, sorted by name, or null when none does.</summary>
    public static string? EmitGlossary(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (!HasGlossary(docs)) return null;

        var pages = new HashSet<string>(docs.Modules.Select(m => m.Name), StringComparer.Ordinal);
        var sb = new StringBuilder("# Glossary\n\n");
        sb.Append("The terms that the modules of this system declare for others to use. ")
            .Append("Each definition is the first paragraph of the description in the source.\n\n");
        WriteTable(sb,
            [("Term", "----", false), ("Kind", "----", false), ("Module", "------", false), ("Definition", "----------", false),
                ("Tags", "----", true), ("Used by", "-------", true)],
            [.. docs.Modules.SelectMany(Terms)
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.Ordinal)
                .ThenBy(t => t.Module.Name, StringComparer.Ordinal)
                .Select(t => new[]
                {
                    t.Links is null ? InlineCode(t.Name) : DeclarationLink(t.Module, t.Links.Target),
                    t.Kind,
                    ModuleLink(t.Module.Name),
                    string.IsNullOrWhiteSpace(t.Docs) ? "_No description_" : EscapePipe(FlattenWhitespace(FirstParagraph(t.Docs!))),
                    t.Tags.Count == 0 ? null : string.Join(" ", t.Tags.Select(tag => InlineCode(EscapePipe(tag.Text)))),
                    t.Links is not { UsedBy: { Count: > 0 } users } ? null : string.Join(", ", users.Select(ModuleLink)),
                })]);
        return sb.ToString();

        string ModuleLink(string module) =>
            pages.Contains(module) ? $"[{EscapeInline(module)}]({module}.md)" : EscapeInline(module);
    }

    private static bool HasGlossary(DocSystem docs) => docs.Modules.Any(m => Terms(m).Any());

    private sealed record Term(
        DocModule Module, string Kind, string Name, string? Docs, IReadOnlyList<DocTagUse> Tags, DocDeclarationLinks? Links);

    private static IEnumerable<Term> Terms(DocModule module)
    {
        var links = module.DeclarationLinks.ToLookup(l => (l.Target.Kind, l.Target.Name));
        IEnumerable<Term> Of<T>(
            string kind, IEnumerable<T> declarations, Func<T, (string Name, DocVisibility Visibility, string? Docs)> read,
            Func<T, IReadOnlyList<DocTagUse>>? tags = null) =>
            from declaration in declarations
            let term = read(declaration)
            where term.Visibility != DocVisibility.Private
            select new Term(module, kind == "alias" ? "type alias" : kind, term.Name, term.Docs, tags?.Invoke(declaration) ?? [],
                links[(kind, term.Name)].FirstOrDefault());

        return Of("alias", module.Types, d => (d.Name, d.Visibility, d.Docs))
            .Concat(Of("trait", module.Traits, d => (d.Name, d.Visibility, d.Docs)))
            .Concat(Of("union", module.Unions, d => (d.Name, d.Visibility, d.Docs)))
            .Concat(Of("enum", module.Enums, d => (d.Name, d.Visibility, d.Docs)))
            .Concat(Of("error", module.Errors, d => (d.Name, d.Visibility, d.Docs)))
            .Concat(Of("shape", module.Shapes, d => (d.Name, d.Visibility, d.Docs), d => d.Tags))
            .Concat(Of("entity", module.Entities, d => (d.Name, d.Visibility, d.Docs), d => d.Tags));
    }

    private static string FirstParagraph(string docs) =>
        string.Join("\n", docs.Split('\n').TakeWhile(line => !string.IsNullOrWhiteSpace(line)));
}
