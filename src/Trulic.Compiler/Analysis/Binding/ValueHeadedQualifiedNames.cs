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
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(
                         root, analysis, static node => node is QualifiedIdentifierExpr))
            {
                var qualified = (QualifiedIdentifierExpr)site.Node;
                if (qualified.Parts.Count > 0 && site.Binders.Contains(qualified.Parts[0])
                    && !KeepsTheStaticReading(qualified, site, analysis))
                {
                    sites.Add(new Site(
                        qualified.Location, qualified.End, qualified.Parts[0]));
                }
            }
        }
        return sites;
    }

    /// <summary>
    /// A value whose declared type has its own name, followed by a static
    /// member of that type that names a value (a variant, <c>Status.Ready</c>
    /// over <c>Status: Status</c>, or a built-in value, <c>Bytes.Empty</c> over
    /// <c>Bytes: Bytes</c>), keeps the static reading (Color Color), with or
    /// without members after it (<c>Status.Ready.text</c>,
    /// <c>Bytes.Empty.length</c>, #1094). <see cref="ColorColorCalls.StaticReading"/>
    /// answers which member is static. The emitter then names the type, which
    /// an imported union needs and a host static member requires.
    /// </summary>
    private static bool KeepsTheStaticReading(
        QualifiedIdentifierExpr qualified, BoundSite site, ModuleAnalysis analysis) =>
        KeepsTheStaticReading(qualified.Parts, HeadType(site, qualified.Parts[0]), analysis);

    /// <summary>The declared type of the value <paramref name="head"/> names at
    /// <paramref name="site"/>, with its type arguments where the site carries
    /// them.</summary>
    internal static TypeRef? HeadType(BoundSite site, string head) =>
        site.Types.TryGetValue(head, out var typed) ? typed
        : site.Scope.TryGetValue(head, out var name) ? TypeRef.Simple(name)
        : null;

    /// <summary>
    /// The Color Color rule for a path whose head is a value of
    /// <paramref name="headType"/>. The transition rewrite asks this too
    /// (<c>UfcsRewriter.RootsOnTransitionField</c>), so a field path and the
    /// binder cannot disagree about which reading applies.
    /// </summary>
    internal static bool KeepsTheStaticReading(
        IReadOnlyList<string> parts, TypeRef? headType, ModuleAnalysis analysis) =>
        parts.Count >= 2
        && ColorColorCalls.StaticReading(parts[0], parts[1], headType, analysis)
            is ColorColorCalls.StaticMember.Value or ColorColorCalls.StaticMember.Variant;

    /// <summary>Whether <paramref name="parts"/> names a variant of the
    /// head's own union, the variant half of <see cref="ColorColorCalls.StaticReading"/>.
    /// The value's type is that union, or a type that wraps it, such as
    /// <c>Status: Option&lt;Status&gt;</c>, <c>Status: List&lt;Status&gt;</c> or an
    /// alias over either (#1127). A wrapper that answers the member itself
    /// (<c>Value</c> on an <c>Option</c>, a field of a generic shape) gives a
    /// second reading, which <see cref="ColorColorCalls.WrapperMember"/> names
    /// and TRULIC2130 refuses; the variant reading is not taken.</summary>
    internal static bool IsColorColorVariant(
        IReadOnlyList<string> parts, TypeRef? headType, ModuleAnalysis analysis) =>
        WrapsItsUnion(parts, headType, analysis) is { } wrapper
        && (wrapper == Wrapping.Same || !ColorColorCalls.WrapperMember(parts[0], parts[1], headType!, analysis));

    internal enum Wrapping
    {
        Same,
        Wrapper,
    }

    /// <summary>How the value's type relates to the union its head names when
    /// that union declares the variant <c>parts[1]</c>: the union itself, or a
    /// type whose bound arguments reach it through any alias. Null otherwise.</summary>
    internal static Wrapping? WrapsItsUnion(
        IReadOnlyList<string> parts, TypeRef? headType, ModuleAnalysis analysis)
    {
        if (parts.Count < 2 || headType is null
            || !analysis.VisibleUnionDeclaresVariant(parts[0], parts[1]))
            return null;
        if (headType.Name == parts[0])
            return Wrapping.Same;
        return analysis.BindType(headType) is { } bound
               && analysis.BindType(TypeRef.Simple(parts[0], headType.Location)) is { } union
               && ReachesInArguments(bound, union, analysis, depth: 0)
            ? Wrapping.Wrapper
            : null;
    }

    private static bool ReachesInArguments(BoundType type, BoundType union, ModuleAnalysis analysis, int depth)
    {
        if (depth > 16 || analysis.ResolveBaseType(type)?.Base is not { } resolved)
            return false;
        return resolved.TypeArguments.Any(argument =>
            ModuleAnalysis.SameType(argument, union)
            || analysis.ResolveBaseType(argument)?.Base is { } argumentBase
               && ModuleAnalysis.SameType(argumentBase, union)
            || ReachesInArguments(argument, union, analysis, depth + 1));
    }
}
