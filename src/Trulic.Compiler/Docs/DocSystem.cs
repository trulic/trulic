using System.ComponentModel;
using System.Text.Json.Serialization;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Docs;

// The typed doc model (#1266, #1381). `DocSystemBuilder` builds it once per
// build; every docs format renders it, and `docs.json` is it serialized
// (`DocJson`). Property order is the order `docs.json` writes.

/// <summary>Everything the generated docs of one system show.</summary>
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
    [property: Description("Cross-module type reference graph: each defined symbol that another module references, with those modules.")]
    IReadOnlyList<DocReferenceEdge> ReferenceIndex,
    [property: Description("One entry per identifier a `fulfills` annotation names anywhere in the system, with every function, verification and transition that claims it.")]
    IReadOnlyList<DocRequirement> Requirements,
    [property: Description("One entry per tag the system declares or applies: its declarations, its application sites and the functions a propagating tag flows through. A tag applied but never declared has an empty `declaredIn`.")]
    IReadOnlyList<DocTagGovernance> TagGovernance,
    [property: Description("The `trackers` map of `trulic.json`: a reference prefix (`REQ`, `GH`) and the URL template its identifiers link to, where `{id}` stands for the identifier.")]
    IReadOnlyDictionary<string, string> Trackers)
{
    /// <summary>The version of the artifact shape.</summary>
    public const string ArtifactVersion = "0.35";

    /// <summary>The numeric model every module of the system uses.</summary>
    public const string ExactNumericModel = "exact-rational-v1";
}

/// <summary>One module and its declarations.</summary>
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
    [property: Description("What the module's claims rest on, ordered by kind, then declaration, then subject. An empty list states that nothing is trusted.")]
    IReadOnlyList<TrustEntry> Trust,
    [property: DocOptional]
    [property: Description("The worst outcome across the module's claims. Absent when the build ran no claims.")]
    DocModuleBadge? Badge);

/// <summary>The badge of a module: the worst outcome across its claims.</summary>
[JsonConverter(typeof(DocEnumConverter<DocModuleBadge>))]
public enum DocModuleBadge
{
    /// <summary>The module declares no claim.</summary>
    NoClaims,

    /// <summary>The module declares claims and verification answered none.</summary>
    NoResult,
    Verified,
    Refused,
    Unverified,
    Failed,
}

/// <summary>One executable outcome owner and its measured figures.</summary>
public sealed record DocOutcomeOwner(
    [property: Description("The owner's identity, as evidence and the mutation baseline name it.")]
    string Target,
    DocOutcomeOwnerKind Kind,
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

/// <summary>What an outcome owner is.</summary>
[JsonConverter(typeof(DocEnumConverter<DocOutcomeOwnerKind>))]
public enum DocOutcomeOwnerKind { Function, Check, Facts, Transition }

/// <summary>One <c>import</c>.</summary>
public sealed record DocImport(
    [property: Description("Dotted path of the imported module (e.g. `Examples.Shared`).")]
    string Module,
    [property: DocOptional]
    [property: Description("The `as` alias, when the import writes one.")]
    string? Alias,
    [property: DocOptional]
    [property: Description("The names a selective import lists.")]
    IReadOnlyList<string> Symbols);

/// <summary>Who can reach a declaration.</summary>
[JsonConverter(typeof(DocEnumConverter<DocVisibility>))]
public enum DocVisibility { Public, Internal, Private }

/// <summary>A tag declaration.</summary>
public sealed record DocTag(
    string Name,
    bool Propagates,
    [property: DocOptional]
    [property: Description("Capabilities blocked when a value carries this tag.")]
    IReadOnlyList<string> Blocks,
    [property: DocOptional]
    [property: Description("Typed tag parameters.")]
    IReadOnlyList<DocField> Fields);

/// <summary>One application of a tag, as written.</summary>
public sealed record DocTagUse(
    [property: Description("The tag's name, without `@`.")]
    string Name,
    [property: Description("The application as written, `@` and arguments included: `@DataOwner(Team: \"Compliance\")`.")]
    string Text);

/// <summary>A field of a shape, entity, trait, variant or tag.</summary>
public sealed record DocField(
    string Name,
    [property: Description("The type as written, generic arguments included.")]
    string Type,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    [property: Description("Tag applications on the field, in source order.")]
    IReadOnlyList<DocTagUse> Tags);

/// <summary>A <c>check</c> clause.</summary>
public sealed record DocCheck(
    [property: DocOptional]
    [property: Description("The author's label, written between `check` and the condition.")]
    string? Label,
    [property: Description("Stable anchor fragment: the label when the check has one (`#/types/Age/check/at-least-18`), else its position (`#/types/Age/check/0`).")]
    string Anchor,
    [property: Description("The guard, as written.")]
    string Condition,
    [property: Description("The rejection value, as written.")]
    string Rejects,
    [property: DocOptional]
    [property: Description("On a type alias's, a shape's or an entity's check: the rejection the check raises, scoped to the type when the name is its own (`WireId.OutOfRange`).")]
    string? Rejection,
    [property: DocOptional]
    [property: Description("The check's message: the `because` text or the string written after an inline rejection name.")]
    string? Message,
    [property: DocOptional]
    [property: Description("The `because \"…\"` rationale.")]
    string? Because);

/// <summary>A type alias.</summary>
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

/// <summary>A trait.</summary>
public sealed record DocTrait(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    IReadOnlyList<DocField> Fields);

/// <summary>A union.</summary>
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
    DocTransitionCoverage? TransitionCoverage);

