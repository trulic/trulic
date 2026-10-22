using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim families of a guarded chain (#744). The arrows of one
/// transition that list a source form that source's chain, read top down:
/// the first whose <c>when</c> holds is taken.
/// <list type="bullet">
/// <item><see cref="ModuleVcClaim.TransitionArrowReachability"/>: each arrow
/// of a guarded chain is taken for some input, <c>gᵢ ∧ ¬(g₁ ∨ … ∨ gᵢ₋₁)</c>
/// SAT. A fully shadowed arrow is a defect (<c>Failed</c>), as an unreachable
/// decision-table row is. An arrow an earlier UNGUARDED arrow takes is
/// TRULIC2049's, syntactically, and has no VC here.</item>
/// <item><see cref="ModuleVcClaim.TransitionFallthrough"/>: for a chain that
/// <c>otherwise rejects</c> closes, the inputs that fall through, reported
/// with a witness (<c>reason = Transient, attempts = 2</c>). An
/// <c>otherwise</c> no input reaches is dead (<c>Failed</c>).</item>
/// </list>
/// <para>
/// The inputs are the transition's parameters and the host's fields, each a
/// free value of its declared type, ranging over what its type admits (the
/// alias checks and the representable width). A union-typed input ranges over
/// its effective variants. The host's own invariants are not asserted: that
/// widens the search, so it can report a spurious witness but never hide a
/// shadowed arrow.
/// </para>
/// <para>
/// When the encoder cannot state a guard (a date, a string beyond equality),
/// the chain's rows are <c>Refused</c> and the command gets TRULIC3006, a
/// warning: which arrow an input takes is uncertified.
/// </para>
/// </summary>
internal static class TransitionChainGenerator
{
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module, string sourceFile, ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var declaration in module.Declarations)
        {
            var (host, kind, fields, block) = declaration switch
            {
                ShapeDecl s => (s.Name, "shape", s.Fields, s.Transitions),
                EntityDecl e => (e.Name, "entity", e.Fields, e.Transitions),
                UnionDecl u => (u.Name, "union", (IReadOnlyList<FieldDecl>)[], u.Transitions),
                _ => (null, null, null, null),
            };
            if (host is null || block is null) continue;
            foreach (var entry in block.Entries)
            {
                if (!TransitionChains.IsGuarded(entry)) continue;
                var inputs = Inputs(fields!, entry);
                var target = $"{module.Name}.{host}.{entry.Name}";
                var context = $"transition '{entry.Name}' in {kind} '{host}'";
                var uncertified = new UncertifiedOnce(entry, context);
                foreach (var source in TransitionChains.Sources(entry))
                {
                    var chain = TransitionChains.Chain(entry, source)
                        .Where(arrow => !TransitionChains.ArmShadowed(entry, arrow, source))
                        .ToList();
                    if (chain.All(arrow => arrow.Guard is null)) continue;
                    var from = source == TransitionChains.Init ? "`init`" : $"'{source}'";
                    for (var i = 0; i < chain.Count; i++)
                    {
                        var index = i;
                        var arrow = chain[i];
                        subjects.Add(new ModuleVcSubject(
                            EntryName: $"vc.arrow.{host}.{entry.Name}.{source}.{index}",
                            SourceFile: sourceFile,
                            Line: arrow.Location.Line,
                            Column: arrow.Location.Column,
                            TargetFunction: target,
                            Claim: ModuleVcClaim.TransitionArrowReachability,
                            Tier: VcTier.Fast,
                            Discharge: (s, ctx) => Discharge(
                                s, analysis, inputs, chain.Take(index).ToList(), arrow.Guard, ctx.Diagnostics,
                                uncertified,
                                onSat: (_, _) => null,
                                onUnsat: () =>
                                    $"an arrow of {context} is never taken from {from}: " +
                                    (index == 0
                                        ? "no input satisfies its `when` guard"
                                        : "the earlier arrows' guards already hold for every input its guard admits"))));
                    }
                    if (entry.OtherwiseRejects is not { } otherwise || chain.Any(arrow => arrow.Guard is null))
                        continue;
                    var rejects = TrulicExpressionFormatter.Format(otherwise);
                    subjects.Add(new ModuleVcSubject(
                        EntryName: $"vc.fallthrough.{host}.{entry.Name}.{source}",
                        SourceFile: sourceFile,
                        Line: (entry.OtherwiseLocation ?? otherwise.Location).Line,
                        Column: (entry.OtherwiseLocation ?? otherwise.Location).Column,
                        TargetFunction: target,
                        Claim: ModuleVcClaim.TransitionFallthrough,
                        Tier: VcTier.Fast,
                        Discharge: (s, ctx) => Discharge(
                            s, analysis, inputs, chain, guard: null, ctx.Diagnostics, uncertified,
                            onSat: (rendered, _) =>
                                $"{context} falls through to `otherwise rejects {rejects}` from {from}"
                                + (rendered.Length == 0 ? "" : $", e.g. {rendered}"),
                            onUnsat: () =>
                                $"the `otherwise` of {context} is never reached from {from}: "
                                + "for every input one of its arrows' guards holds")));
                }
            }
        }
        return subjects;
    }

    /// <summary>The values a guard reads: the host's fields, then the
    /// transition's parameters, which shadow a field of the same name.</summary>
    private static List<(string Name, string TypeName)> Inputs(
        IReadOnlyList<FieldDecl> fields, TransitionEntry entry)
    {
        var inputs = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var field in fields) inputs[field.Name] = field.Type.Name;
        foreach (var parameter in entry.Params) inputs[parameter.Name] = parameter.Type.Name;
        return inputs.Select(pair => (Name: pair.Key, TypeName: pair.Value)).ToList();
    }

    /// <summary>
    /// Asks whether some input takes the position after <paramref name="priors"/>:
    /// every prior guard false and <paramref name="guard"/> (true when null)
    /// holding. SAT is <c>Verified</c>; <paramref name="onSat"/> may name the
    /// witness. UNSAT is <c>Failed</c>, named by <paramref name="onUnsat"/>.
    /// </summary>
    private static VerificationResult Discharge(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        IReadOnlyList<(string Name, string TypeName)> inputs,
        IReadOnlyList<TransitionArrow> priors,
        AstNode? guard,
        List<Diagnostic> diagnostics,
        UncertifiedOnce uncertified,
        System.Func<string, WitnessModel, string?> onSat,
        System.Func<string> onUnsat)
    {
        try
        {
            using var ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
            var encoder = SmtEncoder.ForModuleVc(ctx, analysis);
            using var solver = SolverBounds.NewSolver(ctx);

            var env = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
            var consts = new List<(string Name, string TypeName, Expr Const, IReadOnlyList<EffectiveVariant>? Variants)>();
            foreach (var (name, typeName) in inputs)
            {
                var baseType = analysis.ResolveBaseTypeName(typeName);
                var variants = analysis.EffectiveVariantsOf(baseType);
                var term = ctx.MkConst($"__input_{name}", SmtTypeMapping.SortFor(ctx, baseType));
                encoder.SeedBaseType(term, baseType);
                env[name] = term;
                consts.Add((name, baseType, term, variants));
                var valueEnv = new Dictionary<string, Expr> { ["value"] = term };
                foreach (var clause in analysis.CollectInheritedChecks(typeName))
                    solver.Assert(encoder.EncodeBool(clause.Condition, valueEnv));
                if (encoder.RepresentableRange(term, baseType) is { } range)
                    solver.Assert(range);
                if (variants is not null)
                    encoder.AssertVariantDomain(term, baseType, variants);
            }

            foreach (var prior in priors)
                solver.Assert(ctx.MkNot(Encode(encoder, prior.Guard!, env)));
            if (guard is not null)
                solver.Assert(Encode(encoder, guard, env));
            foreach (var axiom in encoder.DomainAxioms)
                solver.Assert(axiom);

            // The terms a witness reads are registered with the check.
            var evaluations = consts
                .SelectMany(c => c.Variants is null
                    ? [c.Const]
                    : c.Variants.Select(v => ctx.MkApp(encoder.RecogniserFor(c.Const, c.TypeName, v.Name), c.Const)))
                .ToArray();
            switch (solver.Check(evaluations))
            {
                case Status.SATISFIABLE:
                {
                    // The witness names the inputs the guards read, nothing else.
                    var read = priors.Select(p => p.Guard!).Append(guard).OfType<AstNode>()
                        .SelectMany(Names).ToHashSet(System.StringComparer.Ordinal);
                    var (witness, rendered) = Witness(encoder, solver.Model, consts.Where(c => read.Contains(c.Name)).ToList());
                    var message = onSat(rendered, witness);
                    return Result(subject, VerificationState.Verified, message, reason: null,
                        witness: message is null ? null : witness);
                }
                case Status.UNSATISFIABLE:
                    return Result(subject, VerificationState.Failed, onUnsat(),
                        VerificationFailureReason.TransitionArrowUnreachable);
                default:
                    return Result(subject, VerificationState.Unverified,
                        $"solver returned unknown for the guarded chain{SolverUnknown.Describe(solver.ReasonUnknown)}",
                        SolverUnknown.Classify(solver.ReasonUnknown));
            }
        }
        catch (EncoderUnknownException ex)
        {
            uncertified.Report(diagnostics, ex.Message);
            return Result(subject, VerificationState.Refused,
                $"refused by the guarded-chain encoder: {ex.Message}", ModuleVcGenerator.RefusalReasonFor(ex));
        }
        catch (System.Exception ex)
        {
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "guarded chain", subject.TargetFunction, ex.Message, new SourceLocation(subject.Line, subject.Column)));
            return Result(subject, VerificationState.Unverified, $"encoder failure: {ex.Message}",
                VerificationFailureReason.EncoderError);
        }
    }

    /// <summary>A guard reads a field as <c>self.Field</c> once the transition
    /// rewrite has rooted it; the inputs are bound by the field's own name.</summary>
    private static BoolExpr Encode(SmtExprEncoder encoder, AstNode guard, Dictionary<string, Expr> env) =>
        encoder.EncodeBool(SelfFieldNormalizer.Normalize(guard), env);

    private static IEnumerable<string> Names(AstNode node)
    {
        switch (node)
        {
            case IdentifierExpr id:
                yield return id.Name;
                break;
            case QualifiedIdentifierExpr q:
                yield return q.Parts[0];
                if (q.Parts.Count >= 2 && q.Parts[0] == "self") yield return q.Parts[1];
                break;
            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } m:
                yield return m.MemberName;
                break;
        }
        foreach (var child in AstWalk.Children(node))
            foreach (var name in Names(child))
                yield return name;
    }

    private static (WitnessModel Model, string Rendered) Witness(
        SmtExprEncoder encoder,
        RemoteModel model,
        IReadOnlyList<(string Name, string TypeName, Expr Const, IReadOnlyList<EffectiveVariant>? Variants)> consts)
    {
        var fields = new Dictionary<string, WitnessModel>(System.StringComparer.Ordinal);
        var parts = new List<string>();
        foreach (var (name, typeName, term, variants) in consts)
        {
            string? value = variants is not null
                ? encoder.VariantInModel(model, term, typeName, variants)
                : model.Eval(term);
            if (value is null || value.StartsWith("__", System.StringComparison.Ordinal) || value.Contains('!'))
                continue;
            fields[name] = variants is not null
                ? new WitnessModel(WitnessKind.Variant, VariantName: value)
                : new WitnessModel(WitnessKind.Primitive, PrimitiveValue: value);
            parts.Add($"{name} = {value}");
        }
        return (new WitnessModel(WitnessKind.Shape, Fields: fields), string.Join(", ", parts));
    }

    private static VerificationResult Result(
        ModuleVcSubject subject, VerificationState state, string? message, VerificationFailureReason? reason,
        WitnessModel? witness = null) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: state,
            Message: message,
            TargetFunction: subject.TargetFunction,
            Claim: subject.Claim,
            Reason: reason,
            Witness: witness,
            Tier: VcTier.Fast);

    /// <summary>One diagnostic per transition whose chain the encoder refuses:
    /// the command's arrows are uncertified. The code and its severity are the
    /// policy's (<c>VerificationPolicy.trulic</c>, <c>DiagnosticFor</c>): a
    /// chain the solver refuses surfaces as a claim Z3 refused does,
    /// TRULIC3006.</summary>
    private sealed class UncertifiedOnce(TransitionEntry entry, string context)
    {
        private int _reported;

        public void Report(List<Diagnostic> diagnostics, string why)
        {
            if (System.Threading.Interlocked.Exchange(ref _reported, 1) == 1) return;
            if (VerificationPolicy.ClaimKind.Forall.DiagnosticFor(
                    VerificationState.Refused.ToPolicy(), false, false, false, false, false)
                is not VerificationPolicy.DiagnosticChoice.Variants.Emit emit)
            {
                return;
            }
            diagnostics.Add(new Diagnostic(
                emit.Code,
                $"The guards of {context} are uncertified: the solver refuses them ({why}), so which arrow "
                    + "an input takes, and whether one is shadowed, is not proven",
                VerificationDischargePolicy.FromPolicy(emit.Severity),
                entry.Location)
            {
                Help = "state the guard over integers, decimals, Booleans or union variants, or cover each arrow with a verify row",
            });
        }
    }
}
