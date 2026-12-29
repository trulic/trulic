using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

[Description("The state on each side of one recorded step. Missing values are unknown.")]
public sealed record DocStepObservation(
    [property: DocOptional] string? Before,
    [property: DocOptional] string? After,
    [property: DocOptional, Description("The recorded rejection or query result.")] string? Outcome,
    [property: DocOptional, Description("Fields with a different value after the step.")] IReadOnlyList<DocPathValue> Changes,
    [property: DocOptional, Description("Events in the order the call returned them.")] IReadOnlyList<string> Events,
    [property: DocOptional, Description("The comparison that failed.")] string? Mismatch,
    [property: DocOptional, Description("The observed value of the field that failed the comparison.")] string? MismatchValue);

public sealed record DocRouteExample(DocEvidenceReference Reference, DocRouteResult Kind);

[JsonConverter(typeof(DocEnumConverter<DocRouteResult>))]
public enum DocRouteResult { Verified, VerifiedRejection, RolledBack, Failed, Unverified }

internal readonly record struct RouteSite(string Target, int Line, int Column, string From);

public sealed record DocExplorationStep(string Input, DocStepObservation Observation, bool Rejected)
{
    internal RouteSite? Site { get; init; }
}
