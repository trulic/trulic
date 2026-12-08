using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private sealed partial class Interpreter
    {
        private readonly Dictionary<ModuleDecl, ModuleAnalysis> _conversionAnalyses = new(ReferenceEqualityComparer.Instance);

        private Conversion? ConversionFor(AstNode node)
        {
            var recorded = _analysis?.Typed.RecordedConversionOf(node);
            if (recorded is not null || _analysis is null) return recorded;
            var owner = _analysis.ForeignCheckOwner(node);
            if (owner is null)
            {
                var executing = _frames.LastOrDefault(frame => frame is not null) ?? _enclosing;
                owner = _analysis.BuiltOver.FirstOrDefault(module =>
                    module.Declarations.Any(declaration => ReferenceEquals(declaration, executing)));
            }
            if (owner is null || ReferenceEquals(owner, _analysis.Module)) return recorded;
            if (_directCalls is not null && _directCalls.TryGetAnalysis(owner.Name) is { } directAnalysis)
                return directAnalysis.Typed.RecordedConversionOf(node);
            if (!_conversionAnalyses.TryGetValue(owner, out var analysis))
                _conversionAnalyses[owner] = analysis = ModuleAnalysis.Build(owner, _analysis.BuiltOver);
            return analysis.Typed.RecordedConversionOf(node)
                ?? throw new InterpreterUnknownException("a foreign expression has no recorded slot conversion");
        }
    }

    internal static object ConvertForSlot(Conversion? conversion, object value) => ConverterFor(conversion)(value);

    private static Func<object, object> ConverterFor(Conversion? conversion) => conversion switch
    {
        null or Conversion.None => static value => value,
        Conversion.ToBase { Hops: >= 0 } or Conversion.ToAlias { Hops: >= 0 } => static value => value,
        Conversion.Widen { To: "Rational", From: "Integer" or "Decimal" } => static value => ToRational(value),
        Conversion.Widen { From: "Integer", To: "Decimal" } => static value => WidenInteger(value),
        Conversion.Path(var first, var then) => Compose(ConverterFor(first), ConverterFor(then)),
        _ => throw new InterpreterUnknownException($"slot conversion `{conversion.GetType().Name}` is not interpreted"),
    };

    private static Func<object, object> Compose(Func<object, object> first, Func<object, object> then) =>
        value => then(first(value));

    private static decimal WidenInteger(object value)
    {
        if (value is decimal widened) return widened;
        if (value is not BigInteger integer)
            throw new InterpreterUnknownException("Integer-to-Decimal conversion has no Integer value");
        try { return (decimal)integer; }
        catch (OverflowException)
        {
            throw new InterpreterUnknownException("Integer-to-Decimal conversion is outside the interpreter's range");
        }
    }
}
