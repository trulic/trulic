using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Smt;

/// <summary>
/// The proof tier's reading of a <c>transitions</c> block's
/// <c>verify … forall</c> claims (#744). Each claim is about one transition,
/// and the tier answers it the way it answers a function's claim: through a
/// hidden function that does what the transition does, with the claim
/// attached in function-row form. Z3, the sampler, the cache and the result
/// row then treat it as any other claim.
/// <para>
/// The function exists only here. It is built from the NORMALIZED module the
/// dispatcher walks, after the transition rewrite has rooted the host's
/// fields as <c>self.Field</c>, so its state parameter is <c>self</c> and the
/// arrows' guards, checks and updates read it unchanged. It is never added to
/// a module the compiler emits, documents or serves to the editor.
/// </para>
/// <para>
/// The function, for a transition <c>E(p…)</c> of a host <c>H</c>:
/// <c>pure (self: H, p…): H</c>, with one <c>check</c> that holds exactly
/// when the transition succeeds (a listed source, the first arrow whose guard
/// holds, and that arrow's own checks), and a body returning the target of
/// that arrow: the variant for a union's block, <c>self with { F: Target, … }</c>
/// for a shape's or an entity's, <c>self</c> for <c>unchanged</c>. A claim
/// assumes its function's checks, so it is a claim about the inputs on which
/// the transition succeeds; a rejection is a <c>rejects</c> row's business. A
/// creation transition takes no state.
/// </para>
/// </summary>
internal static class TransitionClaimFunctions
{
    /// <summary>Hidden wrappers use negative columns to keep their decisions distinct from source expressions.</summary>
    internal static SourceLocation ConditionSite(AstNode condition) =>
        new(condition.Location.Line, -condition.Location.Column);
    /// <summary>The name the state parameter takes; the transition rewrite
    /// roots a field read on it.</summary>
    private const string Self = "self";

    /// <summary>One claim: the host and the source block it reports under,
    /// and either the function and block the tier discharges or the reason it
    /// cannot be built.</summary>
    internal sealed record Claim(
        string Host,
        ForallBlock Source,
        FunctionDecl? Function,
        ForallBlock? Block,
        string? Refusal);

    /// <summary>The name of the hidden function of a transition. It is no
    /// name a declaration can take, so no call in the module can reach it.</summary>
    internal static string FunctionName(string host, string entry) => $"{HiddenPrefix}{host}_{entry}";

    private const string HiddenPrefix = "__transition_";

    /// <summary>Whether a function is one this class built. Its rows pass
    /// every input as an argument, so a parameter no binding claims is read
    /// by nothing and is no input of the claim.</summary>
    internal static bool IsHidden(FunctionDecl function) =>
        function.Name.StartsWith(HiddenPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Every transitions-block claim of <paramref name="module"/>, in
    /// declaration order, each built over the module's own (normalized) tree.
    /// </summary>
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
        // A decorating block's transition (#744, Q5) runs its union's guards
        // and checks through the union's entry, bound in the union's module.
        if (entry.Arrows.Any(arrow => arrow.Inherited))
            return Refuse($"`{entry.Name}` runs the guards and checks of its union's transition, which this tier does not encode on the shape");

        // The union the state ranges over: the host for a union's block, the
        // governed field's type for a shape's or an entity's.
        // A whole record (#744) is its one state: its arrows start from `_`,
        // enter no state and update the record, so no union is read.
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
        var calls = PayloadCaseConstruction.CallsOf(analysis);
        var state = transitions.TargetField is { } governed
            ? (AstNode)new QualifiedIdentifierExpr([Self, governed], at)
            : new IdentifierExpr(Self, at);

        AstNode Variant(string name) => new QualifiedIdentifierExpr([union!, "Variants", name], at);
        AstNode True() => new LiteralExpr(LiteralKind.Boolean, "true", at);
        AstNode False() => new LiteralExpr(LiteralKind.Boolean, "false", at);
        AstNode And(AstNode left, AstNode right) => new BinaryExpr(left, "&&", right, at);
        AstNode Or(AstNode left, AstNode right) => new BinaryExpr(left, "||", right, at);

        // Each arrow, top down: when it is taken, whether its checks pass,
        // and what it yields.
        var taken = new List<(AstNode When, AstNode Checks, AstNode Yields, AstNode? Source, TransitionArrow Arrow)>();
        foreach (var arrow in entry.Arrows)
        {
            // A source that is a pattern (#744 with #1241, D16) binds the
            // state's payload for the arrow; this function compares the
            // state with a case and binds no payload. The pattern is shown
            // as written, without the qualifier the rewrite gave its case.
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
                    // A type case (#1241, D8) is a state holding a value of
                    // its type, which this tier does not build.
                    if (variants.FirstOrDefault(v => v.Name == name) is { Holds: not null })
                        return Refuse($"an arrow of `{entry.Name}` starts from the type case `{name}`, a state holding a value of its type, which this tier does not build");
                    // A case with a payload is no value to compare the state
                    // with: the source tests the state's case, as a `match`
                    // arm does (#744; recheck P1 of 7b3bf025).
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
                // A case with a payload (#744; local recheck R3), written as
                // a call or as a record literal: its value, in the call form
                // the sampler reads (Z3 builds no payload, so it refuses and
                // the sampler answers).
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

        // First match: arrow i is read only where no earlier arrow was taken.
        // The value past the last arrow is never read, since the check
        // excludes it; it is any value of the result's type.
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
            // The state a row starts from, written as a value of a type case
            // (#1241, D8): the tier builds no state holding a value.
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

    /// <summary>The payload-free variant of <paramref name="union"/> a target
    /// names, bare or qualified, or null.</summary>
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

    /// <summary>
    /// The value of a case with a payload of <paramref name="union"/> a target
    /// or a row writes, bare or qualified, as a call (<c>Hold(n)</c>) or as a
    /// record literal (<c>Checking { Rid: 1, Nights: n }</c>): the call
    /// <c>Union.Variants.Case(…)</c>, its arguments in the case's field order.
    /// Null for anything else, or a literal that does not name each field once,
    /// or a call the typed table resolved to a function
    /// (<paramref name="calls"/>): a row's value of that spelling is the
    /// function's (probe 763), and a target's builds the state, as the
    /// Typer reads it (#744; Codex 4408706838).
    /// </summary>
    private static CallExpr? PayloadVariant(
        AstNode written, string union, IReadOnlyList<EffectiveVariant> variants, Func<AstNode, bool> calls) =>
        PayloadCaseConstruction.Of(written, name => name == union ? variants : null, _ => union, calls) is { } built
            ? new CallExpr(
                new QualifiedIdentifierExpr([union, "Variants", built.Case.Name], written.Location),
                built.Values,
                written.Location)
            : null;

    /// <summary>
    /// A row value in a slot of a union type, written as a bare variant of
    /// that union (the rows of a block may name its own union's variants
    /// bare), in the spelling the encoder reads a variant value in. Any other
    /// value is returned as written.
    /// </summary>
    internal static AstNode Qualify(AstNode value, TypeRef slot, HashSet<string> bound, ModuleAnalysis analysis)
    {
        // A case with a payload (#744; local recheck R3) in the call form the
        // target takes.
        if (value is CallExpr or ConstructExpr
            && analysis.EffectiveVariantsOf(analysis.BaseTypeName(slot)) is { } payloadVariants
            && PayloadVariant(value, analysis.BaseTypeName(slot), payloadVariants, PayloadCaseConstruction.CallsOf(analysis)) is { } payload)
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
