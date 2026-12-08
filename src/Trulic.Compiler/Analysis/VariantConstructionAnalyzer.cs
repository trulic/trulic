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
/// (TRULIC2067). Where a record literal is shown to build the same case
/// (<see cref="Repairs"/>), the diagnostic's help writes it.
/// </summary>
public static class VariantConstructionAnalyzer
{

    /// <summary>The rules over <paramref name="module"/> alone or with the
    /// modules it imports, typed by an analysis of those modules.</summary>
    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules = null)
    {
        var system = TransitionDecoration.Expand([module, .. importedModules ?? []]);
        return Analyze(system[0], ModuleAnalysis.Build(system[0], system), system);
    }

    /// <param name="analysis">The analysis whose typed table resolves each
    /// construction's case (<see cref="PayloadCases"/>). It may type a
    /// rewrite of <paramref name="module"/>: the table is read by place.</param>
    /// <param name="system">The modules of the program, with decorating
    /// blocks expanded, over which the help plans its repairs
    /// (<see cref="Helps"/>).</param>
    internal static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis, IReadOnlyList<ModuleDecl> system)
    {
        var (expectationHeads, rejectionHeads) = ExpectationHeads(module);
        var cases = PayloadCases.For(analysis);
        // A pattern over a type case is the typing pass's: a positional one
        // is refused there, and a record one reads the type's fields.
        var patterns = PatternNodes(module);
        IReadOnlyDictionary<AstNode, string>? helps = null;
        foreach (var (call, site) in PositionalSites(module, cases, rejectionHeads))
        {
            helps ??= Helps(module, system);
            yield return new Diagnostic(
                DiagnosticCodes.PositionalVariantConstruction,
                PositionalConstructionMessage(site.Owner, site.Variant),
                DiagnosticSeverity.Error,
                call.Location)
            {
                Help = helps.TryGetValue(call, out var help) ? help : null,
            };
        }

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
                    || cases.Of(call) is not { } target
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
                    if (call.Arguments.Count != 1 && !patterns.Contains(call))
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
                if (node is not ConstructExpr ctor || rejectionHeads.Contains(ctor))
                    continue;
                // A type case holds a value of its type and declares no field
                // of its own (§3.5.3). A pattern reads the type's fields; a
                // construction builds the value first.
                if (cases.TypeCaseOf(ctor) is { } typeCase)
                {
                    if (!patterns.Contains(ctor))
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            $"`{typeCase.Owner}.{typeCase.Variant.Name}` is a type case, which holds one value of type `{typeCase.Variant.Name}` "
                            + "and declares no field of its own; build that value and write it alone, "
                            + $"or as `{typeCase.Owner}.{typeCase.Variant.Name}(value)`",
                            DiagnosticSeverity.Error,
                            ctor.Location);
                    continue;
                }
                if (cases.Of(ctor) is not { } vr)
                    continue;
                var declared = new HashSet<string>(vr.Variant.Fields.Select(f => f.Name), System.StringComparer.Ordinal);
                var assigned = new HashSet<string>(System.StringComparer.Ordinal);
                var isExpectation = expectationHeads.Contains(ctor);
                // A payload that builds sets each field whole: a path there is
                // the path rule's one error, and its head counts as written
                // (FieldNameAnalyzer.PathInBuild).
                var builds = !isExpectation && !patterns.Contains(ctor);
                foreach (var a in ctor.Assignments)
                {
                    var name = a.Path.Count == 1 || builds && a.Path.Count > 1 ? a.Path[0] : null;
                    // AN EXPECTATION MAY NOT ADMIT WHAT NO ANALYZER READS. The
                    // totality exemption below lets a partial payload through,
                    // and a multi-segment path would then travel to the
                    // emitter, which pairs a payload item with ONE declared
                    // field and silently drops the rest — so a row could
                    // report a verdict over a condition nothing compared. It
                    // is refused here, with the wording the `rejects` side
                    // uses. A field written twice, in any construction, is
                    // FieldNameAnalyzer's (#1353).
                    if (isExpectation && name is null)
                    {
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            PayloadPathMessage(vr.Owner, vr.Variant, a.Path),
                            DiagnosticSeverity.Error,
                            a.Location);
                        continue;
                    }
                    if (name is not null && !assigned.Add(name))
                        continue;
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
                            builds
                                ? $"Variant '{vr.Owner}.{vr.Variant.Name}' construction is missing field '{f.Name}'."
                                : $"Pattern '{vr.Owner}.{vr.Variant.Name}' does not name field '{f.Name}'. Write `{f.Name}: _` to ignore it.",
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
    /// <para>
    /// The message names the case and its fields in prose. Which record
    /// literal names the case depends on the module's imports, a type of the
    /// same name and the type arguments, so the help writes one only where
    /// <see cref="Repairs"/> shows it holds.
    /// </para>
    /// </summary>
    internal static string PositionalConstructionMessage(string owner, UnionVariant variant) =>
        $"Variant '{owner}.{variant.Name}' has {variant.Fields.Count} payload fields; write it "
        + $"by name, with its fields {string.Join(", ", variant.Fields.Select(f => f.Name))}, not positionally. "
        + "A positional payload can silently swap two same-typed fields (ADR-0013).";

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
    /// The rule an EXPECTATION payload owes on top of the field-name rule
    /// above. It exists because an expectation is admitted partially: a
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

    /// <summary>Every verify assertion one function
    /// carries, in declaration order. Shared with
    /// <see cref="RejectionRowAnalyzer"/> so the set this analyzer WITHHOLDS a
    /// rejection head from and the set that rule answers for cannot drift.</summary>
    internal static IEnumerable<VerifyAssertion> AssertionsOf(FunctionDecl fn)
    {
        foreach (var a in fn.VerifyBlocks.SelectMany(b => b.Assertions)) yield return a;
        foreach (var a in fn.ForallBlocks.SelectMany(b => b.Assertions)) yield return a;
    }

    /// <summary>
    /// The case one payload construction names, as the binder resolved it: the
    /// union or error that declares it, by its declaring module, the member,
    /// and the case's type, whose fields are the payload read where the union
    /// is declared (null for an enum's member). <see cref="Owner"/> is the
    /// union's name, for a message.
    /// </summary>
    internal sealed record PayloadCase(VariantDomain Union, UnionVariant Variant, BoundType? Case)
    {
        public string Owner => Union.Name;
    }

    /// <summary>
    /// Which case a payload construction names, read from the typed table
    /// (#1374). A construction's case is the one its head's typed owner
    /// declares (<see cref="Binding.TypedModule.TypeOf"/> of the head: the
    /// slot's union for a bare case, the owner a qualifier and type resolve to
    /// together for a qualified one, the case
    /// <see cref="RejectionHeads.JudgeUnclosed"/> resolves for a check's head no
    /// clause closes), and a positional call's is the variant its target
    /// resolves to (<see cref="Binding.Symbol.Variant"/>). A name two unions
    /// declare and nothing resolves has no case, and its own rule refuses it
    /// (TRULIC2133).
    /// <para>
    /// Its readers: this analyzer's named and positional rules,
    /// <see cref="FieldNameAnalyzer"/>'s path rule, <see cref="Repairs"/>, and
    /// the emitter's construction
    /// (<c>ExpressionEmitter.TypedVariantFactory</c>); the emitter's call target
    /// of a hidden owner reads the same symbol
    /// (<c>ExpressionEmitter.HiddenOwnerVariantTarget</c>), and so does the
    /// undefined-reference rule for a bare call target
    /// (<c>UndefinedReferenceAnalyzer.CheckCallTarget</c>).
    /// <c>Binding.Typer.PayloadCase</c> derives the case while it builds the
    /// table, which no reader of the table can do.
    /// </para>
    /// <para>
    /// Readers that still resolve a payload's case by its spelling, each with
    /// the reason it stays:
    /// <list type="bullet">
    ///   <item><see cref="VariantCallResolver"/>: the emitter's yes-or-no
    ///   fallback where the table records no symbol; it names no case.</item>
    ///   <item><c>ExpressionEmitter.ResolveVariantFactory</c> for calls and
    ///   patterns: a call's target is spelled from the binder where the owner
    ///   is hidden, and qualified, bare and positional patterns beside a
    ///   visible namesake build; no trigger was found.</item>
    ///   <item><c>NumericNarrowingAnalyzer.VariantPayloadSlots</c>: the
    ///   owner-name index poisons a name two declarations share, so it
    ///   declines; the typing pass judges the value at the binder's slot.</item>
    ///   <item><c>TypeChecker.ForeignVariantValues</c>: the slot rule reads the
    ///   owner by its last name (finding F6, a change of its own).</item>
    ///   <item><c>ManifestEmitter.ResolveVariantFieldType</c>: an <c>emits</c>
    ///   expectation's payload, read by the visible owner name; no trigger was
    ///   found.</item>
    ///   <item><c>ExpressionEmitter.EmitConstruct</c>'s bare-name registry of
    ///   every module's shapes: it decides shape against case only where the
    ///   table resolves neither a shape nor a case, as in a tree the typing
    ///   pass did not type (R-S1). Where the table names the case, a shape of
    ///   that name in a module this one does not see no longer takes it.</item>
    /// </list>
    /// </para>
    /// </summary>
    internal sealed class PayloadCases
    {
        private readonly ModuleAnalysis _analysis;

        private PayloadCases(ModuleAnalysis analysis) => _analysis = analysis;

        /// <summary>The cases of a module's constructions: the original tree
        /// or its rewrite, which <paramref name="analysis"/> types and is read
        /// by place.</summary>
        public static PayloadCases For(ModuleAnalysis analysis) => new(analysis);

        public PayloadCase? Of(ConstructExpr construct) =>
            Named(construct) is { } found && UnionCases.TypeOf(found.Variant) is null ? found : null;

        /// <summary>The type case a record literal names, which
        /// <see cref="Of(ConstructExpr)"/> leaves out: a type case declares no
        /// field of its own (§3.5.3), so its rules are not a payload's.</summary>
        public PayloadCase? TypeCaseOf(ConstructExpr construct) =>
            Named(construct) is { } found && UnionCases.TypeOf(found.Variant) is not null ? found : null;

        private PayloadCase? Named(ConstructExpr construct) =>
            _analysis.Typed.TypeOf(construct.Type) is { } owner
                ? CaseOf(owner, RejectionForms.LastSegment(construct.Type.Name))
                : null;

        public PayloadCase? Of(CallExpr call) =>
            _analysis.Typed.SymbolOf(call.Target) is Binding.Symbol.Variant variant
                ? CaseOf(variant.Owner, variant.Name)
                : null;

        /// <summary>The case <paramref name="name"/> of the declared union,
        /// error or enum <paramref name="owner"/> names, through its aliases;
        /// null for a built-in owner or a name it does not declare.</summary>
        private PayloadCase? CaseOf(BoundType owner, string name)
        {
            var scope = _analysis.VariantInjectionScope();
            if (_analysis.ResolveBaseType(owner)?.Base is not { } resolved
                || _analysis.DeclarationOf(resolved) is null
                || _analysis.VariantDomainOf(resolved, scope) is not { } domain
                || domain.Variant(name) is not { } variant)
                return null;
            return new PayloadCase(domain, variant,
                _analysis.CaseTypeOf(resolved, variant.Name, scope) is { Identity: BoundTypeIdentity.Case } @case ? @case : null);
        }
    }

    /// <summary>The positional constructions and destructures of a variant
    /// with two or more payload fields, other than a <c>rejects</c> head
    /// (<see cref="RejectionRowAnalyzer"/>'s), with the case each names.</summary>
    private static IEnumerable<(CallExpr Call, PayloadCase Case)> PositionalSites(
        ModuleDecl module, PayloadCases cases, HashSet<AstNode> rejectionHeads)
    {
        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
                if (node is CallExpr call
                    && !rejectionHeads.Contains(call)
                    && cases.Of(call) is { Variant.Fields.Count: >= 2 } site)
                    yield return (call, site);
    }

    /// <summary>The help of each positional call in
    /// <paramref name="module"/>, a construction, a destructure or a
    /// <c>rejects</c> head: the record literal of <see cref="Repairs"/>,
    /// typed with the decorating blocks expanded in <paramref name="system"/>,
    /// so each copy of a written call is typed in its own scope. The copies a
    /// decorating clause lends to several arrows share one help; a call
    /// borrowed from another module has none here.</summary>
    internal static IReadOnlyDictionary<AstNode, string> Helps(ModuleDecl module, IReadOnlyList<ModuleDecl> system)
    {
        var owner = system.FirstOrDefault(m => ReferenceEquals(m, module))
            ?? system.FirstOrDefault(m => string.Equals(m.Name, module.Name, StringComparison.Ordinal))
            ?? module;
        var analysis = ModuleAnalysis.Build(owner, system.Any(m => ReferenceEquals(m, owner)) ? system : [owner, .. system]);
        var helps = new Dictionary<AstNode, string>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var repair in Repairs(owner, analysis, [.. PositionalSites(owner, PayloadCases.For(analysis), [])]))
            helps[repair.Key] = $"write `{repair.Value}`";
        return helps;
    }

    /// <summary>
    /// The record literal that replaces each positional call of
    /// <paramref name="sites"/> that has one, with the call's arguments as its
    /// fields. Its head is the call's own spelling, or, for a bare call, the
    /// case under its owner's name. A literal is taken only where the binder,
    /// typing the module with it in the call's place, resolves the same case,
    /// of the same instance, with no typing error in the literal that the call
    /// did not have (<see cref="Holds"/>). A bare literal beside a type of the
    /// case's name is that type, and an unslotted literal infers a generic
    /// owner from its fields, where a call may not. A call whose arguments do
    /// not pair one to one with the fields, or that stands outside the
    /// positions <see cref="ReplaceIn"/> reaches, has none; TRULIC2067's
    /// message still names the fields.
    /// <para>
    /// The sites are typed together, each under its first head, until one
    /// typing holds for every site it holds; there, each literal types as its
    /// call does, so it holds as it would alone. The sites that do not hold
    /// are typed together again under their next head, and a site that holds
    /// under no head together is tried alone, under each head.
    /// </para>
    /// <para>
    /// A repair is made per written place. A clause a decorating block lends
    /// to several arrows is one place with a call on each, which may name a
    /// different case; the place is repaired only where every call there
    /// holds with the same literal.
    /// </para>
    /// </summary>
    internal static IReadOnlyDictionary<CallExpr, string> Repairs(
        ModuleDecl module, ModuleAnalysis analysis, IReadOnlyList<(CallExpr Call, PayloadCase Case)> sites)
    {
        var lent = LentNodes(module);
        sites = [.. sites.Where(site => !lent.Contains(site.Call))];
        var repairs = new Dictionary<CallExpr, ConstructExpr>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        var others = analysis.BuiltOver
            .Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal)).ToList();
        var unresolved = sites.Where(site => Heads(site.Call, site.Case).Length > 0).ToList();
        var alone = new List<(CallExpr Call, PayloadCase Case)>();
        for (var head = 0; head < 2 && unresolved.Count > 0; head++)
        {
            var pending = unresolved.Where(site => Heads(site.Call, site.Case).Length > head).ToList();
            var failed = new List<(CallExpr Call, PayloadCase Case)>();
            while (pending.Count > 0)
            {
                var together = module;
                var placed = new List<((CallExpr Call, PayloadCase Case) Site, ConstructExpr Brace)>();
                foreach (var site in pending)
                {
                    var brace = Literal(Heads(site.Call, site.Case)[head], site.Call, site.Case.Variant);
                    if (ReplaceIn(together, site.Call, brace) is { } next)
                    {
                        together = next;
                        placed.Add((site, brace));
                    }
                }
                if (placed.Count == 0)
                    break;
                var retyped = ModuleAnalysis.Build(together, [together, .. others]);
                var named = placed.Where(p => NamesTheCase(analysis, retyped, p.Site.Call, p.Site.Case, p.Brace)).ToList();
                var held = named.Where(p => AddsNoError(analysis, retyped, p.Site.Call, p.Site.Case)).ToList();
                if (held.Count == placed.Count)
                {
                    foreach (var (site, brace) in placed)
                        repairs[site.Call] = brace;
                    break;
                }
                // A literal that names its case but holds an error may hold
                // it only from a neighbour's literal that names another (a
                // nested call's), so it stays at this head while such a
                // neighbour leaves; only a literal of another case moves on.
                var moving = named.Count < placed.Count
                    ? placed.Where(p => !named.Contains(p)).ToList()
                    : placed.Where(p => !held.Contains(p)).ToList();
                // A nested literal can name another case only because the
                // literal around it names another, which takes its slot: an
                // innermost one stays at this head while those around it
                // move on.
                bool Around(((CallExpr Call, PayloadCase Case) Site, ConstructExpr Brace) p) =>
                    moving.Any(other => Encloses(p.Site.Call, other.Site.Call));
                var staying = moving.Where(p => !Around(p)
                    && moving.Any(other => Encloses(other.Site.Call, p.Site.Call))).ToList();
                failed.AddRange(moving.Where(p => !staying.Contains(p)).Select(p => p.Site));
                pending = [.. placed.Where(p => !moving.Contains(p) || staying.Contains(p)).Select(p => p.Site)];
            }
            alone.AddRange(failed);
            unresolved = failed;
        }
        foreach (var (call, found) in alone.Where(site => !repairs.ContainsKey(site.Call)).Distinct())
            foreach (var head in Heads(call, found))
            {
                var brace = Literal(head, call, found.Variant);
                if (ReplaceIn(module, call, brace) is not { } rewritten)
                    break;
                if (Holds(analysis, ModuleAnalysis.Build(rewritten, [rewritten, .. others]), call, found, brace))
                {
                    repairs[call] = brace;
                    break;
                }
            }
        // The literal is written as source, which must read back as the same
        // literal: a lambda, for one, is no field value of a record literal.
        var patterns = PatternNodes(module);
        var binders = WholeCaseBinders(module);
        var written = new Dictionary<CallExpr, string>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        foreach (var (call, _) in sites)
        {
            if (!repairs.TryGetValue(call, out var brace))
                continue;
            var text = Written(brace, call, patterns, binders);
            var expected = $"{brace.Type.Name}|{(binders.TryGetValue(call, out var binder) ? binder.Name.Name : "")}|"
                + string.Join(",", brace.Assignments.Select(field => field.Path[0]));
            var pattern = patterns.Contains(call);
            if (Shape(text, pattern) == expected)
                written[call] = text;
        }
        // A place holds every call written there, and a decorating clause's
        // copies there can name cases of other fields or arities.
        var calls = RootNodes(module).SelectMany(Descendants).OfType<CallExpr>()
            .Where(call => call.Target is IdentifierExpr or QualifiedIdentifierExpr && !lent.Contains(call))
            .Distinct(RejectionSites.ReferenceComparer<CallExpr>.Instance)
            .GroupBy(call => call.Location)
            .ToDictionary(place => place.Key, place => place.Count());
        foreach (var place in sites.GroupBy(site => site.Call.Location))
            if (place.Any(site => !written.ContainsKey(site.Call))
                || place.Select(site => site.Call).Distinct(RejectionSites.ReferenceComparer<CallExpr>.Instance).Count()
                   < (calls.TryGetValue(place.Key, out var count) ? count : 0)
                || place.Select(site => written[site.Call]).Distinct(StringComparer.Ordinal).Count() > 1)
                foreach (var site in place)
                    written.Remove(site.Call);
        return written;
    }

    /// <summary>The tags of the parameters a decorating block's transition
    /// borrows from its union's (<see cref="TransitionDecoration.Expand"/>).
    /// They are copies of what the union's module writes, at that module's
    /// places, so no repair stands on them here; the block's own parameters
    /// follow them.</summary>
    private static HashSet<AstNode> LentNodes(ModuleDecl module)
    {
        var lent = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var block in module.Declarations.Select(TransitionOwnership.BlockOf))
            foreach (var entry in block?.Entries.Where(entry => entry.LentFrom is not null) ?? [])
            {
                var copies = entry.Params.Take(entry.LentParameters).SelectMany(param => param.Tags).SelectMany(tag => tag.Args);
                foreach (var copy in copies)
                    foreach (var node in Descendants(copy))
                        lent.Add(node);
            }
        return lent;
    }

    /// <summary>The record literal <paramref name="text"/> parses to, as a
    /// pattern or an expression: its head, whole-case binder and field names;
    /// null where it parses to no record literal.</summary>
    private static string? Shape(string text, bool pattern)
    {
        try
        {
            var parsed = pattern ? Syntax.TrulicParser.ParsePattern(text) : Syntax.TrulicParser.ParseExpression(text);
            var binder = parsed is BindingPattern binding ? binding.Name.Name : "";
            return (parsed is BindingPattern whole ? whole.Case : parsed) is ConstructExpr literal
                ? $"{literal.Type.Name}|{binder}|{string.Join(",", literal.Assignments.Select(field => string.Join(".", field.Path)))}"
                : null;
        }
        catch (Syntax.ParseException)
        {
            return null;
        }
    }

    /// <summary>The heads a record literal for <paramref name="call"/> may
    /// take, in order; none where its arguments do not pair one to one with
    /// the case's fields.</summary>
    private static string[] Heads(CallExpr call, PayloadCase found) =>
        call.Arguments.Count != found.Variant.Fields.Count ? []
        : call.Target switch
        {
            IdentifierExpr bare => [bare.Name, $"{found.Owner}.{bare.Name}"],
            QualifiedIdentifierExpr qualified => [string.Join(".", qualified.Parts)],
            _ => [],
        };

    /// <summary>The record literal under <paramref name="head"/> with the
    /// call's arguments as the case's fields, in the call's place.</summary>
    private static ConstructExpr Literal(string head, CallExpr call, UnionVariant variant) =>
        new(new TypeRef(head, [], call.Target.Location) { End = call.Target.End },
            [.. variant.Fields.Select((field, i) =>
                new FieldAssignment([field.Name], call.Arguments[i], call.Arguments[i].Location))],
            call.Location)
        { End = call.End };

    /// <summary>Whether <paramref name="brace"/>, typed in
    /// <paramref name="retyped"/>, names the case <paramref name="analysis"/>
    /// resolved for <paramref name="call"/>, of the same instance, with no
    /// typing error inside it that the call did not have. A generic owner's
    /// literal infers the type arguments from its fields, not as the call
    /// does, so every typing error inside it is its own.</summary>
    private static bool Holds(ModuleAnalysis analysis, ModuleAnalysis retyped, CallExpr call, PayloadCase found, ConstructExpr brace) =>
        NamesTheCase(analysis, retyped, call, found, brace) && AddsNoError(analysis, retyped, call, found);

    /// <summary>The first half of <see cref="Holds"/>: the literal names the
    /// call's case, of the same instance.</summary>
    private static bool NamesTheCase(ModuleAnalysis analysis, ModuleAnalysis retyped, CallExpr call, PayloadCase found, ConstructExpr brace) =>
        PayloadCases.For(retyped).Of(brace) is { } named
        && string.Equals(named.Union.DeclaringModule, found.Union.DeclaringModule, StringComparison.Ordinal)
        && string.Equals(named.Owner, found.Owner, StringComparison.Ordinal)
        && string.Equals(named.Variant.Name, found.Variant.Name, StringComparison.Ordinal)
        && SameInstance(found, analysis.Typed.TypeOf(call), retyped.Typed.TypeOf(brace));

    /// <summary>The second half of <see cref="Holds"/>: no typing error inside
    /// the literal that the call did not have.</summary>
    private static bool AddsNoError(ModuleAnalysis analysis, ModuleAnalysis retyped, CallExpr call, PayloadCase found)
    {
        var before = found.Union.TypeParameters.Count > 0 ? new List<(string, string)>()
            : analysis.Typed.Diagnostics.Where(d => Within(d.Location, call)).Select(d => (d.Code, d.Message)).ToList();
        return retyped.Typed.Diagnostics.Where(d => Within(d.Location, call))
            .GroupBy(d => (d.Code, d.Message)).All(after => after.Count() <= before.Count(key => key == after.Key));
    }

    /// <summary>The module with <paramref name="call"/> replaced: in code, as
    /// <see cref="Mutation.MutationRewriter"/> replaces a mutation site, or in
    /// the other positions <see cref="RootNodes"/> reads: a verify row, a
    /// <c>forall</c>'s <c>where</c>, a transition's source pattern or fact
    /// head, an example, a field's default and a tag's argument. Null where
    /// it is in none.</summary>
    private static ModuleDecl? ReplaceIn(ModuleDecl module, CallExpr call, ConstructExpr brace)
    {
        if (Mutation.MutationRewriter.ReplaceInModule(module, call, brace) is { } inCode)
            return inCode;
        AstNode? Swap(AstNode? node)
        {
            if (node is null)
                return null;
            var replaced = Mutation.MutationRewriter.Replace(node, call, brace);
            return ReferenceEquals(node, replaced) ? null : replaced;
        }
        FieldAssignment? Value(FieldAssignment field) =>
            Swap(field.Value) is { } value ? field with { Value = value } : null;
        TagApplication? Tag(TagApplication tag) => InOne(tag.Args, Value) is { } args ? tag with { Args = args } : null;
        ParamDecl? Param(ParamDecl param) => InOne(param.Tags, Tag) is { } tags ? param with { Tags = tags } : null;
        VerifyPatternItem? Item(VerifyPatternItem item) =>
            item.Field is { } field && Value(field) is { } valued ? item with { Field = valued }
            : Swap(item.Predicate) is { } predicate ? item with { Predicate = predicate }
            : null;
        VerifyExpectation? Expected(VerifyExpectation expected) =>
            Swap(expected.EqualityValue) is { } value ? expected with { EqualityValue = value }
            : Swap(expected.RejectsValue) is { } rejects ? expected with { RejectsValue = rejects }
            : expected.EmitsValues is { } emits && InOne(emits, Swap) is { } emitted ? expected with { EmitsValues = emitted }
            : expected.PatternItems is { } items && InOne(items, Item) is { } matched ? expected with { PatternItems = matched }
            : expected.TaggedWith is { } tagged && InOne(tagged, Tag) is { } tags ? expected with { TaggedWith = tags }
            : null;
        VerifyAssertion? Row(VerifyAssertion row) =>
            InOne(row.Inputs, Swap) is { } inputs ? row with { Inputs = inputs }
            : Expected(row.Expected) is { } expected ? row with { Expected = expected }
            : null;
        VerifyBlock? Block(VerifyBlock block) => InOne(block.Assertions, Row) is { } rows ? block with { Assertions = rows } : null;
        ForallBlock? Forall(ForallBlock block) =>
            InOne(block.Assertions, Row) is { } rows ? block with { Assertions = rows }
            : Swap(block.Where) is { } where ? block with { Where = where }
            : null;
        ExampleBlock? Example(ExampleBlock example) =>
            InOne(example.Assignments, Value) is { } assignments ? example with { Assignments = assignments } : null;
        FieldDecl? Field(FieldDecl field) =>
            Swap(field.Default) is { } value ? field with { Default = value }
            : InOne(field.Tags, Tag) is { } tags ? field with { Tags = tags }
            : null;
        TransitionArrow? Arrow(TransitionArrow arrow) =>
            arrow.SourcePatterns is { } sources && InOne(sources, Swap) is { } swapped ? arrow with { SourcePatterns = swapped } : null;
        TransitionEntry? Entry(TransitionEntry entry) =>
            Swap(entry.HeadPattern) is { } head ? entry with { HeadPattern = head }
            : InOne(entry.Arrows, Arrow) is { } arrows ? entry with { Arrows = arrows }
            : InOne(entry.Params, Param) is { } parameters ? entry with { Params = parameters }
            : null;
        HandlesGroup? Group(HandlesGroup group) => InOne(group.Facts, Entry) is { } facts ? group with { Facts = facts } : null;
        TransitionsBlock? Transitions(TransitionsBlock? block) =>
            block is null ? null
            : InOne(block.VerifyBlocks, Block) is { } blocks ? block with { VerifyBlocks = blocks }
            : InOne(block.ForallBlocks, Forall) is { } foralls ? block with { ForallBlocks = foralls }
            : InOne(block.Entries, Entry) is { } entries ? block with { Entries = entries }
            : InOne(block.Handles, Group) is { } groups ? block with { Handles = groups }
            : null;
        var declarations = InOne<AstNode>(module.Declarations, declaration => declaration switch
        {
            FunctionDecl fn => InOne(fn.VerifyBlocks, Block) is { } blocks ? fn with { VerifyBlocks = blocks }
                : InOne(fn.ForallBlocks, Forall) is { } foralls ? fn with { ForallBlocks = foralls }
                : InOne(fn.Params, Param) is { } parameters ? fn with { Params = parameters }
                : InOne(fn.ReturnTags, Tag) is { } tags ? fn with { ReturnTags = tags }
                : null,
            TypeAliasDecl alias => InOne(alias.VerifyBlocks, Block) is { } blocks ? alias with { VerifyBlocks = blocks } : null,
            ShapeDecl shape => Transitions(shape.Transitions) is { } block ? shape with { Transitions = block }
                : InOne(shape.Examples, Example) is { } examples ? shape with { Examples = examples }
                : InOne(shape.Fields, Field) is { } fields ? shape with { Fields = fields }
                : null,
            EntityDecl entity => Transitions(entity.Transitions) is { } block ? entity with { Transitions = block }
                : InOne(entity.Examples, Example) is { } examples ? entity with { Examples = examples }
                : InOne(entity.Fields, Field) is { } fields ? entity with { Fields = fields }
                : null,
            UnionDecl union => Transitions(union.Transitions) is { } block ? union with { Transitions = block } : null,
            _ => null,
        });
        return declarations is null ? null : module with { Declarations = declarations };
    }

    /// <summary><paramref name="items"/> with the first item
    /// <paramref name="replace"/> changes replaced, or null where it changes none.</summary>
    private static IReadOnlyList<T>? InOne<T>(IReadOnlyList<T> items, Func<T, T?> replace) where T : class
    {
        for (var i = 0; i < items.Count; i++)
            if (replace(items[i]) is { } replaced)
                return [.. items.Select((item, j) => j == i ? replaced : item)];
        return null;
    }

    /// <summary>Whether two values of one case are of one instance: always
    /// for an owner with no type parameters, else where both are typed with
    /// the same type arguments.</summary>
    private static bool SameInstance(PayloadCase found, BoundType? call, BoundType? brace) =>
        found.Union.TypeParameters.Count == 0
        || call is not null && brace is not null
           && call.TypeArguments.Count == brace.TypeArguments.Count
           && call.TypeArguments.Zip(brace.TypeArguments, ModuleAnalysis.SameType).All(same => same);

    /// <summary>Whether <paramref name="outer"/>'s span holds
    /// <paramref name="inner"/>'s and is longer: the copies a decorating
    /// clause lends to several arrows share one span, and none encloses
    /// another.</summary>
    private static bool Encloses(AstNode outer, AstNode inner) =>
        Within(inner.Location, outer) && inner.End is { } end && outer.End is { } outerEnd
        && (end.Line, end.Column).CompareTo((outerEnd.Line, outerEnd.Column)) <= 0
        && (inner.Location != outer.Location || end != outerEnd);

    private static bool Within(SourceLocation at, AstNode node) =>
        node.End is { } end
        && (at.Line, at.Column).CompareTo((node.Location.Line, node.Location.Column)) >= 0
        && (at.Line, at.Column).CompareTo((end.Line, end.Column)) < 0;

    /// <summary>The record literal as the help shows it, printed from the
    /// node <see cref="Repairs"/> typed: a whole-case binder keeps its name,
    /// and a pattern prints as one.</summary>
    private static string Written(
        ConstructExpr brace, CallExpr call, HashSet<AstNode> patterns, Dictionary<AstNode, BindingPattern> binders) =>
        binders.TryGetValue(call, out var binder) ? Formatting.Formatter.FormatPattern(binder with { Case = brace })
        : patterns.Contains(call) ? Formatting.Formatter.FormatPattern(brace)
        : Formatting.Formatter.FormatExpression(brace);

    /// <summary>Each positional case a whole-case binder names
    /// (<c>Rect rect(w, h)</c>), with its binder.</summary>
    private static Dictionary<AstNode, BindingPattern> WholeCaseBinders(ModuleDecl module)
    {
        var binders = new Dictionary<AstNode, BindingPattern>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
                if (node is BindingPattern { Case: CallExpr call } binder)
                    binders[call] = binder;
        return binders;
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
    /// answered by <see cref="Resolve(AstNode, VariantIndex, HashSet{string})"/>
    /// — qualified <c>Union.Variant(…)</c> resolves by owner;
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

    /// <summary>The call resolver for <paramref name="owner"/>'s emission scope —
    /// <paramref name="scope"/> is the module itself and the modules it imports,
    /// the same list the variant-domain index is built from.</summary>
    public static VariantCallResolver BuildCallResolver(ModuleDecl? owner, IReadOnlyList<ModuleDecl> scope) =>
        new(BuildVariantIndex(scope, owner), BuildShadowingNames(scope));

    private static VariantIndex BuildVariantIndex(IReadOnlyList<ModuleDecl> scope, ModuleDecl? owner)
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
        foreach (var domain in VariantDomains.BuildIndex(scope, owner).Visible)
            foreach (var v in domain.EffectiveVariants)
                Add(domain.Name, v);
        return index;
    }

    /// <summary>Whether the typing pass resolves a call target to a variant;
    /// null where it records no symbol for it.</summary>
    internal static bool? NamesAVariant(AstNode target, ModuleAnalysis analysis) =>
        analysis.Typed.SymbolOf(target) is { } symbol ? symbol is Binding.Symbol.Variant : null;

    private static VariantRef? Resolve(
        AstNode target, VariantIndex index, HashSet<string> shadowing)
    {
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

    /// <summary>
    /// Every expression / statement root reachable from a module's
    /// declarations: the shared enumeration
    /// (<see cref="Binding.ExpressionRootEnumerator.Enumerate"/>), so a
    /// position that lowers code — a record seed, a fact's guard, checks,
    /// target and <c>with</c> (#744) — is checked here the day it is an
    /// expression root anywhere, rather than when this walk learns of it. A
    /// decorating block's clause stands on each arrow it decorates, so a node
    /// is taken once. Field defaults, which no enumeration roots, are added.
    /// Descendants are enumerated from these via <see cref="AstWalk.Children"/>.
    /// </summary>
    internal static IEnumerable<AstNode> RootNodes(ModuleDecl module)
    {
        var seen = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var root in Binding.ExpressionRootEnumerator.Enumerate(module))
            if (seen.Add(root.Node))
                yield return root.Node;
        foreach (var decl in module.Declarations)
        {
            var fields = decl switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => [],
            };
            foreach (var field in fields)
                if (field.Default is { } value && seen.Add(value))
                    yield return value;
            // A fact's head and an arrow's source are patterns (#744, #1241
            // D16), held to a `match` arm's payload rules.
            foreach (var pattern in TransitionPatterns.AllPatterns(decl))
                if (seen.Add(pattern))
                    yield return pattern;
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
            }
        }
    }

    /// <summary>Every node in a pattern position: below a pattern edge of a
    /// <c>match</c> or a <c>table</c> (<see cref="AstWalk.PatternChildren"/>),
    /// and in a fact's head or an arrow's source. A construction there
    /// destructures, so it builds nothing.</summary>
    private static HashSet<AstNode> PatternNodes(ModuleDecl module)
    {
        var patterns = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        void Mark(AstNode node)
        {
            if (patterns.Add(node))
                foreach (var child in AstWalk.Children(node))
                    Mark(child);
        }
        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
                foreach (var pattern in AstWalk.PatternChildren(node))
                    Mark(pattern);
        foreach (var declaration in module.Declarations)
            foreach (var pattern in TransitionPatterns.AllPatterns(declaration))
                Mark(pattern);
        return patterns;
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var d in Descendants(child))
                yield return d;
    }
}
