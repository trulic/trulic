using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Mutation;

/// <summary>
/// Turns the input Z3 found for a disproved equivalence into the verify row
/// that kills the variant (#922): the input, and what the ORIGINAL function
/// does there, read by running it. A row is offered only when every value
/// has a literal form here (whole numbers, <c>Decimal</c>, <c>Boolean</c>);
/// otherwise the input is still named and the row is left to the author.
/// </summary>
internal static class EquivalenceWitness
{
    /// <summary>Base types whose values the row can spell, by the literal kind
    /// the interpreter carries for them.</summary>
    private static readonly HashSet<string> WholeNumbers = new(StringComparer.Ordinal) { "Integer", "Int64", "Int32" };

    /// <summary>
    /// The witness value of each parameter, as the interpreter carries it, or
    /// null when one cannot be read: its base type has no literal form here,
    /// or the model left it out while dropping bindings past its cap. A
    /// parameter the model leaves unconstrained takes its type's zero.
    /// </summary>
    public static IReadOnlyDictionary<string, object>? Arguments(
        FunctionDecl function, ModuleAnalysis analysis, WitnessModel? witness)
    {
        var fields = witness?.Fields ?? new Dictionary<string, WitnessModel>();
        var truncated = fields.ContainsKey("…");
        var arguments = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var parameter in function.Params)
        {
            var baseType = analysis.ResolveBaseTypeName(parameter.Type.Name);
            if (!fields.TryGetValue(parameter.Name, out var field))
            {
                if (truncated) return null;
                var zero = Zero(baseType);
                if (zero is null) return null;
                arguments[parameter.Name] = zero;
                continue;
            }
            var value = Read(field.PrimitiveValue, baseType);
            if (value is null) return null;
            arguments[parameter.Name] = value;
        }
        return arguments;
    }

    /// <summary>The witness as the message names it: <c>n = 10, m = 2</c>, in
    /// parameter order.</summary>
    public static string Describe(FunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<string, object> arguments) =>
        string.Join(", ", function.Params.Select(p =>
            $"{p.Name} = {Literal(arguments[p.Name], analysis.ResolveBaseTypeName(p.Type.Name))}"));

    /// <summary>
    /// The row stating what <paramref name="function"/> does on
    /// <paramref name="arguments"/>: <c>(20) == 5</c>, or
    /// <c>(0) rejects PickError.TooSmall</c> when a check rejects the input.
    /// Null when the interpreter cannot run it, when the result has no
    /// literal form here, or when the function takes a capability a row
    /// would have to supply.
    /// </summary>
    public static string? Row(
        FunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<string, object> arguments)
    {
        if (function.Capabilities.Count > 0) return null;
        var inputs = function.Params
            .Select(p => Literal(arguments[p.Name], analysis.ResolveBaseTypeName(p.Type.Name)))
            .ToList();
        if (inputs.Any(i => i is null)) return null;
        var tuple = "(" + string.Join(", ", inputs) + ")";
        return ConjectureSampler.EvaluateCall(function, analysis, arguments) switch
        {
            ConjectureSampler.CallOutcome.Returned returned
                when Literal(returned.Value, analysis.ResolveBaseTypeName(function.ReturnType.Name)) is { } output
                => $"{tuple} == {output}",
            ConjectureSampler.CallOutcome.Rejected rejected
                => $"{tuple} rejects {TrulicExpressionFormatter.Format(rejected.Check.RejectsExpr)}",
            _ => null,
        };
    }

    private static object? Zero(string baseType) => baseType switch
    {
        _ when WholeNumbers.Contains(baseType) => BigInteger.Zero,
        "Decimal" => 0m,
        "Boolean" => false,
        _ => null,
    };

    /// <summary>A model value, as Z3 prints it, read as the interpreter's
    /// value for <paramref name="baseType"/>.</summary>
    internal static object? Read(string? text, string baseType)
    {
        if (text is null) return null;
        if (baseType == "Boolean")
            return text.Trim() switch { "true" => true, "false" => false, _ => null };
        if (!TryReadRational(text, out var numerator, out var denominator)) return null;
        if (WholeNumbers.Contains(baseType))
            return denominator.IsOne ? numerator : null;
        if (baseType != "Decimal") return null;
        return ToDecimal(numerator, denominator);
    }

    /// <summary>The literal for a value: a whole number as written, a
    /// <c>Decimal</c> always with a point, a <c>Boolean</c> as its keyword.</summary>
    internal static string? Literal(object value, string baseType) => value switch
    {
        BigInteger whole when baseType == "Decimal" => whole.ToString(CultureInfo.InvariantCulture) + ".0",
        BigInteger whole => whole.ToString(CultureInfo.InvariantCulture),
        decimal fraction => DecimalLiteral(fraction),
        bool flag => flag ? "true" : "false",
        _ => null,
    };

    private static string DecimalLiteral(decimal value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) ? text : text + ".0";
    }

    private static decimal? ToDecimal(BigInteger numerator, BigInteger denominator)
    {
        // Only a denominator of twos and fives has a finite decimal expansion.
        var rest = denominator;
        while (rest % 2 == 0) rest /= 2;
        while (rest % 5 == 0) rest /= 5;
        if (!rest.IsOne) return null;
        try
        {
            var value = (decimal)numerator / (decimal)denominator;
            return (BigInteger)(value * (decimal)denominator) == numerator ? value : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a Z3 numeral: <c>5</c>, <c>1.5</c>, <c>(- 5)</c>, <c>(/ 1.0 2.0)</c>
    /// and <c>1/2</c>, nested as Z3 prints them.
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
