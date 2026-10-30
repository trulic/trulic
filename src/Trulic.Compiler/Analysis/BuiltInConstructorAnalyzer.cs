using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Closes the constructor surface of every built-in scalar that has one (#795,
/// #798, ADR-0029).
/// <para>
/// <see cref="BuiltInConstructors"/> owns the spellings a module may write:
/// <c>Zone.Utc</c> is a value, <c>Zone.FixedOffset(hours, minutes)</c> is total
/// and machine-independent, <c>Zone.Of("Europe/Stockholm")</c> names a zone of
/// the bundled release and takes a string LITERAL, and the three
/// <c>CalendarDuration</c> spellings take ordinary expressions.
/// </para>
/// <para>
/// EVERY OTHER MEMBER OF SUCH A PATH IS REFUSED, and that is the point rather
/// than tidiness. These are built-in type names, so
/// <c>UndefinedReferenceAnalyzer</c> reports nothing here. A member the runtime
/// happens to expose otherwise passes analysis, passes Roslyn, and throws or
/// answers wrongly at run time. <c>Zone.Named</c> is the one that matters,
/// because emitted code calls it. One member name survives. It is <c>.text</c>,
/// the rendering §3.12 gives every value.
/// </para>
/// <para>
/// <see cref="MemberSurfaceAnalyzer"/> owns typed value receivers. It refuses
/// a member outside the declared Trulic surface as <c>TRULIC2123</c>.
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
/// A VALUE of the name is refused rather than passed, unless its declared type
/// is the built-in (Color Color keeps the static reading). No rule judges a
/// member called on such a value (#1036), so <c>Zone.Named("…")</c> on it
/// would reach the host compiler unchecked.
/// <c>probes/795-zone-bound-name/</c> records the refusal.
/// </para>
/// <para>
/// The binding question is asked PER SITE. A binder in one match arm does not
/// reach its sibling arm. A lambda parameter does not reach the expression
/// around the lambda. The verdict turns on the answer, so an over-approximate
/// one refuses a legal program with a non-overridable error.
/// </para>
/// </summary>
public static class BuiltInConstructorAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) return [];

        var modules = allModules ?? [module];
        var lookup = UfcsRewriter.BuildModuleLookup(modules);

        // WHO OWNS THE HEAD IN C#, which is a narrower question than which
        // declaration rebinds the Trulic name. Any other question here makes
        // the two halves disagree about one program.
        // `BuiltInConstructorSurfaceTests.TheTwoHalves_AgreeOnWhoOwnsTheName`
        // crosses every declaration kind against the emitted head.
        var declared = VariantDomains.BuiltInNamesOwnedInCSharp(module, lookup);
        var owners = BuiltInConstructors.All.Where(o => !declared.Contains(o.Name)).ToList();
        if (owners.Count == 0) return [];

        // BinderTierIndependenceTests holds the per-site binder answer across
        // the lower and full tiers. This original-tree pass needs that answer.
        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(module, modules);
        var diagnostics = new List<Diagnostic>();
        foreach (var owner in owners)
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            Refuse(owner, root, analysis, diagnostics);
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
        BuiltInConstructors.Owner owner,
        ExpressionRoot root,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var sites = BoundSites.Collect(root, analysis, node => IsSite(owner.Name, node));
        // No site means no path rooted on the name. It also means no `match`
        // whose arm pattern could carry one. So there is nothing to judge.
        if (sites.Count == 0) return;

        var boundAt = new Dictionary<AstNode, bool>(ByReference.Instance);
        // A value of the built-in type keeps the static reading (Color Color),
        // which is the reading the emitter lowers.
        // A call with two readings is TRULIC2130's alone.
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

        // The walked tree, not the caller's. `BoundSites` reconstructs a
        // root that mentions `self`, and a reference lookup against the stale
        // tree matches nothing.
        Walk(owner, sites[0].Root, root.Scope.ContainsKey(owner.Name), boundAt, twoReadings, analysis,
            diagnostics);
    }

    /// <summary>
    /// The nodes the per-site scope is read at. Every path rooted on the name
    /// is one. So is a <c>match</c>. The binder visits an arm's subject, its
    /// guard and its body, and never its PATTERN. So a path written in a
    /// pattern reaches the walk below through no site of its own. The binder
    /// does visit a table row's patterns, so such a path is already a site.
    /// </summary>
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

    /// <summary>
    /// The walk skips a CALL's own target. That target is the constructor's
    /// NAME rather than a value written on its own. Descending into it would
    /// report every <c>Zone.Of("…")</c> twice.
    /// </summary>
    private static void Walk(
        BuiltInConstructors.Owner owner, AstNode node, bool nameIsBound,
        IReadOnlyDictionary<AstNode, bool> boundAt, ISet<AstNode> twoReadings, ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (boundAt.TryGetValue(node, out var here)) nameIsBound = here;

        AstNode? skip = null;
        switch (node)
        {
            // A function the module names under this spelling owns the call,
            // so the head is an import qualifier, not the built-in.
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
            // A member read off a CONSTRUCTED value — `Zone.Of("UTC").Id`. The
            // call breaks the name up, so the path rule above cannot see it.
            case MemberAccessExpr { Object: CallExpr { Target: QualifiedIdentifierExpr
                    { Parts.Count: 2 } constructed } } read
                when constructed.Parts[0] == owner.Name
                    && !nameIsBound
                    && !IntrinsicMemberCalls.UniversalProjection(read.MemberName):
                diagnostics.Add(Refuse(
                    MemberOfAValue(owner, $"{string.Join(".", constructed.Parts)}(…).{read.MemberName}"),
                    read.Location));
                break;
            // A member read off a constructed PATH — `Zone.Utc.in`. A member
            // name the lexer reserves ends the qualified name, so the path
            // rule above sees `Zone.Utc` and stops.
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

    /// <summary>
    /// Whether the path is a constructor plus the RENDERING §3.12 gives every
    /// value — <c>Zone.Utc.text</c> — followed by any members of that
    /// <c>String</c>. The members after the rendering are the string's, so the
    /// intrinsic rules judge them (#809).
    /// <para>
    /// Read from <see cref="IntrinsicMemberCalls.UniversalProjection"/>, which
    /// answers "does this name lower without reading the receiver's type".
    /// The wider "is this name an intrinsic" answers a DIFFERENT question. It
    /// says yes for <c>length</c>, <c>map</c> and <c>in</c> as well.
    /// <c>Zone.Utc.length</c> would emit <c>TrulicString.Length</c> over a
    /// zone.
    /// </para>
    /// </summary>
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

        // The one constructor whose ARGUMENT is checked here rather than by the
        // type rules: a zone identifier names a row of the bundled release, and
        // a misspelling is a compile-time fact.
        if (owner.Name == "Zone" && member == "Of") ValidateZoneOf(call, diagnostics);
    }

    /// <summary>
    /// The message names every spelling the language DOES offer, because the
    /// surface is small enough to state and an author reaching a refused member
    /// has no other way to learn it.
    /// </summary>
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
    /// A slashed id is the spelling an adopter actually mistypes
    /// (<c>Europe/Stockholmm</c>, <c>America/New York</c>), so it gets a
    /// suggestion rather than a bare refusal.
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
    /// The refusal for a path that reads a member OFF a built-in value. Shaped
    /// like <see cref="Unknown"/>: it names the wrong segment, lists every
    /// spelling the language offers, and names what to write instead.
    /// <para>
    /// The runtime type carries public members because emitted code lives in
    /// another assembly. This spelling offers none of them.
    /// </para>
    /// </summary>
    private static string MemberOfAValue(BuiltInConstructors.Owner owner, string path) =>
        $"'{path}' reads a member of a `{owner.Name}`, and a `{owner.Name}.` path carries none. "
        + $"A `{owner.Name}` is built with "
        + string.Join(", ", owner.Constructors.Select(c => Describe(owner, c)))
        + ". " + owner.MemberAlternative;

    /// <summary>
    /// The refusal for a path rooted on a VALUE of a built-in's name whose type
    /// is not that built-in.
    /// <para>
    /// Naming the collision is the whole point. The member message would send
    /// the author to the constructor surface. The fault is the name.
    /// </para>
    /// </summary>
    private static string Collides(BuiltInConstructors.Owner owner, string path) =>
        $"'{path}' starts at a value named `{owner.Name}`, and `{owner.Name}` is a built-in type "
        + $"name. A value of that name reads as the built-in only when its type is `{owner.Name}`. "
        + "Rename the parameter, "
        + "the field or the binding. A module that wants the name for itself declares a `shape`, "
        + "`entity`, `union`, `error` or `type` of it.";

    private static Diagnostic Refuse(string message, SourceLocation location) =>
        new(DiagnosticCodes.InvalidBuiltInConstructor, message, DiagnosticSeverity.Error, location);
}
