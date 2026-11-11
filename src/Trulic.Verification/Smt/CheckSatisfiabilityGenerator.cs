using System.Collections.Generic;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim family: check satisfiability (ADR-0003).
/// For each shape / entity / refined-type alias with one or more
/// <c>check</c> clauses, emits an existential VC asserting that some
/// value of the type satisfies the conjunction of all clauses.
/// UNSAT means the type is uninhabited (<c>Failed</c>); SAT means it is
/// inhabited (<c>Verified</c>).
///
/// <para>SAT evidence includes all encoded input values in an exact witness.</para>
/// </summary>
internal static class CheckSatisfiabilityGenerator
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

    /// <summary>
    /// Enumerate the check-satisfiability obligations for
    /// <paramref name="module"/> without invoking the solver — one per
    /// refined-type alias / shape / entity carrying <c>check</c> clauses. The
    /// scheduling tier depends only on whether the type's (or any field's)
    /// base sort is uninterpreted, which the sort-family policy decides
    /// without a Z3 context; the existential discharge runs in the closure
    /// (#311).
    /// </summary>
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
                    // An alias ranges over its resolved base sort; an
                    // uninterpreted base (e.g. String) discharges at Background.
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
        // A shape is encoded over Background only when one of its fields'
        // base sorts is uninterpreted — the same predicate the discharge's
        // per-field `IsUninterpreted(ctx, sort)` scan computes, decided here
        // through the sort-family policy so enumeration stays Z3-free.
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
            // Pass the member-type resolver so a projection in a check
            // (`check Inner.Rate > 0`) picks its range sort from the declared
            // field type — resolved across modules — instead of a name guess.
            // The proof tier's inliner, so a `check` that calls a same-module
            // function states the callee's body instead of refusing (#897).
            var encoder = SmtEncoder.ForModuleVc(ctx, analysis);
            // Walk the alias chain — `type Foo: Bar; type Bar: Integer` must
            // resolve to Int, not to an uninterpreted sort named `Bar`.
            var baseTypeName = analysis.BaseTypeName(alias.BaseType);
            var sort = SmtTypeMapping.SortFor(ctx, baseTypeName);
            var valueConst = ctx.MkConst("value", sort);
            encoder.NoteInput(valueConst, baseTypeName);
            var env = new Dictionary<string, Expr> { ["value"] = valueConst };

            // Conjoin the alias's own checks with everything inherited from
            // the base alias chain — `type NegativePositive: Positive check value < 0`
            // is uninhabited because the base alias `Positive` requires
            // `value > 0`, even though `value < 0` is satisfiable in isolation.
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
                "check satisfiability", subject.TargetFunction, ex.Message, alias.Location));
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
            // Pass the member-type resolver so a projection in a check
            // (`check Inner.Rate > 0`) picks its range sort from the declared
            // field type — resolved across modules — instead of a name guess.
            // The proof tier's inliner, so a `check` that calls a same-module
            // function states the callee's body instead of refusing (#897).
            var encoder = SmtEncoder.ForModuleVc(ctx, analysis);
            var env = new Dictionary<string, Expr>();
            var anyUninterpreted = false;
            // Pre-encode the alias-chain checks on each refined-type field
            // bound to that field's Z3 const. Without these, a field
            // `Amount: PositiveInt` paired with a shape check `Amount < 0`
            // would be falsely Verified by choosing a negative integer, even
            // though no valid PositiveInt witness exists.
            var fieldAliasChecks = new List<BoolExpr>();
            foreach (var field in fields)
            {
                // Refined-type aliases must collapse to their primitive sort
                // here too; otherwise `Quantity: PositiveInt` would feed an
                // uninterpreted sort into the encoder and arithmetic checks
                // against the field would refuse.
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
                new SourceLocation(subject.Line, subject.Column)));
            return EncoderErrorResult(subject, ex.Message);
        }
    }

    // Whether <paramref name="typeName"/>'s resolved base sort is uninterpreted.
    // Mirrors the discharge's `IsUninterpreted(ctx, SortFor(ctx, name))` exactly:
    // `SortFor` maps the name through this same sort-family policy, so a family
    // that is neither Int, Bool, nor Real is precisely the uninterpreted case —
    // decided here without allocating a Z3 context.
    //
    // A null / empty name is a malformed TypeRef reaching the enumerator mid-edit.
    // `BaseTypeName` would fault on a null dictionary key, and this runs
    // UNGUARDED on the async discharge lane (DischargeRequestedModuleVcs →
    // CollectSubjects), so a throw would crash the cycle instead of degrading
    // gracefully. Treat it as the conservative uninterpreted → Background case so
    // the subject still enumerates. An unresolved-but-non-null name needs no
    // special case: BaseTypeName returns it unchanged and the policy
    // already classifies it uninterpreted.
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

        // #500 — domain axioms recorded while encoding (e.g. `Length >= 0`
        // for a `.Length` projection with no field-type resolution) are
        // facts about every value, so they conjoin with the checks. Without
        // them the solver satisfies `Content.Length == -1` and reports an
        // uninhabited type as inhabited. Added after the check encoding so
        // every projection has been seen.
        conditions.AddRange(encoder.DomainAxioms);

        BoolExpr conjunction = conditions.Count switch
        {
            0 => ctx.MkTrue(),
            1 => conditions[0],
            _ => ctx.MkAnd(conditions.ToArray()),
        };

        using var solver = SolverBounds.NewSolver(ctx);
        solver.Assert(conjunction);
        // An unfiltered UNSAT query already excludes every Real inhabitant.
        // Otherwise admission requires a defined Rational execution.
        var status = solver.Check(env.Values.ToArray());
        if (status != Status.UNSATISFIABLE)
            status = encoder.CheckWitness(solver, preEncodedConditions, env.Values.ToArray());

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
            // #482 — a genuine incompleteness is distinct from a transient
            // resource/time abort; classify from Z3's reason rather than
            // hard-coding a timeout label.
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

    // Both error paths carry the subject's enumerated tier, not a hardcoded
    // Fast: a Background-enumerated subject (uninterpreted base sort) that
    // refuses or throws must still report Background, or the descriptor and the
    // discharged row disagree on tier.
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
