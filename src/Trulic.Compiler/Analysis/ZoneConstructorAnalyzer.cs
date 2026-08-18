using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Closes the <c>Zone</c> surface (#795, ADR-0029).
/// <para>
/// <c>ZoneConstructors</c> owns the three spellings a module may write.
/// <c>Zone.Utc</c> is a value. <c>Zone.FixedOffset(hours, minutes)</c> is
/// total and machine-independent. <c>Zone.Of("Europe/Stockholm")</c> names a
/// zone of the bundled release and takes a string LITERAL, so a misspelt zone
/// is <c>TRULIC2110</c> at compile time rather than a throw from a rule that
/// passed every gate.
/// </para>
/// <para>
/// EVERY OTHER MEMBER OF A <c>Zone.</c> PATH IS REFUSED, and that is the point
/// rather than tidiness. <c>Zone</c> is a built-in type name, so
/// <c>UndefinedReferenceAnalyzer</c> reports nothing here. A member the runtime
/// happens to expose otherwise passes analysis, passes Roslyn, and throws at
/// run time. <c>Named</c> is the one that matters, because emitted code calls
/// it. One member name survives. It is <c>.text</c>, the rendering §3.12 gives
/// every value.
/// </para>
/// <para>
/// A <c>Zone</c>-TYPED VALUE RECEIVER IS ANOTHER ROUTE, and it stays open.
/// <see cref="IsSite"/> reads the head of the path, so it never sees that
/// spelling. <c>z.Id</c> on a parameter <c>z: Zone</c> reaches the
/// bundled-release identifier. That route is #739, untyped member access,
/// which reaches <c>String</c>, <c>Decimal</c> and <c>Uuid</c> too.
/// <c>probes/795-zone-value-receiver/</c> records it.
/// </para>
/// <para>
/// WHO OWNS THE HEAD IN C# is the question. A declaration answers it only
/// when it lands under the very name it declares. So this declines for
/// exactly those declarations. A FUNCTION of the name owns no C# type. A
/// <c>trait</c> lands as <c>IZone</c> and a <c>tag</c> as
/// <c>ZoneAttribute</c>. Under all three the emitted head still reaches
/// <c>Trulic.Runtime.Zone</c>. So declining there turns this gate off over
/// code that reaches the run-time entry point.
/// </para>
/// <para>
/// A VALUE named <c>Zone</c> does not own the head either, for the same
/// reason. So a path rooted on one is refused rather than passed. That refusal
/// is truthful. The emitted head is <c>Trulic.Runtime.Zone</c>, so the value
/// is never read and <c>Zone.Named("…")</c> reaches the run-time entry point.
/// <c>probes/795-zone-bound-name/</c> records the emit half, which is the #693
/// family.
/// </para>
/// <para>
/// The binding question is asked PER SITE. A binder in one match arm does not
/// reach its sibling arm. A lambda parameter does not reach the expression
/// around the lambda. The verdict turns on the answer, so an over-approximate
/// one refuses a legal program with a non-overridable error.
/// </para>
/// </summary>
public static class ZoneConstructorAnalyzer
{
    private const string Owner = "Zone";

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) return [];

        var modules = allModules ?? [module];
        var lookup = UfcsRewriter.BuildModuleLookup(modules);

        // WHO OWNS THE HEAD IN C#, which is a narrower question than which
        // declaration rebinds the Trulic name. Any other question here makes
        // the two halves disagree about one program.
        // `ZoneConstructorSurfaceTests.TheTwoHalves_AgreeOnWhoOwnsTheName`
        // crosses every declaration kind against the emitted head.
        if (VariantDomains.BuiltInNamesOwnedInCSharp(module, lookup).Contains(Owner))
            return [];

        var analysis = ModuleAnalysis.Build(module, modules);
        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            Refuse(root, analysis, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// Refuses one expression root, with the binding question asked PER SITE.
    /// <para>
    /// The verdict turns on it, so an answer for the whole root is not enough.
    /// A binder in one match arm does not shadow the sibling arm. A lambda
    /// parameter does not shadow the expression around the lambda. "Bound
    /// anywhere under this root" refuses both of those. Each such refusal is a
    /// non-overridable error on a program the base release compiles and runs.
    /// </para>
    /// <para>
    /// <see cref="BoundSites"/> owns scope, so the per-site answer is READ from
    /// it. A match-arm pattern is not a site of that walk. A path written
    /// inside one therefore inherits the enclosing <c>match</c>'s answer, which
    /// is the scope a pattern is read in.
    /// </para>
    /// </summary>
    private static void Refuse(
        ExpressionRoot root, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var sites = BoundSites.Collect(root.Node, root.Scope, analysis, [], IsSite);
        // No site means no path rooted on the name. It also means no `match`
        // whose arm pattern could carry one. So there is nothing to judge.
        if (sites.Count == 0) return;

        var boundAt = new Dictionary<AstNode, bool>(ByReference.Instance);
        foreach (var site in sites) boundAt[site.Node] = site.Binders.Contains(Owner);

        // The walked tree, not the caller's. `BoundSites` reconstructs a
        // root that mentions `self`, and a reference lookup against the stale
        // tree matches nothing.
        Walk(sites[0].Root, root.Scope.ContainsKey(Owner), boundAt, diagnostics);
    }

    /// <summary>
    /// The nodes the per-site scope is read at. Every path rooted on the name
    /// is one. So is a <c>match</c>. The binder visits an arm's subject, its
    /// guard and its body, and never its PATTERN. So a path written in a
    /// pattern reaches the walk below through no site of its own. The binder
    /// does visit a table row's patterns, so such a path is already a site.
    /// </summary>
    private static bool IsSite(AstNode node) => node switch
    {
        MatchExpr => true,
        CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } target } =>
            target.Parts[0] == Owner,
        QualifiedIdentifierExpr { Parts.Count: >= 2 } value => value.Parts[0] == Owner,
        MemberAccessExpr { Object: CallExpr { Target: QualifiedIdentifierExpr
            { Parts.Count: 2 } constructed } } => constructed.Parts[0] == Owner,
        MemberAccessExpr { Object: QualifiedIdentifierExpr { Parts.Count: >= 2 } path } =>
            path.Parts[0] == Owner,
        _ => false,
    };

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(AstNode x, AstNode y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>
    /// The walk skips a CALL's own target. That target is the constructor's
    /// NAME rather than a value written on its own. Descending into it would
    /// report every <c>Zone.Of("…")</c> twice.
    /// </summary>
    private static void Walk(
        AstNode node, bool nameIsBound,
        IReadOnlyDictionary<AstNode, bool> boundAt, List<Diagnostic> diagnostics)
    {
        if (boundAt.TryGetValue(node, out var here)) nameIsBound = here;

        AstNode? skip = null;
        switch (node)
        {
            case CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } target } call
                when target.Parts[0] == Owner:
                if (nameIsBound)
                    diagnostics.Add(Refuse(Collides(string.Join(".", target.Parts)), call.Location));
                else
                    ValidateCall(target.Parts[1], call, diagnostics);
                skip = target;
                break;
            case QualifiedIdentifierExpr { Parts.Count: >= 2 } value when value.Parts[0] == Owner:
                ValidateValue(value, nameIsBound, diagnostics);
                break;
            // A member read off a CONSTRUCTED zone — `Zone.Of("UTC").Id`. The
            // call breaks the name up, so the path rule above cannot see it.
            case MemberAccessExpr { Object: CallExpr { Target: QualifiedIdentifierExpr
                    { Parts.Count: 2 } constructed } } read
                when constructed.Parts[0] == Owner
                    && !nameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(read.MemberName):
                diagnostics.Add(Refuse(MemberOfAZone($"{string.Join(".", constructed.Parts)}(…).{read.MemberName}"), read.Location));
                break;
            // A member read off a zone-valued PATH — `Zone.Utc.in`. A member
            // name the lexer reserves ends the qualified name, so the path
            // rule above sees `Zone.Utc` and stops.
            case MemberAccessExpr { Object: QualifiedIdentifierExpr
                    { Parts.Count: >= 2 } path } read
                when path.Parts[0] == Owner
                    && !nameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(read.MemberName):
                diagnostics.Add(Refuse(
                    MemberOfAZone($"{string.Join(".", path.Parts)}.{read.MemberName}"),
                    read.Location));
                break;
        }

        foreach (var child in AstWalk.Children(node))
            if (!ReferenceEquals(child, skip))
                Walk(child, nameIsBound, boundAt, diagnostics);
    }

    private static void ValidateValue(
        QualifiedIdentifierExpr value, bool nameIsBound, List<Diagnostic> diagnostics)
    {
        var member = value.Parts[1];

        if (nameIsBound)
        {
            diagnostics.Add(Refuse(Collides(string.Join(".", value.Parts)), value.Location));
            return;
        }

        if (value.Parts.Count > 2)
        {
            if (!RendersTheZone(value)) diagnostics.Add(
                Refuse(MemberOfAZone(string.Join(".", value.Parts)), value.Location));
            return;
        }

        if (ZoneConstructors.Named(member) is { IsValue: true }) return;

        diagnostics.Add(Refuse(
            ZoneConstructors.Named(member) is not null
                ? $"'Zone.{member}' is a constructor, not a value — write its arguments in parentheses."
                : Unknown(member),
            value.Location));
    }

    /// <summary>
    /// Whether the path is a constructor plus the RENDERING §3.12 gives every
    /// value — <c>Zone.Utc.text</c>, and nothing longer.
    /// <para>
    /// Read from <see cref="IntrinsicMemberCalls.UniversalProjection"/>, which
    /// answers "does this name lower without reading the receiver's type".
    /// The wider "is this name an intrinsic" answers a DIFFERENT question. It
    /// says yes for <c>length</c>, <c>map</c> and <c>in</c> as well.
    /// <c>Zone.Utc.length</c> then emits <c>TrulicString.Length</c> over a
    /// zone, and <c>Zone.Utc.in</c> emits a C# keyword.
    /// </para>
    /// <para>
    /// ONE tail segment, and this rule reaches the PATH spelling alone. The
    /// emitter lowers the last segment of a qualified name alone, so
    /// <c>Zone.Utc.text.length</c> emits <c>.text</c> as a host member. A
    /// constructor call keeps its receiver, so
    /// <c>Zone.Of("UTC").text.length</c> lowers and stays legal.
    /// </para>
    /// </summary>
    private static bool RendersTheZone(QualifiedIdentifierExpr value) =>
        value.Parts.Count == 3
        && ZoneConstructors.Named(value.Parts[1]) is { IsValue: true }
        && IntrinsicMemberCalls.UniversalProjection(value.Parts[2]);

    private static void ValidateCall(string member, CallExpr call, List<Diagnostic> diagnostics)
    {
        if (ZoneConstructors.Named(member) is not { } constructor)
        {
            diagnostics.Add(Refuse(Unknown(member), call.Location));
            return;
        }

        if (constructor.IsValue)
        {
            diagnostics.Add(Refuse(
                $"'Zone.{member}' is a value, not a function — write it without parentheses.",
                call.Location));
            return;
        }

        if (call.Arguments.Count != constructor.Arity)
        {
            diagnostics.Add(Refuse(
                $"'Zone.{member}' takes {Count(constructor.Arity)}, and this call gives "
                + $"{Count(call.Arguments.Count)}.",
                call.Location));
            return;
        }

        if (member == "Of") ValidateOf(call, diagnostics);
    }

    /// <summary>
    /// The message names every spelling the language DOES offer, because the
    /// surface is small enough to state and an author reaching a refused member
    /// has no other way to learn it.
    /// </summary>
    private static string Unknown(string member) =>
        $"'Zone.{member}' is not part of the `Zone` surface. A `Zone` is built with "
        + string.Join(", ", ZoneConstructors.All.Select(Describe))
        + ". A zone chosen at run time arrives as a `Zone` parameter.";

    private static string Describe(ZoneConstructors.Constructor constructor) =>
        constructor.IsValue
            ? $"'Zone.{constructor.Name}'"
            : $"'Zone.{constructor.Name}' ({Count(constructor.Arity)})";

    private static string Count(int arguments) =>
        arguments == 1 ? "1 argument" : $"{arguments} arguments";

    private static void ValidateOf(CallExpr call, List<Diagnostic> diagnostics)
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

    /// <summary>
    /// The bundled zone an author most likely meant, or null.
    /// <para>
    /// POSITIVE determination only, and each rule below is an EVIDENCED one: a
    /// guess with no evidence sends an author to a zone they did not mean,
    /// which is worse than no suggestion at all. So a candidate must differ
    /// only in case, only in a separator, or only in its last segment — never
    /// merely in "distance".
    /// </para>
    /// <para>
    /// A slashed id used to return null outright, which is the spelling an
    /// adopter actually mistypes: <c>Europe/Stockholmm</c> and
    /// <c>America/New York</c> got a bare refusal.
    /// </para>
    /// </summary>
    private static string? Nearest(string id)
    {
        var ids = Runtime.Tzdb.ZoneDatabase.Ids;

        // Case alone: `europe/stockholm`.
        if (Single(ids.Where(c => string.Equals(c, id, StringComparison.OrdinalIgnoreCase))) is { } cased)
            return cased;

        // A separator alone: an underscore written as a space or a hyphen, or a
        // back slash written for a forward one.
        var normalized = Normalize(id);
        if (Single(ids.Where(c => Normalize(c) == normalized)) is { } separated)
            return separated;

        // The LAST SEGMENT alone, in either direction: `Stockholm` for
        // `Europe/Stockholm`, and `Europe/Stockholmm` for a mistyped one. The
        // area must not disagree when the author stated one.
        var leaf = LastSegment(id);
        var area = Area(id);
        var byLeaf = ids.Where(c =>
            string.Equals(LastSegment(c), leaf, StringComparison.OrdinalIgnoreCase)
            && (area is null || string.Equals(Area(c), area, StringComparison.OrdinalIgnoreCase)));
        if (Single(byLeaf) is { } leafMatch) return leafMatch;

        // One extra or one missing character in the last segment, with the area
        // STATED and agreeing. The area is required here: over a bare `Eastern`
        // this rule reaches `Pacific/Easter`, which is one character away and
        // not what the author meant. With the area written, the rest of the
        // identifier matches exactly and the single character is the mistype.
        if (area is null) return null;
        return Single(ids.Where(c =>
            string.Equals(Area(c), area, StringComparison.OrdinalIgnoreCase)
            && DiffersByOneCharacter(LastSegment(c), leaf)));
    }

    /// <summary>The one candidate, or null when none or several match. Several
    /// is not a suggestion — it is a choice this cannot make.</summary>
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

    /// <summary>Whether one segment is the other with a single character added
    /// or removed — the mistype an author makes, and nothing looser.</summary>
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

    /// <summary>
    /// The refusal for a path that reads a member OFF a zone. Shaped like
    /// <see cref="Unknown"/>: it names the wrong segment, lists every spelling
    /// the language offers, and names the run-time route.
    /// <para>
    /// The runtime type carries public members because emitted code lives in
    /// another assembly. This spelling offers none of them.
    /// </para>
    /// </summary>
    private static string MemberOfAZone(string path) =>
        $"'{path}' reads a member of a `Zone`, and a `Zone.` path carries none. A `Zone` is built "
        + "with " + string.Join(", ", ZoneConstructors.All.Select(Describe))
        + ". `.text` renders one. A zone chosen at run time arrives as a `Zone` parameter. "
        + "To read a civil component, project an `Instant` with `.in(zone)`.";

    /// <summary>
    /// The refusal for a path rooted on a VALUE named <c>Zone</c>. The value
    /// does not own the head. The emitter maps a qualified head through the
    /// scalar ABI, so the emitted path starts at the runtime type.
    /// <para>
    /// Naming the collision is the whole point. The member message would send
    /// the author to the zone surface. The fault is the name.
    /// </para>
    /// </summary>
    private static string Collides(string path) =>
        $"'{path}' starts at a value named `Zone`, and `Zone` is a built-in type name. The "
        + "emitted code reads the built-in there, not the value. Rename the parameter, the "
        + "field or the binding. A module that wants the name for itself declares a `shape`, "
        + "`entity`, `union`, `error` or `type` of it.";

    private static Diagnostic Refuse(string message, SourceLocation location) =>
        new(DiagnosticCodes.InvalidZoneConstructor, message, DiagnosticSeverity.Error, location);
}
