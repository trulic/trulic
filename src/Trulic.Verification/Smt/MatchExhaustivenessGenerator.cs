using System.Collections.Generic;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

internal static class MatchExhaustivenessGenerator
{
    public static void Run(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        var ctx = new ModuleVcDischargeContext(verifiedProofs, EmptyWitnesses, diagnostics);
        foreach (var subject in CollectSubjects(module, sourceFile, analysis))
            results.Add(subject.Discharge(subject, ctx));
    }

    private static readonly IReadOnlySet<string> EmptyWitnesses = new HashSet<string>(0);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            if (root.Copy) continue;
            foreach (var site in BoundSites.Collect(root, analysis, static n => n is MatchExpr))
                CollectMatch(sourceFile, analysis, root, site, (MatchExpr)site.Node, subjects);
        }
        return subjects;
    }

    private static void CollectMatch(
        string sourceFile,
        ModuleAnalysis analysis,
        CodeRoot root,
        BoundSite site,
        MatchExpr match,
        List<ModuleVcSubject> subjects)
    {
        if (MatchArmSubsumption.GuardCoverSubjectOf(match, site, analysis) is not { } modeled) return;
        var declaredTypeName = modeled.DeclaredTypeName;
        var subjectType = modeled.TypeName;
        var subjectVariants = modeled.Variants;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match,
                subjectVariants?.Select(v => v.Name).ToList(),
                subjectIsBoolean: false,
                subjectDomain: modeled.Coverage,
                analysis: analysis))
            return;

        if (!MatchArmSubsumption.GuardCoverOwns(match, modeled, analysis)) return;

        var unmodelledContext = MatchArmSubsumption.GuardCoverContextDecline(
            match, modeled, site, root.ContextName, analysis);

        var otherNames = MatchArmSubsumption.GuardCoverOtherNames(match, modeled, site, analysis)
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
                s, analysis, root.ContextName, match, modeled.Name, subjectType,
                declaredTypeName, subjectVariants, otherNames, unmodelledContext, ctx.Diagnostics)));
    }

    private static VerificationResult DischargeMatch(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        string contextName,
        MatchExpr match,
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
            var encoder = SmtEncoder.ForModuleVc(ctx, analysis);

            encoder.NoteInput(subjectConst, subjectType);
            var env = new Dictionary<string, Expr> { [subjectName] = subjectConst };
            var otherConsts = new List<(Expr Const, string DeclaredTypeName)>();
            foreach (var (name, otherDeclared) in otherNames)
            {
                var otherConst = ctx.MkConst(
                    $"__guard_{name}", SmtTypeMapping.SortFor(ctx, analysis.BaseTypeName(otherDeclared)));
                encoder.NoteInput(otherConst, analysis.BaseTypeName(otherDeclared));
                env[name] = otherConst;
                otherConsts.Add((otherConst, otherDeclared));
            }

            var coverage = encoder.ArmCoverage(
                match, subjectConst, env,
                subjectVariants is null ? null : subjectType,
                subjectVariants);

            using var solver = SolverBounds.NewSolver(ctx);
            var legalInputs = new List<BoolExpr>();
            foreach (var (term, typeName) in otherConsts.Prepend((subjectConst, declaredTypeName)))
            {
                var valueEnv = new Dictionary<string, Expr> { ["value"] = term };
                foreach (var clause in analysis.CollectInheritedChecks(typeName))
                    legalInputs.Add(encoder.EncodeBool(clause.Condition, valueEnv));
                if (encoder.RepresentableRange(term, analysis.BaseTypeName(typeName)) is { } range)
                    legalInputs.Add(range);
            }
            foreach (var axiom in encoder.DomainAxioms)
            {
                solver.Assert(axiom);
            }
            solver.Assert(legalInputs.ToArray());
            solver.Assert(ctx.MkNot(coverage));
            var recognisers = subjectVariants is null
                ? Array.Empty<Expr>()
                : subjectVariants.Select(variant =>
                    (Expr)ctx.MkApp(encoder.RecogniserFor(subjectConst, subjectType, variant.Name), subjectConst))
                    .ToArray();
            var status = encoder.CheckWitness(solver, legalInputs.Concat(encoder.DomainAxioms), [.. recognisers, .. env.Values]);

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
                    var uncovered = subjectVariants is not null
                        ? encoder.VariantInModel(solver.Model, subjectConst, subjectType, subjectVariants)
                        : null;
                    result = new VerificationResult(
                        EntryName: entryName,
                        SourceFile: sourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Failed,
                        Message: uncovered is null
                            ? $"match in `{contextName}` has uncovered input under guards (subject: {subjectType})"
                            : $"match in `{contextName}` has uncovered input under guards: no arm covers "
                              + $"`{subjectType}.{uncovered}`",
                        TargetFunction: target,
                        Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                        Reason: VerificationFailureReason.MatchInputUncovered,
                        Witness: new WitnessModel(WitnessKind.Shape, Fields: env.ToDictionary(pair => pair.Key,
                            pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(solver.Model.Eval(pair.Value))))),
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
                "match exhaustiveness", target, ex.Message, match.Location));
        }

        return result!;
    }

}
