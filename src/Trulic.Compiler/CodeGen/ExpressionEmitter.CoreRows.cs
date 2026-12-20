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
        public Dictionary<string, string> Capabilities { get; } = new(StringComparer.Ordinal);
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

    internal void HoldCapability(string name, string local) =>
        (_row ?? throw new InvalidOperationException()).Capabilities.Add(name, local);

    private string RowCallValue(CoreCall call, BoundDeclarationSymbol target)
    {
        var function = FunctionOf(target);
        var arguments = CallArguments(call, System.Math.Min(function?.ParameterCount ?? call.Arguments.Length, call.Arguments.Length));
        string? collation = null;
        string? held = null;
        foreach (var (name, input) in call.Overrides())
        {
            var value = CapabilityArgument(name, input);
            if (name == "Collation")
            {
                collation = value;
                value = held = $"__collationArg{_rowCollations++}";
            }
            arguments.Add($"{CSharpSpelling.ToCamelCase(name)}: {value}");
        }
        foreach (var name in function?.Capabilities ?? [])
        {
            if (call.CapabilityLabels.Contains(name)) continue;
            var value = _row!.Capabilities.TryGetValue(name, out var local) ? local : ManifestSurface.CapabilityContextAccess(name);
            if (value is not null)
                arguments.Add($"{CSharpSpelling.ToCamelCase(name)}: {value}");
        }
        var written = $"{FunctionTarget(target.Module, target.Name)}({string.Join(", ", arguments)})";
        return collation is null ? written : $"{EmittedTypeNames.VerificationContext}.Disposing({collation}, {held} => {written})";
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
