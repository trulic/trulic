using Trulic.Compiler.Analysis;
using Trulic.Compiler.Naming;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.Docs;

/// <summary>A declaration that holds <c>verify</c> blocks or <c>forall</c> claims. <paramref name="Target"/> is the
/// name its evidence references use, and <paramref name="Section"/> starts the page anchors of its rows and claims.
/// The evidence links and the module summary both walk these, so they count and link the same rows.</summary>
internal sealed record DocVerifyHost(string Kind, string Name, string Target, string Section,
    IReadOnlyList<DocVerification> Verifications, IReadOnlyList<DocForallClaim> ForallClaims)
{
    internal string ClaimEntry(DocForallClaim claim) => VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, Name, claim.Name);

    /// <summary>The hosts of <paramref name="module"/>: functions, type aliases, then the transition graphs of
    /// unions, shapes and entities.</summary>
    internal static IEnumerable<DocVerifyHost> Of(DocModule module)
    {
        foreach (var function in module.Functions)
            yield return new("function", function.Name, module.Name + "." + function.Name, "functions",
                function.Verifications, function.ForallClaims);
        foreach (var alias in module.Types)
            yield return new("alias", alias.Name, CheckOwners.CheckTarget(module.Name, alias.Name), "types", alias.Verifications, []);
        foreach (var (kind, section, name, graph) in module.Unions.Select(u => ("union", "unions", u.Name, u.TransitionGraph))
                     .Concat(module.Shapes.Select(s => ("shape", "shapes", s.Name, s.TransitionGraph)))
                     .Concat(module.Entities.Select(e => ("entity", "entities", e.Name, e.TransitionGraph))))
            if (graph is not null)
                yield return new(kind, name, module.Name + "." + name, section, graph.Verifications, graph.ForallClaims);
    }
}
