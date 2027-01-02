using System.ComponentModel;
using Trulic.Compiler.Analysis;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

[Description("The documentation artifact `trulic compile` writes as `docs/generated/docs.json`: the typed doc model of the whole system, which every docs format renders.")]
public sealed record DocSystem(
    [property: DocConst(DocSystem.ArtifactVersion)]
    [property: Description("Artifact schema version. Each change of the shape bumps it and adds an entry to `docs/spec/doc-artifact.CHANGELOG.md`.")]
    string Version,
    [property: DocConst(DocSystem.ExactNumericModel)]
    [property: Description("Exact numeric arithmetic contract; see language reference section 4.8.")]
    string NumericModel,
    [property: DocOptional]
    [property: Description("The measured evidence of the whole system. Present when the build ran its claims.")]
    DocOwnerEvidence? Evidence,
    IReadOnlyList<DocModule> Modules,
    [property: Description("Cross-module declaration references, including direct declared function calls. Sorted by module, kind and name.")]
    IReadOnlyList<DocReferenceEdge> ReferenceIndex,
    [property: Description("One entry per identifier a `fulfills` annotation names anywhere in the system, with every function, verification and transition that claims it.")]
    IReadOnlyList<DocRequirement> Requirements,
    [property: Description("One entry per tag the system declares or applies: its declarations, its application sites and the functions a propagating tag flows through. A tag applied but never declared has an empty `declaredIn`.")]
    IReadOnlyList<DocTagGovernance> TagGovernance,
    [property: Description("The `trackers` map of `trulic.json`: a reference prefix (`REQ`, `GH`) and the URL template its identifiers link to, where `{id}` stands for the identifier.")]
    IReadOnlyDictionary<string, string> Trackers)
{
    public const string ArtifactVersion = "0.88";

    [DocOptional]
    [Description("Business questions and decisions. A restricted entry discloses only its status.")]
    public IReadOnlyList<DocDecision> Decisions { get; init; } = [];

    [DocOptional]
    public DocWorkTotals? Work => DocWorkTotals.Of(Modules.Select(module => module.Work));

    [DocOptional]
    public DocWeakEvidence? WeakEvidence => DocWeakEvidence.Of(Modules.Select(module => module.WeakRules));

    [DocOptional]
    [Description("Cases of unions that functions emit or machines take as facts. Sorted by declaring module, union and case.")]
    public IReadOnlyList<DocEventCase> Events { get; init; } = [];

    [DocOptional]
    [Description("Optional wording of disclosed rules. The rules and their evidence stand on their own.")]
    public DocExplanations? Explanations { get; init; }

    public const string ExactNumericModel = "exact-rational-v1";

    [DocOptional]
    [Description("The outcome of the `trulic compile` attempt that produced this documentation set, reported separately from per-claim verdicts. Present when written by a build.")]
    public DocBuildStatus? Build { get; init; }

    [DocOptional]
    [Description("Identity of the domain revision these views describe, used to match evidence and release records without mixing stale results (#1767).")]
    public DocRevision? Revision { get; init; }

    [DocOptional]
    [Description("The code of each declaration of the project and of the projects that it references, with each transition and each named example. Sorted by name, then kind.")]
    public IReadOnlyList<DocCode> Code { get; init; } = [];

    [DocOptional]
    [Description("The other files that the build wrote beside this one, sorted by name. `trulic release` refuses a folder whose files differ from them.")]
    public IReadOnlyList<DocFile> Files { get; init; } = [];
}

public sealed record DocFile(
    string Name,
    [property: Description("SHA-256 hex digest of the text, with LF line ends.")]
    string Sha256);

public sealed record DocRevision(
    [property: Description("SHA-256 hex digest of the canonical Trulic source texts in this system.")]
    string SourceDigest,
    [property: Description("SHA-256 hex digest of the combined logic hashes across executable targets in this system.")]
    string LogicDigest,
    [property: Description("The version of Trulic that generated this artifact.")]
    string Toolchain,
    [property: DocOptional]
    [property: Description("Revision digest recorded by the verification evidence, when supplied.")]
    string? EvidenceRevision,
    [property: DocOptional]
    [property: Description("True when evidence lacks the matching source digest. The artifact withholds those results.")]
    bool StaleEvidence)
{
    [DocOptional]
    [Description("Digest of source disclosure, source paths, review records and cited files for local inspection.")]
    public string? ReviewDigest { get; init; }

    internal const string DevelopmentBuild = "development build";

    /// <summary>The <see cref="Toolchain"/> as a page shows it. A build between two releases gets a new version with each
    /// commit, and a repository can commit its pages.</summary>
    internal string ReleaseOrDevelopment() => Config.ToolchainVersion.ReleaseOf(Toolchain) ?? DevelopmentBuild;

    [DocOptional]
    [Description("The settings that differ from their default and can change the library, its evidence or which result stops the build: those of `trulic.json`, with the options of this build over them.")]
    public IReadOnlyList<DocSetting> Settings { get; init; } = [];

    [DocOptional]
    [Description("SHA-256 hex digest of the C# files that the `impl` clauses of the project and of the projects that it references bind. Absent when they bind none.")]
    public string? ImplDigest { get; init; }

    [DocOptional]
    [Description("The revision of each workspace member. Absent in the docs of one project.")]
    public IReadOnlyList<DocProjectRevision> Projects { get; init; } = [];
}

public sealed record DocProjectRevision(
    [property: Description("The folder of the workspace member.")]
    string Project,
    [property: Description("SHA-256 hex digest of the Trulic source texts of the member and of the projects it references.")]
    string SourceDigest,
    [property: DocOptional]
    [property: Description("SHA-256 hex digest of the C# files that the `impl` clauses of the member and of the projects that it references bind. Absent when they bind none.")]
    string? ImplDigest);

public sealed record DocSetting(
    [property: DocOptional]
    [property: Description("The folder of the workspace member with the setting. Absent in the docs of one project.")]
    string? Project,
    [property: Description("The path of the key in `trulic.json`, such as `verify.failOn`.")]
    string Name,
    string Value);

