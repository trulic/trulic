using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class BuiltInConstructorAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Analyze(module, allModules, precomputedAnalysis: null);

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, ModuleAnalysis? precomputedAnalysis)
    {
        if (module is null) return [];

        var modules = allModules ?? [module];
        var lookup = precomputedAnalysis?.ModuleLookup ?? ModuleVisibility.BuildModuleLookup(modules);

        var declared = VariantDomains.BuiltInNamesOwnedInCSharp(module, lookup);
        var owners = BuiltInConstructors.All.Where(o => !declared.Contains(o.Name)).ToList();
        if (owners.Count == 0) return [];

        var analysis = precomputedAnalysis ?? ModuleAnalysis.BuildWithoutCallReturnTypes(module, modules);
        var diagnostics = new List<Diagnostic>();
        foreach (var owner in owners)
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            Refuse(owner, root, analysis, diagnostics);
        return diagnostics;
    }

    private static void Refuse(
        BuiltInConstructors.Owner owner,
        ExpressionRoot root,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var sites = HirReader.After.Collect(root, analysis, node => IsSite(owner.Name, node));
        if (sites.Count == 0) return;

        var boundAt = new Dictionary<AstNode, bool>(ByReference.Instance);
        var twoReadings = new HashSet<AstNode>(ByReference.Instance);
        foreach (var site in sites)
        {
            boundAt[site.Node] = site.Binders.Contains(owner.Name)
                && !(site.Scope.TryGetValue(owner.Name, out var type) && type == owner.Name);
            if (site.Node is CallExpr { Target: QualifiedIdentifierExpr target } call
                && ColorColorCalls.TwoReadings(
                    target, site.Types.TryGetValue(owner.Name, out var headType) ? headType : null,
                    analysis) != ColorColorCalls.StaticMember.None)
                twoReadings.Add(call);
        }

        Walk(owner, sites[0].Root, root.Scope.ContainsKey(owner.Name), boundAt, twoReadings, analysis,
            diagnostics);
    }

    private static bool IsSite(string owner, AstNode node) => node switch
    {
        MatchExpr => true,
        CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } target } =>
            target.Parts[0] == owner,
        QualifiedIdentifierExpr { Parts.Count: >= 2 } value => value.Parts[0] == owner,
        MemberAccessExpr { Object: CallExpr { Target: QualifiedIdentifierExpr
            { Parts.Count: 2 } constructed } } => constructed.Parts[0] == owner,
        MemberAccessExpr { Object: QualifiedIdentifierExpr { Parts.Count: >= 2 } path } =>
            path.Parts[0] == owner,
        _ => false,
    };

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(AstNode x, AstNode y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static void Walk(
        BuiltInConstructors.Owner owner, AstNode node, bool nameIsBound,
        IReadOnlyDictionary<AstNode, bool> boundAt, ISet<AstNode> twoReadings, ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (boundAt.TryGetValue(node, out var here)) nameIsBound = here;

        AstNode? skip = null;
        switch (node)
        {
            case CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } target }
                when target.Parts[0] == owner.Name
                    && (BuiltInHeadedQualifiedNames.ClaimedByFunction(target, analysis)
                        || twoReadings.Contains(node)):
                skip = target;
                break;
            case CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } target } call
                when target.Parts[0] == owner.Name:
                if (nameIsBound)
                    diagnostics.Add(Refuse(Collides(owner, string.Join(".", target.Parts)), call.Location));
                else
                    ValidateCall(owner, target.Parts[1], call, diagnostics);
                skip = target;
                break;
            case QualifiedIdentifierExpr { Parts.Count: >= 2 } value when value.Parts[0] == owner.Name:
                ValidateValue(owner, value, nameIsBound, diagnostics);
                break;
            case MemberAccessExpr { Object: CallExpr { Target: QualifiedIdentifierExpr
                    { Parts.Count: 2 } constructed } } read
                when constructed.Parts[0] == owner.Name
                    && !nameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(read.MemberName):
                diagnostics.Add(Refuse(
                    MemberOfAValue(owner, $"{string.Join(".", constructed.Parts)}(…).{read.MemberName}"),
                    read.Location));
                break;
            case MemberAccessExpr { Object: QualifiedIdentifierExpr
                    { Parts.Count: >= 2 } path } read
                when path.Parts[0] == owner.Name
                    && !nameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(read.MemberName)
                    && !RendersTheValue(owner, path):
                diagnostics.Add(Refuse(
                    MemberOfAValue(owner, $"{string.Join(".", path.Parts)}.{read.MemberName}"),
                    read.Location));
                break;
        }

        foreach (var child in AstWalk.Children(node))
            if (!ReferenceEquals(child, skip))
                Walk(owner, child, nameIsBound, boundAt, twoReadings, analysis, diagnostics);
    }

    private static void ValidateValue(
        BuiltInConstructors.Owner owner,
        QualifiedIdentifierExpr value,
        bool nameIsBound,
        List<Diagnostic> diagnostics)
    {
        var member = value.Parts[1];

        if (nameIsBound)
        {
            diagnostics.Add(Refuse(Collides(owner, string.Join(".", value.Parts)), value.Location));
            return;
        }

        if (value.Parts.Count > 2)
        {
            if (!RendersTheValue(owner, value)) diagnostics.Add(
                Refuse(MemberOfAValue(owner, string.Join(".", value.Parts)), value.Location));
            return;
        }

        if (BuiltInConstructors.Named(owner.Name, member) is { IsValue: true }) return;

        diagnostics.Add(Refuse(
            BuiltInConstructors.Named(owner.Name, member) is not null
                ? $"'{owner.Name}.{member}' is a constructor, not a value — write its arguments "
                    + "in parentheses."
                : Unknown(owner, member),
            value.Location));
    }

    private static bool RendersTheValue(
        BuiltInConstructors.Owner owner, QualifiedIdentifierExpr value) =>
        value.Parts.Count >= 3
        && BuiltInConstructors.Named(owner.Name, value.Parts[1]) is { IsValue: true }
        && IntrinsicMemberCalls.UniversalProjection(value.Parts[2]);

    private static void ValidateCall(
        BuiltInConstructors.Owner owner,
        string member,
        CallExpr call,
        List<Diagnostic> diagnostics)
    {
        if (BuiltInConstructors.Named(owner.Name, member) is not { } constructor)
        {
            diagnostics.Add(Refuse(Unknown(owner, member), call.Location));
            return;
        }

        if (constructor.IsValue)
        {
            diagnostics.Add(Refuse(
                $"'{owner.Name}.{member}' is a value, not a function — write it without "
                + "parentheses.",
                call.Location));
            return;
        }

        if (call.Arguments.Count != constructor.Arity)
        {
            diagnostics.Add(Refuse(
                $"'{owner.Name}.{member}' takes {Count(constructor.Arity)}, and this call gives "
                + $"{Count(call.Arguments.Count)}.",
                call.Location));
            return;
        }

        if (owner.Name == "Zone" && member == "Of") ValidateZoneOf(call, diagnostics);
    }

    private static string Unknown(BuiltInConstructors.Owner owner, string member) =>
        $"'{owner.Name}.{member}' is not part of the `{owner.Name}` surface. "
        + $"A `{owner.Name}` is built with "
        + string.Join(", ", owner.Constructors.Select(c => Describe(owner, c)))
        + ". " + owner.Alternative;

    private static string Describe(
        BuiltInConstructors.Owner owner, BuiltInConstructors.Constructor constructor) =>
        constructor.IsValue
            ? $"'{owner.Name}.{constructor.Name}'"
            : $"'{owner.Name}.{constructor.Name}' ({Count(constructor.Arity)})";

    private static string Count(int arguments) =>
        arguments == 1 ? "1 argument" : $"{arguments} arguments";

    private static void ValidateZoneOf(CallExpr call, List<Diagnostic> diagnostics)
    {
        if (call.Arguments[0] is not LiteralExpr { Kind: LiteralKind.String } literal)
        {
            diagnostics.Add(Refuse(
                "'Zone.Of' is a compile-time constructor and requires a string literal argument, "
                + "such as 'Zone.Of(\"Europe/Stockholm\")'. A zone chosen at run time arrives as "
                + "a `Zone` parameter.",
                call.Location));
            return;
        }

        var id = literal.RawValue;
        if (Runtime.Tzdb.ZoneDatabase.Contains(id)) return;

        var suggestion = Nearest(id);
        diagnostics.Add(Refuse(
            $"'Zone.Of(\"{id}\")' names no zone of the bundled time zone database "
            + $"({Runtime.Tzdb.ZoneDatabase.Version})."
            + (suggestion is null ? "" : $" Did you mean '{suggestion}'?"),
            literal.Location));
    }

    private static string? Nearest(string id)
    {
        var ids = Runtime.Tzdb.ZoneDatabase.Ids;

        // Case alone: `europe/stockholm`.
        if (Single(ids.Where(c => string.Equals(c, id, StringComparison.OrdinalIgnoreCase))) is { } cased)
            return cased;

        var normalized = Normalize(id);
        if (Single(ids.Where(c => Normalize(c) == normalized)) is { } separated)
            return separated;

        var leaf = LastSegment(id);
        var area = Area(id);
        var byLeaf = ids.Where(c =>
            string.Equals(LastSegment(c), leaf, StringComparison.OrdinalIgnoreCase)
            && (area is null || string.Equals(Area(c), area, StringComparison.OrdinalIgnoreCase)));
        if (Single(byLeaf) is { } leafMatch) return leafMatch;

        if (area is null) return null;
        return Single(ids.Where(c =>
            string.Equals(Area(c), area, StringComparison.OrdinalIgnoreCase)
            && DiffersByOneCharacter(LastSegment(c), leaf)));
    }

    private static string? Single(IEnumerable<string> candidates)
    {
        var found = candidates.Take(2).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    private static string Normalize(string id) =>
        id.Replace('\\', '/').Replace(' ', '_').Replace('-', '_').ToUpperInvariant();

    private static string LastSegment(string id)
    {
        var index = id.LastIndexOf('/');
        return index < 0 ? id : id.Substring(index + 1);
    }

    private static string? Area(string id)
    {
        var index = id.IndexOf('/');
        return index < 0 ? null : id.Substring(0, index);
    }

    private static bool DiffersByOneCharacter(string candidate, string written)
    {
        var (longer, shorter) = candidate.Length > written.Length
            ? (candidate, written)
            : (written, candidate);
        if (longer.Length - shorter.Length != 1) return false;

        var skipped = false;
        for (int i = 0, j = 0; i < longer.Length; i++)
        {
            if (j < shorter.Length
                && char.ToUpperInvariant(longer[i]) == char.ToUpperInvariant(shorter[j]))
            {
                j++;
                continue;
            }
            if (skipped) return false;
            skipped = true;
        }
        return true;
    }

    private static string MemberOfAValue(BuiltInConstructors.Owner owner, string path) =>
        $"'{path}' reads a member of a `{owner.Name}`, and a `{owner.Name}.` path carries none. "
        + $"A `{owner.Name}` is built with "
        + string.Join(", ", owner.Constructors.Select(c => Describe(owner, c)))
        + ". " + owner.MemberAlternative;

    private static string Collides(BuiltInConstructors.Owner owner, string path) =>
        $"'{path}' starts at a value named `{owner.Name}`, and `{owner.Name}` is a built-in type "
        + $"name. A value of that name reads as the built-in only when its type is `{owner.Name}`. "
        + "Rename the parameter, "
        + "the field or the binding. A module that wants the name for itself declares a `shape`, "
        + "`entity`, `union`, `error` or `type` of it.";

    private static Diagnostic Refuse(string message, SourceLocation location) =>
        new(DiagnosticCodes.InvalidBuiltInConstructor, message, DiagnosticSeverity.Error, location);
}
