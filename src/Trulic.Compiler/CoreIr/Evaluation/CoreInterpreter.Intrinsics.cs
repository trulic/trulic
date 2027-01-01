using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>The built-in operations the evaluator runs: members of built-in types and operations of collections,
/// through the same runtime helpers the emitted C# calls. It refuses the text projection of a value it holds in its own
/// form (see <see cref="TextOf"/>).</summary>
internal sealed partial class CoreInterpreter
{
    private object? IntrinsicValue(CoreIntrinsicCall call, Frame frame)
    {
        if (call.Form == CoreCallForm.Direct)
            return IntrinsicConstructorValue(call, frame);
        var analysis = frame.Analysis;
        var receiverNode = call.Arguments[0];
        var arguments = call.Arguments.RemoveAt(0);
        var owner = BuiltInNameOf(call.Owner, analysis) ?? BuiltInNameOf(receiverNode.Type, analysis);
        if (owner == "Bytes" && call.Name != "Text")
            return BytesMemberValue(call, receiverNode, arguments, frame);
        if (TemporalMembers.Of(owner, call.Name) is not null)
            return TemporalMemberValue(call, receiverNode, arguments, frame);
        switch (call.Name)
        {
            case "Length" when arguments.Length == 0:
                return Eval(receiverNode, frame) switch
                {
                    string text => TrulicString.Length(text),
                    TrulicSet<object> set => (long)set.Length,
                    TrulicList<object?> list => (long)list.Length,
                    TrulicMap<object, object?> map => TrulicString.Length(map),
                    var other => throw Refuse(call, $"the Length of {Kind(other)}"),
                };
            case "Text" when arguments.Length == 0:
                return TextOf(receiverNode, call, frame);
            case "Key" or "Value" when owner is MapEntry.TypeName or "Option" && arguments.Length == 0:
            {
                var receiver = Eval(receiverNode, frame);
                return (receiver, call.Name) switch
                {
                    (KeyValuePair<object, object?> entry, "Key") => entry.Key,
                    (KeyValuePair<object, object?> entry, "Value") => entry.Value,
                    (Option<object?> option, "Value") => option.Value,
                    _ => throw Refuse(call, $"the {call.Name} of {Kind(receiver)}"),
                };
            }
            case "Value" when arguments.Length == 0:
            {
                var below = receiverNode is CoreConversion { Conversion: BoundConversionKind.ToBase or BoundConversionKind.Contents } conversion
                    ? conversion.Operand
                    : receiverNode;
                return ReadMember(Eval(below, frame), "Value", call);
            }
        }
        var value = Eval(receiverNode, frame);
        switch (call.Name)
        {
            case "toDecimalExact":
                return ToRational(value, call).ToDecimalExact();
            case "toIntegerExact":
                return ToRational(value, call).ToIntegerExact();
            case "mod":
                return TrulicMath.ModInteger(AsLong(value, call), AsLong(Eval(arguments[0], frame), call));
            case "rem":
                return TrulicMath.RemInteger(AsLong(value, call), AsLong(Eval(arguments[0], frame), call));
            case "IsAsciiDigit": return TrulicString.IsAsciiDigit(Text(value, call));
            case "IsAsciiLetter": return TrulicString.IsAsciiLetter(Text(value, call));
            case "IsAsciiLetterOrDigit": return TrulicString.IsAsciiLetterOrDigit(Text(value, call));
            case "IsAsciiHexDigit": return TrulicString.IsAsciiHexDigit(Text(value, call));
            case "indexOf" when owner == "String":
                return TrulicString.IndexOf(Text(value, call), Text(Eval(arguments[0], frame), call)).Map<object?>(i => i);
            case "startsWith":
                return TrulicString.StartsWith(Text(value, call), Text(Eval(arguments[0], frame), call));
            case "endsWith":
                return TrulicString.EndsWith(Text(value, call), Text(Eval(arguments[0], frame), call));
            case "slice":
            {
                var start = AsLong(Eval(arguments[0], frame), call);
                var count = AsLong(Eval(arguments[1], frame), call);
                return TrulicString.Slice(Text(value, call), start, count);
            }
            case "Trim":
                return TrulicString.Trim(Text(value, call));
            case "replace":
            {
                var old = Text(Eval(arguments[0], frame), call);
                var replacement = Text(Eval(arguments[1], frame), call);
                var text = Text(value, call);
                _budget.Expand(text.Length * (1L + replacement.Length));
                return TrulicString.Replace(text, old, replacement);
            }
            case "equalsIgnoringCase":
                return TrulicString.EqualsIgnoringCase(Text(value, call), Text(Eval(arguments[0], frame), call));
            case "join":
            {
                var parts = Sequence(value, call);
                var separator = Text(Eval(arguments[0], frame), call);
                return TrulicString.Join(parts.Select(item =>
                {
                    var text = Text(item, call);
                    _budget.Expand((long)text.Length + separator.Length);
                    return text;
                }), separator);
            }
            case "FirstOrNone":
            {
                var items = Sequence(value, call).ToList();
                return items.Count > 0 ? Option.Some(items[0]) : default;
            }
            case "LastOrNone":
            {
                var items = Sequence(value, call).ToList();
                return items.Count > 0 ? Option.Some(items[items.Count - 1]) : default;
            }
            case "Flatten":
                return TrulicList.From(AsList(value, call).SelectMany(inner =>
                {
                    var list = AsList(inner, call);
                    _budget.Expand(list.Length);
                    return list;
                }).ToList());
            case "toLower" or "toUpper" when arguments.Length == 1:
            {
                var text = Text(value, call);
                if (Eval(arguments[0], frame) is not Locale locale)
                    throw Refuse(call, $"the {call.Name} of a locale the evaluator does not hold");
                return call.Name == "toLower" ? TrulicCase.ToLower(text, locale) : TrulicCase.ToUpper(text, locale);
            }
            case "split":
            {
                if (arguments.Length != 1)
                    throw Refuse(call, "a split of other than one separator");
                var separator = Text(Eval(arguments[0], frame), call);
                return TrulicList.From<object?>(Text(value, call).Split(new[] { separator }, StringSplitOptions.None));
            }
            case "contains" when owner == "String":
                return Text(value, call).Contains(Text(Eval(arguments[0], frame), call));
        }
        return CollectionOperation(call, value, arguments, frame);
    }

