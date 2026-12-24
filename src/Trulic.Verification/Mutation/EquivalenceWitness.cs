using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Mutation;

internal static class EquivalenceWitness
{
    private static readonly HashSet<string> WholeNumbers = new(StringComparer.Ordinal) { "Integer" };

    public static (IReadOnlyDictionary<string, object>? Values, bool Complete) Values(
        IEnumerable<(string Name, ScopeType Type)> slots, ModuleAnalysis analysis, WitnessModel? witness, bool readCases = false)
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
                var zero = Zero(analysis.BaseTypeName(type));
                if (zero is null) return (null, false);
                values[name] = zero;
                complete = false;
                continue;
            }
            var value = Value(field, type.Bind(analysis), analysis, readCases);
            if (value is null) return (null, false);
            values[name] = value;
        }
        return (values, complete);
    }

    private static object? Value(WitnessModel witness, BoundType? type, ModuleAnalysis analysis, bool readCases)
    {
        if (type is null || analysis.ResolveBaseType(type) is not { } resolved)
            return null;
        if (analysis.DeclarationOf(resolved.Base) is { } found
            && HirBinder.BindOver(found.Module, analysis.InModule(found.Module)).Node(found.Declaration) is BoundRecordDecl record)
        {
            if (witness.Kind != WitnessKind.Shape || witness.Fields is null) return null;
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var field in record.Fields)
            {
                if (!witness.Fields.TryGetValue(field.Name, out var read)) return null;
                if (Value(read, analysis.MemberTypeOf(resolved.Base, field.Name), analysis, readCases) is not { } value) return null;
                values[field.Name] = value;
            }
            return new ConjectureSampler.RecordValue(record.Name, values, ConjectureSampler.EqualityFieldsOf(record));
        }
        if (readCases && witness.Elements is null
            && witness.Kind is WitnessKind.Primitive or WitnessKind.Variant
            && (witness.VariantName ?? witness.PrimitiveValue) is { } member
            && analysis.ResolvedDeclarationOf(resolved.Base) is { } owner)
        {
            var scope = analysis.InModule(owner.Module);
            var declaration = HirBinder.BindOver(owner.Module, scope).Node(owner.Declaration);
            var count = witness.Fields?.Count ?? 0;
            if (declaration is BoundEnumDecl enumeration && count == 0 && enumeration.Members.Any(m => m.Name == member))
                return new ConjectureSampler.VariantValue(enumeration.Name, member);
            if (declaration is not BoundUnionDecl union || union.Variants.FirstOrDefault(v => v.Name == member) is not { } variant
                || variant.Fields.Length != count) return null;
            var payload = new object[count];
            for (var i = 0; i < count; i++)
            {
                var field = variant.Fields[i];
                if (!witness.Fields!.TryGetValue(field.Name, out var item)
                    || Value(item, field.Type.Type, scope, readCases) is not { } value) return null;
                payload[i] = value;
            }
            return new ConjectureSampler.VariantValue(union.Name, member, count == 0 ? null : payload);
        }
        return witness.Kind == WitnessKind.Primitive && resolved.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? Read(witness.PrimitiveValue, builtIn.Name)
            : null;
    }

    internal static string Describe(BoundFunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<string, object> arguments) =>
        string.Join(", ", NamedValues(function, analysis, arguments).Select(value => $"{value.Name} = {value.Display}"));

    /// <summary>Whether each <c>Decimal</c> and <c>Rational</c> that <paramref name="witness"/> names is a value of its
    /// type: Z3 solves over the real numbers, and an input between two decimals shows nothing.</summary>
    internal static bool ReadsFractions(BoundFunctionDecl function, ModuleAnalysis analysis, WitnessModel? witness)
    {
        return witness?.Fields is { } fields && !fields.ContainsKey("…") && function.Parameters.All(parameter =>
            Reads(ScopeType.Of(parameter.Type).Bind(analysis), fields.GetValueOrDefault(parameter.Name)));

        bool Reads(BoundType? type, WitnessModel? value)
        {
            if (value is null) return true;
            if (type is null || analysis.ResolveBaseType(type) is not { } resolved) return false;
            if (resolved.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Decimal" or "Rational" } fraction)
                return value.Kind == WitnessKind.Primitive && Read(value.PrimitiveValue, fraction.Name) is not null;
            if (analysis.DeclarationOf(resolved.Base) is { Declaration: RecordDeclarationSyntax record })
                return record.Fields.All(field => field.Name is { } name
                    && Reads(analysis.MemberTypeOf(resolved.Base, name), value.Fields?.GetValueOrDefault(name)));
            return !ConjectureSampler.UsesFractional(ScopeType.Of(type), analysis);
        }
    }

    /// <summary>The parts of <paramref name="witness"/> that Z3 names a value for, where no run can build the whole
    /// input. Null when it names none.</summary>
    internal static string? Describe(BoundFunctionDecl function, ModuleAnalysis analysis, WitnessModel? witness)
    {
        var parts = function.Parameters
            .Select(parameter => (parameter.Name, Text: witness?.Fields?.TryGetValue(parameter.Name, out var value) == true
                ? Text(ScopeType.Of(parameter.Type).Bind(analysis), value) : null))
            .Where(part => part.Text is not null)
            .Select(part => $"{(part.Name == "__fact" ? "fact" : part.Name)} = {part.Text}").ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);

        string? Text(BoundType? type, WitnessModel value)
        {
            var written = type is null ? null : analysis.ResolveBaseType(type)?.Base;
            if (value.Kind == WitnessKind.Primitive)
                return written?.Identity is BoundTypeIdentity.BuiltIn builtIn && Read(value.PrimitiveValue, builtIn.Name) is { } read
                    ? Display(read) : SmtEncoder.Readable(value.PrimitiveValue);
            var fields = (value.Fields ?? new Dictionary<string, WitnessModel>())
                .Select(field => (field.Key, Text: Text(written is null ? null : analysis.MemberTypeOf(written, field.Key), field.Value))).Where(field => field.Text is not null)
                .Select(field => $"{field.Key}: {field.Text}").ToList();
            return fields.Count == 0 ? value.VariantName : $"{value.VariantName} {{ {string.Join(", ", fields)} }}".TrimStart();
        }
    }

    internal static IReadOnlyList<EquivalenceNamedValue> NamedValues(
        BoundFunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<string, object> arguments) =>
        NamedValues(ConjectureSampler.InputsOf(function).Where(input => !input.Capability || arguments.ContainsKey(input.Name))
            .Select(input => input.Name), arguments);

    private static EquivalenceNamedValue[] NamedValues(
        IEnumerable<string> parameterNames, IReadOnlyDictionary<string, object> arguments) =>
        parameterNames.Select(name =>
        {
            if (!arguments.TryGetValue(name, out var value))
                return new EquivalenceNamedValue(name, "<missing value>");
            return new EquivalenceNamedValue(name, Display(value));
        }).ToArray();

    internal static string Observed(
        ConjectureSampler.SubjectOutcome outcome, RejectionKind? kind, string? aliasOwner) => outcome.Kind switch
    {
        ConjectureSampler.SubjectOutcomeKind.Returned => "returns " + Display(outcome.Value),
        ConjectureSampler.SubjectOutcomeKind.Rejected when outcome.Value is ConjectureSampler.VariantValue rejected =>
            "rejects with " + Rejection(rejected, kind, aliasOwner),
        ConjectureSampler.SubjectOutcomeKind.Faulted => "faults with " + Display(outcome.Value),
        _ => "has an unknown outcome " + Display(outcome.Value),
    };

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
            (field.Name, Text: Literal(rejected.Payload[index], analysis.BindType(field.Type), analysis))).ToArray();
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

    /// <summary>The plainest value of a built-in type, for an input that no solver value fixes.</summary>
    internal static object? Zero(string baseType) =>
        baseType switch
        {
            var whole when WholeNumbers.Contains(whole) => BigInteger.Zero,
            "Decimal" => 0m,
            "Rational" => default(Trulic.Runtime.Rational),
            "Boolean" => false,
            "String" => "",
            "Option" => Option.None<object?>(),
            "List" => Array.Empty<object>(),
            "Map" => new ConjectureSampler.MapValue([]),
            var name => HostScalar.Named(name)?.Values[0],
        };

    internal static object? Read(string? text, string baseType)
    {
        if (text is null) return null;
        if (baseType == "Boolean")
            return text.Trim() switch { "true" => true, "false" => false, _ => null };
        if (baseType == "String") return ReadString(text.Trim());
        if (SmtTypeMapping.IsTimelineName(baseType) && text.StartsWith('"'))
            return HostScalar.Named(baseType)!.TryRead(text.Trim('"'));
        if (!TryReadRational(text, out var numerator, out var denominator)) return null;
        if (WholeNumbers.Contains(baseType))
            return denominator.IsOne ? numerator : null;
        if (SmtTypeMapping.IsTimelineName(baseType))
            return denominator.IsOne ? SmtTimeLiteral.ValueOf(baseType, numerator) : null;
        if (baseType == "Rational") return new Trulic.Runtime.Rational(numerator, denominator);
        return baseType == "Decimal" ? ToDecimal(numerator, denominator) : null;
    }

    internal static string? Literal(object value, BoundTypeRef type, ModuleAnalysis analysis) =>
        Literal(value, type.Type ?? type.Bind(analysis), analysis);

    internal static string? Literal(object value, BoundType? type, ModuleAnalysis analysis)
    {
        if (type is null || analysis.ResolveBaseType(type) is not { } resolved)
            return null;
        if (value is ConjectureSampler.VariantValue { Payload: null or { Count: 0 } } variant
            && SourceTypeSpelling(resolved.Base, analysis) is { } variantOwner
            && analysis.EffectiveVariantsOf(resolved.Base.Name.Head)?.Any(member => member.Name == variant.Variant) == true)
            return variantOwner + "." + variant.Variant;
        if (value is IEnumerable<object> list && resolved.Base.TypeArguments.Count == 1
            && resolved.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "List" })
        {
            var items = list.Select(item => Literal(item, resolved.Base.TypeArguments[0], analysis)).ToArray();
            return items.Any(item => item is null) ? null : "[" + string.Join(", ", items) + "]";
        }
        if (HostScalar.Of(value) is { } scalar) return scalar.Literal(value);
        if (value is Option<object?> option && resolved.Base.TypeArguments is [var held])
            return option.IsNone ? "None" : Literal(option.Value!, held, analysis) is { } some ? $"Some({some})" : null;
        if (value is ConjectureSampler.MapValue map && resolved.Base.TypeArguments is [var keyType, var entryType])
        {
            var entries = map.Entries.Select(pair => Literal(pair.Key, keyType, analysis) is { } key
                && Literal(pair.Value!, entryType, analysis) is { } entry ? $"{key}: {entry}" : null).ToArray();
            return entries.Contains(null) || TypeSpelling(keyType, analysis) is not { } keys || TypeSpelling(entryType, analysis) is not { } values
                ? null : $"Map<{keys}, {values}> {{ {string.Join(", ", entries)} }}";
        }
        if (value is ConjectureSampler.VariantValue { Payload: { } payload } @case
            && analysis.DeclarationOf(resolved.Base) is { } declaration && SourceTypeSpelling(resolved.Base, analysis) is { } union)
        {
            if (CheckCarriers.CasesOf(resolved.Base, declaration, analysis).FirstOrDefault(each => each.Name == @case.Variant) is not { } shape
                || shape.Payload.Count != payload.Count) return null;
            var written = shape.Payload.Select((field, i) => (field.Member, Text: Literal(payload[i], field.Type, analysis))).ToArray();
            return written.Any(field => field.Text is null) ? null
                : shape.TypeCase && SelectsCase(shape.Payload[0].Type, analysis) ? written[0].Text
                : written is [var only] ? $"{union}.{@case.Variant}({only.Text})"
                : $"{union}.{@case.Variant} {{ {string.Join(", ", written.Select(field => $"{field.Member}: {field.Text}"))} }}";
        }
        if (value is not ConjectureSampler.RecordValue record)
            return Literal(value, resolved.Base.Identity switch
            {
                BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
                BoundTypeIdentity.Declared declared => declared.Name,
                _ => resolved.Base.Name.Head,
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

    /// <summary>The <c>{ … }</c> that states each field of a record that holds an entity, for a row's <c>is</c>: a row's
    /// <c>==</c> reads only the identity of an entity (§3.7.5). Null for another value.</summary>
    internal static string? Pattern(object value, BoundType? type, ModuleAnalysis analysis)
    {
        if (value is not ConjectureSampler.RecordValue record || !LeavesOut(record)) return null;
        var items = Items(record, type, "").ToList();
        return items.Contains(null) ? null : $"{{ {string.Join(", ", items)} }}";

        IEnumerable<string?> Items(ConjectureSampler.RecordValue record, BoundType? type, string path) =>
            type is null || analysis.ResolveBaseType(type) is not { } resolved ? [null] : record.Fields.SelectMany(field =>
            {
                var held = analysis.MemberTypeOf(resolved.Base, field.Key);
                return field.Value is ConjectureSampler.RecordValue inner && LeavesOut(inner) ? Items(inner, held, $"{path}{field.Key}.")
                    : [Literal(field.Value, held, analysis) is { } text ? $"{path}{field.Key}: {text}" : null];
            });

        static bool LeavesOut(ConjectureSampler.RecordValue record) =>
            record.EqualityFields?.Count < record.Fields.Count
            || record.Fields.Values.OfType<ConjectureSampler.RecordValue>().Any(LeavesOut);
    }

    // A bare number or text has a built-in type, so a case of another scalar type needs its name.
    private static bool SelectsCase(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" or "String" or "Boolean" }
        || type.Identity is not BoundTypeIdentity.BuiltIn && analysis.ResolveBaseType(type) is { AliasHops: 0 };

    private static string? TypeSpelling(BoundType type, ModuleAnalysis analysis)
    {
        var head = type.Identity is BoundTypeIdentity.BuiltIn builtin ? builtin.Name : SourceTypeSpelling(type, analysis);
        var arguments = type.TypeArguments.Select(argument => TypeSpelling(argument, analysis)).ToArray();
        return head is null || arguments.Contains(null) ? null
            : arguments.Length == 0 ? head : $"{head}<{string.Join(", ", arguments)}>";
    }

    private static string? SourceTypeSpelling(BoundType type, ModuleAnalysis analysis)
    {
        if (type.Identity is not BoundTypeIdentity.Declared declared)
            return null;

        IEnumerable<string> Candidates()
        {
            yield return declared.Name;
            if (analysis.Module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
            {
                foreach (var import in syntax.Imports.Where(import =>
                             string.Equals(import.ModulePath, declared.ModuleName, StringComparison.Ordinal)))
                {
                    foreach (var qualifier in ImportBindings.QualifiersOf(import))
                        yield return qualifier + "." + declared.Name;
                }
            }
            yield return declared.ModuleName + "." + declared.Name;
        }

        return Candidates().Distinct(StringComparer.Ordinal).FirstOrDefault(candidate =>
            analysis.ConstructType(candidate, type.Location)?.Identity == declared);
    }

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

    internal static string? ReadString(string text)
    {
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
