using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class LandingConstantJudge
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var judged = new List<AstNode>();
        var rebuiltJudged = new List<AstNode>();
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
            if (!root.Expectation)
                Walk(root.Node, inComparison: false, aliases: !root.RejectsRowInput);
        foreach (var declaration in module.Declarations)
            JudgeDeclaration(declaration);
        return diagnostics;

        void JudgeDeclaration(AstNode declaration)
        {
            var (owner, examples, transitions) = declaration switch
            {
                ShapeDecl shape => ((AstNode)shape, shape.Examples, shape.Transitions),
                EntityDecl entity => (entity, entity.Examples, entity.Transitions),
                _ => (null!, null, null),
            };
            if (owner is null)
                return;
            if (transitions is not null)
            {
                var fields = owner is ShapeDecl s ? s.Fields : ((EntityDecl)owner).Fields;
                foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
                    foreach (var arrow in entry.Arrows)
                        foreach (var rebuilt in LandingSites.RebuiltByArrow(arrow.WithUpdates, fields, analysis))
                            if (CheckedRecord.Of(rebuilt.Record.Declaration) is { } built)
                                JudgeFields(rebuilt.Value, rebuilt.Value.Assignments.OfType<FieldAssignment>().ToList(), built,
                                    $"`{Excerpt(rebuilt.Value)}`, which `{entry.Name}`'s `with {{ … }}` rebuilds,");
            }
            if (CheckedRecord.Of(owner) is not { } record)
                return;
            foreach (var example in examples ?? [])
                JudgeFields(example, example.Assignments, record, $"example `{example.Name}`");
            if (transitions is null)
                return;
            if (transitions.InitRecord is { Count: > 0 } seed)
                JudgeFields(seed[0], seed, record, "the `init { … }` seed");
            foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
                foreach (var arrow in entry.Arrows)
                    if (arrow.WithUpdates.Count > 0)
                        JudgeFields(arrow.WithUpdates[0], arrow.WithUpdates, record, $"`{entry.Name}`'s `with {{ … }}`");
        }

        void JudgeFields(AstNode at, IReadOnlyList<FieldAssignment> fields, CheckedRecord record, string what)
        {
            if (judged.Exists(seen => ReferenceEquals(seen, at)))
                return;
            var environment = FieldsOf(fields);
            foreach (var check in record.Checks)
            {
                if (Evaluate(check.Condition, environment) is not bool holds)
                    return;
                if (holds)
                    continue;
                judged.Add(at);
                diagnostics.Add(RecordFailure(at, what, record, check));
                return;
            }
        }

        void Walk(AstNode node, bool inComparison, bool aliases)
        {
            var handled = LandingSites.IsHandledMatch(node, analysis);
            if (aliases && !inComparison && !handled)
                foreach (var (alias, _) in LandingSites.ConversionLandingsAt(node, analysis))
                    Judge(node, alias);
            if (aliases && !handled && LandingSites.AliasCalled(node, analysis) is { } called)
                Judge(((CallExpr)node).Arguments[0], called.Alias);
            switch (node)
            {
                case ConstructExpr { OptionAliasWrap: false } construct
                    when CheckedRecord.Of(analysis.Facts.TypeOf(construct), analysis) is { } built:
                    JudgeFields(construct, construct.Assignments, built, $"`{Excerpt(construct)}`");
                    break;
                case WithExpr with when CheckedRecord.Of(analysis.Facts.TypeOf(with.Base), analysis) is { } copied:
                    JudgeFields(with, with.Assignments.OfType<FieldAssignment>().ToList(), copied, $"`{Excerpt(with)}`");
                    break;
            }
            if (node is WithExpr rebuilding && !rebuiltJudged.Exists(seen => ReferenceEquals(seen, rebuilding)))
            {
                rebuiltJudged.Add(rebuilding);
                foreach (var rebuilt in LandingSites.RebuiltAt(rebuilding, analysis))
                    if (CheckedRecord.Of(rebuilt.Record.Declaration) is { } record)
                        JudgeFields(rebuilt.Value, rebuilt.Value.Assignments.OfType<FieldAssignment>().ToList(), record,
                            $"`{Excerpt(rebuilt.Value)}`");
            }
            var elements = !handled
                && (node is BinaryExpr { Operator: "==" or "!=" } || (inComparison && TakesTheOtherSide(node)));
            foreach (var child in LandingSites.Children(node, analysis))
                Walk(child, elements, aliases);
        }

        void Judge(AstNode landed, TypeAliasDecl alias)
        {
            foreach (var leaf in ResultFlow.Leaves(landed))
                JudgeLeaf(leaf, alias);
        }

        void JudgeLeaf(AstNode value, TypeAliasDecl alias)
        {
            if (judged.Exists(seen => ReferenceEquals(seen, value)))
                return;
            var isDecimal = analysis.BaseTypeName(alias.BaseType) is "Decimal";
            if (JudgedValueOf(value, isDecimal) is not { } constant)
                return;
            foreach (var check in alias.Checks)
            {
                if (Evaluate(check.Condition, ValueScope(constant)) is not bool holds)
                    return;
                if (holds)
                    continue;
                judged.Add(value);
                diagnostics.Add(Failure(value, constant, alias, check));
                return;
            }
        }
    }

    private static bool TakesTheOtherSide(AstNode node) =>
        node is ListExpr or SomeExpr
            or CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] } };

    internal static bool JudgesRecord(AstNode value, IReadOnlyList<CheckClause> checks)
    {
        var fields = value switch
        {
            ConstructExpr construct => construct.Assignments,
            WithExpr with => with.Assignments.OfType<FieldAssignment>().ToList(),
            _ => null,
        };
        if (fields is null)
            return false;
        var environment = FieldsOf(fields);
        foreach (var check in checks)
        {
            if (Evaluate(check.Condition, environment) is not bool holds)
                return false;
            if (!holds)
                return true;
        }
        return true;
    }

    internal static bool Judges(AstNode value, TypeAliasDecl alias, bool isDecimal)
    {
        if (JudgedValueOf(value, isDecimal) is not { } constant)
            return false;
        foreach (var check in alias.Checks)
        {
            if (Evaluate(check.Condition, ValueScope(constant)) is not bool holds)
                return false;
            if (!holds)
                return true;
        }
        return true;
    }

    internal static string? AcceptedConstant(TypeAliasDecl alias, string baseType)
    {
        var at = alias.Location;
        var numbers = new List<string>();
        var texts = new List<string>();
        foreach (var check in alias.Checks)
            Gather(check.Condition);
        IEnumerable<string> candidates = baseType switch
        {
            "Integer" => IntegerSeeds.Concat(numbers
                .Select(n => long.TryParse(n, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) ? (long?)l : null)
                .Where(l => l is not null)
                .SelectMany(l => new[] { l!.Value, l.Value + 1, l.Value - 1 })
                .Select(l => l.ToString(CultureInfo.InvariantCulture))),
            "Decimal" => DecimalSeeds.Concat(numbers
                .Select(n => decimal.TryParse(n, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (decimal?)d : null)
                .Where(d => d is not null)
                .SelectMany(d => new[] { d!.Value, d.Value + 0.01m, d.Value - 0.01m, d.Value + 1m, d.Value - 1m })
                .Select(d => d.ToString(d == decimal.Truncate(d) ? "0.0" : "0.0###########################", CultureInfo.InvariantCulture))),
            "Rational" => DecimalSeeds.Concat(numbers),
            "Boolean" => BooleanSeeds,
            _ => Array.Empty<string>(),
        };
        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            var constant = baseType is "Boolean"
                ? candidate == "true"
                : ConstantOf(Spelled(candidate, at), baseType is "Decimal");
            if (PassesAll(constant, alias) == true)
                return candidate;
        }
        if (baseType is not "String")
            return null;
        var lengths = numbers
            .Select(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1)
            .Where(i => i is > 0 and <= 64)
            .SelectMany(i => new[] { new string('a', i), new string('a', i + 1) });
        foreach (var text in texts.Prepend("").Concat(lengths).Distinct(StringComparer.Ordinal))
            if (!HasSurrogate(text) && text.IndexOfAny(Unwritable) < 0
                && Passes(new LiteralExpr(LiteralKind.String, text, at), alias, isDecimal: false) == true)
                return $"\"{text}\"";
        return null;

        void Gather(AstNode node)
        {
            if (node is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } number)
                numbers.Add(number.RawValue.Replace("_", ""));
            else if (node is UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } negated })
                numbers.Add("-" + negated.RawValue.Replace("_", ""));
            else if (node is LiteralExpr { Kind: LiteralKind.String } text)
                texts.Add(text.RawValue);
            foreach (var child in AstWalk.Children(node))
                Gather(child);
        }
    }

    private static readonly string[] IntegerSeeds = ["0", "1", "-1"];
    private static readonly string[] DecimalSeeds = ["0.0", "1.0", "-1.0"];
    private static readonly string[] BooleanSeeds = ["false", "true"];

    private static readonly char[] Unwritable = ['"', '\\', '\n', '\r', '\t', '{', '}'];

    private static AstNode Spelled(string candidate, SourceLocation at) => candidate switch
    {
        _ when candidate.StartsWith("-", StringComparison.Ordinal) => new UnaryExpr("-", Spelled(candidate[1..], at), at),
        _ => new LiteralExpr(candidate.IndexOf('.') >= 0 ? LiteralKind.Decimal : LiteralKind.Integer, candidate, at),
    };

    internal static bool? Passes(AstNode value, TypeAliasDecl alias, bool isDecimal) =>
        PassesAll(JudgedValueOf(value, isDecimal), alias);

    private static bool? PassesAll(object? constant, TypeAliasDecl alias)
    {
        if (constant is null)
            return null;
        foreach (var check in alias.Checks)
        {
            if (Evaluate(check.Condition, ValueScope(constant)) is not bool holds)
                return null;
            if (!holds)
                return false;
        }
        return true;
    }

    private static Diagnostic Failure(AstNode value, object constant, TypeAliasDecl alias, CheckClause check)
    {
        var rejection = RejectionSpelling(check, alias);
        var named = rejection is null ? "" : $" ({rejection})";
        var reject = rejection is null ? "" : $"write `reject {rejection}` where the code means to reject, or ";
        return new Diagnostic(
            DiagnosticCodes.SureLandingFailure,
            $"{(constant is ListValue or OptionValue ? $"`{Excerpt(value)}`" : Render(constant))} is not a valid {alias.Name}: it fails `{TrulicExpressionFormatter.Format(check.Condition)}`{named}. "
            + "The value fails on every path, so a declared rejection does not make it valid.",
            DiagnosticSeverity.Error,
            value.Location)
        {
            Help = $"{reject}land a value the check accepts.",
        };
    }

    internal static string? RejectionSpelling(CheckClause check, TypeAliasDecl alias) =>
        RejectionSpelling(check, alias.Name);

    internal static string? RejectionSpelling(CheckClause check, string owner) =>
        RejectionForms.Resolve(check.RejectsExpr) is not { } form
            ? null
            : form.Owner is null
                ? $"{owner}.{form.Variant}"
                : $"{RejectionForms.LastSegment(form.Owner)}.{form.Variant}";

    private static Diagnostic RecordFailure(AstNode at, string what, CheckedRecord record, CheckClause check)
    {
        var rejection = RejectionSpelling(check, record.Name);
        var named = rejection is null ? "" : $" ({rejection})";
        var reject = rejection is null ? "" : $"write `reject {rejection}` where the code means to reject, or ";
        return new Diagnostic(
            DiagnosticCodes.SureLandingFailure,
            $"{what} is not a valid {record.Name}: it fails `{TrulicExpressionFormatter.Format(check.Condition)}`{named}. "
            + "The fields it sets fail on every path, so a declared rejection does not make it valid.",
            DiagnosticSeverity.Error,
            at.Location)
        {
            Help = $"{reject}build a {record.Name} its checks accept.",
        };
    }

    private sealed record CheckedRecord(string Name, IReadOnlyList<CheckClause> Checks)
    {
        public static CheckedRecord? Of(AstNode declaration) => declaration switch
        {
            ShapeDecl { Checks.Count: > 0 } shape => new(shape.Name, shape.Checks),
            EntityDecl { Checks.Count: > 0 } entity => new(entity.Name, entity.Checks),
            _ => null,
        };

        public static CheckedRecord? Of(BoundType? type, ModuleAnalysis analysis) =>
            type is not null && analysis.DeclarationOf(type) is { } declaration ? Of(declaration.Declaration) : null;
    }

    private static string Excerpt(AstNode node)
    {
        var text = TrulicExpressionFormatter.Format(node).Replace("\r\n", " ").Replace('\n', ' ');
        return text.Length <= 80 ? text : text[..77] + "...";
    }

    internal static bool NeedsRunJudgement(
        AstNode owner, IReadOnlyList<FieldAssignment> fields, Func<ConstructExpr, bool> isCheckedRecord)
    {
        if (CheckedRecord.Of(owner) is { } record)
        {
            var environment = FieldsOf(fields);
            if (record.Checks.Any(check => Evaluate(check.Condition, environment) is not bool))
                return true;
        }
        return fields.Any(field => BuildsCheckedRecord(field.Value, isCheckedRecord));
    }

    internal static bool NeedsRunJudgement(
        AstNode owner, IReadOnlyList<FieldAssignment> fields, ModuleAnalysis? analysis) =>
        NeedsRunJudgement(owner, fields, construct =>
            analysis?.ConstructType(construct.Type) is { } bound
            && analysis.RecordOf(bound) is not null);

    private static bool BuildsCheckedRecord(AstNode node, Func<ConstructExpr, bool> isCheckedRecord) =>
        node switch
        {
            ConstructExpr construct when isCheckedRecord(construct) => true,
            WithExpr => true,
            _ => AstWalk.Children(node).Any(child => BuildsCheckedRecord(child, isCheckedRecord)),
        };

    private static Dictionary<string, object> FieldsOf(IReadOnlyList<FieldAssignment> fields)
    {
        var environment = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var field in fields)
            if (field.Path.Count == 1 && Evaluate(field.Value, NoScope) is { } value)
                environment[field.Path[0]] = value;
        return environment;
    }

    // A constant is a long, a decimal or a string (ConstantOf).
    private static string Render(object value) => value switch
    {
        string text => $"\"{CSharpSpelling.EscapeStringLiteral(text)}\"",
        Rational rational => RenderRational(rational),
        _ => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
    };

    private static string RenderRational(Rational value)
    {
        try { return value.ToDecimalExact().ToString(CultureInfo.InvariantCulture); }
        catch (OverflowException) { return value.ToString(); }
        catch (InvalidOperationException) { return value.ToString(); }
    }

    internal static object? ConstantOf(AstNode node, bool isDecimal)
    {
        if (node is LiteralExpr { Kind: LiteralKind.String })
            return Evaluate(node, NoScope) as string;
        var value = Evaluate(node, NoScope);
        return value switch
        {
            long l when isDecimal => (decimal)l,
            long or decimal or Rational => value,
            ListValue { IsComplete: true } list when node is ListExpr => list,
            _ => null,
        };
    }

    private static object? JudgedValueOf(AstNode node, bool isDecimal) => node switch
    {
        ListExpr => Evaluate(node, NoScope) as ListValue,
        NoneExpr or SomeExpr => Evaluate(node, NoScope) as OptionValue,
        _ => ConstantOf(node, isDecimal),
    };

    private static readonly IReadOnlyDictionary<string, object> NoScope =
        new Dictionary<string, object>(StringComparer.Ordinal);

    private static Dictionary<string, object> ValueScope(object value) =>
        new Dictionary<string, object>(StringComparer.Ordinal) { ["value"] = value };

    private static object? Lookup(IReadOnlyDictionary<string, object> scope, string name) =>
        scope.TryGetValue(name, out var value) ? value : null;

    private sealed record ListValue(IReadOnlyList<object?> Items)
    {
        public bool IsComplete => Items.All(item => item is not null);
    }

    private sealed record RecordValue(IReadOnlyDictionary<string, object> Fields);

    private sealed record OptionValue(bool IsSome, object? Payload);

    private static object? Evaluate(AstNode node, IReadOnlyDictionary<string, object> scope)
    {
        try
        {
            return node switch
            {
                LiteralExpr { Kind: LiteralKind.Integer } literal
                    when long.TryParse(literal.RawValue.Replace("_", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var l) => l,
                LiteralExpr { Kind: LiteralKind.Decimal } literal => Rational.ParseExact(literal.RawValue),
                LiteralExpr { Kind: LiteralKind.Boolean } literal => literal.RawValue == "true",
                LiteralExpr { Kind: LiteralKind.String } literal when !HasSurrogate(literal.RawValue) => literal.RawValue,
                MemberAccessExpr { MemberName: "Length" } member => Evaluate(member.Object, scope) switch
                {
                    string text => (long)text.Length,
                    ListValue list => (long)list.Items.Count,
                    RecordValue record => Lookup(record.Fields, "Length"),
                    _ => null,
                },
                MemberAccessExpr member => Evaluate(member.Object, scope) is RecordValue record
                    ? Lookup(record.Fields, member.MemberName)
                    : null,
                CallExpr { Target: MemberAccessExpr member } call => Member(
                    member.MemberName, Evaluate(member.Object, scope), call.Arguments, scope),
                IdentifierExpr identifier => Lookup(scope, identifier.Name),
                // A record's check reads `Items.Length` as one dotted name.
                QualifiedIdentifierExpr { Parts.Count: > 1 } dotted => dotted.Parts.Skip(1).Aggregate(
                    Lookup(scope, dotted.Parts[0]),
                    (receiver, part) => receiver switch
                    {
                        string text when part == "Length" => (long)text.Length,
                        ListValue list when part == "Length" => (long)list.Items.Count,
                        RecordValue record => Lookup(record.Fields, part),
                        _ => null,
                    }),
                ListExpr list => new ListValue(list.Elements.Select(item => Evaluate(item, scope)).ToList()),
                NoneExpr => new OptionValue(false, null),
                SomeExpr { NoPayload: false } some => new OptionValue(true, Evaluate(some.Value, scope)),
                ConstructExpr { OptionAliasWrap: false, Type.Name: not ("Map" or "Set" or "List") } construct
                    when construct.Assignments.All(a => a.Path.Count == 1) =>
                    new RecordValue(FieldsOf(construct.Assignments)),
                UnaryExpr { Operator: "-" } unary => Evaluate(unary.Operand, scope) switch
                {
                    long l => (object)checked(-l),
                    decimal d => -Rational.FromDecimal(d),
                    Rational rational => -rational,
                    _ => null,
                },
                UnaryExpr { Operator: "!" } unary => Evaluate(unary.Operand, scope) is bool b ? !b : null,
                BinaryExpr { Operator: "&&" } and => Evaluate(and.Left, scope) switch
                {
                    false => false,
                    true => Evaluate(and.Right, scope) as bool?,
                    _ => null,
                },
                BinaryExpr { Operator: "||" } or => Evaluate(or.Left, scope) switch
                {
                    true => true,
                    false => Evaluate(or.Right, scope) as bool?,
                    _ => null,
                },
                BinaryExpr binary => Binary(binary.Operator, Evaluate(binary.Left, scope), Evaluate(binary.Right, scope)),
                _ => null,
            };
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static object? Member(string member, object? receiver, IReadOnlyList<AstNode> arguments, IReadOnlyDictionary<string, object> scope)
    {
        if (receiver is ListValue list)
        {
            if (member is "all" or "any" && arguments is [LambdaExpr predicate])
                return Quantified(member == "all", list, predicate, scope);
            if (arguments.Count == 0)
                return member == "Length" ? (long)list.Items.Count : null;
            if (member != "contains" || arguments.Count != 1 || Evaluate(arguments[0], scope) is not { } sought
                || sought is ListValue or RecordValue)
                return null;
            if (list.Items.Any(item => item is not null && Binary("==", item, sought) is true))
                return true;
            return list.IsComplete && list.Items.All(item => Binary("==", item, sought) is false) ? false : null;
        }
        if (receiver is not string text)
            return null;
        if (arguments.Count == 0)
            return member == "Length" ? (long)text.Length : null;
        if (arguments.Count != 1 || Evaluate(arguments[0], scope) is not string other)
            return null;
        return member switch
        {
            "contains" => text.IndexOf(other, StringComparison.Ordinal) >= 0,
            "startsWith" => text.StartsWith(other, StringComparison.Ordinal),
            "endsWith" => text.EndsWith(other, StringComparison.Ordinal),
            _ => null,
        };
    }

    private static bool? Quantified(bool universal, ListValue list, LambdaExpr predicate, IReadOnlyDictionary<string, object> scope)
    {
        var unread = false;
        foreach (var item in list.Items)
        {
            if (item is null)
            {
                unread = true;
                continue;
            }
            var bound = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var entry in scope)
                bound[entry.Key] = entry.Value;
            bound[predicate.Parameter] = item;
            switch (Evaluate(predicate.Body, bound))
            {
                case bool holds when holds != universal:
                    return holds;
                case bool:
                    break;
                default:
                    unread = true;
                    break;
            }
        }
        return unread ? null : universal;
    }

    private static bool HasSurrogate(string text)
    {
        foreach (var c in text)
            if (char.IsSurrogate(c))
                return true;
        return false;
    }

    private static object? Binary(string op, object? left, object? right)
    {
        if (left is OptionValue lo && right is OptionValue ro && op is "==" or "!=")
        {
            // Two Somes compare by payload; a Some and a None never match.
            var same = lo.IsSome && ro.IsSome ? Binary("==", lo.Payload, ro.Payload) as bool? : lo.IsSome == ro.IsSome;
            return same is not { } equal ? null : op == "==" ? equal : !equal;
        }
        if (left is string ls && right is string rs)
            return op switch
            {
                "==" => string.Equals(ls, rs, StringComparison.Ordinal),
                "!=" => !string.Equals(ls, rs, StringComparison.Ordinal),
                _ => null,
            };
        if (left is bool lb && right is bool rb)
            return op switch { "==" => lb == rb, "!=" => lb != rb, _ => null };
        if (left is long ll && right is long rl)
            return op switch
            {
                "+" => checked(ll + rl),
                "-" => checked(ll - rl),
                "*" => checked(ll * rl),
                _ => Compare(op, ll.CompareTo(rl)),
            };
        if (left is long or decimal or Rational && right is long or decimal or Rational)
        {
            var ld = Exact(left);
            var rd = Exact(right);
            return op switch
            {
                "+" => ld + rd,
                "-" => ld - rd,
                "*" => ld * rd,
                _ => Compare(op, ld.CompareTo(rd)),
            };
        }
        return null;
    }

    private static Rational Exact(object value) => value switch
    {
        Rational rational => rational,
        decimal number => Rational.FromDecimal(number),
        long integer => new Rational(integer),
        _ => throw new ArgumentException("Expected an exact numeric constant.", nameof(value)),
    };

    private static object? Compare(string op, int order) => op switch
    {
        "==" => order == 0,
        "!=" => order != 0,
        "<" => order < 0,
        "<=" => order <= 0,
        ">" => order > 0,
        ">=" => order >= 0,
        _ => null,
    };
}
