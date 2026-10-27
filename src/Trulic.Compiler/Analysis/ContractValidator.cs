using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Contract verification obligations:
/// - Every function with a body must have at least 1 happy-path verification,
///   scaled by complexity (TCC) — see <see cref="ComplexityAnalyzer"/>
/// - Each rejection kind used in a reject statement must have a verification demonstrating it
/// - Closed rejection set: reject statements can only use variants from the declared rejects type
/// - Dead contract members: warn if a rejection variant is declared but never used
/// - Every transition entry whose arrows carry a guard or `with` update must have
///   at least one happy-path verify, plus a rejection verify per declared check.
///   No TCC scaling — an arrow is structurally bounded.
/// - Every non-trivial projection `when` handler must be exercised by at least one
///   verify event sequence. A handler is trivial iff its body is exactly
///   <c>return state;</c>. No TCC scaling. A projection that declares a
///   <c>rejects</c> contract owes the function-shaped rejection obligations too,
///   and its rejection verify rows only credit the prefix of their event list
///   that the short-circuiting fold actually runs.
/// </summary>
public sealed class ContractValidator
{
    private readonly SymbolTable _symbols;
    private readonly List<Diagnostic> _diagnostics = new();

    /// <summary>
    /// The civil conversions the module carries, from the owner of that
    /// question (#797). A rejection an INTRINSIC produces owes a verify row
    /// exactly as one a <c>reject</c> statement produces does — the obligation
    /// is about what the function can return, not about which syntax produced
    /// it — and reading the sites from
    /// <see cref="TemporalRejectionSites"/> keeps this validator and the
    /// rejection call graph from disagreeing about which programs have one.
    /// </summary>
    private IReadOnlyDictionary<CallExpr, TemporalMembers.Member> _conversions =
        new Dictionary<CallExpr, TemporalMembers.Member>();

    /// <summary>The module's own functions, indexed for callee resolution —
    /// needed to decide whether a projection handler is reject-capable.</summary>
    private Dictionary<string, FunctionDecl> _moduleFunctions = new(StringComparer.Ordinal);

    /// <summary>The module's analysis, which resolves a <c>rejects</c>
    /// clause's channels and the landings a body makes (#751).</summary>
    private ModuleAnalysis? _analysis;

    public ContractValidator(SymbolTable symbols)
    {
        _symbols = symbols;
    }

    public IReadOnlyList<Diagnostic> Validate(ModuleDecl module) => Validate(module, [module]);

    /// <summary>
    /// <paramref name="allModules"/> types the receiver of a civil conversion,
    /// which decides whether a call site rejects at all.
    /// </summary>
    public IReadOnlyList<Diagnostic> Validate(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Validate(module, ModuleAnalysis.Build(module, allModules ?? [module]));

    internal IReadOnlyList<Diagnostic> Validate(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));

