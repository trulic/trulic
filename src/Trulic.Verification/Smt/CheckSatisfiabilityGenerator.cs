using System.Collections.Generic;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

internal static class CheckSatisfiabilityGenerator
{
    public static void Run(
        ModuleDecl module, string sourceFile, ModuleAnalysis analysis,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results, List<Diagnostic> diagnostics) =>
        ModuleVcSubject.RunAll(CollectSubjects(module, sourceFile, analysis), verifiedProofs, results, diagnostics);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDecl alias when alias.Checks.Count > 0:
                    var aliasUninterpreted = IsUninterpretedBaseSort(analysis, alias.BaseType.Name);
                    subjects.Add(new ModuleVcSubject(
                        EntryName: $"vc.check.{alias.Name}",
                        SourceFile: sourceFile,
                        Line: alias.Location.Line,
                        Column: alias.Location.Column,
                        TargetFunction: $"{module.Name}.{alias.Name}",
                        Claim: ModuleVcClaim.CheckSatisfiability,
                        Tier: aliasUninterpreted ? VcTier.Background : VcTier.Fast,
                        Discharge: (s, ctx) => DischargeTypeAlias(s, analysis, alias, ctx.Diagnostics)));
                    break;
                case ShapeDecl shape when shape.Checks.Count > 0:
                    subjects.Add(CollectShape(module, sourceFile, analysis, shape.Name, shape.Fields, shape.Checks, shape.Location));
                    break;
                case EntityDecl entity when entity.Checks.Count > 0:
                    subjects.Add(CollectShape(module, sourceFile, analysis, entity.Name, entity.Fields, entity.Checks, entity.Location));
                    break;
            }
        }
        return subjects;
    }

    private static ModuleVcSubject CollectShape(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        string typeName,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        SourceLocation location)
    {
        var anyUninterpreted = false;
        foreach (var field in fields)
        {
            if (IsUninterpretedBaseSort(analysis, field.Type.Name))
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
            TargetFunction: $"{module.Name}.{typeName}",
            Claim: ModuleVcClaim.CheckSatisfiability,
            Tier: anyUninterpreted ? VcTier.Background : VcTier.Fast,
            Discharge: (s, ctx) => DischargeShape(s, analysis, fields, checks, ctx.Diagnostics));
    }

    private static VerificationResult DischargeTypeAlias(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        TypeAliasDecl alias,
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var encoder = SmtEncoder.ForModuleVc(ctx, analysis);
            var baseTypeName = analysis.BaseTypeName(alias.BaseType);
            var sort = SmtTypeMapping.SortFor(ctx, baseTypeName);
            var valueConst = ctx.MkConst("value", sort);
            encoder.NoteInput(valueConst, baseTypeName);
            var env = new Dictionary<string, Expr> { ["value"] = valueConst };

            var allChecks = new List<CheckClause>(alias.Checks);
            allChecks.AddRange(analysis.AliasChecksOf(alias.BaseType));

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
        ModuleAnalysis analysis,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var encoder = SmtEncoder.ForModuleVc(ctx, analysis);
            var env = new Dictionary<string, Expr>();
            var anyUninterpreted = false;
            var fieldAliasChecks = new List<BoolExpr>();
            foreach (var field in fields)
            {
                var baseTypeName = analysis.BaseTypeName(field.Type);
                var sort = SmtTypeMapping.SortFor(ctx, baseTypeName);
                var fieldConst = ctx.MkConst(field.Name, sort);
                encoder.NoteInput(fieldConst, baseTypeName);
                env[field.Name] = fieldConst;
                if (IsUninterpreted(ctx, sort)) anyUninterpreted = true;

                foreach (var clause in analysis.AliasChecksOf(field.Type))
                {
                    var aliasEnv = new Dictionary<string, Expr> { ["value"] = fieldConst };
                    fieldAliasChecks.Add(encoder.EncodeBool(clause.Condition, aliasEnv));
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

    private static bool IsUninterpretedBaseSort(ModuleAnalysis analysis, string? typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return true;
        return SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(
            analysis.BaseTypeName(typeName)) switch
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
        IReadOnlyList<CheckClause> checks,
        IReadOnlyList<BoolExpr> preEncodedConditions,
        IReadOnlyDictionary<string, Expr> env,
        bool sortIsUninterpreted)
    {
        var entryName = subject.EntryName;
        var sourceFile = subject.SourceFile;
        var target = subject.TargetFunction;
        var conditions = new List<BoolExpr>(preEncodedConditions);
        foreach (var clause in checks)
        {
            conditions.Add(encoder.EncodeBool(clause.Condition, env));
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
