using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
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
    private readonly record struct PositionalSite(BoundNode Node, SyntaxNode Call, PayloadCase Case, bool IsPattern);

    /// <param name="hidden">The values a page hides; the help writes each of them as the guide does.</param>
    internal static IEnumerable<Diagnostic> Analyze(BoundModule hir, Docs.DocHiddenSource? hidden = null)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        return AnalyzeBound(hir, hidden);
    }

    internal static IEnumerable<Diagnostic> Analyze(ParsedModule module, ModuleAnalysis analysis, IReadOnlyList<ParsedModule> system)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));
        _ = system;
        return Analyze(HirBinder.BindOver(module, analysis));
    }

    private static IEnumerable<Diagnostic> AnalyzeBound(BoundModule hir, Docs.DocHiddenSource? hidden)
    {
        var (expectationHeads, rejectionHeads) = ExpectationHeads(hir);
        var cases = PayloadCases.For(hir.Analysis);
        Dictionary<SyntaxNode, string>? helps = null;
        foreach (var site in PositionalSites(hir, cases, rejectionHeads))
        {
            helps ??= Helps(hir, hidden);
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
                   && target.Variant.TypeCase is null)
            {
                continue;
            }
            // A type case is written over the one value it holds:
            // `Payment.Card(card)` (#1241, D8).
            if (target.Variant.TypeCase is not null)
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
    internal static string PositionalConstructionMessage(string owner, VariantCase variant) =>
        $"Variant '{owner}.{variant.Name}' has {variant.Fields.Count} payload fields; write it "
        + $"by name, with its fields {string.Join(", ", variant.Fields.Select(f => f.Name))}, not positionally. "
        + "A positional payload can silently swap two same-typed fields (ADR-0013).";

    /// <inheritdoc cref="PositionalConstructionMessage"/>
    internal static string PositionalArityMessage(string owner, VariantCase variant, int written)
    {
        var payload = variant.Fields.Count == 0
            ? "no payload"
            : $"1 payload field ({variant.Fields[0].Name}: {variant.Fields[0].Type.Head})";
        return $"Variant '{owner}.{variant.Name}' has {payload} "
            + $"but is applied to {written} {(written == 1 ? "argument" : "arguments")}.";
    }

    /// <inheritdoc cref="PositionalConstructionMessage"/>
    internal static string UnknownFieldMessage(string owner, VariantCase variant, string field) =>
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
        string owner, VariantCase variant, IReadOnlyList<string> path) =>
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
    internal sealed record PayloadCase(VariantDomain Union, VariantCase Variant, BoundType? Case)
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
            Named(record) is { } found && found.Variant.TypeCase is null ? found : null;

        public PayloadCase? TypeCaseOf(BoundRecord record) =>
            Named(record) is { } found && found.Variant.TypeCase is not null ? found : null;

        private PayloadCase? Named(BoundRecord record) =>
            record.Written.Type is { } owner
                ? CaseOf(owner, RejectionForms.LastSegment(record.Written.Head))
                : null;

        public PayloadCase? Of(BoundRecordPattern pattern) =>
            Named(pattern) is { } found && found.Variant.TypeCase is null ? found : null;

        public PayloadCase? TypeCaseOf(BoundRecordPattern pattern) =>
            Named(pattern) is { } found && found.Variant.TypeCase is not null ? found : null;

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

        public PayloadCase? Of(SyntaxView brace) =>
            BraceParts(brace) is { Head: { } head, TypeNode: { } typeNode }
            && _analysis.Facts.TypeOf(typeNode) is { } owner
            && CaseOf(owner, RejectionForms.LastSegment(head)) is { } found
            && found.Variant.TypeCase is null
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
                    && !call.Synthesized
                    && SyntaxView.Of(call.Syntax) is CallExpressionSyntax
                    && cases.Of(call) is { Variant.Fields.Count: >= 2 } site:
                    yield return new PositionalSite(call, call.Syntax, site, IsPattern: false);
                    break;
                case BoundVariantPattern { Head: not null } pattern
                    when !pattern.Synthesized
                    && SyntaxView.Of(pattern.Syntax) is CasePayloadPatternSyntax or BoundCasePatternSyntax or CallExpressionSyntax
                    && cases.Of(pattern) is { Variant.Fields.Count: >= 2 } site:
                    yield return new PositionalSite(pattern, pattern.Syntax, site, IsPattern: true);
                    break;
                case BoundAsPattern { Inner: BoundVariantPattern { Head: not null, Synthesized: true } inner } asPattern
                    when !asPattern.Synthesized
                    && SyntaxView.Of(asPattern.Syntax) is BoundCasePatternSyntax { Arguments: not null }
                    && cases.Of(inner) is { Variant.Fields.Count: >= 2 } site:
                    yield return new PositionalSite(inner, asPattern.Syntax, site, IsPattern: true);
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
    internal static IReadOnlyDictionary<SyntaxNode, string> Helps(
        ParsedModule module, IReadOnlyList<ParsedModule> system, Docs.DocHiddenSource? hidden = null)
    {
        var owner = system.FirstOrDefault(m => ReferenceEquals(m, module))
            ?? system.FirstOrDefault(m => string.Equals(m.Name, module.Name, StringComparison.Ordinal))
            ?? module;
        var analysis = ModuleAnalysis.Build(owner, system.Any(m => ReferenceEquals(m, owner)) ? system : [owner, .. system]);
        return Helps(HirBinder.BindOver(owner, analysis), hidden);
    }

    private static Dictionary<SyntaxNode, string> Helps(BoundModule hir, Docs.DocHiddenSource? hidden)
    {
        var analysis = hir.Analysis;
        var owner = analysis.Module;
        var bound = ReferenceEquals(hir.Syntax, owner) ? hir : HirBinder.BindOver(owner, analysis);
        var helps = new Dictionary<SyntaxNode, string>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        foreach (var repair in Repairs(bound, [.. PositionalSites(bound, PayloadCases.For(analysis), [])], hidden?.Of(owner)))
            helps[repair.Key] = $"write `{repair.Value}`";
        return helps;
    }

    /// <summary>The record literal that replaces each positional call of <paramref name="sites"/>, with each value of
    /// <paramref name="hidden"/> written as <see cref="Docs.DocRedaction.Placeholder"/>.</summary>
    private static Dictionary<SyntaxNode, string> Repairs(BoundModule hir, PositionalSite[] sites, HashSet<SyntaxNode>? hidden)
    {
        var module = hir.Syntax;
        var analysis = hir.Analysis;
        if (module.SyntaxTree is not { } tree)
            return new Dictionary<SyntaxNode, string>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        var binders = WholeCaseBinders(hir);
        var others = analysis.BuiltOver
            .Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal)).ToList();
        var repairs = RepairsWithSyntaxTree(tree, analysis, others, sites, binders);

        // The literal is written as source, which must read back as the same
        // literal: a lambda, for one, is no field value of a record literal.
        var written = new Dictionary<SyntaxNode, string>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        foreach (var site in sites)
        {
            if (!repairs.TryGetValue(site.Call, out var head))
                continue;
            var text = Written(head, site, binders, hidden: null);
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
                BoundCall call => SyntaxView.Of(call.Syntax) is CallExpressionSyntax && HirBinder.Unwrap(call.Callee).IsWrittenName,
                BoundVariantPattern { Head: { } head, Synthesized: false } => HirBinder.Unwrap(head).IsWrittenName,
                BoundAsPattern { Inner: BoundVariantPattern { Head: { } head, Synthesized: true } } => HirBinder.Unwrap(head).IsWrittenName,
                BoundEnumPattern en => SyntaxView.Of(en.Syntax) is CallExpressionSyntax or CasePayloadPatternSyntax,
                _ => false,
            })
            .Distinct(SameSyntax.Instance)
            .GroupBy(node => node.Location)
            .ToDictionary(place => place.Key, place => place.Count());
        foreach (var place in sites.GroupBy(site => site.Call.Location))
            if (place.Any(site => !written.ContainsKey(site.Call))
                || place.Select(site => site.Call).Distinct(RejectionSites.ReferenceComparer<SyntaxNode>.Instance).Count()
                   < (calls.TryGetValue(place.Key, out var count) ? count : 0)
                || place.Select(site => written[site.Call]).Distinct(StringComparer.Ordinal).Count() > 1)
                foreach (var site in place)
                    written.Remove(site.Call);
        if (hidden is { Count: > 0 })
            foreach (var site in sites)
                if (written.ContainsKey(site.Call)
                    && (Docs.DocHiddenSource.Hides(hidden, site.Node.Syntax)
                        || HirWalk.DescendantsAndSelf(site.Node).Any(node => hidden.Contains(node.Syntax))))
                    written[site.Call] = Written(repairs[site.Call], site, binders, hidden);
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
        IReadOnlyList<VariantField> fields,
        List<SourceSpan> argumentSpans)
    {
        public SourceSpan ReplaceSpan { get; } = replaceSpan;
        public string Head { get; } = head;
        public string? Binder { get; } = binder;
        public IReadOnlyList<VariantField> Fields { get; } = fields;
        public List<SourceSpan> ArgumentSpans { get; } = argumentSpans;
    }

    private static Dictionary<SyntaxNode, string> RepairsWithSyntaxTree(
        SyntaxTree tree,
        ModuleAnalysis analysis,
        List<ParsedModule> others,
        PositionalSite[] sites,
        Dictionary<SyntaxNode, string> binders)
    {
        var repairs = new Dictionary<SyntaxNode, string>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        var editInfos = new Dictionary<SyntaxNode, CallEditInfo>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        var unresolved = new List<PositionalSite>();
        foreach (var site in sites)
        {
            if (Heads(site.Call, site.Case).Length == 0)
                continue;
            if (CallEditInfoOf(site, binders) is not { } info)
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
                    var placedCalls = new HashSet<SyntaxNode>(
                        placed.Select(p => p.Site.Call), RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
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
                var moving = named.Count < placed.Count
                    ? placed.Where(p => !named.Contains(p)).ToList()
                    : placed.Where(p => !held.Contains(p)).ToList();
                bool Around((PositionalSite Site, string Head, SyntaxView Brace) p) =>
                    moving.Any(other => Encloses(p.Site.Call, other.Site.Call));
                var staying = moving.Where(p => !Around(p)
                    && moving.Any(other => Encloses(other.Site.Call, p.Site.Call))).ToList();
                failed.AddRange(moving.Where(p => !staying.Contains(p)).Select(p => p.Site));
                pending = [.. placed.Where(p => !moving.Contains(p) || staying.Contains(p)).Select(p => p.Site)];
            }
            alone.AddRange(failed);
            unresolved = failed;
        }

        var triedAlone = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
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
        PositionalSite site, Dictionary<SyntaxNode, string> binders)
    {
        var syntax = site.Call;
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

    private static (ParsedModule Module, List<(PositionalSite Site, string Head, SyntaxView Brace)> Placed)?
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
        if (editedModule?.SyntaxTree is not { } editedTree)
            return null;

        var placed = new List<(PositionalSite Site, string Head, SyntaxView Brace)>();
        foreach (var edit in spanEdits)
        {
            if (!absoluteSpans.TryGetValue(edit, out var newSpan))
                continue;
            if (FindConstruct(editedTree, newSpan) is not { } brace)
                continue;
            foreach (var (site, head) in ownersByEdit[edit])
                placed.Add((site, head, brace));
        }
        return placed.Count == 0 ? null : (editedModule, placed);
    }

    private static bool SameFieldNames(IReadOnlyList<VariantField> left, IReadOnlyList<VariantField> right)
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

    private static SyntaxView? FindConstruct(SyntaxTree tree, SourceSpan span)
    {
        var start = tree.GetLocation(span.Start);
        var end = tree.GetLocation(span.End);
        if (tree.FindNode(start, end, SyntaxKind.ConstructExpression) is { } construct)
            return SyntaxView.Of(construct);
        if (tree.FindNode(start, end, SyntaxKind.RecordPattern) is { } record)
            return SyntaxView.Of(record);
        if (tree.FindNode(start, end, SyntaxKind.BoundCasePattern) is { } bound)
            return SyntaxView.Of(bound);
        return null;
    }

    private static (string? Head, SyntaxNode? TypeNode, IReadOnlyList<FieldAssignmentSyntax> Assignments)? BraceParts(SyntaxView brace) => brace switch
    {
        ConstructExpressionSyntax { Bare: false, Type: { } type } c => (type.Name, type.Node, c.Assignments),
        RecordPatternSyntax { Bare: false, Type: { } type } r => (type.Name, type.Node, r.Fields),
        BoundCasePatternSyntax { Fields: { } fields, Case: { } inner } => inner switch
        {
            CasePatternSyntax cp => (cp.Name, cp.Node, fields),
            TypeCasePatternSyntax { Type: { } type } => (type.Name, type.Node, fields),
            _ => null,
        },
        BoundCasePatternSyntax { Case: RecordPatternSyntax { Bare: false, Type: { } type } r } => (type.Name, type.Node, r.Fields),
        _ => null,
    };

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
    private static string[] Heads(SyntaxNode call, PayloadCase found)
    {
        var (target, argCount) = SyntaxView.Of(call) switch
        {
            CallExpressionSyntax c => (c.Target, c.Arguments.Count),
            CasePayloadPatternSyntax p => (p.Target, p.Arguments.Count),
            BoundCasePatternSyntax { Arguments: { } args } b => (b.Case, args.Count),
            _ => ((SyntaxView?)null, -1),
        };
        if (argCount != found.Variant.Fields.Count)
            return [];
        return target switch
        {
            NameExpressionSyntax { Name: { } bare } => [bare, $"{found.Owner}.{bare}"],
            QualifiedNameExpressionSyntax qualified => [string.Join(".", qualified.Parts)],
            CasePatternSyntax { Parts.Count: 1, Name: { } bare } => [bare, $"{found.Owner}.{bare}"],
            CasePatternSyntax { Parts.Count: >= 2 } qualified => [string.Join(".", qualified.Parts)],
            _ => [],
        };
    }

    private static SyntaxNode? TargetNodeOf(SyntaxNode call) => SyntaxView.Of(call) switch
    {
        CallExpressionSyntax { Target: { } target } => target.Node,
        CasePayloadPatternSyntax { Target: { } target } => target.Node,
        BoundCasePatternSyntax { Case: { } inner } => inner.Node,
        _ => null,
    };

    /// <summary>Whether <paramref name="brace"/>, typed in
    /// <paramref name="retyped"/>, names the case <paramref name="analysis"/>
    /// resolved for <paramref name="call"/>, of the same instance, with no
    /// typing error inside it that the call did not have. A generic owner's
    /// literal infers the type arguments from its fields, not as the call
    /// does, so every typing error inside it is its own.</summary>
    private static bool Holds(ModuleAnalysis analysis, ModuleAnalysis retyped, SyntaxNode call, PayloadCase found, SyntaxView brace) =>
        NamesTheCase(analysis, retyped, call, found, brace)
        && AddsNoError(analysis, retyped, call, found, brace);

    private static bool HoldsOnSecondaryOverloads(
        ModuleAnalysis analysis, ModuleAnalysis retyped, SyntaxNode call, SyntaxView brace)
    {
        if (BraceParts(brace) is not { Head: { } head, TypeNode: { } typeNode, Assignments: var assignments })
            return false;
        var targetNode = TargetNodeOf(call);
        var beforeList = analysis.Facts.SecondaryFacts;
        var afterList = retyped.Facts.SecondaryFacts;
        var scope = retyped.VariantInjectionScope();
        var afterCaseName = RejectionForms.LastSegment(head);
        for (var i = 0; i < afterList.Count; i++)
        {
            var after = afterList[i];
            var before = i < beforeList.Count ? beforeList[i] : null;
            var beforeVariant = (targetNode is not null ? before?.SymbolOf(targetNode) as Binding.Symbol.Variant : null)
                ?? before?.SymbolOf(call) as Binding.Symbol.Variant;
            var afterOwner = after.TypeOf(typeNode);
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
                || member.Fields.Count != assignments.Count)
                return false;
            var fieldNames = new HashSet<string>(member.Fields.Select(f => f.Name), StringComparer.Ordinal);
            foreach (var assignment in assignments)
                if (assignment.Path.Count != 1 || !fieldNames.Contains(assignment.Path[0]))
                    return false;
        }
        return true;
    }

    /// <summary>The first half of <see cref="Holds"/>: the literal names the
    /// call's case, of the same instance.</summary>
    private static bool NamesTheCase(ModuleAnalysis analysis, ModuleAnalysis retyped, SyntaxNode call, PayloadCase found, SyntaxView brace) =>
        PayloadCases.For(retyped).Of(brace) is { } named
        && string.Equals(named.Union.DeclaringModule, found.Union.DeclaringModule, StringComparison.Ordinal)
        && string.Equals(named.Owner, found.Owner, StringComparison.Ordinal)
        && string.Equals(named.Variant.Name, found.Variant.Name, StringComparison.Ordinal)
        && SameInstance(found, analysis.Facts.TypeOf(call), retyped.Facts.TypeOf(brace))
        && HoldsOnSecondaryOverloads(analysis, retyped, call, brace);

    /// <summary>The second half of <see cref="Holds"/>: no typing error inside
    /// the literal that the call did not have.</summary>
    private static bool AddsNoError(
        ModuleAnalysis analysis, ModuleAnalysis retyped, SyntaxNode call, PayloadCase found, SyntaxView brace)
    {
        var before = found.Union.TypeParameters.Count > 0 ? new List<(string, string)>()
            : analysis.Facts.Diagnostics.Where(d => Within(d.Location, call)).Select(d => (d.Code, d.Message)).ToList();
        return retyped.Facts.Diagnostics.Where(d => Within(d.Location, brace.Node))
            .GroupBy(d => (d.Code, d.Message)).All(after => after.Count() <= before.Count(key => key == after.Key));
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
    private static bool Encloses(SyntaxNode outer, SyntaxNode inner) =>
        Within(inner.Location, outer)
        && (inner.EndLocation.Line, inner.EndLocation.Column).CompareTo((outer.EndLocation.Line, outer.EndLocation.Column)) <= 0
        && (inner.Location != outer.Location || inner.EndLocation != outer.EndLocation);

    private static bool Within(SourceLocation at, SyntaxNode node) =>
        (at.Line, at.Column).CompareTo((node.Location.Line, node.Location.Column)) >= 0
        && (at.Line, at.Column).CompareTo((node.EndLocation.Line, node.EndLocation.Column)) < 0;

    /// <summary>The record literal as the help shows it, printed from the
    /// head <see cref="Repairs"/> typed: a whole-case binder keeps its name,
    /// and a pattern prints as one.</summary>
    private static string Written(
        string head,
        PositionalSite site,
        Dictionary<SyntaxNode, string> binders,
        HashSet<SyntaxNode>? hidden)
    {
        var fields = string.Join(", ", site.Case.Variant.Fields.Select((field, index) =>
            $"{field.Name}: {Shown(BoundArg(site.Node, index)!)}"));
        var hasBinder = binders.TryGetValue(site.Call, out var binder);
        var header = hasBinder
            ? $"{head} {binder}"
            : head;
        var raw = $"{header} {{ {fields} }}";
        if (hidden is { Count: > 0 })
            return raw;
        return hasBinder || site.IsPattern
            ? Formatting.Formatter.FormatPattern(raw)
            : Formatting.Formatter.FormatExpression(raw);

        // The case and the field names stay: the message names them.
        string Shown(BoundNode value) =>
            hidden is not { Count: > 0 } ? FormatFieldValue(value, site.IsPattern)
            : Docs.DocHiddenSource.Hides(hidden, value.Syntax) ? Docs.DocRedaction.Placeholder
            : Docs.DocBoundSpelling.Format(value, hidden);

        static BoundNode? BoundArg(BoundNode node, int index) => node switch
        {
            BoundCall call when (uint)index < (uint)call.Arguments.Length => call.Arguments[index],
            BoundVariantPattern pattern when (uint)index < (uint)pattern.Payload.Length => pattern.Payload[index],
            _ => null,
        };
    }

    private static string FormatFieldValue(BoundNode value, bool isPattern)
    {
        var unwrapped = value is BoundExpr expr ? HirBinder.Unwrap(expr) : value;
        if (!unwrapped.Synthesized && unwrapped.Syntax is { } syntax)
            return isPattern
                ? Formatting.Formatter.FormatPatternNode(syntax)
                : Formatting.Formatter.FormatExpressionNode(syntax);
        if (isPattern && unwrapped is BoundComparisonPattern { Subject.WrittenName: "_" } leading)
        {
            var inner = HirBinder.Unwrap(leading.Operand);
            var operand = Docs.DocBoundSpelling.Format(inner);
            if (!inner.IsWrittenName
                && inner is not (BoundRecord or BoundMap or BoundIt or BoundLiteral { Kind: not LiteralKind.None }))
            {
                operand = $"({operand})";
            }
            return $"{leading.Operator} {operand}";
        }
        return Docs.DocBoundSpelling.Format(unwrapped);
    }

    /// <summary>Each positional case a whole-case binder names
    /// (<c>Rect rect(w, h)</c>), with its binder.</summary>
    private static Dictionary<SyntaxNode, string> WholeCaseBinders(BoundModule hir)
    {
        var binders = new Dictionary<SyntaxNode, string>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        foreach (var node in WalkNodes(hir))
            if (node is BoundAsPattern { Inner: BoundVariantPattern { Head: not null } inner } asPattern)
                binders[inner.Synthesized ? asPattern.Syntax : inner.Syntax] = asPattern.Name;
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