    /// <summary>The <c>.Text</c> projection of <paramref name="receiver"/>, as the emitted <c>TrulicText.Of</c> and
    /// <c>TrulicText.OfEnum</c> give it (language reference §3.12). An enum member gives its alias, else its name. A
    /// scalar the evaluator holds as the same runtime value the emitted C# holds goes through <c>TrulicText.Of</c>
    /// itself; a number does so only when its runtime type is the one its static type names, because the evaluator
    /// may hold a <c>Decimal</c> as a <see cref="Rational"/>, and the two render differently. An alias over a
    /// built-in scalar reaches this below its alias layers, because its read lowers through them. Any other value is
    /// refused: the evaluator holds a record, a case, an option, a container and an alias over a declared type in its
    /// own form, and their text could differ from the text the emitted C# gives.</summary>
    private string TextOf(CoreExpr receiver, CoreNode at, Frame frame)
    {
        var value = Eval(receiver, frame);
        var analysis = frame.Analysis;
        bool Holds(string builtIn) =>
            BuiltInNameOf(receiver.Type, analysis) == builtIn && AliasHopsOf(receiver.Type, analysis) == 0;
        return value switch
        {
            EvaluatedEnum member => member.Text,
            string or bool or Guid or TrulicBytes or CalendarDuration or Zone or Trulic.Runtime.DayOfWeek or Locale => TrulicText.Of(value),
            _ when IsTimeValue(value) => TrulicText.Of(value!),
            long when Holds("Integer") => TrulicText.Of(value),
            decimal when Holds("Decimal") => TrulicText.Of(value),
            Rational when Holds("Rational") => TrulicText.Of(value),
            _ => throw Refuse(at, $"the Text projection of {Kind(value)}"),
        };
    }

    private static string Text(object? value, CoreNode at) => value switch
    {
        string text => text,
        IStringAlias alias => alias.Text,
        _ => throw Refuse(at, $"{Kind(value)} where text goes"),
    };

