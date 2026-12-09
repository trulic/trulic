using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.CoreIr;

internal sealed partial class CoreLowerer
{
    private CoreDecision LowerMatch(BoundMatch match)
    {
        var origin = CoreOrigin.Of(match);
        var outer = _scope.HandlingSubject;
        _scope.HandlingSubject = match.Handling is null ? null : HirBinder.Unwrap(match.Subject).Syntax;
        CoreExpr subject;
        try
        {
            subject = LowerExpr(match.Subject);
        }
        finally
        {
            _scope.HandlingSubject = outer;
        }
        var handling = match.Handling is { } written ? HandlingOf(written) : null;
        var scrutinee = Declare("match", subject.Type, CoreLocalKind.Scrutinee, key: null);
        var value = new CoreLocalRef(origin, scrutinee.Type, scrutinee);
        var branches = match.Arms.Select((arm, index) =>
        {
            using var frame = _scope.Push();
            var (test, bindings) = match.Handling is { } form && handling is not null
                ? HandledArm(arm.Pattern, value, form, handling)
                : Test(arm.Pattern, value);
            var guard = arm.Guard is null ? null : LowerExpr(arm.Guard);
            return new CoreBranch(CoreOrigin.Of(arm), index, test, bindings, guard, LowerExpr(arm.Body));
        }).ToImmutableArray();
        return new CoreDecision(
            origin, match.Type, CoreDecisionKind.Match, [new CoreScrutinee(CoreOrigin.Of(match.Subject), scrutinee, subject)],
            branches, handling);
    }

    private CoreHandling HandlingOf(RejectionHandling handling) => new(
        _analysis.BindType(handling.Success),
        _analysis.BindTypeIn(handling.Errors, handling.ErrorsModule) ?? _analysis.BindType(handling.Errors),
        [.. handling.Kinds], handling.SuccessAliasHops, handling.SubjectEmits);

    /// <summary>An arm of a <c>match</c> over a rejecting call: a wildcard takes every result, a value arm tests the
    /// success value, and a kind arm tests the rejection.</summary>
    private (CoreTest Test, ImmutableArray<CoreBinding> Bindings) HandledArm(
        BoundPattern pattern, CoreExpr result, RejectionHandling form, CoreHandling handling)
    {
        var origin = CoreOrigin.Of(pattern);
        if (pattern.Case is BoundWildcardPattern && pattern is not BoundAsPattern)
            return (new CoreTrue(origin), []);
        var valueArm = RejectionSites.ValueBinding(form, pattern.Syntax) is not null
            || RejectionSites.IsValueArm(form, pattern.Syntax, _analysis);
        CoreExpr inner = valueArm
            ? new CoreResultValue(origin, handling.Success, result, handling.SuccessAliasHops)
            : new CoreResultError(origin, handling.Errors, result);
        var (test, bindings) = Test(pattern, inner);
        return (All(origin, [new CoreResultTest(origin, result, IsError: !valueArm), test]), bindings);
    }

    private CoreDecision LowerTable(BoundTable table)
    {
        var origin = CoreOrigin.Of(table);
        var scrutinees = table.Inputs.Select((input, column) =>
        {
            var value = LowerExpr(input);
            return new CoreScrutinee(CoreOrigin.Of(input), Declare($"column{column}", value.Type, CoreLocalKind.Scrutinee, key: null), value);
        }).ToImmutableArray();
        var branches = table.Rows.Select((row, index) =>
        {
            using var frame = _scope.Push();
            var tests = ImmutableArray.CreateBuilder<CoreTest>();
            var bindings = ImmutableArray.CreateBuilder<CoreBinding>();
            for (var column = 0; column < row.Patterns.Length && column < scrutinees.Length; column++)
            {
                var local = scrutinees[column].Local;
                Collect(row.Patterns[column], new CoreLocalRef(CoreOrigin.Of(row.Patterns[column]), local.Type, local), tests, bindings);
            }
            return new CoreBranch(CoreOrigin.Of(row), index, All(CoreOrigin.Of(row), tests.ToImmutable()), bindings.ToImmutable(), null, LowerExpr(row.Result));
        }).ToImmutableArray();
        return new CoreDecision(origin, table.Type, CoreDecisionKind.Table, scrutinees, branches, null);
    }

