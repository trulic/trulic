using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.VerificationPolicy;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Verification.Smt;

internal static class TransitionChainGenerator
{
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        string sourceFile, BoundModule hir)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var declaration in hir.Declarations)
        {
            var reports = new Dictionary<BoundTransitionEntry, UncertifiedOnce>(ReferenceEqualityComparer.Instance);
            foreach (var chain in Chains(hir, declaration))
            {
                if (chain.Arrows.All(arrow => arrow.Guard is null) || chain.Owner.Any(arrow => arrow.Inherited))
                    continue;
                var context = chain.Context;
                if (!reports.TryGetValue(chain.Entry, out var uncertified))
                    reports[chain.Entry] = uncertified = new UncertifiedOnce(chain.Entry, context);
                for (var i = 0; i < chain.Arrows.Count; i++)
                {
                    var index = i;
                    var arrow = chain.Arrows[i];
                    subjects.Add(new ModuleVcSubject(
                        EntryName: $"vc.arrow.{chain.Name}.{chain.Source}.{index}",
                        SourceFile: sourceFile,
                        Line: arrow.Location.Line,
                        Column: arrow.Location.Column,
                        TargetFunction: $"{hir.Name}.{chain.Name}",
                        Claim: ModuleVcClaim.TransitionArrowReachability,
                        Tier: VcTier.Fast,
                        Discharge: (s, ctx) => Discharge(
                            s, hir, chain, chain.Arrows.Take(index).ToList(), arrow, ctx.Diagnostics,
                            uncertified,
                            onSat: (_, _) => null,
                            onUnsat: () =>
                                $"an arrow of {context} is never taken from {chain.From}: " +
                                (index == 0
                                    ? "no input satisfies its `when` guard"
                                    : "the earlier arrows' guards already hold for every input its guard admits"))));
                }
                if (chain.Entry.OtherwiseRejects is not { } otherwise || chain.Group is not null
                    || chain.Arrows.Any(arrow => arrow.Guard is null))
                    continue;
                var rejects = AstShape.Format(otherwise);
                var otherwiseSite = BoundTransitions.OtherwiseSite(chain.Entry)?.Location ?? otherwise.Location;
                subjects.Add(new ModuleVcSubject(
                    EntryName: $"vc.fallthrough.{chain.Name}.{chain.Source}",
                    SourceFile: sourceFile,
                    Line: otherwiseSite.Line,
                    Column: otherwiseSite.Column,
                    TargetFunction: $"{hir.Name}.{chain.Name}",
                    Claim: ModuleVcClaim.TransitionFallthrough,
                    Tier: VcTier.Fast,
                    Discharge: (s, ctx) => Discharge(
                        s, hir, chain, chain.Arrows, current: null, ctx.Diagnostics, uncertified,
                        onSat: (rendered, _) =>
                            $"{context} falls through to `otherwise rejects {rejects}` from {chain.From}"
                            + (rendered.Length == 0 ? "" : $", for example: {rendered}"),
                        onUnsat: () =>
                            $"the `otherwise` of {context} is never reached from {chain.From}: "
                            + "for every input one of its arrows' guards holds")));
            }
        }
        return subjects;
    }

    /// <summary>The arrows that a command or a fact tries, in order, from one source.</summary>
    /// <param name="Entry">The command, or the first member of the group that names the fact.</param>
    /// <param name="Owner">Every arrow of the command or the fact.</param>
    /// <param name="Name">The host and the command, or the host, the fact union and the fact.</param>
    /// <param name="Source"><c>init</c>, <c>_</c> or the state.</param>
    internal sealed record Chain(
        BoundTransitions Block, BoundTransitionEntry Entry, BoundHandlesGroup? Group,
        IReadOnlyList<BoundTransitionArrow> Owner, string Name, string Context, string Source, string From,
        IReadOnlyList<BoundTransitionArrow> Arrows, IReadOnlyList<(string Name, string TypeName)> Inputs,
        IReadOnlyList<BoundExpr> Invariants, string? GovernedField)
    {
        public IReadOnlyList<(string Input, string Variant)> Events { get; init; } = [];

        public Func<BoundTransitionArrow, IReadOnlyList<CaseBinding>> BindingsOf { get; init; } = _ => [];
    }

    /// <summary>The chains of the transitions of <paramref name="declaration"/>: all of them, or those of the commands
    /// and facts with an arrow that <paramref name="holding"/> accepts or whose <c>otherwise</c> is
    /// <paramref name="otherwise"/>.</summary>
    internal static IEnumerable<Chain> Chains(
        BoundModule hir, BoundDecl declaration, Func<BoundTransitionArrow, bool>? holding = null, SyntaxNode? otherwise = null)
    {
        var (host, kind, fields, checks, block) = declaration switch
        {
            BoundShapeDecl s => (s.Name, "shape", s.Fields, s.Checks, s.Transitions),
            BoundEntityDecl e => (e.Name, "entity", e.Fields, e.Checks, e.Transitions),
            BoundUnionDecl u => (u.Name, "union", ImmutableArray<BoundField>.Empty, ImmutableArray<BoundCheck>.Empty, u.Transitions),
            _ => (null, null, ImmutableArray<BoundField>.Empty, ImmutableArray<BoundCheck>.Empty, null),
        };
        if (host is null || block is null) yield break;
        var unionHost = kind == "union" ? host : null;
        foreach (var entry in block.Entries)
        {
            if (holding is not null && !entry.Arrows.Any(holding)
                && !(entry.OtherwiseRejects is { } rejects && ReferenceEquals(rejects.Syntax, otherwise)))
                continue;
            var inputs = Inputs(hir.Analysis, fields, entry);
            var shadowed = entry.Parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            var invariants = checks
                .Where(check => !Names(check.Condition).Any(shadowed.Contains))
                .Select(check => check.Condition)
                .ToList();
            var governed = block.TargetField is { } field && !shadowed.Contains(field)
                && fields.Any(f => f.Name == field)
                ? field
                : null;
            foreach (var source in TransitionChains.Sources(entry))
            {
                var chain = entry.Chain(source)
                    .Where(arrow => !entry.ArmShadowed(arrow, source))
                    .ToList();
                var (chainInputs, bindingsOf, sourceEvents) = SourceBindings(
                    hir, inputs, chain, source, unionHost, governed, block, fields);
                yield return new Chain(
                    block, entry, Group: null, entry.Arrows, $"{host}.{block.OverloadName(entry)}",
                    $"transition '{entry.Name}' in {kind} '{host}'",
                    source, source == TransitionChains.Init ? "`init`" : $"'{source}'", chain, chainInputs,
                    invariants, source == TransitionChains.Init ? null : governed)
                {
                    Events = sourceEvents,
                    BindingsOf = bindingsOf,
                };
            }
        }
        foreach (var chain in FactChains(hir, declaration, host, kind!, fields, checks, block, holding))
            yield return chain;
    }

    private static IEnumerable<Chain> FactChains(
        BoundModule hir, BoundDecl declaration, string host, string kind, ImmutableArray<BoundField> fields,
        ImmutableArray<BoundCheck> checks, BoundTransitions block, Func<BoundTransitionArrow, bool>? holding)
    {
        if (block.Handles.Length == 0) yield break;
        IReadOnlyList<string?> states;
        if (block.WholeRecord)
            states = [null];
        else if (declaration is BoundUnionDecl union)
            states = [.. union.States];
        else if (block.TargetField is { } field
                 && fields.FirstOrDefault(f => f.Name == field) is { } governedField
                 && hir.Analysis.EffectiveVariantsOf(governedField.Type.BaseTypeName(hir.Analysis)) is { } variants)
            states = [.. variants.Select(v => v.Name)];
        else
            yield break;

        foreach (var group in block.Handles)
        {
            foreach (var variant in group.VariantsNamed)
            {
                var arrows = group.Facts
                    .Where(fact => string.Equals(fact.Name, variant, StringComparison.Ordinal))
                    .SelectMany(fact => fact.Arrows.Select(arrow => (Fact: fact, Arrow: arrow)))
                    .ToList();
                if (arrows.Count == 0 || holding is not null && !arrows.Any(pair => holding(pair.Arrow))) continue;
                var owner = arrows.Select(pair => pair.Arrow).ToList();
                var factUnion = hir.Analysis.BaseTypeName(group.Union.Head);
                var factVariants = hir.Analysis.EffectiveVariantsOf(factUnion);
                var headBindingsOf = new Dictionary<BoundTransitionArrow, IReadOnlyList<CaseBinding>>(ReferenceEqualityComparer.Instance);
                foreach (var pair in arrows)
                {
                    var head = pair.Fact.HeadPattern is { } written && written is not BoundAsPattern && written.Binders.Length > 0
                        ? written
                        : null;
                    var own = CaseBindingOf(FactInput, factUnion, variant, pair.Fact.Binding, head, factVariants);
                    headBindingsOf[pair.Arrow] = own.Names.Count > 0 ? [own] : [];
                }
                var bindings = headBindingsOf.Values.SelectMany(own => own).SelectMany(own => own.Names)
                    .ToHashSet(StringComparer.Ordinal);
                var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var f in fields) inputs[f.Name] = f.Type.LookupName(hir.Analysis);
                if (bindings.Count > 0) inputs[FactInput] = group.Union.Head;
                var inputList = inputs.Select(pair => (Name: pair.Key, TypeName: pair.Value)).ToList();
                var invariants = checks
                    .Where(check => !Names(check.Condition).Any(bindings.Contains))
                    .Select(check => check.Condition)
                    .ToList();
                var governed = block.TargetField is { } targetField && !bindings.Contains(targetField)
                    && fields.Any(f => f.Name == targetField)
                    ? targetField
                    : null;
                foreach (var state in states)
                {
                    var chain = owner
                        .Where(arrow => (arrow.FromAny || (state is not null && arrow.Sources.Contains(state, StringComparer.Ordinal)))
                            && !group.FactArmShadowed(variant, arrow, state))
                        .ToList();
                    var source = state ?? TransitionChains.Any;
                    var (chainInputs, sourceBindingsOf, sourceEvents) = SourceBindings(
                        hir, inputList, chain, source, declaration is BoundUnionDecl ? host : null,
                        state is null ? null : governed, block, fields);
                    yield return new Chain(
                        block, arrows[0].Fact, group, owner, $"{host}.{group.Union.Head}.{variant}",
                        $"fact '{variant}' of `{group.Union.Head}` in {kind} '{host}'",
                        source, state is null ? "`_`" : $"'{state}'", chain, chainInputs,
                        invariants, state is null ? null : governed)
                    {
                        Events = [.. bindings.Count > 0 ? [(FactInput, variant)] : Array.Empty<(string, string)>(),
                            .. sourceEvents],
                        BindingsOf = arrow => [
                            .. headBindingsOf.TryGetValue(arrow, out var own) ? own : [],
                            .. sourceBindingsOf(arrow)],
                    };
                }
            }
        }
    }

    private static List<(string Name, string TypeName)> Inputs(
        ModuleAnalysis analysis, ImmutableArray<BoundField> fields, BoundTransitionEntry entry)
    {
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields) inputs[field.Name] = field.Type.LookupName(analysis);
        foreach (var parameter in entry.Parameters) inputs[parameter.Name] = parameter.Type.LookupName(analysis);
        return inputs.Select(pair => (Name: pair.Key, TypeName: pair.Value)).ToList();
    }

    internal sealed record CaseBinding(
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
                .Where(name => name != "_" && HirNames.IsValueName(name))];
    }

    internal const string FactInput = "__fact";

    internal const string SourceInput = "__source";

    private static BoundPattern? SourceFor(BoundTransitionArrow arrow, string state)
    {
        for (var i = 0; i < arrow.Sources.Length; i++)
            if (arrow.Sources[i] == state
                && i < arrow.SourcePatterns.Length
                && arrow.SourcePatterns[i].WrittenName is null)
                return arrow.SourcePatterns[i];
        return null;
    }

    private static string? StateName(BoundPattern pattern) => pattern switch
    {
        BoundAsPattern binding => binding.Inner is BoundWildcardPattern ? null : StateName(binding.Inner),
        BoundVariantPattern variant => variant.Variant,
        BoundEnumPattern member => member.Member,
        BoundTypeCasePattern typeCase => typeCase.CaseType.CaseName,
        BoundRecordPattern { Head: { } head } => head.CaseName,
        _ => null,
    };

    private static bool IsBinderPattern(BoundPattern pattern) =>
        pattern is BoundBinderPattern
        || (pattern.WrittenName is { } name && name != "_" && HirNames.IsValueName(name));

    private static (List<(string Name, string TypeName)> Inputs,
        Func<BoundTransitionArrow, IReadOnlyList<CaseBinding>> BindingsOf,
        IReadOnlyList<(string Input, string Variant)> Events)
        SourceBindings(
            BoundModule hir, IReadOnlyList<(string Name, string TypeName)> inputs, IReadOnlyList<BoundTransitionArrow> chain,
            string source, string? unionHost, string? governed, BoundTransitions block, ImmutableArray<BoundField> fields)
    {
        var written = chain
            .Select(arrow => SourceFor(arrow, source))
            .OfType<BoundPattern>()
            .Where(pattern => pattern.Binders.Length > 0)
            .ToList();
        static IReadOnlyList<CaseBinding> None(BoundTransitionArrow arrow) => [];
        if (written.Count == 0)
            return ([.. inputs], None, []);
        var stateType = unionHost ?? (block.TargetField is { } field ? fields.FirstOrDefault(f => f.Name == field)?.Type.LookupName(hir.Analysis) : null);
        var baseName = unionHost is not null ? SourceInput : governed;
        if (stateType is null || baseName is null)
            return ([.. inputs], None, []);
        var stateUnion = hir.Analysis.BaseTypeName(stateType);
        var variants = hir.Analysis.EffectiveVariantsOf(stateUnion);
        IReadOnlyList<CaseBinding> BindingsOf(BoundTransitionArrow arrow) =>
            SourceFor(arrow, source) is { Binders.Length: > 0 } pattern
                ? [CaseBindingOf(baseName, stateUnion, StateName(pattern),
                    pattern is BoundAsPattern binding ? binding.Name : null, pattern.Case, variants)]
                : [];
        if (unionHost is null)
            return ([.. inputs], BindingsOf, []);
        return ([.. inputs, (SourceInput, stateType)], BindingsOf, [(SourceInput, source)]);
    }

    private static CaseBinding CaseBindingOf(
        string input, string union, string? caseName, string? whole, BoundPattern? shape,
        IReadOnlyList<EffectiveVariant>? variants)
    {
        var typeCase = variants?.FirstOrDefault(v => v.Name == caseName) is { Holds: not null };
        IReadOnlyList<BoundNode> payload = shape switch
        {
            BoundVariantPattern variant when !typeCase && variant.Payload.Any(IsBinderPattern) =>
                [.. variant.Payload.Select(argument => IsBinderPattern(argument)
                    ? (BoundNode)argument
                    : new BoundUnresolvedReference(Synthesis.NoSyntax, null, "_")
                    {
                        Synthesized = true,
                        SynthesizedAt = argument.Location,
                    })],
            BoundRecordPattern record =>
                [.. record.Fields
                    .Where(field => field.Path.Length == 1 && IsBinderPattern(field.Pattern))
                    .Select(field => (BoundNode)field)],
            _ => [],
        };
        return new CaseBinding(input, union, caseName, whole, payload);
    }

    private static VerificationResult Discharge(
        ModuleVcSubject subject,
        BoundModule hir,
        Chain chain,
        IReadOnlyList<BoundTransitionArrow> priors,
        BoundTransitionArrow? current,
        List<Diagnostic> diagnostics,
        UncertifiedOnce uncertified,
        Func<string, WitnessModel, string?> onSat,
        Func<string> onUnsat)
    {
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var encoder = SmtEncoder.ForModuleVc(ctx, hir);
            using var solver = SolverBounds.NewSolver(ctx);
            var legalInputs = new List<BoolExpr>();
            void Assume(BoolExpr fact) { solver.Assert(fact); legalInputs.Add(fact); }

            var env = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var consts = new List<(string Name, string TypeName, Expr Const, IReadOnlyList<EffectiveVariant>? Variants)>();
            foreach (var (name, typeName) in chain.Inputs)
            {
                var baseType = hir.Analysis.BaseTypeName(typeName);
                var variants = hir.Analysis.EffectiveVariantsOf(baseType);
                var term = ctx.MkConst($"__input_{name}", SmtTypeMapping.SortFor(ctx, baseType));
                encoder.NoteInput(term, baseType);
                env[name] = term;
                consts.Add((name, baseType, term, variants));
                var valueEnv = new Dictionary<string, Expr> { ["value"] = term };
                foreach (var clause in hir.Checks(hir.Analysis.CollectInheritedChecks(typeName)))
                    Assume(encoder.EncodeBool(clause.Condition, valueEnv));
                if (encoder.RepresentableRange(term, baseType) is { } range)
                    Assume(range);
                if (variants is not null)
                    encoder.AssertVariantDomain(term, baseType, variants);
            }

            if (chain.GovernedField is { } governed
                && consts.FirstOrDefault(c => c.Name == governed) is { Variants: not null } state
                && state.Variants.Any(v => v.Name == chain.Source))
            {
                Assume((BoolExpr)ctx.MkApp(
                    encoder.RecogniserFor(state.Const, state.TypeName, chain.Source), state.Const));
            }
            foreach (var (input, variant) in chain.Events)
            {
                if (consts.FirstOrDefault(c => c.Name == input) is { Variants: not null } bound
                    && bound.Variants.Any(v => v.Name == variant))
                {
                    Assume((BoolExpr)ctx.MkApp(
                        encoder.RecogniserFor(bound.Const, bound.TypeName, variant), bound.Const));
                }
            }
            Dictionary<string, Expr> EnvFor(BoundTransitionArrow arrow)
            {
                var bound = new Dictionary<string, Expr?>(StringComparer.Ordinal);
                foreach (var binding in chain.BindingsOf(arrow))
                {
                    var read = new Dictionary<string, Expr>(StringComparer.Ordinal);
                    encoder.BindCase(env[binding.Input], binding.Union, binding.Case, binding.Whole, binding.Payload, read);
                    foreach (var (name, value) in read)
                        bound[name] = bound.TryGetValue(name, out var known)
                            ? known is not null && known.Equals(value) ? known : null
                            : value;
                }
                var own = new Dictionary<string, Expr>(env, StringComparer.Ordinal);
                foreach (var (name, value) in bound)
                    if (value is not null)
                        own[name] = value;
                return own;
            }
            var guard = current?.Guard;
            foreach (var invariant in chain.Invariants)
                Assume(Encode(encoder, invariant, env));

            var earlier = new List<BoolExpr>(legalInputs);
            BoolExpr OnReachedPath(BoundExpr predicate, Dictionary<string, Expr> bindings)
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
                        StringComparer.Ordinal),
                    StringComparer.Ordinal);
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
                    var read = priors.Select(p => p.Guard!).Append(guard).OfType<BoundExpr>()
                        .SelectMany(Names).ToHashSet(StringComparer.Ordinal);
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
        catch (Exception ex)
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
    private static BoolExpr Encode(SmtExprEncoder encoder, BoundExpr guard, Dictionary<string, Expr> env)
    {
        using var selfFields = encoder.ReadingSelfFieldsAsFields();
        return encoder.EncodeBool(guard, env);
    }

    private static IEnumerable<string> Names(BoundNode root)
    {
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            switch (node)
            {
                case BoundFieldReference field:
                    if (field.WrittenWithSelf) yield return "self";
                    yield return field.Name;
                    break;
                case BoundReference reference:
                    yield return reference.Name;
                    break;
                case BoundPath { Parts.Length: > 0 } q:
                    yield return q.Parts[0];
                    if (q.Parts.Length >= 2 && q.Parts[0] == "self") yield return q.Parts[1];
                    break;
                case BoundMemberAccess { Object: var obj, Member: var member } when HirBinder.Unwrap(obj).WrittenName == "self":
                    yield return member;
                    break;
            }
            scratch.Clear();
            HirWalk.AppendChildren(node, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
    }

    private static (WitnessModel Model, string Rendered) Witness(
        SmtExprEncoder encoder,
        RemoteModel model,
        IReadOnlyList<(string Name, string TypeName, Expr Const, IReadOnlyList<EffectiveVariant>? Variants)> consts,
        Dictionary<string, Dictionary<string, IReadOnlyList<(string? Field, Expr Value)>>> readings)
    {
        var fields = new Dictionary<string, WitnessModel>(StringComparer.Ordinal);
        var parts = new List<string>();
        foreach (var (name, typeName, term, variants) in consts)
        {
            string? value = variants is not null
                ? encoder.VariantInModel(model, term, typeName, variants)
                : encoder.Show(model, term);
            if (value is null || value.StartsWith("__", StringComparison.Ordinal) || value.Contains('!'))
                continue;
            if (variants is not null)
            {
                var (text, shown) = SmtEncoder.ShowCase(encoder, model, value, readings[name][value]);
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

    private sealed class UncertifiedOnce(BoundTransitionEntry entry, string context)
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
