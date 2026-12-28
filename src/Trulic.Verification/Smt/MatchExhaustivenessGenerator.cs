using System.Collections.Generic;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

internal static class MatchExhaustivenessGenerator
{
    public static void Run(
        string sourceFile, BoundModule hir,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results, List<Diagnostic> diagnostics) =>
        ModuleVcSubject.RunAll(CollectSubjects(sourceFile, hir), verifiedProofs, results, diagnostics);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        string sourceFile,
        BoundModule hir)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var root in hir.CodeRoots())
        {
            if (root.Copy) continue;
            foreach (var (site, match) in hir.MatchSitesIn(root))
                CollectMatch(sourceFile, hir, root, site, match, subjects);
        }
        return subjects;
    }

    private static void CollectMatch(
        string sourceFile,
        BoundModule hir,
        CodeRoot root,
        BoundSite site,
        BoundMatch match,
        List<ModuleVcSubject> subjects)
    {
        if (!match.Arms.Any(a => a.Guard is not null)
            || hir.GuardCoverSubjectOf(match, site) is not { } modeled
            || !hir.GuardCoverOwns(match, modeled)) return;
        var declaredTypeName = modeled.DeclaredTypeName;
        var subjectType = modeled.TypeName;
        var subjectVariants = modeled.Variants;

        if (hir.ClosedByUnguardedArms(match, subjectVariants?.Select(v => v.Name).ToList(), modeled.Coverage))
            return;

        var unmodelledContext = hir.GuardCoverContextDecline(match, modeled, site, root.ContextName);

        var otherNames = hir.GuardCoverOtherNames(match, modeled, site)
            .Select(name => (Name: name, DeclaredTypeName: site.Scope[name]))
            .ToList();

        subjects.Add(new ModuleVcSubject(
            EntryName: $"vc.match.{root.EntryScope ?? root.ContextName}.{match.Location.Line}_{match.Location.Column}",
            SourceFile: sourceFile,
            Line: match.Location.Line,
            Column: match.Location.Column,
            TargetFunction: root.TargetFqn,
            Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeMatch(
                s, hir, root.ContextName, match, modeled.Name, subjectType,
                declaredTypeName, subjectVariants, otherNames, unmodelledContext, ctx.Diagnostics)));
    }

    private static VerificationResult DischargeMatch(
        ModuleVcSubject subject,
        BoundModule hir,
        string contextName,
        BoundMatch match,
        string subjectName,
        string subjectType,
        string declaredTypeName,
        IReadOnlyList<EffectiveVariant>? subjectVariants,
        IReadOnlyList<(string Name, string DeclaredTypeName)> otherNames,
        string? unmodelledContext,
        List<Diagnostic> diagnostics)
    {
        var entryName = subject.EntryName;
        var sourceFile = subject.SourceFile;
        var target = subject.TargetFunction;
        VerificationResult? result = null;

        try
        {
            if (unmodelledContext is not null)
            {
                throw new EncoderUnknownException(
                    $"match exhaustiveness is not encoded here: {unmodelledContext}");
            }

            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var sort = SmtTypeMapping.SortFor(ctx, subjectType);
            var subjectConst = ctx.MkConst("__match_subject", sort);
            var encoder = SmtEncoder.ForModuleVc(ctx, hir);

            encoder.NoteInput(subjectConst, subjectType);
            var env = new Dictionary<string, Expr> { [subjectName] = subjectConst };
            var otherConsts = new List<(string Name, Expr Const, string DeclaredTypeName)>();
            foreach (var (name, otherDeclared) in otherNames)
            {
                var otherConst = ctx.MkConst(
                    $"__guard_{name}", SmtTypeMapping.SortFor(ctx, hir.Analysis.BaseTypeName(otherDeclared)));
                encoder.NoteInput(otherConst, hir.Analysis.BaseTypeName(otherDeclared));
                env[name] = otherConst;
                otherConsts.Add((name, otherConst, otherDeclared));
            }

            var coverage = encoder.ArmCoverage(
                match, subjectConst, env,
                subjectVariants is null ? null : subjectType,
                subjectVariants);

            using var solver = SolverBounds.NewSolver(ctx);
            var legalInputs = new List<BoolExpr>();
            foreach (var (_, term, typeName) in otherConsts.Prepend((subjectName, subjectConst, declaredTypeName)))
            {
                var valueEnv = new Dictionary<string, Expr> { ["value"] = term };
                foreach (var check in hir.Checks(hir.Analysis.CollectInheritedChecks(typeName)))
                    legalInputs.Add(encoder.EncodeBool(check.Condition, valueEnv));
                if (encoder.RepresentableRange(term, hir.Analysis.BaseTypeName(typeName)) is { } range)
                    legalInputs.Add(range);
            }
            foreach (var axiom in encoder.DomainAxioms)
            {
                solver.Assert(axiom);
            }
            solver.Assert(legalInputs.ToArray());
            solver.Assert(ctx.MkNot(coverage));
            IReadOnlyList<SmtEncoder.InputCase> cases = subjectVariants is null
                ? []
                : SmtEncoder.CasesWithoutPayload(ctx, encoder, subjectConst, subjectType, subjectVariants);
            var status = encoder.CheckWitness(solver, legalInputs.Concat(encoder.DomainAxioms),
                [.. cases.SelectMany(option => option.Terms), .. env.Values]);

            switch (status)
            {
                case Status.UNSATISFIABLE:
                    result = new VerificationResult(
                        EntryName: entryName,
                        SourceFile: sourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Verified,
                        TargetFunction: target,
                        Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                        Tier: VcTier.Fast);
                    break;
                case Status.SATISFIABLE:
                    var model = solver.Model;
                    if (subjectVariants is not null)
                    {
                        // The checks of a payload shape the example that is shown. They do not decide the claim.
                        var decided = encoder.DomainAxioms.Count;
                        var full = SmtEncoder.CasesOf(ctx, encoder, subjectConst, subjectType, subjectVariants);
                        solver.Assert([.. encoder.DomainAxioms.Skip(decided)]);
                        if (solver.Check([.. full.SelectMany(option => option.Terms), .. env.Values], needBindings: false) == Status.SATISFIABLE)
                            (cases, model) = (full, solver.Model);
                    }
                    (string Text, WitnessModel Witness) Shown(string name, Expr term)
                    {
                        var (text, witness) = name == subjectName && cases.FirstOrDefault(option => option.HeldIn(model)) is { } held
                            ? SmtEncoder.ShowCase(encoder, model, held.Variant, held.Readings)
                            : (encoder.Show(model, term), null);
                        if (name == subjectName && subjectVariants is not null)
                            text = $"{MatchVariantModel.WitnessOwner(hir.Analysis, subjectType, declaredTypeName)}.{text}";
                        return (text, witness ?? new WitnessModel(WitnessKind.Primitive, PrimitiveValue: text));
                    }
                    var inputs = otherConsts.Select(other => (other.Name, other.Const)).Prepend((Name: subjectName, Const: subjectConst))
                        .Select(input => (input.Name, Shown: Shown(input.Name, input.Const))).ToList();
                    result = new VerificationResult(
                        EntryName: entryName,
                        SourceFile: sourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Failed,
                        Message: $"match in `{contextName}` is not exhaustive: no arm matches "
                            + string.Join(", ", inputs.Select(input => $"{input.Name} = {input.Shown.Text}")),
                        TargetFunction: target,
                        Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                        Reason: VerificationFailureReason.MatchInputUncovered,
                        Witness: new WitnessModel(WitnessKind.Shape, Fields: inputs.ToDictionary(
                            input => input.Name, input => input.Shown.Witness)),
                        Tier: VcTier.Fast);
                    break;
                default:
                    result = new VerificationResult(
                        EntryName: entryName,
                        SourceFile: sourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Unverified,
                        Message: $"solver returned unknown for match exhaustiveness{SolverUnknown.Describe(solver.ReasonUnknown)}",
                        TargetFunction: target,
                        Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                        Reason: SolverUnknown.Classify(solver.ReasonUnknown),
                        Tier: VcTier.Fast);
                    break;
            }
        }
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
        {
            result = new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Refused,
                Message: $"refused by match-exhaustiveness encoder: {ex.Message}",
                TargetFunction: target,
                Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                Reason: ModuleVcGenerator.RefusalReasonFor(ex),
                Tier: VcTier.Fast);
        }
        catch (System.Exception ex)
        {
            if (ex is EncoderResourceException) throw;
            result = new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Unverified,
                Message: $"encoder failure: {ex.Message}",
                TargetFunction: target,
                Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                Reason: VerificationFailureReason.EncoderError,
                Tier: VcTier.Fast);
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "match exhaustiveness", target, ex.Message, match.Location, sourceFile));
        }

        return result!;
    }

}
