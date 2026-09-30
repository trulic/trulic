using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Qualified-name sites whose head is a bound value. The binder walk owns the
/// decision; emission consumes the result without resolving the spelling again.
/// </summary>
internal static class ValueHeadedQualifiedNames
{
    internal readonly record struct Site(
        SourceLocation Location, SourceLocation? End, string Head);

    internal static IReadOnlyCollection<Site> Collect(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var sites = new HashSet<Site>();
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
        {
            foreach (var site in BoundSites.Collect(
                         root, analysis, static node => node is QualifiedIdentifierExpr))
            {
                var qualified = (QualifiedIdentifierExpr)site.Node;
                if (qualified.Parts.Count > 0 && site.Binders.Contains(qualified.Parts[0])
                    && !IsColorColorVariant(qualified, site, analysis))
                {
                    sites.Add(new Site(
                        qualified.Location, qualified.End, qualified.Parts[0]));
                }
            }
        }
        return sites;
    }

    /// <summary>
    /// A value whose declared type has its own name, followed by a variant of
    /// that type (<c>Status.Ready</c> over <c>Status: Status</c>), keeps the
    /// static reading (Color Color), with or without members after the
    /// variant (<c>Status.Ready.text</c>). The emitter then names the
    /// variant's owner, which an imported union needs.
    /// </summary>
    private static bool IsColorColorVariant(
        QualifiedIdentifierExpr qualified, BoundSite site, ModuleAnalysis analysis) =>
        IsColorColorVariant(
            qualified.Parts, site.Scope.TryGetValue(qualified.Parts[0], out var type) ? type : null, analysis);

    /// <summary>
    /// The Color Color rule for a path whose head is a value of
    /// <paramref name="headType"/>. The transition rewrite asks this too, so a
    /// field path and the binder cannot disagree about which reading applies.
    /// </summary>
    internal static bool IsColorColorVariant(
        IReadOnlyList<string> parts, string? headType, ModuleAnalysis analysis) =>
        parts.Count >= 2
        && headType == parts[0]
        && analysis.VisibleUnionDeclaresVariant(headType, parts[1]);
}