    /// <summary>The elements a callback of a collection operation takes, as <c>TrulicSequence.Elements</c> gives
    /// them.</summary>
    private static IEnumerable<object?> Sequence(object? value, CoreNode at) => value switch
    {
        TrulicList<object?> list => list,
        TrulicMap<object, object?> map => map.Select(entry => (object?)entry),
        string text => TrulicSequence.Elements(text),
        _ => throw Refuse(at, $"{Kind(value)} where a collection goes"),
    };

    private object? CollectionOperation(CoreIntrinsicCall call, object? receiver, ImmutableArray<CoreExpr> arguments, Frame frame)
    {
        object? Argument(int i) => Eval(arguments[i], frame);
        EvaluatedFunction Callback(int i) => Argument(i) as EvaluatedFunction ?? throw Refuse(call, $"the callback of {call.Name} is no function");
        if (receiver is TrulicSet<object> set)
        {
            TrulicSet<object> Other() => AsSet(Argument(0), call);
            return call.Name switch
            {
                "contains" => set.Contains(Inspected(Argument(0))!),
                "add" => set.Add(Inspected(Argument(0))!),
                "remove" => set.Remove(Inspected(Argument(0))!),
                "union" => set.Union(Other()),
                "intersect" => set.Intersect(Other()),
                "except" => set.Except(Other()),
                "isSubsetOf" => set.IsSubsetOf(Other()),
                "Values" => set.Values,
                _ => throw Refuse(call, $"set operation `{call.Name}`"),
            };
        }
        switch (call.Name)
        {
            case "add" when IsTimeValue(receiver):
                return Shifted(receiver, ScalarValue(arguments[0], frame)) ?? throw Refuse(call, $"an add to {Kind(receiver)}");
            case "add":
                return AsList(receiver, call).Add(Argument(0));
            case "contains":
                return AsList(Inspected(receiver), call).Contains(Inspected(Argument(0)));
            case "containsKey":
                return AsMap(receiver, call).ContainsKey(Inspected(Argument(0))!);
            case "get":
                return receiver switch
                {
                    TrulicList<object?> list => list.Get(AsLong(Argument(0), call)),
                    TrulicMap<object, object?> map => map.Get(Inspected(Argument(0))!),
                    _ => throw Refuse(call, $"a get of {Kind(receiver)}"),
                };
            case "set":
                return receiver switch
                {
                    TrulicList<object?> list => list.Set(AsLong(Argument(0), call), Argument(1)),
                    TrulicMap<object, object?> map => map.Set(Inspected(Argument(0))!, Argument(1)),
                    _ => throw Refuse(call, $"a set of {Kind(receiver)}"),
                };
            case "remove":
                return AsMap(receiver, call).Remove(Inspected(Argument(0))!);
            case "indexOf":
                return AsList(Inspected(receiver), call).IndexOf(Inspected(Argument(0))).Map<object?>(i => i);
            case "concat":
            {
                var left = AsList(receiver, call);
                var right = AsList(Argument(0), call);
                _budget.Expand((long)left.Length + right.Length);
                return left.Concat(right);
            }
            case "zip":
            {
                var right = AsList(Argument(0), call);
                var selector = Callback(1);
                return AsList(receiver, call).Zip(right, (a, b) => selector.Invoke([a, b])).Map<object?>(items => items);
            }
            case "groupBy":
            {
                var selector = Callback(0);
                var groups = AsList(receiver, call).GroupBy(item => Inspected(selector.Invoke([item]))!);
                var map = TrulicMap.Empty<object, object?>();
                foreach (var group in groups)
                    map = map.Set(group.Key, group.Value);
                return map;
            }
            case "Entries":
                return TrulicList.From(Sequence(receiver, call));
            case "Distinct":
                return AsList(Inspected(receiver), call).Distinct();
            case "map":
            {
                var f = Callback(0);
                var items = new List<object?>();
                foreach (var item in Sequence(receiver, call))
                    items.Add(f.Invoke([item]));
                return TrulicList.From(items);
            }
            case "filter":
            {
                var f = Callback(0);
                var items = new List<object?>();
                foreach (var item in Sequence(receiver, call))
                {
                    if (AsBool(f.Invoke([item]), call))
                        items.Add(item);
                }
                return TrulicList.From(items);
            }
            case "sort":
            {
                var f = Callback(0);
                if (arguments.Length == 2)
                {
                    // A text key in the order of the collation the call passes, through the runtime's own sort.
                    var collation = Argument(1) as Collation ?? throw Refuse(call, "a sort by a collation of no collation value");
                    return TrulicList.From(Sequence(receiver, call)
                        .TrulicSortBy(item => f.Invoke([item]) as string ?? throw Refuse(call, "a sort by a collation of a key that is no text"), collation)
                        .ToList());
                }
                if (arguments.Length != 1)
                    throw Refuse(call, $"a sort by {arguments.Length} arguments");
                return TrulicList.From(Sequence(receiver, call).OrderBy(item => Inspected(f.Invoke([item])), TrulicOrdering.ComparerOf<object?>()).ToList());
            }
            case "take":
                return receiver is string text
                    ? TrulicSequence.Take(text, AsLong(Argument(0), call))
                    : TrulicSequence.Take(Sequence(receiver, call), AsLong(Argument(0), call));
            case "drop":
                return receiver is string dropped
                    ? TrulicSequence.Drop(dropped, AsLong(Argument(0), call))
                    : TrulicSequence.Drop(Sequence(receiver, call), AsLong(Argument(0), call));
            case "Reverse":
                return receiver is string reversed
                    ? TrulicSequence.Reverse(reversed)
                    : TrulicSequence.Reverse(Sequence(receiver, call));
            case "Keys":
                return TrulicList.From(AsMap(receiver, call).TrulicKeys().Select(key => (object?)key).ToList());
            case "Values":
                return TrulicList.From(AsMap(receiver, call).TrulicValues().ToList());
            case "fold":
            {
                if (arguments.Length != 2)
                    throw Refuse(call, "a fold of other than a seed and a step");
                var seed = FoldSeed(arguments[0], call.Type, frame);
                var step = Callback(1);
                return Sequence(receiver, call).Aggregate(seed, (accumulated, item) => step.Invoke([accumulated, item]));
            }
            case "reduce":
            {
                var step = Callback(0);
                return Sequence(receiver, call).Aggregate((accumulated, item) => step.Invoke([accumulated, item]));
            }
            case "any":
            {
                var f = Callback(0);
                return Sequence(receiver, call).Any(item => AsBool(f.Invoke([item]), call));
            }
            case "all":
            {
                var f = Callback(0);
                return Sequence(receiver, call).All(item => AsBool(f.Invoke([item]), call));
            }
            case "sum":
            {
                var f = Callback(0);
                var produced = arguments[0] is CoreLambda { ResultType: { } body } ? BuiltInNameOf(body, frame.Analysis) : null;
                var items = Sequence(receiver, call);
                return produced switch
                {
                    "Integer" => (object)items.TrulicSum(item => AsLong(f.Invoke([item]), call)),
                    "Rational" => items.TrulicSum(item => ToRational(f.Invoke([item]), call)),
                    "Decimal" => items.TrulicSum(item => (decimal)CastNumber(f.Invoke([item]), "Decimal", call)!),
                    _ => throw Refuse(call, $"a sum of {produced ?? "an unknown number"}"),
                };
            }
            case "count":
            {
                var f = Callback(0);
                return Sequence(receiver, call).TrulicCount(item => AsBool(f.Invoke([item]), call));
            }
            case "min" or "max":
            {
                var f = Callback(0);
                var items = Sequence(receiver, call);
                return call.Name == "min"
                    ? items.TrulicMinBy(item => Inspected(f.Invoke([item])))
                    : items.TrulicMaxBy(item => Inspected(f.Invoke([item])));
            }
            default:
                throw Refuse(call, $"the built-in {call.Name}");
        }
    }

