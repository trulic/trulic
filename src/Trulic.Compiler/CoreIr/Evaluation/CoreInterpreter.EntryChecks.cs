using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Lowering;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>The public entry of an entry-checked function, as the emitted wrapper runs it (§3.6): every check a
/// parameter's value holds, at any depth, runs again before the body, and a failed check the function's channels take
/// returns as its rejection.</summary>
internal sealed partial class CoreInterpreter
{
    private object? InvokeCheckedEntry(
        CoreProgramFunction function, object?[] arguments, IReadOnlyDictionary<string, object?>? capabilities)
    {
        var analysis = function.Module.Analysis;
        var parameters = function.Declared.Parameters;
        if (parameters.Length != arguments.Length)
            throw Refuse(function.Core, $"the entry of {function.Target} is called with {arguments.Length} arguments");
        try
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].Type.Type is { } type && CarriesChecks(type, analysis))
                    WalkChecks(type, arguments[i], analysis, function.Core);
            }
        }
        catch (Exception failed) when (RejectionOf(failed) is { } kind
            && function.Channels is { Kinds.Count: > 0 } channels
            && Accepts(channels.Kinds, kind))
        {
            return Result.Error<object?, object?>(function.RejectsUnion ? IntoRejectionUnion(kind, function) : kind);
        }
        return InvokeBody(function, arguments, capabilities);
    }

    private static object? RejectionOf(Exception failed) => failed switch
    {
        RecordValidationException record => record.Rejection,
        AliasValidationException alias => alias.Rejection,
        _ => null,
    };

    private static bool CarriesChecks(BoundType type, ModuleAnalysis analysis) =>
        CheckCarriers.Carries(type, analysis, typeParametersCarry: false, new HashSet<string>(StringComparer.Ordinal));

    private sealed record CheckInput(BoundType Type, object? Value, ModuleAnalysis Analysis);

    /// <summary>Runs every check <paramref name="value"/> holds as a <paramref name="type"/>, in the order the emitted
    /// walk and each declaration's <c>__Verify</c> run them; the first that fails throws.</summary>
    private void WalkChecks(BoundType type, object? value, ModuleAnalysis analysis, CoreNode at) =>
        TrulicTree.Walk(new CheckInput(type, value, analysis), node => CheckChildren(node, at));

    private IEnumerable<CheckInput> CheckChildren(CheckInput node, CoreNode at)
    {
        var (type, value, analysis) = node;
        if (!CarriesChecks(type, analysis) || OpaqueValue.Beneath(value))
            yield break;
        _budget.Step();
        switch (type.Identity)
        {
            case BoundTypeIdentity.TypeParameter:
                throw Refuse(at, $"a check walk over the type parameter {type.Name.Head}");
            case BoundTypeIdentity.BuiltIn { Name: "Option" } when type.TypeArguments.Count == 1:
                if (value is Option<object?> { IsSome: true } some)
                    yield return new(type.TypeArguments[0], some.Value, analysis);
                yield break;
            case BoundTypeIdentity.BuiltIn { Name: "Result" } when type.TypeArguments.Count == 2:
                if (value is not Result<object?, object?> result)
                    throw Refuse(at, $"a check walk over a {type.Name.Head} that holds no result");
                if (result.IsOk)
                    yield return new(type.TypeArguments[0], result.Value, analysis);
                else
                    yield return new(type.TypeArguments[1], result.Error, analysis);
                yield break;
            case BoundTypeIdentity.BuiltIn { Name: MapEntry.TypeName } when type.TypeArguments.Count == 2:
                if (value is not KeyValuePair<object, object?> pair)
                    throw Refuse(at, "a map entry without a key and value");
                yield return new(type.TypeArguments[0], pair.Key, analysis);
                yield return new(type.TypeArguments[1], pair.Value, analysis);
                yield break;
            case BoundTypeIdentity.BuiltIn { Name: "Map" } when type.TypeArguments.Count == 2:
                if (value is not TrulicMap<object, object?> map)
                    throw Refuse(at, $"a check walk over a {type.Name.Head} that holds no map");
                foreach (var entry in map)
                {
                    yield return new(type.TypeArguments[0], entry.Key, analysis);
                    yield return new(type.TypeArguments[1], entry.Value, analysis);
                }
                yield break;
            case BoundTypeIdentity.BuiltIn when type.TypeArguments.Count == 1:
                if (value is not System.Collections.IEnumerable items)
                    throw Refuse(at, $"a check walk over a {type.Name.Head} that holds no items");
                foreach (var item in items)
                    yield return new(type.TypeArguments[0], item, analysis);
                yield break;
            case BoundTypeIdentity.BuiltIn:
                yield break;
            case BoundTypeIdentity.Case:
                if (analysis.UnionOfCase(type) is { } union)
                    yield return new(union, value, analysis);
                yield break;
        }

        if (analysis.ResolveBaseType(type) is { AliasHops: > 0 } aliased)
        {
            var alias = AliasOf(type, at);
            if (value is not EvaluatedAlias held)
                throw Refuse(at, $"a check walk over {alias.Key} that holds no alias value");
            yield return new(aliased.AliasPath[1], held.Value, alias.Module.Analysis);
            for (var i = 0; i < alias.Core.Checks.Length; i++)
                if (!AliasCheckHolds(alias, i, held.Value))
                    throw AliasFailure(alias, i, held.Value, at);
            yield break;
        }
        var children = analysis.DeclarationOf(type) switch
        {
            { IsRecord: true } => WalkRecord(type, value, analysis, at),
            { Kind: TypeDeclarationKind.Union } union => WalkUnion(type, union, value, analysis, at),
            _ => throw Refuse(at, $"a check walk over {type.Name.Head}"),
        };
        foreach (var child in children) yield return child;
    }

    /// <summary>A record's <c>__Verify</c>: its own checks again, then each field.</summary>
    private IEnumerable<CheckInput> WalkRecord(BoundType type, object? value, ModuleAnalysis analysis, CoreNode at)
    {
        if (value is null)
            yield break;
        var info = RecordOf(type, analysis, at);
        if (value is not EvaluatedRecord record)
            throw Refuse(at, $"a check walk over {info.Key} that holds no record");
        if (info.Core.Checks.Length > 0)
            Guard(info, record.Values);
        var fields = info.FieldNames.ToList();
        for (var i = 0; i < fields.Count; i++)
        {
            if (info.Module.Analysis.MemberTypeOf(type, fields[i]) is { } fieldType)
                yield return new(fieldType, record.Values[i], info.Module.Analysis);
        }
    }

    /// <summary>A union's <c>__Verify</c>: the payload of the case the value holds.</summary>
    private static IEnumerable<CheckInput> WalkUnion(BoundType type, BoundTypeDeclaration union, object? value, ModuleAnalysis analysis, CoreNode at)
    {
        // A union with type cases holds each value, named cases too, in its wrapper.
        BoundType? heldType = null;
        if (value is EvaluatedTypeUnion wrapped)
            (value, heldType) = (wrapped.Value, wrapped.CaseType);
        foreach (var @case in CheckCarriers.CasesOf(type, union, analysis))
        {
            if (@case.TypeCase)
            {
                if (HeldIs(value, heldType, @case.Payload[0].Type, analysis, at))
                {
                    yield return new(@case.Payload[0].Type, value, analysis);
                    yield break;
                }
                continue;
            }
            if (value is not EvaluatedCase held || !string.Equals(held.CaseName, @case.Name, StringComparison.Ordinal))
                continue;
            foreach (var (member, payloadType) in @case.Payload)
                yield return new(payloadType, member is null ? held : held.Field(member), analysis);
            yield break;
        }
    }
}
