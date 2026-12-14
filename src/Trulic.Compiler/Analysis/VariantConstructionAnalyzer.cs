using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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
    private readonly record struct PositionalSite(BoundNode Node, CallExpr Call, PayloadCase Case, bool IsPattern);

    internal static IEnumerable<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        return AnalyzeBound(hir);
    }

    internal static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis, IReadOnlyList<ModuleDecl> system)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));
        _ = system;
        return Analyze(HirBinder.BindOver(module, analysis));
    }

    private static IEnumerable<Diagnostic> AnalyzeBound(BoundModule hir)
    {
        var (expectationHeads, rejectionHeads) = ExpectationHeads(hir);
        var cases = PayloadCases.For(hir.Analysis);
        Dictionary<AstNode, string>? helps = null;
        foreach (var site in PositionalSites(hir, cases, rejectionHeads))
        {
            helps ??= Helps(hir);
            yield return new Diagnostic(
                DiagnosticCodes.PositionalVariantConstruction,
                PositionalConstructionMessage(site.Case.Owner, site.Case.Variant),
                DiagnosticSeverity.Error,
                site.Node.Location)
            {
                Help = helps.TryGetValue(site.Call, out var help) ? help : null,
            };
        }

        // Argument count where the positional form IS sanctioned (0–1 payload
        // fields; arity ≥ 2 already reported above, and repeating the count
        // there would point at the same fix twice). Covers construction and the
        // mirror-image `match` / `table` destructure alike — codegen can neither
        // invent nor drop a payload field, so a mismatch that reaches it leaks a
        // raw Roslyn error over C# the author never wrote (#586).
        foreach (var node in WalkNodes(hir))
        {
            int argCount;
            bool isPattern;
            PayloadCase? target;
            switch (node)
            {
                case BoundCall call when !rejectionHeads.Contains(call):
                    target = cases.Of(call);
                    argCount = call.Arguments.Length;
                    isPattern = false;
                    break;
                case BoundVariantPattern { Head: not null } pattern:
                    target = cases.Of(pattern);
                    argCount = pattern.Payload.Length;
                    isPattern = true;
                    break;
                default:
                    continue;
            }
            if (target is null
                || target.Variant.Fields.Count >= 2
                || target.Variant.Fields.Count == argCount
                   && UnionCases.TypeOf(target.Variant) is null)
            {
                continue;
            }
            // A type case is written over the one value it holds:
            // `Payment.Card(card)` (#1241, D8).
            if (UnionCases.TypeOf(target.Variant) is not null)
            {
                if (argCount != 1 && !isPattern)
                    yield return new Diagnostic(
                        DiagnosticCodes.PositionalVariantArity,
                        $"Case '{target.Owner}.{target.Variant.Name}' holds one value of type '{target.Variant.Name}' but is applied to {argCount} argument(s); "
                        + $"write '{target.Owner}.{target.Variant.Name}(value)'.",
                        DiagnosticSeverity.Error,
                        node.Location);
                continue;
            }
            yield return new Diagnostic(
                DiagnosticCodes.PositionalVariantArity,
                PositionalArityMessage(target.Owner, target.Variant, argCount),
                DiagnosticSeverity.Error,
                node.Location);
        }

        // Named-record variant construction must name exactly the variant's
        // declared fields — an unknown/misspelled field would be dropped by
        // codegen, a missing one misaligned (ADR-0013).
        foreach (var node in WalkNodes(hir))
        {
            switch (node)
            {
                case BoundRecord record when !rejectionHeads.Contains(record):
                    foreach (var diagnostic in CheckNamedFields(
                        cases.TypeCaseOf(record), cases.Of(record), record.Location,
                        record.Fields.Select(f => (f.Path, f.Location)),
                        isPattern: false, isExpectation: expectationHeads.Contains(record)))
                        yield return diagnostic;
                    break;
                case BoundRecordPattern pattern:
                    foreach (var diagnostic in CheckNamedFields(
                        cases.TypeCaseOf(pattern), cases.Of(pattern), pattern.Location,
                        pattern.Fields.Select(f => (f.Path, f.Location)),
                        isPattern: true, isExpectation: false))
                        yield return diagnostic;
                    break;
            }
        }
    }

    private static IEnumerable<Diagnostic> CheckNamedFields(
        PayloadCase? typeCase, PayloadCase? vr, SourceLocation location,
        IEnumerable<(ImmutableArray<string> Path, SourceLocation Location)> fields,
        bool isPattern, bool isExpectation)
    {
        // A type case holds a value of its type and declares no field
        // of its own (§3.5.3). A pattern reads the type's fields; a
        // construction builds the value first.
        if (typeCase is not null)
        {
            if (!isPattern)
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    $"`{typeCase.Owner}.{typeCase.Variant.Name}` is a type case, which holds one value of type `{typeCase.Variant.Name}` "
                    + "and declares no field of its own; build that value and write it alone, "
                    + $"or as `{typeCase.Owner}.{typeCase.Variant.Name}(value)`",
                    DiagnosticSeverity.Error,
                    location);
            yield break;
        }
        if (vr is null)
            yield break;
        var declared = new HashSet<string>(vr.Variant.Fields.Select(f => f.Name), StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        // A payload that builds sets each field whole: a path there is
        // the path rule's one error, and its head counts as written
        // (FieldNameAnalyzer.PathInBuild).
        var builds = !isExpectation && !isPattern;
        foreach (var (path, fieldLocation) in fields)
        {
            var name = path.Length == 1 || builds && path.Length > 1 ? path[0] : null;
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
                    PayloadPathMessage(vr.Owner, vr.Variant, path),
                    DiagnosticSeverity.Error,
                    fieldLocation);
                continue;
            }
            if (name is not null && !assigned.Add(name))
                continue;
            if (name is not null && !declared.Contains(name))
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    UnknownFieldMessage(vr.Owner, vr.Variant, name),
                    DiagnosticSeverity.Error,
                    fieldLocation);
        }
        // An EXPECTATION names the fields it compares and builds no
        // value, so an omitted field is not a missing one (§6.1.3,
        // §7.5). Every other position constructs, and a field left
        // unset there would be misaligned by codegen (ADR-0013).
        if (isExpectation)
            yield break;
        foreach (var f in vr.Variant.Fields)
            if (!assigned.Contains(f.Name))
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    builds
                        ? $"Variant '{vr.Owner}.{vr.Variant.Name}' construction is missing field '{f.Name}'."
                        : $"Pattern '{vr.Owner}.{vr.Variant.Name}' does not name field '{f.Name}'. Write `{f.Name}: _` to ignore it.",
                    DiagnosticSeverity.Error,
                    location);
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
    /// declares (<see cref="BoundFacts.TypeOf"/> of the head: the
    /// slot's union for a bare case, the owner a qualifier and type resolve to
    /// together for a qualified one, the case
    /// <see cref="RejectionHeads.JudgeUnclosed"/> resolves for a check's head no
    /// clause closes), and a positional call's is the variant its target
    /// resolves to (<see cref="Binding.Symbol.Variant"/>). A name two unions
    /// declare and nothing resolves has no case, and its own rule refuses it
    /// (TRULIC2133).
    /// </summary>
    internal sealed class PayloadCases
    {
        private readonly ModuleAnalysis _analysis;

        private PayloadCases(ModuleAnalysis analysis) => _analysis = analysis;

        /// <summary>The cases of a module's constructions: the original tree
        /// or its rewrite, which <paramref name="analysis"/> types and is read
        /// by place.</summary>
        public static PayloadCases For(ModuleAnalysis analysis) => new(analysis);

        public PayloadCase? Of(BoundRecord record) =>
            Named(record) is { } found && UnionCases.TypeOf(found.Variant) is null ? found : null;

        public PayloadCase? TypeCaseOf(BoundRecord record) =>
            Named(record) is { } found && UnionCases.TypeOf(found.Variant) is not null ? found : null;

        private PayloadCase? Named(BoundRecord record) =>
            record.Written.Type is { } owner
                ? CaseOf(owner, RejectionForms.LastSegment(record.Written.Head))
                : null;

        public PayloadCase? Of(BoundRecordPattern pattern) =>
            Named(pattern) is { } found && UnionCases.TypeOf(found.Variant) is null ? found : null;

        public PayloadCase? TypeCaseOf(BoundRecordPattern pattern) =>
            Named(pattern) is { } found && UnionCases.TypeOf(found.Variant) is not null ? found : null;

        private PayloadCase? Named(BoundRecordPattern pattern) =>
            pattern.Head is { Type: { } typed } head
                ? CaseOf(_analysis.UnionOfCase(typed) ?? typed, RejectionForms.LastSegment(head.Head))
                : null;

        public PayloadCase? Of(BoundCall call) =>
            !call.IsReceiverCall
            && BoundModule.SymbolOf(HirBinder.Unwrap(call.Callee)) is BoundVariantSymbol variant
            && !IsOpaqueValidationError(variant)
                ? CaseOf(variant.Owner, variant.Name)
                : null;

        public PayloadCase? Of(BoundVariantPattern pattern) =>
            pattern.Head is { } head
            && BoundModule.SymbolOf(HirBinder.Unwrap(head)) is BoundVariantSymbol variant
            && !IsOpaqueValidationError(variant)
                ? CaseOf(variant.Owner, variant.Name)
                : null;

        public PayloadCase? Of(ConstructExpr construct) =>
            _analysis.Facts.TypeOf(construct.Type) is { } owner
            && CaseOf(owner, RejectionForms.LastSegment(construct.Type.Name)) is { } found
            && UnionCases.TypeOf(found.Variant) is null
                ? found
                : null;

        private static bool IsOpaqueValidationError(BoundVariantSymbol variant) =>
            variant.Owner.Identity is BoundTypeIdentity.BuiltIn { Name: "ValidationError" };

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
    private static IEnumerable<PositionalSite> PositionalSites(
        BoundModule hir, PayloadCases cases, HashSet<BoundNode> rejectionHeads)
    {
        foreach (var node in WalkNodes(hir))
        {
            switch (node)
            {
                case BoundCall call when !rejectionHeads.Contains(call)
                    && call.Syntax is CallExpr written
                    && cases.Of(call) is { Variant.Fields.Count: >= 2 } site:
                    yield return new PositionalSite(call, written, site, IsPattern: false);
                    break;
                case BoundVariantPattern { Head: not null } pattern
                    when pattern.Syntax is CallExpr written
                    && cases.Of(pattern) is { Variant.Fields.Count: >= 2 } site:
                    yield return new PositionalSite(pattern, written, site, IsPattern: true);
                    break;
            }
        }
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
        return Helps(HirBinder.BindOver(owner, analysis));
    }

    private static Dictionary<AstNode, string> Helps(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var owner = analysis.Module;
        var bound = ReferenceEquals(hir.Syntax, owner) ? hir : HirBinder.BindOver(owner, analysis);
        var helps = new Dictionary<AstNode, string>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var repair in Repairs(bound, [.. PositionalSites(bound, PayloadCases.For(analysis), [])]))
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
    private static Dictionary<CallExpr, string> Repairs(BoundModule hir, PositionalSite[] sites)
    {
        var module = hir.Syntax;
        var analysis = hir.Analysis;
        var binders = WholeCaseBinders(hir);
        var others = analysis.BuiltOver
            .Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal)).ToList();
        var repairs = module.SyntaxTree is { AstMap: { } astMap } tree
            ? RepairsWithSyntaxTree(tree, astMap, analysis, others, sites, binders)
            : RepairsByAstRewrite(module, analysis, others, sites);

        // The literal is written as source, which must read back as the same
        // literal: a lambda, for one, is no field value of a record literal.
        var map = module.SyntaxTree?.AstMap;
        var written = new Dictionary<CallExpr, string>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        foreach (var site in sites)
        {
            if (!repairs.TryGetValue(site.Call, out var head))
                continue;
            var text = Written(head, site, binders, map);
            var expected = $"{head}|{(binders.TryGetValue(site.Call, out var binder) ? binder : "")}|"
                + string.Join(",", site.Case.Variant.Fields.Select(field => field.Name));
            if (Shape(text, site.IsPattern) == expected)
                written[site.Call] = text;
        }
        // A place holds every call written there, and a decorating clause's
        // copies there can name cases of other fields or arities.
        var calls = WalkNodes(hir)
            .Where(node => node switch
            {
                BoundCall call => call.FormName == nameof(CallExpr) && HirBinder.Unwrap(call.Callee).IsWrittenName,
                BoundVariantPattern { Head: { } head } => HirBinder.Unwrap(head).IsWrittenName,
                BoundEnumPattern en => en.FormName == nameof(CallExpr),
                _ => false,
            })
            .Distinct(SameSyntax.Instance)
            .GroupBy(node => node.Location)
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

    private sealed class CallEditInfo(SourceSpan replaceSpan, List<SourceSpan> argumentSpans, string? binder)
    {
        public SourceSpan ReplaceSpan { get; } = replaceSpan;
        public List<SourceSpan> ArgumentSpans { get; } = argumentSpans;
        public string? Binder { get; } = binder;
    }

    private sealed class SpanEdit(
        SourceSpan replaceSpan,
        string head,
        string? binder,
        IReadOnlyList<FieldDecl> fields,
        List<SourceSpan> argumentSpans)
    {
        public SourceSpan ReplaceSpan { get; } = replaceSpan;
        public string Head { get; } = head;
        public string? Binder { get; } = binder;
        public IReadOnlyList<FieldDecl> Fields { get; } = fields;
        public List<SourceSpan> ArgumentSpans { get; } = argumentSpans;
    }

    private static Dictionary<CallExpr, string> RepairsWithSyntaxTree(
        SyntaxTree tree,
        AstSyntaxMap astMap,
        ModuleAnalysis analysis,
        List<ModuleDecl> others,
        PositionalSite[] sites,
        Dictionary<AstNode, string> binders)
    {
        var repairs = new Dictionary<CallExpr, string>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        var editInfos = new Dictionary<CallExpr, CallEditInfo>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        var unresolved = new List<PositionalSite>();
        foreach (var site in sites)
        {
            if (Heads(site.Call, site.Case).Length == 0)
                continue;
            if (CallEditInfoOf(site, astMap, binders) is not { } info)
                continue;
            editInfos[site.Call] = info;
            unresolved.Add(site);
        }

        var alone = new List<PositionalSite>();
        for (var head = 0; head < 2 && unresolved.Count > 0; head++)
        {
            var pending = unresolved.Where(site => Heads(site.Call, site.Case).Length > head).ToList();
            var failed = new List<PositionalSite>();
            while (pending.Count > 0)
            {
                var candidates = pending
                    .Select(site => (Site: site, Head: Heads(site.Call, site.Case)[head], Edit: editInfos[site.Call]))
                    .ToList();
                var applied = TryApplyEdits(tree, candidates);
                if (applied is null)
                {
                    if (pending.Count == 1)
                    {
                        failed.Add(pending[0]);
                        break;
                    }
                    // At least one site in the batch produced unparseable source
                    // (for instance a lambda argument): drop those sites and retry
                    // the rest together so one bad site does not split a valid batch.
                    var parseable = new List<PositionalSite>();
                    foreach (var candidate in candidates)
                    {
                        if (TryApplyEdits(tree, [candidate]) is not null)
                            parseable.Add(candidate.Site);
                        else
                            failed.Add(candidate.Site);
                    }
                    if (parseable.Count == 0 || parseable.Count == pending.Count)
                    {
                        if (parseable.Count == pending.Count)
                            failed.AddRange(pending);
                        break;
                    }
                    pending = parseable;
                    continue;
                }

                var (together, placed) = applied.Value;
                if (placed.Count < pending.Count)
                {
                    var placedCalls = new HashSet<CallExpr>(
                        placed.Select(p => p.Site.Call), RejectionSites.ReferenceComparer<CallExpr>.Instance);
                    foreach (var site in pending)
                        if (!placedCalls.Contains(site.Call))
                            failed.Add(site);
                }

                var retyped = ModuleAnalysis.Build(together, [together, .. others]);
                var named = placed.Where(p => NamesTheCase(analysis, retyped, p.Site.Call, p.Site.Case, p.Brace)).ToList();
                var held = named.Where(p => AddsNoError(analysis, retyped, p.Site.Call, p.Site.Case, p.Brace)).ToList();
                if (held.Count == placed.Count)
                {
                    foreach (var (site, chosenHead, _) in placed)
                        repairs[site.Call] = chosenHead;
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
                bool Around((PositionalSite Site, string Head, ConstructExpr Brace) p) =>
                    moving.Any(other => Encloses(p.Site.Call, other.Site.Call));
                var staying = moving.Where(p => !Around(p)
                    && moving.Any(other => Encloses(other.Site.Call, p.Site.Call))).ToList();
                failed.AddRange(moving.Where(p => !staying.Contains(p)).Select(p => p.Site));
                pending = [.. placed.Where(p => !moving.Contains(p) || staying.Contains(p)).Select(p => p.Site)];
            }
            alone.AddRange(failed);
            unresolved = failed;
        }

        var triedAlone = new HashSet<CallExpr>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        foreach (var site in alone)
        {
            if (repairs.ContainsKey(site.Call) || !triedAlone.Add(site.Call))
                continue;
            var info = editInfos[site.Call];
            foreach (var head in Heads(site.Call, site.Case))
            {
                if (TryApplyEdits(tree, [(site, head, info)]) is not { } applied)
                    continue;
                var (rewritten, placed) = applied;
                var brace = placed[0].Brace;
                if (Holds(analysis, ModuleAnalysis.Build(rewritten, [rewritten, .. others]), site.Call, site.Case, brace))
                {
                    repairs[site.Call] = head;
                    break;
                }
            }
        }

        return repairs;
    }

    private static CallEditInfo? CallEditInfoOf(
        PositionalSite site, AstSyntaxMap map, Dictionary<AstNode, string> binders)
    {
        if (map.NodeOf(site.Call) is not { } syntax)
            return null;
        if (syntax.ChildNode(SyntaxKind.ArgumentList) is not { } argList)
            return null;
        var argSpans = new List<SourceSpan>();
        foreach (var child in argList.ChildNodes())
            argSpans.Add(child.Span);
        if (argSpans.Count != site.Case.Variant.Fields.Count)
            return null;
        string? binder = null;
        var replaceNode = syntax;
        if (binders.TryGetValue(site.Call, out var foundBinder))
        {
            binder = foundBinder;
            if (syntax.Kind == SyntaxKind.BoundCasePattern)
            {
                replaceNode = syntax;
            }
            else
            {
                var parent = syntax.Parent;
                while (parent is { Kind: SyntaxKind.ParenthesizedPattern or SyntaxKind.ParenthesizedExpression })
                    parent = parent.Parent;
                if (parent is not { Kind: SyntaxKind.BoundCasePattern })
                    return null;
                replaceNode = parent;
            }
        }
        return new CallEditInfo(replaceNode.Span, argSpans, binder);
    }

    private static (ModuleDecl Module, List<(PositionalSite Site, string Head, ConstructExpr Brace)> Placed)?
        TryApplyEdits(
            SyntaxTree tree,
            List<(PositionalSite Site, string Head, CallEditInfo Edit)> candidates)
    {
        var bySpan = new Dictionary<SourceSpan, List<(PositionalSite Site, string Head, CallEditInfo Edit)>>();
        foreach (var candidate in candidates)
        {
            if (!bySpan.TryGetValue(candidate.Edit.ReplaceSpan, out var group))
            {
                group = [];
                bySpan[candidate.Edit.ReplaceSpan] = group;
            }
            group.Add(candidate);
        }

        var spanEdits = new List<SpanEdit>();
        var ownersByEdit = new Dictionary<SpanEdit, List<(PositionalSite Site, string Head)>>();
        foreach (var group in bySpan.Values)
        {
            var first = group[0];
            var fields = first.Site.Case.Variant.Fields;
            var agrees = true;
            for (var i = 1; i < group.Count; i++)
            {
                var other = group[i];
                if (!string.Equals(other.Head, first.Head, StringComparison.Ordinal)
                    || !string.Equals(other.Edit.Binder, first.Edit.Binder, StringComparison.Ordinal)
                    || !SameFieldNames(other.Site.Case.Variant.Fields, fields))
                {
                    agrees = false;
                    break;
                }
            }
            if (!agrees)
                continue;
            var spanEdit = new SpanEdit(
                first.Edit.ReplaceSpan, first.Head, first.Edit.Binder, fields, first.Edit.ArgumentSpans);
            spanEdits.Add(spanEdit);
            ownersByEdit[spanEdit] = group.Select(g => (g.Site, g.Head)).ToList();
        }
        if (spanEdits.Count == 0)
            return null;

        var topLevel = TopLevelEdits(spanEdits, 0, tree.Text.Length);
        var changes = new List<TextChange>(topLevel.Count);
        var absoluteSpans = new Dictionary<SpanEdit, SourceSpan>();
        var delta = 0;
        foreach (var edit in topLevel)
        {
            var builder = new StringBuilder();
            var relativeSpans = new Dictionary<SpanEdit, SourceSpan>();
            RenderEdit(tree.Text, edit, spanEdits, builder, relativeSpans);
            var rendered = builder.ToString();
            var baseOffset = edit.ReplaceSpan.Start + delta;
            foreach (var entry in relativeSpans)
                absoluteSpans[entry.Key] = new SourceSpan(baseOffset + entry.Value.Start, entry.Value.Length);
            changes.Add(new TextChange(edit.ReplaceSpan, rendered));
            delta += rendered.Length - edit.ReplaceSpan.Length;
        }

        var editedText = TextChange.Apply(tree.Text, changes);
        var (editedModule, _) = TrulicParser.TryParseByGrammar(editedText);
        if (editedModule?.SyntaxTree is not { AstMap: { } editedMap } editedTree)
            return null;

        var placed = new List<(PositionalSite Site, string Head, ConstructExpr Brace)>();
        foreach (var edit in spanEdits)
        {
            if (!absoluteSpans.TryGetValue(edit, out var newSpan))
                continue;
            if (FindConstruct(editedTree, editedMap, newSpan) is not { } brace)
                continue;
            foreach (var (site, head) in ownersByEdit[edit])
                placed.Add((site, head, brace));
        }
        return placed.Count == 0 ? null : (editedModule, placed);
    }

    private static bool SameFieldNames(IReadOnlyList<FieldDecl> left, IReadOnlyList<FieldDecl> right)
    {
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
            if (!string.Equals(left[i].Name, right[i].Name, StringComparison.Ordinal))
                return false;
        return true;
    }

    private static List<SpanEdit> TopLevelEdits(List<SpanEdit> allEdits, int rangeStart, int rangeEnd)
    {
        var inside = new List<SpanEdit>();
        foreach (var edit in allEdits)
            if (edit.ReplaceSpan.Start >= rangeStart && edit.ReplaceSpan.End <= rangeEnd)
                inside.Add(edit);
        var top = new List<SpanEdit>();
        foreach (var edit in inside)
        {
            var enclosed = false;
            foreach (var other in inside)
            {
                if (!ReferenceEquals(other, edit)
                    && other.ReplaceSpan.Start <= edit.ReplaceSpan.Start
                    && other.ReplaceSpan.End >= edit.ReplaceSpan.End
                    && other.ReplaceSpan != edit.ReplaceSpan)
                {
                    enclosed = true;
                    break;
                }
            }
            if (!enclosed)
                top.Add(edit);
        }
        top.Sort((a, b) => a.ReplaceSpan.Start.CompareTo(b.ReplaceSpan.Start));
        return top;
    }

    private static void RenderEdit(
        string originalText,
        SpanEdit edit,
        List<SpanEdit> allEdits,
        StringBuilder builder,
        Dictionary<SpanEdit, SourceSpan> relativeSpans)
    {
        var start = builder.Length;
        builder.Append(edit.Head);
        if (edit.Binder is not null)
        {
            builder.Append(' ');
            builder.Append(edit.Binder);
        }
        builder.Append(" { ");
        for (var i = 0; i < edit.Fields.Count; i++)
        {
            if (i > 0)
                builder.Append(", ");
            builder.Append(edit.Fields[i].Name);
            builder.Append(": ");
            var argSpan = edit.ArgumentSpans[i];
            RenderRange(originalText, argSpan.Start, argSpan.End, allEdits, builder, relativeSpans);
        }
        builder.Append(" }");
        relativeSpans[edit] = new SourceSpan(start, builder.Length - start);
    }

    private static void RenderRange(
        string originalText,
        int rangeStart,
        int rangeEnd,
        List<SpanEdit> allEdits,
        StringBuilder builder,
        Dictionary<SpanEdit, SourceSpan> relativeSpans)
    {
        var nested = TopLevelEdits(allEdits, rangeStart, rangeEnd);
        var cursor = rangeStart;
        foreach (var edit in nested)
        {
            builder.Append(originalText, cursor, edit.ReplaceSpan.Start - cursor);
            RenderEdit(originalText, edit, allEdits, builder, relativeSpans);
            cursor = edit.ReplaceSpan.End;
        }
        builder.Append(originalText, cursor, rangeEnd - cursor);
    }

    private static ConstructExpr? FindConstruct(SyntaxTree tree, AstSyntaxMap map, SourceSpan span)
    {
        var start = tree.GetLocation(span.Start);
        var end = tree.GetLocation(span.End);
        if (tree.FindNode(start, end, SyntaxKind.ConstructExpression) is { } construct
            && map.AstOf(construct) is ConstructExpr expr)
            return expr;
        if (tree.FindNode(start, end, SyntaxKind.RecordPattern) is { } record
            && map.AstOf(record) is ConstructExpr pattern)
            return pattern;
        if (tree.FindNode(start, end, SyntaxKind.BoundCasePattern) is { } bound
            && map.AstOf(bound) is BindingPattern { Case: ConstructExpr boundCase })
            return boundCase;
        return null;
    }

    private static Dictionary<CallExpr, string> RepairsByAstRewrite(
        ModuleDecl module, ModuleAnalysis analysis, List<ModuleDecl> others, PositionalSite[] sites)
    {
        var repairs = new Dictionary<CallExpr, string>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        var unresolved = sites.Where(site => Heads(site.Call, site.Case).Length > 0).ToList();
        var alone = new List<PositionalSite>();
        for (var head = 0; head < 2 && unresolved.Count > 0; head++)
        {
            var pending = unresolved.Where(site => Heads(site.Call, site.Case).Length > head).ToList();
            var failed = new List<PositionalSite>();
            while (pending.Count > 0)
            {
                var together = module;
                var placed = new List<(PositionalSite Site, string Head, ConstructExpr Brace)>();
                foreach (var site in pending)
                {
                    var chosenHead = Heads(site.Call, site.Case)[head];
                    var brace = Literal(chosenHead, site.Call, site.Case.Variant);
                    if (ReplaceIn(together, site.Call, brace) is { } next)
                    {
                        together = next;
                        placed.Add((site, chosenHead, brace));
                    }
                }
                if (placed.Count == 0)
                    break;
                var retyped = ModuleAnalysis.Build(together, [together, .. others]);
                var named = placed.Where(p => NamesTheCase(analysis, retyped, p.Site.Call, p.Site.Case, p.Brace)).ToList();
                var held = named.Where(p => AddsNoError(analysis, retyped, p.Site.Call, p.Site.Case, p.Brace)).ToList();
                if (held.Count == placed.Count)
                {
                    foreach (var (site, chosenHead, _) in placed)
                        repairs[site.Call] = chosenHead;
                    break;
                }
                var moving = named.Count < placed.Count
                    ? placed.Where(p => !named.Contains(p)).ToList()
                    : placed.Where(p => !held.Contains(p)).ToList();
                bool Around((PositionalSite Site, string Head, ConstructExpr Brace) p) =>
                    moving.Any(other => Encloses(p.Site.Call, other.Site.Call));
                var staying = moving.Where(p => !Around(p)
                    && moving.Any(other => Encloses(other.Site.Call, p.Site.Call))).ToList();
                failed.AddRange(moving.Where(p => !staying.Contains(p)).Select(p => p.Site));
                pending = [.. placed.Where(p => !moving.Contains(p) || staying.Contains(p)).Select(p => p.Site)];
            }
            alone.AddRange(failed);
            unresolved = failed;
        }
        var triedAlone = new HashSet<CallExpr>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        foreach (var site in alone)
        {
            if (repairs.ContainsKey(site.Call) || !triedAlone.Add(site.Call))
                continue;
            foreach (var head in Heads(site.Call, site.Case))
            {
                var brace = Literal(head, site.Call, site.Case.Variant);
                if (ReplaceIn(module, site.Call, brace) is not { } rewritten)
                    break;
                if (Holds(analysis, ModuleAnalysis.Build(rewritten, [rewritten, .. others]), site.Call, site.Case, brace))
                {
                    repairs[site.Call] = head;
                    break;
                }
            }
        }
        return repairs;
    }

    /// <summary>The record literal <paramref name="text"/> parses to, as a
    /// pattern or an expression: its head, whole-case binder and field names;
    /// null where it parses to no record literal.</summary>
    private static string? Shape(string text, bool pattern)
    {
        var kind = pattern ? Formatting.FragmentKind.Pattern : Formatting.FragmentKind.Expression;
        var tree = SyntaxTree.Parse(Formatting.TreeDocBuilder.FragmentHost(kind, text));
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            || Formatting.TreeDocBuilder.FragmentNode(tree, kind) is not { } node
            || node.Span.Length != text.Trim().Length)
            return null;

        return SyntaxView.Of(node) switch
        {
            ConstructExpressionSyntax { Bare: false, Type.Name: { } head } construct =>
                $"{head}||{FormatFieldPaths(construct.Assignments)}",
            RecordPatternSyntax { Bare: false, Type.Name: { } head } record =>
                $"{head}||{FormatFieldPaths(record.Fields)}",
            BoundCasePatternSyntax { Name: { } binder } bound when BoundCaseParts(bound) is { } parts =>
                $"{parts.Head}|{binder}|{FormatFieldPaths(parts.Fields)}",
            _ => null,
        };

        static (string Head, IReadOnlyList<FieldAssignmentSyntax> Fields)? BoundCaseParts(BoundCasePatternSyntax bound)
        {
            if (bound.Fields is { } trailingFields)
            {
                var head = bound.Case switch
                {
                    CasePatternSyntax casePattern => casePattern.Name,
                    TypeCasePatternSyntax typeCase => typeCase.Type?.Name,
                    _ => null,
                };
                return head is not null ? (head, trailingFields) : null;
            }
            if (bound.Case is RecordPatternSyntax { Bare: false, Type.Name: { } recordHead } record)
                return (recordHead, record.Fields);
            return null;
        }

        static string FormatFieldPaths(IReadOnlyList<FieldAssignmentSyntax> fields) =>
            string.Join(",", fields.Select(field => string.Join(".", field.Path)));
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
        NamesTheCase(analysis, retyped, call, found, brace)
        && AddsNoError(analysis, retyped, call, found, brace);

    private static bool HoldsOnSecondaryOverloads(
        ModuleAnalysis analysis, ModuleAnalysis retyped, CallExpr call, ConstructExpr brace)
    {
        var beforeList = analysis.Facts.SecondaryFacts;
        var afterList = retyped.Facts.SecondaryFacts;
        var scope = retyped.VariantInjectionScope();
        var afterCaseName = RejectionForms.LastSegment(brace.Type.Name);
        for (var i = 0; i < afterList.Count; i++)
        {
            var after = afterList[i];
            var before = i < beforeList.Count ? beforeList[i] : null;
            var beforeVariant = before?.SymbolOf(call.Target) as Binding.Symbol.Variant
                ?? before?.SymbolOf(call) as Binding.Symbol.Variant;
            var afterOwner = after.TypeOf(brace.Type);
            if (beforeVariant is null && afterOwner is null && after.TypeOf(brace) is null)
                continue;
            if (afterOwner is null)
                return false;
            if (beforeVariant is not null
                && (!ModuleAnalysis.SameType(beforeVariant.Owner, afterOwner)
                    || !string.Equals(beforeVariant.Name, afterCaseName, StringComparison.Ordinal)))
                return false;
            if (retyped.ResolveBaseType(afterOwner)?.Base is not { } resolved
                || retyped.VariantDomainOf(resolved, scope) is not { } domain
                || domain.Variant(afterCaseName) is not { } member
                || member.Fields.Count != brace.Assignments.Count)
                return false;
            var fieldNames = new HashSet<string>(member.Fields.Select(f => f.Name), StringComparer.Ordinal);
            foreach (var assignment in brace.Assignments)
                if (assignment.Path.Count != 1 || !fieldNames.Contains(assignment.Path[0]))
                    return false;
        }
        return true;
    }

    /// <summary>The first half of <see cref="Holds"/>: the literal names the
    /// call's case, of the same instance.</summary>
    private static bool NamesTheCase(ModuleAnalysis analysis, ModuleAnalysis retyped, CallExpr call, PayloadCase found, ConstructExpr brace) =>
        PayloadCases.For(retyped).Of(brace) is { } named
        && string.Equals(named.Union.DeclaringModule, found.Union.DeclaringModule, StringComparison.Ordinal)
        && string.Equals(named.Owner, found.Owner, StringComparison.Ordinal)
        && string.Equals(named.Variant.Name, found.Variant.Name, StringComparison.Ordinal)
        && SameInstance(found, analysis.Facts.TypeOf(call), retyped.Facts.TypeOf(brace))
        && HoldsOnSecondaryOverloads(analysis, retyped, call, brace);

    /// <summary>The second half of <see cref="Holds"/>: no typing error inside
    /// the literal that the call did not have.</summary>
    private static bool AddsNoError(
        ModuleAnalysis analysis, ModuleAnalysis retyped, CallExpr call, PayloadCase found, ConstructExpr brace)
    {
        var before = found.Union.TypeParameters.Count > 0 ? new List<(string, string)>()
            : analysis.Facts.Diagnostics.Where(d => Within(d.Location, call)).Select(d => (d.Code, d.Message)).ToList();
        return retyped.Facts.Diagnostics.Where(d => Within(d.Location, brace))
            .GroupBy(d => (d.Code, d.Message)).All(after => after.Count() <= before.Count(key => key == after.Key));
    }

    /// <summary>The module with <paramref name="call"/> replaced by <paramref name="brace"/>
    /// wherever it sits in declarations, code, checks, verify rows, claims, transitions,
    /// examples, field defaults, or tags. Null when not found.</summary>
    private static ModuleDecl? ReplaceIn(ModuleDecl module, CallExpr call, ConstructExpr brace)
    {
        Block? SwapBlock(Block? block) =>
            block is not null && Swap(block) is Block replaced ? replaced : null;
        AstNode? Swap(AstNode? node)
        {
            if (node is null)
                return null;
            if (ReferenceEquals(node, call))
                return brace;
            return node switch
            {
                BinaryExpr b => Swap(b.Left) is { } left ? b with { Left = left }
                    : Swap(b.Right) is { } right ? b with { Right = right }
                    : null,
                UnaryExpr u => Swap(u.Operand) is { } operand ? u with { Operand = operand } : null,
                IfExpr ife => Swap(ife.Condition) is { } cond ? ife with { Condition = cond }
                    : Swap(ife.ThenBranch) is { } then ? ife with { ThenBranch = then }
                    : Swap(ife.ElseBranch) is { } els ? ife with { ElseBranch = els }
                    : null,
                MemberAccessExpr m => Swap(m.Object) is { } obj ? m with { Object = obj } : null,
                IndexExpr ix => Swap(ix.Collection) is { } collection ? ix with { Collection = collection }
                    : Swap(ix.Index) is { } index ? ix with { Index = index }
                    : null,
                RoundedExpr rounded => Swap(rounded.Operand) is { } operand ? rounded with { Operand = operand }
                    : Swap(rounded.Increment) is { } increment ? rounded with { Increment = increment }
                    : null,
                CallExpr c => Swap(c.Target) is { } target ? c with { Target = target }
                    : InOne(c.Arguments, Swap) is { } args ? c with { Arguments = args }
                    : null,
                SomeExpr se => Swap(se.Value) is { } val ? se with { Value = val } : null,
                BindingPattern bp => Swap(bp.Case) is { } @case ? bp with { Case = @case } : null,
                ListExpr le => InOne(le.Elements, Swap) is { } elems ? le with { Elements = elems } : null,
                WithExpr we => Swap(we.Base) is { } baseExpr ? we with { Base = baseExpr }
                    : InOne(we.Assignments, Swap) is { } updates ? we with { Assignments = updates }
                    : null,
                FieldAssignment fa => Swap(fa.Key) is { } key ? fa with { Key = key }
                    : Swap(fa.Value) is { } val ? fa with { Value = val }
                    : null,
                IndexedFieldAssignment ifa => InOne(ifa.Segments, seg => Swap(seg.Index) is { } idx ? seg with { Index = idx } : null) is { } segments
                        ? ifa with { Segments = segments }
                    : Swap(ifa.Value) is { } val ? ifa with { Value = val }
                    : null,
                ConstructExpr ce => InOne(ce.Assignments, Value) is { } assignments ? ce with { Assignments = assignments } : null,
                MatchExpr me => Swap(me.Subject) is { } subject ? me with { Subject = subject }
                    : InOne(me.Arms, arm =>
                        Swap(arm.Pattern) is { } pat ? arm with { Pattern = pat }
                        : Swap(arm.Guard) is { } guard ? arm with { Guard = guard }
                        : Swap(arm.Body) is { } body ? arm with { Body = body }
                        : null) is { } arms ? me with { Arms = arms }
                    : null,
                TableExpr te => InOne(te.InputVars, Swap) is { } inputs ? te with { InputVars = inputs }
                    : InOne(te.Rows, row =>
                        InOne(row.Patterns, Swap) is { } pats ? row with { Patterns = pats }
                        : Swap(row.Result) is { } result ? row with { Result = result }
                        : null) is { } rows ? te with { Rows = rows }
                    : null,
                LambdaExpr la => Swap(la.Body) is { } body ? la with { Body = body } : null,
                Block bl => InOne(bl.Statements, Swap) is { } stmts ? bl with { Statements = stmts }
                    : Swap(bl.TrailingExpr) is { } trailing ? bl with { TrailingExpr = trailing }
                    : null,
                LetStatement let => Swap(let.Value) is { } val ? let with { Value = val } : null,
                ReturnStatement r => Swap(r.Value) is { } val ? r with { Value = val } : null,
                ExprStatement es => Swap(es.Expression) is { } expr ? es with { Expression = expr } : null,
                RejectStatement rj => Swap(rj.Error) is { } err ? rj with { Error = err } : null,
                EmitStatement em => Swap(em.Event) is { } evt ? em with { Event = evt } : null,
                IfStatement ifs => Swap(ifs.Condition) is { } cond ? ifs with { Condition = cond }
                    : SwapBlock(ifs.ThenBlock) is { } then ? ifs with { ThenBlock = then }
                    : SwapBlock(ifs.ElseBlock) is { } els ? ifs with { ElseBlock = els }
                    : null,
                _ => null,
            };
        }
        FieldAssignment? Value(FieldAssignment field) =>
            Swap(field.Key) is { } key ? field with { Key = key }
            : Swap(field.Value) is { } value ? field with { Value = value }
            : null;
        CheckClause? Check(CheckClause check) =>
            Swap(check.Condition) is { } cond ? check with { Condition = cond }
            : Swap(check.RejectsExpr) is { } rejects ? check with { RejectsExpr = rejects }
            : null;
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
            arrow.SourcePatterns is { } sources && InOne(sources, Swap) is { } swapped ? arrow with { SourcePatterns = swapped }
            : Swap(arrow.Guard) is { } guard ? arrow with { Guard = guard }
            : InOne(arrow.Checks, Check) is { } checks ? arrow with { Checks = checks }
            : Swap(arrow.TargetVariant) is { } target ? arrow with { TargetVariant = target }
            : InOne(arrow.WithUpdates, Value) is { } updates ? arrow with { WithUpdates = updates }
            : null;
        TransitionEntry? Entry(TransitionEntry entry) =>
            Swap(entry.HeadPattern) is { } head ? entry with { HeadPattern = head }
            : Swap(entry.OtherwiseRejects) is { } otherwise ? entry with { OtherwiseRejects = otherwise }
            : entry.Clauses is { } clauses && Arrow(clauses) is { } replacedClauses ? entry with { Clauses = replacedClauses }
            : InOne(entry.Arrows, Arrow) is { } arrows ? entry with { Arrows = arrows }
            : InOne(entry.Params, Param) is { } parameters ? entry with { Params = parameters }
            : null;
        HandlesGroup? Group(HandlesGroup group) => InOne(group.Facts, Entry) is { } facts ? group with { Facts = facts } : null;
        TransitionsBlock? Transitions(TransitionsBlock? block) =>
            block is null ? null
            : block.InitRecord is { } initRecord && InOne(initRecord, Value) is { } seeded ? block with { InitRecord = seeded }
            : InOne(block.Entries, Entry) is { } entries ? block with { Entries = entries }
            : InOne(block.Handles, Group) is { } groups ? block with { Handles = groups }
            : InOne(block.VerifyBlocks, Block) is { } blocks ? block with { VerifyBlocks = blocks }
            : InOne(block.ForallBlocks, Forall) is { } foralls ? block with { ForallBlocks = foralls }
            : null;
        var declarations = InOne<AstNode>(module.Declarations, declaration => declaration switch
        {
            FunctionDecl fn => SwapBlock(fn.Body) is { } body ? fn with { Body = body }
                : InOne(fn.Checks, Check) is { } checks ? fn with { Checks = checks }
                : InOne(fn.VerifyBlocks, Block) is { } blocks ? fn with { VerifyBlocks = blocks }
                : InOne(fn.ForallBlocks, Forall) is { } foralls ? fn with { ForallBlocks = foralls }
                : InOne(fn.Params, Param) is { } parameters ? fn with { Params = parameters }
                : InOne(fn.ReturnTags, Tag) is { } tags ? fn with { ReturnTags = tags }
                : null,
            TypeAliasDecl alias => InOne(alias.Checks, Check) is { } checks ? alias with { Checks = checks }
                : InOne(alias.VerifyBlocks, Block) is { } blocks ? alias with { VerifyBlocks = blocks }
                : null,
            ShapeDecl shape => InOne(shape.Checks, Check) is { } checks ? shape with { Checks = checks }
                : Transitions(shape.Transitions) is { } block ? shape with { Transitions = block }
                : InOne(shape.Examples, Example) is { } examples ? shape with { Examples = examples }
                : InOne(shape.Fields, Field) is { } fields ? shape with { Fields = fields }
                : InOne(shape.Tags, Tag) is { } tags ? shape with { Tags = tags }
                : null,
            EntityDecl entity => InOne(entity.Checks, Check) is { } checks ? entity with { Checks = checks }
                : Transitions(entity.Transitions) is { } block ? entity with { Transitions = block }
                : InOne(entity.Examples, Example) is { } examples ? entity with { Examples = examples }
                : InOne(entity.Fields, Field) is { } fields ? entity with { Fields = fields }
                : InOne(entity.Tags, Tag) is { } tags ? entity with { Tags = tags }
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
    /// head <see cref="Repairs"/> typed: a whole-case binder keeps its name,
    /// and a pattern prints as one.</summary>
    private static string Written(
        string head,
        PositionalSite site,
        Dictionary<AstNode, string> binders,
        AstSyntaxMap? map)
    {
        var fields = string.Join(", ", site.Case.Variant.Fields.Select((field, index) =>
            $"{field.Name}: {FormatFieldValue(BoundArg(site.Node, index)!, site.IsPattern, map)}"));
        var hasBinder = binders.TryGetValue(site.Call, out var binder);
        var header = hasBinder
            ? $"{head} {binder}"
            : head;
        var raw = $"{header} {{ {fields} }}";
        return hasBinder || site.IsPattern
            ? Formatting.Formatter.FormatPattern(raw)
            : Formatting.Formatter.FormatExpression(raw);

        static BoundNode? BoundArg(BoundNode node, int index) => node switch
        {
            BoundCall call when (uint)index < (uint)call.Arguments.Length => call.Arguments[index],
            BoundVariantPattern pattern when (uint)index < (uint)pattern.Payload.Length => pattern.Payload[index],
            _ => null,
        };
    }

    private static string FormatFieldValue(BoundNode value, bool isPattern, Syntax.Tree.AstSyntaxMap? map)
    {
        var unwrapped = value is BoundExpr expr ? HirBinder.Unwrap(expr) : value;
        if (map is not null && !unwrapped.Synthesized && map.NodeOf(unwrapped.Syntax) is { } syntax && !map.IsDesugared(unwrapped.Syntax))
            return isPattern
                ? Formatting.Formatter.FormatPatternNode(syntax)
                : Formatting.Formatter.FormatExpressionNode(syntax);
        if (isPattern && unwrapped is BoundComparisonPattern { Subject.WrittenName: "_" } leading)
        {
            var inner = HirBinder.Unwrap(leading.Operand);
            var operand = Docs.DocBoundSpelling.Format(inner, map: map);
            if (!inner.IsWrittenName
                && inner is not (BoundRecord or BoundMap or BoundIt or BoundLiteral { Kind: not LiteralKind.None }))
            {
                operand = $"({operand})";
            }
            return $"{leading.Operator} {operand}";
        }
        return Docs.DocBoundSpelling.Format(unwrapped, map: map);
    }

    /// <summary>Each positional case a whole-case binder names
    /// (<c>Rect rect(w, h)</c>), with its binder.</summary>
    private static Dictionary<AstNode, string> WholeCaseBinders(BoundModule hir)
    {
        var binders = new Dictionary<AstNode, string>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var node in WalkNodes(hir))
            if (node is BoundAsPattern { Inner: BoundVariantPattern { Head: not null } inner } asPattern)
                binders[inner.Syntax] = asPattern.Name;
        return binders;
    }

    // -------------------------------------------------------------------------
    // Typed HIR traversal
    // -------------------------------------------------------------------------

    private static IEnumerable<BoundNode> WalkNodes(BoundModule hir)
    {
        var visited = new HashSet<BoundNode>(ByBoundReference.Instance);
        foreach (var decl in hir.Declarations)
        {
            if (decl is BoundProjectionDecl or BoundUnknownDecl)
                continue;
            foreach (var node in Descendants(decl, hir.Analysis, visited))
                yield return node;
        }
    }

    private static IEnumerable<BoundNode> Descendants(BoundNode root, ModuleAnalysis analysis, HashSet<BoundNode> visited)
    {
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current))
                continue;
            yield return current;
            scratch.Clear();
            AppendWalkChildren(current, analysis, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
    }

    private static void AppendWalkChildren(BoundNode node, ModuleAnalysis analysis, List<BoundNode> destination)
    {
        if (node is BoundTransitionEntry entry)
        {
            for (var i = 0; i < entry.Parameters.Length; i++)
                destination.Add(entry.Parameters[i]);
            if (entry.HeadPattern is not null
                && RetiredFactBindings.WholeBinderOf(entry.HeadPattern, analysis) is null)
                destination.Add(entry.HeadPattern);
            for (var i = 0; i < entry.Arrows.Length; i++)
                destination.Add(entry.Arrows[i]);
            if (entry.Clauses is not null)
                destination.Add(entry.Clauses);
            if (entry.OtherwiseRejects is not null)
                destination.Add(entry.OtherwiseRejects);
            return;
        }
        if (node is BoundTransitionArrow arrowNode)
        {
            if (!arrowNode.Inherited)
                for (var i = 0; i < arrowNode.SourcePatterns.Length; i++)
                    destination.Add(arrowNode.SourcePatterns[i]);
            if (arrowNode.Guard is not null)
                destination.Add(arrowNode.Guard);
            if (!arrowNode.Inherited && arrowNode.Target is not null)
                destination.Add(arrowNode.Target);
            for (var i = 0; i < arrowNode.Checks.Length; i++)
                destination.Add(arrowNode.Checks[i]);
            for (var i = 0; i < arrowNode.Updates.Length; i++)
                destination.Add(arrowNode.Updates[i]);
            return;
        }
        HirWalk.AppendChildren(node, destination);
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
    private static (HashSet<BoundNode> Expectations, HashSet<BoundNode> Rejections)
        ExpectationHeads(BoundModule hir)
    {
        var expectations = new HashSet<BoundNode>(ByBoundReference.Instance);
        var rejections = new HashSet<BoundNode>(ByBoundReference.Instance);
        foreach (var row in VerifyRows(hir))
        {
            var expected = row.Expectation;
            if (expected.Rejects is { } rejects)
            {
                var unwrapped = HirBinder.Unwrap(rejects);
                expectations.Add(unwrapped);
                rejections.Add(unwrapped);
            }
            if (expected.Emits is { IsDefaultOrEmpty: false } emits)
                foreach (var emitted in emits)
                    expectations.Add(HirBinder.Unwrap(emitted));
        }
        return (expectations, rejections);
    }

    private static IEnumerable<BoundVerifyRow> VerifyRows(BoundModule hir)
    {
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    foreach (var block in fn.Verify)
                        foreach (var row in block.Rows)
                            yield return row;
                    foreach (var block in fn.Forall)
                        foreach (var row in block.Rows)
                            yield return row;
                    break;
                case BoundRecordDecl { Transitions: { } transitions }:
                    foreach (var block in transitions.Verify)
                        foreach (var row in block.Rows)
                            yield return row;
                    break;
                case BoundUnionDecl { Transitions: { } transitions }:
                    foreach (var block in transitions.Verify)
                        foreach (var row in block.Rows)
                            yield return row;
                    break;
            }
        }
    }

    private sealed class ByBoundReference : IEqualityComparer<BoundNode>
    {
        public static readonly ByBoundReference Instance = new();
        public bool Equals(BoundNode? x, BoundNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(BoundNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