    private object? FoldSeed(CoreExpr seed, BoundType? accumulator, Frame frame)
    {
        if (accumulator is null)
            return Eval(seed, frame);
        var analysis = frame.Analysis;
        if (seed is CoreConversion { Conversion: BoundConversionKind.Contents, Operand: var operand } && operand.Type is { } own)
        {
            if (ModuleAnalysis.SameType(own, accumulator) || BuildsTheSlot(operand, accumulator, analysis))
                return Eval(operand, frame);
            if (ContainerLiteralAt(operand, accumulator, frame, out var literal))
                return literal;
            var value = Eval(operand, frame);
            return ConvertContainer(value, own, accumulator, frame, depth: 0, seed) is { } converted ? converted.Value : value;
        }
        if (seed is CoreLiteral { Kind: LiteralKind.Integer } or CoreUnary { Operand: CoreLiteral { Kind: LiteralKind.Integer } }
            && BuiltInNameOf(accumulator, analysis) is "Integer" or "Decimal" && BuiltInNameOf(seed.Type, analysis) is "Integer" or null)
            return CastNumber(Eval(seed, frame), BuiltInNameOf(accumulator, analysis)!, seed);
        if (seed is CoreLiteral { Kind: LiteralKind.Integer, Value: var whole } && BuiltInNameOf(accumulator, analysis) == "Rational"
            && !whole.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return (Rational)(long)ParseWhole(whole, seed);
        return Eval(seed, frame);
    }