public sealed record DocLifecycle(
    [property: Description("How new values enter the domain: `init-state`, `seed`, `creation-arrows`, `checked`, or `none`.")]
    string CreationMode,
    [property: DocOptional]
    [property: Description("Declared initial state (`init <State>`), when present.")]
    string? InitState,
    [property: Description("Accepted creation inputs and entry points.")]
    IReadOnlyList<string> CreationInputs,
    [property: Description("Accepted restoration inputs through `DomainRestorer`.")]
    IReadOnlyList<string> RestorationInputs,
    [property: Description("Host choice point separating ordinary creation readers from explicit persistence restoration.")]
    string HostChoicePoint,
    [property: DocOptional]
    [property: Description("States reachable from the declared creation entry through declared transitions, without those that a complete search rules out.")]
    IReadOnlyList<string> ReachableStates,
    [property: DocOptional]
    [property: Description("Declared states that no history from `init` enters, but restorable through `DomainRestorer` if they pass current checks.")]
    IReadOnlyList<string> RestorableOnlyStates,
    [property: DocOptional]
    [property: Description("For records with transitions: per-action field mutation table showing which fields each action changes and which it preserves (including `=> unchanged` edits).")]
    IReadOnlyList<DocActionFieldEffects> FieldEffects);

public sealed record DocActionFieldEffects(
    [property: Description("The transition action name.")]
    string Action,
    [property: Description("Source states from which this action can run (or `init` / `_`).")]
    IReadOnlyList<string> FromStates,
    [property: DocOptional]
    [property: Description("True when at least one arrow of this action leaves the governed status unchanged (`=> unchanged`).")]
    bool PreservesStatus,
    [property: Description("Per-field effect across every declared field of the record, in declaration order.")]
    IReadOnlyList<DocFieldEffect> Fields);

public sealed record DocFieldEffect(
    string Field,
    [property: Description("`changed` when the action updates this field, or `preserved` when it leaves the field intact.")]
    string Effect);

public sealed record DocModule(
    [property: Description("The module's fully qualified dotted name.")]
    string Name,
    [property: Description("True for an `extern module`.")]
    bool IsExtern,
    [property: DocOptional]
    [property: Description("The measured evidence of the module. Present when the build ran its claims.")]
    DocOwnerEvidence? Evidence,
    [property: Description("Every executable outcome owner of the module: each function with a body or checks, each check owner, and each transition and fact group.")]
    IReadOnlyList<DocOutcomeOwner> OutcomeOwners,
    [property: DocOptional]
    [property: Description("The C# namespace generated code lands in, when a `namespace_prefix` moves it away from the module name.")]
    string? EmitNamespace,
    [property: DocOptional]
    [property: Description("Host C# implementation files an extern module's `impl \"…\"` clause binds, relative to the declaring file.")]
    IReadOnlyList<string> ImplPaths,
    [property: DocOptional]
    [property: Description("The `rationale { … }` body, trimmed. Absent when the module declares none; empty when the block is empty.")]
    string? Rationale,
    [property: Description("Modules imported by this module. Always present (empty array when the module has no imports) so consumers can iterate unconditionally.")]
    IReadOnlyList<DocImport> Imports,
    IReadOnlyList<DocTag> Tags,
    IReadOnlyList<DocTypeAlias> Types,
    IReadOnlyList<DocTrait> Traits,
    IReadOnlyList<DocUnion> Unions,
    [property: Description("Closed constant sets (`enum`, #353). Always present; empty when the module declares none.")]
    IReadOnlyList<DocEnumeration> Enums,
    IReadOnlyList<DocError> Errors,
    IReadOnlyList<DocShape> Shapes,
    IReadOnlyList<DocEntity> Entities,
    IReadOnlyList<DocFunction> Functions,
    [property: Description("Module constants (`const`), in source order. Always present; empty when the module declares none.")]
    IReadOnlyList<DocConstant> Constants,
    [property: Description("What the module's claims rest on, ordered by kind, then declaration, then subject. An empty list states that nothing is trusted.")]
    IReadOnlyList<TrustEntry> Trust,
    [property: DocOptional]
    [property: Description("The worst outcome across the module's claims. Absent when the build ran no claims.")]
    DocModuleBadge? Badge)
{
    [DocOptional]
    [Description("Generated questions for public rules, in review order. Each observation comes from a replay in this build.")]
    public IReadOnlyList<DocPolicyQuestion> PolicyQuestions { get; init; } = [];

    [Description("Sorted distinct modules that import this module, including imports with no declaration reference. Empty when none import it.")]
    public IReadOnlyList<string> UsedBy { get; init; } = [];

    [DocOptional]
    [Description("Each example and `forall` claim of the module with its result. Present when the build ran its claims.")]
    public DocModuleSummary? Summary { get; init; }

    [DocOptional]
    public DocVerificationWork? Work { get; init; }

    [JsonIgnore] internal DocWeakEvidence WeakRules { get; init; } = DocWeakEvidence.None;

    /// <summary>The errors that each parser of the module gives. Filled for the <c>openapi</c> format alone, which writes
    /// them to a file of their own.</summary>
    [JsonIgnore] internal IReadOnlyList<Lowering.ParseErrors> ParseErrors { get; init; } = [];

    [DocOptional]
    [Description("The workspace member that declares the module: its folder relative to the workspace, with `/` between segments. Present only in the docs a workspace compile writes.")]
    public string? Project { get; init; }

    [DocOptional]
    [Description("The source file relative to the owning project with / between segments. Present only for an eligible local link in links or embedded mode.")]
    public string? SourceFile { get; init; }

    internal static bool IsSourceFile(string path) =>
        path.EndsWith(".trulic", StringComparison.OrdinalIgnoreCase)
        && !path.Contains('\\') && !path.Any(char.IsControl)
        && !(path.Length >= 3 && path[1] == ':' && path[2] == '/' && path[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
        && path.Split('/').All(part => part is not ("" or "." or ".."));

    [Description("Static declaration targets, relationships and displayed type parts, sorted by kind and name. Empty for an empty module.")]
    public IReadOnlyList<DocDeclarationLinks> DeclarationLinks { get; init; } = [];
}

[JsonConverter(typeof(DocEnumConverter<DocModuleBadge>))]
public enum DocModuleBadge
{
    NoClaims,

    NoResult,
    Verified,
    Refused,
    Unverified,
    Failed,
}

public sealed record DocOutcomeOwner(
    [property: Description("The owner's identity, as evidence and the mutation baseline name it.")]
    string Target,
    DocOutcomeOwnerKind Kind,
    [property: Description("The fully qualified name of the declaration whose page section shows the owner: the function, the checked type, or the shape, entity or union that holds the transition or fact group.")]
    string Declaration,
    [property: DocOptional]
    [property: Description("The transition, with its parameters where the name is overloaded, or the union of the fact group. Absent for a function and for a declaration's checks.")]
    string? Name,
    [property: DocRange(1)]
    [property: Description("Cyclomatic complexity.")]
    int Cc,
    [property: DocOptional]
    DocOwnerEvidence? Evidence,
    [property: DocOptional]
    [property: Description("Measured executable lines. Present when the build ran its claims.")]
    int? Lines,
    [property: DocOptional]
    [property: Description("Measured outcomes. Present when the build ran its claims.")]
    int? Outcomes);

[JsonConverter(typeof(DocEnumConverter<DocOutcomeOwnerKind>))]
public enum DocOutcomeOwnerKind { Function, Check, Facts, Transition }

public sealed record DocImport(
    [property: Description("Dotted path of the imported module (e.g. `Examples.Shared`).")]
    string Module,
    [property: DocOptional]
    [property: Description("The `as` alias, when the import writes one.")]
    string? Alias,
    [property: DocOptional]
    [property: Description("The names a selective import lists.")]
    IReadOnlyList<string> Symbols);

[JsonConverter(typeof(DocEnumConverter<DocVisibility>))]
public enum DocVisibility { Public, Internal, Private }

public sealed record DocTag(
    string Name,
    bool Propagates,
    [property: Description("Whether the declaration specifies `redacts`.")]
    bool Redacts,
    [property: DocOptional]
    [property: Description("Destination tags that must not receive values with this tag.")]
    IReadOnlyList<string> Blocks,
    [property: DocOptional]
    [property: Description("Typed tag parameters.")]
    IReadOnlyList<DocField> Fields);

public sealed record DocTagUse(
    [property: Description("The tag's name, without `@`.")]
    string Name,
    [property: Description("The application as written, `@` and arguments included: `@DataOwner(Team: \"Compliance\")`.")]
    string Text);

public sealed record DocField(
    string Name,
    [property: Description("The type as written, generic arguments included.")]
    string Type,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    [property: Description("Tag applications on the field, in source order.")]
    IReadOnlyList<DocTagUse> Tags);

public sealed record DocCheck(
    [property: DocOptional]
    [property: Description("The author's label, written between `check` and the condition.")]
    string? Label,
    [property: Description("Stable anchor fragment: the label when the check has one (`#/types/Age/check/at-least-18`), else its position (`#/types/Age/check/0`). Repeated transition routes add `/arrow/N` before `/check`, in source order. Graph and coverage use the same fragment.")]
    string Anchor,
    [property: Description("The guard, as written.")]
    string Condition,
    [property: Description("The rejection value, as written. A rejection that reads a value is followed by the declared error it rejects with (`Kind.Bad: Fault`).")]
    string Rejects,
    [property: DocOptional]
    [property: Description("On a type alias's, a shape's or an entity's check: the rejection the check raises, scoped to the type when the name is its own (`WireId.OutOfRange`).")]
    string? Rejection,
    [property: DocOptional]
    [property: Description("The check's message: the `because` text or the string written after an inline rejection name.")]
    string? Message,
    [property: DocOptional]
    [property: Description("The `because \"…\"` rationale.")]
    string? Because)
{
    [DocOptional]
    public DocDecisionLocation? DecisionTarget { get; init; }

    [DocOptional]
    [Description("Qualified names of what the condition uses. Absent when it hides a protected value.")]
    public IReadOnlyList<string> Uses { get; init; } = [];
}

public sealed record DocTypeAlias(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: Description("Rendered base type including generic arguments (e.g. `Option<Instant>`).")]
    string BaseType,
    [property: DocOptional]
    IReadOnlyList<DocCheck> Checks,
    [property: Description("The alias's `verify` blocks, which construct values of it.")]
    IReadOnlyList<DocVerification> Verifications);

[Description("A module constant: one typed value the build computes once, before any reader uses it.")]
public sealed record DocConstant(
    string Name,
    [property: Description("`public`, or `private` when only its own module reads it.")]
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: Description("The declared type as written.")]
    string Type,
    [property: Description("The initializer as canonical source, with each value that a field with a redacting tag holds redacted. Redacted as a whole when the constant carries a tag with `redacts`, or reads a protected value.")]
    DocValue Definition,
    [property: DocOptional]
    [property: Description("The value the build computes, as canonical source. Redacted when `definition` redacts any part. Absent when the value has no literal spelling, such as a record, or when the build cannot compute it.")]
    DocValue? Value,
    [property: DocOptional]
    IReadOnlyList<DocTagUse> Tags);