/// <summary>An inline case of a union, or a variant of an error.</summary>
public sealed record DocVariant(
    string Name,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    IReadOnlyList<DocField> Fields,
    [property: DocOptional]
    [property: Description("True for a variant code generation adds (`Unexpected` on an error an extern rejects with).")]
    bool Injected);

/// <summary>One case of a union.</summary>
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

/// <summary>Whether a union case is a type case or an inline case.</summary>
[JsonConverter(typeof(DocEnumConverter<DocUnionCaseKind>))]
public enum DocUnionCaseKind { Type, Inline }

/// <summary>An enum.</summary>
public sealed record DocEnumeration(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: DocNonEmpty]
    IReadOnlyList<DocEnumMember> Members);

/// <summary>An enum member with its effective discriminant.</summary>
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
    /// <summary>The string the boundary reads and writes.</summary>
    [JsonIgnore] public string WireString => Alias ?? Name;
}

/// <summary>An error.</summary>
public sealed record DocError(
    string Name,
    DocVisibility Visibility,
    [property: DocOptional]
    string? Docs,
    [property: Description("The effective variants: the declared ones and those code generation adds.")]
    IReadOnlyList<DocVariant> Variants);

/// <summary>A shape.</summary>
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
    DocTransitionCoverage? TransitionCoverage);

/// <summary>An entity.</summary>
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
    DocTransitionCoverage? TransitionCoverage);

/// <summary>An <c>implement</c> block: how a type satisfies a trait whose field names differ.</summary>
public sealed record DocImplementBlock(
    [property: Description("Trait whose contract the block maps onto the declaring shape/entity.")]
    string Trait,
    IReadOnlyList<DocTraitMapping> Mappings);

/// <summary>One trait field and the path that supplies it.</summary>
public sealed record DocTraitMapping(
    [property: Description("Field name declared by the trait.")]
    string TraitField,
    [property: Description("Dot-separated path on the shape/entity that supplies the trait field's value.")]
    string Source);

/// <summary>An <c>example</c> block.</summary>
public sealed record DocExample(
    string Name,
    [property: DocOptional]
    [property: Description("The type written after the example's name.")]
    string? Type,
    [property: DocOptional]
    [property: Description("Documentation from a `///` comment on the example.")]
    string? Docs,
    [property: DocOptional]
    [property: Description("Field assignments. A value at a field that carries `@Secret` or another `blocks [...]` tag is left out and the entry is `redacted`.")]
    IReadOnlyList<DocExampleAssignment> Assignments);

