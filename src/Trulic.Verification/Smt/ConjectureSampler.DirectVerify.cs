using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private sealed class DirectRejectStatementException : Exception
    {
        public DirectRejectStatementException(
            RejectStatement statement, FunctionDecl owner, Dictionary<string, object> local)
            : base("direct verify rejected by reject statement")
        {
            Statement = statement;
            Owner = owner;
            Local = local;
        }

        public RejectStatement Statement { get; }
        public FunctionDecl Owner { get; }
        public Dictionary<string, object> Local { get; }
    }

    private enum DirectRowOutcome
    {
        Verified,
        Failed,
        Defect,
        Unknown,
    }

    private sealed record RowInputBinding(string? Name, int Position, AstNode Expr);

    private sealed record VerifiedRowPlan(
        string TargetFqn,
        string EntryName,
        int Line,
        int Column,
        VerifyAssertion Assertion,
        ModuleAnalysis RowOwnerAnalysis,
        FunctionDecl? BaselineOwnerFunction,
        TypeAliasDecl? BaselineOwnerAlias,
        string OwnerModuleName,
        RowInputBinding[] Inputs);

    internal sealed record BaselineModuleEntry(
        ModuleDecl RewrittenModule,
        ModuleAnalysis Analysis,
        IReadOnlyDictionary<SourceLocation, RejectionHandling> HandlingForms,
        IReadOnlyDictionary<string, FunctionDecl> FunctionsByName,
        IReadOnlyDictionary<string, TypeAliasDecl> AliasesByName);

    internal sealed class DirectVerifySession
    {
        private static readonly IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> EmptyBranchTables =
            new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(0, StringComparer.Ordinal);

        private static readonly Dictionary<string, object> EmptyEnv = new(0, StringComparer.Ordinal);

        private readonly IReadOnlyList<ModuleDecl> _baselineModules;
        private readonly Dictionary<string, int> _baselineIndexByName;
        private readonly IReadOnlyDictionary<string, ModuleDecl> _baselineLookup;
        private readonly IReadOnlyDictionary<(string Module, string Function), bool> _baselineCalleeEmits;
        private readonly CallGraph _baselineCallGraph;
        private readonly Dictionary<string, SymbolTable> _baselineTables;
        private readonly ConcurrentDictionary<string, BaselineModuleEntry?> _baselineEntries = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<(string TargetFqn, string EntryName), VerifiedRowPlan?> _rowPlans = new();

        public DirectVerifySession(IReadOnlyList<ModuleDecl> baselineModules)
        {
            _baselineModules = baselineModules;
            _baselineIndexByName = new Dictionary<string, int>(baselineModules.Count, StringComparer.Ordinal);
            for (var i = 0; i < baselineModules.Count; i++)
                _baselineIndexByName[baselineModules[i].Name] = i;
            _baselineLookup = UfcsRewriter.BuildModuleLookup(baselineModules);
            _baselineCalleeEmits = UfcsRewriter.BuildCalleeEmits(baselineModules);
            _baselineCallGraph = CallGraph.Build(baselineModules);

            var injectedErrors = ExternContracts.InjectedErrors(baselineModules);
            _baselineTables = new Dictionary<string, SymbolTable>(baselineModules.Count, StringComparer.Ordinal);
            foreach (var module in baselineModules)
            {
                var table = new SymbolTable(module.Name);
                table.ShareInjectedErrors(injectedErrors);
                table.Register(module);
                _baselineTables[module.Name] = table;
            }
            foreach (var module in baselineModules)
            {
                var table = _baselineTables[module.Name];
                foreach (var import in module.Imports)
                {
                    if (string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal))
                        continue;
                    if (_baselineTables.TryGetValue(import.ModulePath, out var sourceTable))
                        table.ImportFrom(sourceTable, import);
                }
            }
        }

        internal CallGraph BaselineCallGraph => _baselineCallGraph;

        internal BaselineModuleEntry? GetBaselineEntry(string moduleName) =>
            _baselineEntries.GetOrAdd(moduleName, BuildBaselineEntry);

        private BaselineModuleEntry? BuildBaselineEntry(string moduleName)
        {
            if (!_baselineIndexByName.TryGetValue(moduleName, out var index))
                return null;
            var rawMod = _baselineModules[index];
            if (rawMod.IsExtern || rawMod.ImplPaths.Count > 0)
                return null;
            try
            {
                var table = _baselineTables[moduleName];
                var pre = PreRewriteCache.ComputeUncached(
                    rawMod, _baselineModules, _baselineLookup, _baselineCalleeEmits, table);
                var rewrittenMod = pre.FirstRewrittenWithSymbols
                    ?? UfcsRewriter.RewriteModule(
                        rawMod, table, allModules: _baselineModules, moduleLookup: _baselineLookup,
                        calleeEmits: _baselineCalleeEmits,
                        bareVariantValues: pre.BareVariants,
                        bareConstructions: pre.BareConstructions,
                        guardedPaths: pre.GuardedPaths);
                var modulesWithRewritten = new ModuleDecl[_baselineModules.Count];
                for (var i = 0; i < _baselineModules.Count; i++)
                    modulesWithRewritten[i] = i == index ? rewrittenMod : _baselineModules[i];
                var analysis = ModuleAnalysis.Build(rewrittenMod, modulesWithRewritten);
                var handlingForms = RejectionSites.HandlingFormsByLocation(rewrittenMod);
                var fns = new Dictionary<string, FunctionDecl>(StringComparer.Ordinal);
                var aliases = new Dictionary<string, TypeAliasDecl>(StringComparer.Ordinal);
                foreach (var decl in rewrittenMod.Declarations)
                {
                    if (decl is FunctionDecl fn) fns[fn.Name] = fn;
                    else if (decl is TypeAliasDecl alias) aliases[alias.Name] = alias;
                }
                return new BaselineModuleEntry(rewrittenMod, analysis, handlingForms, fns, aliases);
            }
#pragma warning disable CA1031 // Unsupported modules decline direct interpretation and fall back to Roslyn.
            catch (Exception)
#pragma warning restore CA1031
            {
                return null;
            }
        }

        public ExecutionStage.RunFragment? TryRunVariant(
            MutationVariant variant,
            ModuleAnalysisSet? variantAnalyses,
            IReadOnlySet<(string TargetFunction, string EntryName)> selected,
            CancellationToken cancellationToken)
        {
            if (variantAnalyses is null || selected.Count == 0)
                return null;

            string? mutatedFqn = null;
            FunctionDecl? varFn = null;
            ModuleAnalysis? variantAnalysis = null;
            IReadOnlyDictionary<SourceLocation, RejectionHandling>? variantHandling = null;
            ModuleAnalysisSet? fullScopeAnalyses = null;

            if (variant.SubjectKind == MutationSubjectKind.Function)
            {
                variantAnalysis = variantAnalyses.TryForName(variant.Module.Name);
                if (variantAnalysis is null)
                    return null;

                var funcName = variant.TargetFqn[(variant.TargetFqn.LastIndexOf('.') + 1)..];
                if (!variantAnalysis.FunctionsByName.TryGetValue(funcName, out varFn)
                    || varFn.Kind == FunctionKind.Extern
                    || varFn.Body is null
                    || varFn.Capabilities.Count > 0
                    || ContainsEmitStatement(varFn))
                {
                    return null;
                }
                mutatedFqn = variant.TargetFqn;
                variantHandling = RejectionSites.HandlingFormsByLocation(variantAnalysis.Module);
            }
            else if (variant.SubjectKind is MutationSubjectKind.TypeAlias or MutationSubjectKind.Shape
                or MutationSubjectKind.Entity or MutationSubjectKind.Union)
            {
                if (variantAnalyses.TryForName(variant.Module.Name) is null)
                    return null;
                fullScopeAnalyses = variantAnalyses;
            }
            else
            {
                return null;
            }

            var plans = new List<VerifiedRowPlan>(selected.Count);
            foreach (var (targetFqn, entryName) in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var plan = GetOrBuildRowPlan(targetFqn, entryName, cancellationToken);
                if (plan is null)
                    return null;
                plans.Add(plan);
            }

            if (variant.SubjectKind is MutationSubjectKind.TypeAlias or MutationSubjectKind.Shape or MutationSubjectKind.Entity)
            {
                // Emitted C# re-checks held values inside container parameters at function entry;
                // defer to Roslyn so container-element domain checks cannot diverge.
                foreach (var plan in plans)
                {
                    if (plan.BaselineOwnerFunction is { } ownerFn && HasGenericContainerParameter(ownerFn))
                        return null;
                }
            }

            var results = new List<VerificationResult>(plans.Count);
            foreach (var plan in plans)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = new DirectVerifyCallContext(
                    this, mutatedFqn, varFn, variantAnalysis, variantHandling, fullScopeAnalyses, cancellationToken);
                var outcome = EvaluateRow(plan, ctx);
                if (outcome == DirectRowOutcome.Unknown)
                    return null;

                var state = outcome switch
                {
                    DirectRowOutcome.Verified => VerificationState.Verified,
                    DirectRowOutcome.Failed => VerificationState.Failed,
                    DirectRowOutcome.Defect => VerificationState.Unverified,
                    _ => VerificationState.Unverified,
                };
                var message = outcome == DirectRowOutcome.Defect ? "direct verify defect" : null;
                results.Add(new VerificationResult(
                    plan.EntryName, "", plan.Line, plan.Column, state,
                    Message: message,
                    TargetFunction: plan.TargetFqn));
            }

            return new ExecutionStage.RunFragment(
                Array.Empty<CompilerDiagnostic>(), results, EmptyBranchTables, Executed: true);
        }

        private VerifiedRowPlan? GetOrBuildRowPlan(
            string targetFqn, string entryName, CancellationToken cancellationToken) =>
            _rowPlans.GetOrAdd((targetFqn, entryName), key => BuildAndVerifyRowPlan(key.TargetFqn, key.EntryName, cancellationToken));

        private VerifiedRowPlan? BuildAndVerifyRowPlan(
            string targetFqn, string entryName, CancellationToken cancellationToken)
        {
            var declTarget = CheckOwners.DeclarationTarget(targetFqn);
            var isCheckTarget = !string.Equals(declTarget, targetFqn, StringComparison.Ordinal);
            var modName = MutationScope.ResolveModuleName(targetFqn, _baselineIndexByName.ContainsKey);
            if (modName is null)
                return null;

            var entry = GetBaselineEntry(modName);
            if (entry is null)
                return null;

            if (declTarget.Length <= modName.Length + 1)
                return null;
            var memberName = declTarget[(modName.Length + 1)..];

            if (isCheckTarget)
            {
                if (!entry.AliasesByName.TryGetValue(memberName, out var alias))
                    return null;
                VerifyAssertion? matchedAliasAssertion = null;
                foreach (var block in alias.VerifyBlocks)
                {
                    for (var i = 0; i < block.Assertions.Count; i++)
                    {
                        var candidateName = VerifyEntryNaming.AliasEntryName(alias.Name, block.Name, i, block.Assertions.Count);
                        if (string.Equals(candidateName, entryName, StringComparison.Ordinal))
                        {
                            matchedAliasAssertion = block.Assertions[i];
                            break;
                        }
                    }
                    if (matchedAliasAssertion is not null) break;
                }
                if (matchedAliasAssertion is null || matchedAliasAssertion.Inputs.Count != 1)
                    return null;
                if (matchedAliasAssertion.Expected.RejectsValue is null
                    && matchedAliasAssertion.Expected.EqualityValue is null)
                    return null;

                var aliasPlan = new VerifiedRowPlan(
                    targetFqn,
                    entryName,
                    matchedAliasAssertion.Location.Line,
                    matchedAliasAssertion.Location.Column,
                    matchedAliasAssertion,
                    entry.Analysis,
                    BaselineOwnerFunction: null,
                    BaselineOwnerAlias: alias,
                    OwnerModuleName: modName,
                    Inputs: [new RowInputBinding(null, 0, matchedAliasAssertion.Inputs[0])]);

                var aliasBaselineCtx = new DirectVerifyCallContext(
                    this, null, null, null, null, null, cancellationToken);
                return EvaluateRow(aliasPlan, aliasBaselineCtx) == DirectRowOutcome.Verified ? aliasPlan : null;
            }

            if (!entry.FunctionsByName.TryGetValue(memberName, out var fn))
                return null;

            if (fn.Kind == FunctionKind.Extern
                || fn.Body is null
                || fn.Capabilities.Count > 0
                || TransitionClaimFunctions.IsHidden(fn)
                || _baselineCalleeEmits.GetValueOrDefault((modName, fn.Name)))
            {
                return null;
            }

            VerifyAssertion? matchedAssertion = null;
            foreach (var block in fn.VerifyBlocks)
            {
                for (var i = 0; i < block.Assertions.Count; i++)
                {
                    var candidateName = VerifyEntryNaming.EntryName(fn.Name, block.Name, i, block.Assertions.Count);
                    if (string.Equals(candidateName, entryName, StringComparison.Ordinal))
                    {
                        matchedAssertion = block.Assertions[i];
                        break;
                    }
                }
                if (matchedAssertion is not null) break;
            }
            if (matchedAssertion is null)
                return null;

            var expected = matchedAssertion.Expected;
            if (expected.EmitsValues is not null || expected.TaggedWith is not null)
                return null;
            if (expected.EqualityValue is null
                && expected.RejectsValue is null
                && expected.PatternItems is not { Count: > 0 })
            {
                return null;
            }

            if (matchedAssertion.Inputs.Count != fn.Params.Count)
                return null;

            var bindings = new RowInputBinding[matchedAssertion.Inputs.Count];
            for (var i = 0; i < matchedAssertion.Inputs.Count; i++)
            {
                var input = matchedAssertion.Inputs[i];
                if (input is FieldAssignment named)
                {
                    if (named.Path.Count != 1 || named.Key is not null)
                        return null;
                    bindings[i] = new RowInputBinding(named.Path[0], -1, named.Value);
                }
                else
                {
                    bindings[i] = new RowInputBinding(null, i, input);
                }
            }

            var plan = new VerifiedRowPlan(
                targetFqn,
                entryName,
                matchedAssertion.Location.Line,
                matchedAssertion.Location.Column,
                matchedAssertion,
                entry.Analysis,
                BaselineOwnerFunction: fn,
                BaselineOwnerAlias: null,
                OwnerModuleName: modName,
                Inputs: bindings);

            // Self-verification gate: only accept rows the interpreter proves Verified on baseline.
            var baselineCtx = new DirectVerifyCallContext(
                this, null, null, null, null, null, cancellationToken);
            return EvaluateRow(plan, baselineCtx) == DirectRowOutcome.Verified ? plan : null;
        }

        private static DirectRowOutcome EvaluateAliasRow(
            VerifiedRowPlan plan, DirectVerifyCallContext ctx)
        {
            var activeAnalysis = ctx.TryGetAnalysis(plan.OwnerModuleName) ?? plan.RowOwnerAnalysis;
            var activeMod = activeAnalysis.Module;
            var aliasName = plan.BaselineOwnerAlias!.Name;
            var activeAlias = activeMod.Declarations.OfType<TypeAliasDecl>()
                .FirstOrDefault(a => string.Equals(a.Name, aliasName, StringComparison.Ordinal));
            if (activeAlias is null)
                return DirectRowOutcome.Unknown;

            var assertion = plan.Assertion;
            if (ctx.HasFullScopeAnalyses)
            {
                assertion = FindAliasAssertion(activeAlias, plan.EntryName) ?? plan.Assertion;
            }

            var dummyFn = new FunctionDecl(
                FunctionKind.Pure, aliasName, Array.Empty<ParamDecl>(), activeAlias.BaseType,
                null, Array.Empty<string>(), Array.Empty<CheckClause>(), Array.Empty<VerifyBlock>(),
                null, null, Array.Empty<string>(), activeAlias.Location);
            var rowInterp = new Interpreter(
                dummyFn, activeAnalysis.FunctionsByName, handlingForms: null, activeAnalysis,
                directVerify: true, directCalls: ctx);

            object inputVal;
            try
            {
                inputVal = rowInterp.Eval(assertion.Inputs[0], EmptyEnv);
            }
            catch (OperationCanceledException) { throw; }
            catch (DefectException)
            {
                return DirectRowOutcome.Defect;
            }
            catch (LandingThrewException)
            {
                return DirectRowOutcome.Defect;
            }
#pragma warning disable CA1031 // Unsupported alias input falls back to Roslyn.
            catch (Exception)
#pragma warning restore CA1031
            {
                return DirectRowOutcome.Unknown;
            }

            var chain = AliasRejectionKinds.ChainOf(activeAlias, activeMod, activeAnalysis);
            var scope = RejectionScope.For(activeMod, activeAnalysis.VisibleModules.ToList());
            string? failedIdentity = null;

            // Validate checks from base alias to derived alias, matching emitted C# constructor order.
            for (var c = chain.Count - 1; c >= 0; c--)
            {
                var (chainModName, chainAlias) = chain[c];
                if (chainAlias.Checks.Count == 0) continue;
                var checkAnalysis = ctx.TryGetAnalysis(chainModName) ?? activeAnalysis;
                var checkInterp = ReferenceEquals(checkAnalysis, activeAnalysis)
                    ? rowInterp
                    : new Interpreter(
                        dummyFn, checkAnalysis.FunctionsByName, handlingForms: null, checkAnalysis,
                        directVerify: true, directCalls: ctx);
                var valueEnv = ValueEnv(inputVal);
                foreach (var check in chainAlias.Checks)
                {
                    object holdsObj;
                    try
                    {
                        holdsObj = checkInterp.Eval(check.Condition, valueEnv);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (DefectException)
                    {
                        return DirectRowOutcome.Defect;
                    }
                    catch (LandingThrewException)
                    {
                        return DirectRowOutcome.Defect;
                    }
#pragma warning disable CA1031 // Unsupported alias check falls back to Roslyn.
                    catch (Exception)
#pragma warning restore CA1031
                    {
                        return DirectRowOutcome.Unknown;
                    }
                    if (holdsObj is not bool holds)
                        return DirectRowOutcome.Unknown;
                    if (!holds)
                    {
                        var kind = AliasRejectionKinds.KindOf(check, chainModName, chainAlias, scope);
                        if (kind is null)
                            return DirectRowOutcome.Unknown;
                        failedIdentity = kind.Identity;
                        break;
                    }
                }
                if (failedIdentity is not null) break;
            }

            if (assertion.Expected.RejectsValue is { } expectedRejection)
            {
                if (failedIdentity is null)
                    return DirectRowOutcome.Failed;
                var expectedId = AliasRejectionKinds.RowIdentity(expectedRejection, chain, scope);
                if (expectedId is null)
                    return DirectRowOutcome.Unknown;
                return string.Equals(failedIdentity, expectedId, StringComparison.Ordinal)
                    ? DirectRowOutcome.Verified
                    : DirectRowOutcome.Failed;
            }

            if (failedIdentity is not null)
                return DirectRowOutcome.Defect;

            if (assertion.Expected.EqualityValue is { } expectedExpr)
            {
                try
                {
                    var rhs = rowInterp.Eval(expectedExpr, EmptyEnv);
                    return ValueEquals(inputVal, rhs) ? DirectRowOutcome.Verified : DirectRowOutcome.Failed;
                }
                catch (OperationCanceledException) { throw; }
#pragma warning disable CA1031 // Unsupported alias expected expression falls back to Roslyn.
                catch (Exception)
#pragma warning restore CA1031
                {
                    return DirectRowOutcome.Unknown;
                }
            }

            return DirectRowOutcome.Unknown;
        }

        private static VerifyAssertion? FindAliasAssertion(TypeAliasDecl alias, string entryName)
        {
            foreach (var block in alias.VerifyBlocks)
            {
                for (var i = 0; i < block.Assertions.Count; i++)
                {
                    if (string.Equals(
                            VerifyEntryNaming.AliasEntryName(alias.Name, block.Name, i, block.Assertions.Count),
                            entryName, StringComparison.Ordinal))
                    {
                        return block.Assertions[i];
                    }
                }
            }
            return null;
        }

        private static VerifyAssertion? FindFunctionAssertion(FunctionDecl fn, string entryName)
        {
            foreach (var block in fn.VerifyBlocks)
            {
                for (var i = 0; i < block.Assertions.Count; i++)
                {
                    if (string.Equals(
                            VerifyEntryNaming.EntryName(fn.Name, block.Name, i, block.Assertions.Count),
                            entryName, StringComparison.Ordinal))
                    {
                        return block.Assertions[i];
                    }
                }
            }
            return null;
        }

        private static DirectRowOutcome EvaluateRow(VerifiedRowPlan plan, DirectVerifyCallContext ctx)
        {
            if (plan.BaselineOwnerAlias is not null)
                return EvaluateAliasRow(plan, ctx);

            var resolved = ctx.ResolveTarget(plan.TargetFqn);
            if (resolved is null)
                return DirectRowOutcome.Unknown;
            var (fn, fnAnalysis, fnHandling) = resolved.Value;
            if (fn.Body is null)
                return DirectRowOutcome.Unknown;

            var rowAnalysis = ctx.HasFullScopeAnalyses ? fnAnalysis : plan.RowOwnerAnalysis;
            var assertion = plan.Assertion;
            var inputs = plan.Inputs;
            if (ctx.HasFullScopeAnalyses && FindFunctionAssertion(fn, plan.EntryName) is { } activeAssertion
                && activeAssertion.Inputs.Count == plan.Inputs.Length)
            {
                assertion = activeAssertion;
                inputs = new RowInputBinding[activeAssertion.Inputs.Count];
                for (var i = 0; i < activeAssertion.Inputs.Count; i++)
                {
                    var input = activeAssertion.Inputs[i];
                    if (input is FieldAssignment { Path.Count: 1, Key: null } named)
                        inputs[i] = new RowInputBinding(named.Path[0], -1, named.Value);
                    else if (input is FieldAssignment)
                        return DirectRowOutcome.Unknown;
                    else
                        inputs[i] = new RowInputBinding(null, i, input);
                }
            }

            var rowInterp = new Interpreter(
                ctx.HasFullScopeAnalyses ? fn : plan.BaselineOwnerFunction!,
                rowAnalysis.FunctionsByName,
                handlingForms: null,
                rowAnalysis,
                directVerify: true,
                directCalls: ctx);

            var callEnv = new Dictionary<string, object>(fn.Params.Count, StringComparer.Ordinal);
            try
            {
                foreach (var binding in inputs)
                {
                    var value = rowInterp.Eval(binding.Expr, EmptyEnv);
                    if (binding.Name is not null)
                    {
                        var found = false;
                        for (var p = 0; p < fn.Params.Count; p++)
                        {
                            if (string.Equals(fn.Params[p].Name, binding.Name, StringComparison.Ordinal))
                            {
                                found = true;
                                break;
                            }
                        }
                        if (!found)
                            return DirectRowOutcome.Unknown;
                        callEnv[binding.Name] = value;
                    }
                    else
                    {
                        if ((uint)binding.Position >= (uint)fn.Params.Count)
                            return DirectRowOutcome.Unknown;
                        callEnv[fn.Params[binding.Position].Name] = value;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (LandingRejectedException)
            {
                return DirectRowOutcome.Defect;
            }
            catch (LandingThrewException)
            {
                return DirectRowOutcome.Defect;
            }
            catch (DefectException)
            {
                return DirectRowOutcome.Defect;
            }
#pragma warning disable CA1031 // Unsupported input evaluation falls back to Roslyn.
            catch (Exception)
#pragma warning restore CA1031
            {
                return DirectRowOutcome.Unknown;
            }

            var returnsResult = ExternContracts.GetEffectiveRejects(fn) is not null;
            var fnInterp = new Interpreter(
                fn, fnAnalysis.FunctionsByName, fnHandling, fnAnalysis,
                directVerify: true, directCalls: ctx);

            object actual;
            try
            {
                fnInterp.Enter(fn);
                try
                {
                    Interpreter.RequireChecksPass(fn, callEnv, fnInterp);
                    actual = fnInterp.EvalBlock(fn.Body, callEnv);
                }
                finally
                {
                    fnInterp.Leave();
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (InterpreterUnknownException)
            {
                return DirectRowOutcome.Unknown;
            }
            catch (DefectException)
            {
                return DirectRowOutcome.Defect;
            }
            catch (LandingThrewException)
            {
                return DirectRowOutcome.Defect;
            }
            catch (SampleRejectedException rejected)
            {
                var ownerReturnsResult = ExternContracts.GetEffectiveRejects(rejected.Owner) is not null;
                if (assertion.Expected.RejectsValue is { } expectedRejection)
                {
                    return MatchesExpectedRejection(
                        rowAnalysis, fn, fnAnalysis, rowInterp, ctx, expectedRejection,
                        rejected.Owner, rejected.Check.RejectsExpr, rejected.Arguments);
                }
                return returnsResult && ownerReturnsResult
                    ? DirectRowOutcome.Failed
                    : DirectRowOutcome.Defect;
            }
            catch (DirectRejectStatementException rejected)
            {
                var ownerReturnsResult = ExternContracts.GetEffectiveRejects(rejected.Owner) is not null;
                if (assertion.Expected.RejectsValue is { } expectedRejection)
                {
                    return MatchesExpectedRejection(
                        rowAnalysis, fn, fnAnalysis, rowInterp, ctx, expectedRejection,
                        rejected.Owner, rejected.Statement.Error, rejected.Local);
                }
                return returnsResult && ownerReturnsResult
                    ? DirectRowOutcome.Failed
                    : DirectRowOutcome.Defect;
            }
#pragma warning disable CA1031 // Unknown interpreter escapes fall back to Roslyn unless they are known runtime defects.
            catch (Exception escaped)
#pragma warning restore CA1031
            {
                return DefectOf(escaped) is not null ? DirectRowOutcome.Defect : DirectRowOutcome.Unknown;
            }

            try
            {
                var expected = assertion.Expected;
                if (expected.RejectsValue is not null)
                    return DirectRowOutcome.Failed;

                if (expected.EqualityValue is { } eqExpr)
                {
                    var rhs = rowInterp.Eval(eqExpr, EmptyEnv);
                    return Compare(actual, rhs, expected.ComparisonOp)
                        ? DirectRowOutcome.Verified
                        : DirectRowOutcome.Failed;
                }

                if (expected.PatternItems is { Count: > 0 } items)
                {
                    foreach (var item in items)
                    {
                        if (item.Predicate is not null && item.Field is null)
                        {
                            if (!rowInterp.EvalPredicate(item.Predicate, fn.ReturnType, actual, EmptyEnv))
                                return DirectRowOutcome.Failed;
                        }
                        else if (item.Field is { Path.Count: >= 1, Key: null } field)
                        {
                            var current = actual;
                            for (var p = 0; p < field.Path.Count; p++)
                            {
                                var next = rowInterp.ReadMemberValue(current, field.Path[p]);
                                if (next is null)
                                    return DirectRowOutcome.Unknown;
                                current = next;
                            }
                            var expectedFieldVal = rowInterp.Eval(field.Value, EmptyEnv);
                            if (!ValueEquals(current, expectedFieldVal))
                                return DirectRowOutcome.Failed;
                        }
                        else
                        {
                            return DirectRowOutcome.Unknown;
                        }
                    }
                    return DirectRowOutcome.Verified;
                }

                return DirectRowOutcome.Unknown;
            }
            catch (OperationCanceledException) { throw; }
            catch (LandingRejectedException)
            {
                return DirectRowOutcome.Defect;
            }
            catch (LandingThrewException)
            {
                return DirectRowOutcome.Defect;
            }
            catch (DefectException)
            {
                return DirectRowOutcome.Defect;
            }
#pragma warning disable CA1031 // Unsupported expectation evaluation falls back to Roslyn.
            catch (Exception)
#pragma warning restore CA1031
            {
                return DirectRowOutcome.Unknown;
            }
        }

        private static DirectRowOutcome MatchesExpectedRejection(
            ModuleAnalysis rowOwnerAnalysis,
            FunctionDecl targetFn,
            ModuleAnalysis targetAnalysis,
            Interpreter rowInterp,
            DirectVerifyCallContext ctx,
            AstNode expectedRejection,
            FunctionDecl rejectedOwner,
            AstNode actualRejectExpr,
            IReadOnlyDictionary<string, object> rejectedEnv)
        {
            try
            {
                if (RejectionForms.Resolve(actualRejectExpr) is not { } actualForm)
                    return DirectRowOutcome.Unknown;

                var ownerAnalysis = ctx.AnalysisForFunction(rejectedOwner) ?? targetAnalysis;
                var ownerDeclaring = ownerAnalysis.Module;
                var ownerScope = RejectionScope.For(ownerDeclaring, ownerAnalysis.VisibleModules.ToList());

                RejectionKind? actualKind;
                if (ExternContracts.GetEffectiveRejects(rejectedOwner) is not null)
                {
                    actualKind = RejectionHeads.Judge(
                            actualForm, RejectionChannels.Of(rejectedOwner, ownerScope.Domains), ownerScope)
                        is { Verdict: HeadVerdict.Resolved, Kind: { } resolved } ? resolved : null;
                }
                else
                {
                    actualKind = RejectionHeads.ThrowingCheckKinds(rejectedOwner, ownerAnalysis).Kinds
                        .FirstOrDefault(k => string.Equals(k.Variant.Name, actualForm.Variant, StringComparison.Ordinal));
                }
                if (actualKind is null)
                    return DirectRowOutcome.Unknown;

                var expectedId = RowRejectionIdentity(targetFn, rowOwnerAnalysis, aliasOwner: null, expectedRejection);
                if (expectedId is null)
                {
                    if (ExternContracts.GetEffectiveRejects(targetFn) is null
                        && RejectionForms.Resolve(expectedRejection) is { } expectedFormThrowing)
                    {
                        var throwingKind = RejectionHeads.ThrowingCheckKinds(targetFn, rowOwnerAnalysis).Kinds
                            .FirstOrDefault(k => string.Equals(k.Variant.Name, expectedFormThrowing.Variant, StringComparison.Ordinal));
                        expectedId = throwingKind?.Identity;
                    }
                }
                if (expectedId is null)
                    return DirectRowOutcome.Unknown;
                if (!string.Equals(expectedId, actualKind.Identity, StringComparison.Ordinal))
                    return DirectRowOutcome.Failed;

                if (RejectionForms.Resolve(expectedRejection) is not { } expectedForm)
                    return DirectRowOutcome.Unknown;
                if (!expectedForm.HasPayload)
                    return DirectRowOutcome.Verified;

                var actualPayloadExprs = RejectionForms.PayloadOf(actualForm, actualKind);
                var expectedPayloadExprs = PayloadExpressions(expectedForm, actualKind);
                if (actualPayloadExprs is null || expectedPayloadExprs is null
                    || actualPayloadExprs.Count != expectedPayloadExprs.Count)
                {
                    return DirectRowOutcome.Unknown;
                }

                var payloadInterp = new Interpreter(
                    rejectedOwner, ownerAnalysis.FunctionsByName, handlingForms: null, ownerAnalysis,
                    directVerify: true, directCalls: ctx);
                var payloadEnv = new Dictionary<string, object>(rejectedEnv, StringComparer.Ordinal);
                for (var i = 0; i < actualPayloadExprs.Count; i++)
                {
                    var actualVal = payloadInterp.Eval(actualPayloadExprs[i], payloadEnv);
                    var expectedVal = rowInterp.Eval(expectedPayloadExprs[i], EmptyEnv);
                    if (!ValueEquals(actualVal, expectedVal))
                        return DirectRowOutcome.Failed;
                }
                return DirectRowOutcome.Verified;
            }
            catch (OperationCanceledException) { throw; }
#pragma warning disable CA1031 // Unsupported input evaluation falls back to Roslyn.
            catch (Exception)
#pragma warning restore CA1031
            {
                return DirectRowOutcome.Unknown;
            }
        }

        private static bool HasGenericContainerParameter(FunctionDecl fn)
        {
            for (var i = 0; i < fn.Params.Count; i++)
            {
                if (fn.Params[i].Type.TypeArgs.Count > 0)
                    return true;
            }
            return false;
        }

        private static bool ContainsEmitStatement(AstNode root)
        {
            if (root is EmitStatement) return true;
            foreach (var child in AstWalk.Children(root))
                if (ContainsEmitStatement(child)) return true;
            return false;
        }
    }

    private sealed class DirectVerifyCallContext
    {
        private const int MaxSteps = 200_000;

        private readonly DirectVerifySession _session;
        private readonly string? _mutatedFqn;
        private readonly FunctionDecl? _mutatedFn;
        private readonly ModuleAnalysis? _mutatedAnalysis;
        private readonly IReadOnlyDictionary<SourceLocation, RejectionHandling>? _mutatedHandling;
        private readonly ModuleAnalysisSet? _fullScopeAnalyses;
        private readonly Dictionary<string, IReadOnlyDictionary<SourceLocation, RejectionHandling>> _scopeHandlingCache = new(StringComparer.Ordinal);
        private readonly CancellationToken _cancellationToken;
        private readonly HashSet<string> _active = new(StringComparer.Ordinal);
        private int _steps;

        public DirectVerifyCallContext(
            DirectVerifySession session,
            string? mutatedFqn,
            FunctionDecl? mutatedFn,
            ModuleAnalysis? mutatedAnalysis,
            IReadOnlyDictionary<SourceLocation, RejectionHandling>? mutatedHandling,
            ModuleAnalysisSet? fullScopeAnalyses,
            CancellationToken cancellationToken)
        {
            _session = session;
            _mutatedFqn = mutatedFqn;
            _mutatedFn = mutatedFn;
            _mutatedAnalysis = mutatedAnalysis;
            _mutatedHandling = mutatedHandling;
            _fullScopeAnalyses = fullScopeAnalyses;
            _cancellationToken = cancellationToken;
        }

        public bool HasFullScopeAnalyses => _fullScopeAnalyses is not null;

        public void Step()
        {
            var current = ++_steps;
            if ((current & 0xFFF) == 0)
                _cancellationToken.ThrowIfCancellationRequested();
            if (current > MaxSteps)
                throw new InterpreterUnknownException("direct verify step budget exceeded");
        }

        public ModuleAnalysis? TryGetAnalysis(string moduleName)
        {
            if (_fullScopeAnalyses?.TryForName(moduleName) is { } scoped)
                return scoped;
            if (_mutatedAnalysis is not null
                && string.Equals(_mutatedAnalysis.Module.Name, moduleName, StringComparison.Ordinal))
            {
                return _mutatedAnalysis;
            }
            return _session.GetBaselineEntry(moduleName)?.Analysis;
        }

        public ModuleAnalysis? AnalysisForFunction(FunctionDecl function)
        {
            if (_mutatedFn is not null && ReferenceEquals(function, _mutatedFn))
                return _mutatedAnalysis;
            if (_fullScopeAnalyses is not null)
            {
                foreach (var mod in _fullScopeAnalyses.Modules)
                {
                    if (_fullScopeAnalyses.TryForName(mod.Name) is { } ana
                        && ana.FunctionsByName.TryGetValue(function.Name, out var candidate)
                        && ReferenceEquals(candidate, function))
                    {
                        return ana;
                    }
                }
            }
            return null;
        }

        public (FunctionDecl Fn, ModuleAnalysis Analysis, IReadOnlyDictionary<SourceLocation, RejectionHandling> Handling)?
            ResolveTarget(string fqn)
        {
            if (_mutatedFqn is not null
                && string.Equals(fqn, _mutatedFqn, StringComparison.Ordinal)
                && _mutatedFn is not null
                && _mutatedAnalysis is not null
                && _mutatedHandling is not null)
            {
                return (_mutatedFn, _mutatedAnalysis, _mutatedHandling);
            }

            var dot = fqn.LastIndexOf('.');
            if (dot <= 0) return null;
            var modName = fqn[..dot];
            var funcName = fqn[(dot + 1)..];

            if (_fullScopeAnalyses?.TryForName(modName) is { } scopedAnalysis
                && scopedAnalysis.FunctionsByName.TryGetValue(funcName, out var scopedFn))
            {
                if (!_scopeHandlingCache.TryGetValue(modName, out var scopedHandling))
                    _scopeHandlingCache[modName] = scopedHandling = RejectionSites.HandlingFormsByLocation(scopedAnalysis.Module);
                return (scopedFn, scopedAnalysis, scopedHandling);
            }

            var entry = _session.GetBaselineEntry(modName);
            if (entry is null || !entry.FunctionsByName.TryGetValue(funcName, out var fn))
                return null;
            return (fn, entry.Analysis, entry.HandlingForms);
        }

        public object Evaluate(
            Interpreter caller,
            FunctionDecl owner,
            CallExpr call,
            Dictionary<string, object> env,
            ModuleDecl? checkOwner)
        {
            var (qualifier, name) = call.Target switch
            {
                IdentifierExpr identifier => ((string?)null, identifier.Name),
                QualifiedIdentifierExpr qualified => (
                    string.Join(".", qualified.Parts.Take(qualified.Parts.Count - 1)),
                    qualified.Parts[^1]),
                _ => throw new InterpreterUnknownException("direct verify call target"),
            };

            var callerModule = checkOwner?.Name ?? caller.OwnerModuleName
                ?? throw new InterpreterUnknownException("direct verify call has no declaring module");
            var target = _session.BaselineCallGraph.Resolve(qualifier, name, callerModule);
            if (target is null)
                throw new InterpreterUnknownException($"direct verify call `{name}` could not be resolved");

            var resolved = ResolveTarget(target);
            if (resolved is null)
                throw new InterpreterUnknownException($"direct verify target `{target}` is unavailable");

            var (callee, calleeAnalysis, calleeHandling) = resolved.Value;
            if (callee.Body is null || callee.Kind == FunctionKind.Extern || callee.Capabilities.Count > 0)
                throw new InterpreterUnknownException($"direct verify call `{target}` has no pure executable body");
            if (call.Arguments.Count != callee.Params.Count)
                throw new InterpreterUnknownException($"direct verify call `{target}` arity mismatch");

            var arguments = new Dictionary<string, object>(callee.Params.Count, StringComparer.Ordinal);
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                var arg = call.Arguments[i];
                if (arg is FieldAssignment { Path.Count: 1, Key: null } named)
                    arguments[named.Path[0]] = caller.Eval(named.Value, env);
                else if (arg is FieldAssignment)
                    throw new InterpreterUnknownException("nested named argument in call");
                else
                    arguments[callee.Params[i].Name] = caller.Eval(arg, env);
            }

            if (!_active.Add(target))
                throw new InterpreterUnknownException($"recursive call `{target}`");
            try
            {
                var calleeInterp = new Interpreter(
                    callee, calleeAnalysis.FunctionsByName, calleeHandling, calleeAnalysis,
                    directVerify: true, directCalls: this);
                calleeInterp.Enter(callee);
                try
                {
                    Interpreter.RequireChecksPass(callee, arguments, calleeInterp);
                    return calleeInterp.EvalBlock(callee.Body, arguments);
                }
                finally
                {
                    calleeInterp.Leave();
                }
            }
            finally
            {
                _active.Remove(target);
            }
        }
    }

    private sealed partial class Interpreter
    {
        internal string? OwnerModuleName => _analysis?.Module.Name;

        internal object? ReadMemberValue(object value, string name) => Member(value, name);

        private RecordValue? TryEvalDirectExample(QualifiedIdentifierExpr q, Dictionary<string, object> env)
        {
            if (_analysis is null || q.Parts.Count < 2 || env.ContainsKey(q.Parts[0]))
                return null;

            var exampleName = q.Parts[^1];
            var typeName = q.Parts[^2];
            var moduleQualifier = q.Parts.Count > 2
                ? string.Join(".", q.Parts.Take(q.Parts.Count - 2))
                : null;

            foreach (var mod in _analysis.VisibleModules)
            {
                if (moduleQualifier is not null
                    && !string.Equals(mod.Name, moduleQualifier, StringComparison.Ordinal)
                    && !mod.Name.EndsWith("." + moduleQualifier, StringComparison.Ordinal))
                {
                    continue;
                }
                foreach (var decl in mod.Declarations)
                {
                    IReadOnlyList<FieldDecl>? fields = null;
                    IReadOnlyList<ExampleBlock>? examples = null;
                    string? declName = null;
                    if (decl is ShapeDecl s && string.Equals(s.Name, typeName, StringComparison.Ordinal))
                    {
                        declName = s.Name;
                        fields = s.Fields;
                        examples = s.Examples;
                    }
                    else if (decl is EntityDecl e && string.Equals(e.Name, typeName, StringComparison.Ordinal))
                    {
                        declName = e.Name;
                        fields = e.Fields;
                        examples = e.Examples;
                    }
                    if (declName is null || fields is null || examples is null)
                        continue;

                    ExampleBlock? example = null;
                    for (var i = 0; i < examples.Count; i++)
                    {
                        if (string.Equals(examples[i].Name, exampleName, StringComparison.Ordinal))
                        {
                            example = examples[i];
                            break;
                        }
                    }
                    if (example is null) continue;
                    if (example.Assignments.Any(a => a.Path.Count != 1 || a.Key is not null))
                        return null;

                    var ownerAnalysis = _directCalls?.TryGetAnalysis(mod.Name) ?? _analysis;
                    var exampleInterp = ReferenceEquals(ownerAnalysis, _analysis)
                        ? this
                        : new Interpreter(
                            _enclosing, ownerAnalysis.FunctionsByName, handlingForms: null, ownerAnalysis,
                            directVerify: true, directCalls: _directCalls);
                    var empty = new Dictionary<string, object>(0, StringComparer.Ordinal);
                    var values = new Dictionary<string, object>(fields.Count, StringComparer.Ordinal);
                    foreach (var field in fields)
                    {
                        var assignment = example.Assignments.FirstOrDefault(a => string.Equals(a.Path[0], field.Name, StringComparison.Ordinal));
                        if (assignment is not null)
                            values[field.Name] = exampleInterp.Eval(assignment.Value, empty);
                        else if (field.Default is { } fallback)
                            values[field.Name] = exampleInterp.Eval(fallback, empty);
                        else
                            return null;
                    }
                    return new RecordValue(declName, values, EqualityFieldsOf(decl));
                }
            }
            return null;
        }

        private List<object> EvalDirectListRepeat(IReadOnlyList<AstNode> arguments, Dictionary<string, object> env)
        {
            var item = Eval(arguments[0], env);
            if (Eval(arguments[1], env) is not BigInteger count)
                throw new InterpreterUnknownException("List.Repeat count is not Integer");
            if (count < 0 || count > 10_000)
                throw new InterpreterUnknownException("List.Repeat count out of direct bounds");
            var n = (int)count;
            var list = new List<object>(n);
            for (var i = 0; i < n; i++)
                list.Add(item);
            return list;
        }

        private bool TryDirectPatternTakes(
            AstNode pattern, object subject, Dictionary<string, object> bindings, out bool matched)
        {
            matched = false;
            switch (pattern)
            {
                case IdentifierExpr id when ExpressionTypes.IsBinder(id):
                    bindings[id.Name] = subject;
                    matched = true;
                    return true;

                case IdentifierExpr id when subject is VariantValue vv:
                    matched = string.Equals(vv.Variant, id.Name, StringComparison.Ordinal)
                        && (vv.Payload is null || vv.Payload.Count == 0);
                    return true;

                case QualifiedIdentifierExpr { Parts.Count: >= 2 } qid when subject is VariantValue vv:
                    if (qid.Parts.Count >= 3 && string.Equals(qid.Parts[^2], "Variants", StringComparison.Ordinal))
                        matched = string.Equals(vv.Union, qid.Parts[^3], StringComparison.Ordinal)
                            && string.Equals(vv.Variant, qid.Parts[^1], StringComparison.Ordinal);
                    else
                        matched = string.Equals(vv.Union, qid.Parts[^2], StringComparison.Ordinal)
                            && string.Equals(vv.Variant, qid.Parts[^1], StringComparison.Ordinal);
                    return true;

                case BindingPattern bp:
                    if (!PatternTakes(bp.Case, subject, bindings))
                    {
                        matched = false;
                        return true;
                    }
                    bindings[bp.Name.Name] = subject;
                    matched = true;
                    return true;

                case UnaryExpr { Operator: "-", Operand: LiteralExpr }:
                    matched = ValueEquals(subject, Eval(pattern, bindings));
                    return true;

                case BinaryExpr when ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { } leading:
                    matched = Compare(subject, Eval(leading.Operand, bindings), leading.Operator);
                    return true;

                case CallExpr call when subject is VariantValue vv:
                {
                    string? expectedUnion;
                    string expectedVariant;
                    switch (call.Target)
                    {
                        case IdentifierExpr id:
                            expectedUnion = null;
                            expectedVariant = id.Name;
                            break;
                        case QualifiedIdentifierExpr { Parts.Count: >= 2 } qid:
                            expectedVariant = qid.Parts[^1];
                            expectedUnion = qid.Parts.Count >= 3 && string.Equals(qid.Parts[^2], "Variants", StringComparison.Ordinal)
                                ? qid.Parts[^3]
                                : qid.Parts[^2];
                            break;
                        default:
                            return false;
                    }
                    if ((expectedUnion is not null && !string.Equals(vv.Union, expectedUnion, StringComparison.Ordinal))
                        || !string.Equals(vv.Variant, expectedVariant, StringComparison.Ordinal)
                        || vv.Payload is null
                        || vv.Payload.Count != call.Arguments.Count)
                    {
                        matched = false;
                        return true;
                    }
                    for (var i = 0; i < call.Arguments.Count; i++)
                    {
                        if (!PatternTakes(call.Arguments[i], vv.Payload[i], bindings))
                        {
                            matched = false;
                            return true;
                        }
                    }
                    matched = true;
                    return true;
                }

                case ConstructExpr ctor when subject is VariantValue vv:
                {
                    var typeName = ctor.Type.Name;
                    var lastDot = typeName.LastIndexOf('.');
                    var expectedVariant = lastDot >= 0 ? typeName[(lastDot + 1)..] : typeName;
                    if (!string.Equals(vv.Variant, expectedVariant, StringComparison.Ordinal))
                    {
                        matched = false;
                        return true;
                    }
                    var fields = _analysis?.EffectiveVariantsOf(vv.Union)
                        ?.FirstOrDefault(v => string.Equals(v.Name, vv.Variant, StringComparison.Ordinal))?.PayloadFields;
                    if (fields is null || vv.Payload is null)
                        return false;
                    foreach (var assign in ctor.Assignments)
                    {
                        if (assign.Path.Count != 1 || assign.Key is not null)
                            return false;
                        var fieldIdx = -1;
                        for (var f = 0; f < fields.Count; f++)
                        {
                            if (string.Equals(fields[f], assign.Path[0], StringComparison.Ordinal))
                            {
                                fieldIdx = f;
                                break;
                            }
                        }
                        if (fieldIdx < 0 || fieldIdx >= vv.Payload.Count)
                            return false;
                        if (!PatternTakes(assign.Value, vv.Payload[fieldIdx], bindings))
                        {
                            matched = false;
                            return true;
                        }
                    }
                    matched = true;
                    return true;
                }

                case ConstructExpr ctor when subject is RecordValue rec:
                {
                    var typeName = ctor.Type.Name;
                    var lastDot = typeName.LastIndexOf('.');
                    var expectedType = lastDot >= 0 ? typeName[(lastDot + 1)..] : typeName;
                    if (!string.IsNullOrEmpty(expectedType)
                        && !string.Equals(rec.TypeName, expectedType, StringComparison.Ordinal))
                    {
                        matched = false;
                        return true;
                    }
                    foreach (var assign in ctor.Assignments)
                    {
                        if (assign.Path.Count != 1 || assign.Key is not null
                            || !rec.Fields.TryGetValue(assign.Path[0], out var fieldVal))
                        {
                            return false;
                        }
                        if (!PatternTakes(assign.Value, fieldVal, bindings))
                        {
                            matched = false;
                            return true;
                        }
                    }
                    matched = true;
                    return true;
                }

                case SomeExpr some:
                    if (subject is not SomeValue sv || some.NoPayload)
                    {
                        matched = false;
                        return true;
                    }
                    matched = PatternTakes(some.Value, sv.Value, bindings);
                    return true;

                case NoneExpr:
                    matched = subject is NoneValue;
                    return true;

                default:
                    return false;
            }
        }

        private static bool TryEvalDirectListProperty(
            System.Collections.IList list, string name, out object? value)
        {
            value = null;
            switch (name)
            {
                case "Head":
                case "FirstOrNone":
                    value = list.Count > 0 ? new SomeValue(list[0]!) : NoneValue.Instance;
                    return true;
                case "Last":
                    value = list.Count > 0 ? new SomeValue(list[list.Count - 1]!) : NoneValue.Instance;
                    return true;
                case "Reverse":
                {
                    var reversed = new List<object>(list.Count);
                    for (var i = list.Count - 1; i >= 0; i--) reversed.Add(list[i]!);
                    value = reversed;
                    return true;
                }
                case "Distinct":
                {
                    var distinct = new List<object>();
                    foreach (var item in list)
                    {
                        if (item is null) continue;
                        var seen = false;
                        for (var j = 0; j < distinct.Count; j++)
                        {
                            if (ValueEquals(distinct[j], item)) { seen = true; break; }
                        }
                        if (!seen) distinct.Add(item);
                    }
                    value = distinct;
                    return true;
                }
                case "Flatten":
                {
                    var flat = new List<object>();
                    foreach (var item in list)
                    {
                        if (item is not System.Collections.IList inner)
                            return false;
                        foreach (var elem in inner)
                            flat.Add(elem!);
                    }
                    value = flat;
                    return true;
                }
                default:
                    return false;
            }
        }

        private bool TryEvalDirectIntrinsic(
            MemberAccessExpr member,
            IReadOnlyList<AstNode> arguments,
            Dictionary<string, object> env,
            out object result)
        {
            result = false;
            object receiver;
            try
            {
                receiver = Eval(member.Object, env);
            }
            catch (InterpreterUnknownException)
            {
                return false;
            }

            if (receiver is string text)
            {
                switch (member.MemberName)
                {
                    case "equalsIgnoringCase" when arguments.Count == 1 && Eval(arguments[0], env) is string other:
                        result = Trulic.Runtime.TrulicString.EqualsIgnoringCase(text, other);
                        return true;
                    case "replace" when arguments.Count == 2
                        && Eval(arguments[0], env) is string oldVal
                        && Eval(arguments[1], env) is string newVal:
                        result = Trulic.Runtime.TrulicString.Replace(text, oldVal, newVal);
                        return true;
                    case "slice" when arguments.Count == 2
                        && Eval(arguments[0], env) is BigInteger start
                        && Eval(arguments[1], env) is BigInteger count:
                        if (start < long.MinValue || start > long.MaxValue || count < long.MinValue || count > long.MaxValue)
                            throw new InterpreterUnknownException("slice index out of range");
                        result = Trulic.Runtime.TrulicString.Slice(text, (long)start, (long)count);
                        return true;
                    case "Trim" when arguments.Count == 0:
                        result = Trulic.Runtime.TrulicString.Trim(text);
                        return true;
                }
                return false;
            }

            if (receiver is System.Collections.IList list)
            {
                switch (member.MemberName)
                {
                    case "contains" when arguments.Count == 1:
                    {
                        var target = Eval(arguments[0], env);
                        foreach (var item in list)
                        {
                            if (item is not null && ValueEquals(item, target))
                            {
                                result = true;
                                return true;
                            }
                        }
                        result = false;
                        return true;
                    }
                    case "add" when arguments.Count == 1:
                    {
                        var added = new List<object>(list.Count + 1);
                        foreach (var item in list) added.Add(item!);
                        added.Add(Eval(arguments[0], env));
                        result = added;
                        return true;
                    }
                    case "join" when arguments.Count == 1 && Eval(arguments[0], env) is string sep:
                    {
                        var parts = new List<string>(list.Count);
                        foreach (var item in list)
                        {
                            if (item is not string s) return false;
                            parts.Add(s);
                        }
                        result = Trulic.Runtime.TrulicString.Join(parts, sep);
                        return true;
                    }
                    case "any" or "exists" or "some" when arguments.Count == 1 && arguments[0] is LambdaExpr anyLambda:
                    {
                        foreach (var item in list)
                        {
                            if (EvalLambda(anyLambda, item!, env) is not bool b)
                                throw new InterpreterUnknownException("list predicate did not return bool");
                            if (b) { result = true; return true; }
                        }
                        result = false;
                        return true;
                    }
                    case "all" or "forall" or "every" when arguments.Count == 1 && arguments[0] is LambdaExpr allLambda:
                    {
                        foreach (var item in list)
                        {
                            if (EvalLambda(allLambda, item!, env) is not bool b)
                                throw new InterpreterUnknownException("list predicate did not return bool");
                            if (!b) { result = false; return true; }
                        }
                        result = true;
                        return true;
                    }
                    case "filter" when arguments.Count == 1 && arguments[0] is LambdaExpr filterLambda:
                    {
                        var filtered = new List<object>();
                        foreach (var item in list)
                        {
                            if (EvalLambda(filterLambda, item!, env) is not bool b)
                                throw new InterpreterUnknownException("list filter did not return bool");
                            if (b) filtered.Add(item!);
                        }
                        result = filtered;
                        return true;
                    }
                    case "map" when arguments.Count == 1 && arguments[0] is LambdaExpr mapLambda:
                    {
                        var mapped = new List<object>(list.Count);
                        foreach (var item in list)
                            mapped.Add(EvalLambda(mapLambda, item!, env));
                        result = mapped;
                        return true;
                    }
                    case "count" when arguments.Count == 1 && arguments[0] is LambdaExpr countLambda:
                    {
                        var total = 0L;
                        foreach (var item in list)
                        {
                            if (EvalLambda(countLambda, item!, env) is not bool b)
                                throw new InterpreterUnknownException("list count predicate did not return bool");
                            if (b) total++;
                        }
                        result = (BigInteger)total;
                        return true;
                    }
                    case "fold" or "reduce" when arguments.Count == 2
                        && arguments[1] is LambdaExpr { Body: LambdaExpr innerLambda } outerLambda:
                    {
                        var acc = Eval(arguments[0], env);
                        foreach (var item in list)
                        {
                            var local = new Dictionary<string, object>(env, StringComparer.Ordinal)
                            {
                                [outerLambda.Parameter] = acc,
                                [innerLambda.Parameter] = item!,
                            };
                            EnterLambda();
                            try
                            {
                                acc = Eval(innerLambda.Body, local);
                            }
                            finally
                            {
                                Leave();
                            }
                        }
                        result = acc;
                        return true;
                    }
                    case "take" when arguments.Count == 1 && Eval(arguments[0], env) is BigInteger takeCount:
                    {
                        if (takeCount < 0 || takeCount > int.MaxValue)
                            throw new InterpreterUnknownException("take count out of range");
                        var n = Math.Min((int)takeCount, list.Count);
                        var taken = new List<object>(n);
                        for (var i = 0; i < n; i++) taken.Add(list[i]!);
                        result = taken;
                        return true;
                    }
                    case "drop" when arguments.Count == 1 && Eval(arguments[0], env) is BigInteger dropCount:
                    {
                        if (dropCount < 0 || dropCount > int.MaxValue)
                            throw new InterpreterUnknownException("drop count out of range");
                        var start = Math.Min((int)dropCount, list.Count);
                        var rest = new List<object>(list.Count - start);
                        for (var i = start; i < list.Count; i++) rest.Add(list[i]!);
                        result = rest;
                        return true;
                    }
                }
            }

            return false;
        }

        private object EvalLambda(LambdaExpr lambda, object item, Dictionary<string, object> env)
        {
            var local = new Dictionary<string, object>(env, StringComparer.Ordinal)
            {
                [lambda.Parameter] = item,
            };
            EnterLambda();
            try
            {
                return Eval(lambda.Body, local);
            }
            finally
            {
                Leave();
            }
        }
    }
}