    private (CoreTest Test, ImmutableArray<CoreBinding> Bindings) Test(BoundPattern pattern, CoreExpr value)
    {
        var tests = ImmutableArray.CreateBuilder<CoreTest>();
        var bindings = ImmutableArray.CreateBuilder<CoreBinding>();
        Collect(pattern, value, tests, bindings);
        return (All(CoreOrigin.Of(pattern), tests.ToImmutable()), bindings.ToImmutable());
    }

    private static CoreTest All(CoreOrigin origin, ImmutableArray<CoreTest> tests)
    {
        var flat = tests.SelectMany(test => test switch
        {
            CoreTrue => [],
            CoreAll all => all.Tests,
            _ => [test],
        }).ToImmutableArray();
        return flat.Length switch
        {
            0 => new CoreTrue(origin),
            1 => flat[0],
            _ => new CoreAll(origin, flat),
        };
    }

    /// <summary>Adds the tests <paramref name="pattern"/> makes of <paramref name="value"/> and the locals it binds, outer
    /// tests first, so each access a later test or binding reads is safe once the earlier tests hold.</summary>
    private void Collect(
        BoundPattern pattern, CoreExpr value, ImmutableArray<CoreTest>.Builder tests, ImmutableArray<CoreBinding>.Builder bindings)
    {
        var origin = CoreOrigin.Of(pattern);
        switch (pattern)
        {
            case BoundWildcardPattern:
                return;
            case BoundBinderPattern binder:
                bindings.Add(new CoreBinding(origin, DeclareBinder(binder, value.Type), value));
                return;
            case BoundAsPattern @as:
                Collect(@as.Inner, value, tests, bindings);
                bindings.Add(new CoreBinding(origin, DeclareBinder(@as.Binder, @as.Inner.Slot ?? @as.Slot ?? value.Type), value));
                return;
            case BoundLiteralPattern literal:
                tests.Add(new CoreEqualsTest(origin, value, LowerExpr(literal.Value)));
                return;
            case BoundValuePattern constant:
                tests.Add(ConstantTest(origin, value, LowerExpr(constant.Value)));
                return;
            case BoundEnumPattern member:
                tests.Add(new CoreEnumTest(origin, value, OwnerOf(member.Symbol) ?? member.Slot ?? value.Type, member.Member));
                return;
            case BoundVariantPattern variant:
            {
                var owner = OwnerOf(variant.Symbol) ?? variant.Slot ?? value.Type;
                tests.Add(new CoreCaseTest(origin, value, owner, variant.Variant));
                var fields = VariantFields(owner, variant.Variant);
                for (var i = 0; i < variant.Payload.Length; i++)
                {
                    var below = variant.Payload[i];
                    var field = variant.Positions.FirstOrDefault(position => ReferenceEquals(position.Pattern, below))?.Field?.Name
                        ?? (fields is not null && i < fields.Count ? fields[i].Name : null);
                    var payloadType = below.Slot ?? (field is null || owner is null ? null : CaseFieldType(owner, variant.Variant, field));
                    Collect(below, new CorePayload(CoreOrigin.Of(below), payloadType, value, owner, variant.Variant, i, field), tests, bindings);
                }
                return;
            }
            case BoundRecordPattern record:
                CollectRecord(record, value, tests, bindings);
                return;
            case BoundSomePattern some:
                tests.Add(new CoreOptionTest(origin, value, IsSome: true));
                Collect(some.Value, new CoreOptionValue(CoreOrigin.Of(some.Value), some.Value.Slot ?? OptionPayload(value.Type), value), tests, bindings);
                return;
            case BoundNonePattern:
                tests.Add(new CoreOptionTest(origin, value, IsSome: false));
                return;
            case BoundComparisonPattern comparison:
            {
                var operand = LowerExpr(comparison.Operand);
                tests.Add(OperatorOf(comparison.Operator) is { } op
                    ? new CoreCompareTest(origin, value, op, operand, ModeOf(value.Type, operand.Type))
                    : new CoreEqualsTest(origin, value, new CoreUnresolved(origin, null, $"comparison `{comparison.Operator}`", [operand])));
                return;
            }
            case BoundTypeCasePattern typeCase:
                tests.Add(new CoreTypeCaseTest(origin, value, typeCase.CaseType.Type));
                return;
        }
    }

