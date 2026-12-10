using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private sealed partial class Interpreter
    {
        private BoundConversionKind? ConversionFor(AstNode node)
        {
            if (_hir is null || _hir.Slotted(node) is not null) return _hir?.ConversionAt(node);
            var analysis = _hir.Analysis;
            var owner = analysis.ForeignCheckOwner(node);
            if (owner is null)
            {
                var executing = _frames.LastOrDefault(frame => frame is not null) ?? _enclosing;
                owner = analysis.BuiltOver.FirstOrDefault(module =>
                    module.Declarations.Any(declaration => ReferenceEquals(declaration, executing)));
            }
            if (owner is null || ReferenceEquals(owner, _hir.Syntax) || ReferenceEquals(owner, analysis.Module)) return null;
            var declaring = _hir.Declaring(owner);
            return declaring.Slotted(node) is not null
                ? declaring.ConversionAt(node)
                : throw new InterpreterUnknownException("a foreign expression has no recorded slot conversion");
        }
    }

    internal static object ConvertForSlot(BoundConversionKind? conversion, object value) => ConverterFor(conversion)(value);

    private static Func<object, object> ConverterFor(BoundConversionKind? conversion) => conversion switch
    {
        null => static value => value,
        BoundConversionKind.ToBase { Hops: >= 0 } or BoundConversionKind.ToAlias { Hops: >= 0 } => static value => value,
        BoundConversionKind.Widen { To: "Rational", From: "Integer" or "Decimal" } => static value => ToRational(value),
        BoundConversionKind.Widen { From: "Integer", To: "Decimal" } => static value => WidenInteger(value),
        BoundConversionKind.Path(var first, var then) => Compose(ConverterFor(first), ConverterFor(then)),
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
