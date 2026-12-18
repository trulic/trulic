using System.ComponentModel;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.Docs;

[Description("Each example and each `forall` claim of the module with the result the build recorded for it, so a reader can count and open them from one place (ADR-0076). Outcomes, mutations and trust entries keep their own lists in `evidence` and `trust`.")]
public sealed record DocModuleSummary(
    [property: Description("Each concrete row of the module's `verify` blocks on functions, types and transitions, grouped by declaration kind.")]
    IReadOnlyList<DocSummaryClaim> Examples,
    [property: Description("Each `forall` claim of the module, grouped by declaration kind.")]
    IReadOnlyList<DocSummaryClaim> ForallClaims);

public sealed record DocSummaryClaim(
    [property: Description("The declaration whose section shows the example or claim.")]
    DocDeclarationTarget Declaration,
    [property: Description("The label of the `verify` block.")]
    string Label,
    [property: DocOptional]
    [property: DocRange(1)]
    [property: Description("The example's one-based position in its block. Absent for a `forall` claim.")]
    int? Row,
    [property: Description("The recorded row or claim. A claim has kind `sampled` when its result is sampled and `proof` otherwise.")]
    DocEvidenceReference Reference,
    ClaimResult Result,
    [property: DocOptional]
    [property: Description("A `forall` claim's scope as the page shows it: its bindings and any `where` restriction.")]
    string? Scope);

public static partial class DocSystemBuilder
{
    private static DocModuleSummary Summary(DocModule module)
    {
        var examples = new List<DocSummaryClaim>();
        var claims = new List<DocSummaryClaim>();
        foreach (var host in DocVerifyHost.Of(module))
        {
            var declaration = new DocDeclarationTarget(module.Name, host.Kind, host.Name, "/declarations/" + host.Kind + "/" + Encode(host.Name));
            foreach (var block in host.Verifications)
                for (var row = 0; row < block.Assertions.Count; row++)
                    if (block.Assertions[row].Example is { } example)
                        examples.Add(new(declaration, block.Name, row + 1, example.Reference, example.Result, null));
            foreach (var claim in host.ForallClaims)
            {
                var kind = claim.Result is ClaimResult.Sampled ? DocEvidenceReferenceKind.Sampled : DocEvidenceReferenceKind.Proof;
                claims.Add(new(declaration, claim.Name, null, new(host.Target, host.ClaimEntry(claim), kind), claim.Result, claim.Scope));
            }
        }
        return new(examples, claims);
    }
}