public sealed record DocTrait(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    IReadOnlyList<DocField> Fields);

public sealed record DocUnion(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    [property: Description("Generic type-parameter names.")]
    IReadOnlyList<string> TypeParams,
    [property: Description("The inline cases alone, in declaration order.")]
    IReadOnlyList<DocVariant> Variants,
    [property: Description("Every case in declaration order: each type case, then each inline case.")]
    IReadOnlyList<DocUnionCase> Cases,
    [property: DocOptional]
    [property: Description("The union's own `transitions` block, where the whole value is the state.")]
    DocTransitionGraph? TransitionGraph,
    [property: DocOptional]
    [property: Description("The coverage matrix of the declaration's `transitions` block: what each command does from each state. Omitted when the declaration has no block, the block declares no command, or the governed union's states are not known in this module.")]
    DocTransitionCoverage? TransitionCoverage)
{
    [DocOptional]
    [Description("Creation, restoration, reachability, and host choice point summary for governed unions (#1767).")]
    public DocLifecycle? Lifecycle { get; init; }
}

public sealed record DocVariant(
    string Name,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    IReadOnlyList<DocField> Fields,
    [property: DocOptional]
    [property: Description("True for a variant code generation adds (`Unexpected` on an error an extern rejects with).")]
    bool Injected);

public sealed record DocUnionCase(
    [property: Description("The name a pattern and the wire tag use.")]
    string Name,
    [property: Description("`type` for a case named by an existing type, `inline` for a variant the union declares.")]
    DocUnionCaseKind Kind,
    [property: DocOptional]
    [property: Description("The type a type case holds.")]
    string? Type,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    [property: Description("An inline case's payload fields. Absent for a type case, whose value is a value of its type, and for an inline case with no payload.")]
    IReadOnlyList<DocField> Fields);

[JsonConverter(typeof(DocEnumConverter<DocUnionCaseKind>))]
public enum DocUnionCaseKind { Type, Inline }

