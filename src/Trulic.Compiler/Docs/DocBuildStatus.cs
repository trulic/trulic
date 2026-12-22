using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

[JsonConverter(typeof(DocEnumConverter<DocBuildOutcome>))]
public enum DocBuildOutcome
{
    [Description("The build compiled, verified, and passed all gates.")]
    Passed,

    [Description("The build failed. A failed build never authorizes release.")]
    Failed,
}

[JsonConverter(typeof(DocEnumConverter<DocDiagnosticSeverity>))]
public enum DocDiagnosticSeverity
{
    [Description("Informational diagnostic.")]
    Info,

    [Description("Warning diagnostic.")]
    Warning,

    [Description("Error diagnostic.")]
    Error,
}

[JsonConverter(typeof(DocEnumConverter<DocUnavailableKind>))]
public enum DocUnavailableKind
{
    [Description("The module failed to parse or failed semantic analysis.")]
    Invalid,

    [Description("The module parsed, but depends on one or more invalid or unavailable modules that prevented analysis.")]
    Blocked,
}

[Description("One error diagnostic reported by a failed build attempt.")]
public sealed record DocBuildDiagnostic(
    [property: Description("Diagnostic code (e.g. `TRULIC1006`, `TRULIC3005`).")]
    string Code,
    [property: Description("Effective diagnostic severity for this build.")]
    DocDiagnosticSeverity Severity,
    [property: Description("Human-readable diagnostic message, with protected values redacted.")]
    string Message,
    [property: DocOptional]
    [property: Description("Module name the diagnostic belongs to, when known.")]
    string? Module,
    [property: DocOptional]
    [property: Description("Source file path relative to the project or workspace root, using `/` separators.")]
    string? File,
    [property: DocOptional]
    [property: DocRange(1)]
    [property: Description("1-based source line, when the diagnostic carries a source location.")]
    int? Line,
    [property: DocOptional]
    [property: DocRange(1)]
    [property: Description("1-based source column, when the diagnostic carries a source location.")]
    int? Column,
    [property: DocOptional]
    [property: Description("Actionable fix suggestion, when the diagnostic provides one.")]
    string? Help);

[Description("A module that could not be analyzed or rendered in this build attempt because it is invalid or depends on an unavailable module.")]
public sealed record DocUnavailableModule(
    [property: Description("Declared or folder-derived module name, or the relative file path when no module header could be read.")]
    string Name,
    [property: Description("Why the module is unavailable: `invalid` for its own parse or analysis errors, `blocked` when a dependency prevented analysis.")]
    DocUnavailableKind Kind,
    [property: DocOptional]
    [property: Description("Source file path relative to the project or workspace root, using `/` separators.")]
    string? File,
    [property: DocOptional]
    [property: Description("Workspace member folder relative to the workspace root, with `/` between segments. Present only in workspace docs.")]
    string? Project,
    [property: DocOptional]
    [property: DocNonEmpty]
    [property: Description("Unavailable or invalid modules that prevented this module from analysis, sorted ordinally. Present when `kind` is `blocked`.")]
    IReadOnlyList<string> BlockedBy);

[Description("The outcome of the `trulic compile` attempt that produced this documentation set, reported separately from per-claim verdicts.")]
public sealed record DocBuildStatus(
    [property: Description("Whether the build passed or failed. A failed build never authorizes release.")]
    DocBuildOutcome Outcome,
    [property: DocOptional]
    [property: DocNonEmpty]
    [property: Description("Concise reasons the build failed, present only when `outcome` is `failed`.")]
    IReadOnlyList<string> Reasons,
    [property: DocOptional]
    [property: DocNonEmpty]
    [property: Description("Error diagnostics from this failed build attempt, sorted deterministically by file, line, column, code and message.")]
    IReadOnlyList<DocBuildDiagnostic> Diagnostics,
    [property: DocOptional]
    [property: DocNonEmpty]
    [property: Description("Modules that could not be analyzed or rendered in this attempt, sorted by name and file.")]
    IReadOnlyList<DocUnavailableModule> UnavailableModules)
{
    public static DocBuildStatus Passed { get; } = new(DocBuildOutcome.Passed, [], [], []);

    [DocOptional]
    [Description("The verification claims whose result fails the build, each with the module that holds it and the rule that rejects it, sorted by module, target and entry. A claim is an example, a `forall` claim, or a verification condition of a declaration, such as an invariant that a transition preserves. A claim keeps its own result in the module.")]
    public IReadOnlyList<DocRejectedClaim> RejectedClaims { get; init; } = [];
}

[JsonConverter(typeof(DocEnumConverter<DocFailOnState>))]
public enum DocFailOnState
{
    [Description("A row or claim that did not hold.")]
    Failed,

    [Description("A row or claim whose run threw or that Z3 could not decide.")]
    Unverified,

    [Description("A claim that no tier could check.")]
    Refused,

    [Description("A `forall` claim that held on samples only.")]
    Sampled,
}

[JsonConverter(typeof(DocEnumConverter<DocRejectingRule>))]
public enum DocRejectingRule
{
    [Description("`verify.failOn` lists the result.")]
    FailOn,

    [Description("A verify row that is not green skips mutation analysis of its declaration, which `verify.failOn` cannot waive.")]
    GreenBaseline,
}

[Description("A claim whose result fails the build.")]
public sealed record DocRejectedClaim(
    [property: Description("Name of the module that holds the claim.")]
    string Module,
    [property: Description("The declaration the claim checks, as an evidence reference names it.")]
    string Target,
    [property: Description("The entry of the row or claim, as an evidence reference names it.")]
    string Entry,
    [property: Description("The result that fails the build, named as in `verify.failOn`.")]
    DocFailOnState State,
    [property: Description("The rule that rejects the result.")]
    DocRejectingRule Rule)
{
    [DocOptional, Description("The guide withholds the entry name because the implementation is protected.")]
    public bool? Protected { get; init; }
}