        _moduleFunctions = RejectionSites.IndexModuleFunctions(module);
        _conversions = TemporalRejectionSites.Collect(
            module, analysis).ByNode;
        _analysis = analysis;

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    ValidateFunction(func);
                    ValidateFulfills(func);
                    break;
                case TypeAliasDecl alias:
                    ValidateAliasVerify(alias, analysis);
                    break;
                case ShapeDecl shape when shape.Transitions is not null:
                    ValidateTransitions(shape.Name, shape.Transitions);
                    break;
                case EntityDecl entity when entity.Transitions is not null:
                    ValidateTransitions(entity.Name, entity.Transitions);
                    break;
                case UnionDecl union when union.Transitions is not null:
                    ValidateTransitions(union.Name, union.Transitions);
                    break;
                case ProjectionDecl projection:
                    ValidateProjection(projection);
                    break;
            }
        }

        return _diagnostics;
    }

    private void ValidateAliasVerify(TypeAliasDecl alias, ModuleAnalysis analysis)
    {
        foreach (var block in alias.VerifyBlocks)
        {
            if (block.Assertions.Count == 0)
                AddAliasVerifyError(
                    $"Verify block '{block.Name}' on type alias '{alias.Name}' must contain an assertion.",
                    block.Location);
            if (block.Fulfills.Count > 0)
                AddAliasVerifyError(
                    $"Type-alias verify block '{block.Name}' cannot declare `fulfills` targets.",
                    block.Location);

            foreach (var assertion in block.Assertions)
            {
                if (assertion.Inputs.Count != 1 || assertion.Inputs[0] is FieldAssignment)
                    AddAliasVerifyError(
                        $"A verify row on type alias '{alias.Name}' requires exactly one positional input of type '{alias.BaseType.Name}'.",
                        assertion.Location);
                else
                    ValidateAliasRowValue(
                        assertion.Inputs[0], alias, analysis, "input");

                var expected = assertion.Expected;
                var equality = expected.EqualityValue is not null
                    && expected.ComparisonOp == "=="
                    && expected.PatternItems is null
                    && expected.RejectsValue is null
                    && expected.EmitsValues is null
                    && expected.TaggedWith is null;
                var rejection = expected.RejectsValue is not null
                    && expected.EqualityValue is null
                    && expected.PatternItems is null
                    && expected.EmitsValues is null
                    && expected.TaggedWith is null;
                if (expected.RejectsValue is { } rejects
                    && RejectionForms.Resolve(rejects) is { HasPayload: true })
                {
                    AddAliasVerifyError(
                        $"A verify row on type alias '{alias.Name}' does not support rejection payload assertions.",
                        rejects.Location);
                    continue;
                }
                if (!equality && !rejection)
                    AddAliasVerifyError(
                        $"A verify row on type alias '{alias.Name}' supports only `==` and `rejects` expectations.",
                        expected.Location);
                else if (equality)
                    ValidateAliasRowValue(
                        expected.EqualityValue!, alias, analysis, "expected value");
            }
        }
    }

    private void ValidateAliasRowValue(
        AstNode value, TypeAliasDecl alias, ModuleAnalysis analysis, string position)
    {
        var emptyNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var emptyTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var actual = Binding.ExpressionTypes.Read(
            value, emptyNames, emptyTypes, boundTypes: null, analysis);
        var required = analysis.BindType(alias.BaseType);
        if (actual is null || required is null || analysis.ValueFitsSlot(actual, required))
            return;
        AddAliasVerifyError(
            $"The {position} of a verify row on type alias '{alias.Name}' has type "
            + $"'{actual.Type.Name}', but the alias requires its direct base type '{alias.BaseType.Name}'.",
            value.Location);
    }

    private void AddAliasVerifyError(string message, SourceLocation location) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TypeMismatch, message, DiagnosticSeverity.Error, location));

    /// <summary>
    /// Per-entry verify obligation for transitions. An entry is "non-trivial"
    /// if any of its arrows carries a <c>check</c> clause or a <c>with</c>
    /// update — only these introduce behavior that example-based verification
    /// can guard against drift. Pure arrows like <c>Draft =&gt; Submitted</c>
    /// are tautological and produce no obligation. No TCC scaling: a
    /// transition arrow is structurally bounded (a few checks plus one
    /// <c>with</c>), so a single happy-path verify per non-trivial entry
    /// plus one verify per declared rejection kind gives strong coverage
    /// without taxing CRUD-style lifecycles.
    /// </summary>
    private void ValidateTransitions(string declName, TransitionsBlock transitions)
    {
        var verifyIndex = BuildTransitionVerifyIndex(transitions);

        foreach (var entry in transitions.Entries)
        {
            // An inherited arrow (#744, Q5) carries the shape's own clauses
            // only: the union's are owed, and held, in the union's block.
            var hasGuard = entry.Arrows.Any(a => a.Checks.Count > 0);
            var hasWith = entry.Arrows.Any(a => a.WithUpdates.Count > 0);
            // A `when` chain (#744) chooses between arrows by data, so each
            // arrow is behavior a row must pin down.
            var chained = !Inherits(entry) && (TransitionChains.IsGuarded(entry) || entry.OtherwiseRejects is not null);
            if (!hasGuard && !hasWith && !chained)
                continue; // tautological — no obligation

            var tally = verifyIndex.TryGetValue(entry.Name, out var v) ? v : new VerifyTally();

            if (chained)
            {
                // One row per arrow with a distinct target: a row whose result
                // is the arrow's target state. `unchanged` ends where it began,
                // so an `unchanged` arrow from several states owes a row ending
                // in each of them its arms can take.
                var owed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var arrow in entry.Arrows)
                {
                    if (TransitionChains.Shadowed(entry, arrow))
                        continue;
                    var ends = arrow.TargetVariant is { } target
                        ? ExtractVariantName(target) is { } name ? [name] : []
                        : arrow.SourceVariants.Where(source => !TransitionChains.ArmShadowed(entry, arrow, source)).ToList();
                    foreach (var end in ends)
                    {
                        if (tally.Targets.Contains(end) || !owed.Add(end))
                            continue;
                        _diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.MissingHappyPathVerification,
                            $"Transition '{declName}.{entry.Name}' has no verify row that ends in '{end}': " +
                                "a guarded transition owes a row for each arrow with a distinct target",
                            DiagnosticSeverity.Error,
                            arrow.Location)
                        {
                            Help = $"add a row whose result is '{end}' for inputs that take this arrow",
                        });
                    }
                }
            }
            else if (tally.HappyPathCount == 0)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingHappyPathVerification,
                    $"Transition '{declName}.{entry.Name}' has guard or with-update logic but no happy-path verification",
                    DiagnosticSeverity.Error,
                    entry.Location));
            }

            foreach (var (variant, rejectsLocation) in CollectArrowRejectionVariants(entry))
            {
                if (!tally.Rejections.Contains(variant))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.MissingRejectionVerification,
                        $"Rejection '{variant}' is declared on transition '{declName}.{entry.Name}' but has no verification",
                        DiagnosticSeverity.Error,
                        rejectsLocation));
                }
            }
        }
    }

    /// <summary>
    /// Single pass over a transitions block's verify assertions, indexed by
    /// transition name. Avoids re-scanning per entry (O(entries × assertions)
    /// becomes O(entries) + O(assertions)). Uses <see cref="ExtractVariantName"/>
    /// for the call target so qualified call expressions (e.g.
    /// <c>QualifiedIdentifierExpr</c>) are handled the same as plain identifiers.
    /// </summary>
    private static Dictionary<string, VerifyTally> BuildTransitionVerifyIndex(TransitionsBlock transitions)
    {
        var index = new Dictionary<string, VerifyTally>();
        foreach (var verify in transitions.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                if (assertion.Inputs.Count == 0 || assertion.Inputs[0] is not CallExpr call)
                    continue;
                var transitionName = ExtractVariantName(call.Target);
                if (transitionName is null)
                    continue;

                if (!index.TryGetValue(transitionName, out var tally))
                {
                    tally = new VerifyTally();
                    index[transitionName] = tally;
                }

                if (assertion.Expected.RejectsValue is not null)
                {
                    var variantName = ExtractVariantName(assertion.Expected.RejectsValue);
                    if (variantName is not null)
                        tally.Rejections.Add(variantName);
                }
                else
                {
                    tally.HappyPathCount++;
                    if (RowTarget(assertion.Expected, transitions.TargetField) is { } target)
                        tally.Targets.Add(target);
                }
            }
        }
        return index;
    }

    /// <summary>
    /// Tally of verify assertions targeting one transition entry: happy-path
    /// count and the set of rejection variants that were verified.
    /// </summary>
    private sealed class VerifyTally
    {
        public int HappyPathCount;
        public readonly HashSet<string> Rejections = new();

        /// <summary>The states the happy-path rows end in, where a row names one.</summary>
        public readonly HashSet<string> Targets = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// The state a happy-path transition row ends in: the result itself on a
    /// union block (<c>Fail(Candidate, Permanent, 1) is NeedsManualDeletion</c>),
    /// or the governed field's value in a shape row's pattern
    /// (<c>is { Status: Paid }</c>), or the governed field a shape row's
    /// record literal or <c>with</c> sets (<c>== Door { Status: Locked, … }</c>,
    /// <c>== d with { Status: Shut }</c>); a <c>with</c> that leaves the field
    /// alone ends where its base does. Null when the row names no state.
    /// </summary>
    private static string? RowTarget(VerifyExpectation expected, string? targetField)
    {
        if (expected.EqualityValue is { } value)
            return targetField is null ? ExtractVariantName(value) : GovernedState(value, targetField);
        if (targetField is null || expected.PatternItems is null)
            return null;
        foreach (var item in expected.PatternItems)
            if (item.Field is { Path: [var field], Value: var fieldValue } && field == targetField)
                return ExtractVariantName(fieldValue);
        return null;
    }

    /// <summary>The state a record literal or <c>with</c> sets the governed field to.</summary>
    private static string? GovernedState(AstNode value, string targetField)
    {
        var assignments = value switch
        {
            ConstructExpr construct => construct.Assignments,
            WithExpr with => with.Assignments.OfType<FieldAssignment>(),
            _ => [],
        };
        if (assignments.FirstOrDefault(a => a.Path is [var set] && set == targetField) is { } assignment)
            return ExtractVariantName(assignment.Value);
        return value is WithExpr { Base: var inner } ? GovernedState(inner, targetField) : null;
    }

    /// <summary>True for a transition a decorating block takes from its field's union (#744, Q5).</summary>
    private static bool Inherits(TransitionEntry entry) => entry.Arrows.Any(arrow => arrow.Inherited);

    /// <summary>
    /// Collects rejection variants declared by <c>check ... rejects ...</c> clauses
    /// across the entry's arrows, paired with the source location of the
    /// <c>rejects</c> expression so each diagnostic points at the clause it
    /// names (helpful when an entry has multiple checks). When the same variant
    /// is declared on multiple arrows, the first location wins.
    /// </summary>
    private static IEnumerable<(string Variant, SourceLocation Location)> CollectArrowRejectionVariants(TransitionEntry entry)
    {
        var seen = new HashSet<string>();
        foreach (var arrow in entry.Arrows)
        {
            foreach (var check in arrow.Checks)
            {
                var name = ExtractVariantName(check.RejectsExpr);
                if (name is not null && seen.Add(name))
                    yield return (name, check.RejectsExpr.Location);
            }
        }
        // A chain that falls through to `otherwise` (#744) can reject.
        if (!Inherits(entry) && entry.OtherwiseRejects is { } otherwise
            && TransitionChains.OpenSources(entry).Count > 0
            && ExtractVariantName(otherwise) is { } fallthrough
            && seen.Add(fallthrough))
        {
            yield return (fallthrough, otherwise.Location);
        }
    }

    /// <summary>
    /// Per-handler verify obligation for projections. A <c>when</c> handler is
    /// "non-trivial" if its body does anything beyond <c>return state;</c> — a
    /// pass-through has no behavior to drift against. Each non-trivial handler
    /// must be exercised by at least one verify event sequence (a list whose
    /// elements include an event of the handler's variant). No TCC scaling — a
    /// single-event reducer step is structurally bounded.
    /// <para>
    /// A projection that declares a <c>rejects</c> contract (#370) additionally
    /// owes the same three rejection obligations a function does: every variant
    /// a handler produces needs a rejection verify row (TRULIC3002), a rejected
    /// variant must belong to the declared union (TRULIC3004), and a declared
    /// variant no handler produces is a dead contract member (TRULIC3003).
    /// </para>
    /// </summary>
    private void ValidateProjection(ProjectionDecl projection)
    {
        if (projection.Handlers.Count == 0)
            return;

        var (verifiedVariants, verifiedRejections) =
            CollectProjectionVerifyTally(projection, RejectCapableVariants(projection));

        foreach (var handler in projection.Handlers)
        {
            if (IsTrivialPassthrough(handler.Body))
                continue;

            if (!verifiedVariants.Contains(handler.EventVariantName))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingHappyPathVerification,
                    $"Projection '{projection.Name}' handler for '{handler.EventVariantName}' has non-trivial body but no verify case exercises it",
                    DiagnosticSeverity.Error,
                    handler.Location));
            }
        }

        if (projection.Rejects is null)
            return;

        var rejectsTypeName = projection.Rejects.Name;
        var declaredVariants = GetErrorVariants(rejectsTypeName);
        var uses = new List<RejectionUse>();
        foreach (var handler in projection.Handlers)
        {
            uses.AddRange(CollectRejectionUses(handler.Body));
            uses.AddRange(ConversionRejectionUses(handler.Body));
        }
        uses.AddRange(ConversionRejectionUses(projection.InitBlock));
        var usedVariants = new HashSet<string>(uses.Select(u => u.Variant), StringComparer.Ordinal);

        // Obligation: each rejection a handler can produce owes a verify row.
        foreach (var used in usedVariants)
        {
            if (!verifiedRejections.Contains(used))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingRejectionVerification,
                    $"Rejection '{used}' is used in projection '{projection.Name}' but has no verification",
                    DiagnosticSeverity.Error,
                    projection.Location));
            }
        }

        // Obligation: closed rejection set.
        ValidateClosedRejectionSet(
            uses, rejectsTypeName, declaredVariants,
            $"projection '{projection.Name}'", projection.Location);

        if (declaredVariants is null)
            return;

        // Obligation: dead contract members.
        foreach (var declared in declaredVariants)
        {
            if (!usedVariants.Contains(declared))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DeadContractMember,
                    $"Rejection variant '{declared}' is declared in '{rejectsTypeName}' but never used in projection '{projection.Name}'",
                    DiagnosticSeverity.Warning,
                    projection.Location));
            }
        }
    }

    /// <summary>
    /// A trivial pass-through handler body is exactly <c>return state;</c> with
    /// no preceding statements and no trailing expression — pattern-matching
    /// stricter than "any body returning state" because anything else
    /// (intermediate <c>let</c>s, conditional state, even an inline
    /// <c>state with { ... }</c> update) is real logic that benefits from a
    /// verify.
    /// </summary>
    private static bool IsTrivialPassthrough(Block body)
    {
        if (body.TrailingExpr is not null) return false;
        if (body.Statements.Count != 1) return false;
        return body.Statements[0] is ReturnStatement { Value: IdentifierExpr { Name: "state" } };
    }

    /// <summary>
    /// Single pass over a projection's verify rows, yielding the event-variant
    /// names any row's event list actually exercises and the rejection variants
    /// any row expects.
    /// <para>
    /// How much of an event list a row proves depends on whether it rejects.
    /// A non-rejecting (<c>is</c>) row folds to completion, so every event in
    /// its list runs and every handler it names is exercised. A <c>rejects</c>
    /// row does not: the emitted <c>Replay</c> returns the first error verbatim
    /// and never applies the remaining events. Such a row therefore credits
    /// only the prefix of its list up to <em>and including</em> the first event
    /// whose handler is reject-capable — events dispatched to handlers that
    /// cannot reject are guaranteed to run, and the first reject-capable
    /// handler is guaranteed to be reached, but nothing after it is. Appending
    /// a provably-dead event to a rejection row must not discharge that
    /// handler's TRULIC3001.
    /// </para>
    /// <para>
    /// Reject-capability comes from <see cref="RejectionSites.IsRejectCapable"/>
    /// — the same determination that drives TRULIC2095 — so the coverage rule
    /// and the contract rule can never disagree. An event literal whose variant
    /// cannot be read is credited to nothing and truncates nothing.
    /// </para>
    /// </summary>
    private static (HashSet<string> Events, HashSet<string> Rejections)
        CollectProjectionVerifyTally(ProjectionDecl projection, HashSet<string> rejectCapableVariants)
    {
        var variants = new HashSet<string>(StringComparer.Ordinal);
        var rejections = new HashSet<string>(StringComparer.Ordinal);
        foreach (var verify in projection.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                var shortCircuits = assertion.Expected.RejectsValue is not null;
                if (shortCircuits)
                {
                    var rejected = ExtractVariantName(assertion.Expected.RejectsValue!);
                    if (rejected is not null)
                        rejections.Add(rejected);
                }

                if (assertion.Inputs.Count == 0 || assertion.Inputs[0] is not ListExpr eventList)
                    continue;
                foreach (var evt in eventList.Elements)
                {
                    var name = ExtractEventVariantName(evt);
                    if (name is null)
                        continue;
                    variants.Add(name);
                    if (shortCircuits && rejectCapableVariants.Contains(name))
                        break; // the fold stops here — the rest is dead
                }
            }
        }
        return (variants, rejections);
    }

    /// <summary>
    /// The event variants whose handler can reject, so a rejection verify row
    /// knows where its fold stops. Empty without a contract: a projection with
    /// no <c>rejects</c> clause is total, and any reject-capable handler in it
    /// is already TRULIC2095.
    /// </summary>
    private HashSet<string> RejectCapableVariants(ProjectionDecl projection)
    {
        var capable = new HashSet<string>(StringComparer.Ordinal);
        if (projection.Rejects is null)
            return capable;

        foreach (var handler in projection.Handlers)
        {
            if (RejectionSites.IsRejectCapable(handler.Body, ResolveCallee, _conversions))
                capable.Add(handler.EventVariantName);
        }
        return capable;
    }

    private FunctionDecl? ResolveCallee(string? qualifier, string name) =>
        RejectionSites.ResolveCallee(qualifier, name, _symbols, _moduleFunctions);

    /// <summary>
    /// The variant an event literal spells, for the HANDLER TALLY: which
    /// handlers a verify row exercises, and therefore which of them still owe a
    /// row (<see cref="DiagnosticCodes.MissingHappyPathVerification"/>). The
    /// tally has no slot, so it credits only a spelling that carries its own
    /// type — <see cref="RejectionForms.QualifiedVariantOf"/> states which
    /// those are, and why.
    /// </summary>
    private static string? ExtractEventVariantName(AstNode node) =>
        RejectionForms.QualifiedVariantOf(node);

    private void ValidateFulfills(FunctionDecl func)
    {
        // v0.4: fulfills on function without verify blocks
        if (func.Fulfills.Count > 0 && func.VerifyBlocks.Count == 0)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FulfillsWithoutVerify,
                $"Function '{func.Name}' has fulfills references but no verify blocks",
                DiagnosticSeverity.Warning,
                func.Location));
        }
    }

    /// <summary>
    /// The obligation map of every function with a body in
    /// <paramref name="module"/> (#204), counted exactly as the obligations
    /// below judge them: happy-path rows against the TCC-scaled requirement,
    /// and the rejection kinds the function can produce against those a row
    /// demonstrates. <paramref name="allModules"/> types the receiver of a
    /// civil conversion, as for <see cref="Validate(ModuleDecl, IReadOnlyList{ModuleDecl})"/>.
    /// The list holds one entry for each function with a body, in declaration
    /// order, so two functions with one name (TRULIC2003) get one entry each.
    /// Where the module set cannot decide the trace count
    /// (<see cref="ComplexityAnalyzer.RequiredTracesAreDetermined"/>), the
    /// requirement is one row, the only happy-path obligation the diagnostics
    /// keep then.
    /// </summary>
    public static IReadOnlyList<FunctionObligations> ObligationsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        var functions = module.Declarations.OfType<FunctionDecl>().Where(f => f.Body is not null).ToList();
        if (functions.Count == 0) return [];
        var analysis = ModuleAnalysis.Build(module, allModules ?? [module]);
        var conversions = TemporalRejectionSites.Collect(module, analysis).ByNode;
        return functions.Select(func =>
        {
            var (happyPathCount, verifiedRejections) = TallyRows(func);
            var required = ComplexityAnalyzer.RequiredTracesAreDetermined(func) ? ComplexityAnalyzer.RequiredDistinctTraces(func) : 1;
            // A clause that lists channels counts kinds, a landing's included (#751).
            if (ChannelObligationsOf(func, analysis, conversions) is { } judged)
            {
                var raised = judged.Raised.OrderBy(k => k.Spelling, StringComparer.Ordinal).ToList();
                return new FunctionObligations(
                    func.Name,
                    happyPathCount,
                    required,
                    raised.Select(k => k.Spelling).ToList(),
                    raised.Where(k => !judged.Demonstrated.Any(d => d.SameAs(k))).Select(k => k.Spelling).ToList());
            }
            var used = func.Rejects is null
                ? []
                : RejectionUsesOf(func, conversions).Select(u => u.Variant)
                    .Distinct(StringComparer.Ordinal).OrderBy(v => v, StringComparer.Ordinal).ToList();
            return new FunctionObligations(
                func.Name,
                happyPathCount,
                ComplexityAnalyzer.RequiredTracesAreDetermined(func) ? ComplexityAnalyzer.RequiredDistinctTraces(func) : 1,
                used,
                used.Where(v => !verifiedRejections.Contains(v)).ToList());
        }).ToList();
    }

    /// <summary>The happy-path rows of a function's verify blocks, and the
    /// rejection variants its rows demonstrate.</summary>
    private static (int HappyPaths, HashSet<string> Demonstrated) TallyRows(FunctionDecl func)
    {
        var happyPathCount = 0;
        var verifiedRejections = new HashSet<string>(StringComparer.Ordinal);

        foreach (var verify in func.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                if (assertion.Expected.RejectsValue is not null)
                {
                    var variantName = ExtractVariantName(assertion.Expected.RejectsValue);
                    if (variantName is not null)
                        verifiedRejections.Add(variantName);
                }
                else
                {
                    // No rejects expectation means this is a happy-path assertion
                    happyPathCount++;
                }
            }
        }
        return (happyPathCount, verifiedRejections);
    }

    /// <summary>
    /// The rejections a function can produce: reject statements in the body,
    /// check clauses — `check ... rejects V` constructs V through the emitted
    /// guard, so V is producible (and still owes a rejection verify row) — and
    /// civil conversions no match handles.
    /// </summary>
    private static List<RejectionUse> RejectionUsesOf(
        FunctionDecl func, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        var uses = func.Body is not null
            ? CollectRejectionUses(func.Body)
            : new List<RejectionUse>();
        foreach (var check in func.Checks)
        {
            var checkUse = DescribeRejectionUse(check.RejectsExpr, check.RejectsExpr.Location);
            if (checkUse is not null)
                uses.Add(checkUse.Value);
        }
        uses.AddRange(ConversionRejectionUses(func.Body, conversions));
        return uses;
    }

    private void ValidateFunction(FunctionDecl func)
    {
        var (happyPathCount, verifiedRejections) = TallyRows(func);

        // Obligation 1: every function with a body needs happy-path
        // verification — a verify block is what guards it against drift.
        // The judgement is dogfooded Trulic (ObligationPolicy.JudgeHappyPaths,
        // ADR-0018): no rows at all, or fewer rows than the TCC-scaled
        // distinct-trace requirement (#42). The row-count check here is the
        // *necessary precondition* — N distinct execution traces require at
        // least N verify rows. The runtime complement (CheckDistinctTraceCoverage
        // in VerifyRunner) walks the actually-recorded trace hashes after
        // execution and emits TRULIC3005 when distinct traces fall short,
        // catching the case where enough rows exist but they all exercise
        // the same branch.
        // The policy is asked UNCONDITIONALLY, and only the reaction that reads
        // the count is gated. `JudgeHappyPaths` returns `MissingHappyPath` from
        // `happyPaths == 0` before it looks at `required`, so that outcome is
        // determined however unresolvable the count is — and "this function has
        // no happy-path verification at all" is the obligation most worth
        // keeping in an editor holding a partial import set, which is precisely
        // the state that makes the count unresolvable. Gating the whole switch
        // silenced it there.
        //
        // Hoisting a `happyPathCount == 0` test up here instead would restate
        // the policy's first branch in C#, outside the dogfooded module that
        // owns it, and fork the moment that branch moved (ADR-0018).
        //
        // `requiredDistinctTraces` is therefore computed even when it is not
        // determined, and may be any number: on the path that survives the gate
        // the policy does not consult it. Its consumer is the one case below.
        if (func.Body is not null)
        {
            var countIsDetermined = ComplexityAnalyzer.RequiredTracesAreDetermined(func);
            var requiredDistinctTraces = ComplexityAnalyzer.RequiredDistinctTraces(func);
            switch (ObligationPolicy.ObligationPolicyFunctions.JudgeHappyPaths(happyPathCount, requiredDistinctTraces))
            {
                case ObligationPolicy.TraceObligation.Variants.MissingHappyPath:
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.MissingHappyPathVerification,
                        $"Function '{func.Name}' has no happy-path verification",
                        DiagnosticSeverity.Error,
                        func.Location));
                    break;

                // The count-dependent judgment, and the only one the decline
                // applies to: the requirement is arm-derived, and a module set
                // that left a match subject's Boolean typing unresolved counts
                // arms codegen drops. Inert in a full compilation, where every
                // subject the rewrite can type IS typed. The runtime complement
                // (`TraceCoverageChecker`) gates its whole body for the same
                // reason and needs no such split — it emits this diagnostic and
                // no other, and only for functions that already have rows.
                case ObligationPolicy.TraceObligation.Variants.InsufficientTraces insufficient
                    when countIsDetermined:
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InsufficientHappyPathDistinctTraces,
                        $"Function '{func.Name}' requires {insufficient.Required} distinct happy-path execution trace(s) (TCC-scaled) but has only {happyPathCount} verify row(s); add row(s) exercising different paths",
                        DiagnosticSeverity.Error,
                        func.Location));
                    break;
            }
        }

        // The remaining obligations are specific to the rejection contract.
        if (func.Rejects is null)
            return;

        if (_analysis is not null && ChannelObligationsOf(func, _analysis, _conversions) is { } judged)
        {
            ValidateChannels(func, judged);
            return;
        }

        var rejectsTypeName = func.Rejects.Name;

        // Collect declared rejection variants from the error type
        var declaredVariants = GetErrorVariants(rejectsTypeName);

        var uses = RejectionUsesOf(func, _conversions);
        var usedVariants = new HashSet<string>(uses.Select(u => u.Variant), StringComparer.Ordinal);

        // Obligation 2: each rejection kind used must have a verification
        foreach (var used in usedVariants)
        {
            if (!verifiedRejections.Contains(used))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingRejectionVerification,
                    $"Rejection '{used}' is used in function '{func.Name}' but has no verification",
                    DiagnosticSeverity.Error,
                    func.Location));
            }
        }

        // Obligation 3: closed rejection set
        ValidateClosedRejectionSet(
            uses, rejectsTypeName, declaredVariants,
            $"function '{func.Name}'", func.Location);

        if (declaredVariants is not null)
        {
            // Obligation 4: dead contract members
            foreach (var declared in declaredVariants)
            {
                if (!usedVariants.Contains(declared))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DeadContractMember,
                        $"Rejection variant '{declared}' is declared in '{rejectsTypeName}' but never used in function '{func.Name}'",
                        DiagnosticSeverity.Warning,
                        func.Location));
                }
            }
        }
    }

    /// <summary>
    /// The rejection contract of a function whose clause lists channels
    /// (#751), judged per kind: what the body raises (reject statements,
    /// checks, civil conversions and landings), what its callees hand on,
    /// what a row demonstrates, and each raise the clause does not carry.
    /// </summary>
    private sealed record ChannelObligations(
        ChannelSet Channels,
        IReadOnlyList<RejectionKind> Raised,
        IReadOnlyList<RejectionKind> HandedOn,
        IReadOnlyList<RejectionKind> Demonstrated,
        IReadOnlyList<(string Spelled, SourceLocation At)> Outside,
        IReadOnlyList<(string Spelled, IReadOnlyList<RejectionKind> Candidates, SourceLocation At)> Ambiguous);

    /// <summary>
    /// The channel judgement of <paramref name="func"/>, or null where its
    /// clause takes the single-error path: a clause that does not resolve, or
    /// that names one whole error no landing in the body rejects on.
    /// </summary>
    private static ChannelObligations? ChannelObligationsOf(
        FunctionDecl func, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        if (func.Rejects is null)
            return null;
        var index = analysis.RejectionDomains;
        var channels = RejectionChannels.Of(func, index);
        if (channels.HasProblem || channels.Groups.Count == 0)
            return null;
        var landed = LandingSites.InFunction(func, analysis)
            .SelectMany(landing => RejectionChannels.AcceptedAt(channels, landing.Alias, landing.Declaring, analysis))
            .ToList();
        var listsChannels = channels.Groups.Count > 1
            || channels.Entries.Any(entry => entry.Member is not null || entry.Group is { IsAliasRejection: true });
        // A single whole-error clause keeps the single-error path because its
        // diagnostics name the bare member, the wording that clause has always
        // had and its pinned tests and generated docs carry; the channel path
        // names the owner.
        if (!listsChannels && landed.Count == 0)
            return null;

        var raised = new List<RejectionKind>();
        var outside = new List<(string, SourceLocation)>();
        var ambiguous = new List<(string, IReadOnlyList<RejectionKind>, SourceLocation)>();
        foreach (var use in RejectionUsesOf(func, conversions))
        {
            if (KindIn(channels, use.Variant, use.Union, index) is { } kind)
                AddKind(raised, kind);
            else if (use.Union is null && channels.KindsNamed(use.Variant) is { Count: > 1 } candidates)
                ambiguous.Add((use.Variant, candidates, use.Location));
            else
                outside.Add((use.Union is null ? use.Variant : $"{use.Union}.{use.Variant}", use.Location));
        }
        foreach (var kind in landed)
            AddKind(raised, kind);

        var handedOn = new List<RejectionKind>();
        foreach (var site in RejectionSites.Unhandled(func.Body, conversions).Calls)
        {
            if (analysis.Typed.SymbolOf(site.Call.Target) is not Binding.Symbol.Declaration declaration
                || analysis.ModuleNamed(declaration.Module) is not { } calleeModule
                || calleeModule.Declarations.OfType<FunctionDecl>()
                    .FirstOrDefault(f => string.Equals(f.Name, declaration.Name, StringComparison.Ordinal)) is not { } callee
                || ExternContracts.GetEffectiveRejects(callee) is null)
                continue;
            var calleeIndex = ReferenceEquals(calleeModule, analysis.Module)
                ? index
                : VariantDomains.BuildIndex(calleeModule, analysis.VisibleModules.ToList());
            foreach (var kind in RejectionChannels.Of(callee, calleeIndex).Kinds)
                if (channels.Kinds.FirstOrDefault(k => k.SameAs(kind)) is { } carried)
                    AddKind(handedOn, carried);
        }

        var demonstrated = new List<RejectionKind>();
        foreach (var verify in func.VerifyBlocks)
            foreach (var assertion in verify.Assertions)
            {
                if (assertion.Expected.RejectsValue is not { } value
                    || RejectionForms.Resolve(value) is not { } form)
                    continue;
                if (KindIn(channels, form.Variant, form.Owner, index) is { } shown)
                    AddKind(demonstrated, shown);
                else if (form.Owner is null && channels.KindsNamed(form.Variant) is { Count: > 1 } candidates)
                    ambiguous.Add((form.Variant, candidates, value.Location));
            }

        return new ChannelObligations(channels, raised, handedOn, demonstrated, outside, ambiguous);

        static void AddKind(List<RejectionKind> into, RejectionKind kind)
        {
            if (!into.Any(k => k.SameAs(kind)))
                into.Add(kind);
        }
    }

    /// <summary>The kind of <paramref name="channels"/> a written rejection
    /// names: a bare name when exactly one carried kind has it, a qualified one
    /// when its owner is a carried owner. Null for any other.</summary>
    private static RejectionKind? KindIn(
        ChannelSet channels, string variant, string? owner, VariantDomainIndex index)
    {
        if (owner is null)
        {
            var named = channels.KindsNamed(variant);
            return named.Count == 1 ? named[0] : null;
        }
        if (RejectionForms.ErrorDomainFor(RejectionForms.LastSegment(owner), index) is not { } written)
            return null;
        return channels.Kinds.FirstOrDefault(k => k.Group.SameAs(written)
            && string.Equals(k.Variant.Name, variant, StringComparison.Ordinal));
    }

    /// <summary>
    /// The rejection obligations over channels (#751): a raised kind owes a
    /// row (TRULIC3002), a raise the clause does not carry breaks the closed
    /// set (TRULIC3004), and a carried kind nothing raises or hands on is
    /// dead (TRULIC3003), an alias's own rejection included.
    /// </summary>
    private void ValidateChannels(FunctionDecl func, ChannelObligations judged)
    {
        var clause = judged.Channels.Spelling;
        foreach (var kind in judged.Raised)
        {
            if (!judged.Demonstrated.Any(k => k.SameAs(kind)))
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingRejectionVerification,
                    $"Rejection '{kind.Spelling}' is used in function '{func.Name}' but has no verification",
                    DiagnosticSeverity.Error,
                    func.Location));
        }
        // A bare name two carried owners declare names neither (TRULIC2170).
        foreach (var (spelled, candidates, at) in judged.Ambiguous)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AmbiguousRejection,
                $"Rejection '{spelled}' in function '{func.Name}' is a rejection of "
                + string.Join(" and ", candidates.Select(c => $"'{c.Group.Name}'"))
                + $", which `rejects {clause}` each carries. Name the owner the rejection belongs to.",
                DiagnosticSeverity.Error,
                at)
            {
                Help = "Write " + string.Join(" or ", candidates.Select(c => $"{c.Group.Name}.{spelled}")) + ".",
            });
        }
        foreach (var (spelled, at) in judged.Outside)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection '{spelled}' is not one of `rejects {clause}` in function '{func.Name}'",
                DiagnosticSeverity.Error,
                at));
        }
        foreach (var kind in judged.Channels.Kinds)
        {
            if (!judged.Raised.Any(k => k.SameAs(kind)) && !judged.HandedOn.Any(k => k.SameAs(kind)))
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DeadContractMember,
                    $"Rejection '{kind.Spelling}' is declared in `rejects {clause}` but never used in function '{func.Name}'",
                    DiagnosticSeverity.Warning,
                    func.Location));
        }
    }

    /// <summary>
    /// The rejections a civil conversion under <paramref name="root"/> can
    /// produce — one per KIND per site no <c>match</c> handles
    /// (<see cref="RejectionSites.Unhandled"/>), written against the union the
    /// conversion declares, so the closed-set check and the obligation counter
    /// read them exactly as they read a written <c>reject</c>.
    /// </summary>
    private IEnumerable<RejectionUse> ConversionRejectionUses(AstNode? root) =>
        ConversionRejectionUses(root, _conversions);

    private static IEnumerable<RejectionUse> ConversionRejectionUses(
        AstNode? root, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        foreach (var (call, member) in RejectionSites.Unhandled(root, conversions).Conversions)
            foreach (var kind in TemporalMembers.RejectionKindsOf(member.Receiver, member.Name))
                yield return new RejectionUse(kind, member.Rejects, call.Location);
    }

    /// <summary>Get the set of variant names from an error declaration, or null if not found.</summary>
    private HashSet<string>? GetErrorVariants(string errorTypeName)
    {
        var entry = _symbols.ResolveType(errorTypeName);
        if (entry?.Declaration is ErrorDecl errorDecl)
            return ExternContracts.GetEffectiveErrorVariantNames(
                errorTypeName,
                errorDecl.Variants,
                _symbols.AllFunctions
                    .Where(f => f.Declaration is FunctionDecl)
                    .Select(f => (FunctionDecl)f.Declaration));

        // A fixed built-in error union carries its variants in the runtime type
        // that declares them, so there is no `ErrorDecl` to read (#797).
        if (VariantDomains.IsBuiltInErrorName(errorTypeName))
            return [.. VariantDomains.BuiltInErrorVariantNames(errorTypeName)];

        if (string.Equals(errorTypeName, "ExternFault", StringComparison.Ordinal))
            return ExternContracts.GetEffectiveErrorVariantNames(
                errorTypeName,
                [],
                _symbols.AllFunctions
                    .Where(f => f.Declaration is FunctionDecl)
                    .Select(f => (FunctionDecl)f.Declaration));

        return null;
    }

    /// <summary>
    /// One rejection the code can produce: the bare variant name, the union it
    /// was written against (<c>null</c> when written bare, e.g. an
    /// <c>ExternFault</c> alias), and where it was written.
    /// </summary>
    private readonly record struct RejectionUse(string Variant, string? Union, SourceLocation Location);

    /// <summary>
    /// Every <c>reject</c> statement under a body, found via the shared
    /// <see cref="AstWalk.Children"/> surface so a reject nested in any
    /// expression or statement form is reached (a hand-enumerated walk silently
    /// missed whole node kinds — the #468 traversal-hole class).
    /// </summary>
    private static List<RejectionUse> CollectRejectionUses(AstNode root)
    {
        var uses = new List<RejectionUse>();
        Collect(root);
        return uses;

        void Collect(AstNode node)
        {
            if (node is RejectStatement reject
                && DescribeRejectionUse(reject.Error, reject.Location) is { } use)
            {
                uses.Add(use);
            }
            foreach (var child in AstWalk.Children(node))
                Collect(child);
        }
    }

    /// <summary>
    /// Splits a written rejection value into its variant and the union it names.
    /// <c>E2.Boom</c> and <c>E2.Boom { ... }</c> both yield <c>("Boom", "E2")</c>;
    /// a bare <c>Boom</c> yields a null union.
    /// <para>
    /// It reads <c>ResolveNamed</c>, which answers for a chained application
    /// too. Which union a <c>reject</c> names is decidable whether or not the
    /// application is well formed, and it is the defect worth reporting first:
    /// dropping the use lets a member of another union past the closed-set rule
    /// entirely.
    /// </para>
    /// </summary>
    private static RejectionUse? DescribeRejectionUse(AstNode error, SourceLocation location) =>
        RejectionForms.ResolveNamed(error) is { } form
            ? new RejectionUse(form.Variant, form.Owner, location)
            : null;

    /// <summary>
    /// The closed rejection set: a <c>reject</c> may only produce a variant of
    /// the declared union. The comparison is on the RESOLVED owning declaration,
    /// not the bare variant name — two unions may each declare <c>Boom</c>, and
    /// a name-only comparison lets <c>rejects E1</c> accept <c>reject E2.Boom</c>
    /// and hands the emitter a value whose type does not match the declared
    /// <c>Result</c> error parameter (C# CS1503 at build time). When the written
    /// union resolves to a different error declaration the diagnostic names both
    /// unions, so the mismatch is readable; otherwise it falls back to plain
    /// variant membership. Both spellings are reported at the offending site.
    /// </summary>
    private void ValidateClosedRejectionSet(
        IReadOnlyList<RejectionUse> uses,
        string rejectsTypeName,
        HashSet<string>? declaredVariants,
        string subject,
        SourceLocation fallbackLocation)
    {
        var declaredUnion = ResolveErrorDecl(rejectsTypeName);
        var reported = new HashSet<string>(StringComparer.Ordinal);

        foreach (var use in uses)
        {
            var key = (use.Union ?? "") + "." + use.Variant;
            if (!reported.Add(key))
                continue;

            if (declaredUnion is not null
                && use.Union is not null
                && ResolveErrorDecl(use.Union) is { } writtenUnion
                && !ReferenceEquals(writtenUnion, declaredUnion))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ClosedRejectionSetViolation,
                    $"Rejection '{use.Variant}' is a variant of '{use.Union}', not of '{rejectsTypeName}', in {subject}",
                    DiagnosticSeverity.Error,
                    use.Location));
                continue;
            }

            if (declaredVariants is not null && !declaredVariants.Contains(use.Variant))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ClosedRejectionSetViolation,
                    $"Rejection '{use.Variant}' is not a variant of '{rejectsTypeName}' in {subject}",
                    DiagnosticSeverity.Error,
                    fallbackLocation));
            }
        }
    }

    private ErrorDecl? ResolveErrorDecl(string name) =>
        _symbols.ResolveType(name)?.Declaration as ErrorDecl;

    /// <summary>Extract a variant name from a reject/verify expression, through
    /// <see cref="RejectionForms"/> — the owner the manifest emitter and the
    /// rejection witness index read, so the count of what a module verifies and
    /// the check the row emits name the same member.</summary>
    private static string? ExtractVariantName(AstNode node) => RejectionForms.VariantOf(node);
}