    /// <summary>A constant pattern that names a case or an enum member tests the case, not equality.</summary>
    private static CoreTest ConstantTest(CoreOrigin origin, CoreExpr value, CoreExpr expected) => expected switch
    {
        CoreCaseConstruct { Payload.IsEmpty: true } @case => new CoreCaseTest(origin, value, @case.Owner, @case.Case),
        CoreSymbolRef { Kind: CoreSymbolKind.EnumMember, Symbol: BoundVariantSymbol member } =>
            new CoreEnumTest(origin, value, member.Owner, member.Name),
        _ => new CoreEqualsTest(origin, value, expected),
    };

    private void CollectRecord(
        BoundRecordPattern record, CoreExpr value, ImmutableArray<CoreTest>.Builder tests, ImmutableArray<CoreBinding>.Builder bindings)
    {
        var origin = CoreOrigin.Of(record);
        var head = record.Head?.Type;
        BoundType? caseOwner = null;
        string? caseName = null;
        var subject = value;
        if (head?.Identity is BoundTypeIdentity.Case @case)
        {
            caseOwner = _analysis.BindTypeIn(TypeRef.Simple(@case.UnionName), @case.ModuleName) ?? record.Slot;
            caseName = @case.CaseName;
            tests.Add(new CoreCaseTest(origin, value, caseOwner, caseName));
        }
        else if (head is not null && record.Slot is { } slot && !ModuleAnalysis.SameType(head, slot)
                 && _analysis.ResolvedDeclarationOf(slot)?.Declaration is UnionDecl or TraitDecl)
        {
            tests.Add(new CoreTypeCaseTest(origin, value, head));
            subject = new CoreNarrowed(origin, head, value);
        }
        var fields = caseOwner is null || caseName is null ? null : VariantFields(caseOwner, caseName);
        foreach (var field in record.Fields)
        {
            var current = subject;
            for (var i = 0; i < field.Path.Length; i++)
            {
                var name = field.Path[i];
                var last = i == field.Path.Length - 1;
                if (i == 0 && caseOwner is not null && caseName is not null)
                {
                    var index = fields?.Select((declared, at) => (declared, at)).FirstOrDefault(pair => pair.declared.Name == name).at ?? -1;
                    var payloadType = last ? field.Pattern.Slot : null;
                    current = new CorePayload(CoreOrigin.Of(field), payloadType ?? CaseFieldType(caseOwner, caseName, name), current, caseOwner, caseName, index, name);
                    continue;
                }
                var memberType = last && field.Pattern.Slot is { } slotType
                    ? slotType
                    : current.Type is { } owner ? _module.MemberTypeOf(owner, name) : null;
                current = new CoreMember(CoreOrigin.Of(field), memberType, current, name);
            }
            Collect(field.Pattern, current, tests, bindings);
        }
    }

    private CoreLocal DeclareBinder(BoundBinderPattern binder, BoundType? type)
    {
        var local = Declare(binder.Name, binder.Slot ?? binder.Type ?? type, CoreLocalKind.PatternBinder, binder.Syntax);
        if (binder.Symbol is BoundPatternBinderSymbol { Binder: var declared })
            _scope.Alias(declared, local);
        return local;
    }

    private static BoundType? OwnerOf(BoundSymbol? symbol) => symbol is BoundVariantSymbol variant ? variant.Owner : null;