/// <summary>One field assignment of an example.</summary>
public sealed record DocExampleAssignment(
    [property: Description("Dot-separated field path.")]
    string Path,
    [property: DocOptional]
    [property: Description("True when the field carries a redacting tag; the value is then absent.")]
    bool Redacted,
    [property: DocOptional]
    [property: Description("Rendered source-like expression.")]
    string? Value,
    [property: DocOptional]
    [property: DocNonEmptyText]
    [property: Description("The type the typing pass gives the value.")]
    string? ValueType,
    [property: DocOptional]
    [property: Description("The value's type when its text does not name it, which the page shows beside it.")]
    string? InferredType);

/// <summary>A path and the value written at it.</summary>
public sealed record DocPathValue(
    [property: Description("The field the update sets, dotted for a nested path.")]
    string Path,
    [property: Description("The new value, rendered as source.")]
    string Value);

/// <summary>A function.</summary>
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
    IReadOnlyList<DocVerification> Verifications,
    [property: DocOptional]
    [property: Description("`verify … forall` blocks (§6.9). The bindings are each claim's complete value scope. Z3 proves each claim, and when Z3 refuses, the sampler draws inputs within the bindings' domains. Omitted when the function declares none.")]
    IReadOnlyList<DocForallClaim> ForallClaims,
    [property: DocOptional]
    [property: Description("The rows of other functions that took this function's outcomes. Present when the build measured them.")]
    DocCallerRows? Callers);

/// <summary>The kind of a function.</summary>
[JsonConverter(typeof(DocEnumConverter<DocFunctionKind>))]
public enum DocFunctionKind { Pure, Contextual, Extern }

/// <summary>A function parameter.</summary>
public sealed record DocParam(
    string Name,
    string Type,
    [property: DocOptional]
    IReadOnlyList<DocTagUse> Tags);

/// <summary>A function's obligation map (#204).</summary>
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
    /// <summary>Whether every obligation has a row.</summary>
    [JsonIgnore] public bool IsMet => HappyPaths == RequiredHappyPaths && Missing.Count == 0;
}

/// <summary>What a function's page quotes of its callers' rows (#1278).</summary>
public sealed record DocCallerRows(
    [property: Description("The evidence mix with the callers' credit.")]
    string Summary,
    [property: Description("Each call a caller's row made, what it gave and the row.")]
    IReadOnlyList<string> Quotes);

/// <summary>The outcome of a claim.</summary>
[JsonConverter(typeof(DocEnumConverter<DocClaimStatus>))]
public enum DocClaimStatus
{
    Verified,

    /// <summary>Z3 proved a forall claim.</summary>
    Proven,

    /// <summary>Z3 refused a forall claim and the sampler held it.</summary>
    Sampled,
    Refused,
    Unverified,
    Failed,

    /// <summary>The claim did not run, because a verify row of the same function failed.</summary>
    Skipped,
}

/// <summary>A <c>verify</c> block of rows.</summary>
public sealed record DocVerification(
    string Name,
    [property: DocOptional]
    [property: Description("Documentation from a `///` comment on the verify block.")]
    string? Docs,
    [property: DocOptional]
    [property: Description("The block's outcome: the worst across its rows. Present when the build ran its claims.")]
    DocClaimStatus? Status,
    IReadOnlyList<DocAssertion> Assertions,
    [property: DocOptional]
    IReadOnlyList<string> Fulfills);