public sealed record DocEnumeration(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: DocNonEmpty]
    IReadOnlyList<DocEnumMember> Members);

public sealed record DocEnumMember(
    string Name,
    [property: DocOptional]
    string? Docs,
    [property: DocSigned]
    [property: Description("The stored value, the host numbering an unwritten member takes included.")]
    long Value,
    [property: DocOptional]
    [property: Description("The wire string, when it differs from the name.")]
    string? Alias)
{
    [JsonIgnore] public string WireString => Alias ?? Name;
}

public sealed record DocError(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: Description("The effective variants: the declared ones and those code generation adds.")]
    IReadOnlyList<DocVariant> Variants);

public sealed record DocShape(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    [property: Description("Generic type-parameter names introduced by the shape (e.g. `[\"T\"]` for `shape Page<T>`). Omitted for a non-generic shape. Inside a check these are opaque: only type-agnostic operations are allowed on a type-parameter value (TRULIC2089).")]
    IReadOnlyList<string> TypeParams,
    [property: DocOptional]
    [property: Description("Implemented trait references.")]
    IReadOnlyList<string> Traits,
    [property: DocOptional]
    [property: Description("Tags applied to the shape itself.")]
    IReadOnlyList<DocTagUse> Tags,
    IReadOnlyList<DocField> Fields,
    [property: DocOptional]
    IReadOnlyList<DocCheck> Checks,
    [property: DocOptional]
    [property: Description("`implement` blocks: trait-field alias mappings documenting how the shape satisfies a trait contract when field names differ. Omitted when there are none.")]
    IReadOnlyList<DocImplementBlock> ImplementBlocks,
    IReadOnlyList<DocExample> Examples,
    [property: Description("The shape's `transitions` block, or null when it declares none.")]
    DocTransitionGraph? TransitionGraph,
    [property: DocOptional]
    [property: Description("The coverage matrix of the declaration's `transitions` block: what each command does from each state. Omitted when the declaration has no block, the block declares no command, or the governed union's states are not known in this module.")]
    DocTransitionCoverage? TransitionCoverage)
{
    [DocOptional]
    [Description("Creation, restoration, reachability, and action-by-field mutation summary (#1767).")]
    public DocLifecycle? Lifecycle { get; init; }
}

public sealed record DocEntity(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    [property: Description("Generic type-parameter names introduced by the entity. Omitted for a non-generic entity. An identity field may not be a generic (type-argument-bearing) type (TRULIC2090); identity stays a scalar or alias key.")]
    IReadOnlyList<string> TypeParams,
    [property: DocOptional]
    IReadOnlyList<string> Traits,
    [property: DocOptional]
    [property: Description("Entity-level tag applications rendered in full (e.g. `@DataOwner(Team: \"Compliance\")`). Omitted when the entity carries none.")]
    IReadOnlyList<DocTagUse> Tags,
    [property: Description("The fields that identify an instance.")]
    IReadOnlyList<string> IdentityFields,
    IReadOnlyList<DocField> Fields,
    [property: DocOptional]
    IReadOnlyList<DocCheck> Checks,
    [property: DocOptional]
    [property: Description("`implement` blocks: trait-field alias mappings documenting how the entity satisfies a trait contract when field names differ. Omitted when there are none.")]
    IReadOnlyList<DocImplementBlock> ImplementBlocks,
    IReadOnlyList<DocExample> Examples,
    [property: Description("The entity's `transitions` block, or null when it declares none.")]
    DocTransitionGraph? TransitionGraph,
    [property: DocOptional]
    [property: Description("The coverage matrix of the declaration's `transitions` block: what each command does from each state. Omitted when the declaration has no block, the block declares no command, or the governed union's states are not known in this module.")]
    DocTransitionCoverage? TransitionCoverage)
{
    [DocOptional]
    [Description("Creation, restoration, reachability, and action-by-field mutation summary (#1767).")]
    public DocLifecycle? Lifecycle { get; init; }
}

public sealed record DocImplementBlock(
    [property: Description("Trait whose contract the block maps onto the declaring shape/entity.")]
    string Trait,
    IReadOnlyList<DocTraitMapping> Mappings);

public sealed record DocTraitMapping(
    [property: Description("Field name declared by the trait.")]
    string TraitField,
    [property: Description("Dot-separated path on the shape/entity that supplies the trait field's value.")]
    string Source);

public sealed record DocExample(
    string Name,
    [property: DocOptional]
    [property: Description("The type written after the example's name.")]
    string? Type,
    [property: DocOptional]
    [property: Description("Documentation from a `///` comment on the example.")]
    string? Docs,
    [property: DocOptional]
    [property: Description("Field assignments, in source order.")]
    IReadOnlyList<DocExampleAssignment> Assignments)
{
    [DocOptional]
    [Description("On a record whose state machine declares `init`: `initial` when the example is in that state, else `assumed`. An example states an assumed state, and is no evidence that a transition reaches it.")]
    public string? StartKind { get; init; }
}

public sealed record DocExampleAssignment(
    [property: Description("Dot-separated field path.")]
    string Path,
    [property: Description("The value written at the path. At a field that carries a tag with `redacts` it is `redacted`.")]
    DocValue Value,
    [property: DocOptional]
    [property: Description("The value's type when its text does not name it, which the page shows beside it. Absent for a redacted value.")]
    string? InferredType);

public sealed record DocPathValue(
    [property: Description("The field the update sets, dotted for a nested path.")]
    string Path,
    [property: Description("The new value, rendered as source.")]
    string Value);

