using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

internal static class DocRedaction
{
    public const string Placeholder = "[redacted]";

    public static HashSet<string> CollectRedactingTagNames(IReadOnlyList<ModuleDecl> modules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { "Secret" };
        foreach (var module in modules)
            foreach (var tag in module.Declarations.OfType<TagDecl>())
                if (tag.Blocks.Count > 0)
                    names.Add(tag.Name);
        return names;
    }

    /// <summary>The tags whose values a page hides: <c>Secret</c> and each tag that blocks a target.</summary>
    public static HashSet<string> CollectRedactingTagNames(IEnumerable<BoundModule> modules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { "Secret" };
        foreach (var module in modules)
            foreach (var tag in module.DeclarationsOf<BoundTagDecl>())
                if (tag.Blocks.Length > 0)
                    names.Add(tag.Name);
        return names;
    }

    public static bool ShouldRedact(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyCollection<string> redactingTagNames)
    {
        foreach (var tag in tags)
            if (redactingTagNames.Contains(tag.Name))
                return true;
        return false;
    }

    public static bool ShouldRedact(IEnumerable<BoundTag> tags, IReadOnlyCollection<string> redactingTagNames) =>
        tags.Any(tag => redactingTagNames.Contains(tag.Name));
}
