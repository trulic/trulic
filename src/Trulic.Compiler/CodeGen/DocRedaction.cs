using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Generated-docs disclosure policy (ADR-0017, #406). Documentation is an
/// "emitted artifact" under §9, so a tagged value — one bound to a field or
/// parameter, or returned by a function whose return carries a
/// <c>blocks [...]</c> tag (canonically <c>@Secret</c>) — must never appear in
/// the Markdown or JSON doc artifact. The redaction is <b>always-on and
/// non-configurable</b>: such sample values in <c>example</c> blocks and verify
/// literals are replaced with <see cref="Placeholder"/>. <c>@PII</c> is rendered as-is — example values are
/// authored, public documentation (the governance docs state that stance).
/// </summary>
internal static class DocRedaction
{
    /// <summary>The visible marker substituted for a redacted value in Markdown
    /// and in verify-input arrays. In JSON <c>example</c> assignments the value
    /// is dropped and the entry is flagged <c>"redacted": true</c> instead.</summary>
    public const string Placeholder = "[redacted]";

    /// <summary>
    /// The set of tag names whose applications force redaction: any tag declared
    /// with a <c>blocks [...]</c> clause, plus <c>Secret</c> by name so the
    /// guarantee holds even for an undeclared or differently-declared
    /// <c>@Secret</c>. Collected across the whole module graph so a tag imported
    /// from another module still redacts.
    /// </summary>
    public static HashSet<string> CollectRedactingTagNames(IReadOnlyList<ModuleDecl> modules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { "Secret" };
        foreach (var module in modules)
            foreach (var tag in module.Declarations.OfType<TagDecl>())
                if (tag.Blocks.Count > 0)
                    names.Add(tag.Name);
        return names;
    }

    /// <summary>True when any of <paramref name="tags"/> forces redaction.</summary>
    public static bool ShouldRedact(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyCollection<string> redactingTagNames)
    {
        foreach (var tag in tags)
            if (redactingTagNames.Contains(tag.Name))
                return true;
        return false;
    }
}