public sealed record DocFunction(
    string Name,
    [property: DocOptional]
    string? Docs,
    DocFunctionKind Kind,
    [property: Description("Who can reach the function (#1247). A `pure` or `contextual` function is `public`, or `private` when written so: only its own module calls it, and the host does not. An `extern` is `internal` (bare `extern`, library-internal) or `public` (`public extern`, host-callable, ADR-0005).")]
    DocVisibility Visibility,
    [property: DocOptional]
    [property: Description("An extern's `because \"…\"` clause: what the domain relies on in the host implementation.")]
    string? Because,
    [property: DocOptional]
    [property: Description("True when the call graph reaches an `extern`, so a `verify … forall` claim on it cannot be proven (TRULIC3013).")]
    bool ReachesExtern,
    string Returns,
    [property: DocOptional]
    [property: Description("The obligation map of a function with a body.")]
    DocObligations? Obligations,
    [property: DocOptional]
    [property: Description("Tags applied to the return type.")]
    IReadOnlyList<DocTagUse> ReturnTags,
    IReadOnlyList<DocParam> Params,
    [property: DocOptional]
    [property: Description("The `rejects` clause as written; channels are joined with ` | `.")]
    string? Rejects,
    [property: DocOptional]
    [property: Description("Each channel of the `rejects` clause, in order.")]
    IReadOnlyList<string> RejectsChannels,
    [property: DocOptional]
    IReadOnlyList<string> Capabilities,
    [property: DocOptional]
    IReadOnlyList<DocCheck> Checks,
    [property: DocOptional]
    [property: Description("Every reference the function and its verify blocks fulfil, without repeats.")]
    IReadOnlyList<string> Fulfills,
    [property: DocOptional]
    [property: Description("The rule the body states, which a page shows above the examples. Absent for an extern or when disclosure would require a withheld implementation.")]
    DocRule? Rule,
    IReadOnlyList<DocVerification> Verifications,
    [property: DocOptional]
    [property: Description("`verify … forall` blocks (§6.9). The bindings are each claim's complete value scope. Z3 proves each claim, and when Z3 refuses, the sampler draws inputs within the bindings' domains. Omitted when the function declares none.")]
    IReadOnlyList<DocForallClaim> ForallClaims,
    [property: DocOptional]
    [property: Description("The rows of other functions that took this function's outcomes. Present when the build measured them.")]
    DocCallerRows? Callers)
{
    [DocOptional, Description("What selected built-in operations in the disclosed rule do with order, limits and absent results. Each operation appears once, in name order.")]
    public IReadOnlyList<DocOperation> Operations { get; init; } = [];

    [DocOptional, Description("Tags on the implementation, separate from parameter and return tags.")]
    public IReadOnlyList<DocTagUse> Tags { get; init; } = [];

    [DocOptional, Description("When present, the guide withholds this implementation and gives only counts by verification result.")]
    public DocProtectedImplementation? Protected { get; init; }

    [DocOptional, Description("Limits that Trulic found in the current code and that no claim states. They are no requirements and no evidence for one. Omitted for a protected rule, and when the build found none or did not look.")]
    public IReadOnlyList<DocDiscoveredLimit> DiscoveredLimits { get; init; } = [];
}

public sealed record DocOperation(string Name, string Behavior);

[Description("A limit that every result of the rule keeps in the current code. The results can stay inside it without reaching it.")]
public sealed record DocDiscoveredLimit(
    [property: Description("Whether each result is at most or at least the value.")]
    DocLimitSide Side,
    [property: DocNonEmptyText]
    [property: Description("The number that the rule returns, rendered as source.")]
    string Value,
    [property: DocOptional]
    [property: Description("The named constant that supplies the number.")]
    string? Constant,
    [property: Description("The scope of the proof: every value of these inputs that the rule accepts.")]
    IReadOnlyList<DocBinding> Bindings,
    [property: Description("The proof of the limit for that scope.")]
    ClaimResult Result,
    [property: DocRange(1)]
    [property: Description("The inputs that a separate run of the rule checked against the limit.")]
    int CheckedInputs)
{
    /// <summary>The limit as the page writes it, such as <c>at most 12</c>.</summary>
    [JsonIgnore]
    public string Text => (Side == DocLimitSide.AtMost ? "at most " : "at least ") + Name;

    [JsonIgnore]
    public string Name => Constant is null ? Value : $"{Constant} ({Value})";
}

[JsonConverter(typeof(DocEnumConverter<DocLimitSide>))]
public enum DocLimitSide { AtMost, AtLeast }

public sealed record DocProtectedImplementation(
    IReadOnlyList<DocResultCount> Examples,
    IReadOnlyList<DocResultCount> ForallClaims);

public sealed record DocResultCount(ClaimResult Result, [property: DocRange(1)] int Count);

[JsonConverter(typeof(DocEnumConverter<DocFunctionKind>))]
public enum DocFunctionKind { Pure, Contextual, Extern }

public sealed record DocParam(
    string Name,
    string Type,
    [property: DocOptional]
    IReadOnlyList<DocTagUse> Tags);

public sealed record DocObligations(
    [property: Description("The line a page shows; empty when every obligation has its row.")]
    string Summary,
    [property: Description("Happy-path rows, capped at `requiredHappyPaths`.")]
    int HappyPaths,
    [property: DocRange(0, Maximum = 1)]
    int RequiredHappyPaths,
    [property: Description("The rejection kinds the function can produce.")]
    IReadOnlyList<string> Rejections,
    [property: Description("The rejection kinds no row demonstrates.")]
    IReadOnlyList<string> Missing)
{
    [JsonIgnore] public bool IsMet => HappyPaths == RequiredHappyPaths && Missing.Count == 0;
}

public sealed record DocCallerRows(
    [property: Description("The evidence mix with the callers' credit.")]
    string Summary,
    [property: Description("Each call a caller's row made, what it gave and the row.")]
    IReadOnlyList<string> Quotes);

[Description("The result of a claim. Every claim has one, so a page prints a badge for each.")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(NotRun), "notRun")]
[JsonDerivedType(typeof(NoResult), "noResult")]
[JsonDerivedType(typeof(Verified), "verified")]
[JsonDerivedType(typeof(Proven), "proven")]
[JsonDerivedType(typeof(Sampled), "sampled")]
[JsonDerivedType(typeof(Refused), "refused")]
[JsonDerivedType(typeof(Unverified), "unverified")]
[JsonDerivedType(typeof(Failed), "failed")]
[JsonDerivedType(typeof(Skipped), "skipped")]
public abstract record ClaimResult
{
    private ClaimResult() { }

    [Description("The build ran no claims.")]
    public sealed record NotRun : ClaimResult;

    [Description("The build ran its claims, and no row answered this one.")]
    public sealed record NoResult : ClaimResult;

    [Description("Every row of a verify block held.")]
    public sealed record Verified : ClaimResult;

    [Description("Z3 proved a forall claim.")]
    public sealed record Proven(
        [property: DocOptional]
        [property: Description("The assumption evidence of the proof, when the build collected it and it reports something.")]
        string? Assumptions) : ClaimResult;

    [Description("Z3 refused a forall claim and the sampler found no counterexample. Evidence, not proof.")]
    public sealed record Sampled(
        [property: Description("The cases the sampler ran.")]
        int Cases) : ClaimResult;