    private static BoundType? OptionPayload(BoundType? option) =>
        option is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } ? payload : null;

    private BoundType? CaseFieldType(BoundType owner, string @case, string field) =>
        VariantFields(owner, @case)?.FirstOrDefault(declared => declared.Name == field) is { } declared
            ? _analysis.BindTypeIn(declared.Type, (owner.Identity as BoundTypeIdentity.Declared)?.ModuleName)
            : null;

    private CoreRecordUpdate LowerWith(BoundWith with)
    {
        var receiver = LowerExpr(with.Base);
        var updates = with.Updates.Select(update => HirBinder.Unwrap(update) switch
        {
            BoundFieldInit field => new Update(field, [.. field.Path.Select(name => (name, (BoundExpr?)null))], field.Value),
            BoundIndexedFieldUpdate indexed => new Update(indexed, [.. indexed.Segments.Select(segment => (segment.Field, segment.Index))], indexed.Value),
            var other => new Update(other, [], other),
        }).ToList();
        return BuildUpdate(CoreOrigin.Of(with), with.Type ?? receiver.Type, receiver, updates, recheck: true);
    }

    /// <summary>One written update: the path of fields, each with an optional index, and the value at its end.</summary>
    private sealed record Update(BoundNode Written, ImmutableArray<(string Field, BoundExpr? Index)> Path, BoundExpr Value);

    /// <summary>Builds <paramref name="receiver"/> with <paramref name="updates"/> as an explicit copy: each top-level
    /// field takes its new value, a nested path becomes an update of that field's value, and an indexed segment becomes
    /// a list update.</summary>
    private CoreRecordUpdate BuildUpdate(CoreOrigin origin, BoundType? type, CoreExpr receiver, IReadOnlyList<Update> updates, bool recheck)
    {
        var fields = ImmutableArray.CreateBuilder<CoreFieldValue>();
        foreach (var group in updates.Where(update => update.Path.Length > 0).GroupBy(update => update.Path[0].Field))
        {
            var name = group.Key;
            var fieldType = type is null ? null : _module.MemberTypeOf(type, name);
            var items = group.ToList();
            var at = CoreOrigin.Of(items[0].Written);
            if (items.Count == 1 && items[0].Path.Length == 1 && items[0].Path[0].Index is null)
            {
                var value = LowerExpr(items[0].Value);
                fields.Add(new CoreFieldValue(at, name, fieldType ?? value.Type, value));
                continue;
            }
            CoreExpr current = new CoreMember(at, fieldType, receiver, name);
            var nested = new List<Update>();
            foreach (var item in items)
            {
                if (item.Path[0].Index is not { } index)
                {
                    if (item.Path.Length == 1)
                    {
                        current = LowerExpr(item.Value);
                        nested.Clear();
                    }
                    else
                    {
                        nested.Add(item with { Path = item.Path.RemoveAt(0) });
                    }
                    continue;
                }
                if (nested.Count > 0)
                {
                    current = BuildUpdate(at, fieldType, current, nested, recheck);
                    nested.Clear();
                }
                var element = ElementOf(fieldType);
                var position = LowerExpr(index);
                var replacement = item.Path.Length == 1
                    ? LowerExpr(item.Value)
                    : BuildUpdate(CoreOrigin.Of(item.Written), element, new CoreIndex(at, element, current, position),
                        [item with { Path = item.Path.RemoveAt(0) }], recheck);
                current = new CoreListUpdate(CoreOrigin.Of(item.Written), fieldType, current, position, replacement);
            }
            if (nested.Count > 0)
                current = BuildUpdate(at, fieldType, current, nested, recheck);
            fields.Add(new CoreFieldValue(at, name, fieldType ?? current.Type, current));
        }
        var updated = fields.Select(field => field.Field).ToImmutableHashSet();
        var copied = (type is null ? null : _analysis.ResolvedDeclarationOf(type)?.Declaration) switch
        {
            ShapeDecl shape => shape.Fields.Select(field => field.Name),
            EntityDecl entity => entity.Fields.Select(field => field.Name),
            _ => [],
        };
        return new CoreRecordUpdate(
            origin, type, receiver, fields.ToImmutable(), [.. copied.Where(name => !updated.Contains(name))],
            recheck ? RecheckOf(type) : CoreRecheck.None);
    }

    private static BoundType? ElementOf(BoundType? list) =>
        list is { TypeArguments: [var element] } ? element : null;
}
