using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirBinder
{
    /// <summary>Binds a pattern that meets a value of <paramref name="inherited"/>, unless the typing pass gives the
    /// pattern its own slot. <paramref name="handling"/> is set for an arm of a <c>match</c> that takes rejections.</summary>
    private BoundPattern BindPattern(AstNode pattern, BoundType? inherited, RejectionHandling? handling)
    {
        if (_bySyntax.TryGetValue(pattern, out var known) && known is BoundPattern existing)
            return existing;
        var slot = _facts.PatternSlotOf(pattern) ?? inherited;
        var type = TypeOf(pattern);

        var positions = ImmutableArray.CreateBuilder<BoundPatternPosition>();
        var below = new Dictionary<AstNode, BoundPattern>(ByReference.Instance);
        if (pattern is not UnaryExpr)
        {
            foreach (var position in PatternPositions.Below(pattern, slot, null, _analysis))
            {
                var child = pattern is BinaryExpr
                    ? Register(new BoundValuePattern(position.Node, TypeOf(position.Node), position.Slot, ValueOf(position.Node)))
                    : BindPattern(position.Node, position.Slot, null);
                below[position.Node] = child;
                positions.Add(new BoundPatternPosition(child, position.Field, position.Describes));
            }
        }
        BoundPattern Child(AstNode node) => below.TryGetValue(node, out var bound) ? bound : BindPattern(node, null, null);

        BoundPattern bound = pattern switch
        {
            IdentifierExpr { Name: "_" } => new BoundWildcardPattern(pattern, type, slot),
            IdentifierExpr id when HirReader.IsValueName(id.Name) => new BoundBinderPattern(pattern, type, slot, id.Name, SymbolOf(id)),
            IdentifierExpr id => Case(pattern, type, slot, id.Name, head: null, payload: []),
            QualifiedIdentifierExpr path => Case(pattern, type, slot, path.Parts[path.Parts.Count - 1], head: null, payload: []),
            CallExpr call => Case(
                pattern, type, slot, MatchArmSubsumption.VariantName(call) ?? CaseName(call.Target),
                head: call.Target is IdentifierExpr or QualifiedIdentifierExpr ? Register(BindCore(call.Target)) : BindExpr(call.Target),
                payload: [.. call.Arguments.Select(Child)]),
            ConstructExpr construct => new BoundRecordPattern(
                pattern, type, slot, construct.Bare ? null : RecordHead(construct.Type),
                [.. construct.Assignments.Select(assignment => Register(new BoundRecordPatternField(
                    assignment, [.. assignment.Path], Child(assignment.Value))))])
            {
                Scalar = _facts.ScalarPatternOf(construct)?.Scalar,
            },
            SomeExpr some => new BoundSomePattern(pattern, type, slot, Child(some.Value)),
            NoneExpr => new BoundNonePattern(pattern, type, slot),
            LiteralExpr or UnaryExpr { Operand: LiteralExpr } => new BoundLiteralPattern(pattern, type, slot, ValueOf(pattern)),
            BinaryExpr { Operator: ">" or ">=" or "<" or "<=" } comparison => new BoundComparisonPattern(
                pattern, type, slot, BindExpr(comparison.Left), comparison.Operator, Child(comparison.Right) is BoundValuePattern operand ? operand.Value : ValueOf(comparison.Right)),
            BindingPattern binding => new BoundAsPattern(
                pattern, type, slot, Child(binding.Case),
                Register(new BoundBinderPattern(binding.Name, TypeOf(binding.Name), slot, binding.Name.Name, SymbolOf(binding.Name)))),
            TypeCasePattern typeCase => new BoundTypeCasePattern(pattern, type, slot, BindWrittenType(typeCase.Type)),
            _ => new BoundValuePattern(pattern, type, slot, ValueOf(pattern)),
        };
        return Register(bound with
        {
            Positions = positions.ToImmutable(),
            Binders = [.. HirReader.ArmBindingIdentifiers(pattern)],
            BindingPositions = [.. HirReader.ArmBindingPositions(pattern)
                .Select(position => new BoundBindingPosition(position.Name, position.Positional, position.Field))],
            UnionOwner = WrittenOwners.PatternUnionOwner(pattern, _analysis),
            OwnerSpelling = WrittenOwners.PatternOwnerSpelling(pattern, _analysis),
            PayloadBindings = handling is null ? [] : [.. HirReader.KindPayloadBindings(pattern, handling, _analysis)],
        });
    }

    /// <summary>The head of a record pattern: the type the typing gives it, or the case it names when the typing gives
    /// it the union that declares the case, as for <c>Rect { W: w, H: h }</c> over a <c>Shape</c> or
    /// <c>Unexpected { … }</c> over the built-in <c>ExternFault</c>.</summary>
    private BoundTypeRef RecordHead(TypeRef head)
    {
        var typed = _facts.TypeOf(head);
        var named = head.Name.Split('.')[^1];
        if (typed is null || string.Equals(typed.Name.Head, named, System.StringComparison.Ordinal))
            return Register(new BoundTypeRef(head, typed));
        var scope = _analysis.VariantInjectionScope();
        var caseType = _analysis.CaseTypeOf(typed, named, scope) is { Identity: BoundTypeIdentity.Case } declared
            ? declared
            : typed.Identity is BoundTypeIdentity.BuiltIn { Name: var union }
              && _analysis.VariantDomainOf(typed, scope)?.Declares(named) == true
                ? typed with { Identity = new BoundTypeIdentity.Case(VariantDomains.BuiltInModule, union, named) }
                : typed;
        return Register(new BoundTypeRef(head, caseType));
    }

    /// <summary>A value inside a pattern, bound without registering the pattern's own syntax as a value.</summary>
    private BoundExpr ValueOf(AstNode node) => Wrap(node, BindCore(node));

    private BoundPattern Case(
        AstNode pattern, BoundType? type, BoundType? slot, string name, BoundExpr? head, ImmutableArray<BoundPattern> payload)
    {
        var symbol = SymbolOf(pattern) ?? (head is null ? null : BoundModule.SymbolOf(Unwrap(head)));
        var owner = symbol is BoundVariantSymbol variant ? variant.Owner : slot;
        return payload.IsEmpty && owner is not null && _analysis.ResolvedDeclarationOf(owner)?.Declaration is EnumDecl
            ? new BoundEnumPattern(pattern, type, slot, name, symbol)
            : new BoundVariantPattern(pattern, type, slot, name, symbol, head, payload);
    }

    internal static string CaseName(AstNode head) => head switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr path => path.Parts[path.Parts.Count - 1],
        MemberAccessExpr member => member.MemberName,
        _ => "",
    };
}
