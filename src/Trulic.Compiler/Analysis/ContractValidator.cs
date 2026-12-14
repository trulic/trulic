using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public sealed class ContractValidator
{
    private readonly SymbolTable _symbols;
    private readonly List<Diagnostic> _diagnostics = new();
    internal Dictionary<Diagnostic, AstNode> DeferredRejectionDiagnostics { get; } = new();

    private IReadOnlyDictionary<CallExpr, TemporalMembers.Member> _conversions =
        new Dictionary<CallExpr, TemporalMembers.Member>();

    private ModuleAnalysis? _analysis;

    public ContractValidator(SymbolTable symbols)
    {
        _symbols = symbols;
    }

    public IReadOnlyList<Diagnostic> Validate(ModuleDecl module) => Validate(module, [module]);

    public IReadOnlyList<Diagnostic> Validate(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        return Validate(HirBinder.Bind(module, allModules ?? [module]));
    }

    internal IReadOnlyList<Diagnostic> Validate(
        ModuleDecl module,
        ModuleAnalysis analysis,
        string? onlyFunctionName = null,
        IReadOnlyList<VerifyBlock>? originalVerifyBlocks = null,
        IReadOnlyList<ForallBlock>? originalForallBlocks = null)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));

        if (onlyFunctionName is null)
            return Validate(HirBinder.BindOver(module, analysis));

        _conversions = TemporalRejectionSites.Collect(module, analysis).ByNode;
        _analysis = analysis;

        var hir = HirBinder.BindOver(module, analysis);
        foreach (var decl in hir.Declarations)
        {
            if (decl is BoundFunctionDecl func && string.Equals(func.Name, onlyFunctionName, StringComparison.Ordinal))
            {
                if (originalVerifyBlocks is not null || originalForallBlocks is not null)
                {
                    var rewritten = func.Written with
                    {
                        VerifyBlocks = originalVerifyBlocks ?? func.Written.VerifyBlocks,
                        ForallBlocks = originalForallBlocks ?? func.Written.ForallBlocks,
                    };
                    func = (BoundFunctionDecl)HirBinder.BindDeclarationsOver(module, analysis, [rewritten])[0];
                }
                ValidateFunction(func);
                ValidateFulfills(func);
                break;
            }
        }
        return _diagnostics;
    }

    internal IReadOnlyList<Diagnostic> Validate(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        _conversions = TemporalRejectionSites.Collect(hir.Syntax, hir.Analysis).ByNode;
        _analysis = hir.Analysis;

        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl func:
                    ValidateFunction(func);
                    ValidateFulfills(func);
                    break;
                case BoundTypeAliasDecl alias:
                    ValidateAliasVerify(alias, hir.Analysis);
                    break;
                case BoundRecordDecl { Transitions: { } transitions } record:
                    ValidateTransitions(record.Name, transitions);
                    break;
                case BoundUnionDecl { Transitions: { } transitions } union:
                    ValidateTransitions(union.Name, transitions);
                    break;
            }
        }

        return _diagnostics;
    }

    private void ValidateAliasVerify(BoundTypeAliasDecl alias, ModuleAnalysis analysis)
    {
        foreach (var block in alias.Verify)
        {
            if (block.Rows.Length == 0)
                AddAliasVerifyError(
                    $"Verify block '{block.Name}' on type alias '{alias.Name}' must contain an assertion.",
                    block.Location);

            foreach (var row in block.Rows)
            {
                if (row.Inputs.Length != 1 || row.Inputs[0].Syntax is FieldAssignment)
                    AddAliasVerifyError(
                        $"A verify row on type alias '{alias.Name}' requires exactly one positional input of type '{alias.Base.Spelling}'.",
                        row.Location);
                else
                    ValidateAliasRowValue(
                        row.Inputs[0].Value, alias, analysis, "input");

                var expected = row.Expectation;
                var equality = expected.Equality is not null
                    && expected.Comparison == "=="
                    && expected.PatternItems is null
                    && expected.Rejects is null
                    && expected.Emits is null
                    && expected.TaggedWith is null;
                var rejection = expected.Rejects is not null
                    && expected.Equality is null
                    && expected.PatternItems is null
                    && expected.Emits is null
                    && expected.TaggedWith is null;
                if (expected.Rejects is { } rejects
                    && expected.RejectsForm is { HasPayload: true })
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
                        expected.Equality!, alias, analysis, "expected value");
            }
        }
    }

    private void ValidateAliasRowValue(
        BoundExpr value, BoundTypeAliasDecl alias, ModuleAnalysis analysis, string position)
    {
        var emptyNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var emptyTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var actual = HirBinder.Unwrap(value).Type
            ?? HirReader.After.Read(value.Syntax, emptyNames, emptyTypes, boundTypes: null, analysis);
        var required = alias.Base.Type ?? analysis.BindType(alias.Base.Written);
        if (actual is null || required is null || analysis.ValueFitsSlot(actual, required)
            || Binding.ConversionLattice.Judge(actual, required, analysis) is not null)
            return;
        AddAliasVerifyError(
            $"The {position} of a verify row on type alias '{alias.Name}' has type "
            + $"'{actual.Name.Format()}', but the alias requires its direct base type '{alias.Base.Spelling}'.",
            value.Location);
    }

    private void AddAliasVerifyError(string message, SourceLocation location) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TypeMismatch, message, DiagnosticSeverity.Error, location));

    private void ValidateTransitions(string declName, BoundTransitions transitions)
    {
        if (_analysis is null)
            return;
        foreach (var group in transitions.Handles)
            if (group.ErrorIn(_analysis) is { IsError: true } error)
                ValidateFactContract(declName, group, error);
    }

    private static IEnumerable<BoundExpr> FactPayloads(BoundHandlesGroup group)
    {
        foreach (var fact in group.Facts)
        {
            foreach (var arrow in fact.Arrows)
                foreach (var check in arrow.Checks)
                    yield return check.Rejects;
            if (fact.Clauses is { } clauses)
                foreach (var check in clauses.Checks)
                    yield return check.Rejects;
        }
    }

    private void ValidateFactContract(string declName, BoundHandlesGroup group, VariantDomain error)
    {
        var analysis = _analysis!;
        var spelled = TransitionRejections.Spelling(error, analysis);
        var subject = $"the facts of `{group.Union.Head}` in '{declName}'";
        var uses = new List<RejectionUse>();
        var readsAValue = false;
        foreach (var payload in FactPayloads(group).SelectMany(p => ResultFlow.Leaves(p.Syntax)))
        {
            if (!TransitionRejections.ReadsAValue(payload, analysis.Facts))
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
                $"Rejection '{Syntax.TrulicExpressionFormatter.Format(payload)}' reads a value of "
                    + $"'{TransitionRejections.Spelling(own, analysis)}', not of '{spelled}', in {subject}",
                DiagnosticSeverity.Error,
                payload.Location));
        }
        ValidateClosedRejectionSet(uses, RejectionHeads.SingleChannel(error), spelled, subject, group.Location);

        if (readsAValue)
            return;
        var used = new HashSet<string>(uses.Select(use => use.Variant), StringComparer.Ordinal);
        var at = FactPayloads(group)
            .FirstOrDefault(payload =>
                TransitionRejections.ReadsAValue(payload.Syntax, analysis.Facts)
                || RejectionForms.Resolve(payload.Syntax) is { Owner: not null })
            ?.Location ?? group.Location;
        foreach (var declared in error.EffectiveVariants.Select(variant => variant.Name).Where(variant => !used.Contains(variant)))
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeadContractMember,
                $"Rejection variant '{declared}' is declared in '{spelled}' but never rejected by {subject}",
                DiagnosticSeverity.Error,
                at));
    }

    private void ValidateFulfills(BoundFunctionDecl func)
    {
        if (!func.Fulfills.IsEmpty && func.Verify.IsEmpty && func.Forall.IsEmpty)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FulfillsWithoutVerify,
                $"Function '{func.Name}' has fulfills references but no verify blocks",
                DiagnosticSeverity.Warning,
                func.Location));
        }
    }

    public static IReadOnlyList<FunctionObligations> ObligationsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (!module.Declarations.OfType<FunctionDecl>().Any(f => f.Body is not null)) return [];
        return ObligationsOf(module, ModuleAnalysis.Build(module, allModules ?? [module]));
    }

    /// <summary>The obligations of <paramref name="hir"/>'s functions, read from the typed IR.</summary>
    internal static IReadOnlyList<FunctionObligations> ObligationsOf(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        return hir.DeclarationsOf<BoundFunctionDecl>().Any(f => f.Body is not null)
            ? ObligationsOf(hir, TemporalRejectionSites.Collect(hir.Syntax, hir.Analysis).ByNode)
            : [];
    }

    /// <summary>The obligations of <paramref name="module"/>'s functions, read from an analysis the
    /// caller already holds.</summary>
    internal static IReadOnlyList<FunctionObligations> ObligationsOf(ModuleDecl module, ModuleAnalysis analysis) =>
        module.Declarations.OfType<FunctionDecl>().Any(f => f.Body is not null)
            ? ObligationsOf(module, analysis, TemporalRejectionSites.Collect(module, analysis).ByNode)
            : [];

    internal static IReadOnlyList<FunctionObligations> ObligationsOf(
        BoundModule hir, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        var analysis = hir.Analysis;
        var functions = hir.DeclarationsOf<BoundFunctionDecl>().Where(f => f.Body is not null);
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
            var used = func.Rejects.IsEmpty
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

    private static (int HappyPaths, HashSet<string> Demonstrated) TallyRows(BoundFunctionDecl func)
    {
        var happyPathCount = 0;
        var verifiedRejections = new HashSet<string>(StringComparer.Ordinal);

        foreach (var verify in func.Verify)
        {
            foreach (var row in verify.Rows)
            {
                if (row.Expectation.Rejects is { } rejects)
                {
                    var variantName = ExtractVariantName(rejects.Syntax);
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

    private static IEnumerable<BoundReject> FindRejectStatements(BoundNode node) =>
        HirWalk.DescendantsAndSelf(node).OfType<BoundReject>();

    private static IEnumerable<BoundExpr> HeadsOf(BoundFunctionDecl func)
    {
        foreach (var check in func.Checks)
            yield return check.Rejects;
        if (func.Body is { } body)
            foreach (var reject in FindRejectStatements(body))
                yield return reject.Error;
    }

    private static List<RejectionUse> RejectionUsesOf(
        BoundFunctionDecl func, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions, ModuleAnalysis analysis)
    {
        var uses = new List<RejectionUse>();
        var channels = func.ChannelsIn(analysis.RejectionDomains);
        if (func.Body is { } body)
            foreach (var reject in FindRejectStatements(body))
                AddHead(reject.Error.Syntax, reject.Location);
        foreach (var check in func.Checks)
            AddHead(check.Rejects.Syntax, check.Rejects.Location);
        foreach (var (call, member) in RejectionSites.UnhandledInFunction(func.Written, conversions, analysis).Conversions)
            foreach (var kind in TemporalMembers.RejectionKindsOf(member.Receiver, member.Name))
                uses.Add(new RejectionUse(kind, member.Rejects, call.Location));
        return uses;

        void AddHead(AstNode head, SourceLocation location)
        {
            if (Binding.ResultFlow.Branches(head)
                && (analysis.Facts.TypeOf(head) is null || RejectionHeads.UncarriedValueType(head, func.Written, channels, analysis) is not null))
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
        foreach (var (call, member) in RejectionSites.UnhandledInFunction(func, conversions, analysis).Conversions)
            foreach (var kind in TemporalMembers.RejectionKindsOf(member.Receiver, member.Name))
                uses.Add(new RejectionUse(kind, member.Rejects, call.Location));
        return uses;

        void AddHead(AstNode head, SourceLocation location)
        {
            if (Binding.ResultFlow.Branches(head)
                && (analysis.Facts.TypeOf(head) is null || RejectionHeads.UncarriedValueType(head, func, channels, analysis) is not null))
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

    private void ValidateFunction(BoundFunctionDecl func)
    {
        var (happyPathCount, verifiedRejections) = TallyRows(func);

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
        if (func.Rejects.IsEmpty)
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

        var rejectsTypeName = func.RejectsName!;
        var channels = func.ChannelsIn(_analysis!.RejectionDomains);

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
                    Help = MissingRejectionHelp(func.Written, used, _analysis!, _conversions),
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
            var entry = CheckCarriers.EntryRejections(func.Written, channels, _analysis!);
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

    private void ValidateValueRejections(BoundFunctionDecl function)
    {
        var analysis = _analysis!;
        var channels = function.ChannelsIn(analysis.RejectionDomains);
        foreach (var head in HeadsOf(function))
        {
            var syntax = head.Syntax;
            if (RejectionHeads.UncarriedValueType(syntax, function.Written, channels, analysis) is not { } type)
                continue;
            var diagnostic = new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection value of '{type}' is not carried by 'rejects {channels.Spelling}' in function '{function.Name}'",
                DiagnosticSeverity.Error, head.Location);
            _diagnostics.Add(diagnostic);
            if (!RejectionHeads.HasBoundValueSource(syntax, analysis))
                DeferredRejectionDiagnostics[diagnostic] = syntax;
        }
    }

    private void ValidateExternChecks(BoundFunctionDecl func)
    {
        if (func.Checks.IsEmpty
            || !func.WritesResult
            || func.EffectiveRejects is not { } channel)
            return;
        ValidateValueRejections(func);
        ValidateClosedRejectionSet(
            RejectionUsesOf(func, _conversions, _analysis!), func.ChannelsIn(_analysis!.RejectionDomains), channel.Head,
            $"function '{func.Name}'", func.Location);
    }

    private void ValidateClauseFreeRejects(BoundFunctionDecl func)
    {
        if (func.Body is null || _analysis is not { } analysis)
            return;
        var scope = analysis.RejectionScope;
        foreach (var reject in FindRejectStatements(func.Body))
        {
            var head = reject.Error;
            var headSyntax = head.Syntax;
            var unwrapped = HirBinder.Unwrap(head);
            var (form, judged) = analysis.ClauseFreeReject(headSyntax);
            if (judged is not null
                && (judged.Kind is { } kind ? [kind] : judged.Candidates).Any(k => scope.Domains.IsForeignPrivate(k.Group)))
                continue;
            if (judged?.Verdict == HeadVerdict.Outside && unwrapped is BoundCall && form is { Owner: null } bare
                && _symbols.PrivateDeclarationSpelled(bare.Variant) is { Declaration: FunctionDecl } hidden)
            {
                _diagnostics.Add(SymbolTable.PrivateReference(hidden, TypeChecker.BareVariantNameLocation(headSyntax)));
                continue;
            }
            var spelling = form?.Spelling ?? head.Spelling;
            var diagnostic = new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection '{spelling}' in function '{func.Name}' is carried by no channel: the function declares no `rejects` clause",
                DiagnosticSeverity.Error,
                TypeChecker.BareVariantNameLocation(headSyntax))
            {
                Help = judged is not null && form is { } named
                    ? ClauseHelp(judged, named.Variant, analysis)
                    : "Declare a `rejects` clause that carries it.",
            };
            _diagnostics.Add(diagnostic);
            if (form is not { Owner: null } || unwrapped is BoundRecord or BoundMap)
                DeferredRejectionDiagnostics[diagnostic] = headSyntax;
        }
    }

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

    private sealed record ChannelObligations(
        ChannelSet Channels,
        IReadOnlyList<RejectionKind> Raised,
        IReadOnlyList<RejectionKind> HandedOn,
        IReadOnlyList<RejectionKind> Demonstrated,
        IReadOnlyList<(string Spelled, SourceLocation At)> Outside,
        IReadOnlyList<(string Spelled, IReadOnlyList<RejectionKind> Candidates, SourceLocation At)> Ambiguous,
        IReadOnlyList<(RejectionForm Form, SourceLocation At)> UnknownOwners);

    private static ChannelObligations? ChannelObligationsOf(
        BoundFunctionDecl func, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions, bool includeSingleOwner = false)
    {
        if (func.EffectiveRejects is null)
            return null;
        var index = analysis.RejectionDomains;
        var channels = func.ChannelsIn(index);
        if (channels.HasProblem || channels.Groups.Count == 0)
            return null;
        var landed = LandingSites.InFunction(func.Written, analysis)
            .SelectMany(landing => RejectionChannels.AcceptedAt(channels, landing.Type, landing.Declaring, analysis))
            .ToList();
        var heads = HeadsOf(func).Select(head => head.Syntax).ToList();
        var branchResults = new List<AstNode>();
        foreach (var head in heads)
            if (ResultFlow.Branches(head) && analysis.Facts.TypeOf(head) is not null
                && RejectionHeads.UncarriedValueType(head, func.Written, channels, analysis) is null)
                branchResults.AddRange(ResultFlow.LiveLeaves(head, analysis));
        var valueKinds = heads.Where(head => !ResultFlow.Branches(head)).Concat(branchResults)
            .SelectMany(head => RejectionHeads.ValueKinds(head, analysis))
            .Where(kind => channels.Kinds.Any(k => k.SameAs(kind))).ToList();
        foreach (var result in branchResults)
            if (!RejectionHeads.ReadsValue(result, analysis) && RejectionForms.Resolve(result) is { } form
                && RejectionHeads.Judge(form, channels, analysis.RejectionScope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind })
                valueKinds.Add(kind);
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

        var handedOn = CollectHandedOn(func.Written, channels, index, analysis, conversions, aliasEntryOnly: null, skippedCalls: null);

        var demonstrated = new List<RejectionKind>();
        foreach (var verify in func.Verify)
            foreach (var row in verify.Rows)
            {
                if (row.Expectation.Rejects is not { } value
                    || row.Expectation.RejectsForm is not { } form)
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
            if (ResultFlow.Branches(head) && analysis.Facts.TypeOf(head) is not null
                && RejectionHeads.UncarriedValueType(head, func, channels, analysis) is null)
                branchResults.AddRange(ResultFlow.LiveLeaves(head, analysis));
        var valueKinds = heads.Where(head => !ResultFlow.Branches(head)).Concat(branchResults)
            .SelectMany(head => RejectionHeads.ValueKinds(head, analysis))
            .Where(kind => channels.Kinds.Any(k => k.SameAs(kind))).ToList();
        foreach (var result in branchResults)
            if (!RejectionHeads.ReadsValue(result, analysis) && RejectionForms.Resolve(result) is { } form
                && RejectionHeads.Judge(form, channels, analysis.RejectionScope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind })
                valueKinds.Add(kind);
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

        var handedOn = CollectHandedOn(func, channels, index, analysis, conversions, aliasEntryOnly, skippedCalls);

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

    private static List<RejectionKind> CollectHandedOn(
        FunctionDecl func, ChannelSet channels, VariantDomainIndex index, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions,
        Dictionary<FunctionDecl, IReadOnlyList<RejectionKind>>? aliasEntryOnly,
        HashSet<CallExpr>? skippedCalls)
    {
        var handedOn = new List<RejectionKind>();
        foreach (var site in RejectionSites.UnhandledInFunction(func, conversions, analysis).Calls)
        {
            if (skippedCalls?.Contains(site.Call) == true)
                continue;
            if ((analysis.Facts.ReceiverFunctionOf(site.Call) ?? analysis.Facts.SymbolOf(site.Call.Target))
                    is not Binding.Symbol.Declaration declaration
                || analysis.ModuleNamed(declaration.Module) is not { } calleeModule
                || calleeModule.Declarations.OfType<FunctionDecl>()
                    .FirstOrDefault(f => string.Equals(f.Name, declaration.Name, StringComparison.Ordinal)) is not { } callee
                || ExternContracts.GetEffectiveRejects(callee) is null)
                continue;
            var calleeIndex = ReferenceEquals(calleeModule, analysis.Module)
                ? index
                : analysis.DomainsOfModule(calleeModule.Name)
                    ?? VariantDomains.BuildIndex(calleeModule, analysis.VisibleModules.ToList());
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
                if (!hostOnly.Any(hostKind => hostKind.SameAs(kind)) && !handedOn.Any(k => k.SameAs(kind)))
                    handedOn.Add(kind);
        }
        return handedOn;
    }

    internal static IReadOnlyList<RejectionKind> RejectionsRequiringEvidence(
        FunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        var judged = ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true);
        return judged is null ? [] : judged.Raised.Concat(judged.HandedOn)
            .GroupBy(kind => kind.Identity, StringComparer.Ordinal)
            .Select(group => group.First()).ToList();
    }

    internal static IReadOnlyList<RejectionKind> HandedOnRejections(
        FunctionDecl function, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions, HashSet<CallExpr> skipped) =>
        ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true, skippedCalls: skipped)?.HandedOn ?? [];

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
        var entry = CheckCarriers.EntryRejections(function, channels, analysis, includeRecordChecks: false);
        if (entry.Count == 0)
            return entry;

        conversions ??= TemporalRejectionSites.Collect(analysis.Module, analysis).ByNode;
        var judged = ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true, aliasEntryOnly: cache);
        if (judged is null)
            return [];
        var body = judged.Raised.Concat(judged.HandedOn).ToList();
        return cache[function] = entry.Where(kind => !body.Any(bodyKind => bodyKind.SameAs(kind))).ToList();
    }

    private static HeadJudgment JudgeIn(
        ChannelSet channels, string variant, string? owner, RejectionScope scope) =>
        RejectionHeads.Judge(new RejectionForm(variant, owner, null, null), channels, scope);

    private void ValidateChannels(BoundFunctionDecl func, ChannelObligations judged)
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
                    Help = MissingRejectionHelp(func.Written, kind.Spelling, _analysis!, _conversions),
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
        var entry = CheckCarriers.EntryRejections(func.Written, judged.Channels, _analysis!);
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

    private SourceFix? RemoveDeadMembers(BoundFunctionDecl function, ChannelSet channels, Func<RejectionKind, bool> isDead)
    {
        if (function.Written.RejectsClauseLocation is not { } start || channels.Entries.Count == 0
            || channels.Entries.Any(entry => entry.Problem != ChannelProblem.None)
            || channels.Entries[^1].Written.End is not { } end)
            return null;

        // A precondition cannot propagate a temporal rejection. Removing its channel does not repair it.
        var predicateChannels = new HashSet<string>(function.Checks
            .SelectMany(check => RejectionSites.Unhandled(check.Condition.Syntax, _conversions, _analysis).Conversions)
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
        foreach (var (call, member) in RejectionSites.UnhandledInFunction(function, conversions, analysis).Conversions)
            foreach (var name in TemporalMembers.RejectionKindsOf(member.Receiver, member.Name))
                if (kind == name || kind == $"{member.Rejects}.{name}")
                    return $"Line {call.Location.Line}, column {call.Location.Column}. {TemporalRejectionSites.Explain(call, member, analysis)}";
        return null;
    }

    private HashSet<string>? GetErrorVariants(string errorTypeName)
    {
        var entry = _symbols.ResolveType(errorTypeName);
        if (entry?.Declaration is ErrorDecl errorDecl)
            return ExternContracts.GetEffectiveErrorVariantNames(
                entry.ModuleName,
                errorDecl.Name,
                errorDecl.Variants,
                _symbols.InjectedErrors);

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

    private readonly record struct RejectionUse(
        string Variant, string? Union, SourceLocation Location, RejectionKind? CarriedKind = null);

    private static RejectionUse? DescribeRejectionUse(AstNode error, SourceLocation location, ModuleAnalysis? analysis = null) =>
        analysis is not null && RejectionHeads.ReadsValue(error, analysis)
            ? null
            : RejectionForms.ResolveNamed(error) is { } form
                ? new RejectionUse(form.Variant, form.Owner, location)
                : null;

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

    private static string? ExtractVariantName(AstNode node) => RejectionForms.VariantOf(node);
}
