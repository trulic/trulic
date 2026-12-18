using System.ComponentModel;

namespace Trulic.Compiler.Docs;

public sealed record DocDeclarationTarget(string Module,
    [property: Description("Declaration kind; `alias` names an entry in the module's `types` section, and `const` an entry in its `constants` section.")]
    string Kind, string Name, string Anchor);

public sealed record DocTypePart(string Text, [property: DocOptional] DocDeclarationTarget? Target);

public sealed record DocTypeText(string Text, IReadOnlyList<DocTypePart> Parts);

public sealed record DocDeclarationLinks(
    DocDeclarationTarget Target,
    [property: Description("Sorted distinct cross-module users of this declaration. Empty when no module references it.")]
    IReadOnlyList<string> UsedBy,
    [property: Description("Direct accessible declared function calls, including own checks; excludes construction and verify-row calls. Empty for a non-function or sink.")]
    IReadOnlyList<DocDeclarationTarget> Calls,
    [property: Description("Called by Trulic functions: static inverse of Calls, including local callers; excludes host callers. Distinct from measured caller-credit rows.")]
    IReadOnlyList<DocDeclarationTarget> CalledBy,
    [property: Description("Displayed type spellings and ordered linkable parts, sorted by spelling. Punctuation, built-ins, type parameters and unresolved names have no target.")]
    IReadOnlyList<DocTypeText> Types)
{
    internal IReadOnlyList<DocLexeme>? Listing { get; init; }

    [Description("The module constants the declaration reads, its checks, rules and verify blocks included. Sorted by module, then name. Empty when it reads none.")]
    public IReadOnlyList<DocDeclarationTarget> Reads { get; init; } = [];
}
