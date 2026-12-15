using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class BuiltInConstructorAnalyzer
{
    internal enum SiteKind
    {
        Call,
        QualifiedName,
        MemberAccess,
    }

    internal readonly record struct SiteKey(SiteKind Kind, SourceLocation Location, SourceLocation? End);

    internal readonly record struct SiteFact(bool NameIsBound, bool TwoReadings, bool ClaimedByFunction);

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Analyze(module, allModules, precomputedAnalysis: null);

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, ModuleAnalysis? precomputedAnalysis)
    {
        if (module is null) return [];
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            return [];

        var modules = allModules ?? [module];
        var lookup = precomputedAnalysis?.ModuleLookup ?? ModuleVisibility.BuildModuleLookup(modules);

        var declared = VariantDomains.BuiltInNamesOwnedInCSharp(module, lookup);
        var owners = BuiltInConstructors.All.Where(o => !declared.Contains(o.Name)).ToList();
        if (owners.Count == 0) return [];

        var analysis = precomputedAnalysis ?? ModuleAnalysis.BuildWithoutCallReturnTypes(module, modules);
        var factsByOwner = new Dictionary<string, IReadOnlyDictionary<SiteKey, SiteFact>>(StringComparer.Ordinal);
        foreach (var owner in owners)
        {
            var facts = CollectSiteFacts(owner, module, analysis);
            if (facts.Count > 0)
                factsByOwner[owner.Name] = facts;
        }
        return Analyze(syntax, owners, factsByOwner);
    }

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleSyntax module,
        IReadOnlyList<BuiltInConstructors.Owner> owners,
        IReadOnlyDictionary<string, IReadOnlyDictionary<SiteKey, SiteFact>> factsByOwner)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        var diagnostics = new List<Diagnostic>();
        foreach (var owner in owners)
        {
            if (!factsByOwner.TryGetValue(owner.Name, out var siteFacts) || siteFacts.Count == 0)
                continue;
            foreach (var root in SyntaxWalk.WrittenRoots(module))
                Walk(owner, root, siteFacts, diagnostics);
        }
        return diagnostics;
    }

    private static Dictionary<SiteKey, SiteFact> CollectSiteFacts(
        BuiltInConstructors.Owner owner,
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var facts = new Dictionary<SiteKey, SiteFact>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var sites = HirReader.After.Collect(root, analysis, node => IsSite(owner.Name, node));
            foreach (var site in sites)
            {
                var nameIsBound = site.Binders.Contains(owner.Name)
                    && !(site.Scope.TryGetValue(owner.Name, out var type) && type == owner.Name);
                if (site.Node is MatchExpressionSyntax match)
                {
                    foreach (var arm in match.Arms)
                        if (arm.Pattern is { } pattern)
                            RecordPattern(pattern, nameIsBound, site);
                    continue;
                }
                RecordSite(site.Node, nameIsBound, site);
            }
        }
        return facts;

        void RecordPattern(SyntaxView node, bool nameIsBound, BoundSite site)
        {
            if (IsSite(owner.Name, node))
                RecordSite(node, nameIsBound, site);
            foreach (var child in SyntaxWalk.Children(node))
                RecordPattern(child, nameIsBound, site);
        }

        void RecordSite(SyntaxView node, bool nameIsBound, BoundSite site)
        {
            switch (node)
            {
                case CallExpressionSyntax { Target: QualifiedNameExpressionSyntax target } call:
                {
                    var twoReadings = ColorColorCalls.TwoReadings(
                        target, Binding.ScopeType.In(owner.Name, site.Types, site.BoundTypes),
                        analysis) != ColorColorCalls.StaticMember.None;
                    var claimed = BuiltInHeadedQualifiedNames.ClaimedByFunction(target, analysis);
                    facts[new SiteKey(SiteKind.Call, call.Location, call.End)] =
                        new SiteFact(nameIsBound, twoReadings, claimed);
                    break;
                }
                case CasePayloadPatternSyntax { Target: CasePatternSyntax } callPat:
                    facts[new SiteKey(SiteKind.Call, callPat.Location, callPat.End)] =
                        new SiteFact(nameIsBound, false, false);
                    break;
                case QualifiedNameExpressionSyntax qid:
                    facts[new SiteKey(SiteKind.QualifiedName, qid.Location, qid.End)] =
                        new SiteFact(nameIsBound, false, false);
                    break;
                case CasePatternSyntax patQid:
                    facts[new SiteKey(SiteKind.QualifiedName, patQid.Location, patQid.End)] =
                        new SiteFact(nameIsBound, false, false);
                    break;
                case MemberAccessExpressionSyntax read:
                    facts[new SiteKey(SiteKind.MemberAccess, read.Location, read.End)] =
                        new SiteFact(nameIsBound, false, false);
                    break;
                case MemberAccessPatternSyntax readPat:
                    facts[new SiteKey(SiteKind.MemberAccess, readPat.Location, readPat.End)] =
                        new SiteFact(nameIsBound, false, false);
                    break;
            }
        }
    }

    private static bool IsSite(string owner, SyntaxView node) => node switch
    {
        MatchExpressionSyntax => true,
        CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: 2 } target } =>
            target.Parts[0] == owner,
        CasePayloadPatternSyntax { Target: CasePatternSyntax { Parts.Count: 2 } target } =>
            target.Parts[0] == owner,
        QualifiedNameExpressionSyntax { Parts.Count: >= 2 } value => value.Parts[0] == owner,
        CasePatternSyntax { Parts.Count: >= 2 } value => value.Parts[0] == owner,
        MemberAccessExpressionSyntax { Object: CallExpressionSyntax { Target: QualifiedNameExpressionSyntax
            { Parts.Count: 2 } constructed } } => constructed.Parts[0] == owner,
        MemberAccessPatternSyntax { Object: CasePayloadPatternSyntax { Target: CasePatternSyntax
            { Parts.Count: 2 } constructed } } => constructed.Parts[0] == owner,
        MemberAccessExpressionSyntax { Object: QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path } =>
            path.Parts[0] == owner,
        MemberAccessPatternSyntax { Object: CasePatternSyntax { Parts.Count: >= 2 } path } =>
            path.Parts[0] == owner,
        _ => false,
    };

    private static void Walk(
        BuiltInConstructors.Owner owner,
        SyntaxView view,
        IReadOnlyDictionary<SiteKey, SiteFact> siteFacts,
        List<Diagnostic> diagnostics)
    {
        SyntaxView? skip = null;
        switch (view)
        {
            case CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: { Count: 2 } parts } target } call
                when parts[0] == owner.Name
                    && siteFacts.TryGetValue(new SiteKey(SiteKind.Call, call.Location, call.End), out var callFact):
                HandleCall(owner, parts, call.Arguments, call.Location, callFact, diagnostics);
                skip = target;
                break;

            case CasePayloadPatternSyntax { Target: CasePatternSyntax { Parts: { Count: 2 } parts } target } callPat
                when parts[0] == owner.Name
                    && siteFacts.TryGetValue(new SiteKey(SiteKind.Call, callPat.Location, callPat.End), out var patCallFact):
                HandleCall(owner, parts, callPat.Arguments, callPat.Location, patCallFact, diagnostics);
                skip = target;
                break;

            case QualifiedNameExpressionSyntax { Parts: { Count: >= 2 } parts } value
                when parts[0] == owner.Name
                    && siteFacts.TryGetValue(new SiteKey(SiteKind.QualifiedName, value.Location, value.End), out var valueFact):
                ValidateValue(owner, parts, value.Location, valueFact.NameIsBound, diagnostics);
                break;

            case CasePatternSyntax { Parts: { Count: >= 2 } parts } patValue
                when parts[0] == owner.Name
                    && siteFacts.TryGetValue(new SiteKey(SiteKind.QualifiedName, patValue.Location, patValue.End), out var patValueFact):
                ValidateValue(owner, parts, patValue.Location, patValueFact.NameIsBound, diagnostics);
                break;

            case MemberAccessExpressionSyntax { Object: CallExpressionSyntax { Target: QualifiedNameExpressionSyntax
                    { Parts: { Count: 2 } constructed } }, MemberName: { } memberName } read
                when constructed[0] == owner.Name
                    && siteFacts.TryGetValue(new SiteKey(SiteKind.MemberAccess, read.Location, read.End), out var readFact)
                    && !readFact.NameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(memberName):
                diagnostics.Add(Refuse(
                    MemberOfAValue(owner, $"{string.Join(".", constructed)}(…).{memberName}"),
                    read.Location));
                break;

            case MemberAccessPatternSyntax { Object: CasePayloadPatternSyntax { Target: CasePatternSyntax
                    { Parts: { Count: 2 } constructed } }, MemberName: { } memberName } readPat
                when constructed[0] == owner.Name
                    && siteFacts.TryGetValue(new SiteKey(SiteKind.MemberAccess, readPat.Location, readPat.End), out var readPatFact)
                    && !readPatFact.NameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(memberName):
                diagnostics.Add(Refuse(
                    MemberOfAValue(owner, $"{string.Join(".", constructed)}(…).{memberName}"),
                    readPat.Location));
                break;

            case MemberAccessExpressionSyntax { Object: QualifiedNameExpressionSyntax
                    { Parts: { Count: >= 2 } path }, MemberName: { } memberName } read
                when path[0] == owner.Name
                    && siteFacts.TryGetValue(new SiteKey(SiteKind.MemberAccess, read.Location, read.End), out var pathFact)
                    && !pathFact.NameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(memberName)
                    && !RendersTheValue(owner, path):
                diagnostics.Add(Refuse(
                    MemberOfAValue(owner, $"{string.Join(".", path)}.{memberName}"),
                    read.Location));
                break;

            case MemberAccessPatternSyntax { Object: CasePatternSyntax
                    { Parts: { Count: >= 2 } path }, MemberName: { } memberName } readPat
                when path[0] == owner.Name
                    && siteFacts.TryGetValue(new SiteKey(SiteKind.MemberAccess, readPat.Location, readPat.End), out var pathPatFact)
                    && !pathPatFact.NameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(memberName)
                    && !RendersTheValue(owner, path):
                diagnostics.Add(Refuse(
                    MemberOfAValue(owner, $"{string.Join(".", path)}.{memberName}"),
                    readPat.Location));
                break;
        }

        foreach (var child in SyntaxWalk.Children(view))
            if (!ReferenceEquals(child, skip))
                Walk(owner, child, siteFacts, diagnostics);
    }

    private static void HandleCall(
        BuiltInConstructors.Owner owner,
        IReadOnlyList<string> parts,
        IReadOnlyList<SyntaxView> arguments,
        SourceLocation callLocation,
        SiteFact fact,
        List<Diagnostic> diagnostics)
    {
        if (fact.ClaimedByFunction || fact.TwoReadings)
            return;
        if (fact.NameIsBound)
            diagnostics.Add(Refuse(Collides(owner, string.Join(".", parts)), callLocation));
        else
            ValidateCall(owner, parts[1], arguments, callLocation, diagnostics);
    }

    private static void ValidateValue(
        BuiltInConstructors.Owner owner,
        IReadOnlyList<string> parts,
        SourceLocation location,
        bool nameIsBound,
        List<Diagnostic> diagnostics)
    {
        var member = parts[1];

        if (nameIsBound)
        {
            diagnostics.Add(Refuse(Collides(owner, string.Join(".", parts)), location));
            return;
        }

        if (parts.Count > 2)
        {
            if (!RendersTheValue(owner, parts)) diagnostics.Add(
                Refuse(MemberOfAValue(owner, string.Join(".", parts)), location));
            return;
        }

        if (BuiltInConstructors.Named(owner.Name, member) is { IsValue: true }) return;

        diagnostics.Add(Refuse(
            BuiltInConstructors.Named(owner.Name, member) is not null
                ? $"'{owner.Name}.{member}' is a constructor, not a value — write its arguments "
                    + "in parentheses."
                : Unknown(owner, member),
            location));
    }

    private static bool RendersTheValue(
        BuiltInConstructors.Owner owner, IReadOnlyList<string> parts) =>
        parts.Count >= 3
        && BuiltInConstructors.Named(owner.Name, parts[1]) is { IsValue: true }
        && IntrinsicMemberCalls.UniversalProjection(parts[2]);

    private static void ValidateCall(
        BuiltInConstructors.Owner owner,
        string member,
        IReadOnlyList<SyntaxView> arguments,
        SourceLocation callLocation,
        List<Diagnostic> diagnostics)
    {
        if (BuiltInConstructors.Named(owner.Name, member) is not { } constructor)
        {
            diagnostics.Add(Refuse(Unknown(owner, member), callLocation));
            return;
        }

        if (constructor.IsValue)
        {
            diagnostics.Add(Refuse(
                $"'{owner.Name}.{member}' is a value, not a function — write it without "
                + "parentheses.",
                callLocation));
            return;
        }

        if (arguments.Count != constructor.Arity)
        {
            diagnostics.Add(Refuse(
                $"'{owner.Name}.{member}' takes {Count(constructor.Arity)}, and this call gives "
                + $"{Count(arguments.Count)}.",
                callLocation));
            return;
        }

        if (owner.Name == "Zone" && member == "Of") ValidateZoneOf(arguments[0], callLocation, diagnostics);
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

    private static void ValidateZoneOf(SyntaxView argument, SourceLocation callLocation, List<Diagnostic> diagnostics)
    {
        var id = argument switch
        {
            LiteralExpressionSyntax { LiteralKind: LiteralKind.String, RawValue: { } raw } => raw,
            LiteralPatternSyntax { LiteralKind: LiteralKind.String, RawValue: { } raw } => raw,
            _ => null,
        };
        if (id is null)
        {
            diagnostics.Add(Refuse(
                "'Zone.Of' is a compile-time constructor and requires a string literal argument, "
                + "such as 'Zone.Of(\"Europe/Stockholm\")'. A zone chosen at run time arrives as "
                + "a `Zone` parameter.",
                callLocation));
            return;
        }

        if (Runtime.Tzdb.ZoneDatabase.Contains(id)) return;

        var suggestion = Nearest(id);
        diagnostics.Add(Refuse(
            $"'Zone.Of(\"{id}\")' names no zone of the bundled time zone database "
            + $"({Runtime.Tzdb.ZoneDatabase.Version})."
            + (suggestion is null ? "" : $" Did you mean '{suggestion}'?"),
            argument.Location));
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