    [Description("The solver or the runner declined the claim.")]
    public sealed record Refused : ClaimResult;

    [Description("The claim ran and was not established: a timeout, a defect in a row, or a forall claim no route can discharge.")]
    public sealed record Unverified : ClaimResult;

    [Description("A row or the claim did not hold.")]
    public sealed record Failed : ClaimResult;

    [Description("The forall claim did not run, because a verify row of the same function failed.")]
    public sealed record Skipped : ClaimResult;
}

public static class ClaimResults
{
    public static string Label(this ClaimResult result) => result switch
    {
        ClaimResult.NotRun => "not run",
        ClaimResult.NoResult => "no result",
        ClaimResult.Verified => "verified",
        ClaimResult.Proven => "proven",
        ClaimResult.Sampled sampled => "sampled(" + sampled.Cases.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
        ClaimResult.Refused => "refused",
        ClaimResult.Unverified => "unverified",
        ClaimResult.Failed => "failed",
        ClaimResult.Skipped => "skipped: rows failed",
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "not a claim result"),
    };
}

[Description("A value as the source writes it, or a value the docs leave out.")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Shown), "shown")]
[JsonDerivedType(typeof(Redacted), "redacted")]
public abstract record DocValue
{
    private DocValue() { }

    [Description("A value the page shows. Inside it, a value at a field that carries a redacting tag reads `[redacted]` without quotes, which no source can write.")]
    public sealed record Shown(
        [property: Description("The value, rendered as source.")]
        string Text,
        [property: DocOptional]
        [property: DocNonEmptyText]
        [property: Description("The type the typing pass gives the value, as a program writes it (#1241, D5). Absent when the analysis gives it none.")]
        string? Type) : DocValue;

    [Description("A value the docs leave out: one bound to a parameter or a field that carries a tag with `redacts`, or the result of a function whose return carries one.")]
    public sealed record Redacted : DocValue
    {
        internal Redacted() { }
    }
}

public sealed record DocVerification(
    string Name,
    [property: DocOptional]
    [property: Description("Documentation from a `///` comment on the verify block.")]
    string? Docs,
    [property: Description("The block's result: the worst across its rows.")]
    ClaimResult Result,
    IReadOnlyList<DocAssertion> Assertions,
    [property: DocOptional]
    IReadOnlyList<string> Fulfills)
{
    [DocOptional]
    public DocDecisionLocation? DecisionTarget { get; init; }

    [DocOptional]
    [Description("The author's reason for the block, from its `because` clause.")]
    public string? Because { get; init; }
}

[Description("A `verify … forall` block binds inputs and can restrict them with `where`. Each assertion checks a value, a rejection kind, the absence of rejection, or a Boolean law.")]
public sealed record DocForallClaim(
    [property: Description("Label string written after the `verify` keyword.")]
    string Name,
    [property: DocOptional]
    [property: Description("Documentation from a `///` comment on the claim.")]
    string? Docs,
    [property: Description("The claim's result (#922).")]
    ClaimResult Result,
    [property: Description("The claim's complete scope, in declaration order.")]
    IReadOnlyList<DocBinding> Bindings,
    [property: DocOptional]
    [property: Description("The domain restriction, as written.")]
    string? Where,
    [property: Description("Assertions Z3 proves for every input in the bindings' domain, or the sampler checks for randomized samples within it when Z3 refuses. Reuses the verify-assertion shape.")]
    IReadOnlyList<DocAssertion> Assertions,
    [property: DocOptional]
    IReadOnlyList<string> Fulfills)
{
    [DocOptional]
    public DocDecisionLocation? DecisionTarget { get; init; }

    [DocOptional]
    [Description("The author's reason for the block, from its `because` clause.")]
    public string? Because { get; init; }

    [Description("Calls whose rejection excludes an input from a value assertion. Row numbers start at one.")]
    public IReadOnlyList<ClaimDomainCall> NarrowedBy { get; init; } = [];

    [DocOptional, DocRange(1)]
    [Description("The source line of the claim, from one.")]
    public int? Line { get; init; }

    [DocOptional]
    [Description("Qualified names of the types that the bindings name. `code` states the code of each.")]
    public IReadOnlyList<string> BindingUses { get; init; } = [];

    [DocOptional]
    [Description("Qualified names of what the domain restriction uses. Absent when it hides a protected value.")]
    public IReadOnlyList<string> WhereUses { get; init; } = [];

    /// <summary>The scope as the page writes it, such as <c>forall (n: Integer) where n &gt; 0</c>.</summary>
    [JsonIgnore]
    public string Scope => "forall (" + string.Join(", ", Bindings.Select(b => b.Type is null ? b.Name : $"{b.Name}: {b.Type}")) + ")"
        + (Where is null ? "" : " where " + Where);
}

public sealed record DocBinding(
    [property: Description("Binding name introduced by `forall (...)`.")]
    string Name,
    [property: DocOptional]
    [property: Description("The written type. A binding can also take its type from its uses.")]
    string? Type);

[Description("The position and subject of an example step that shares state with other steps.")]
public sealed record DocHistory(
    [property: DocRange(1), Description("The first assertion of this history in its verify block, from one.")]
    int FirstRow,
    [property: DocRange(1), Description("The position in the history, from one.")]
    int Step,
    [property: Description("A command or fact sequence can advance the state. A query observes it.")]
    DocHistoryKind Kind,
    [property: DocOptional, Description("The command or query name. A fact sequence has no call name.")]
    string? Name)
{
    [DocOptional, Description("The recorded step. Absent for a withheld history or a step without a run.")]
    public DocStepObservation? Observation { get; init; }
}

[JsonConverter(typeof(DocEnumConverter<DocHistoryKind>))]
public enum DocHistoryKind { Command, Facts, Query }

[Description("One delivery the generated transaction attempted, in queue order.")]
public sealed record DocDelivery(
    [property: Description("The entity that emitted the event.")] string Sender,
    [property: Description("The event case.")] string Event,
    [property: Description("The entity that takes the event.")] string Recipient,
    [property: Description("The selected identity, with protected values hidden.")] string Key);

public sealed record DocFlow(
    [property: Description("The command key, with the signature when overloaded.")]
    string Command,
    [property: Description("The actual deliveries. Empty if no recipient ran.")]
    IReadOnlyList<DocDelivery> Deliveries,
    [property: Description("Additional starting instances. The initiating command supplies its receiver.")]
    IReadOnlyList<string> Given,
    [property: Description("Final states to compare by entity identity.")]
    IReadOnlyList<string> Expected,
    [property: DocOptional]
    [property: Description("Observed deliveries and any failure, in execution order. Absent without a run.")]
    string? Trace);