/// <summary>A <c>verify … forall</c> claim.</summary>
[Description("A `verify … forall` block. It binds a list of `forall` quantifiers, optionally restricts the domain via `where`, and carries one or more assertions whose `expected.comparisonOp` may be `==`, `!=`, `<`, `<=`, `>`, or `>=`.")]
public sealed record DocForallClaim(
    [property: Description("Label string written after the `verify` keyword.")]
    string Name,
    [property: DocOptional]
    [property: Description("Outcome of a `verify … forall` claim (#922). `proven`: Z3 proved it. `sampled`: Z3 refused it and the sampler found no counterexample in `sampleCount` cases, which is not a proof. `failed`, `refused` and `unverified` mean what they mean for a verify block's `status`. `skipped`: the run did not discharge the claim because a verify row of the same function failed or did not run.")]
    DocClaimStatus? Status,
    [property: DocOptional]
    [property: Description("Cases the sampler ran. Present only when `status` is `sampled`.")]
    int? SampleCount,
    [property: DocOptional]
    [property: Description("Assumption evidence for a claim Z3 proved, when collected.")]
    string? AssumptionEvidence,
    [property: Description("The claim's complete scope, in declaration order.")]
    IReadOnlyList<DocBinding> Bindings,
    [property: DocOptional]
    [property: Description("The domain restriction, as written.")]
    string? Where,
    [property: Description("Assertions Z3 proves for every input in the bindings' domain, or the sampler checks for randomized samples within it when Z3 refuses. Reuses the verify-assertion shape; ordering operators are surfaced via `expected.comparisonOp`.")]
    IReadOnlyList<DocAssertion> Assertions,
    [property: DocOptional]
    IReadOnlyList<string> Fulfills);

/// <summary>One binding of a forall claim.</summary>
public sealed record DocBinding(
    [property: Description("Binding name introduced by `forall (...)`.")]
    string Name,
    [property: DocOptional]
    [property: Description("The written type. A binding can also take its type from its uses.")]
    string? Type);

/// <summary>One row of a verify block or a forall claim.</summary>
public sealed record DocAssertion(
    [property: Description("Inputs as written, in source order. A value bound to a redacting parameter or field reads `[redacted]`.")]
    IReadOnlyList<string> Inputs,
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
    DocNotAllowed? NotAllowed);

/// <summary>The expected outcome of a row.</summary>
public sealed record DocExpected(
    [property: Description("Primary expectation form. Compound forms like `== value emits [...]` carry `emits`/`taggedWith` sidecars alongside the primary kind. Forall rows with an ordering operator still set `kind: \"equality\"` and surface the operator via `comparisonOp`.")]
    DocExpectedKind Kind,
    [property: DocOptional]
    [property: Description("Rendered expression for `equality` and `rejects` kinds.")]
    string? Value,
    [property: DocOptional]
    [property: DocNonEmptyText]
    [property: Description("The type the typing pass gives `value`, as a program writes it (#1241, D5). Omitted when the analysis gives it none.")]
    string? ValueType,
    [property: DocOptional]
    [property: Description("Comparison operator for `equality`-kind assertions in `verify … forall` blocks. Omitted when the assertion uses the verify-row default `==`.")]
    DocComparison? ComparisonOp,
    [property: DocOptional]
    [property: Description("True when the row is written with `is` or `is not`.")]
    bool SpelledIs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("The items of an `is { … }` pattern.")]
    IReadOnlyList<DocPatternItem>? Fields,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("Optional sidecar — rendered event expressions for `== x emits [...]`.")]
    IReadOnlyList<string>? Emits,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("Optional sidecar — full `@Tag(arg)` applications for `is x tagged [@T]` and `is x not tagged [@T]`.")]
    IReadOnlyList<string>? TaggedWith,
    [property: DocOptional]
    [property: Description("Present (true) when the tag expectation is negated: `is x not tagged [@T]` asserts the absence of the listed tags. Omitted for the positive form.")]
    bool NotTagged);

/// <summary>The operator a forall row compares with, other than the default <c>==</c>.</summary>
[JsonConverter(typeof(DocEnumConverter<DocComparison>))]
public enum DocComparison
{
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

/// <summary>The operators as a row writes them.</summary>
public static class DocComparisons
{
    /// <summary>The operator as written, which is also its name in <c>docs.json</c>.</summary>
    public static string Text(this DocComparison op) => op switch
    {
        DocComparison.NotEqual => "!=",
        DocComparison.Less => "<",
        DocComparison.LessOrEqual => "<=",
        DocComparison.Greater => ">",
        DocComparison.GreaterOrEqual => ">=",
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "not a comparison operator"),
    };
}

/// <summary>The primary kind of an expectation.</summary>
[JsonConverter(typeof(DocEnumConverter<DocExpectedKind>))]
public enum DocExpectedKind { Equality, Pattern, Rejects, Unknown }

