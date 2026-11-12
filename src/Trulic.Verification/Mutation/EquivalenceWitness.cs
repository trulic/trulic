using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Mutation;

/// <summary>
/// Turns the input Z3 found for a disproved equivalence into the verify row
/// that kills the variant (#922): the input, and what the ORIGINAL function
/// does there, read by running it. A row is offered only when every value
/// has a literal form here: whole numbers, <c>Decimal</c>, <c>Boolean</c>,
/// <c>String</c>, and shapes and entities built of those (the encoder gives
/// such a parameter as its fields' values). Otherwise the input is still
/// named and the row is left to the author.
/// </summary>
internal static class EquivalenceWitness
{
    /// <summary>Base types whose values the row can spell, by the literal kind
    /// the interpreter carries for them.</summary>
    private static readonly HashSet<string> WholeNumbers = new(StringComparer.Ordinal) { "Integer" };

    /// <summary>
    /// The witness value of each named slot (a parameter or a forall
    /// binding), as the interpreter carries it, or null when one cannot be
    /// read: its base type has no literal form here, or the model left it out
    /// while dropping bindings past its cap. A slot the model leaves
    /// unconstrained takes its type's zero, and <c>Complete</c> is then false,
    /// so the assignment is not wholly the model's.
    /// </summary>
    public static (IReadOnlyDictionary<string, object>? Values, bool Complete) Values(
        IEnumerable<(string Name, TypeRef Type)> slots, ModuleAnalysis analysis, WitnessModel? witness)
    {
        var fields = witness?.Fields ?? new Dictionary<string, WitnessModel>();
        var truncated = fields.ContainsKey("…");
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var complete = true;
        foreach (var (name, type) in slots)
        {
            if (!fields.TryGetValue(name, out var field))
            {
                if (truncated) return (null, false);
                var zero = Zero(type.Name, analysis);
                if (zero is null) return (null, false);
                values[name] = zero;
                complete = false;
                continue;
            }
            var value = Value(field, analysis.BindType(type), analysis);
            if (value is null) return (null, false);
            values[name] = value;
        }
        return (values, complete);
    }

