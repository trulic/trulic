using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirBinder
{
    /// <summary>Binds a pattern that meets a value of <paramref name="inherited"/>, unless the typing pass gives the
    /// pattern its own slot. <paramref name="handling"/> is set for an arm of a <c>match</c> that takes rejections.</summary>
    private BoundPattern BindPattern(
        SyntaxView pattern, BoundType? inherited, RejectionHandling? handling, bool topLevel = false)
    {
        pattern = UnwrapExpressionParens(pattern);
        var syntax = pattern.Node;
        if (_bySyntax.TryGetValue(syntax, out var known) && known is BoundPattern existing)
            return existing;
        var slot = _facts.PatternSlotOf(pattern) ?? inherited;
        var type = TypeOf(pattern);

        var positions = ImmutableArray.CreateBuilder<BoundPatternPosition>();
        var below = new Dictionary<SyntaxNode, BoundPattern>(ByReference.Instance);
        if (pattern is not (UnaryPatternSyntax or UnaryExpressionSyntax))
        {
            foreach (var position in PatternPositions.Below(pattern, slot, null, _analysis))
            {
                var child = pattern is ComparisonPatternSyntax or BinaryPatternSyntax or BinaryExpressionSyntax
                    ? Register(new BoundValuePattern(position.Node.Node, TypeOf(position.Node), position.Slot, ValueOf(position.Node)))
                    : BindPattern(position.Node, position.Slot, null);
                below[position.Node.Node] = child;
                positions.Add(new BoundPatternPosition(child, position.Field, position.Describes));
            }
        }

        var outerPositions = positions.ToImmutable();
        var bound = PatternOf(pattern, type, slot, topLevel, below, ref outerPositions);
        return Register(bound with
        {
            Positions = outerPositions,
            Binders = [.. HirReader.ArmBindingIdentifiers(pattern)],
            BindingPositions = [.. HirReader.ArmBindingPositions(pattern)
                .Select(position => new BoundBindingPosition(position.Name, position.Positional, position.Field))],
            UnionOwner = WrittenOwners.PatternUnionOwner(pattern, _analysis),
            OwnerSpelling = WrittenOwners.PatternOwnerSpelling(pattern, _analysis),
            PayloadBindings = handling is null ? [] : [.. HirReader.KindPayloadBindings(pattern, handling, _analysis)],
        });
    }

    // Its own method, so a level of a nested pattern does not hold the stack of every case (ADR-0104).
    private BoundPattern PatternOf(
        SyntaxView pattern, BoundType? type, BoundType? slot, bool topLevel, Dictionary<SyntaxNode, BoundPattern> below,
        ref ImmutableArray<BoundPatternPosition> outerPositions)
    {
        var syntax = pattern.Node;
        BoundPattern Child(SyntaxView node)
        {
            var unwrapped = UnwrapExpressionParens(node);
            return below.TryGetValue(unwrapped.Node, out var bound) ? bound : BindPattern(unwrapped, null, null);
        }

        (BoundAsPattern Bound, ImmutableArray<BoundPatternPosition> Positions) BindTopLevelBinder(
            string topName, SyntaxView id)
        {
            var wildcard = new BoundWildcardPattern(Synthesis.NoSyntax, null, slot)
            {
                Synthesized = true,
                SynthesizedAt = id.Location,
                SynthesizedEnd = id.Location,
            };
            var binder = new BoundBinderPattern(Synthesis.NoSyntax, type, slot, topName, SymbolOf(id))
            {
                Synthesized = true,
                SynthesizedAt = id.Location,
                SynthesizedEnd = id.End,
            };
            return (new BoundAsPattern(syntax, type, slot, wildcard, binder), [new BoundPatternPosition(wildcard, null, null)]);
        }

        BoundPattern bound;
        switch (pattern)
        {
            case WildcardPatternSyntax or NameExpressionSyntax { Name: "_" }:
                bound = new BoundWildcardPattern(syntax, type, slot);
                break;

            case NamePatternSyntax { Name: { } topName } id when topLevel && topName != "_" && HirReader.IsValueName(topName):
                (bound, outerPositions) = BindTopLevelBinder(topName, id);
                break;

            case NameExpressionSyntax { Name: { } topName } id when topLevel && topName != "_" && HirReader.IsValueName(topName):
                (bound, outerPositions) = BindTopLevelBinder(topName, id);
                break;

            case NamePatternSyntax { Name: { } name } id when HirReader.IsValueName(name):
                bound = new BoundBinderPattern(syntax, type, slot, name, SymbolOf(id));
                break;

            case NameExpressionSyntax { Name: { } name } id when HirReader.IsValueName(name):
                bound = new BoundBinderPattern(syntax, type, slot, name, SymbolOf(id));
                break;

            case NamePatternSyntax { Name: { } caseName }:
                bound = Case(syntax, pattern, type, slot, caseName, head: null, payload: []);
                break;

            case NameExpressionSyntax { Name: { } caseName }:
                bound = Case(syntax, pattern, type, slot, caseName, head: null, payload: []);
                break;

            case CasePatternSyntax { Parts.Count: > 0 } casePat:
                bound = Case(syntax, pattern, type, slot, casePat.Parts[casePat.Parts.Count - 1], head: null, payload: []);
                break;

            case QualifiedNameExpressionSyntax { Parts.Count: > 0 } path:
                bound = Case(syntax, pattern, type, slot, path.Parts[path.Parts.Count - 1], head: null, payload: []);
                break;

            case CasePayloadPatternSyntax payload:
                bound = Case(
                    syntax, pattern, type, slot,
                    MatchArmSubsumption.VariantName(payload) ?? CaseName(payload.Target),
                    head: payload.Target is null ? null
                        : payload.Target is CasePatternSyntax or NameExpressionSyntax or QualifiedNameExpressionSyntax
                            ? Register(BindCore(payload.Target))
                            : BindExpr(payload.Target),
                    payload: [.. payload.Arguments.Select(Child)]);
                break;

            case CallExpressionSyntax call:
                bound = Case(
                    syntax, pattern, type, slot,
                    MatchArmSubsumption.VariantName(call) ?? CaseName(call.Target),
                    head: call.Target is null ? null
                        : call.Target is NameExpressionSyntax or QualifiedNameExpressionSyntax
                            ? Register(BindCore(call.Target))
                            : BindExpr(call.Target),
                    payload: [.. call.Arguments.Select(Child)]);
                break;

            case RecordPatternSyntax record:
                bound = BindRecordPattern(
                    syntax, type, slot,
                    record.Bare || record.Type is null ? null : RecordHead(record.Type),
                    record.Fields, Child)
                with
                {
                    Scalar = _facts.ScalarPatternOf(record)?.Scalar,
                };
                break;

            case ConstructExpressionSyntax construct:
                bound = BindRecordPattern(
                    syntax, type, slot,
                    construct.Bare || construct.Type is null ? null : RecordHead(construct.Type),
                    construct.Assignments, Child)
                with
                {
                    Scalar = _facts.ScalarPatternOf(construct)?.Scalar,
                };
                break;

            case SomePatternSyntax some:
                bound = new BoundSomePattern(
                    syntax, type, slot,
                    some.Value is { } someVal
                        ? Child(someVal)
                        : new BoundWildcardPattern(Synthesis.NoSyntax, null, null)
                        {
                            Synthesized = true,
                            SynthesizedAt = some.Location,
                            SynthesizedEnd = some.End,
                        });
                break;

            case SomeExpressionSyntax someExpr:
                bound = new BoundSomePattern(
                    syntax, type, slot,
                    someExpr.Value is { } someExprVal
                        ? Child(someExprVal)
                        : new BoundWildcardPattern(Synthesis.NoSyntax, null, null)
                        {
                            Synthesized = true,
                            SynthesizedAt = someExpr.Location,
                            SynthesizedEnd = someExpr.End,
                        });
                break;

            case NonePatternSyntax or NoneExpressionSyntax:
                bound = new BoundNonePattern(syntax, type, slot);
                break;

            case LiteralPatternSyntax or LiteralExpressionSyntax
                or UnaryPatternSyntax { FoldedSignedLiteral: not null }
                or UnaryPatternSyntax { Operand: LiteralPatternSyntax }
                or UnaryExpressionSyntax { Operand: LiteralExpressionSyntax }:
                bound = new BoundLiteralPattern(syntax, type, slot, ValueOf(pattern));
                break;

            case ComparisonPatternSyntax comparison:
            {
                var subjectPlaceholder = new BoundUnresolvedReference(Synthesis.NoSyntax, null, "_")
                {
                    Synthesized = true,
                    SynthesizedAt = comparison.Location,
                };
                var operand = comparison.Right is null
                    ? MissingExpr(comparison.Location)
                    : Child(comparison.Right) is BoundValuePattern valuePattern
                        ? valuePattern.Value
                        : ValueOf(comparison.Right);
                bound = new BoundComparisonPattern(syntax, type, slot, subjectPlaceholder, comparison.Operator ?? "", operand);
                break;
            }

            case BinaryPatternSyntax { Operator: ">" or ">=" or "<" or "<=" } comparison:
                bound = new BoundComparisonPattern(
                    syntax, type, slot,
                    comparison.Left is null ? MissingExpr(comparison.Location) : BindExpr(comparison.Left),
                    comparison.Operator!,
                    comparison.Right is null ? MissingExpr(comparison.Location)
                        : Child(comparison.Right) is BoundValuePattern bpValue ? bpValue.Value : ValueOf(comparison.Right));
                break;

            case BinaryExpressionSyntax { Operator: ">" or ">=" or "<" or "<=" } comparison:
                bound = new BoundComparisonPattern(
                    syntax, type, slot,
                    comparison.Left is null ? MissingExpr(comparison.Location) : BindExpr(comparison.Left),
                    comparison.Operator!,
                    comparison.Right is null ? MissingExpr(comparison.Location)
                        : Child(comparison.Right) is BoundValuePattern beValue ? beValue.Value : ValueOf(comparison.Right));
                break;

            case BoundCasePatternSyntax binding:
            {
                var patternType = slot ?? type;
                var binderSymbol = SymbolOf(binding);
                var binder = new BoundBinderPattern(
                    Synthesis.NoSyntax, TypeOf(binding), slot, binding.Name ?? "", binderSymbol)
                {
                    Synthesized = true,
                    SynthesizedAt = binding.NameLocation ?? binding.Location,
                    SynthesizedEnd = binding.NameSpan?.End,
                };
                if (binding.Arguments is { } boundArgs)
                {
                    var headExpr = binding.Case is null ? null
                        : binding.Case is CasePatternSyntax or NameExpressionSyntax or QualifiedNameExpressionSyntax
                            ? Register(BindCore(binding.Case))
                            : BindExpr(binding.Case);
                    var inner = Case(
                        Synthesis.NoSyntax, binding.Case ?? binding, patternType, slot,
                        MatchArmSubsumption.VariantName(binding) ?? CaseName(binding.Case),
                        headExpr,
                        [.. boundArgs.Select(Child)])
                    with
                    {
                        Synthesized = true,
                        SynthesizedAt = binding.Location,
                        SynthesizedEnd = binding.End,
                        Positions = outerPositions,
                        UnionOwner = WrittenOwners.PatternUnionOwner(binding, _analysis),
                        OwnerSpelling = WrittenOwners.PatternOwnerSpelling(binding, _analysis),
                    };
                    bound = new BoundAsPattern(syntax, patternType, slot, inner, binder);
                    outerPositions = [new BoundPatternPosition(inner, null, null)];
                }
                else if (binding.Fields is { } boundFields)
                {
                    var inner = BindRecordPattern(
                        Synthesis.NoSyntax, patternType, slot,
                        RecordHeadFromCase(binding.Case, slot),
                        boundFields, Child)
                    with
                    {
                        Synthesized = true,
                        SynthesizedAt = binding.Location,
                        SynthesizedEnd = binding.End,
                        Scalar = _facts.ScalarPatternOf(binding)?.Scalar,
                        Positions = outerPositions,
                        UnionOwner = WrittenOwners.PatternUnionOwner(binding, _analysis),
                        OwnerSpelling = WrittenOwners.PatternOwnerSpelling(binding, _analysis),
                    };
                    bound = new BoundAsPattern(syntax, patternType, slot, inner, binder);
                    outerPositions = [new BoundPatternPosition(inner, null, null)];
                }
                else
                {
                    var inner = binding.Case is null
                        ? new BoundWildcardPattern(Synthesis.NoSyntax, null, slot)
                        {
                            Synthesized = true,
                            SynthesizedAt = binding.Location,
                        }
                        : Child(binding.Case);
                    bound = new BoundAsPattern(syntax, patternType, slot, inner, binder);
                }
                break;
            }

            case TypeCasePatternSyntax typeCase:
                bound = new BoundTypeCasePattern(
                    syntax, type, slot,
                    typeCase.Type is { } writtenType ? BindWrittenType(writtenType) : MissingTypeRef(typeCase.Location));
                break;

            default:
                bound = new BoundValuePattern(syntax, type, slot, ValueOf(pattern));
                break;
        }
        return bound;
    }

    private BoundRecordPattern BindRecordPattern(
        SyntaxNode syntax,
        BoundType? type,
        BoundType? slot,
        BoundTypeRef? head,
        IReadOnlyList<FieldAssignmentSyntax> fields,
        Func<SyntaxView, BoundPattern> child)
    {
        var hasDotted = false;
        for (var i = 0; i < fields.Count; i++)
        {
            if (fields[i].Path.Count > 1)
            {
                hasDotted = true;
                break;
            }
        }
        if (!hasDotted)
        {
            return new BoundRecordPattern(
                syntax, type, slot, head,
                [.. fields.Select(assignment => Register(new BoundRecordPatternField(
                    assignment.Node, [.. assignment.Path],
                    assignment.Value is null
                        ? new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = assignment.Location }
                        : child(assignment.Value))))]);
        }

        var items = fields.Select(f => (
            Field: f,
            Path: f.Path,
            PartSpans: f.PartSpans,
            Location: f.Location,
            End: (SourceLocation?)f.End,
            Value: f.Value)).ToList();

        return new BoundRecordPattern(syntax, type, slot, head, BuildRecordPatternFields(items, slot, child));
    }

    private ImmutableArray<BoundRecordPatternField> BuildRecordPatternFields(
        List<(FieldAssignmentSyntax Field, IReadOnlyList<string> Path, IReadOnlyList<NameSpan> PartSpans, SourceLocation Location, SourceLocation? End, SyntaxView? Value)> items,
        BoundType? currentSlot,
        Func<SyntaxView, BoundPattern> child)
    {
        var result = ImmutableArray.CreateBuilder<BoundRecordPatternField>();
        var seenHeads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item.Path.Count < 2)
            {
                var valuePattern = item.Value is null
                    ? new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = item.Location }
                    : child(item.Value);
                var boundField = item.Path.Count == item.Field.Path.Count
                    ? Register(new BoundRecordPatternField(item.Field.Node, [.. item.Path], valuePattern))
                    : new BoundRecordPatternField(Synthesis.NoSyntax, [.. item.Path], valuePattern)
                    {
                        Synthesized = true,
                        SynthesizedAt = item.Location,
                        SynthesizedEnd = item.End,
                    };
                result.Add(boundField);
                continue;
            }
            var head = item.Path[0];
            if (!seenHeads.Add(head))
                continue;
            var tails = new List<(FieldAssignmentSyntax Field, IReadOnlyList<string> Path, IReadOnlyList<NameSpan> PartSpans, SourceLocation Location, SourceLocation? End, SyntaxView? Value)>();
            foreach (var other in items)
            {
                if (other.Path.Count > 1 && string.Equals(other.Path[0], head, StringComparison.Ordinal))
                {
                    var tailLoc = other.PartSpans.Count > 1 ? other.PartSpans[1].Start : other.Location;
                    tails.Add((
                        other.Field,
                        other.Path.Skip(1).ToArray(),
                        other.PartSpans.Count > 1 ? other.PartSpans.Skip(1).ToArray() : Array.Empty<NameSpan>(),
                        tailLoc,
                        other.End,
                        other.Value));
                }
            }
            var end = tails.Count == 1 ? tails[0].End : null;
            var brace = item.PartSpans.Count > 0 ? item.PartSpans[0].End : item.Location;
            var nestedSlot = currentSlot is null ? null : _analysis.MemberTypeOf(currentSlot, head);
            var nestedFields = BuildRecordPatternFields(tails, nestedSlot, child);
            var nestedRecord = new BoundRecordPattern(item.Field.Node, nestedSlot, nestedSlot, Head: null, nestedFields)
            {
                Synthesized = true,
                SynthesizedAt = brace,
                SynthesizedEnd = end,
            };
            result.Add(new BoundRecordPatternField(Synthesis.NoSyntax, [head], nestedRecord)
            {
                Synthesized = true,
                SynthesizedAt = item.Location,
                SynthesizedEnd = end,
            });
        }
        return result.ToImmutable();
    }

    /// <summary>The head of a record pattern: the type the typing gives it, or the case it names when the typing gives
    /// it the union that declares the case, as for <c>Rect { W: w, H: h }</c> over a <c>Shape</c> or
    /// <c>Unexpected { … }</c> over the built-in <c>ExternFault</c>.</summary>
    private BoundTypeRef RecordHead(TypeReferenceSyntax head)
    {
        var typed = _facts.TypeOf(head);
        var caseType = ResolveRecordHeadType(typed, head.Name ?? "");
        return Register(new BoundTypeRef(head.Node, caseType));
    }

    private BoundTypeRef? RecordHeadFromCase(SyntaxView? caseView, BoundType? slot)
    {
        if (caseView is null or WildcardPatternSyntax) return null;
        if (caseView is TypeCasePatternSyntax { Type: { } written })
            return RecordHead(written);
        var spelled = caseView switch
        {
            CasePatternSyntax { Name: { } name } => name,
            NameExpressionSyntax { Name: { } name } => name,
            QualifiedNameExpressionSyntax { Parts.Count: > 0 } q => string.Join(".", q.Parts),
            _ => "",
        };
        var typed = _facts.TypeOf(caseView) ?? slot;
        var caseType = ResolveRecordHeadType(typed, spelled);
        return new BoundTypeRef(Synthesis.NoSyntax, caseType ?? (spelled.Length > 0 ? _analysis.BindTypeNamed(spelled, caseView.Location) : null))
        {
            Synthesized = true,
            SynthesizedAt = caseView.Location,
            SynthesizedEnd = caseView.End,
        };
    }

    private BoundType? ResolveRecordHeadType(BoundType? typed, string fullName)
    {
        var parts = fullName.Split('.');
        var named = parts.Length > 0 ? parts[parts.Length - 1] : fullName;
        if (typed is null || string.Equals(typed.Name.Head, named, StringComparison.Ordinal))
            return typed;
        var scope = _analysis.VariantInjectionScope();
        return _analysis.CaseTypeOf(typed, named, scope) is { Identity: BoundTypeIdentity.Case } declared
            ? declared
            : typed.Identity is BoundTypeIdentity.BuiltIn { Name: var union }
              && _analysis.VariantDomainOf(typed, scope)?.Declares(named) == true
                ? typed with { Identity = new BoundTypeIdentity.Case(VariantDomains.BuiltInModule, union, named) }
                : typed;
    }

    /// <summary>A value inside a pattern, bound without registering the pattern's own syntax as a value.</summary>
    private BoundExpr ValueOf(SyntaxView node) => Wrap(node, BindCore(node));

    private BoundPattern Case(
        SyntaxNode syntax, SyntaxView symbolSource, BoundType? type, BoundType? slot, string name,
        BoundExpr? head, ImmutableArray<BoundPattern> payload)
    {
        var symbol = (symbolSource is BoundCasePatternSyntax ? null : SymbolOf(symbolSource))
            ?? (head is null ? null : BoundModule.SymbolOf(Unwrap(head)));
        var owner = symbol is BoundVariantSymbol variant ? variant.Owner : slot;
        return payload.IsEmpty && owner is not null && _analysis.ResolvedDeclarationOf(owner)?.Declaration is EnumDeclarationSyntax
            ? new BoundEnumPattern(syntax, type, slot, name, symbol)
            : new BoundVariantPattern(syntax, type, slot, name, symbol, head, payload);
    }

    internal static string CaseName(SyntaxView? head) => head is null
        ? ""
        : UnwrapExpressionParens(head) switch
        {
            CasePatternSyntax { Parts.Count: > 0 } c => c.Parts[c.Parts.Count - 1],
            NamePatternSyntax { Name: { } name } => name,
            NameExpressionSyntax { Name: { } name } => name,
            QualifiedNameExpressionSyntax { Parts.Count: > 0 } path => path.Parts[path.Parts.Count - 1],
            MemberAccessExpressionSyntax { MemberName: { } member } => member,
            MemberAccessPatternSyntax { MemberName: { } member } => member,
            TypeCasePatternSyntax { Type: { } type } => type.UnqualifiedName(),
            _ => "",
        };
}
