using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public sealed class ContractValidator
{
    private readonly SymbolTable _symbols;
    private readonly List<Diagnostic> _diagnostics = new();
    internal Dictionary<Diagnostic, SyntaxNode> DeferredRejectionDiagnostics { get; } = new();

    private IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> _conversions =
        new Dictionary<CallExpressionSyntax, TemporalMembers.Member>();

    private ModuleAnalysis? _analysis;

    public ContractValidator(SymbolTable symbols)
    {
        _symbols = symbols;
    }

    public IReadOnlyList<Diagnostic> Validate(ParsedModule module) => Validate(module, [module]);

    public IReadOnlyList<Diagnostic> Validate(
        ParsedModule module, IReadOnlyList<ParsedModule> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        return Validate(HirBinder.Bind(module, allModules ?? [module]));
    }

    internal IReadOnlyList<Diagnostic> Validate(
        ParsedModule module,
        ModuleAnalysis analysis,
        string? onlyFunctionName = null)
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
                ValidateFunction(func);
                ValidateFulfills(func);
                break;
            }
        }
        return _diagnostics;
    }

    internal IReadOnlyList<Diagnostic> ValidateSingleFunction(BoundModule hir, BoundFunctionDecl func)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        if (func is null) throw new ArgumentNullException(nameof(func));

        _conversions = TemporalRejectionSites.Collect(hir.Syntax, hir.Analysis).ByNode;
        _analysis = hir.Analysis;

        ValidateFunction(func);
        ValidateFulfills(func);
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
                if (row.Inputs.Length != 1 || HirBinder.Unwrap(row.Inputs[0].Value) is BoundFieldInit)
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
                    && expected.Emits is null;
                var rejection = expected.Rejects is not null
                    && expected.Equality is null
                    && expected.PatternItems is null
                    && expected.Emits is null;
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
        var emptyTypes = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        var actual = HirBinder.Unwrap(value).Type
            ?? HirReader.After.Read(value.Syntax, emptyNames, emptyTypes, boundTypes: null, analysis);
        var required = alias.Base.Type ?? alias.Base.Bind(analysis);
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
        foreach (var payload in FactPayloads(group).SelectMany(ResultFlow.Leaves))
        {
            if (!TransitionRejections.ReadsAValue(payload))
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
                $"Rejection '{Docs.DocBoundSpelling.Format(payload)}' reads a value of "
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
                TransitionRejections.ReadsAValue(payload)
                || RejectionForms.Resolve(payload) is { Owner: not null })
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
        ParsedModule module, IReadOnlyList<ParsedModule> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (VariantDomains.TryModuleSyntax(module)?.Declarations.OfType<FunctionDeclarationSyntax>().Any(f => f.Body is not null) != true) return [];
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
    internal static IReadOnlyList<FunctionObligations> ObligationsOf(ParsedModule module, ModuleAnalysis analysis) =>
        VariantDomains.TryModuleSyntax(module)?.Declarations.OfType<FunctionDeclarationSyntax>().Any(f => f.Body is not null) == true
            ? ObligationsOf(HirBinder.BindOver(module, analysis))
            : [];

    internal static IReadOnlyList<FunctionObligations> ObligationsOf(
        BoundModule hir, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions)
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
                    var variantName = RejectionForms.VariantOf(rejects);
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

    private static UnhandledSites UnhandledInFunction(
        BoundFunctionDecl func, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions, ModuleAnalysis? analysis)
    {
        var calls = new List<RejectionCallSite>();
        var convs = new List<(CallExpressionSyntax Call, TemporalMembers.Member Member)>();
        foreach (var check in func.Checks)
        {
            var site = RejectionSites.Unhandled(check.Rejects.Syntax, conversions, analysis);
            calls.AddRange(site.Calls);
            convs.AddRange(site.Conversions);
        }
        if (func.Body is { } body)
        {
            var site = RejectionSites.Unhandled(body.Syntax, conversions, analysis);
            calls.AddRange(site.Calls);
            convs.AddRange(site.Conversions);
        }
        return new UnhandledSites(calls, convs);
    }

    private static List<LandingSites.Landing> LandingsInFunction(BoundFunctionDecl func, ModuleAnalysis analysis)
    {
        var landings = new List<LandingSites.Landing>();
        foreach (var check in func.Checks)
        {
            landings.AddRange(LandingSites.In(check.Condition.Syntax, analysis));
            landings.AddRange(LandingSites.In(check.Rejects.Syntax, analysis));
        }
        if (func.Body is { } body)
            landings.AddRange(LandingSites.In(body.Syntax, analysis));
        return landings;
    }

    private static List<RejectionUse> RejectionUsesOf(
        BoundFunctionDecl func, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions, ModuleAnalysis analysis)
    {
        var uses = new List<RejectionUse>();
        var channels = func.ChannelsIn(analysis.RejectionDomains);
        if (func.Body is { } body)
            foreach (var reject in FindRejectStatements(body))
                AddHead(reject.Error, reject.Location, inBody: true);
        foreach (var check in func.Checks)
            AddHead(check.Rejects, check.Rejects.Location, inBody: false);
        foreach (var (call, member) in UnhandledInFunction(func, conversions, analysis).Conversions)
            foreach (var kind in TemporalMembers.RejectionKindsOf(member.Receiver, member.Name))
                uses.Add(new RejectionUse(kind, member.Rejects, call.Location));
        return uses;

        void AddHead(BoundExpr head, SourceLocation location, bool inBody)
        {
            if (SyntaxView.Of(head.Syntax) is not { } syntax)
                return;
            if (Binding.ResultFlow.Branches(syntax)
                && (analysis.Facts.TypeOf(syntax) is null || RejectionHeads.UncarriedValueType(head, func, channels, analysis) is not null))
                return;
            foreach (var leaf in Binding.ResultFlow.LiveLeaves(syntax, analysis))
            {
                if (DescribeRejectionUse(leaf, location, analysis) is { } use)
                {
                    if (ReferenceEquals(leaf.Node, syntax.Node)
                        || JudgeIn(channels, use.Variant, use.Union, analysis.RejectionScope).Verdict == HeadVerdict.Resolved)
                        uses.Add(use with { InBody = inBody });
                    continue;
                }
                // Flat bound sources have their qualified kinds counted in ChannelObligationsOf.
                if (ReferenceEquals(leaf.Node, syntax.Node) && RejectionHeads.HasBoundValueSource(leaf, analysis))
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

        if (_analysis is not null && func.Body is { } body)
        {
            var accepted = func.ChannelsIn(_analysis.RejectionDomains);
            foreach (var fold in HirWalk.DescendantsAndSelf(body).OfType<BoundMatch>().Where(m => m.IsFold))
            {
                var landing = fold.Arms.SelectMany(arm => LandingSites.In(arm.Body.Syntax, _analysis, includeStoredElements: true))
                    .FirstOrDefault(site => RejectionChannels.AcceptedAt(accepted, site.Type, site.Declaring, _analysis).Count > 0);
                if (landing.Node is not null)
                    _diagnostics.Add(new Diagnostic(DiagnosticCodes.InvalidStructuralFold,
                        "A fold arm cannot pass a rejection from a checked value to the caller. Check the value before the fold or handle the rejection here.",
                        DiagnosticSeverity.Error, landing.Node.Location));
            }
        }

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
            var entry = CheckCarriers.EntryRejections(func, channels, _analysis!);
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
            if (RejectionHeads.UncarriedValueType(head, function, channels, analysis) is not { } type)
                continue;
            var diagnostic = new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection value of '{type}' is not carried by 'rejects {channels.Spelling}' in function '{function.Name}'",
                DiagnosticSeverity.Error, head.Location);
            _diagnostics.Add(diagnostic);
            if (!RejectionHeads.HasBoundValueSource(head, analysis))
                DeferredRejectionDiagnostics[diagnostic] = head.Syntax;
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
        if (func.IsExtern || _analysis is not { } analysis)
            return;
        var scope = analysis.RejectionScope;
        var heads = func.Checks.SelectMany(check => Binding.ResultFlow.Leaves(check.Rejects)).Select(head => (head, IsCheck: true))
            .Concat(func.Body is null ? [] : FindRejectStatements(func.Body).Select(reject => (head: reject.Error, IsCheck: false)));
        foreach (var (head, isCheck) in heads)
        {
            var unwrapped = HirBinder.Unwrap(head);
            var (form, judged) = RejectionHeads.ReadClauseFreeReject(head, analysis);
            // The type checker reports a check head whose written owner does not resolve, such as one an import leaves out.
            if (isCheck && judged?.Verdict is HeadVerdict.UnknownOwner or HeadVerdict.UnknownMember)
                continue;
            if (judged is not null
                && (judged.Kind is { } kind ? [kind] : judged.Candidates).Any(k => scope.Domains.IsForeignPrivate(k.Group)))
                continue;
            if (judged?.Verdict == HeadVerdict.Outside && unwrapped is BoundCall && form is { Owner: null } bare
                && _symbols.PrivateDeclarationSpelled(bare.Variant) is { Syntax: FunctionDeclarationSyntax } hidden)
            {
                _diagnostics.Add(SymbolTable.PrivateReference(hidden, TypeChecker.BareVariantNameLocation(head)));
                continue;
            }
            var spelling = form?.Spelling ?? head.Spelling;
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
            if (form is not { Owner: null } || unwrapped is BoundRecord or BoundMap)
                DeferredRejectionDiagnostics[diagnostic] = head.Syntax;
        }
    }

    private static string ClauseHelp(HeadJudgment judged, string member, ModuleAnalysis analysis)
    {
        if (judged is { Verdict: HeadVerdict.Resolved, Kind: { Group: { IsError: true } or { IsAliasRejection: true } } owned })
            return $"Declare `rejects {owned.Spelling}`.";
        if (judged.Verdict == HeadVerdict.Outside)
        {
            var hiddenOwners = TypeChecker.HiddenOwners(analysis.Module, analysis, member);
            if (hiddenOwners is [var hidden] && (hidden.IsError || hidden.IsAliasRejection) && hidden.DeclaringModule is { } declaring)
                return $"Add `{hidden.Name}` to the import of `{declaring}`, and declare `rejects {hidden.Name}.{member}`.";
            if (hiddenOwners.Count == 0)
                return $"Declare `{member}` in an error, and declare a `rejects` clause that names that error.";
        }
        return "Declare a `rejects` clause that carries it.";
    }

    private sealed record ChannelObligations(
        ChannelSet Channels,
        IReadOnlyList<RejectionKind> Raised,
        IReadOnlyList<RejectionKind> HandedOn,
        IReadOnlyList<RejectionKind> Demonstrated,
        IReadOnlyList<(string Spelled, SourceLocation At)> Outside,
        IReadOnlyList<(string Spelled, IReadOnlyList<RejectionKind> Candidates, SourceLocation At)> Ambiguous,
        IReadOnlyList<(RejectionForm Form, SourceLocation At, bool InBody)> UnknownOwners);

    private static ChannelObligations? ChannelObligationsOf(
        BoundFunctionDecl func, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions, bool includeSingleOwner = false,
        Dictionary<SyntaxNode, IReadOnlyList<RejectionKind>>? aliasEntryOnly = null,
        HashSet<CallExpressionSyntax>? skippedCalls = null)
    {
        if (func.EffectiveRejects is null)
            return null;
        var index = analysis.RejectionDomains;
        var channels = func.ChannelsIn(index);
        if (channels.HasProblem || channels.Groups.Count == 0)
            return null;
        var landed = LandingsInFunction(func, analysis)
            .SelectMany(landing => RejectionChannels.AcceptedAt(channels, landing.Type, landing.Declaring, analysis))
            .ToList();
        var heads = HeadsOf(func).ToList();
        var branchResults = new List<SyntaxView>();
        foreach (var head in heads)
            if (SyntaxView.Of(head.Syntax) is { } headView
                && ResultFlow.Branches(headView) && analysis.Facts.TypeOf(headView) is not null
                && RejectionHeads.UncarriedValueType(head, func, channels, analysis) is null)
                branchResults.AddRange(ResultFlow.LiveLeaves(headView, analysis));
        var valueKinds = heads.Where(head => SyntaxView.Of(head.Syntax) is not { } v || !ResultFlow.Branches(v))
            .SelectMany(head => RejectionHeads.ValueKinds(head, analysis))
            .Concat(branchResults.SelectMany(result => RejectionHeads.ValueKinds(result, analysis)))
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
        var unknownOwners = new List<(RejectionForm, SourceLocation, bool)>();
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
                unknownOwners.Add((judged.Form, use.Location, use.InBody));
            else
                outside.Add((use.Union is null ? use.Variant : $"{use.Union}.{use.Variant}", use.Location));
        }
        foreach (var kind in landed.Concat(valueKinds))
            AddKind(raised, kind);

        var handedOn = CollectHandedOn(func, channels, index, analysis, conversions, aliasEntryOnly, skippedCalls);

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
        FunctionDeclarationSyntax func, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions, bool includeSingleOwner = false,
        Dictionary<SyntaxNode, IReadOnlyList<RejectionKind>>? aliasEntryOnly = null,
        HashSet<CallExpressionSyntax>? skippedCalls = null) =>
        ChannelObligationsOf(
            (BoundFunctionDecl)HirBinder.BindDeclarationsOver(analysis.Module, analysis, [func])[0],
            analysis, conversions, includeSingleOwner, aliasEntryOnly, skippedCalls);

    private static List<RejectionKind> CollectHandedOn(
        BoundFunctionDecl func, ChannelSet channels, VariantDomainIndex index, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions,
        Dictionary<SyntaxNode, IReadOnlyList<RejectionKind>>? aliasEntryOnly,
        HashSet<CallExpressionSyntax>? skippedCalls)
    {
        var handedOn = new List<RejectionKind>();
        foreach (var site in UnhandledInFunction(func, conversions, analysis).Calls)
        {
            if (skippedCalls?.Contains(site.Call) == true)
                continue;
            if ((analysis.Facts.ReceiverFunctionOf(site.Call)
                    ?? (site.Call.Target is { } callTarget ? analysis.Facts.SymbolOf(callTarget) : null))
                    is not Binding.Symbol.Declaration declaration
                || analysis.ModuleNamed(declaration.Module) is not { } calleeModule
                || VariantDomains.TryModuleSyntax(calleeModule)?.Declarations.OfType<FunctionDeclarationSyntax>()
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
                    aliasEntryOnly ??= new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance));
            }
            foreach (var kind in carried)
                if (!hostOnly.Any(hostKind => hostKind.SameAs(kind)) && !handedOn.Any(k => k.SameAs(kind)))
                    handedOn.Add(kind);
        }
        return handedOn;
    }

    internal static IReadOnlyList<RejectionKind> RejectionsRequiringEvidence(
        FunctionDeclarationSyntax function, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions) =>
        RejectionsRequiringEvidence(
            (BoundFunctionDecl)HirBinder.BindDeclarationsOver(analysis.Module, analysis, [function])[0],
            analysis, conversions);

    internal static IReadOnlyList<RejectionKind> RejectionsRequiringEvidence(
        BoundFunctionDecl function, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions)
    {
        var judged = ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true);
        return judged is null ? [] : judged.Raised.Concat(judged.HandedOn)
            .GroupBy(kind => kind.Identity, StringComparer.Ordinal)
            .Select(group => group.First()).ToList();
    }

    internal static IReadOnlyList<RejectionKind> HandedOnRejections(
        FunctionDeclarationSyntax function, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions,
        HashSet<CallExpressionSyntax> skipped) =>
        ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true, skippedCalls: skipped)?.HandedOn ?? [];

    internal static IReadOnlyList<RejectionKind> HandedOnRejections(
        BoundFunctionDecl function, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions,
        HashSet<CallExpressionSyntax> skipped) =>
        ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true, skippedCalls: skipped)?.HandedOn ?? [];

    internal static IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> TemporalConversions(ModuleAnalysis analysis) =>
        TemporalRejectionSites.Collect(analysis.Module, analysis).ByNode;

    internal static IReadOnlyList<RejectionKind> AliasEntryOnlyRejections(
        FunctionDeclarationSyntax function, ChannelSet channels, ModuleAnalysis analysis) =>
        AliasEntryOnlyRejections(function, channels, analysis, conversions: null,
            new Dictionary<SyntaxNode, IReadOnlyList<RejectionKind>>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance));

    internal static IReadOnlyList<RejectionKind> AliasEntryOnlyRejections(
        BoundFunctionDecl function, ChannelSet channels, ModuleAnalysis analysis) =>
        AliasEntryOnlyRejections(function, channels, analysis, conversions: null,
            new Dictionary<SyntaxNode, IReadOnlyList<RejectionKind>>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance));

    private static IReadOnlyList<RejectionKind> AliasEntryOnlyRejections(
        BoundFunctionDecl function, ChannelSet channels, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member>? conversions,
        Dictionary<SyntaxNode, IReadOnlyList<RejectionKind>> cache)
    {
        var key = function.Synthesized ? null : function.Syntax;
        if (key is not null && cache.TryGetValue(key, out var known))
            return known;
        // Preserve the channel on a cycle until semantic analysis reports it.
        if (key is not null)
            cache.Add(key, []);
        var entry = CheckCarriers.EntryRejections(function, channels, analysis, includeRecordChecks: false);
        if (entry.Count == 0)
            return entry;

        conversions ??= TemporalRejectionSites.Collect(analysis.Module, analysis).ByNode;
        var judged = ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true, aliasEntryOnly: cache);
        if (judged is null)
            return [];
        var body = judged.Raised.Concat(judged.HandedOn).ToList();
        var result = entry.Where(kind => !body.Any(bodyKind => bodyKind.SameAs(kind))).ToList();
        if (key is not null)
            cache[key] = result;
        return result;
    }

    private static IReadOnlyList<RejectionKind> AliasEntryOnlyRejections(
        FunctionDeclarationSyntax function, ChannelSet channels, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member>? conversions,
        Dictionary<SyntaxNode, IReadOnlyList<RejectionKind>> cache)
    {
        var key = function.Node;
        if (cache.TryGetValue(key, out var known))
            return known;
        // Preserve the channel on a cycle until semantic analysis reports it.
        cache.Add(key, []);
        var entry = CheckCarriers.EntryRejections(function, channels, analysis, includeRecordChecks: false);
        if (entry.Count == 0)
            return entry;

        conversions ??= TemporalRejectionSites.Collect(analysis.Module, analysis).ByNode;
        var judged = ChannelObligationsOf(function, analysis, conversions, includeSingleOwner: true, aliasEntryOnly: cache);
        if (judged is null)
            return [];
        var body = judged.Raised.Concat(judged.HandedOn).ToList();
        return cache[key] = entry.Where(kind => !body.Any(bodyKind => bodyKind.SameAs(kind))).ToList();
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
        // A `reject` in the body is an expression, and the expression reports the refusal of its qualifier.
        foreach (var (form, at, inBody) in judged.UnknownOwners)
            if (QualifierRefusals.OfOwner(_analysis, form, at) is not { } refusal)
                _diagnostics.Add(RejectionHeads.UnknownOwner(form, $"function '{func.Name}'", at));
            else if (!inBody)
                _diagnostics.Add(refusal);
        foreach (var (spelled, at) in judged.Outside)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ClosedRejectionSetViolation,
                $"Rejection '{spelled}' is not one of `rejects {clause}` in function '{func.Name}'",
                DiagnosticSeverity.Error,
                at));
        }
        var entry = CheckCarriers.EntryRejections(func, judged.Channels, _analysis!);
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
        if (function.RejectsClauseLocation is not { } start || channels.Entries.Count == 0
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
            var entryStart = entry.Location;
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
                    string.Join(" | ", live.Select(kind => $"{entry.Spelling}.{kind.Variant.Name}"))));
            lastLiveEnd = entryEnd;
        }
        if (deadStart is not null)
            changes.Add(new SourceChange(lastLiveEnd ?? start, end, ""));
        return new SourceFix(lastLiveEnd is null ? "Remove the unused rejects clause" : "Remove dead rejection kinds", changes);
    }

    internal static string? MissingRejectionHelp(BoundFunctionDecl function, string kind, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions) =>
        MissingRejectionHelp(UnhandledInFunction(function, conversions, analysis).Conversions, kind, analysis);

    internal static string? MissingRejectionHelp(FunctionDeclarationSyntax function, string kind, ModuleAnalysis analysis,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions) =>
        MissingRejectionHelp(RejectionSites.UnhandledInFunction(function, conversions, analysis).Conversions, kind, analysis);

    private static string? MissingRejectionHelp(
        IReadOnlyList<(CallExpressionSyntax Call, TemporalMembers.Member Member)> sites, string kind, ModuleAnalysis analysis)
    {
        foreach (var (call, member) in sites)
            foreach (var name in TemporalMembers.RejectionKindsOf(member.Receiver, member.Name))
                if (kind == name || kind == $"{member.Rejects}.{name}")
                    return $"Line {call.Location.Line}, column {call.Location.Column}. {TemporalRejectionSites.Explain(call, member, analysis)}";
        return null;
    }

    private HashSet<string>? GetErrorVariants(string errorTypeName)
    {
        var entry = _symbols.ResolveType(errorTypeName);
        if (entry?.Syntax is ErrorDeclarationSyntax errorDecl)
            return ExternContracts.GetEffectiveErrorVariantNames(
                entry.ModuleName,
                errorDecl.Name ?? errorTypeName,
                [.. errorDecl.Variants.Select(VariantCase.Of)],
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
        string Variant, string? Union, SourceLocation Location, RejectionKind? CarriedKind = null)
    {
        public bool InBody { get; init; }
    }

    private static RejectionUse? DescribeRejectionUse(BoundExpr error, SourceLocation location, ModuleAnalysis? analysis = null) =>
        analysis is not null && RejectionHeads.ReadsValue(error, analysis)
            ? null
            : RejectionForms.ResolveNamed(error) is { } form
                ? new RejectionUse(form.Variant, form.Owner, location)
                : null;

    private static RejectionUse? DescribeRejectionUse(SyntaxView error, SourceLocation location, ModuleAnalysis? analysis = null) =>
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
                case HeadVerdict.UnknownOwner when QualifierRefusals.OfOwner(_analysis, judged.Form, use.Location) is { } refusal:
                    // A `reject` in the body is an expression, and the expression reports the refusal of its qualifier.
                    if (!use.InBody)
                        _diagnostics.Add(refusal);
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
}