    /// <summary>A witness value read at <paramref name="type"/>: a record
    /// from its fields, anything else from its primitive text. The type is
    /// the one the binder resolves, and a record's field the type its own
    /// declaration names, read in its own module (Codex P2 on #1286).</summary>
    private static object? Value(WitnessModel witness, BoundType? type, ModuleAnalysis analysis)
    {
        if (type is null || analysis.ResolveBaseType(type) is not { } resolved)
            return null;
        if (analysis.DeclarationOf(resolved.Base)?.Declaration is (ShapeDecl or EntityDecl) and var declaration)
        {
            if (witness.Kind != WitnessKind.Shape || witness.Fields is null) return null;
            var (name, fields) = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.Fields),
                EntityDecl entity => (entity.Name, entity.Fields),
                _ => throw new InvalidOperationException(),
            };
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                if (!witness.Fields.TryGetValue(field.Name, out var read)) return null;
                if (Value(read, analysis.MemberTypeOf(resolved.Base, field.Name), analysis) is not { } value) return null;
                values[field.Name] = value;
            }
            return new ConjectureSampler.RecordValue(name, values, ConjectureSampler.EqualityFieldsOf(declaration));
        }
        return witness.Kind == WitnessKind.Primitive && resolved.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? Read(witness.PrimitiveValue, builtIn.Name)
            : null;
    }

    /// <summary>The witness as the message names it: <c>n = 10, m = 2</c>, in
    /// parameter order.</summary>
    public static string Describe(FunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<string, object> arguments) =>
        string.Join(", ", NamedValues(function, analysis, arguments).Select(value => $"{value.Name} = {value.Display}"));

    internal static IReadOnlyList<EquivalenceNamedValue> NamedValues(
        FunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<string, object> arguments) =>
        function.Params.Select(parameter =>
        {
            if (!arguments.TryGetValue(parameter.Name, out var value))
                return new EquivalenceNamedValue(parameter.Name, "<missing value>");
            return new EquivalenceNamedValue(parameter.Name, Display(value));
        }).ToArray();

    internal static string Outcome(
        ConjectureSampler.SubjectOutcome outcome, RejectionKind? kind, string? aliasOwner) => outcome.Kind switch
    {
        ConjectureSampler.SubjectOutcomeKind.Returned => "accept that input",
        ConjectureSampler.SubjectOutcomeKind.Rejected when outcome.Value is ConjectureSampler.VariantValue rejected =>
            "reject that input with " + Rejection(rejected, kind, aliasOwner),
        ConjectureSampler.SubjectOutcomeKind.Faulted => "stop at that input on " + Display(outcome.Value),
        _ => "have an unknown outcome at that input (" + Display(outcome.Value) + ")",
    };

    internal static string Observed(
        ConjectureSampler.SubjectOutcome outcome, RejectionKind? kind, string? aliasOwner) => outcome.Kind switch
    {
        ConjectureSampler.SubjectOutcomeKind.Returned => "returns " + Display(outcome.Value),
        ConjectureSampler.SubjectOutcomeKind.Rejected when outcome.Value is ConjectureSampler.VariantValue rejected =>
            "rejects with " + Rejection(rejected, kind, aliasOwner),
        ConjectureSampler.SubjectOutcomeKind.Faulted => "faults with " + Display(outcome.Value),
        _ => "has an unknown outcome " + Display(outcome.Value),
    };

    /// <summary>A rejected outcome as display text. Executable rows use
    /// <see cref="SourceRejection"/> and validate that source separately.</summary>
    internal static string Rejection(
        ConjectureSampler.VariantValue rejected, RejectionKind? kind, string? aliasOwner)
    {
        if (kind is null)
            return "<unresolved rejection: " + rejected.Union + ">";
        var member = aliasOwner is not null && string.Equals(kind.Group.Name, aliasOwner, StringComparison.Ordinal)
            ? kind.Variant.Name
            : kind.Spelling;
        if (aliasOwner is not null || kind.Variant.Fields.Count == 0)
            return member;
        if (rejected.Payload is null || rejected.Payload.Count != kind.Variant.Fields.Count)
            return "<payload for " + member + ": " + Display(rejected.Payload) + ">";

        var payload = kind.Variant.Fields.Select((field, index) =>
            (field.Name, Text: Display(rejected.Payload[index]))).ToArray();
        return kind.Variant.Fields.Count == 1
            ? member + "(" + payload[0].Text + ")"
            : member + " { " + string.Join(", ", payload.Select(field => field.Name + ": " + field.Text)) + " }";
    }

    /// <summary>A rejection in executable row syntax, or null when one of its
    /// payload values has no source spelling in this owner.</summary>
    internal static string? SourceRejection(
        ConjectureSampler.VariantValue rejected, RejectionKind? kind, ModuleAnalysis analysis, string? aliasOwner)
    {
        if (kind is null) return null;
        var member = aliasOwner is not null && string.Equals(kind.Group.Name, aliasOwner, StringComparison.Ordinal)
            ? kind.Variant.Name
            : kind.Spelling;
        if (aliasOwner is not null || kind.Variant.Fields.Count == 0) return member;
        if (rejected.Payload is null || rejected.Payload.Count != kind.Variant.Fields.Count) return null;
        var payload = kind.Variant.Fields.Select((field, index) =>
            (field.Name, Text: Literal(rejected.Payload[index], field.Type, analysis))).ToArray();
        if (payload.Any(field => field.Text is null)) return null;
        return kind.Variant.Fields.Count == 1
            ? member + "(" + payload[0].Text + ")"
            : member + " { " + string.Join(", ", payload.Select(field => field.Name + ": " + field.Text)) + " }";
    }

    private static string Display(object? value)
    {
        var shown = ConjectureSampler.Show(value);
        return shown.Length == 0 ? "<empty value>" : shown;
    }

    /// <summary>
    /// The row stating what <paramref name="function"/> does on
    /// <paramref name="arguments"/>: <c>(20) == 5</c>, or
    /// <c>(0) rejects PickError.TooSmall</c> when a check rejects the input,
    /// the function's own or a callee's.
    /// Null when the interpreter cannot run it, when the result has no
    /// literal form here, or when the function takes a capability a row
    /// would have to supply. <paramref name="callable"/> answers the calls
    /// the function makes, imported functions included.
    /// </summary>
    public static string? Row(
        FunctionDecl function,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, object> arguments,
        IReadOnlyDictionary<string, FunctionDecl>? callable = null) =>
        Row(function, analysis, arguments, callable, out _);

    /// <summary>
    /// The row, as <see cref="Row(FunctionDecl, ModuleAnalysis, IReadOnlyDictionary{string, object}, IReadOnlyDictionary{string, FunctionDecl}?)"/>
    /// gives it. A rejection payload that reads a parameter gets the witness
    /// values in its place; when they cannot be put there, the row states
    /// the member alone and <paramref name="note"/> says so.
    /// </summary>
    public static string? Row(
        FunctionDecl function,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, object> arguments,
        IReadOnlyDictionary<string, FunctionDecl>? callable,
        out string? note)
    {
        note = null;
        if (function.Capabilities.Count > 0) return null;
        var inputs = function.Params
            .Select(p => Literal(arguments[p.Name], p.Type, analysis))
            .ToList();
        if (inputs.Any(i => i is null)) return null;
        var tuple = "(" + string.Join(", ", inputs) + ")";
        switch (ConjectureSampler.EvaluateCall(function, analysis, arguments, callable))
        {
            case ConjectureSampler.CallOutcome.Returned returned
                when Literal(returned.Value, function.ReturnType, analysis) is { } output:
                return $"{tuple} == {output}";
            case ConjectureSampler.CallOutcome.Rejected rejected:
            {
                // The payload reads the parameters of the function whose
                // check rejected, which is a callee when the rejection
                // propagates from one.
                var owner = rejected.Owner;
                var parameters = owner.Params.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var parameter in owner.Params)
                {
                    if (rejected.Arguments.TryGetValue(parameter.Name, out var value)
                        && Literal(value, parameter.Type, analysis) is { } literal)
                        values[parameter.Name] = literal;
                }
                if (Substitute(rejected.Check.RejectsExpr, parameters, values) is { } payload)
                    return $"{tuple} rejects {TrulicExpressionFormatter.Format(payload)}";
                note = "its payload could not be written with the witness values";
                return $"{tuple} rejects {TrulicExpressionFormatter.Format(Member(rejected.Check.RejectsExpr))}";
            }
            case ConjectureSampler.CallOutcome.LandingRejected landing
                when LandingConstantJudge.RejectionSpelling(landing.Check, landing.Type.Name) is { } rejection:
                return $"{tuple} rejects {rejection}";
            default:
                return null;
        }
    }

    /// <summary>
    /// <paramref name="node"/> with each parameter it reads replaced by its
    /// witness literal, or null when it holds a node this walk does not
    /// take apart. A row is a literal: it cannot name the function's inputs.
    /// </summary>
    private static AstNode? Substitute(
        AstNode node, HashSet<string> parameters, IReadOnlyDictionary<string, string> values)
    {
        AstNode? Walk(AstNode n) => Substitute(n, parameters, values);
        List<AstNode>? WalkAll(IEnumerable<AstNode> nodes)
        {
            var list = new List<AstNode>();
            foreach (var item in nodes)
            {
                if (Walk(item) is not { } walked) return null;
                list.Add(walked);
            }
            return list;
        }

        switch (node)
        {
            case IdentifierExpr id when parameters.Contains(id.Name):
                if (!values.TryGetValue(id.Name, out var literal))
                    return null;
                try
                {
                    return TrulicParser.ParseExpression(literal);
                }
#pragma warning disable CA1031 // A literal the parser does not take back leaves the row without its payload.
                catch (Exception)
#pragma warning restore CA1031
                {
                    return null;
                }
            case LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr or NoneExpr:
                return node;
            case BinaryExpr b:
                return Walk(b.Left) is { } left && Walk(b.Right) is { } right ? b with { Left = left, Right = right } : null;
            case UnaryExpr u:
                return Walk(u.Operand) is { } operand ? u with { Operand = operand } : null;
            case MemberAccessExpr m:
                return Walk(m.Object) is { } target ? m with { Object = target } : null;
            case CallExpr c:
                return WalkAll(c.Arguments) is { } args ? c with { Arguments = args } : null;
            case SomeExpr some:
                return Walk(some.Value) is { } inner ? some with { Value = inner } : null;
            case ListExpr listExpr:
                return WalkAll(listExpr.Elements) is { } elements ? listExpr with { Elements = elements } : null;
            case ConstructExpr ce:
            {
                var assignments = new List<FieldAssignment>();
                foreach (var assignment in ce.Assignments)
                {
                    if (Walk(assignment.Value) is not { } field) return null;
                    assignments.Add(assignment with { Value = field });
                }
                return ce with { Assignments = assignments };
            }
            default:
                return null;
        }
    }

    /// <summary>The member a rejection names, without its payload: a bare
    /// member says nothing about the payload (§6.1.3). The braced form loses
    /// its braces too, because the formatter writes <c>{}</c> as <c>{ }</c>.</summary>
    private static AstNode Member(AstNode rejection) => rejection switch
    {
        CallExpr call => call.Target,
        ConstructExpr construct => new QualifiedIdentifierExpr(construct.Type.Name.Split('.'), construct.Location),
        _ => rejection,
    };

    private static object? Zero(string typeName, ModuleAnalysis analysis) =>
        analysis.BaseTypeName(typeName) switch
        {
            var whole when WholeNumbers.Contains(whole) => BigInteger.Zero,
            "Decimal" => 0m,
            "Rational" => default(Trulic.Runtime.Rational),
            "Boolean" => false,
            "String" => "",
            _ => null,
        };

    /// <summary>A model value, as Z3 prints it, read as the interpreter's
    /// value for <paramref name="baseType"/>.</summary>
    internal static object? Read(string? text, string baseType)
    {
        if (text is null) return null;
        if (baseType == "Boolean")
            return text.Trim() switch { "true" => true, "false" => false, _ => null };
        if (baseType == "String") return ReadString(text.Trim());
        if (!TryReadRational(text, out var numerator, out var denominator)) return null;
        if (WholeNumbers.Contains(baseType))
            return denominator.IsOne ? numerator : null;
        if (baseType == "Rational") return new Trulic.Runtime.Rational(numerator, denominator);
        if (baseType != "Decimal") return null;
        return ToDecimal(numerator, denominator);
    }

    /// <summary>The literal for a value at <paramref name="type"/>, as
    /// written in its function: each field of a record at the type its own
    /// declaration names (Codex P2 on #1286).</summary>
    internal static string? Literal(object value, TypeRef type, ModuleAnalysis analysis) =>
        Literal(value, analysis.BindType(type), analysis);

    private static string? Literal(object value, BoundType? type, ModuleAnalysis analysis)
    {
        if (type is null || analysis.ResolveBaseType(type) is not { } resolved)
            return null;
        if (value is ConjectureSampler.VariantValue { Payload: null or { Count: 0 } } variant
            && SourceTypeSpelling(resolved.Base, analysis) is { } variantOwner
            && analysis.EffectiveVariantsOf(resolved.Base.Type.Name)?.Any(member => member.Name == variant.Variant) == true)
            return variantOwner + "." + variant.Variant;
        if (value is IEnumerable<object> list && resolved.Base.TypeArguments.Count == 1
            && resolved.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "List" })
        {
            var items = list.Select(item => Literal(item, resolved.Base.TypeArguments[0], analysis)).ToArray();
            return items.Any(item => item is null) ? null : "[" + string.Join(", ", items) + "]";
        }
        if (value is not ConjectureSampler.RecordValue record)
            return Literal(value, resolved.Base.Identity switch
            {
                BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
                BoundTypeIdentity.Declared declared => declared.Name,
                _ => resolved.Base.Type.Name,
            });
        var fields = new List<string>();
        foreach (var name in record.Fields.Keys)
        {
            if (analysis.MemberTypeOf(resolved.Base, name) is not { } fieldType
                || Literal(record.Fields[name], fieldType, analysis) is not { } text)
                return null;
            fields.Add($"{name}: {text}");
        }
        return SourceTypeSpelling(resolved.Base, analysis) is { } recordType
            ? $"{recordType} {{ {string.Join(", ", fields)} }}"
            : null;
    }

    private static string? SourceTypeSpelling(BoundType type, ModuleAnalysis analysis)
    {
        if (type.Identity is not BoundTypeIdentity.Declared declared)
            return null;

        IEnumerable<string> Candidates()
        {
            yield return declared.Name;
            foreach (var import in analysis.Module.Imports.Where(import =>
                         string.Equals(import.ModulePath, declared.ModuleName, StringComparison.Ordinal)))
            {
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    yield return qualifier + "." + declared.Name;
            }
            yield return declared.ModuleName + "." + declared.Name;
        }

        return Candidates().Distinct(StringComparer.Ordinal).FirstOrDefault(candidate =>
            analysis.ConstructType(new TypeRef(candidate,
                type.TypeArguments.Select(argument => argument.Type).ToArray(), type.Type.Location))?.Identity == declared);
    }

    /// <summary>The literal for a value: a whole number as written, a
    /// <c>Decimal</c> always with a point, a <c>Boolean</c> as its keyword, a
    /// <c>String</c> quoted (null when it holds a character a literal must
    /// escape beyond a quote or a backslash).</summary>
    internal static string? Literal(object value, string baseType) => value switch
    {
        BigInteger whole when baseType == "Decimal" => whole.ToString(CultureInfo.InvariantCulture) + ".0",
        BigInteger whole => whole.ToString(CultureInfo.InvariantCulture),
        Trulic.Runtime.Rational rational => rational.Denominator.IsOne
            ? rational.Numerator.ToString(CultureInfo.InvariantCulture) + ".0"
            : "(" + rational.Numerator.ToString(CultureInfo.InvariantCulture) + ".0 / "
                + rational.Denominator.ToString(CultureInfo.InvariantCulture) + ".0)",
        decimal fraction => DecimalLiteral(fraction),
        bool flag => flag ? "true" : "false",
        string text => Quote(text),
        _ => null,
    };

    private static string Quote(string text)
    {
        var result = new System.Text.StringBuilder(text.Length + 2).Append('"');
        foreach (var c in text)
            result.Append(c switch
            {
                '\\' => "\\\\", '"' => "\\\"", '\n' => "\\n", '\t' => "\\t", '\r' => "\\r", '\0' => "\\0",
                < ' ' => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        return result.Append('"').ToString();
    }

    /// <summary>
    /// Reads a Z3 string value: an element of the encoder's opaque String
    /// sort, or a quoted string literal (a doubled quote standing for one, and
    /// <c>\u{…}</c> for a code point Z3 does not print bare).
    /// </summary>
    internal static string? ReadString(string text)
    {
        // The encoder models a String as an element of an opaque sort, so the
        // model names the element, not its characters. Equality is all the
        // encoder knows of such a string, and distinct elements are distinct
        // strings, so each element stands for its own letter: the row keeps
        // every equality the witness has, and the interpreter, which cannot
        // read a string any other way, decides the expected side from it.
        var opaque = SmtTypeMapping.OpaqueSortPrefix + "String!val!";
        if (text.StartsWith(opaque, StringComparison.Ordinal))
        {
            return int.TryParse(text[opaque.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var element)
                ? element < 26 ? ((char)('A' + element)).ToString() : "S" + element.ToString(CultureInfo.InvariantCulture)
                : null;
        }
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"') return null;
        var body = text[1..^1];
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c == '"')
            {
                if (i + 1 >= body.Length || body[i + 1] != '"') return null;
                result.Append('"');
                i++;
            }
            else if (c == '\\' && i + 2 < body.Length && body[i + 1] == 'u' && body[i + 2] == '{')
            {
                var close = body.IndexOf('}', i + 3);
                if (close < 0
                    || !int.TryParse(body[(i + 3)..close], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)
                    || code > 0x10FFFF)
                    return null;
                result.Append(char.ConvertFromUtf32(code));
                i = close;
            }
            else
            {
                result.Append(c);
            }
        }
        return result.ToString();
    }

    private static string DecimalLiteral(decimal value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) ? text : text + ".0";
    }

    private static decimal? ToDecimal(BigInteger numerator, BigInteger denominator)
    {
        try { return new Trulic.Runtime.Rational(numerator, denominator).ToDecimalExact(); }
        catch (Exception exception) when (exception is InvalidOperationException or OverflowException)
        { return null; }
    }

    /// <summary>
    /// Reads a Z3 numeral: <c>5</c>, <c>-5</c>, <c>1.5</c>, <c>(- 5)</c>,
    /// <c>(/ 1.0 2.0)</c> and <c>1/2</c>, nested as Z3 prints them.
    /// </summary>
    internal static bool TryReadRational(string text, out BigInteger numerator, out BigInteger denominator)
    {
        var tokens = text.Replace("(", " ( ", StringComparison.Ordinal)
            .Replace(")", " ) ", StringComparison.Ordinal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var position = 0;
        if (!TryParse(tokens, ref position, out var value) || position != tokens.Length)
        {
            numerator = BigInteger.Zero;
            denominator = BigInteger.One;
            return false;
        }
        (numerator, denominator) = value;
        return true;
    }

    private static bool TryParse(string[] tokens, ref int position, out (BigInteger Num, BigInteger Den) value)
    {
        value = (BigInteger.Zero, BigInteger.One);
        if (position >= tokens.Length) return false;
        var token = tokens[position++];
        if (token != "(") return TryAtom(token, out value);
        if (position >= tokens.Length) return false;
        var op = tokens[position++];
        var operands = new List<(BigInteger Num, BigInteger Den)>();
        while (position < tokens.Length && tokens[position] != ")")
        {
            if (!TryParse(tokens, ref position, out var operand)) return false;
            operands.Add(operand);
        }
        if (position >= tokens.Length) return false;
        position++;
        switch (op, operands.Count)
        {
            case ("-", 1):
                value = (-operands[0].Num, operands[0].Den);
                return true;
            case ("/", 2) when !operands[1].Num.IsZero:
                value = Normalize(operands[0].Num * operands[1].Den, operands[0].Den * operands[1].Num);
                return true;
            default:
                return false;
        }
    }

    private static bool TryAtom(string token, out (BigInteger Num, BigInteger Den) value)
    {
        value = (BigInteger.Zero, BigInteger.One);
        // The witness renderer prints a negative number as `-100`, not as
        // Z3's `(- 100)`.
        if (token.Length > 1 && token[0] == '-')
        {
            if (!TryAtom(token[1..], out var magnitude)) return false;
            value = (-magnitude.Num, magnitude.Den);
            return true;
        }
        var slash = token.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0)
        {
            if (!TryAtom(token[..slash], out var top) || !TryAtom(token[(slash + 1)..], out var bottom) || bottom.Num.IsZero)
                return false;
            value = Normalize(top.Num * bottom.Den, top.Den * bottom.Num);
            return true;
        }
        var point = token.IndexOf('.', StringComparison.Ordinal);
        var digits = point < 0 ? token : token.Remove(point, 1);
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit)) return false;
        var scale = point < 0 ? 0 : token.Length - point - 1;
        value = Normalize(BigInteger.Parse(digits, CultureInfo.InvariantCulture), BigInteger.Pow(10, scale));
        return true;
    }

    private static (BigInteger, BigInteger) Normalize(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.Sign < 0)
        {
            numerator = -numerator;
            denominator = -denominator;
        }
        var divisor = BigInteger.GreatestCommonDivisor(numerator, denominator);
        return divisor.IsZero || divisor.IsOne ? (numerator, denominator) : (numerator / divisor, denominator / divisor);
    }
}
