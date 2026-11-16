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
    /// owning union/error name. <paramref name="Head"/>: the head the rewrite
    /// writes (<see cref="RemedyHead"/>), the written target where null;
    /// <paramref name="NoRemedy"/>: no spelling names the case, so the rewrite
    /// leaves the call.</summary>
    public sealed record Site(CallExpr Call, UnionVariant Variant, string OwnerName, string? Head = null, bool NoRemedy = false);

    /// <summary>The rules over <paramref name="module"/> alone or with the
    /// modules it imports, typed by an analysis of those modules.</summary>
    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules = null) =>
        Analyze(module, ModuleAnalysis.Build(module, [module, .. importedModules ?? []]));

    /// <param name="analysis">The analysis whose typed table resolves each
    /// construction's case (<see cref="PayloadCases"/>). It may type a
    /// rewrite of <paramref name="module"/>: the table is read by place.</param>
    internal static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var (expectationHeads, rejectionHeads) = ExpectationHeads(module);
        var cases = PayloadCases.For(analysis);
        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
            {
                if (node is not CallExpr call
                    || rejectionHeads.Contains(call)
                    || cases.Of(call) is not { } site
                    || site.Variant.Fields.Count < 2)
                    continue;
                yield return new Diagnostic(
                    DiagnosticCodes.PositionalVariantConstruction,
                    PositionalConstructionMessage(site.Owner, site.Variant, RemedyHead(call, site, module, analysis)),
                    DiagnosticSeverity.Error,
                    call.Location);
            }

        // A pattern over a type case is the typing pass's: a positional one
        // is refused there, and a record one reads the type's fields.
        var patterns = PatternNodes(module);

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
                if (node is not ConstructExpr ctor
                    || rejectionHeads.Contains(ctor)
                    || cases.Of(ctor) is not { } vr)
                    continue;
                // A type case holds a value of its type and declares no field
                // of its own (§3.5.3). A pattern reads the type's fields; a
                // construction builds the value first.
                if (UnionCases.TypeOf(vr.Variant) is not null)
                {
                    if (!patterns.Contains(ctor))
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            $"`{vr.Owner}.{vr.Variant.Name}` is a type case, which holds one value of type `{vr.Variant.Name}` "
                            + "and declares no field of its own; build that value and write it alone, "
                            + $"or as `{vr.Owner}.{vr.Variant.Name}(value)`",
                            DiagnosticSeverity.Error,
                            ctor.Location);
                    continue;
                }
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
    internal static string PositionalConstructionMessage(string owner, UnionVariant variant) =>
        PositionalConstructionMessage(owner, variant, variant.Name);

    /// <param name="remedyHead">The head the named remedy writes
    /// (<see cref="RemedyHead"/>); null where no spelling here names the case
    /// in braces, and the message names its fields instead.</param>
    internal static string PositionalConstructionMessage(string owner, UnionVariant variant, string? remedyHead)
    {
        var fieldList = string.Join(", ", variant.Fields.Select(f => $"{f.Name}: …"));
        var remedy = remedyHead is null
            ? $"by name, with its fields {string.Join(", ", variant.Fields.Select(f => f.Name))}; no brace spelling here "
                + $"reaches '{owner}', which no import names"
            : $"by name: '{remedyHead} {{ {fieldList} }}'";
        return $"Variant '{owner}.{variant.Name}' has {variant.Fields.Count} payload fields "
            + $"and must be written {remedy}, not positionally. "
            + "A positional payload can silently swap two same-typed fields (ADR-0013).";
    }

    /// <summary>
    /// The head a positional case's named remedy writes, so the brace names the
    /// case the binder resolved the call to; null where no spelling here does.
    /// <list type="bullet">
    ///   <item>A module or import qualifier reaches its module's owner
    ///   (<c>Right.Status.Pair</c>): the written target.</item>
    ///   <item>An owner whose name is visible here: the written
    ///   <c>Status.Pair</c>; for a bare call, <c>Status.Pair</c> where a brace
    ///   of the bare name would build a shape or an entity (§3.15) or another
    ///   visible union declares it, else the bare name.</item>
    ///   <item>An owner no import names (a brace of its name types nothing,
    ///   TRULIC2157, and a bare brace may build a record of that name): the
    ///   owner under the qualifier of the import of its module, else no
    ///   remedy.</item>
    /// </list>
    /// </summary>
    private static string? RemedyHead(CallExpr call, PayloadCase site, ModuleDecl module, ModuleAnalysis analysis)
    {
        var ownerVisible = analysis.BindType(TypeRef.Simple(site.Owner)) is { } named
            && analysis.VariantDomainOf(named, analysis.VariantInjectionScope()) is { } domain
            && domain.SameAs(site.Union);
        switch (call.Target)
        {
            case QualifiedIdentifierExpr written when written.Parts.Count > 2 || ownerVisible:
                return string.Join(".", written.Parts);
            case IdentifierExpr bare when ownerVisible:
                return analysis.ConstructType(TypeRef.Simple(bare.Name)) is not null
                       || analysis.RejectionDomains.Domains.Count(d => d.Declares(bare.Name)) > 1
                    ? $"{site.Owner}.{site.Variant.Name}"
                    : bare.Name;
        }
        return site.Union.DeclaringModule is { } declaring
               && module.Imports.FirstOrDefault(import => string.Equals(import.ModulePath, declaring, StringComparison.Ordinal))
                   is { } owning
            ? $"{owning.Alias ?? owning.ModulePath}.{site.Owner}.{site.Variant.Name}"
            : null;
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
    /// <see cref="FieldNameAnalyzer"/>'s path rule, <see cref="CollectSites"/>
    /// when <c>compile fix</c> has the system, and the emitter's construction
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
    ///   <item><see cref="CollectSites"/> with no system: there is no analysis;
    ///   it declines a bare call in a module that imports another, and a
    ///   module-qualified call.</item>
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
            _analysis.Typed.TypeOf(construct.Type) is { } owner
            && CaseOf(owner, RejectionForms.LastSegment(construct.Type.Name)) is { } found
            && UnionCases.TypeOf(found.Variant) is null
                ? found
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

    /// <summary>
    /// Collects every positional construction / destructure of a variant with
    /// two or more payload fields, in declaration order over the module, for
    /// the <c>compile fix</c> rewriter. Given the modules of the system, each
    /// call's case is the binder's (<see cref="PayloadCases"/> over an analysis
    /// of the module), so the rewrite writes that case's fields. Without them
    /// only the module's own unions are known, by name: a bare call in a module
    /// that imports another may name an imported case, and a module-qualified
    /// call names another module's, so both are left to their author.
    /// </summary>
    public static IReadOnlyList<Site> CollectSites(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? system = null)
    {
        var sites = new List<Site>();
        if (system is not null)
        {
            var analysis = ModuleAnalysis.Build(
                module, [module, .. system.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))]);
            var cases = PayloadCases.For(analysis);
            foreach (var root in RootNodes(module))
                foreach (var node in Descendants(root))
                    if (node is CallExpr call && cases.Of(call) is { Variant.Fields.Count: >= 2 } found)
                        sites.Add(RemedyHead(call, found, module, analysis) is { } head
                            ? new Site(call, found.Variant, found.Owner, head)
                            : new Site(call, found.Variant, found.Owner, NoRemedy: true));
            return sites;
        }
        var variants = BuildVariantIndex(module, null);
        // Names that a bare `Name(args)` call could resolve to instead of a
        // variant: functions and non-variant types (shapes/entities/aliases/
        // traits/unions/errors themselves). A bare name colliding with any of
        // these is a real call/construction, not a positional variant — flagging
        // it would false-positive and `compile fix` would destructively rewrite
        // valid code (only the qualified `E.Variant(...)` form is unambiguous).
        var shadowing = BuildShadowingNames(module, null);
        var imports = module.Imports.Any(i => !string.Equals(i.ModulePath, module.Name, StringComparison.Ordinal));
        foreach (var root in RootNodes(module))
        {
            foreach (var node in Descendants(root))
            {
                if (node is not CallExpr call || imports && call.Target is IdentifierExpr)
                    continue;
                var resolved = Resolve(call.Target, variants, shadowing, moduleQualified: false);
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
    /// answered by the same <see cref="Resolve(AstNode, VariantIndex, HashSet{string}, bool)"/>
    /// the <c>compile fix</c> sites use — qualified <c>Union.Variant(…)</c> resolves by owner;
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

    /// <param name="moduleQualified">Whether a module-qualified target
    /// (<c>R.Status.Pair</c>) resolves by its last two segments. The
    /// <c>compile fix</c> sites take only <c>Owner.Variant</c>: a name index
    /// cannot tell which module's <c>Status</c> a qualifier names, and a local
    /// namesake would give the rewrite its own field names.</param>
    private static VariantRef? Resolve(
        AstNode target, VariantIndex index, HashSet<string> shadowing, bool moduleQualified = true)
    {
        switch (target)
        {
            case QualifiedIdentifierExpr q when q.Parts.Count == 2 || moduleQualified && q.Parts.Count > 2:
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
