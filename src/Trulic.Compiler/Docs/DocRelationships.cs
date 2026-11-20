using System.ComponentModel;

namespace Trulic.Compiler.Docs;

/// <summary>A declaration's destination in every documentation format.</summary>
public sealed record DocDeclarationTarget(string Module,
    [property: Description("Declaration kind; `alias` names an entry in the module's `types` section.")]
    string Kind, string Name, string Anchor);

/// <summary>One independently linkable part of type text.</summary>
public sealed record DocTypePart(string Text, [property: DocOptional] DocDeclarationTarget? Target);

/// <summary>A type's displayed spelling and its ordered text parts.</summary>
public sealed record DocTypeText(string Text, IReadOnlyList<DocTypePart> Parts);

/// <summary>The static relationships and type text of one declaration.</summary>
public sealed record DocDeclarationLinks(
    DocDeclarationTarget Target,
    [property: Description("Sorted distinct cross-module users of this declaration. Empty when no module references it.")]
    IReadOnlyList<string> UsedBy,
    [property: Description("Direct accessible declared function calls, including own checks; excludes construction and verify-row calls. Empty for a non-function or sink.")]
    IReadOnlyList<DocDeclarationTarget> Calls,
    [property: Description("Called by Trulic functions: static inverse of Calls, including local callers; excludes host callers. Distinct from measured caller-credit rows.")]
    IReadOnlyList<DocDeclarationTarget> CalledBy,
    [property: Description("Displayed type spellings and ordered linkable parts, sorted by spelling. Punctuation, built-ins, type parameters and unresolved names have no target.")]
    IReadOnlyList<DocTypeText> Types);
