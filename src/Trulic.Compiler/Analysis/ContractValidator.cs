using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Contract verification obligations:
/// - Every public function with a body must have at least 1 happy-path
///   verification of its own (ObligationPolicy.JudgeOwnRows); whether every
///   outcome of the body is taken is judged after the rows ran
///   (OutcomeObligationRule, TRULIC3005)
/// - Each rejection kind used in a reject statement must have a verification demonstrating it
/// - Closed rejection set: reject statements can only use variants from the declared rejects type
/// - Dead contract members: a declared rejection variant must be live
/// - Transition and fact outcomes are judged after execution by OutcomeObligationRule.
/// </summary>
public sealed class ContractValidator
{
    private readonly SymbolTable _symbols;
    private readonly List<Diagnostic> _diagnostics = new();
    internal Dictionary<Diagnostic, AstNode> DeferredRejectionDiagnostics { get; } = new();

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

            foreach (var assertion in block.Assertions)
            {
                if (assertion.Inputs.Count != 1 || assertion.Inputs[0] is FieldAssignment)
                    AddAliasVerifyError(
                        $"A verify row on type alias '{alias.Name}' requires exactly one positional input of type '{alias.BaseType.Format()}'.",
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
        if (actual is null || required is null || analysis.ValueFitsSlot(actual, required)
            || Binding.ConversionLattice.Judge(actual, required, analysis) is not null)
            return;
        AddAliasVerifyError(
            $"The {position} of a verify row on type alias '{alias.Name}' has type "
            + $"'{actual.Type.Format()}', but the alias requires its direct base type '{alias.BaseType.Format()}'.",
            value.Location);
    }

    private void AddAliasVerifyError(string message, SourceLocation location) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TypeMismatch, message, DiagnosticSeverity.Error, location));

    private void ValidateTransitions(string declName, TransitionsBlock transitions)
    {
        if (_analysis is null)
            return;
        foreach (var group in transitions.Handles)
            if (TransitionRejections.FactError(group, _analysis) is { IsError: true } error)
                ValidateFactContract(declName, group, error);
    }

    /// <summary>
    /// A group of facts' channel (#744), held as a function's clause is: a
    /// fact's check rejects a member of the group's error only (TRULIC3004;
    /// another error's value reaches the host as the group's error type,
    /// CS1503), and a member no fact's check rejects is a dead member
    /// (TRULIC3003). A check that reads a value rejects with any member of
    /// its error (<see cref="TransitionRejections.ErrorOf"/>), so it leaves
    /// none dead.
    /// </summary>
    private void ValidateFactContract(string declName, HandlesGroup group, VariantDomain error)
    {
        var analysis = _analysis!;
        var spelled = TransitionRejections.Spelling(error, analysis);
        var subject = $"the facts of `{group.Union.Name}` in '{declName}'";
        var uses = new List<RejectionUse>();
        var readsAValue = false;
        foreach (var payload in TransitionRejections.FactPayloads(group).SelectMany(ResultFlow.Leaves))
        {
            if (!TransitionRejections.ReadsAValue(payload, analysis.Typed))
            {
                if (DescribeRejectionUse(payload, payload.Location) is { } use)
                    uses.Add(use);
                continue;
            }
            if (TransitionRejections.ErrorOf(payload, analysis) is not { } own)
                continue;
            if (own.SameAs(error))
            {
                readsAValue = true;
                continue;
            }
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection '{CodeGen.TrulicExpressionFormatter.Format(payload)}' reads a value of "
                    + $"'{TransitionRejections.Spelling(own, analysis)}', not of '{spelled}', in {subject}",
                DiagnosticSeverity.Error,
                payload.Location));
        }
        ValidateClosedRejectionSet(uses, RejectionHeads.SingleChannel(error), spelled, subject, group.Location);

        if (readsAValue)
            return;
        var used = new HashSet<string>(uses.Select(use => use.Variant), StringComparer.Ordinal);
        var at = TransitionRejections.FactChannelPayload(group, analysis.Typed)?.Location ?? group.Location;
        foreach (var declared in error.EffectiveVariants.Select(variant => variant.Name).Where(variant => !used.Contains(variant)))
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeadContractMember,
                $"Rejection variant '{declared}' is declared in '{spelled}' but never rejected by {subject}",
                DiagnosticSeverity.Error,
                at));
    }

    private void ValidateFulfills(FunctionDecl func)
    {
        // v0.4: fulfills on function without verify blocks. A `verify …
        // forall` claim is a verify block as a row is (#1276).
        if (func.Fulfills.Count > 0 && func.VerifyBlocks.Count == 0 && func.ForallBlocks.Count == 0)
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
    /// below judge them: happy-path rows of its own against the rows it owes
    /// (<c>ObligationPolicy.OwnRowsOwed</c>), and the rejection kinds the function can produce against those a row
    /// demonstrates. <paramref name="allModules"/> types the receiver of a
    /// civil conversion, as for <see cref="Validate(ModuleDecl, IReadOnlyList{ModuleDecl})"/>.
    /// The list holds one entry for each function with a body, in declaration
    /// order, so two functions with one name (TRULIC2003) get one entry each.
    /// </summary>
    public static IReadOnlyList<FunctionObligations> ObligationsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (!module.Declarations.OfType<FunctionDecl>().Any(f => f.Body is not null)) return [];
        var analysis = ModuleAnalysis.Build(module, allModules ?? [module]);
        return ObligationsOf(module, analysis, TemporalRejectionSites.Collect(module, analysis).ByNode);
    }

    internal static IReadOnlyList<FunctionObligations> ObligationsOf(
        ModuleDecl module, ModuleAnalysis analysis, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().Where(f => f.Body is not null);
        return functions.Select(func =>
        {
            var (happyPathCount, verifiedRejections) = TallyRows(func);
            var required = (int)ObligationPolicy.ObligationPolicyFunctions.OwnRowsOwed(func.Visibility.IsImportable());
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
                : RejectionUsesOf(func, conversions, analysis).Select(u => u.Variant)
                    .Distinct(StringComparer.Ordinal).OrderBy(v => v, StringComparer.Ordinal).ToList();
            return new FunctionObligations(
                func.Name,
                happyPathCount,
                required,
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
        FunctionDecl func, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions, ModuleAnalysis analysis)
    {
        var uses = new List<RejectionUse>();
        var channels = RejectionChannels.Of(func, analysis.RejectionDomains);
        if (func.Body is { } body)
            foreach (var reject in RejectionSites.FindRejectStatements(body))
                AddHead(reject.Error, reject.Location);
        foreach (var check in func.Checks)
            AddHead(check.RejectsExpr, check.RejectsExpr.Location);
        foreach (var (call, member) in RejectionSites.UnhandledInFunction(func, conversions).Conversions)
            foreach (var kind in TemporalMembers.RejectionKindsOf(member.Receiver, member.Name))
                uses.Add(new RejectionUse(kind, member.Rejects, call.Location));
        return uses;

        void AddHead(AstNode head, SourceLocation location)
        {
            if (Binding.ResultFlow.Branches(head)
                && (analysis.Typed.TypeOf(head) is null || RejectionHeads.UncarriedValueType(head, func, channels, analysis) is not null))
                return;
            foreach (var leaf in Binding.ResultFlow.LiveLeaves(head, analysis))
            {
                if (DescribeRejectionUse(leaf, location, analysis) is { } use)
                {
                    if (ReferenceEquals(leaf, head)
                        || JudgeIn(channels, use.Variant, use.Union, analysis.RejectionScope).Verdict == HeadVerdict.Resolved)
                        uses.Add(use);
                    continue;
                }
                // Flat bound sources have their qualified kinds counted in ChannelObligationsOf.
                if (ReferenceEquals(leaf, head) && RejectionHeads.HasBoundValueSource(leaf, analysis))
                    continue;
                foreach (var kind in RejectionHeads.ComputedValueKinds(leaf, analysis))
                    if (channels.Carries(kind))
                        uses.Add(new RejectionUse(kind.Variant.Name, null, leaf.Location, kind));
            }
        }
    }

    private void ValidateFunction(FunctionDecl func)
    {
        var (happyPathCount, verifiedRejections) = TallyRows(func);

        // Obligation 1: a function with a body owes the happy-path rows of
        // its own that ObligationPolicy.JudgeOwnRows judges (ADR-0018): one
        // for a public function, none for a private one (#1278). Whether every
        // outcome of the body is taken is judged after the rows ran
        // (OutcomeObligationRule, TRULIC3005).
        if (func.Body is not null
            && ObligationPolicy.ObligationPolicyFunctions.JudgeOwnRows(func.Visibility.IsImportable(), happyPathCount)
                is ObligationPolicy.HappyPathObligation.Variants.MissingHappyPath)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.MissingHappyPathVerification,
                $"Function '{func.Name}' has no happy-path verification",
                DiagnosticSeverity.Error,
                func.Location));
        }

        // The remaining obligations are specific to the rejection contract.
        if (func.Rejects is null)
        {
            ValidateExternChecks(func);
            ValidateClauseFreeRejects(func);
            return;
        }

        ValidateValueRejections(func);

        if (_analysis is not null && ChannelObligationsOf(func, _analysis, _conversions) is { } judged)
        {
            ValidateChannels(func, judged);
            return;
        }

        var rejectsTypeName = func.Rejects.Name;
        var channels = RejectionChannels.Of(func, _analysis!.RejectionDomains);

        // The declared rejection variants of the whole error the clause names,
        // as the clause resolves it (a qualifier may be the module's own name).
        var declaredVariants = channels.Entries is [{ Member: null, Group: { IsError: true } whole }]
            ? new HashSet<string>(whole.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal)
            : GetErrorVariants(rejectsTypeName);

        var uses = RejectionUsesOf(func, _conversions, _analysis!);
        var usedVariants = new HashSet<string>(uses.Select(u => u.Variant), StringComparer.Ordinal);

        // Obligation 2: each rejection kind used must have a verification
        foreach (var used in usedVariants)
        {
            if (func.Visibility != Visibility.Private && !verifiedRejections.Contains(used))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingRejectionVerification,
                    $"Rejection '{used}' is used in function '{func.Name}' but has no verification",
                    DiagnosticSeverity.Error,
                    func.Location)
                {
                    Help = MissingRejectionHelp(func, used, _analysis!, _conversions),
                });
            }
        }

        // Obligation 3: closed rejection set
        ValidateClosedRejectionSet(
            uses, channels, rejectsTypeName,
            $"function '{func.Name}'", func.Location);

        var handedOn = _analysis is null ? null
            : ChannelObligationsOf(func, _analysis, _conversions, includeSingleOwner: true)?.HandedOn;
        if (declaredVariants is not null && !channels.HasProblem)
        {
            var entry = CodeGen.ExpressionEmitter.EntryRejections(func, channels, _analysis!);
            var dead = declaredVariants.Where(declared => !usedVariants.Contains(declared)
                && !(handedOn?.Any(kind => kind.Variant.Name == declared) ?? false)
                && !entry.Any(kind => kind.Variant.Name == declared)).ToList();
            var fix = dead.Count == 0 || dead.Any(verifiedRejections.Contains) ? null
                : RemoveDeadMembers(func, channels, kind => dead.Contains(kind.Variant.Name));
            foreach (var declared in dead)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DeadContractMember,
                    $"Rejection variant '{declared}' is declared in '{rejectsTypeName}' but never used in function '{func.Name}'",
                    DiagnosticSeverity.Error,
                    func.Location)
                {
                    Fix = fix,
                });
            }
        }
    }

    private void ValidateValueRejections(FunctionDecl function)
    {
        var analysis = _analysis!;
        var channels = RejectionChannels.Of(function, analysis.RejectionDomains);
        foreach (var head in RejectionSites.HeadsOf(function))
        {
            if (RejectionHeads.UncarriedValueType(head, function, channels, analysis) is not { } type)
                continue;
            var diagnostic = new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection value of '{type}' is not carried by 'rejects {channels.Spelling}' in function '{function.Name}'",
                DiagnosticSeverity.Error, head.Location);
            _diagnostics.Add(diagnostic);
            if (!RejectionHeads.HasBoundValueSource(head, analysis))
                DeferredRejectionDiagnostics[diagnostic] = head;
        }
    }

    /// <summary>
    /// An extern's checks raise into the error its <c>Result&lt;T, E&gt;</c>
    /// names, its one channel (language reference §4.2), so a member that
    /// error does not carry breaks the closed set (TRULIC3004), bare or
    /// qualified. That is the extern's only rejection obligation here: its host
    /// may raise any member, so none is dead and none owes a row. A check on an
    /// extern with a bare return is TRULIC2064's: whether the extern writes
    /// its <c>Result</c> is read from the source form
    /// (<see cref="ExternContracts.WritesResult"/>), since a bare return and
    /// <c>Result&lt;T, ExternFault&gt;</c> reject with the same type.
    /// </summary>
    private void ValidateExternChecks(FunctionDecl func)
    {
        if (func.Checks.Count == 0
            || !ExternContracts.WritesResult(func)
            || ExternContracts.GetEffectiveRejects(func) is not { } channel)
            return;
        ValidateValueRejections(func);
        ValidateClosedRejectionSet(
            RejectionUsesOf(func, _conversions, _analysis!), RejectionChannels.Of(func, _analysis!.RejectionDomains), channel.Name,
            $"function '{func.Name}'", func.Location);
    }

    /// <summary>
    /// A <c>reject</c> in a function with no <c>rejects</c> clause has no
    /// channel to carry a bare member (language reference §4.2), so a bare
    /// name or a call to a member is TRULIC3004 at the head. A call to a
    /// declaration the binder resolves (a function, or an alias's constructor)
    /// is that call, and a name bound to a value is that value. Another
    /// module's private owner is TRULIC2176 (<see cref="VisibilityAnalyzer"/>),
    /// and so is a call that names only another module's private function, as
    /// in a check.
    /// </summary>
    private void ValidateClauseFreeRejects(FunctionDecl func)
    {
        if (func.Body is null || _analysis is not { } analysis)
            return;
        var scope = analysis.RejectionScope;
        foreach (var reject in RejectionSites.FindRejectStatements(func.Body))
        {
            var head = reject.Error;
            var (form, judged) = analysis.ClauseFreeReject(head);
            if (judged is not null
                && (judged.Kind is { } kind ? [kind] : judged.Candidates).Any(k => scope.Domains.IsForeignPrivate(k.Group)))
                continue;
            if (judged?.Verdict == HeadVerdict.Outside && head is CallExpr && form is { Owner: null } bare
                && _symbols.PrivateDeclarationSpelled(bare.Variant) is { Declaration: FunctionDecl } hidden)
            {
                _diagnostics.Add(SymbolTable.PrivateReference(hidden, TypeChecker.BareVariantNameLocation(head)));
                continue;
            }
            var spelling = form?.Spelling ?? CodeGen.TrulicExpressionFormatter.Format(head);
            var diagnostic = new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection '{spelling}' in function '{func.Name}' is carried by no channel: the function declares no `rejects` clause",
                DiagnosticSeverity.Error,
                TypeChecker.BareVariantNameLocation(head))
            {
                Help = judged is not null && form is { } named
                    ? ClauseHelp(judged, named.Variant, analysis)
                    : "Declare a `rejects` clause that carries it.",
            };
            _diagnostics.Add(diagnostic);
            if (form is not { Owner: null } || head is ConstructExpr)
                DeferredRejectionDiagnostics[diagnostic] = head;
        }
    }

    /// <summary>The clause that carries the member <paramref name="judged"/>
    /// names. Where only an owner the module's import list leaves out declares
    /// it, that clause would not resolve (TRULIC2171), so the help names the
    /// import to widen first.</summary>
    private static string ClauseHelp(HeadJudgment judged, string member, ModuleAnalysis analysis)
    {
        if (judged is { Verdict: HeadVerdict.Resolved, Kind: { Group: { IsError: true } or { IsAliasRejection: true } } owned })
            return $"Declare `rejects {owned.Spelling}`.";
        if (judged.Verdict == HeadVerdict.Outside
            && TypeChecker.HiddenOwners(analysis.Module, analysis, member) is [var hidden]
            && (hidden.IsError || hidden.IsAliasRejection)
            && hidden.DeclaringModule is { } declaring)
            return $"Add `{hidden.Name}` to the import of `{declaring}`, and declare `rejects {hidden.Name}.{member}`.";
        return "Declare a `rejects` clause that carries it.";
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
        IReadOnlyList<(string Spelled, IReadOnlyList<RejectionKind> Candidates, SourceLocation At)> Ambiguous,
        IReadOnlyList<(RejectionForm Form, SourceLocation At)> UnknownOwners);

    /// <summary>
    /// The channel judgement. Unless <paramref name="includeSingleOwner"/> is
    /// set, one whole error without landings takes the bare-member path.
    /// An unresolved clause always declines.
    /// </summary>
    private static ChannelObligations? ChannelObligationsOf(
        FunctionDecl func, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions, bool includeSingleOwner = false,
        Dictionary<FunctionDecl, IReadOnlyList<RejectionKind>>? aliasEntryOnly = null,
        HashSet<CallExpr>? skippedCalls = null)
    {
        if (ExternContracts.GetEffectiveRejects(func) is null)
            return null;
        var index = analysis.RejectionDomains;
        var channels = RejectionChannels.Of(func, index);
        if (channels.HasProblem || channels.Groups.Count == 0)
            return null;
        var landed = LandingSites.InFunction(func, analysis)
            .SelectMany(landing => RejectionChannels.AcceptedAt(channels, landing.Type, landing.Declaring, analysis))
            .ToList();
        var heads = RejectionSites.HeadsOf(func).ToList();
        var branchResults = new List<AstNode>();
        foreach (var head in heads)
            if (ResultFlow.Branches(head) && analysis.Typed.TypeOf(head) is not null
                && RejectionHeads.UncarriedValueType(head, func, channels, analysis) is null)
                branchResults.AddRange(ResultFlow.LiveLeaves(head, analysis));
        var valueKinds = heads.Where(head => !ResultFlow.Branches(head)).Concat(branchResults)
            .SelectMany(head => RejectionHeads.ValueKinds(head, analysis))
            .Where(kind => channels.Kinds.Any(k => k.SameAs(kind))).ToList();
        foreach (var result in branchResults)
            if (!RejectionHeads.ReadsValue(result, analysis) && RejectionForms.Resolve(result) is { } form
                && RejectionHeads.Judge(form, channels, analysis.RejectionScope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind })
                valueKinds.Add(kind);
        // A whole-error clause names bare members; a clause listing channels or
        // landings names their owners.
        if (!includeSingleOwner && !channels.ListsChannels && landed.Count == 0 && valueKinds.Count == 0)
            return null;

        var raised = new List<RejectionKind>();
        var outside = new List<(string, SourceLocation)>();
        var ambiguous = new List<(string, IReadOnlyList<RejectionKind>, SourceLocation)>();
        var unknownOwners = new List<(RejectionForm, SourceLocation)>();
        foreach (var use in RejectionUsesOf(func, conversions, analysis))
        {
            if (use.CarriedKind is { } carried)
            {
                AddKind(raised, carried);
                continue;
            }
            var judged = JudgeIn(channels, use.Variant, use.Union, analysis.RejectionScope);
            if (judged.Verdict == HeadVerdict.Resolved)
                AddKind(raised, judged.Kind!);
            else if (judged.Verdict == HeadVerdict.Ambiguous)
                ambiguous.Add((use.Variant, judged.Candidates, use.Location));
            else if (judged.Verdict == HeadVerdict.UnknownOwner)
                unknownOwners.Add((judged.Form, use.Location));
            else
                outside.Add((use.Union is null ? use.Variant : $"{use.Union}.{use.Variant}", use.Location));
        }
        foreach (var kind in landed.Concat(valueKinds))
            AddKind(raised, kind);

        var handedOn = new List<RejectionKind>();
        foreach (var site in RejectionSites.UnhandledInFunction(func, conversions).Calls)
        {
            if (skippedCalls?.Contains(site.Call) == true)
                continue;
            if (analysis.Typed.SymbolOf(site.Call.Target) is not Binding.Symbol.Declaration declaration
                || analysis.ModuleNamed(declaration.Module) is not { } calleeModule
                || calleeModule.Declarations.OfType<FunctionDecl>()
                    .FirstOrDefault(f => string.Equals(f.Name, declaration.Name, StringComparison.Ordinal)) is not { } callee
                || ExternContracts.GetEffectiveRejects(callee) is null)
                continue;
            var calleeIndex = ReferenceEquals(calleeModule, analysis.Module)
                ? index
                : VariantDomains.BuildIndex(calleeModule, analysis.VisibleModules.ToList());
            var calleeChannels = RejectionChannels.Of(callee, calleeIndex);
            var carried = calleeChannels.Kinds.Select(kind => channels.Kinds.FirstOrDefault(k => k.SameAs(kind)))
                .OfType<RejectionKind>().ToList();
            if (carried.Count == 0)
                continue;
            IReadOnlyList<RejectionKind> hostOnly = [];
            if (callee.Body is not null && callee.Params.Count > 0)
            {
                var calleeAnalysis = analysis.InModule(calleeModule);
                hostOnly = AliasEntryOnlyRejections(callee, calleeChannels, calleeAnalysis,
                    ReferenceEquals(calleeAnalysis, analysis) ? conversions : null,
                    aliasEntryOnly ??= new(RejectionSites.ReferenceComparer<FunctionDecl>.Instance));
            }
            foreach (var kind in carried)
                if (!hostOnly.Any(hostKind => hostKind.SameAs(kind)))
                    AddKind(handedOn, kind);
        }

        var demonstrated = new List<RejectionKind>();
        foreach (var verify in func.VerifyBlocks)
            foreach (var assertion in verify.Assertions)
            {
                if (assertion.Expected.RejectsValue is not { } value
                    || RejectionForms.Resolve(value) is not { } form)
                    continue;
                var shown = JudgeIn(channels, form.Variant, form.Owner, analysis.RejectionScope);
                if (shown.Verdict == HeadVerdict.Resolved)
                    AddKind(demonstrated, shown.Kind!);
                else if (shown.Verdict == HeadVerdict.Ambiguous)
                    ambiguous.Add((form.Variant, shown.Candidates, value.Location));
            }

        return new ChannelObligations(channels, raised, handedOn, demonstrated, outside, ambiguous, unknownOwners);

        static void AddKind(List<RejectionKind> into, RejectionKind kind)
        {
            if (!into.Any(k => k.SameAs(kind)))
                into.Add(kind);
        }
    }

    internal static IReadOnlyList<RejectionKind> RejectionsRequiringEvidence(
        FunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        var judged = ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true);
        return judged is null ? [] : judged.Raised.Concat(judged.HandedOn)
            .GroupBy(kind => kind.Identity, StringComparer.Ordinal)
            .Select(group => group.First()).ToList();
    }

    /// <summary>The kinds a call in <paramref name="function"/> hands on
    /// unhandled from its callee, without the callee's host-entry-only
    /// kinds, and without the calls in <paramref name="skipped"/>.</summary>
    internal static IReadOnlyList<RejectionKind> HandedOnRejections(
        FunctionDecl function, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions, HashSet<CallExpr> skipped) =>
        ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true, skippedCalls: skipped)?.HandedOn ?? [];

    /// <summary>The module's temporal conversions by call, which
    /// <see cref="HandedOnRejections"/> reads.</summary>
    internal static IReadOnlyDictionary<CallExpr, TemporalMembers.Member> TemporalConversions(ModuleAnalysis analysis) =>
        TemporalRejectionSites.Collect(analysis.Module, analysis).ByNode;

    internal static IReadOnlyList<RejectionKind> AliasEntryOnlyRejections(
        FunctionDecl function, ChannelSet channels, ModuleAnalysis analysis) =>
        AliasEntryOnlyRejections(function, channels, analysis, conversions: null,
            new Dictionary<FunctionDecl, IReadOnlyList<RejectionKind>>(RejectionSites.ReferenceComparer<FunctionDecl>.Instance));

    private static IReadOnlyList<RejectionKind> AliasEntryOnlyRejections(
        FunctionDecl function, ChannelSet channels, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member>? conversions,
        Dictionary<FunctionDecl, IReadOnlyList<RejectionKind>> cache)
    {
        if (cache.TryGetValue(function, out var known))
            return known;
        // Preserve the channel on a cycle until semantic analysis reports it.
        cache.Add(function, []);
        var entry = CodeGen.ExpressionEmitter.EntryRejections(function, channels, analysis, includeRecordChecks: false);
        if (entry.Count == 0)
            return entry;

        conversions ??= TemporalRejectionSites.Collect(analysis.Module, analysis).ByNode;
        var judged = ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true, aliasEntryOnly: cache);
        if (judged is null)
            return [];
        var body = judged.Raised.Concat(judged.HandedOn).ToList();
        return cache[function] = entry.Where(kind => !body.Any(bodyKind => bodyKind.SameAs(kind))).ToList();
    }

    /// <summary>The judgment of a written rejection against a clause's
    /// channels (<see cref="RejectionHeads"/>).</summary>
    private static HeadJudgment JudgeIn(
        ChannelSet channels, string variant, string? owner, RejectionScope scope) =>
        RejectionHeads.Judge(new RejectionForm(variant, owner, null, null), channels, scope);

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
            if (func.Visibility != Visibility.Private && !judged.Demonstrated.Any(k => k.SameAs(kind)))
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingRejectionVerification,
                    $"Rejection '{kind.Spelling}' is used in function '{func.Name}' but has no verification",
                    DiagnosticSeverity.Error,
                    func.Location)
                {
                    Help = MissingRejectionHelp(func, kind.Spelling, _analysis!, _conversions),
                });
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
        foreach (var (form, at) in judged.UnknownOwners)
            _diagnostics.Add(RejectionHeads.UnknownOwner(form, $"function '{func.Name}'", at));
        foreach (var (spelled, at) in judged.Outside)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection '{spelled}' is not one of `rejects {clause}` in function '{func.Name}'",
                DiagnosticSeverity.Error,
                at));
        }
        var entry = CodeGen.ExpressionEmitter.EntryRejections(func, judged.Channels, _analysis!);
        bool IsDead(RejectionKind kind) => !judged.Raised.Any(k => k.SameAs(kind))
            && !judged.HandedOn.Any(k => k.SameAs(kind)) && !entry.Any(k => k.SameAs(kind));

        var dead = judged.Channels.Kinds.Where(IsDead).ToList();
        var fix = dead.Count == 0 || judged.Demonstrated.Any(IsDead) ? null
            : RemoveDeadMembers(func, judged.Channels, IsDead);
        foreach (var kind in dead)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeadContractMember,
                $"Rejection '{kind.Spelling}' is declared in `rejects {clause}` but never used in function '{func.Name}'",
                DiagnosticSeverity.Error,
                func.Location)
            {
                Fix = fix,
            });
        }
    }

    private SourceFix? RemoveDeadMembers(FunctionDecl function, ChannelSet channels, Func<RejectionKind, bool> isDead)
    {
        if (function.RejectsClauseLocation is not { } start || channels.Entries.Count == 0
            || channels.Entries.Any(entry => entry.Problem != ChannelProblem.None)
            || channels.Entries[^1].Written.End is not { } end)
            return null;

        // A precondition cannot propagate a temporal rejection. Removing its channel does not repair it.
        var predicateChannels = new HashSet<string>(function.Checks
            .SelectMany(check => RejectionSites.Unhandled(check.Condition, _conversions).Conversions)
            .Select(site => site.Member.Rejects!), StringComparer.Ordinal);
        if (channels.Kinds.Any(kind => kind.Group.DeclaringModule == VariantDomains.BuiltInModule
            && predicateChannels.Contains(kind.Group.Name) && isDead(kind)))
            return null;

        var changes = new List<SourceChange>();
        SourceLocation? deadStart = null;
        SourceLocation? lastLiveEnd = null;
        foreach (var entry in channels.Entries)
        {
            if (entry.Written.End is not { } entryEnd) return null;
            var entryStart = entry.Written.Location;
            var kinds = entry.Kinds.ToList();
            var live = kinds.Where(kind => !isDead(kind)).ToList();
            if (live.Count == 0)
            {
                deadStart ??= entryStart;
                continue;
            }
            if (deadStart is { } first)
                changes.Add(new SourceChange(first, entryStart, ""));
            deadStart = null;
            if (live.Count < kinds.Count)
                changes.Add(new SourceChange(entryStart, entryEnd,
                    string.Join(" | ", live.Select(kind => $"{entry.Written.Name}.{kind.Variant.Name}"))));
            lastLiveEnd = entryEnd;
        }
        if (deadStart is not null)
            changes.Add(new SourceChange(lastLiveEnd ?? start, end, ""));
        return new SourceFix(lastLiveEnd is null ? "Remove the unused rejects clause" : "Remove dead rejection kinds", changes);
    }

    internal static string? MissingRejectionHelp(FunctionDecl function, string kind, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        foreach (var (call, member) in RejectionSites.UnhandledInFunction(function, conversions).Conversions)
            foreach (var name in TemporalMembers.RejectionKindsOf(member.Receiver, member.Name))
                if (kind == name || kind == $"{member.Rejects}.{name}")
                    return $"Line {call.Location.Line}, column {call.Location.Column}. {TemporalRejectionSites.Explain(call, member, analysis)}";
        return null;
    }

    /// <summary>Get the set of variant names from an error declaration, or null if not found.</summary>
    private HashSet<string>? GetErrorVariants(string errorTypeName)
    {
        var entry = _symbols.ResolveType(errorTypeName);
        if (entry?.Declaration is ErrorDecl errorDecl)
            return ExternContracts.GetEffectiveErrorVariantNames(
                entry.ModuleName,
                errorDecl.Name,
                errorDecl.Variants,
                _symbols.InjectedErrors);

        // A fixed built-in error union carries its variants in the runtime type
        // that declares them, so there is no `ErrorDecl` to read (#797).
        if (VariantDomains.IsBuiltInErrorName(errorTypeName))
            return [.. VariantDomains.BuiltInErrorVariantNames(errorTypeName)];

        if (string.Equals(errorTypeName, "ExternFault", StringComparison.Ordinal))
            return ExternContracts.GetEffectiveErrorVariantNames(
                VariantDomains.BuiltInModule,
                errorTypeName,
                [],
                _symbols.InjectedErrors);

        return null;
    }

    /// <summary>
    /// One rejection the code can produce: the bare variant name, the union it
    /// was written against (<c>null</c> when written bare, e.g. an
    /// <c>ExternFault</c> alias), and where it was written.
    /// </summary>
    private readonly record struct RejectionUse(
        string Variant, string? Union, SourceLocation Location, RejectionKind? CarriedKind = null);

    private static RejectionUse? DescribeRejectionUse(AstNode error, SourceLocation location, ModuleAnalysis? analysis = null) =>
        analysis is not null && RejectionHeads.ReadsValue(error, analysis)
            ? null
            : RejectionForms.ResolveNamed(error) is { } form
                ? new RejectionUse(form.Variant, form.Owner, location)
                : null;

    /// <summary>
    /// The closed set of one subject's channels: each rejection it raises is
    /// judged by <see cref="RejectionHeads"/> on its RESOLVED owning
    /// declaration, never on the bare variant name — two errors may each
    /// declare <c>Boom</c>, and a name-only comparison lets <c>rejects E1</c>
    /// accept <c>reject E2.Boom</c> and hands the emitter a value of the wrong
    /// error type. One the channels do not carry is TRULIC3004: at the head,
    /// naming both owners, for a member of another written owner; at the
    /// subject for a bare name or an unknown member. A set that does not
    /// resolve is already refused where it is written.
    /// </summary>
    private void ValidateClosedRejectionSet(
        IReadOnlyList<RejectionUse> uses,
        ChannelSet? channels,
        string channelName,
        string subject,
        SourceLocation fallbackLocation)
    {
        if (channels is null || channels.Groups.Count == 0)
            return;
        var scope = _analysis!.RejectionScope;
        var reported = new HashSet<string>(StringComparer.Ordinal);

        foreach (var use in uses)
        {
            if (use.CarriedKind is not null)
                continue;
            var key = (use.Union ?? "") + "." + use.Variant;
            if (!reported.Add(key))
                continue;

            var judged = JudgeIn(channels, use.Variant, use.Union, scope);
            switch (judged.Verdict)
            {
                case HeadVerdict.Resolved:
                case HeadVerdict.Ambiguous:
                    break;
                case HeadVerdict.UnknownOwner:
                    _diagnostics.Add(RejectionHeads.UnknownOwner(judged.Form, subject, use.Location));
                    break;
                // Another module's private owner is named by TRULIC2176, not as a set it is outside.
                case HeadVerdict.Outside when judged.Kind is { Group: { DeclaringModule: { } owner } group }
                                              && scope.Domains.IsForeignPrivate(group):
                    _diagnostics.Add(SymbolTable.PrivateReference(group.Name, owner, use.Location));
                    break;
                case HeadVerdict.Outside when use.Union is not null && judged.Kind is not null:
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{use.Variant}' is a variant of '{use.Union}', not of '{channelName}', in {subject}",
                        DiagnosticSeverity.Error,
                        use.Location));
                    break;
                default:
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{use.Variant}' is not a variant of '{channelName}' in {subject}",
                        DiagnosticSeverity.Error,
                        fallbackLocation));
                    break;
            }
        }
    }

    /// <summary>Extract a variant name from a reject/verify expression, through
    /// <see cref="RejectionForms"/> — the owner the manifest emitter and the
    /// rejection witness index read, so the count of what a module verifies and
    /// the check the row emits name the same member.</summary>
    private static string? ExtractVariantName(AstNode node) => RejectionForms.VariantOf(node);
}
