using System.ComponentModel;

namespace Trulic.Compiler.Docs;

public sealed record DocEventSite(string Module, string Kind, string Name,
    [property: DocOptional]
    [property: Description("Declaration anchor. Absent for a referenced module without a page in this build.")]
    string? Anchor)
{
    [DocOptional]
    [Description("The command key when this machine emits the event.")]
    public string? Command { get; init; }
    [DocOptional]
    [Description("Event fields in recipient identity order. An unkeyed fact group receives events from the host.")]
    public string? By { get; init; }
    [DocOptional]
    [Description("The incoming event case whose fact arrow can emit this event.")]
    public string? On { get; init; }
    internal string Label => $"{Module}.{Name}" + (Command is null ? "" : "." + Command);
}

public sealed record DocEventCase(string Module, string Union, string Case,
    [property: Description("Commands and functions that name this case, including callers. A rejection can discard the event.")]
    IReadOnlyList<DocEventSite> Emitters,
    [property: Description("Commands and functions that emit a value of this union whose case is unknown, and their callers. Excludes functions already in emitters.")]
    IReadOnlyList<DocEventSite> PossibleEmitters,
    [property: Description("Machines with a fact group that takes this case, including unchanged arrows. Only keyed fact groups receive automatic delivery.")]
    IReadOnlyList<DocEventSite> Handlers)
{
    internal string QualifiedName => $"{Module}.{Union}.{Case}";
    internal bool HostSupplied => Emitters.Count == 0 && PossibleEmitters.Count == 0 && Handlers.Count > 0;
}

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
    internal bool ListingWithheld { get; init; }
    internal IReadOnlyList<DocLexeme>? Listing { get; init; }

    [Description("The module constants the declaration reads, its checks, rules and verify blocks included. Sorted by module, then name. Empty when it reads none.")]
    public IReadOnlyList<DocDeclarationTarget> Reads { get; init; } = [];
}

/// <summary>What a tool needs to tell which code changed between two builds, also below a page that leaves the code out.</summary>
public sealed record DocCode(
    [property: Description("Qualified name, such as `Shop.Orders.Order`. A transition and a named example follow their type: `Shop.Orders.Order.Pay`.")]
    string Name,
    [property: Description("The kind of a declaration, or `transition`, `example`, or `transitions` for the parts of a `transitions` block that all its transitions share.")]
    string Kind,
    [property: DocOptional]
    [property: Description("SHA-256 hex digest of the own code, without layout, documentation, labels, tags, examples and claims. Absent when the code holds a protected value.")]
    string? Digest,
    [property: DocOptional]
    [property: Description("Qualified names of what the code uses: the body and the checks of a function, the fields, cases and checks of a type. Sorted.")]
    IReadOnlyList<string> Uses)
{
    [DocOptional]
    [Description("Qualified names of the types that the parameters, the result and the rejections name, and of the type that holds a transition or a named example. Sorted.")]
    public IReadOnlyList<string> Signature { get; init; } = [];
}
