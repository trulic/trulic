using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces ADR-0013: a union / error variant with two or more payload fields
/// must be constructed (and destructured in a <c>match</c> pattern) by named
/// record — <c>TooManyItems { Count: c, Max: m }</c> — never positionally —
/// <c>TooManyItems(c, m)</c>. Positional construction at arity ≥ 2 lets two
/// same-typed fields be silently swapped, the argument-order bug class named
/// fields exist to remove. Positional stays legal at 0–1 fields, where nothing
/// can be misordered. Produces <see cref="DiagnosticCodes.PositionalVariantConstruction"/>
/// (TRULIC2067); <see cref="CollectSites"/> feeds the same locations to
/// <c>compile fix</c>'s positional→named rewrite.
/// </summary>
public static class VariantConstructionAnalyzer
{
    /// <summary>One positional-construction violation: the offending call, the
    /// variant it targets (for the declared field order), and the variant's
    /// owning union/error name.</summary>
    public sealed record Site(CallExpr Call, UnionVariant Variant, string OwnerName);

    /// <param name="named">What the typing pass resolves a call target to
    /// (#733, D15): false for a target it resolves to anything but a variant,
    /// which then constructs none, whatever variant its last two segments
    /// spell; null where it records no symbol.</param>
    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules = null, Func<AstNode, bool?>? named = null)
    {
        var (expectationHeads, rejectionHeads) = ExpectationHeads(module);
        foreach (var site in CollectSites(module, importedModules, named))
        {
            if (rejectionHeads.Contains(site.Call))
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.PositionalVariantConstruction,
                PositionalConstructionMessage(site.OwnerName, site.Variant),
                DiagnosticSeverity.Error,
                site.Call.Location);
        }

        var variants = BuildVariantIndex(module, importedModules);
        var shadowing = BuildShadowingNames(module, importedModules);

        // Argument count where the positional form IS sanctioned (0–1 payload
        // fields; arity ≥ 2 already reported above, and repeating the count
        // there would point at the same fix twice). Covers construction and the
        // mirror-image `match` / `table` destructure alike — codegen can neither
        // invent nor drop a payload field, so a mismatch that reaches it leaks a
        // raw Roslyn error over C# the author never wrote (#586).
        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
            {
                if (node is not CallExpr call
                    || rejectionHeads.Contains(call)
                    || Resolve(call.Target, variants, shadowing, named) is not { } target
                    || target.Variant.Fields.Count >= 2
                    || target.Variant.Fields.Count == call.Arguments.Count
                       && UnionCases.TypeOf(target.Variant) is null)
                {
                    continue;
                }
                // A type case is written over the one value it holds:
                // `Payment.Card(card)` (#1241, D8).
                if (UnionCases.TypeOf(target.Variant) is not null)
                {
                    if (call.Arguments.Count != 1)
                        yield return new Diagnostic(
                            DiagnosticCodes.PositionalVariantArity,
                            $"Case '{target.Owner}.{target.Variant.Name}' holds one value of type '{target.Variant.Name}' but is applied to {call.Arguments.Count} argument(s); "
                            + $"write '{target.Owner}.{target.Variant.Name}(value)'.",
                            DiagnosticSeverity.Error,
                            call.Location);
                    continue;
                }
                yield return new Diagnostic(
                    DiagnosticCodes.PositionalVariantArity,
                    PositionalArityMessage(target.Owner, target.Variant, call.Arguments.Count),
                    DiagnosticSeverity.Error,
                    call.Location);
            }

        // Named-record variant construction must name exactly the variant's
        // declared fields — an unknown/misspelled field would be dropped by
        // codegen, a missing one misaligned (ADR-0013).
        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
            {
                if (node is not ConstructExpr ctor
                    || rejectionHeads.Contains(ctor)
                    || Resolve(ctor.Type.Name, variants) is not { } vr)
                    continue;
                // A bare name shared with a shape/entity/type builds that type,
                // not the variant (same disambiguation as codegen) — don't
                // validate its fields against the variant.
                if (!ctor.Type.Name.Contains('.') && shadowing.Contains(ctor.Type.Name))
                    continue;
                var declared = new HashSet<string>(vr.Variant.Fields.Select(f => f.Name), System.StringComparer.Ordinal);
                var assigned = new HashSet<string>(System.StringComparer.Ordinal);
                var isExpectation = expectationHeads.Contains(ctor);
                foreach (var a in ctor.Assignments)
                {
                    var name = a.Path.Count == 1 ? a.Path[0] : null;
                    // AN EXPECTATION MAY NOT ADMIT WHAT NO ANALYZER READS. The
                    // totality exemption below lets a partial payload through,
                    // and a multi-segment path or a field written twice would
                    // then travel to the emitter, which pairs a payload item
                    // with ONE declared field and silently drops the rest — so
                    // a row could report a verdict over a condition nothing
                    // compared. Both are refused here, with the wording the
                    // `rejects` side uses.
                    if (isExpectation && name is null)
                    {
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            PayloadPathMessage(vr.Owner, vr.Variant, a.Path),
                            DiagnosticSeverity.Error,
                            a.Location);
                        continue;
                    }
                    if (name is not null && !assigned.Add(name) && isExpectation)
                    {
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            DuplicateFieldMessage(vr.Owner, vr.Variant, name),
                            DiagnosticSeverity.Error,
                            a.Location);
                        continue;
                    }
                    if (name is not null && !declared.Contains(name))
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            UnknownFieldMessage(vr.Owner, vr.Variant, name),
                            DiagnosticSeverity.Error,
                            a.Location);
                }
                // An EXPECTATION names the fields it compares and builds no
                // value, so an omitted field is not a missing one (§6.1.3,
                // §7.5). Every other position constructs, and a field left
                // unset there would be misaligned by codegen (ADR-0013).
                if (isExpectation)
                    continue;
                foreach (var f in vr.Variant.Fields)
                    if (!assigned.Contains(f.Name))
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            $"Variant '{vr.Owner}.{vr.Variant.Name}' construction is missing field '{f.Name}'.",
                            DiagnosticSeverity.Error,
                            ctor.Location);
            }
    }

    /// <summary>
    /// The three payload messages, stated once. <see cref="RejectionRowAnalyzer"/>
    /// raises the same three codes over an expectation, which it must resolve
    /// against the channel rather than by name — so it reads the wording here
    /// and one code never speaks two ways.
    /// <para>
    /// The wording says WRITTEN rather than CONSTRUCTED, because one of the two
    /// positions builds no value: a <c>rejects</c> row states which fields must
    /// match. The defect the rule guards is the same in both — a positional
    /// payload of two or more fields depends on an order the author cannot see.
    /// </para>
    /// </summary>
    internal static string PositionalConstructionMessage(string owner, UnionVariant variant)
    {
        var fieldList = string.Join(", ", variant.Fields.Select(f => $"{f.Name}: …"));
        return $"Variant '{owner}.{variant.Name}' has {variant.Fields.Count} payload fields "
            + $"and must be written by name: '{variant.Name} {{ {fieldList} }}', not positionally. "
            + "A positional payload can silently swap two same-typed fields (ADR-0013).";
    }

    /// <inheritdoc cref="PositionalConstructionMessage"/>
    internal static string PositionalArityMessage(string owner, UnionVariant variant, int written)
    {
        var payload = variant.Fields.Count == 0
            ? "no payload"
            : $"1 payload field ({variant.Fields[0].Name}: {variant.Fields[0].Type.Name})";
        return $"Variant '{owner}.{variant.Name}' has {payload} "
            + $"but is applied to {written} {(written == 1 ? "argument" : "arguments")}.";
    }

    /// <inheritdoc cref="PositionalConstructionMessage"/>
    internal static string UnknownFieldMessage(string owner, UnionVariant variant, string field) =>
        $"Variant '{owner}.{variant.Name}' has no field '{field}'. "
        + $"Declared fields: {string.Join(", ", variant.Fields.Select(f => f.Name))}.";

    /// <summary>
    /// The two rules an EXPECTATION payload owes on top of the field-name rule
    /// above. Both exist because an expectation is admitted partially: a
    /// condition the emitter cannot pair with one declared field would
    /// otherwise be dropped in silence while the row still reported a verdict.
    /// Stated here so a <c>rejects</c> payload and an <c>emits</c> payload are
    /// refused in the same words.
    /// </summary>
    internal static string PayloadPathMessage(
        string owner, UnionVariant variant, IReadOnlyList<string> path) =>
        $"Variant '{owner}.{variant.Name}' expectation names the path "
        + $"'{string.Join(".", path)}'. A payload expectation names one declared "
        + "field of the member, not a path through it.";

    /// <inheritdoc cref="PayloadPathMessage"/>
    internal static string DuplicateFieldMessage(
        string owner, UnionVariant variant, string field) =>
        $"Variant '{owner}.{variant.Name}' expectation names field '{field}' twice. "
        + "An expectation states one value per field.";

    /// <summary>Every verify assertion one function
    /// carries, in declaration order. Shared with
    /// <see cref="RejectionRowAnalyzer"/> so the set this analyzer WITHHOLDS a
    /// rejection head from and the set that rule answers for cannot drift.</summary>
    internal static IEnumerable<VerifyAssertion> AssertionsOf(FunctionDecl fn)
    {
        foreach (var a in fn.VerifyBlocks.SelectMany(b => b.Assertions)) yield return a;
        foreach (var a in fn.ForallBlocks.SelectMany(b => b.Assertions)) yield return a;
    }

    /// <summary>Resolves a construct type name (qualified or bare) to a variant,
    /// preferring a qualified match; a bare name resolves only when unambiguous.</summary>
    private static VariantRef? Resolve(string typeName, VariantIndex index)
    {
        var parts = typeName.Split('.');
        if (parts.Length >= 2)
        {
            var key = $"{parts[^2]}.{parts[^1]}";
            return index.ByQualified.TryGetValue(key, out var qref) ? qref : null;
        }
        return index.ByName.TryGetValue(typeName, out var list) && list.Count == 1 ? list[0] : (VariantRef?)null;
    }

    /// <summary>
    /// Collects every positional construction / destructure of a variant with
    /// two or more payload fields, in declaration order over the module. Shared
    /// by <see cref="Analyze"/> and the <c>compile fix</c> rewriter. Imported
    /// modules are indexed too (ADR-0013 covers every <em>visible</em> variant),
    /// so a positionally-constructed imported variant is still flagged; when they
    /// are unavailable (a single-file <c>compile fix</c>) only local variants are
    /// resolved.
    /// </summary>
    public static IReadOnlyList<Site> CollectSites(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules = null) =>
        CollectSites(module, importedModules, null);

    private static List<Site> CollectSites(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules, Func<AstNode, bool?>? named)
    {
        var variants = BuildVariantIndex(module, importedModules);
        // Names that a bare `Name(args)` call could resolve to instead of a
        // variant: functions and non-variant types (shapes/entities/aliases/
        // traits/unions/errors themselves). A bare name colliding with any of
        // these is a real call/construction, not a positional variant — flagging
        // it would false-positive and `compile fix` would destructively rewrite
        // valid code (only the qualified `E.Variant(...)` form is unambiguous).
        var shadowing = BuildShadowingNames(module, importedModules);
        var sites = new List<Site>();
        foreach (var root in RootNodes(module))
        {
            foreach (var node in Descendants(root))
            {
                if (node is not CallExpr call)
                    continue;
                var resolved = Resolve(call.Target, variants, shadowing, named);
                if (resolved is null || resolved.Value.Variant.Fields.Count < 2)
                    continue;
                // A positional variant application always carries plain-expression
                // arguments; the named record form parses as ConstructExpr, never
                // reaching here. Zero-arg calls to a ≥2-field variant are still
                // wrong (all fields unset) and are reported too.
                sites.Add(new Site(call, resolved.Value.Variant, resolved.Value.Owner));
            }
        }
        return sites;
    }

    // -------------------------------------------------------------------------
    // Variant index + resolution
    // -------------------------------------------------------------------------

    internal readonly record struct VariantRef(UnionVariant Variant, string Owner);

    internal sealed class VariantIndex
    {
        public Dictionary<string, VariantRef> ByQualified { get; } = new(System.StringComparer.Ordinal);
        public Dictionary<string, List<VariantRef>> ByName { get; } = new(System.StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether a call target is a VARIANT CONSTRUCTION rather than a real call,
    /// answered by the same <see cref="Resolve(AstNode, VariantIndex, HashSet{string}, Func{AstNode, bool?})"/>
    /// this analyzer uses — qualified <c>Union.Variant(…)</c> resolves by owner;
    /// a bare <c>Name(…)</c> only when a single visible variant carries the name
    /// AND no function or type shares it, because such a name binds the
    /// function. Codegen asks this instead of re-deriving the question from a
    /// bare-name registry: a callee whose name merely COLLIDES with a variant is
    /// a real call, and treating it as a construction dropped the capability
    /// arguments a <c>contextual</c> callee requires (CS7036, #655).
    /// </summary>
    public sealed class VariantCallResolver
    {
        private readonly VariantIndex _index;
        private readonly HashSet<string> _shadowing;

        internal VariantCallResolver(VariantIndex index, HashSet<string> shadowing)
        {
            _index = index;
            _shadowing = shadowing;
        }

        public bool IsVariantConstruction(AstNode? target) =>
            target is not null && Resolve(target, _index, _shadowing) is not null;
    }

    /// <summary>The call resolver for one module's emission scope —
    /// <paramref name="scope"/> is the module itself followed by the modules it
    /// imports, the same list the variant-domain index is built from.</summary>
    public static VariantCallResolver BuildCallResolver(IReadOnlyList<ModuleDecl> scope) =>
        new(BuildVariantIndex(scope), BuildShadowingNames(scope));

    private static VariantIndex BuildVariantIndex(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules)
    {
        var scope = new List<ModuleDecl>(1 + (importedModules?.Count ?? 0)) { module };
        if (importedModules is not null)
            scope.AddRange(importedModules);
        return BuildVariantIndex(scope);
    }

    private static VariantIndex BuildVariantIndex(IReadOnlyList<ModuleDecl> scope)
    {
        var index = new VariantIndex();
        void Add(string owner, UnionVariant v)
        {
            var key = $"{owner}.{v.Name}";
            if (!index.ByQualified.ContainsKey(key)) // first owner wins
                index.ByQualified[key] = new VariantRef(v, owner);
            if (!index.ByName.TryGetValue(v.Name, out var list))
                index.ByName[v.Name] = list = new List<VariantRef>();
            list.Add(new VariantRef(v, owner));
        }
        // Index the module first, then imports — ADR-0013 covers every visible
        // variant. A same-named union in an import does not shadow the local one
        // (first owner wins on a qualified-name collision; both contribute to the
        // bare-name ambiguity guard). Domains come from the variant-domain
        // owner (#613), so an error's EFFECTIVE variants (with the extern
        // faults) are validated like declared ones.
        foreach (var domain in VariantDomains.BuildIndex(scope).Domains)
            foreach (var v in domain.EffectiveVariants)
                Add(domain.Name, v);
        return index;
    }

    /// <summary>Whether the typing pass resolves a call target to a variant;
    /// null where it records no symbol for it.</summary>
    internal static bool? NamesAVariant(AstNode target, ModuleAnalysis analysis) =>
        analysis.Typed.SymbolOf(target) is { } symbol ? symbol is Binding.Symbol.Variant : null;

    private static VariantRef? Resolve(
        AstNode target, VariantIndex index, HashSet<string> shadowing, Func<AstNode, bool?>? named = null)
    {
        if (named?.Invoke(target) == false)
            return null;
        switch (target)
        {
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2:
                var key = $"{q.Parts[^2]}.{q.Parts[^1]}";
                return index.ByQualified.TryGetValue(key, out var qref) ? qref : null;

            case IdentifierExpr id when index.ByName.TryGetValue(id.Name, out var list):
                // A bare variant name resolves only when unambiguous: a single
                // declared variant carries the name AND no function or type
                // shares it (which would make the call a real invocation). An
                // ambiguous name is left to the type checker rather than guessed.
                return list.Count == 1 && !shadowing.Contains(id.Name) ? list[0] : (VariantRef?)null;

            default:
                return null;
        }
    }

    /// <summary>Names a bare <c>Name(args)</c> could bind to instead of a
    /// variant: every function and every declared type across the module and its
    /// imports.</summary>
    private static HashSet<string> BuildShadowingNames(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules) =>
        BuildShadowingNames(
            new[] { module }.Concat(importedModules ?? System.Array.Empty<ModuleDecl>()).ToList());

    private static HashSet<string> BuildShadowingNames(IReadOnlyList<ModuleDecl> scope)
    {
        var names = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var m in scope)
            foreach (var decl in m.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl f: names.Add(f.Name); break;
                    case ShapeDecl s: names.Add(s.Name); break;
                    case EntityDecl e: names.Add(e.Name); break;
                    case UnionDecl u: names.Add(u.Name); break;
                    case EnumDecl en: names.Add(en.Name); break;
                    case ErrorDecl er: names.Add(er.Name); break;
                    case TypeAliasDecl a: names.Add(a.Name); break;
                    case TraitDecl t: names.Add(t.Name); break;
                }
            }
        return names;
    }

    // -------------------------------------------------------------------------
    // Module-wide expression traversal
    // -------------------------------------------------------------------------

    /// <summary>Every expression / statement root reachable from a module's
    /// declarations. Descendants are enumerated from these via
    /// <see cref="AstWalk.Children"/>.</summary>
    internal static IEnumerable<AstNode> RootNodes(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var n in FunctionRoots(fn)) yield return n;
                    break;
                case ShapeDecl s:
                    foreach (var n in StructureRoots(s.Fields, s.Checks, s.Transitions, s.Examples)) yield return n;
                    break;
                case EntityDecl e:
                    foreach (var n in StructureRoots(e.Fields, e.Checks, e.Transitions, e.Examples)) yield return n;
                    break;
                case UnionDecl u:
                    foreach (var n in StructureRoots([], [], u.Transitions, [])) yield return n;
                    break;
                case ProjectionDecl p:
                    yield return p.InitBlock;
                    foreach (var h in p.Handlers) yield return h.Body;
                    foreach (var n in p.VerifyBlocks.SelectMany(AssertionRoots)) yield return n;
                    break;
                case ExampleBlock ex:
                    foreach (var a in ex.Assignments) yield return a;
                    break;
                case TypeAliasDecl alias:
                    foreach (var c in alias.Checks) { yield return c.Condition; yield return c.RejectsExpr; }
                    foreach (var n in alias.VerifyBlocks.SelectMany(AssertionRoots)) yield return n;
                    break;
            }
        }
    }

    private static IEnumerable<AstNode> FunctionRoots(FunctionDecl fn)
    {
        foreach (var c in fn.Checks) { yield return c.Condition; yield return c.RejectsExpr; }
        if (fn.Body is not null) yield return fn.Body;
        foreach (var n in fn.VerifyBlocks.SelectMany(AssertionRoots)) yield return n;
        foreach (var n in fn.ForallBlocks.SelectMany(b => b.Assertions).SelectMany(AssertionNodes)) yield return n;
    }

    private static IEnumerable<AstNode> StructureRoots(
        IReadOnlyList<FieldDecl> fields, IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions, IReadOnlyList<ExampleBlock> examples)
    {
        foreach (var f in fields)
            if (f.Default is not null) yield return f.Default;
        foreach (var c in checks) { yield return c.Condition; yield return c.RejectsExpr; }
        if (transitions is not null)
        {
            foreach (var entry in transitions.Entries)
                foreach (var arrow in entry.Arrows)
                {
                    if (!arrow.Inherited && arrow.TargetVariant is { } target) yield return target;
                    if (arrow.Guard is { } guard) yield return guard;
                    foreach (var chk in arrow.Checks) { yield return chk.Condition; yield return chk.RejectsExpr; }
                    foreach (var upd in arrow.WithUpdates) yield return upd;
                }
            foreach (var entry in transitions.Entries)
                if (entry.OtherwiseRejects is { } otherwise) yield return otherwise;
            foreach (var n in transitions.VerifyBlocks.SelectMany(AssertionRoots)) yield return n;
        }
        foreach (var ex in examples)
            foreach (var a in ex.Assignments) yield return a;
    }

    private static IEnumerable<AstNode> AssertionRoots(VerifyBlock block) =>
        block.Assertions.SelectMany(AssertionNodes);

    private static IEnumerable<AstNode> AssertionNodes(VerifyAssertion a)
    {
        foreach (var input in a.Inputs) yield return input;
        var e = a.Expected;
        if (e.EqualityValue is not null) yield return e.EqualityValue;
        if (e.RejectsValue is not null) yield return e.RejectsValue;
        if (e.EmitsValues is not null) foreach (var v in e.EmitsValues) yield return v;
        if (e.PatternItems is not null)
            foreach (var item in e.PatternItems)
            {
                if (item.Field is not null) yield return item.Field;
                if (item.Predicate is not null) yield return item.Predicate;
            }
    }

    /// <summary>
    /// The EXPECTATION heads a module writes: a <c>rejects</c> value, and each
    /// <c>emits</c> event. An expectation states which fields must match; it
    /// builds no value, so it owes no field the row does not name (§6.1.3,
    /// §7.5). Its DESCENDANTS are ordinary constructions and stay total, so the
    /// set holds the head node alone.
    /// <para>
    /// A <c>rejects</c> head is withheld from this analyzer altogether:
    /// <see cref="RejectionRowAnalyzer"/> answers it against the channel's
    /// EFFECTIVE variants, which the raw index here cannot see, and resolves a
    /// bare member in that channel rather than by unambiguous name.
    /// </para>
    /// </summary>
    private static (HashSet<AstNode> Expectations, HashSet<AstNode> Rejections)
        ExpectationHeads(ModuleDecl module)
    {
        var expectations = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        var rejections = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var assertion in Assertions(module))
        {
            var expected = assertion.Expected;
            if (expected.RejectsValue is { } rejects)
            {
                expectations.Add(rejects);
                rejections.Add(rejects);
            }
            if (expected.EmitsValues is not null)
                foreach (var emitted in expected.EmitsValues)
                    expectations.Add(emitted);
        }
        return (expectations, rejections);
    }

    /// <summary>Every verify assertion a module carries, in
    /// the same declaration order <see cref="RootNodes"/> walks.</summary>
    private static IEnumerable<VerifyAssertion> Assertions(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var a in AssertionsOf(fn)) yield return a;
                    break;
                case ShapeDecl { Transitions: { } shapeTransitions }:
                    foreach (var a in shapeTransitions.VerifyBlocks.SelectMany(b => b.Assertions))
                        yield return a;
                    break;
                case EntityDecl { Transitions: { } entityTransitions }:
                    foreach (var a in entityTransitions.VerifyBlocks.SelectMany(b => b.Assertions))
                        yield return a;
                    break;
                case UnionDecl { Transitions: { } unionTransitions }:
                    foreach (var a in unionTransitions.VerifyBlocks.SelectMany(b => b.Assertions))
                        yield return a;
                    break;
                case ProjectionDecl projection:
                    foreach (var a in projection.VerifyBlocks.SelectMany(b => b.Assertions))
                        yield return a;
                    break;
            }
        }
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var d in Descendants(child))
                yield return d;
    }
}
