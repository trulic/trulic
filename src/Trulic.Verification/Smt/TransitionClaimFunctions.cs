using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class TransitionClaimFunctions
{
    private static readonly MatchArmSubsumption.MatchDecision UndecidedMatch = new(null, false, false, null);

    internal static SourceLocation ConditionSite(BoundExpr condition) =>
        new(condition.Location.Line, -condition.Location.Column);

    private const string Self = "self";

    internal sealed record Claim(
        string Host,
        BoundForall Source,
        BoundFunctionDecl? Function,
        BoundForall? Block,
        string? Refusal);

    internal static string FunctionName(string host, string entry) => $"{HiddenPrefix}{host}_{entry}";

    private const string HiddenPrefix = "__transition_";

    internal static bool IsHidden(BoundFunctionDecl function) => IsHidden(function.Name);

    /// <summary>Whether the function named <paramref name="name"/> is one a claim builds for a transition.</summary>
    internal static bool IsHidden(string name) => name.StartsWith(HiddenPrefix, StringComparison.Ordinal);

    // A transition has one declared error channel and a separate refusal for an unlisted state.
    internal static string? RejectionKindOf(BoundExpr error) =>
        TransitionRejections.NamesNotAllowed(error) ? "NotAllowed"
            : RejectionForms.Resolve(error) is { } form ? "." + form.Variant : null;

    internal static bool IsClaimFunction(BoundFunctionDecl function) => function.Synthesized && IsHidden(function);

    internal static IReadOnlyList<Claim> Build(BoundModule hir)
    {
        var claims = new List<Claim>();
        foreach (var declaration in hir.Declarations)
        {
            var transitions = declaration switch
            {
                BoundRecordDecl record => record.Transitions,
                BoundUnionDecl union => union.Transitions,
                _ => null,
            };
            if (transitions is null) continue;
            var host = declaration.Name;
            var hostBoundType = hir.Analysis.BindTypeNamed(host, declaration.Location)
                ?? BoundType.Made(host, new BoundTypeIdentity.Declared(hir.Name, host), [], declaration.Location);
            var hostTypeRef = SynthTypeRef(hostBoundType, declaration.Location);
            foreach (var block in transitions.Forall)
            {
                var subject = transitions.Decorating && declaration is BoundRecordDecl shape
                    ? transitions.Displayed(hir.GovernedUnion(shape)) : transitions;
                var entry = EntryOf(block, subject);
                var name = block.Rows.Select(RowEntryName).FirstOrDefault(n => n is not null);
                claims.Add(entry is not null
                    ? Build(hir, declaration, host, hostTypeRef, hostBoundType, subject, entry, block)
                    : name is not null && transitions.Entries.Any(e => e.Name == name)
                        ? new Claim(host, block, null, null, $"the claim's rows select no single overload of `{name}`")
                        : new Claim(host, block, null, null, "the claim calls no transition this block declares"));
            }
        }
        return claims;
    }

    internal static BoundTransitionEntry? EntryOf(BoundForall block, BoundTransitions transitions)
    {
        BoundTransitionEntry? found = null;
        foreach (var row in block.Rows)
        {
            if (row.Inputs is not [{ Value: var input }]
                || HirBinder.Unwrap(input) is not BoundCall call
                || HirBinder.Unwrap(call.Callee).WrittenName is not { } targetName)
                continue;
            var entry = EntryCalledBy(transitions, targetName, call);
            if (entry is null || (found is not null && !ReferenceEquals(found, entry)))
                return null;
            found = entry;
        }
        return found;
    }

    private static BoundTransitionEntry? EntryCalledBy(BoundTransitions transitions, string targetName, BoundCall call)
    {
        var named = new List<BoundTransitionEntry>();
        foreach (var entry in transitions.Entries)
            if (string.Equals(entry.Name, targetName, StringComparison.Ordinal))
                named.Add(entry);
        if (named.Count <= 1)
            return named.Count == 1 ? named[0] : null;

        var positional = 0;
        foreach (var argument in call.Arguments)
            if (HirBinder.Unwrap(argument) is not BoundFieldInit)
                positional++;
        static int Least(BoundTransitionEntry entry) => (entry.IsCreation ? 0 : 1) + entry.Parameters.Length;
        var exact = named.FindAll(entry => Least(entry) == positional);
        if (exact.Count > 0)
            return exact.Count == 1 ? exact[0] : null;
        var withCapabilities = named.FindAll(entry =>
            positional > Least(entry) && positional <= Least(entry) + transitions.Capabilities.Length);
        return withCapabilities.Count == 1 ? withCapabilities[0] : null;
    }

    private static string? RowEntryName(BoundVerifyRow row) =>
        row.Inputs is [{ Value: var input }]
        && HirBinder.Unwrap(input) is BoundCall { Callee: var callee }
        && HirBinder.Unwrap(callee).WrittenName is { } name
            ? name
            : null;

    private static Claim Build(
        BoundModule hir,
        BoundDecl declaration,
        string host,
        BoundTypeRef hostTypeRef,
        BoundType hostBoundType,
        BoundTransitions transitions,
        BoundTransitionEntry entry,
        BoundForall block)
    {
        Claim Refuse(string why) => new(host, block, null, null, why);

        var analysis = hir.Analysis;
        if (CallCapabilityAnalyzer.CapabilityReadBy(entry, hir) is { } capability)
            return Refuse($"`{entry.Name}` reads the capability `{capability}`, for which a claim states no value");
        if (entry.Arrows.Any(arrow => arrow.Inherited) && !transitions.Decorating)
            return Refuse($"`{entry.Name}` runs the guards and checks of its union's transition, which this tier does not encode on the shape");

        string? union;
        BoundType? stateBoundType;
        if (transitions.WholeRecord)
        {
            union = null;
            stateBoundType = null;
        }
        else if (transitions.TargetField is not { } field)
        {
            union = host;
            stateBoundType = hostBoundType;
        }
        else
        {
            var fields = declaration is BoundRecordDecl record ? record.Fields : [];
            var declared = fields.FirstOrDefault(f => string.Equals(f.Name, field, StringComparison.Ordinal))?.Type;
            stateBoundType = declared?.Type ?? declared?.Bind(analysis);
            union = declared?.BaseTypeName(analysis);
        }
        IReadOnlyList<EffectiveVariant> variants = [];
        if (!transitions.WholeRecord
            && (union is null || (variants = analysis.EffectiveVariantsOf(union) ?? []) is not { Count: > 0 }))
            return Refuse($"the state of `{host}` is not a union whose variants this tier knows");

        var at = block.Location;
        var boolType = BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], at);
        var calls = PayloadCaseConstruction.CallsOf(analysis);

        BoundExpr SelfRef(SourceLocation loc) =>
            new BoundParameterReference(Synthesis.NoSyntax, hostBoundType, Self, new BoundParameterSymbol(Self))
            { Synthesized = true, SynthesizedAt = loc };

        BoundExpr StateExpr(SourceLocation loc) => transitions.TargetField is { } governed
            ? new BoundMemberAccess(Synthesis.NoSyntax, stateBoundType, SelfRef(loc), governed, null)
            { Synthesized = true, SynthesizedAt = loc }
            : SelfRef(loc);

        BoundExpr Variant(string name) => VariantValue(union!, name, stateBoundType, at);
        BoundExpr True() => new BoundLiteral(Synthesis.NoSyntax, boolType, LiteralKind.Boolean, "true")
        { Synthesized = true, SynthesizedAt = at };
        BoundExpr False() => new BoundLiteral(Synthesis.NoSyntax, boolType, LiteralKind.Boolean, "false")
        { Synthesized = true, SynthesizedAt = at };
        BoundExpr And(BoundExpr left, BoundExpr right) =>
            new BoundBinary(Synthesis.NoSyntax, boolType, left, "&&", right)
            { Synthesized = true, SynthesizedAt = at };
        BoundExpr Or(BoundExpr left, BoundExpr right) =>
            new BoundBinary(Synthesis.NoSyntax, boolType, left, "||", right)
            { Synthesized = true, SynthesizedAt = at };
        BoundExpr Cond(BoundExpr condition, BoundExpr thenExpr, BoundExpr elseExpr, SourceLocation loc, BoundType? type) =>
            new BoundConditional(Synthesis.NoSyntax, type, condition, thenExpr, elseExpr)
            { Synthesized = true, SynthesizedAt = loc };

        // A clause a decorating block adds to an arrow of its union does not see the names the arrow's sources bind.
        var added = transitions.Decorating
            ? transitions.Lent.Select(lent => lent.Clauses).OfType<BoundTransitionArrow>()
                .SelectMany(clauses => clauses.Checks.Concat<BoundNode>(clauses.Updates).Concat(clauses.Events))
                .ToHashSet<BoundNode>(ReferenceEqualityComparer.Instance)
            : [];
        BoundExpr Rebind(BoundExpr expr, BoundTransitionArrow? arrow, BoundNode clause) => entry.IsCreation
            ? expr
            : RebindToHost(expr, hostBoundType, hir, arrow is null || added.Contains(clause) ? [] : arrow.SourcePatterns, StateExpr);

        var taken = new List<(BoundExpr When, BoundExpr Checks, BoundExpr Yields, BoundExpr? Source, BoundTransitionArrow Arrow, BoundExpr? Guard, ImmutableArray<BoundExpr> CheckConditions)>();
        foreach (var arrow in entry.Arrows)
        {
            BoundExpr? source = null;
            if (arrow.FromAny)
            {
                source = True();
            }
            else if (!arrow.FromInit)
            {
                foreach (var name in arrow.Sources)
                {
                    BoundExpr test = name == "_" ? True()
                        : variants.FirstOrDefault(v => v.Name == name) is { IsPayloadFree: false }
                            ? new BoundMatch(
                                Synthesis.NoSyntax,
                                boolType,
                                StateExpr(at),
                                [
                                    new BoundMatchArm(
                                        Synthesis.NoSyntax,
                                        new BoundVariantPattern(
                                            Synthesis.NoSyntax, stateBoundType, stateBoundType, name,
                                            stateBoundType is not null ? new BoundVariantSymbol(stateBoundType, name) : null,
                                            null, [])
                                        { Synthesized = true, SynthesizedAt = at, UnionOwner = union },
                                        null,
                                        True())
                                    { Synthesized = true, SynthesizedAt = at },
                                    new BoundMatchArm(
                                        Synthesis.NoSyntax,
                                        new BoundWildcardPattern(Synthesis.NoSyntax, stateBoundType, stateBoundType)
                                        { Synthesized = true, SynthesizedAt = at },
                                        null,
                                        False())
                                    { Synthesized = true, SynthesizedAt = at },
                                ],
                                UndecidedMatch)
                            { Synthesized = true, SynthesizedAt = at }
                            : new BoundBinary(Synthesis.NoSyntax, boolType, StateExpr(at), "==", Variant(name))
                            { Synthesized = true, SynthesizedAt = at };
                    source = source is null ? test : Or(source, test);
                }
            }
            var guard = arrow.Guard is null ? null : Rebind(arrow.Guard, arrow, arrow.Guard);
            var checkConditions = arrow.Checks.Select(c => Rebind(c.Condition, arrow, c)).ToImmutableArray();
            var when = (source, guard) switch
            {
                (null, null) => True(),
                (null, { } g) => g,
                ({ } s, null) => s,
                ({ } s, { } g) => And(s, g),
            };
            BoundExpr checks = checkConditions.Length == 0 ? True() : checkConditions[0];
            for (var c = 1; c < checkConditions.Length; c++)
                checks = And(checks, checkConditions[c]);

            BoundExpr? target = null;
            if (arrow.Target is { } written)
            {
                var reboundTarget = Rebind(written, arrow, written);
                if (union is not null && VariantName(reboundTarget, union, variants) is { } name)
                    target = Variant(name);
                else if (union is not null && PayloadVariant(reboundTarget, union, stateBoundType, variants, calls) is { } built)
                    target = built;
                else
                    target = reboundTarget;
            }
            BoundExpr yields;
            if (transitions.TargetField is not null || transitions.WholeRecord)
            {
                var updates = new List<BoundExpr>();
                if (target is not null && transitions.TargetField is { } targetField)
                    updates.Add(new BoundFieldInit(Synthesis.NoSyntax, stateBoundType, [targetField], null, target)
                    { Synthesized = true, SynthesizedAt = at });
                foreach (var update in arrow.Updates)
                {
                    var reboundValue = Rebind(update.Value, arrow, update);
                    updates.Add(ReferenceEquals(reboundValue, update.Value)
                        ? update
                        : update with { Value = reboundValue });
                }
                yields = updates.Count == 0
                    ? SelfRef(at)
                    : new BoundWith(Synthesis.NoSyntax, hostBoundType, SelfRef(at), [.. updates])
                    { Synthesized = true, SynthesizedAt = at };
            }
            else
            {
                if (arrow.Updates.Length > 0)
                    return Refuse($"an arrow of `{entry.Name}` updates fields of a union value");
                yields = target ?? SelfRef(at);
            }
            taken.Add((when, checks, yields, source, arrow, guard, checkConditions));
        }
        if (taken.Count == 0)
            return Refuse($"`{entry.Name}` has no arrow");

        BoundExpr accepts = False();
        BoundExpr value = entry.IsCreation ? taken[^1].Yields : SelfRef(at);
        for (var i = taken.Count - 1; i >= 0; i--)
        {
            var item = taken[i];
            accepts = Cond(item.When, item.Checks, accepts, at, boolType);
            BoundExpr selected = Cond(True(), item.Yields, item.Yields, item.Arrow.Location, hostBoundType);
            for (var c = item.CheckConditions.Length - 1; c >= 0; c--)
                selected = Cond(item.CheckConditions[c], selected, value, ConditionSite(item.CheckConditions[c]), hostBoundType);
            if (item.Guard is { } guard)
                selected = Cond(guard, selected, value, ConditionSite(guard), hostBoundType);
            value = item.Source is { } source ? Cond(source, selected, value, at, hostBoundType) : selected;
        }

        var parameters = new List<BoundParameter>();
        if (!entry.IsCreation)
            parameters.Add(new BoundParameter(Synthesis.NoSyntax, Self, hostTypeRef, [])
            { Synthesized = true, SynthesizedAt = at });
        parameters.AddRange(entry.Parameters);

        var rowSlots = parameters
            .Select(p => new BoundRowSlot(p.Name, BoundRowSlotKind.Parameter, null, p.Type.Type))
            .ToImmutableArray();

        var bindings = block.Bindings
            .Select(b =>
            {
                ScopeType? declared = b.Declared;
                BoundType? boundType = b.Type;
                if (b.TypeSpelling is null)
                {
                    if (entry.Parameters.FirstOrDefault(p => string.Equals(p.Name, b.Name, StringComparison.Ordinal)) is { } param)
                    {
                        boundType = param.Type.Type ?? param.Type.Bind(analysis) ?? b.Type;
                        declared = param.Type.AsScopeType
                            ?? (boundType is not null ? ScopeType.Of(boundType) : b.Declared);
                    }
                    else if (string.Equals(b.Name, TransitionClaims.StateBinding, StringComparison.Ordinal))
                    {
                        boundType = hostBoundType;
                        declared = ScopeType.Of(hostBoundType);
                    }
                }
                return new BoundForallBinding(b.Syntax, b.Name, declared, boundType, b.UsedAtTwoTypes)
                {
                    Synthesized = true,
                    SynthesizedAt = b.Location,
                    SynthesizedEnd = b.End,
                };
            })
            .ToImmutableArray();
        var bound = new HashSet<string>(bindings.Select(b => b.Name), StringComparer.Ordinal);
        var rows = new List<BoundVerifyRow>();
        foreach (var row in block.Rows)
        {
            if (row.Inputs is not [{ Value: var inputValue }] || HirBinder.Unwrap(inputValue) is not BoundCall call)
                return Refuse("a row of the claim is not a call of the transition");
            if (call.Arguments.Any(a => HirBinder.Unwrap(a) is BoundFieldInit))
                return Refuse("a row of the claim passes a named argument");
            if (call.Arguments.Length != parameters.Count)
                return Refuse($"a row of the claim passes {call.Arguments.Length} argument(s) where `{entry.Name}` takes {parameters.Count}");
            var inputs = Inputs(call, bound);
            var expected = row.Expectation;
            if (expected.Equality is { } equal)
            {
                var qualifiedEqual = Qualify(equal, hostTypeRef, bound, hir);
                if (!ReferenceEquals(qualifiedEqual, equal))
                    expected = expected with { Equality = qualifiedEqual };
            }
            if (expected.PatternItems is { } items)
            {
                expected = expected with
                {
                    PatternItems =
                    [
                        .. items.Select(item =>
                        {
                            if (item.Field is { Path.Length: 1 } f
                                && analysis.MemberBaseTypeName(host, f.Path[0]) is { } fieldType)
                            {
                                var fieldBound = analysis.BindTypeNamed(fieldType, f.Location)
                                    ?? BoundType.Made(fieldType, new BoundTypeIdentity.BuiltIn(fieldType), [], f.Location);
                                var slotRef = SynthTypeRef(fieldBound, f.Location);
                                var qualifiedValue = Qualify(f.Value, slotRef, bound, hir);
                                return ReferenceEquals(qualifiedValue, f.Value)
                                    ? item
                                    : item with { Field = f with { Value = qualifiedValue } };
                            }
                            return item;
                        }),
                    ],
                };
            }
            rows.Add(new BoundVerifyRow(row.Syntax, inputs, rowSlots, expected, row.SubjectExplicit, row.StartsFromState)
            {
                Synthesized = true,
                SynthesizedAt = row.Location,
                SynthesizedEnd = row.End,
            });
        }

        // The transition's own rows lend their arguments as sample inputs (§6.10). Their expectations give no verdict.
        var examples = new List<BoundVerifyRow>();
        foreach (var row in transitions.Verify.SelectMany(verify => verify.Rows))
        {
            if (row.Inputs is not [{ Value: var inputValue }]
                || HirBinder.Unwrap(inputValue) is not BoundCall call
                || HirBinder.Unwrap(call.Callee).WrittenName is not { } called
                || !ReferenceEquals(EntryCalledBy(transitions, called, call), entry)
                || call.Arguments.Length != parameters.Count
                || call.Arguments.Any(a => HirBinder.Unwrap(a) is BoundFieldInit))
                continue;
            var none = new BoundExpectation(row.Expectation.Syntax, null, row.Expectation.Comparison, null, null, null)
            { Synthesized = true, SynthesizedAt = row.Location };
            examples.Add(new BoundVerifyRow(row.Syntax, Inputs(call, []), rowSlots, none, false, row.StartsFromState)
            {
                Synthesized = true,
                SynthesizedAt = row.Location,
                SynthesizedEnd = row.End,
            });
        }

        var claim = new BoundForall(block.Syntax, block.Name, bindings, block.Where, [.. rows], block.Fulfills, block.Doc)
        {
            Synthesized = true,
            SynthesizedAt = block.Location,
            SynthesizedEnd = block.End,
        };

        var notAllowed = new BoundUnresolvedReference(Synthesis.NoSyntax, null, "NotAllowed")
        {
            Synthesized = true,
            SynthesizedAt = at,
        };
        var acceptsCheck = new BoundCheck(Synthesis.NoSyntax, $"{entry.Name} succeeds", accepts, notAllowed, null)
        {
            Synthesized = true,
            SynthesizedAt = at,
        };
        var body = new BoundBlock(
            Synthesis.NoSyntax,
            hostBoundType,
            [new BoundReturn(Synthesis.NoSyntax, value) { Synthesized = true, SynthesizedAt = at }],
            null)
        {
            Synthesized = true,
            SynthesizedAt = at,
            SynthesizedForm = BoundBlockForm.Block,
        };
        var claimChecks = new List<BoundCheck>();
        if (block.Rows.Any(row => row.Expectation.ObservesRejection))
        {
            // The first selected arrow owns the rejection, even if a later guard also holds.
            BoundExpr selected = False();
            BoundExpr listed = False();
            foreach (var item in taken)
            {
                for (var i = 0; i < item.CheckConditions.Length; i++)
                {
                    var check = item.Arrow.Checks[i];
                    var holds = Cond(selected, True(), Cond(item.When, item.CheckConditions[i], True(), at, boolType), at, boolType);
                    claimChecks.Add(check with { Condition = holds, Rejects = Rebind(check.Rejects, item.Arrow, check) });
                }
                listed = Or(listed, item.Source ?? True());
                selected = Or(selected, item.When);
            }
            if (entry.OtherwiseRejects is { } otherwise)
                claimChecks.Add(acceptsCheck with
                {
                    Condition = Cond(listed, selected, True(), at, boolType),
                    Rejects = Rebind(otherwise, null, otherwise),
                });
            if (claimChecks.Any(check => TransitionRejections.IsValuePayload(check.Rejects) || check.RejectionForm is null))
                return Refuse("a transition rejects with a computed error whose kind this tier cannot identify");
            claimChecks.Add(acceptsCheck with { Condition = selected });
        }
        else
            claimChecks.Add(acceptsCheck);

        var function = new BoundFunctionDecl(
            Synthesis.NoSyntax,
            FunctionName(host, transitions.OverloadName(entry)),
            Visibility.Public,
            null,
            FunctionKind.Pure,
            [.. parameters],
            hostTypeRef,
            [],
            [],
            [],
            [.. claimChecks],
            examples.Count == 0 ? [] : [new BoundVerify(Synthesis.NoSyntax, "examples", [.. examples], [], null)
            {
                Synthesized = true,
                SynthesizedAt = at,
            }],
            [claim],
            body,
            [],
            null)
        {
            Synthesized = true,
            SynthesizedAt = at,
            SamplesDecoratedCommand = transitions.Decorating,
            CommandEvents = block.Rows.Any(row => row.Expectation.Emits is not null
                || entry.Emits && row.Expectation.Rejects is null)
                ? [.. taken.Select(item => (item.When, item.Arrow.Events.Select(e => Rebind(e, item.Arrow, e)).ToImmutableArray()))]
                : [],
        };

        return new Claim(host, block, function, claim, null);

        ImmutableArray<BoundRowInput> Inputs(BoundCall call, HashSet<string> binders) =>
        [
            .. call.Arguments.Select((argument, i) => new BoundRowInput(
                Synthesis.NoSyntax,
                Qualify(argument, parameters[i].Type, binders, hir),
                rowSlots[i])
            { Synthesized = true, SynthesizedAt = argument.Location }),
        ];
    }

    private static BoundTypeRef SynthTypeRef(BoundType type, SourceLocation at) =>
        new(Synthesis.NoSyntax, type) { Synthesized = true, SynthesizedAt = at };

    private static BoundPath VariantValue(string union, string name, BoundType? unionType, SourceLocation at) =>
        new(
            Synthesis.NoSyntax,
            unionType,
            [union, "Variants", name],
            null,
            unionType is not null ? new BoundVariantSymbol(unionType, name) : null)
        {
            Synthesized = true,
            SynthesizedAt = at,
        };

    private static string? VariantName(BoundExpr written, string union, IReadOnlyList<EffectiveVariant> variants)
    {
        var unwrapped = HirBinder.Unwrap(written);
        var name = unwrapped.WrittenName
            ?? (unwrapped.WrittenPath is { Count: >= 2 } q
                && (q[^2] == union || (q.Count >= 3 && q[^2] == "Variants" && q[^3] == union))
                    ? q[^1]
                    : null);
        return name is not null && variants.Any(v => v.Name == name && v.IsPayloadFree) ? name : null;
    }

    private static BoundCall? PayloadVariant(
        BoundExpr written,
        string union,
        BoundType? unionType,
        IReadOnlyList<EffectiveVariant> variants,
        Func<BoundExpr, bool> calls)
    {
        if (PayloadCaseConstruction.Of(written, name => name == union ? variants : null, _ => union, calls) is not { } built)
            return null;
        var symbol = unionType is not null ? new BoundVariantSymbol(unionType, built.Case.Name) : null;
        return new BoundCall(
            Synthesis.NoSyntax,
            unionType,
            VariantValue(union, built.Case.Name, unionType, written.Location),
            [.. built.Values],
            symbol,
            null,
            null)
        {
            Synthesized = true,
            SynthesizedAt = written.Location,
            SynthesizedEnd = written.End,
        };
    }

    internal static BoundExpr Qualify(BoundExpr value, BoundTypeRef slot, HashSet<string> bound, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var unwrapped = HirBinder.Unwrap(value);
        var slotUnion = slot.BaseTypeName(analysis);
        var unionType = slot.Type
            ?? slot.Bind(analysis)
            ?? analysis.BindTypeNamed(slotUnion, value.Location);
        if (unwrapped is BoundCall or BoundRecord or BoundMap
            && analysis.EffectiveVariantsOf(slotUnion) is { } payloadVariants
            && PayloadVariant(unwrapped, slotUnion, unionType, payloadVariants, PayloadCaseConstruction.CallsOf(analysis)) is { } payload)
            return payload;
        if (unwrapped.WrittenName is not { } idName || bound.Contains(idName))
            return value;
        if (analysis.EffectiveVariantsOf(slotUnion) is not { } variants
            || !variants.Any(v => v.Name == idName && v.IsPayloadFree))
        {
            return value;
        }
        return VariantValue(slotUnion, idName, unionType, value.Location);
    }

    /// <summary>Rewrites a transition arrow clause so that both the SMT encoder and the Core-IR lowerer read it off the
    /// synthesized <c>self</c> parameter: a host field reads off <c>self</c>, and a name that one of
    /// <paramref name="sources"/> binds reads off the state.</summary>
    private static BoundExpr RebindToHost(
        BoundExpr expr, BoundType hostType, BoundModule hir, ImmutableArray<BoundPattern> sources, Func<SourceLocation, BoundExpr> state)
    {
        var binding = sources.Where(pattern => pattern.Binders.Length > 0).ToList();

        // A clause reads a source's name as a parameter, and no parameter of the transition has the same name (TRULIC2003).
        bool BoundBySource(BoundSymbol? symbol) => symbol is BoundParameterSymbol { Name: var name }
            && binding.Any(pattern => pattern.Binders.Any(binder => binder.Name == name));

        // The clause runs only in a state that a source takes, so the patterns need no arm for any other state.
        BoundExpr OffState(BoundExpr read) => new BoundMatch(
            Synthesis.NoSyntax,
            read.Type,
            state(read.Location),
            [
                .. binding.Select(pattern => new BoundMatchArm(Synthesis.NoSyntax, pattern, null, read)
                { Synthesized = true, SynthesizedAt = read.Location }),
            ],
            UndecidedMatch)
        {
            Synthesized = true,
            SynthesizedAt = read.Location,
            SynthesizedEnd = read.End,
            SubjectMeetsAnArm = true,
        };

        BoundExpr SelfRef(SourceLocation loc) =>
            new BoundParameterReference(Synthesis.NoSyntax, hostType, Self, new BoundParameterSymbol(Self))
            { Synthesized = true, SynthesizedAt = loc };

        // A synthesized path has no syntax to type its prefixes by, so each read holds the type of what it reads off.
        BoundExpr? Reads(BoundPath path, BoundExpr from, int start)
        {
            var owning = hir.Owning(path);
            var read = from;
            for (var i = start; i < path.Parts.Length; i++)
            {
                var last = i == path.Parts.Length - 1;
                if ((last ? path.Type : owning.PathPrefixTypeAt(path, i + 1)) is not { } type)
                    return null;
                // A part whose field declares an option, and whose next part is a member of the value the option holds,
                // is one that a presence test narrows.
                var option = last || read.Type is not { } owner ? null : owning.MemberTypeOf(owner, path.Parts[i]);
                var held = option is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
                    && owning.MemberTypeOf(option, path.Parts[i + 1]) is null
                    && owning.MemberTypeOf(payload, path.Parts[i + 1]) is not null ? payload : null;
                read = new BoundMemberAccess(
                    Synthesis.NoSyntax, held is null ? type : option, read, path.Parts[i], last ? path.Symbol : null)
                {
                    Synthesized = true,
                    SynthesizedAt = path.Location,
                    SynthesizedEnd = path.End,
                };
                if (held is not null)
                    read = new BoundPresentRead(Synthesis.NoSyntax, held, read, option!)
                    {
                        Synthesized = true,
                        SynthesizedAt = path.Location,
                        SynthesizedEnd = path.End,
                    };
            }
            return read;
        }

        BoundStmt RewriteStmt(BoundStmt stmt) => stmt switch
        {
            BoundLet let => Rewrite(let.Value) is var v && ReferenceEquals(v, let.Value) ? let : let with { Value = v },
            BoundReturn ret => Rewrite(ret.Value) is var v && ReferenceEquals(v, ret.Value) ? ret : ret with { Value = v },
            BoundReject rej => Rewrite(rej.Error) is var v && ReferenceEquals(v, rej.Error) ? rej : rej with { Error = v },
            BoundEmit emit => Rewrite(emit.Event) is var v && ReferenceEquals(v, emit.Event) ? emit : emit with { Event = v },
            BoundExpressionStatement es => Rewrite(es.Expression) is var v && ReferenceEquals(v, es.Expression) ? es : es with { Expression = v },
            BoundIf ifs => RewriteIf(ifs),
            _ => stmt,
        };

        BoundIf RewriteIf(BoundIf ifs)
        {
            var cond = Rewrite(ifs.Condition);
            var thenBlock = (BoundBlock)Rewrite(ifs.Then);
            var elseBlock = ifs.Else is null ? null : (BoundBlock)Rewrite(ifs.Else);
            return ReferenceEquals(cond, ifs.Condition) && ReferenceEquals(thenBlock, ifs.Then) && ReferenceEquals(elseBlock, ifs.Else)
                ? ifs
                : ifs with { Condition = cond, Then = thenBlock, Else = elseBlock };
        }

        ImmutableArray<BoundExpr> RewriteList(ImmutableArray<BoundExpr> list)
        {
            ImmutableArray<BoundExpr>.Builder? builder = null;
            for (var i = 0; i < list.Length; i++)
            {
                var updated = Rewrite(list[i]);
                if (builder is null && !ReferenceEquals(updated, list[i]))
                {
                    builder = ImmutableArray.CreateBuilder<BoundExpr>(list.Length);
                    for (var j = 0; j < i; j++) builder.Add(list[j]);
                }
                builder?.Add(updated);
            }
            return builder is null ? list : builder.MoveToImmutable();
        }

        BoundFieldInit RewriteFieldInit(BoundFieldInit field)
        {
            var key = field.Key is null ? null : Rewrite(field.Key);
            var val = Rewrite(field.Value);
            return ReferenceEquals(key, field.Key) && ReferenceEquals(val, field.Value)
                ? field
                : field with { Key = key, Value = val };
        }

        ImmutableArray<BoundFieldInit> RewriteFieldInits(ImmutableArray<BoundFieldInit> fields)
        {
            ImmutableArray<BoundFieldInit>.Builder? builder = null;
            for (var i = 0; i < fields.Length; i++)
            {
                var updated = RewriteFieldInit(fields[i]);
                if (builder is null && !ReferenceEquals(updated, fields[i]))
                {
                    builder = ImmutableArray.CreateBuilder<BoundFieldInit>(fields.Length);
                    for (var j = 0; j < i; j++) builder.Add(fields[j]);
                }
                builder?.Add(updated);
            }
            return builder is null ? fields : builder.MoveToImmutable();
        }

        BoundExpr Rewrite(BoundExpr node)
        {
            switch (node)
            {
                case BoundFieldReference field:
                    if (field.WrittenWithSelf && field.WrittenPath is { Count: 2 })
                        return new BoundPath(field.Syntax, field.Type, [Self, field.Name], new BoundParameterSymbol(Self), field.Symbol);
                    return new BoundMemberAccess(Synthesis.NoSyntax, field.Type, SelfRef(field.Location), field.Name, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = field.Location,
                        SynthesizedEnd = field.End,
                    };
                case BoundPath path when path.Head is BoundFieldSymbol:
                    return path.Parts.Length > 0 && path.Parts[0] == Self
                        ? path with { Head = new BoundParameterSymbol(Self) }
                        : Reads(path, SelfRef(path.Location), 0) ?? new BoundPath(Synthesis.NoSyntax, path.Type, path.Parts.Insert(0, Self), new BoundParameterSymbol(Self), path.Symbol)
                        {
                            Synthesized = true,
                            SynthesizedAt = path.Location,
                            SynthesizedEnd = path.End,
                        };
                case BoundParameterReference name when BoundBySource(name.Symbol):
                    return OffState(name);
                case BoundPath path when BoundBySource(path.Head):
                    return hir.Owning(path).PathPrefixTypeAt(path, 1) is { } held
                        ? Reads(path, OffState(new BoundParameterReference(Synthesis.NoSyntax, held, path.Parts[0], path.Head)
                        { Synthesized = true, SynthesizedAt = path.Location, SynthesizedEnd = path.End }), 1) ?? path
                        : path;
                case BoundMemberAccess member:
                {
                    var obj = Rewrite(member.Object);
                    return ReferenceEquals(obj, member.Object) ? member : member with { Object = obj };
                }
                case BoundBinary binary:
                {
                    var left = Rewrite(binary.Left);
                    var right = Rewrite(binary.Right);
                    return ReferenceEquals(left, binary.Left) && ReferenceEquals(right, binary.Right)
                        ? binary
                        : binary with { Left = left, Right = right };
                }
                case BoundUnary unary:
                {
                    var operand = Rewrite(unary.Operand);
                    return ReferenceEquals(operand, unary.Operand) ? unary : unary with { Operand = operand };
                }
                case BoundCall call:
                {
                    var callee = Rewrite(call.Callee);
                    var args = RewriteList(call.Arguments);
                    var recv = call.Receiver is null ? null : Rewrite(call.Receiver);
                    return ReferenceEquals(callee, call.Callee) && args.Equals(call.Arguments) && ReferenceEquals(recv, call.Receiver)
                        ? call
                        : call with { Callee = callee, Arguments = args, Receiver = recv };
                }
                case BoundIndex index:
                {
                    var col = Rewrite(index.Collection);
                    var idx = Rewrite(index.Index);
                    return ReferenceEquals(col, index.Collection) && ReferenceEquals(idx, index.Index)
                        ? index
                        : index with { Collection = col, Index = idx };
                }
                case BoundFieldInit init:
                    return RewriteFieldInit(init);
                case BoundIndexedFieldUpdate indexed:
                {
                    var segs = indexed.Segments.Select(s =>
                    {
                        var i = s.Index is null ? null : Rewrite(s.Index);
                        return ReferenceEquals(i, s.Index) ? s : s with { Index = i };
                    }).ToImmutableArray();
                    var val = Rewrite(indexed.Value);
                    var sameSegs = true;
                    for (var k = 0; k < segs.Length; k++)
                        if (!ReferenceEquals(segs[k], indexed.Segments[k])) { sameSegs = false; break; }
                    return sameSegs && ReferenceEquals(val, indexed.Value) ? indexed : indexed with { Segments = segs, Value = val };
                }
                case BoundWith with:
                {
                    var baseExpr = Rewrite(with.Base);
                    var updates = RewriteList(with.Updates);
                    return ReferenceEquals(baseExpr, with.Base) && updates.Equals(with.Updates)
                        ? with
                        : with with { Base = baseExpr, Updates = updates };
                }
                case BoundMatch match:
                {
                    var subject = Rewrite(match.Subject);
                    var arms = match.Arms.Select(arm =>
                    {
                        var g = arm.Guard is null ? null : Rewrite(arm.Guard);
                        var b = Rewrite(arm.Body);
                        return ReferenceEquals(g, arm.Guard) && ReferenceEquals(b, arm.Body) ? arm : arm with { Guard = g, Body = b };
                    }).ToImmutableArray();
                    var sameArms = true;
                    for (var k = 0; k < arms.Length; k++)
                        if (!ReferenceEquals(arms[k], match.Arms[k])) { sameArms = false; break; }
                    return ReferenceEquals(subject, match.Subject) && sameArms
                        ? match
                        : match with { Subject = subject, Arms = arms };
                }
                case BoundTable table:
                {
                    var inputs = RewriteList(table.Inputs);
                    var rows = table.Rows.Select(r =>
                    {
                        var res = Rewrite(r.Result);
                        return ReferenceEquals(res, r.Result) ? r : r with { Result = res };
                    }).ToImmutableArray();
                    var sameRows = true;
                    for (var k = 0; k < rows.Length; k++)
                        if (!ReferenceEquals(rows[k], table.Rows[k])) { sameRows = false; break; }
                    return inputs.Equals(table.Inputs) && sameRows ? table : table with { Inputs = inputs, Rows = rows };
                }
                case BoundRecord record:
                {
                    var fields = RewriteFieldInits(record.Fields);
                    return fields.Equals(record.Fields) ? record : record with { Fields = fields };
                }
                case BoundMap map:
                {
                    var entries = RewriteFieldInits(map.Entries);
                    return entries.Equals(map.Entries) ? map : map with { Entries = entries };
                }
                case BoundSome some:
                {
                    var val = Rewrite(some.Value);
                    return ReferenceEquals(val, some.Value) ? some : some with { Value = val };
                }
                case BoundConditional cond:
                {
                    var c = Rewrite(cond.Condition);
                    var t = Rewrite(cond.Then);
                    var e = Rewrite(cond.Else);
                    return ReferenceEquals(c, cond.Condition) && ReferenceEquals(t, cond.Then) && ReferenceEquals(e, cond.Else)
                        ? cond
                        : cond with { Condition = c, Then = t, Else = e };
                }
                case BoundList list:
                {
                    var elements = RewriteList(list.Elements);
                    return elements.Equals(list.Elements) ? list : list with { Elements = elements };
                }
                case BoundLambda lambda:
                {
                    var body = Rewrite(lambda.Body);
                    return ReferenceEquals(body, lambda.Body) ? lambda : lambda with { Body = body };
                }
                case BoundRounded rounded:
                {
                    var op = Rewrite(rounded.Operand);
                    var inc = rounded.Increment is null ? null : Rewrite(rounded.Increment);
                    return ReferenceEquals(op, rounded.Operand) && ReferenceEquals(inc, rounded.Increment)
                        ? rounded
                        : rounded with { Operand = op, Increment = inc };
                }
                case BoundBlock block:
                {
                    var stmts = block.Statements.Select(RewriteStmt).ToImmutableArray();
                    var res = block.Result is null ? null : Rewrite(block.Result);
                    var sameStmts = true;
                    for (var k = 0; k < stmts.Length; k++)
                        if (!ReferenceEquals(stmts[k], block.Statements[k])) { sameStmts = false; break; }
                    return sameStmts && ReferenceEquals(res, block.Result)
                        ? block
                        : block with { Statements = stmts, Result = res };
                }
                case BoundConversion conv:
                {
                    var op = Rewrite(conv.Operand);
                    return ReferenceEquals(op, conv.Operand) ? conv : conv with { Operand = op };
                }
                case BoundLanding landing:
                {
                    var op = Rewrite(landing.Operand);
                    return ReferenceEquals(op, landing.Operand) ? landing : landing with { Operand = op };
                }
                case BoundPresentRead read:
                {
                    var op = Rewrite(read.Operand);
                    return ReferenceEquals(op, read.Operand) ? read : read with { Operand = op };
                }
                default:
                    return node;
            }
        }

        return Rewrite(expr);
    }
}
