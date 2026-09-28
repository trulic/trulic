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
                if (qualified.Parts.Count > 0 && site.Binders.Contains(qualified.Parts[0]))
                {
                    sites.Add(new Site(
                        qualified.Location, qualified.End, qualified.Parts[0]));
                }
            }
        }
        return sites;
    }
}