    private object? IntrinsicConstructorValue(CoreIntrinsicCall call, Frame frame)
    {
        long Whole(int i) => AsLong(Eval(call.Arguments[i], frame), call);
        switch (call.Name, call.Arguments.Length)
        {
            case ("List.Range", 2):
                return TrulicList.Range(Whole(0), Whole(1)).Map<object?>(items =>
                {
                    _budget.Expand(items.Length);
                    return TrulicList.From(items.Cast<object?>());
                });
            case ("Integer.tryParse", 1):
                return TrulicString.TryParseInteger(Text(Eval(call.Arguments[0], frame), call)).Map<object?>(n => n);
            case ("Decimal.tryParse", 1):
                return TrulicString.TryParseDecimal(Text(Eval(call.Arguments[0], frame), call)).Map<object?>(n => n);
            case ("List.Repeat", 2):
            {
                var item = Eval(call.Arguments[0], frame);
                var count = AsLong(Eval(call.Arguments[1], frame), call);
                _budget.Expand(count);
                return TrulicList.Repeat(item, count);
            }
            case ("Bytes.FromHex", 1):
                return TrulicBytes.FromHex(Text(Eval(call.Arguments[0], frame), call));
            case ("Bytes.FromString", 1):
                return TrulicBytes.FromUtf8(Text(Eval(call.Arguments[0], frame), call));
            case ("Zone.FixedOffset", 2):
                return Zone.FixedOffset(Whole(0), Whole(1));
            case ("Zone.Of", 1):
                return Zone.Named(Text(Eval(call.Arguments[0], frame), call));
            case ("CalendarDuration.Of", 3):
                return CalendarDuration.Of(Whole(0), Whole(1), Whole(2));
            case ("CalendarDuration.Years", 1):
                return CalendarDuration.OfYears(Whole(0));
            case ("CalendarDuration.Months", 1):
                return CalendarDuration.OfMonths(Whole(0));
            case ("CalendarDuration.Days", 1):
                return CalendarDuration.OfDays(Whole(0));
            default:
                return call.Arguments is [CoreLiteral { Kind: LiteralKind.String } literal]
                    && TextLiteralScalar(call.Name, literal.Value) is { } scalar
                        ? scalar : throw Refuse(call, $"the built-in constructor {call.Name}");
        }
    }

    /// <summary>A member of <c>Bytes</c>, as <see cref="BytesMembers"/> lists them.</summary>
    private object? BytesMemberValue(CoreIntrinsicCall call, CoreExpr receiverNode, ImmutableArray<CoreExpr> arguments, Frame frame)
    {
        if (BytesMembers.Of(call.Name) is not { } member || member.Arity != arguments.Length)
            throw Refuse(call, $"the Bytes built-in {call.Name}");
        if (Eval(receiverNode, frame) is not TrulicBytes bytes)
            throw Refuse(call, $"the Bytes built-in {call.Name} of a value that is not Bytes");
        long Argument() => AsLong(ScalarValue(arguments[0], frame), call);
        return call.Name switch
        {
            "Length" => (long)bytes.Length,
            "get" => bytes.Get(Argument()) is { IsSome: true } octet ? Option.Some<object?>(octet.Value) : default,
            "contains" => bytes.Contains(Argument()),
            "take" => bytes.Take(Argument()),
            "drop" => bytes.Drop(Argument()),
            "Reverse" => bytes.Reverse(),
            _ => throw Refuse(call, $"the Bytes built-in {call.Name}"),
        };
    }
}