public sealed record DocAssertion(
    [property: Description("Inputs as written, in source order.")]
    IReadOnlyList<DocRowInput> Inputs,
    [property: DocOptional]
    [property: Description("The state a row of facts folds from when it names one; its one input is then the sequence.")]
    string? From,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: DocNonEmptyText]
    [property: Description("The type of each input, one for each; absent when one input has none.")]
    IReadOnlyList<string>? InputTypes,
    DocExpected Expected,
    [property: DocOptional]
    [property: Description("Each value of the row whose text does not name its type, with that type, as the page shows it.")]
    IReadOnlyList<DocInferredValue> Inferred,
    [property: DocOptional]
    [property: Description("On a transitions block's row that expects the block's own refusal: the command that is not allowed and where.")]
    DocNotAllowed? NotAllowed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("The outcomes the row's subject took when the build ran it, each with the owner whose body holds it, sorted: the outcomes coverage credits to the row. A call the row's inputs or expected value make takes none. Absent when the build did not run the row; a forall claim's rows have none, since a proof or a sample runs no row.")]
    IReadOnlyList<DocOutcomeId>? Taken)
{
    [DocOptional]
    public DocDecisionLocation? DecisionTarget { get; init; }

    [DocOptional]
    [Description("The step of a multi-step example. An independent row has no history.")]
    public DocHistory? History { get; init; }

    internal string? CommandKey { get; init; }

    [DocOptional]
    [Description("The routed example on the initiating command.")]
    public DocFlow? Flow { get; init; }

    [DocOptional]
    [Description("A command or fact list starts at `initial` for the declared initial state, `assumed` for a non-initial fixture, or `demonstrated` for a state reached through prior steps or replay. Later steps retain an assumed start. Queries omit this field.")]
    public string? StartKind { get; init; }

    [DocOptional]
    [Description("Evidence for this concrete row only. A forall assertion has no individual run.")]
    public DocExampleEvidence? Example { get; init; }

    [DocOptional]
    [Description("What the row compares, in source order. An entity compared whole is compared by its identity fields. A law has none.")]
    public IReadOnlyList<DocRowCheck> Checks { get; init; } = [];

    [DocOptional]
    [Description("The capabilities shared by a concrete function row and its expectation, in declaration order.")]
    public IReadOnlyList<DocExampleCapability> Capabilities { get; init; } = [];

    [DocOptional]
    [Description("Qualified names of what the inputs use. `code` states the code of each. Absent when an input hides a protected value.")]
    public IReadOnlyList<string> InputUses { get; init; } = [];

    [DocOptional]
    [Description("Qualified names of what the expectation uses. Absent when it hides a protected value.")]
    public IReadOnlyList<string> ExpectedUses { get; init; } = [];
}

public sealed record DocExampleCapability(
    string Name,
    [property: DocOptional]
    [property: Description("Zero-based index in inputs when the row supplies this capability.")]
    int? Input,
    [property: DocOptional]
    [property: Description("The verification default when the row omits this capability and the run reports its value.")]
    string? VerificationDefault);

public sealed record DocExampleEvidence(
    DocEvidenceReference Reference,
    [property: DocRange(1)] int Line,
    [property: DocRange(1)] int Column,
    ClaimResult Result,
    [property: Description("How the subject call ended. Unknown when the trace cannot isolate one subject.")]
    DocExecution Execution,
    [property: DocOptional]
    [property: Description("A disclosed literal confirmed by the subject call. Absence makes no claim about its value.")]
    DocValue? Observed);

[JsonConverter(typeof(DocEnumConverter<DocExecution>))]
public enum DocExecution { Unknown, Returned, Rejected, Threw }

public sealed record DocRowCheck(
    [property: Description("What is compared: `result` or a dotted field path from it, `events` or `events[i]` and a field path, or `rejection` and a field path.")]
    string Path,
    [property: Description("How it is compared.")]
    DocRowCheckKind By);

[JsonConverter(typeof(DocEnumConverter<DocRowCheckKind>))]
public enum DocRowCheckKind
{
    [Description("The value under its declared equality.")]
    Value,
    [Description("An identity field of an entity that the row compares whole.")]
    Identity,
    [Description("A predicate or a comparison chain of an `is { … }` pattern.")]
    Predicate,
    [Description("The rejection member.")]
    Member,
    [Description("The count, the order and the cases of the emitted events.")]
    Events,
    [Description("The subject can emit events, and the row does not check them.")]
    [JsonStringEnumMemberName("notChecked")]
    NotChecked,
}

public sealed record DocRowInput(
    [property: DocOptional]
    [property: Description("The dotted name a named input writes before its value (`secret: …`).")]
    string? Path,
    DocValue Value)
{
    internal string? Parameter { get; init; }
}

[Description("The expected outcome of a row.")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Compares), "compares")]
[JsonDerivedType(typeof(Matches), "matches")]
[JsonDerivedType(typeof(Rejects), "rejects")]
[JsonDerivedType(typeof(NeverRejects), "neverRejects")]
[JsonDerivedType(typeof(Law), "law")]
public abstract record DocExpected
{
    private DocExpected() { }

    [Description("The result compares with a value: `== value`, `!= value`, or an ordering operator.")]
    public sealed record Compares(
        DocComparison Op,
        DocValue Value,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [property: Description("The events of `emits [...]` after the comparison, rendered as source. The row checks their count, order, cases and the payload fields they name.")]
        IReadOnlyList<string>? Emits) : DocExpected;

    [Description("The result matches an `is { … }` pattern.")]
    public sealed record Matches(
        IReadOnlyList<DocPatternItem> Items,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [property: Description("The events of `emits [...]` after the pattern, rendered as source. The row checks their count, order, cases and the payload fields they name.")]
        IReadOnlyList<string>? Emits) : DocExpected;

    [Description("The row rejects with a value: `rejects value`.")]
    public sealed record Rejects(DocValue Value) : DocExpected;

    [Description("The subject must succeed for each input that reaches it.")]
    public sealed record NeverRejects : DocExpected;

    [Description("An `assert` law of a forall claim: a Boolean condition that applies the subject itself, with `it(…)` or by its name. The assertion's `inputs` is empty.")]
    public sealed record Law(
        [property: Description("The condition as written after `assert`.")]
        DocValue Condition) : DocExpected;
}

