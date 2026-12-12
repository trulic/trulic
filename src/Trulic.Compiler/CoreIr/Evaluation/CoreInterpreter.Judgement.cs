using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>A check a judged value fails: the declaration that owns it, by name, and the clause.</summary>
internal sealed record CoreFailedCheck(string Owner, CheckClause Check);

/// <summary>The judgements the build makes before any row runs (<see cref="CoreJudge"/>): a closed value, and the
/// first check of a declared type such a value fails.</summary>
internal sealed partial class CoreInterpreter
{
    /// <summary>The value <paramref name="value"/> holds with nothing in scope: a read of a local, <c>self</c> or a
    /// capability refuses, and so does a call when the program holds no function.</summary>
    internal object? Closed(CoreExpr value, CoreProgramModule module) => Eval(value, new Frame(module, 1));

    /// <summary>The first check that <paramref name="value"/>, a value of the root base, fails on its way into
    /// <paramref name="aliasType"/>: each alias of the path checks it, the innermost first, as a landing does. Null
    /// when every check holds; <paramref name="landed"/> is then the value of the alias.</summary>
    internal CoreFailedCheck? FirstFailedAliasCheck(BoundType aliasType, object? value, CoreNode at, out object? landed)
    {
        var alias = AliasOf(aliasType, at);
        var baseType = alias.Core.Base ?? throw Refuse(at, $"the alias {alias.Key} has no base type");
        object? inner;
        if (Resolve(baseType, alias.Module.Analysis) is { AliasHops: > 0 })
        {
            if (FirstFailedAliasCheck(baseType, value, at, out inner) is { } inBase)
            {
                landed = null;
                return inBase;
            }
        }
        else
        {
            inner = Settle(value, baseType, alias.Module.Analysis);
        }
        for (var i = 0; i < alias.Core.Checks.Length; i++)
        {
            if (AliasCheckHolds(alias, i, inner))
                continue;
            landed = null;
            return new CoreFailedCheck(alias.Core.Name, alias.Syntax.Checks[i]);
        }
        landed = NewAlias(alias, inner);
        return null;
    }

    /// <summary>The first check of the record <paramref name="type"/> that the fields <paramref name="known"/> gives
    /// fail, or null when every check holds. A check that reads a field <paramref name="known"/> does not give refuses.
    /// Each known value lands in its field's type first; one that fails there refuses, as its own landing is judged
    /// apart.</summary>
    internal CoreFailedCheck? FirstFailedRecordCheck(
        BoundType type, IReadOnlyDictionary<string, object?> known, CoreProgramModule module, CoreNode at)
    {
        var info = RecordOf(type, module.Analysis, at);
        var values = new object?[info.FieldNames.Count];
        var given = new bool[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            if (!known.TryGetValue(info.FieldNames[i], out var value))
                continue;
            var (fieldType, fieldAnalysis) = FieldTypeOf(info, type, i, module.Analysis);
            if (fieldType is not null && Resolve(fieldType, fieldAnalysis) is { AliasHops: > 0 } && value is not EvaluatedAlias)
            {
                if (FirstFailedAliasCheck(fieldType, value, at, out value) is not null)
                    throw Refuse(at, $"the field {info.FieldNames[i]} fails its own type");
            }
            values[i] = Settle(value, fieldType, fieldAnalysis);
            given[i] = true;
        }
        var names = info.FieldNames.ToList();
        for (var i = 0; i < info.Core.Checks.Length; i++)
        {
            var frame = new Frame(info.Module, CoreProgram.FrameSizeOf(info.Core.Locals))
            {
                BranchTarget = info.CheckTarget,
                SelfField = name => names.IndexOf(name) is >= 0 and var index && given[index]
                    ? values[index]
                    : throw Refuse(at, $"a check of {info.Key} reads {name}, which the build does not know"),
            };
            if (!RunCheck(info.CheckTarget, i, info.Core.Checks[i], frame))
                return new CoreFailedCheck(info.Core.Name, info.Checks[i]);
        }
        return null;
    }
}
