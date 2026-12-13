using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class TransitionClaimFunctions
{
    internal static SourceLocation ConditionSite(AstNode condition) =>
        new(condition.Location.Line, -condition.Location.Column);
    private const string Self = "self";

    internal sealed record Claim(
        string Host,
        ForallBlock Source,
        FunctionDecl? Function,
        ForallBlock? Block,
        string? Refusal);

    internal static string FunctionName(string host, string entry) => $"{HiddenPrefix}{host}_{entry}";

    private const string HiddenPrefix = "__transition_";

    internal static bool IsHidden(FunctionDecl function) => IsHidden(function.Name);

    /// <summary>Whether the function named <paramref name="name"/> is one a claim builds for a transition.</summary>
    internal static bool IsHidden(string name) => name.StartsWith(HiddenPrefix, StringComparison.Ordinal);

    public static IReadOnlyList<Claim> Build(ModuleDecl module, ModuleAnalysis analysis)
    {
        var claims = new List<Claim>();
        foreach (var (declaration, host, transitions, hostType) in TransitionClaims.Blocks(module))
        {
            foreach (var block in transitions.ForallBlocks)
            {
                var entry = TransitionClaims.EntryOf(block, transitions);
                var name = block.Assertions.Select(TransitionClaims.RowEntryName).FirstOrDefault(n => n is not null);
                claims.Add(entry is not null
                    ? Build(declaration, host, hostType, transitions, entry, block, analysis)
                    : name is not null && transitions.Entries.Any(e => e.Name == name)
                        ? new Claim(host, block, null, null, $"the claim's rows select no single overload of `{name}`")
                        : new Claim(host, block, null, null, "the claim calls no transition this block declares"));
            }
        }
        return claims;
    }

    private static Claim Build(
        AstNode declaration, string host, TypeRef hostType, TransitionsBlock transitions,
        TransitionEntry entry, ForallBlock block, ModuleAnalysis analysis)
    {
        Claim Refuse(string why) => new(host, block, null, null, why);

        if (transitions.Capabilities.Count > 0)
            return Refuse("a transition of a block that uses capabilities is not encoded");
        if (entry.Arrows.Any(arrow => arrow.Inherited))
            return Refuse($"`{entry.Name}` runs the guards and checks of its union's transition, which this tier does not encode on the shape");

        string? union;
        if (transitions.WholeRecord)
        {
            union = null;
        }
        else if (transitions.TargetField is not { } field)
        {
            union = host;
        }
        else
        {
            var fields = declaration switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => [],
            };
            union = fields.FirstOrDefault(f => string.Equals(f.Name, field, StringComparison.Ordinal))?.Type
                is { } declared ? analysis.BaseTypeName(declared) : null;
        }
        IReadOnlyList<EffectiveVariant> variants = [];
        if (!transitions.WholeRecord
            && (union is null || (variants = analysis.EffectiveVariantsOf(union) ?? []) is not { Count: > 0 }))
            return Refuse($"the state of `{host}` is not a union whose variants this tier knows");

        var at = block.Location;
        var calls = PayloadCaseConstruction.SyntaxCallsOf(analysis);
        var state = transitions.TargetField is { } governed
            ? (AstNode)new QualifiedIdentifierExpr([Self, governed], at)
            : new IdentifierExpr(Self, at);

        AstNode Variant(string name) => new QualifiedIdentifierExpr([union!, "Variants", name], at);
        AstNode True() => new LiteralExpr(LiteralKind.Boolean, "true", at);
        AstNode False() => new LiteralExpr(LiteralKind.Boolean, "false", at);
        AstNode And(AstNode left, AstNode right) => new BinaryExpr(left, "&&", right, at);
        AstNode Or(AstNode left, AstNode right) => new BinaryExpr(left, "||", right, at);

        var taken = new List<(AstNode When, AstNode Checks, AstNode Yields, AstNode? Source, TransitionArrow Arrow)>();
        foreach (var arrow in entry.Arrows)
        {
            if (arrow.SourcePatterns?.FirstOrDefault(TransitionPatterns.Binds) is { } binding)
                return Refuse($"an arrow of `{entry.Name}` starts from the pattern `{TrulicExpressionFormatter.Format(binding).Replace($"{union}.Variants.", "", StringComparison.Ordinal)}`, which binds "
                    + string.Join(", ", TransitionPatterns.Binders(binding).Select(b => $"`{b.Name}`"))
                    + " from the state's payload, and this tier does not bind a state's payload");
            AstNode? source = null;
            if (arrow.FromAny)
            {
                source = True();
            }
            else if (!arrow.FromInit)
            {
                foreach (var name in arrow.SourceVariants)
                {
                    if (variants.FirstOrDefault(v => v.Name == name) is { Holds: not null })
                        return Refuse($"an arrow of `{entry.Name}` starts from the type case `{name}`, a state holding a value of its type, which this tier does not build");
                    var test = name == "_" ? True()
                        : variants.FirstOrDefault(v => v.Name == name) is { PayloadFields.Count: > 0 }
                            ? new MatchExpr(state, [
                                new MatchArm(Variant(name), null, True(), at),
                                new MatchArm(new IdentifierExpr("_", at), null, False(), at)], at)
                            : new BinaryExpr(state, "==", Variant(name), at);
                    source = source is null ? test : Or(source, test);
                }
            }
            var when = (source, arrow.Guard) switch
            {
                (null, null) => True(),
                (null, { } guard) => guard,
                ({ } s, null) => s,
                ({ } s, { } guard) => And(s, guard),
            };
            var checks = arrow.Checks.Count == 0
                ? True()
                : arrow.Checks.Select(c => c.Condition).Aggregate(And);

            AstNode? target = null;
            if (arrow.TargetVariant is { } written)
            {
                if (union is not null && VariantName(written, union, variants) is { } name)
                    target = Variant(name);
                else if (union is not null && PayloadVariant(written, union, variants, calls) is { } built)
                    target = built;
                else
                    return Refuse($"an arrow of `{entry.Name}` enters a state with a payload, which this tier does not build");
            }
            AstNode yields;
            if (transitions.TargetField is { } || transitions.WholeRecord)
            {
                var updates = new List<AstNode>();
                if (target is not null && transitions.TargetField is { } targetField)
                    updates.Add(new FieldAssignment([targetField], target, at));
                updates.AddRange(arrow.WithUpdates);
                yields = updates.Count == 0
                    ? new IdentifierExpr(Self, at)
                    : new WithExpr(new IdentifierExpr(Self, at), updates, at);
            }
            else
            {
                if (arrow.WithUpdates.Count > 0)
                    return Refuse($"an arrow of `{entry.Name}` updates fields of a union value");
                yields = target ?? new IdentifierExpr(Self, at);
            }
            taken.Add((when, checks, yields, source, arrow));
        }
        if (taken.Count == 0)
            return Refuse($"`{entry.Name}` has no arrow");

        AstNode accepts = False();
        AstNode value = entry.IsCreation ? taken[^1].Yields : new IdentifierExpr(Self, at);
        for (var i = taken.Count - 1; i >= 0; i--)
        {
            accepts = new IfExpr(taken[i].When, taken[i].Checks, accepts, at);
            var item = taken[i];
            AstNode selected = new IfExpr(True(), item.Yields, item.Yields, item.Arrow.Location);
            foreach (var check in item.Arrow.Checks.Reverse())
                selected = new IfExpr(check.Condition, selected, value, ConditionSite(check.Condition));
            if (item.Arrow.Guard is { } guard)
                selected = new IfExpr(guard, selected, value, ConditionSite(guard));
            value = item.Source is { } source ? new IfExpr(source, selected, value, at) : selected;
        }

        var parameters = new List<ParamDecl>();
        if (!entry.IsCreation)
            parameters.Add(new ParamDecl(Self, hostType, [], at));
        parameters.AddRange(entry.Params);

        var function = new FunctionDecl(
            FunctionKind.Pure,
            FunctionName(host, TransitionChains.OverloadName(transitions, entry)),
            parameters,
            hostType,
            Rejects: null,
            Capabilities: [],
            Checks: [new CheckClause($"{entry.Name} succeeds", accepts, new IdentifierExpr("NotAllowed", at), null, at)],
            VerifyBlocks: [],
            Body: new Block([new ReturnStatement(value, at)], null, at),
            Doc: null,
            Fulfills: [],
            at);

        var bindings = block.Bindings
            .Select(b => b with { Type = TransitionClaims.BindingType(b, entry, hostType) })
            .ToList();
        var bound = new HashSet<string>(bindings.Select(b => b.Name), StringComparer.Ordinal);
        var rows = new List<VerifyAssertion>();
        foreach (var row in block.Assertions)
        {
            if (row.Inputs is not [CallExpr call])
                return Refuse("a row of the claim is not a call of the transition");
            if (call.Arguments.Any(a => a is FieldAssignment))
                return Refuse("a row of the claim passes a named argument");
            if (call.Arguments.Count != parameters.Count)
                return Refuse($"a row of the claim passes {call.Arguments.Count} argument(s) where `{entry.Name}` takes {parameters.Count}");
            if (!entry.IsCreation && variants.Any(v => v.Holds is not null)
                && call.Arguments[0] is not (IdentifierExpr or QualifiedIdentifierExpr))
                return Refuse($"a row of the claim starts `{entry.Name}` from a value of a type case of `{union}`, a state holding a value, which this tier does not build");
            var inputs = call.Arguments
                .Select((argument, i) => Qualify(argument, parameters[i].Type, bound, analysis))
                .ToList();
            var expected = row.Expected;
            if (expected.EqualityValue is { } equal)
                expected = expected with { EqualityValue = Qualify(equal, hostType, bound, analysis) };
            if (expected.PatternItems is { } items)
                expected = expected with
                {
                    PatternItems = items
                        .Select(item => item.Field is { Path.Count: 1 } f
                            && analysis.MemberBaseTypeName(host, f.Path[0]) is { } fieldType
                            ? item with { Field = f with { Value = Qualify(f.Value, TypeRef.Simple(fieldType), bound, analysis) } }
                            : item)
                        .ToList(),
                };
            rows.Add(new VerifyAssertion(inputs, expected, row.Location));
        }

        var claim = block with { Bindings = bindings, Assertions = rows };
        return new Claim(host, block, function with { ForallBlocks = [claim] }, claim, null);
    }

    private static string? VariantName(AstNode written, string union, IReadOnlyList<EffectiveVariant> variants)
    {
        var name = written switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr q when q.Parts.Count >= 2
                && (q.Parts[^2] == union || (q.Parts.Count >= 3 && q.Parts[^2] == "Variants" && q.Parts[^3] == union))
                => q.Parts[^1],
            _ => null,
        };
        return name is not null && variants.Any(v => v.Name == name && v.IsPayloadFree) ? name : null;
    }

    private static CallExpr? PayloadVariant(
        AstNode written, string union, IReadOnlyList<EffectiveVariant> variants, Func<AstNode, bool> calls) =>
        PayloadCaseConstruction.Of(written, name => name == union ? variants : null, _ => union, calls) is { } built
            ? new CallExpr(
                new QualifiedIdentifierExpr([union, "Variants", built.Case.Name], written.Location),
                built.Values,
                written.Location)
            : null;

    internal static AstNode Qualify(AstNode value, TypeRef slot, HashSet<string> bound, ModuleAnalysis analysis)
    {
        if (value is CallExpr or ConstructExpr
            && analysis.EffectiveVariantsOf(analysis.BaseTypeName(slot)) is { } payloadVariants
            && PayloadVariant(value, analysis.BaseTypeName(slot), payloadVariants, PayloadCaseConstruction.SyntaxCallsOf(analysis)) is { } payload)
            return payload;
        if (value is not IdentifierExpr id || bound.Contains(id.Name)) return value;
        var union = analysis.BaseTypeName(slot);
        if (analysis.EffectiveVariantsOf(union) is not { } variants
            || !variants.Any(v => v.Name == id.Name && v.IsPayloadFree))
        {
            return value;
        }
        return new QualifiedIdentifierExpr([union, "Variants", id.Name], id.Location);
    }
}
