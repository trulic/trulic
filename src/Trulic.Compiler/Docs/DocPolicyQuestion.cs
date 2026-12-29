using System.ComponentModel;

namespace Trulic.Compiler.Docs;

[Description("An advisory scenario. Only an author can state an expectation. The replay gives no verification or approval.")]
public sealed record DocPolicyQuestion(
    [property: Description("Digest of the rule signature and the complete inputs, independent of the result and revision.")] string Id,
    DocDeclarationTarget Rule,
    [property: DocOptional, Description("The guide's command key for a transition, including the signature for an overload.")] string? Command,
    DocDecisionLocation Comparison,
    [property: Description("The authored row that supplied the fixed inputs.")] DocEvidenceReference SourceExample,
    [property: Description("Source revision of the project that replayed this input.")] string SourceDigest,
    string Question,
    [property: Description("The call with all inputs, including the starting example for a transition.")] string Input,
    DocExecution Execution,
    [property: Description("The observed value, destination state or rejection kind.")] string Observed)
{
    public string Anchor => Rule.Anchor + "/questions/" + Id;
}