/// <summary>One item of an <c>is { … }</c> pattern: a field and its value, or a predicate.</summary>
public sealed record DocPatternItem(
    [property: DocOptional]
    [property: Description("Dot-separated field path for a `Path: Value` equality item.")]
    string? Path,
    [property: DocOptional]
    [property: Description("Rendered source-like expression for a `Path: Value` equality item.")]
    string? Value,
    [property: DocOptional]
    [property: Description("Rendered Boolean predicate expression (e.g. `Total > 50.00`, `Items.contains(x)`) for a predicate item.")]
    string? Predicate);

/// <summary>A value of a row and the type its text does not name.</summary>
public sealed record DocInferredValue(string Value, string Type);

/// <summary>A command a row expects to be refused: in a state, or on a record.</summary>
public sealed record DocNotAllowed(
    string Command,
    [property: DocOptional]
    [property: Description("The state, on a union's own block.")]
    string? State,
    [property: DocOptional]
    [property: Description("The record the command is refused on, on a field machine.")]
    string? Record);

/// <summary>A cross-module type reference.</summary>
public sealed record DocReferenceEdge(
    [property: Description("Module that defines the referenced symbol.")]
    string Module,
    [property: Description("Unqualified symbol name (matches the `name` field on types, shapes, entities, unions, errors, traits, and aliases elsewhere in the artifact).")]
    string Name,
    [property: Description("Sorted, distinct list of modules that reference the symbol. The symbol's defining module is excluded.")]
    IReadOnlyList<string> ReferencedBy);

/// <summary>One referenced identifier and the places that claim to fulfil it.</summary>
public sealed record DocRequirement(
    [property: Description("External identifier exactly as declared via `fulfills` (e.g. `REQ-001`, `SPEC-101`, `GH-42`, `JIRA-XYZ`).")]
    string Id,
    [property: Description("Every site that carries a `fulfills(\"<id>\")` annotation for this identifier. Sorted deterministically.")]
    IReadOnlyList<DocRequirementAnchor> FulfilledBy);

/// <summary>One place that claims to fulfil a requirement.</summary>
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
    [property: Description("The outcome of the verify block, as its own `status` reads. Present only when `kind` is `verification` and the build ran its claims.")]
    DocClaimStatus? Status);

/// <summary>What fulfils a requirement.</summary>
[JsonConverter(typeof(DocEnumConverter<DocRequirementKind>))]
public enum DocRequirementKind { Function, Verification, Transition }

/// <summary>One tag across the system.</summary>
public sealed record DocTagGovernance(
    [property: Description("Tag name as written in source (without the `@` prefix).")]
    string Name,
    [property: Description("Every `tag <name> { ... }` declaration site for this tag. Usually a single entry; multi-module repos may declare the same tag in more than one module. Empty when the tag is applied but never declared.")]
    IReadOnlyList<DocTagDeclaration> DeclaredIn,
    [property: Description("Every site that applies this tag (`@<name>` on a field, param, shape, entity, or verification assertion).")]
    IReadOnlyList<DocTagApplicationSite> AppliedTo,
    [property: Description("Fully-qualified `Module.Function` names whose parameters carry this tag, when the tag's declaration opts into `propagates`. These are the functions the tag flows through under TaintAnalyzer's input-to-output propagation model.")]
    IReadOnlyList<string> PropagatesThrough);

/// <summary>A module that declares a tag.</summary>
public sealed record DocTagDeclaration(
    [property: Description("Module that declares the tag.")]
    string Module,
    [property: Description("Whether the tag propagates from tagged inputs to outputs.")]
    bool Propagates,
    [property: Description("Capabilities this tag forbids at call sites. Sorted ordinally.")]
    IReadOnlyList<string> Blocks);

/// <summary>One place a tag is applied.</summary>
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

/// <summary>What a tag is applied to.</summary>
[JsonConverter(typeof(DocEnumConverter<DocTagTarget>))]
public enum DocTagTarget { Field, VariantField, Param, Return, Shape, Entity, Assertion }
