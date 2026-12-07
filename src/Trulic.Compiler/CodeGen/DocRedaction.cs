using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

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
