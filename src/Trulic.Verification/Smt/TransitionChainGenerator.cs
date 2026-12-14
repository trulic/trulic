using System.Collections.Generic;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.VerificationPolicy;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class TransitionChainGenerator
{
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module, string sourceFile, BoundModule hir)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var declaration in module.Declarations)
        {
            var (host, kind, fields, checks, block) = declaration switch
            {
                ShapeDecl s => (s.Name, "shape", s.Fields, s.Checks, s.Transitions),
                EntityDecl e => (e.Name, "entity", e.Fields, e.Checks, e.Transitions),
                UnionDecl u => (u.Name, "union", (IReadOnlyList<FieldDecl>)[], (IReadOnlyList<CheckClause>)[], u.Transitions),
                _ => (null, null, null, null, null),
            };
            if (host is null || block is null) continue;
            foreach (var entry in block.Entries)
            {
                if (!TransitionChains.IsGuarded(entry) || entry.Arrows.Any(arrow => arrow.Inherited)) continue;
                var inputs = Inputs(fields!, entry);
                var shadowed = entry.Params.Select(p => p.Name).ToHashSet(System.StringComparer.Ordinal);
                var invariants = checks!
                    .Where(check => !Names(check.Condition).Any(shadowed.Contains))
                    .Select(check => check.Condition)
                    .ToList();
                var governed = block.TargetField is { } field && !shadowed.Contains(field)
                    && fields!.Any(f => f.Name == field)
                    ? field
                    : null;
                var name = TransitionChains.OverloadName(block, entry);
                var target = TransitionChains.ChainOwner($"{module.Name}.{host}", block, entry);
                var context = $"transition '{entry.Name}' in {kind} '{host}'";
                var uncertified = new UncertifiedOnce(entry, context);
                foreach (var source in TransitionChains.Sources(entry))
                {
                    var chain = TransitionChains.Chain(entry, source)
                        .Where(arrow => !TransitionChains.ArmShadowed(entry, arrow, source))
                        .ToList();
                    if (chain.All(arrow => arrow.Guard is null)) continue;
                    var from = source == TransitionChains.Init ? "`init`" : $"'{source}'";
                    var (chainInputs, bindingsOf, sourceEvents) = SourceBindings(
                        hir, inputs, chain, source, kind == "union" ? host : null, governed, block, fields!);
                    var hostFacts = new HostFacts(
                        invariants, source == TransitionChains.Init ? null : governed, source)
                    {
                        Events = sourceEvents,
                        BindingsOf = bindingsOf,
                    };
                    for (var i = 0; i < chain.Count; i++)
                    {
                        var index = i;
                        var arrow = chain[i];
                        subjects.Add(new ModuleVcSubject(
                            EntryName: $"vc.arrow.{host}.{name}.{source}.{index}",
                            SourceFile: sourceFile,
                            Line: arrow.Location.Line,
                            Column: arrow.Location.Column,
                            TargetFunction: target,
                            Claim: ModuleVcClaim.TransitionArrowReachability,
                            Tier: VcTier.Fast,
                            Discharge: (s, ctx) => Discharge(
                                s, hir, chainInputs, hostFacts, chain.Take(index).ToList(), arrow, ctx.Diagnostics,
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
                        EntryName: $"vc.fallthrough.{host}.{name}.{source}",
                        SourceFile: sourceFile,
                        Line: (entry.OtherwiseLocation ?? otherwise.Location).Line,
                        Column: (entry.OtherwiseLocation ?? otherwise.Location).Column,
                        TargetFunction: target,
                        Claim: ModuleVcClaim.TransitionFallthrough,
                        Tier: VcTier.Fast,
                        Discharge: (s, ctx) => Discharge(
                            s, hir, chainInputs, hostFacts, chain, current: null, ctx.Diagnostics, uncertified,
                            onSat: (rendered, _) =>
                                $"{context} falls through to `otherwise rejects {rejects}` from {from}"
                                + (rendered.Length == 0 ? "" : $", e.g. {rendered}"),
                            onUnsat: () =>
                                $"the `otherwise` of {context} is never reached from {from}: "
                                + "for every input one of its arrows' guards holds")));
                }
            }
            CollectFactChains(subjects, module, sourceFile, hir, declaration, host, kind!, fields!, checks!, block);
        }
        return subjects;
    }

    private static void CollectFactChains(
        List<ModuleVcSubject> subjects, ModuleDecl module, string sourceFile, BoundModule hir,
        AstNode declaration, string host, string kind, IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks, TransitionsBlock block)
    {
        if (block.Handles.Count == 0) return;
        IReadOnlyList<string?> states;
        if (block.WholeRecord)
            states = [null];
        else if (declaration is UnionDecl union)
            states = [.. TransitionFacts.StatesOf(union)];
        else if (block.TargetField is { } field
                 && fields.FirstOrDefault(f => f.Name == field) is { } governedField
                 && hir.Analysis.EffectiveVariantsOf(hir.Analysis.BaseTypeName(governedField.Type)) is { } variants)
            states = [.. variants.Select(v => v.Name)];
        else
            return;

        foreach (var group in block.Handles)
        {
            foreach (var variant in TransitionFacts.VariantsNamed(group))
            {
                var arrows = TransitionFacts.ArrowsOf(group, variant);
                if (arrows.All(pair => pair.Arrow.Guard is null) || arrows.Any(pair => pair.Arrow.Inherited)) continue;
                var member = arrows[0].Fact;
                var factUnion = hir.Analysis.BaseTypeName(group.Union.Name);
                var factVariants = hir.Analysis.EffectiveVariantsOf(factUnion);
                var headBindingsOf = new Dictionary<TransitionArrow, IReadOnlyList<CaseBinding>>(ReferenceEqualityComparer.Instance);
                foreach (var pair in arrows)
                {
                    var head = pair.Fact.HeadPattern is { } written && written is not BindingPattern && TransitionPatterns.Binds(written)
                        ? written
                        : null;
                    var own = CaseBindingOf(hir, FactInput, factUnion, variant, pair.Fact.Binding, head, factVariants);
                    headBindingsOf[pair.Arrow] = own.Names.Count > 0 ? [own] : [];
                }
                var bindings = headBindingsOf.Values.SelectMany(own => own).SelectMany(own => own.Names)
                    .ToHashSet(System.StringComparer.Ordinal);
                var inputs = new Dictionary<string, string>(System.StringComparer.Ordinal);
                foreach (var f in fields) inputs[f.Name] = f.Type.Name;
                if (bindings.Count > 0) inputs[FactInput] = group.Union.Name;
                var inputList = inputs.Select(pair => (Name: pair.Key, TypeName: pair.Value)).ToList();
                var invariants = checks
                    .Where(check => !Names(check.Condition).Any(bindings.Contains))
                    .Select(check => check.Condition)
                    .ToList();
                var governed = block.TargetField is { } targetField && !bindings.Contains(targetField)
                    && fields.Any(f => f.Name == targetField)
                    ? targetField
                    : null;
                var target = TransitionChains.FactChainOwner($"{module.Name}.{host}", group, variant);
                var context = $"fact '{variant}' of `{group.Union.Name}` in {kind} '{host}'";
                var uncertified = new UncertifiedOnce(member, context);
                foreach (var state in states)
                {
                    var chain = arrows
                        .Select(pair => pair.Arrow)
                        .Where(arrow => TransitionFacts.Leaves(arrow, state)
                            && !TransitionChains.FactArmShadowed(group, variant, arrow, state))
                        .ToList();
                    if (chain.All(arrow => arrow.Guard is null)) continue;
                    var source = state ?? TransitionChains.Any;
                    var from = state is null ? "`_`" : $"'{state}'";
                    var (chainInputs, sourceBindingsOf, sourceEvents) = SourceBindings(
                        hir, inputList, chain, source, declaration is UnionDecl ? host : null,
                        state is null ? null : governed, block, fields);
                    var hostFacts = new HostFacts(invariants, state is null ? null : governed, source)
                    {
                        Events = [.. bindings.Count > 0 ? [(FactInput, variant)] : System.Array.Empty<(string, string)>(),
                            .. sourceEvents],
                        BindingsOf = arrow => [
                            .. headBindingsOf.TryGetValue(arrow, out var own) ? own : [],
                            .. sourceBindingsOf(arrow)],
                    };
                    for (var i = 0; i < chain.Count; i++)
                    {
                        var index = i;
                        var arrow = chain[i];
                        subjects.Add(new ModuleVcSubject(
                            EntryName: $"vc.arrow.{host}.{group.Union.Name}.{variant}.{source}.{index}",
                            SourceFile: sourceFile,
                            Line: arrow.Location.Line,
                            Column: arrow.Location.Column,
                            TargetFunction: target,
                            Claim: ModuleVcClaim.TransitionArrowReachability,
                            Tier: VcTier.Fast,
                            Discharge: (s, ctx) => Discharge(
                                s, hir, chainInputs, hostFacts, chain.Take(index).ToList(), arrow, ctx.Diagnostics,
                                uncertified,
                                onSat: (_, _) => null,
                                onUnsat: () =>
                                    $"an arrow of {context} is never taken from {from}: " +
                                    (index == 0
                                        ? "no input satisfies its `when` guard"
                                        : "the earlier arrows' guards already hold for every input its guard admits"))));
                    }
                }
            }
        }
    }

    private static List<(string Name, string TypeName)> Inputs(
        IReadOnlyList<FieldDecl> fields, TransitionEntry entry)
    {
        var inputs = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var field in fields) inputs[field.Name] = field.Type.Name;
        foreach (var parameter in entry.Params) inputs[parameter.Name] = parameter.Type.Name;
        return inputs.Select(pair => (Name: pair.Key, TypeName: pair.Value)).ToList();
    }

    private sealed record HostFacts(IReadOnlyList<AstNode> Invariants, string? GovernedField, string Source)
    {
        public IReadOnlyList<(string Input, string Variant)> Events { get; init; } = [];

        public System.Func<TransitionArrow, IReadOnlyList<CaseBinding>> BindingsOf { get; init; } = _ => [];
    }

    private sealed record CaseBinding(
        string Input, string Union, string? Case, string? Whole, IReadOnlyList<BoundNode> Payload)
    {
        public IReadOnlyList<string> Names { get; } = [
            .. Whole is null ? [] : new[] { Whole },
            .. Payload.Select(item => item switch
                {
                    BoundRecordPatternField field => (BoundNode)field.Pattern,
                    BoundValuePattern { Value: var value } when HirBinder.Unwrap(value) is BoundFieldInit field => field.Value,
                    _ => item,
                })
                .Select(node => node.WrittenName)
                .OfType<string>()
                .Where(name => name != "_" && PatternSyntax.IsValueName(name))];
    }

    private const string FactInput = "__fact";

    private const string SourceInput = "__source";

    private static (List<(string Name, string TypeName)> Inputs,
        System.Func<TransitionArrow, IReadOnlyList<CaseBinding>> BindingsOf,
        IReadOnlyList<(string Input, string Variant)> Events)
        SourceBindings(
            BoundModule hir, IReadOnlyList<(string Name, string TypeName)> inputs, IReadOnlyList<TransitionArrow> chain,
            string source, string? unionHost, string? governed, TransitionsBlock block, IReadOnlyList<FieldDecl> fields)
    {
        var written = chain
            .Select(arrow => TransitionPatterns.SourceFor(arrow, source))
            .OfType<AstNode>()
            .Where(TransitionPatterns.Binds)
            .ToList();
        static IReadOnlyList<CaseBinding> None(TransitionArrow arrow) => [];
        if (written.Count == 0)
            return ([.. inputs], None, []);
        var stateType = unionHost ?? (block.TargetField is { } field ? fields.FirstOrDefault(f => f.Name == field)?.Type.Name : null);
        var baseName = unionHost is not null ? SourceInput : governed;
        if (stateType is null || baseName is null)
            return ([.. inputs], None, []);
        var stateUnion = hir.Analysis.BaseTypeName(stateType);
        var variants = hir.Analysis.EffectiveVariantsOf(stateUnion);
        IReadOnlyList<CaseBinding> BindingsOf(TransitionArrow arrow) =>
            TransitionPatterns.SourceFor(arrow, source) is { } pattern && TransitionPatterns.Binds(pattern)
                ? [CaseBindingOf(hir, baseName, stateUnion, TransitionPatterns.StateName(pattern),
                    pattern is BindingPattern binding ? binding.Name.Name : null, PatternSyntax.CaseOf(pattern), variants)]
                : [];
        if (unionHost is null)
            return ([.. inputs], BindingsOf, []);
        return ([.. inputs, (SourceInput, stateType)], BindingsOf, [(SourceInput, source)]);
    }

    private static CaseBinding CaseBindingOf(
        BoundModule hir, string input, string union, string? caseName, string? whole, AstNode? shape,
        IReadOnlyList<EffectiveVariant>? variants)
    {
        var typeCase = variants?.FirstOrDefault(v => v.Name == caseName) is { Holds: not null };
        IReadOnlyList<BoundNode> payload = shape switch
        {
            CallExpr call when !typeCase && call.Arguments.Any(PatternSyntax.IsBinder) =>
                [.. call.Arguments.Select(argument => PatternSyntax.IsBinder(argument)
                    ? hir.Owning(argument).BindPayloadItem(argument)
                    : (BoundNode)new BoundUnresolvedReference(Synthesis.NoSyntax, null, "_")
                    {
                        Synthesized = true,
                        SynthesizedAt = argument.Location,
                    })],
            ConstructExpr construct =>
                [.. construct.Assignments
                    .Where(assignment => assignment.Path.Count == 1 && PatternSyntax.IsBinder(assignment.Value))
                    .Select(assignment => hir.Owning(assignment).BindPayloadItem(assignment))],
            _ => [],
        };
        return new CaseBinding(input, union, caseName, whole, payload);
    }

    private static VerificationResult Discharge(
        ModuleVcSubject subject,
        BoundModule hir,
        IReadOnlyList<(string Name, string TypeName)> inputs,
        HostFacts host,
        IReadOnlyList<TransitionArrow> priors,
        TransitionArrow? current,
        List<Diagnostic> diagnostics,
        UncertifiedOnce uncertified,
        System.Func<string, WitnessModel, string?> onSat,
        System.Func<string> onUnsat)
    {
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var encoder = SmtEncoder.ForModuleVc(ctx, hir);
            using var solver = SolverBounds.NewSolver(ctx);
            var legalInputs = new List<BoolExpr>();
            void Assume(BoolExpr fact) { solver.Assert(fact); legalInputs.Add(fact); }

            var env = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
            var consts = new List<(string Name, string TypeName, Expr Const, IReadOnlyList<EffectiveVariant>? Variants)>();
            foreach (var (name, typeName) in inputs)
            {
                var baseType = hir.Analysis.BaseTypeName(typeName);
                var variants = hir.Analysis.EffectiveVariantsOf(baseType);
                var term = ctx.MkConst($"__input_{name}", SmtTypeMapping.SortFor(ctx, baseType));
                encoder.NoteInput(term, baseType);
                env[name] = term;
                consts.Add((name, baseType, term, variants));
                var valueEnv = new Dictionary<string, Expr> { ["value"] = term };
                foreach (var clause in hir.Analysis.CollectInheritedChecks(typeName))
                    Assume(encoder.EncodeBool(clause.Condition, valueEnv));
                if (encoder.RepresentableRange(term, baseType) is { } range)
                    Assume(range);
                if (variants is not null)
                    encoder.AssertVariantDomain(term, baseType, variants);
            }

            if (host.GovernedField is { } governed
                && consts.FirstOrDefault(c => c.Name == governed) is { Variants: not null } state
                && state.Variants.Any(v => v.Name == host.Source))
            {
                Assume((BoolExpr)ctx.MkApp(
                    encoder.RecogniserFor(state.Const, state.TypeName, host.Source), state.Const));
            }
            foreach (var (input, variant) in host.Events)
            {
                if (consts.FirstOrDefault(c => c.Name == input) is { Variants: not null } bound
                    && bound.Variants.Any(v => v.Name == variant))
                {
                    Assume((BoolExpr)ctx.MkApp(
                        encoder.RecogniserFor(bound.Const, bound.TypeName, variant), bound.Const));
                }
            }
            Dictionary<string, Expr> EnvFor(TransitionArrow arrow)
            {
                var bound = new Dictionary<string, Expr?>(System.StringComparer.Ordinal);
                foreach (var binding in host.BindingsOf(arrow))
                {
                    var read = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
                    encoder.BindCase(env[binding.Input], binding.Union, binding.Case, binding.Whole, binding.Payload, read);
                    foreach (var (name, value) in read)
                        bound[name] = bound.TryGetValue(name, out var known)
                            ? known is not null && known.Equals(value) ? known : null
                            : value;
                }
                var own = new Dictionary<string, Expr>(env, System.StringComparer.Ordinal);
                foreach (var (name, value) in bound)
                    if (value is not null)
                        own[name] = value;
                return own;
            }
            var guard = current?.Guard;
            foreach (var invariant in host.Invariants)
                Assume(Encode(encoder, invariant, env));

            var earlier = new List<BoolExpr>(legalInputs);
            BoolExpr OnReachedPath(AstNode predicate, Dictionary<string, Expr> bindings)
            {
                var depth = encoder.PathDepth;
                encoder.PushPathGuard(ctx.MkAnd(earlier.ToArray()));
                try { return Encode(encoder, predicate, bindings); }
                finally { encoder.TrimPath(depth); }
            }
            foreach (var prior in priors)
            {
                var missed = ctx.MkNot(OnReachedPath(prior.Guard!, EnvFor(prior)));
                solver.Assert(missed);
                earlier.Add(missed);
            }
            if (guard is not null)
                solver.Assert(OnReachedPath(guard, EnvFor(current!)));
            var readings = consts
                .Where(c => c.Variants is not null)
                .ToDictionary(
                    c => c.Name,
                    c => c.Variants!.ToDictionary(
                        v => v.Name,
                        v => encoder.CaseReadings(c.Const, c.TypeName, v),
                        System.StringComparer.Ordinal),
                    System.StringComparer.Ordinal);
            foreach (var axiom in encoder.DomainAxioms)
                solver.Assert(axiom);

            // The terms a witness reads are registered with the check.
            var evaluations = consts
                .SelectMany(c => c.Variants is null
                    ? [c.Const]
                    : c.Variants.Select(v => ctx.MkApp(encoder.RecogniserFor(c.Const, c.TypeName, v.Name), c.Const)))
                .Concat(readings.Values.SelectMany(r => r.Values).SelectMany(r => r.Select(reading => reading.Value)))
                .ToArray();
            switch (encoder.CheckWitness(solver, legalInputs.Concat(encoder.DomainAxioms), evaluations))
            {
                case Status.SATISFIABLE:
                {
                    // The witness names the inputs the guards read, nothing else.
                    var read = priors.Select(p => p.Guard!).Append(guard).OfType<AstNode>()
                        .SelectMany(Names).ToHashSet(System.StringComparer.Ordinal);
                    var (witness, rendered) = Witness(encoder, solver.Model, consts.Where(c => read.Contains(c.Name)).ToList(), readings);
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
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
        {
            uncertified.Report(diagnostics, ex.Message);
            return Result(subject, VerificationState.Refused,
                $"refused by the guarded-chain encoder: {ex.Message}", ModuleVcGenerator.RefusalReasonFor(ex));
        }
        catch (System.Exception ex)
        {
            if (ex is EncoderResourceException) throw;
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "guarded chain", subject.TargetFunction, ex.Message,
                new SourceLocation(subject.Line, subject.Column), subject.SourceFile));
            return Result(subject, VerificationState.Unverified, $"encoder failure: {ex.Message}",
                VerificationFailureReason.EncoderError);
        }
    }

    /// <summary>The guard <paramref name="guard"/>, encoded over <paramref name="env"/>, which binds the host's fields
    /// by name: a read of <c>self.Field</c> in it reads the field <c>Field</c>.</summary>
    private static BoolExpr Encode(SmtExprEncoder encoder, AstNode guard, Dictionary<string, Expr> env)
    {
        using var selfFields = encoder.ReadingSelfFieldsAsFields();
        return encoder.EncodeBool(guard, env);
    }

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
        IReadOnlyList<(string Name, string TypeName, Expr Const, IReadOnlyList<EffectiveVariant>? Variants)> consts,
        Dictionary<string, Dictionary<string, IReadOnlyList<(string? Field, Expr Value)>>> readings)
    {
        var fields = new Dictionary<string, WitnessModel>(System.StringComparer.Ordinal);
        var parts = new List<string>();
        foreach (var (name, typeName, term, variants) in consts)
        {
            string? value = variants is not null
                ? encoder.VariantInModel(model, term, typeName, variants)
                : Z3Values.Render(model.Eval(term));
            if (value is null || value.StartsWith("__", System.StringComparison.Ordinal) || value.Contains('!'))
                continue;
            if (variants is not null)
            {
                var (text, shown) = SmtEncoder.ShowCase(model, value, readings[name][value]);
                fields[name] = shown ?? new WitnessModel(WitnessKind.Variant, VariantName: value);
                parts.Add($"{name} = {text}");
                continue;
            }
            fields[name] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: value);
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

    private sealed class UncertifiedOnce(TransitionEntry entry, string context)
    {
        private int _reported;

        public void Report(List<Diagnostic> diagnostics, string why)
        {
            if (System.Threading.Interlocked.Exchange(ref _reported, 1) == 1) return;
            if (VerificationPolicy.ClaimKind.Forall.DiagnosticFor(
                    VerificationState.Refused.ToPolicy(), false, false, false, false, false,
                    VerificationPolicy.CrossCheckFinding.NoFinding)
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
