using System.Collections.Generic;
using Microsoft.Z3;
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
/// <para>The ADR specifies that SAT outcomes carry a <c>WitnessModel</c>
/// documenting an example value, but populating the witness from the
/// Z3 model is implementation-deferred and applies uniformly across all
/// four claim families — until that slice lands, the <c>Verified</c>
/// row's <see cref="VerificationResult.Witness"/> is left <c>null</c>.
/// The four-state outcome contract is unchanged.</para>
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
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDecl alias when alias.Checks.Count > 0:
                    EncodeTypeAlias(module, sourceFile, analysis, alias, results, diagnostics);
                    break;
                case ShapeDecl shape when shape.Checks.Count > 0:
                    EncodeShape(module, sourceFile, analysis, shape.Name, shape.Fields, shape.Checks, shape.Location, results, diagnostics);
                    break;
                case EntityDecl entity when entity.Checks.Count > 0:
                    EncodeShape(module, sourceFile, analysis, entity.Name, entity.Fields, entity.Checks, entity.Location, results, diagnostics);
                    break;
            }
        }
    }

    private static void EncodeTypeAlias(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        TypeAliasDecl alias,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        var entryName = $"vc.check.{alias.Name}";
        var target = $"{module.Name}.{alias.Name}";

        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            // Pass the member-type resolver so a projection in a check
            // (`check Inner.Rate > 0`) picks its range sort from the declared
            // field type — resolved across modules — instead of a name guess.
            var encoder = new SmtExprEncoder(ctx, fallback: null, analysis.MemberBaseTypeName);
            // Walk the alias chain — `type Foo: Bar; type Bar: Integer` must
            // resolve to Int, not to an uninterpreted sort named `Bar`.
            var baseTypeName = analysis.ResolveBaseTypeName(alias.BaseType.Name);
            var sort = SmtTypeMapping.SortFor(ctx, baseTypeName);
            var valueConst = ctx.MkConst("value", sort);
            var env = new Dictionary<string, Expr> { ["value"] = valueConst };

            // Conjoin the alias's own checks with everything inherited from
            // the base alias chain — `type NegativePositive: Positive check value < 0`
            // is uninhabited because the base alias `Positive` requires
            // `value > 0`, even though `value < 0` is satisfiable in isolation.
            var allChecks = new List<CheckClause>(alias.Checks);
            allChecks.AddRange(analysis.CollectInheritedChecks(alias.BaseType.Name));

            results.Add(DischargeExistential(
                ctx, encoder, allChecks, System.Array.Empty<BoolExpr>(), env, alias.Location,
                entryName, sourceFile, target, sortIsUninterpreted: IsUninterpreted(ctx, sort)));
        }
        catch (EncoderUnknownException ex)
        {
            results.Add(RefusedResult(entryName, sourceFile, target, alias.Location, ex.Message));
        }
        catch (System.Exception ex)
        {
            results.Add(EncoderErrorResult(entryName, sourceFile, target, alias.Location, ex.Message));
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "check satisfiability", target, ex.Message, alias.Location));
        }
    }

    private static void EncodeShape(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        string typeName,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        SourceLocation location,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        var entryName = $"vc.check.{typeName}";
        var target = $"{module.Name}.{typeName}";

        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            // Pass the member-type resolver so a projection in a check
            // (`check Inner.Rate > 0`) picks its range sort from the declared
            // field type — resolved across modules — instead of a name guess.
            var encoder = new SmtExprEncoder(ctx, fallback: null, analysis.MemberBaseTypeName);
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
                var baseTypeName = analysis.ResolveBaseTypeName(field.Type.Name);
                var sort = SmtTypeMapping.SortFor(ctx, baseTypeName);
                var fieldConst = ctx.MkConst(field.Name, sort);
                env[field.Name] = fieldConst;
                if (IsUninterpreted(ctx, sort)) anyUninterpreted = true;

                foreach (var clause in analysis.CollectInheritedChecks(field.Type.Name))
                {
                    var aliasEnv = new Dictionary<string, Expr> { ["value"] = fieldConst };
                    fieldAliasChecks.Add(encoder.EncodeBool(clause.Condition, aliasEnv));
                }
            }

            results.Add(DischargeExistential(
                ctx, encoder, checks, fieldAliasChecks, env, location,
                entryName, sourceFile, target, sortIsUninterpreted: anyUninterpreted));
        }
        catch (EncoderUnknownException ex)
        {
            results.Add(RefusedResult(entryName, sourceFile, target, location, ex.Message));
        }
        catch (System.Exception ex)
        {
            results.Add(EncoderErrorResult(entryName, sourceFile, target, location, ex.Message));
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "check satisfiability", target, ex.Message, location));
        }
    }

    private static VerificationResult DischargeExistential(
        Context ctx,
        SmtExprEncoder encoder,
        IReadOnlyList<CheckClause> checks,
        IReadOnlyList<BoolExpr> preEncodedConditions,
        IReadOnlyDictionary<string, Expr> env,
        SourceLocation location,
        string entryName,
        string sourceFile,
        string target,
        bool sortIsUninterpreted)
    {
        var conditions = new List<BoolExpr>(preEncodedConditions);
        foreach (var clause in checks)
        {
            conditions.Add(encoder.EncodeBool(clause.Condition, env));
        }

        // #500 — domain axioms recorded while encoding (e.g. `length >= 0`
        // for a `.length` projection with no field-type resolution) are
        // facts about every value, so they conjoin with the checks. Without
        // them the solver satisfies `Content.length == -1` and reports an
        // uninhabited type as inhabited. Added after the check encoding so
        // every projection has been seen.
        conditions.AddRange(encoder.DomainAxioms);

        BoolExpr conjunction = conditions.Count switch
        {
            0 => ctx.MkTrue(),
            1 => conditions[0],
            _ => ctx.MkAnd(conditions.ToArray()),
        };

        using var solver = ctx.MkSolver();
        using (var p = ctx.MkParams())
        {
            // 5s timeout mirrors SmtEncoder's discharge cap; long-running
            // solver calls flip to Unverified instead of hanging the runtime.
            p.Add("timeout", 5000U);
            solver.Parameters = p;
        }
        solver.Assert(conjunction);
        var status = solver.Check();

        var tier = sortIsUninterpreted ? VcTier.Background : VcTier.Fast;
        return status switch
        {
            // ∃ value satisfies the conjunction → inhabited type.
            Status.SATISFIABLE => new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: location.Line,
                Column: location.Column,
                State: VerificationState.Verified,
                Message: null,
                TargetFunction: target,
                Claim: ModuleVcClaim.CheckSatisfiability,
                Tier: tier),
            // UNSAT → uninhabited type. No witness (there is no value).
            Status.UNSATISFIABLE => new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: location.Line,
                Column: location.Column,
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
                Line: location.Line,
                Column: location.Column,
                State: VerificationState.Unverified,
                Message: $"solver returned unknown for check satisfiability{SolverUnknown.Describe(solver.ReasonUnknown)}",
                TargetFunction: target,
                Claim: ModuleVcClaim.CheckSatisfiability,
                Reason: SolverUnknown.Classify(solver.ReasonUnknown),
                Tier: tier),
        };
    }

    private static VerificationResult RefusedResult(
        string entryName, string sourceFile, string target, SourceLocation location, string detail)
        => new(
            EntryName: entryName,
            SourceFile: sourceFile,
            Line: location.Line,
            Column: location.Column,
            State: VerificationState.Refused,
            Message: $"refused by check-satisfiability encoder: {detail}",
            TargetFunction: target,
            Claim: ModuleVcClaim.CheckSatisfiability,
            Reason: VerificationFailureReason.RefusedOperator,
            Tier: VcTier.Fast);

    private static VerificationResult EncoderErrorResult(
        string entryName, string sourceFile, string target, SourceLocation location, string detail)
        => new(
            EntryName: entryName,
            SourceFile: sourceFile,
            Line: location.Line,
            Column: location.Column,
            State: VerificationState.Unverified,
            Message: $"encoder failure: {detail}",
            TargetFunction: target,
            Claim: ModuleVcClaim.CheckSatisfiability,
            Reason: VerificationFailureReason.EncoderError,
            Tier: VcTier.Fast);

    private static bool IsUninterpreted(Context ctx, Sort sort)
        => sort != ctx.IntSort && sort != ctx.RealSort && sort != ctx.BoolSort;
}
