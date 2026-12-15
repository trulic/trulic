using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

internal static class DocRedaction
{
    public const string Placeholder = "[redacted]";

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

    public static bool ShouldRedact(IEnumerable<BoundTag> tags, IReadOnlyCollection<string> redactingTagNames) =>
        tags.Any(tag => redactingTagNames.Contains(tag.Name));
}
