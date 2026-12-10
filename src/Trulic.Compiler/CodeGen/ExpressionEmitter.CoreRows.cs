using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the values of a verify row: <c>it</c> reads the row's subject, and a call passes each capability
/// it takes from the row's run unless the call states it.</summary>
internal sealed partial class ExpressionEmitSession
{
    private RowValues? _row;

    /// <summary>The number of collations the calls of the manifest's rows have opened.</summary>
    private int _rowCollations;

    /// <summary>The state of the row being written: the C# name of its subject.</summary>
    private sealed class RowValues(string? subject)
    {
        public string? Subject { get; set; } = subject;
    }

    /// <summary>Writes values as a row's until the result is disposed: <c>it</c> reads <paramref name="subject"/>.</summary>
    internal IDisposable WritingRow(string? subject = null)
    {
        var outer = _row;
        _row = new RowValues(subject);
        return new Restore(() => _row = outer);
    }

    /// <summary>Names the row's subject <paramref name="subject"/> until the result is disposed.</summary>
    internal IDisposable ReadingSubject(string subject)
    {
        var row = _row ?? throw new InvalidOperationException("a row's subject is named inside a row");
        var outer = row.Subject;
        row.Subject = subject;
        return new Restore(() => row.Subject = outer);
    }

    private string ItValue(CoreIt it)
    {
        if (it.Applied is BoundDeclarationSymbol applied)
            return $"{FunctionTarget(applied.Module, applied.Name)}({string.Join(", ", RowCapabilities(applied, []))})";
        return _row?.Subject ?? throw new InvalidOperationException("`it` is read outside a verify row");
    }

    /// <summary>A call written in a row: through the function's own entry, with each capability it takes stated or
    /// read from the run.</summary>
    private string RowCallValue(CoreCall call, BoundDeclarationSymbol target)
    {
        var parameters = FunctionDeclOf(target)?.Params.Count ?? call.Arguments.Length;
        var arguments = call.Arguments.Take(parameters).Select(Value).ToList();
        var stated = call.Arguments.Skip(parameters).ToList();
        var written = $"{FunctionTarget(target.Module, target.Name)}({string.Join(", ", arguments.Concat(RowCapabilities(target, stated, out var opened)))})";
        foreach (var (collation, name) in opened)
            written = $"{EmittedTypeNames.VerificationContext}.Disposing({collation}, {name} => {written})";
        return written;
    }

    private List<string> RowCapabilities(BoundDeclarationSymbol target, IReadOnlyList<CoreExpr> stated) =>
        RowCapabilities(target, stated, out _);

    /// <summary>The named capability arguments of a call of <paramref name="target"/>: each one <paramref name="stated"/>
    /// gives in order, a collation through a name of its own that <paramref name="opened"/> disposes around the call,
    /// and each other one from the run.</summary>
    private List<string> RowCapabilities(
        BoundDeclarationSymbol target, IReadOnlyList<CoreExpr> stated, out List<(string Collation, string Name)> opened)
    {
        opened = [];
        var capabilities = FunctionDeclOf(target)?.Capabilities ?? [];
        var arguments = new List<string>();
        for (var i = 0; i < capabilities.Count; i++)
        {
            var capability = Capabilities.Resolve(capabilities[i]) ?? capabilities[i];
            var name = CSharpSpelling.ToCamelCase(capability);
            if (i < stated.Count)
            {
                var value = CapabilityArgument(capability, stated[i]);
                if (string.Equals(capability, "Collation", StringComparison.Ordinal))
                {
                    var held = $"__collationArg{_rowCollations++}";
                    opened.Add((value, held));
                    value = held;
                }
                arguments.Add($"{name}: {value}");
            }
            else if (ManifestSurface.CapabilityContextAccess(capability) is { } run)
            {
                arguments.Add($"{name}: {run}");
            }
        }
        return arguments;
    }

    /// <summary>A capability a row states: a collation from the locale text it names, any other as its value.</summary>
    internal string CapabilityArgument(string capability, CoreExpr value) =>
        string.Equals(capability, "Collation", StringComparison.Ordinal)
        && _typeAnalysis?.BuiltInType("Collation", value.Origin.Location) is { } collation
        && BuiltInNameOf(value.Type) is not "Collation"
            ? $"{Spelled(collation)}.For({Value(value)})"
            : Value(value);

    /// <summary>A value entering an alias whose checks throw, split into the value below the alias layers it enters, the
    /// type there, and the casts that lift a value of that type into the alias.</summary>
    internal (string Raw, BoundType Below, Func<string, string> Lift)? AliasLift(CoreExpr value)
    {
        if (value is not CoreLanding { ContainerElements: false, Failure: not CoreCheckFailure.RejectsToCaller, Operand: CoreConversion conversion } landing
            || landing.Type is not { } alias || _typeAnalysis?.ResolveBaseType(alias) is not { } resolved
            || BelowAliasEntry(conversion.Operand, conversion.Operand.Type, conversion.Conversion, alias) is not { } entry)
            return null;
        var top = Math.Min(entry.Hops, resolved.AliasPath.Count - 1);
        return (entry.Value, resolved.AliasPath[top], raw =>
        {
            for (var i = top - 1; i >= 0; i--)
                raw = $"({Spelled(resolved.AliasPath[i])})({raw})";
            return raw;
        });
    }

    /// <summary><paramref name="value"/>, of <paramref name="type"/>, read below each alias layer of its type.</summary>
    internal string BelowAliases(string value, BoundType? type)
    {
        if (type is null || _typeAnalysis?.ResolveBaseType(type) is not { } resolved)
            return value;
        for (var i = 1; i < resolved.AliasPath.Count; i++)
            value = $"({Spelled(resolved.AliasPath[i])})({value})";
        return value;
    }

    /// <summary>The C# spelling of <paramref name="type"/>, or <c>var</c> when it is unknown.</summary>
    internal string TypeName(BoundType? type) => CoreTypeName(type);

    /// <summary>Writes each node of <paramref name="held"/> as the name it is held under until the result is
    /// disposed.</summary>
    internal IDisposable Holding(IEnumerable<(CoreExpr Node, string Name)> held)
    {
        var registered = new List<CoreExpr>();
        foreach (var (node, name) in held)
            Hold(node, name, registered);
        return new Restore(() => ReleaseCoreHoisted(registered));
    }
}
