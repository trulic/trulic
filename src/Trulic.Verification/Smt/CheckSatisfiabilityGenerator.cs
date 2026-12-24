using System.Collections.Generic;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class CheckSatisfiabilityGenerator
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
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundTypeAliasDecl alias when alias.Checks.Length > 0:
                    var aliasUninterpreted = IsUninterpretedBaseSort(hir, alias.Base.Head);
                    subjects.Add(new ModuleVcSubject(
                        EntryName: $"vc.check.{alias.Name}",
                        SourceFile: sourceFile,
                        Line: alias.Location.Line,
                        Column: alias.Location.Column,
                        TargetFunction: $"{hir.Name}.{alias.Name}",
                        Claim: ModuleVcClaim.CheckSatisfiability,
                        Tier: aliasUninterpreted ? VcTier.Background : VcTier.Fast,
                        Discharge: (s, ctx) => DischargeTypeAlias(s, hir, alias, ctx.Diagnostics)));
                    break;
                case BoundShapeDecl shape when shape.Checks.Length > 0:
                    subjects.Add(CollectShape(sourceFile, hir, shape.Name, shape.Fields, shape.Checks, shape.Location));
                    break;
                case BoundEntityDecl entity when entity.Checks.Length > 0:
                    subjects.Add(CollectShape(sourceFile, hir, entity.Name, entity.Fields, entity.Checks, entity.Location));
                    break;
            }
        }
        return subjects;
    }

    private static ModuleVcSubject CollectShape(
        string sourceFile,
        BoundModule hir,
        string typeName,
        IReadOnlyList<BoundField> fields,
        IReadOnlyList<BoundCheck> checks,
        SourceLocation location)
    {
        var anyUninterpreted = false;
        foreach (var field in fields)
        {
            if (IsUninterpretedBaseSort(hir, field.Type.LookupName(hir.Analysis)))
            {
                anyUninterpreted = true;
                break;
            }
        }
        return new ModuleVcSubject(
            EntryName: $"vc.check.{typeName}",
            SourceFile: sourceFile,
            Line: location.Line,
            Column: location.Column,
            TargetFunction: $"{hir.Name}.{typeName}",
            Claim: ModuleVcClaim.CheckSatisfiability,
            Tier: anyUninterpreted ? VcTier.Background : VcTier.Fast,
            Discharge: (s, ctx) => DischargeShape(s, hir, fields, checks, ctx.Diagnostics));
    }

    private static VerificationResult DischargeTypeAlias(
        ModuleVcSubject subject,
        BoundModule hir,
        BoundTypeAliasDecl alias,
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var encoder = SmtEncoder.ForModuleVc(ctx, hir);
            var baseTypeName = alias.Base.BaseTypeName(hir.Analysis);
            var sort = SmtTypeMapping.SortFor(ctx, baseTypeName);
            var valueConst = ctx.MkConst("value", sort);
            encoder.NoteInput(valueConst, baseTypeName);
            var env = new Dictionary<string, Expr> { ["value"] = valueConst };

            var allChecks = new List<BoundCheck>(alias.Checks);
            allChecks.AddRange(AliasChecksOf(alias.Base, hir));

            return DischargeExistential(
                subject, ctx, encoder, allChecks, System.Array.Empty<BoolExpr>(), env,
                sortIsUninterpreted: IsUninterpreted(ctx, sort));
        }
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
        {
            return RefusedResult(subject, ex.Message, ModuleVcGenerator.RefusalReasonFor(ex));
        }
        catch (System.Exception ex)
        {
            if (ex is EncoderResourceException) throw;
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "check satisfiability", subject.TargetFunction, ex.Message, alias.Location, subject.SourceFile));
            return EncoderErrorResult(subject, ex.Message);
        }
    }

    private static VerificationResult DischargeShape(
        ModuleVcSubject subject,
        BoundModule hir,
        IReadOnlyList<BoundField> fields,
        IReadOnlyList<BoundCheck> checks,
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var encoder = SmtEncoder.ForModuleVc(ctx, hir);
            var env = new Dictionary<string, Expr>();
            var anyUninterpreted = false;
            var fieldAliasChecks = new List<BoolExpr>();
            foreach (var field in fields)
            {
                var baseTypeName = field.Type.BaseTypeName(hir.Analysis);
                var sort = SmtTypeMapping.SortFor(ctx, baseTypeName);
                var fieldConst = ctx.MkConst(field.Name, sort);
                encoder.NoteInput(fieldConst, baseTypeName);
                env[field.Name] = fieldConst;
                if (IsUninterpreted(ctx, sort)) anyUninterpreted = true;

                foreach (var check in AliasChecksOf(field.Type, hir))
                {
                    var aliasEnv = new Dictionary<string, Expr> { ["value"] = fieldConst };
                    fieldAliasChecks.Add(encoder.EncodeBool(check.Condition, aliasEnv));
                }
            }

            return DischargeExistential(
                subject, ctx, encoder, checks, fieldAliasChecks, env,
                sortIsUninterpreted: anyUninterpreted);
        }
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
        {
            return RefusedResult(subject, ex.Message, ModuleVcGenerator.RefusalReasonFor(ex));
        }
        catch (System.Exception ex)
        {
            if (ex is EncoderResourceException) throw;
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "check satisfiability", subject.TargetFunction, ex.Message,
                new SourceLocation(subject.Line, subject.Column), subject.SourceFile));
            return EncoderErrorResult(subject, ex.Message);
        }
    }

    private static IReadOnlyList<BoundCheck> AliasChecksOf(BoundTypeRef type, BoundModule hir)
    {
        try
        {
            return (type.Type ?? type.Bind(hir.Analysis)) is { } bound
                ? hir.Checks(hir.Analysis.AliasChecksOf(bound))
                : [];
        }
        catch (System.Exception ex) when (ex is System.ArgumentException or System.InvalidOperationException)
        {
            return [];
        }
    }

    private static bool IsUninterpretedBaseSort(BoundModule hir, string? typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return true;
        return SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(
            hir.Analysis.BaseTypeName(typeName)) switch
        {
            SmtEncodingPolicy.SmtSort.Variants.IntSort => false,
            SmtEncodingPolicy.SmtSort.Variants.BoolSort => false,
            SmtEncodingPolicy.SmtSort.Variants.RealSort => false,
            _ => true,
        };
    }

    private static VerificationResult DischargeExistential(
        ModuleVcSubject subject,
        Context ctx,
        SmtExprEncoder encoder,
        IReadOnlyList<BoundCheck> checks,
        IReadOnlyList<BoolExpr> preEncodedConditions,
        IReadOnlyDictionary<string, Expr> env,
        bool sortIsUninterpreted)
    {
        var entryName = subject.EntryName;
        var sourceFile = subject.SourceFile;
        var target = subject.TargetFunction;
        var conditions = new List<BoolExpr>(preEncodedConditions);
        foreach (var check in checks)
        {
            conditions.Add(encoder.EncodeBool(check.Condition, env));
        }

        conditions.AddRange(encoder.DomainAxioms);

        BoolExpr conjunction = conditions.Count switch
        {
            0 => ctx.MkTrue(),
            1 => conditions[0],
            _ => ctx.MkAnd(conditions.ToArray()),
        };

        using var solver = SolverBounds.NewSolver(ctx);
        solver.Assert(conjunction);
        var evaluations = env.Values.ToArray();
        var status = encoder.OverflowObligations.Count == 0
            ? solver.Check(evaluations, needBindings: false)
            : solver.Check(evaluations, needBindings: false) is var first && first != Status.UNSATISFIABLE
                ? encoder.CheckWitness(solver, preEncodedConditions, evaluations)
                : first;

        var tier = sortIsUninterpreted ? VcTier.Background : VcTier.Fast;
        return status switch
        {
            // ∃ value satisfies the conjunction → inhabited type.
            Status.SATISFIABLE => new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Verified,
                Message: null,
                TargetFunction: target,
                Claim: ModuleVcClaim.CheckSatisfiability,
                Witness: new WitnessModel(WitnessKind.Shape, Fields: env.ToDictionary(pair => pair.Key,
                    pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(solver.Model.Eval(pair.Value))))),
                Tier: tier),
            // UNSAT → uninhabited type. No witness (there is no value).
            Status.UNSATISFIABLE => new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Failed,
                Message: "type is uninhabited: no value satisfies the check conjunction",
                TargetFunction: target,
                Claim: ModuleVcClaim.CheckSatisfiability,
                Reason: VerificationFailureReason.TypeUninhabited,
                Tier: tier),
            _ => new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Unverified,
                Message: $"solver returned unknown for check satisfiability{SolverUnknown.Describe(solver.ReasonUnknown)}",
                TargetFunction: target,
                Claim: ModuleVcClaim.CheckSatisfiability,
                Reason: SolverUnknown.Classify(solver.ReasonUnknown),
                Tier: tier),
        };
    }

    private static VerificationResult RefusedResult(
        ModuleVcSubject subject, string detail, VerificationFailureReason reason)
        => new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Refused,
            Message: $"refused by check-satisfiability encoder: {detail}",
            TargetFunction: subject.TargetFunction,
            Claim: ModuleVcClaim.CheckSatisfiability,
            Reason: reason,
            Tier: subject.Tier);

    private static VerificationResult EncoderErrorResult(ModuleVcSubject subject, string detail)
        => new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Unverified,
            Message: $"encoder failure: {detail}",
            TargetFunction: subject.TargetFunction,
            Claim: ModuleVcClaim.CheckSatisfiability,
            Reason: VerificationFailureReason.EncoderError,
            Tier: subject.Tier);

    private static bool IsUninterpreted(Context ctx, Sort sort)
        => sort != ctx.IntSort && sort != ctx.RealSort && sort != ctx.BoolSort;
}