[JsonConverter(typeof(DocEnumConverter<DocComparison>))]
public enum DocComparison
{
    [JsonStringEnumMemberName("==")]
    Equal,
    [JsonStringEnumMemberName("!=")]
    NotEqual,
    [JsonStringEnumMemberName("<")]
    Less,
    [JsonStringEnumMemberName("<=")]
    LessOrEqual,
    [JsonStringEnumMemberName(">")]
    Greater,
    [JsonStringEnumMemberName(">=")]
    GreaterOrEqual,
}

public static class DocComparisons
{
    public static string Text(this DocComparison op) => op switch
    {
        DocComparison.Equal => "==",
        DocComparison.NotEqual => "!=",
        DocComparison.Less => "<",
        DocComparison.LessOrEqual => "<=",
        DocComparison.Greater => ">",
        DocComparison.GreaterOrEqual => ">=",
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "not a comparison operator"),
    };
}

[Description("One item of an `is { … }` pattern.")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Field), "field")]
[JsonDerivedType(typeof(Predicate), "predicate")]
public abstract record DocPatternItem
{
    private DocPatternItem() { }

    [Description("A `Path: Value` item.")]
    public sealed record Field(
        [property: Description("Dot-separated field path.")]
        string Path,
        DocValue Value) : DocPatternItem;

    [Description("A Boolean predicate item (`Total > 50.00`, `Items.contains(x)`).")]
    public sealed record Predicate(
        [property: Description("The predicate, rendered as source; redacted when the function's return carries a redacting tag.")]
        DocValue Condition) : DocPatternItem;
}

public sealed record DocInferredValue(string Value, string Type);

public sealed record DocNotAllowed(
    string Command,
    [property: DocOptional]
    [property: Description("The state, on a union's own block.")]
    string? State,
    [property: DocOptional]
    [property: Description("The record the command is refused on, on a field machine.")]
    string? Record);

public sealed record DocReferenceEdge(
    [property: Description("Module that defines the referenced symbol.")]
    string Module,
    [property: Description("Unqualified declaration name in its module; `kind` distinguishes a type and function with the same spelling.")]
    string Name,
    [property: Description("Sorted, distinct list of modules that reference the symbol. The symbol's defining module is excluded.")]
    IReadOnlyList<string> ReferencedBy,
    [property: Description("Canonical declaration kind, distinguishing types and functions with the same spelling. `alias` names an entry in the module's `types` section.")]
    string Kind);

public sealed record DocRequirement(
    [property: Description("External identifier exactly as declared via `fulfills` (e.g. `REQ-001`, `SPEC-101`, `GH-42`, `JIRA-XYZ`).")]
    string Id,
    [property: Description("Every site that carries a `fulfills(\"<id>\")` annotation for this identifier. Sorted deterministically.")]
    IReadOnlyList<DocRequirementAnchor> FulfilledBy);

public sealed record DocRequirementAnchor(
    [property: Description("Module containing the fulfilling site.")]
    string Module,
    [property: Description("Which annotation-bearing declaration surfaced this requirement.")]
    DocRequirementKind Kind,
    [property: DocOptional]
    [property: Description("Function name. Present for the `function` kind and for a `verification` on a function; absent for `transition` and for a `verification` in a transitions block or on a type alias.")]
    string? Function,
    [property: DocOptional]
    [property: Description("Verify-block name, with or without `forall`. Present only when `kind` is `verification`. Exactly one of `function`, `shape` or `typeAlias` names the block's owner.")]
    string? Verification,
    [property: DocOptional]
    [property: Description("Shape, entity or union name. Present when `kind` is `transition`, or when `kind` is `verification` and the block sits in that declaration's transitions block.")]
    string? Shape,
    [property: DocOptional]
    [property: Description("Type alias name. Present only when `kind` is `verification` and the block is the type alias's verify block.")]
    string? TypeAlias,
    [property: DocOptional]
    [property: Description("Transition label in the form `<transition-name>: <source> -> <target>`. Present only when `kind` is `transition`.")]
    string? Transition,
    [property: DocOptional]
    [property: Description("The result of the verify block, as its own `result` reads. Present exactly when `kind` is `verification`.")]
    ClaimResult? Result);

[JsonConverter(typeof(DocEnumConverter<DocRequirementKind>))]
public enum DocRequirementKind { Function, Verification, Transition }

public sealed record DocTagGovernance(
    [property: Description("Tag name as written in source (without the `@` prefix).")]
    string Name,
    [property: Description("Every `tag <name> { ... }` declaration site for this tag. Usually a single entry; multi-module repos may declare the same tag in more than one module. Empty when the tag is applied but never declared.")]
    IReadOnlyList<DocTagDeclaration> DeclaredIn,
    [property: Description("Every site that applies this tag (`@<name>` on a field, param, shape, entity, or verification assertion).")]
    IReadOnlyList<DocTagApplicationSite> AppliedTo,
    [property: Description("Functions that declare this propagating tag on a parameter or return. A function can return a fixed replacement independent of its input.")]
    IReadOnlyList<string> PropagatesThrough);

public sealed record DocTagDeclaration(
    [property: Description("Module that declares the tag.")]
    string Module,
    [property: Description("Whether the tag propagates from tagged inputs to outputs.")]
    bool Propagates,
    [property: Description("Whether the declaration specifies `redacts`.")]
    bool Redacts,
    [property: DocOptional]
    [property: Description("Destination tags that must not receive values with this tag.")]
    IReadOnlyList<string> Blocks,
    [property: DocOptional]
    [property: Description("Documentation from a `///` comment on the declaration.")]
    string? Docs);

public sealed record DocTagApplicationSite(
    [property: Description("Module containing the application site.")]
    string Module,
    [property: Description("Which AST node carried the `@<tag>` application. `field` is a shape/entity field; `variantField` is a union/error variant field; `return` is a function's return-type annotation.")]
    DocTagTarget Target,
    [property: Description("The shape, entity, union, error or function the site belongs to.")]
    string Owner,
    [property: DocOptional]
    [property: Description("The field, the `Variant.Field`, the parameter or the verify block.")]
    string? Field);

[JsonConverter(typeof(DocEnumConverter<DocTagTarget>))]
public enum DocTagTarget { Field, VariantField, Param, Return, Shape, Entity, Assertion, Function }
