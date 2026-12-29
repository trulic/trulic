using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Runtime;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>A check a judged value fails: the declaration that owns it, by name, and the clause.</summary>
internal sealed record CoreFailedCheck(string Owner, BoundCheck Check);

/// <summary>The judgements the build makes before any row runs (<see cref="CoreJudge"/>): a closed value, and the
/// first check of a declared type such a value fails.</summary>
internal sealed partial class CoreInterpreter
{
    /// <summary>The value <paramref name="value"/> holds with nothing in scope: a read of a local, <c>self</c> or a
    /// capability refuses, and so does a call when the program holds no function.</summary>
    internal object? Closed(CoreExpr value, CoreProgramModule module) => Eval(value, new Frame(module, 1));

    /// <summary>The first check that <paramref name="value"/>, a value of the slot before its landing, fails as it
    /// lands in <paramref name="aliasType"/>; null when every check holds. The value lands as a cast to the alias lands
    /// it at run time, each alias of the path in turn.</summary>
    internal CoreFailedCheck? FirstFailedAliasCheck(BoundType aliasType, object? value, CoreProgramModule module, CoreNode at)
    {
        var previous = _observer;
        var failures = new FirstValueCheckFailure();
        _observer = failures;
        try
        {
            CastToAlias(aliasType, value, new Frame(module, 1), at);
            return null;
        }
        catch (AliasValidationException) when (failures.First is { } failed)
        {
            return new CoreFailedCheck(failed.Type.Name, failed.Check);
        }
        finally
        {
            _observer = previous;
        }
    }

    private sealed class FirstValueCheckFailure : ICoreRunObserver
    {
        public CoreValueCheckFailure? First { get; private set; }

        public void FunctionCheckFailed(CoreProgramFunction function, int clause, System.Func<object?> rejection)
        {
        }

        public void ValueCheckFailed(CoreValueCheckFailure failure) => First ??= failure;

        public void ValueCheckCarried(System.Exception thrown)
        {
        }
    }

    /// <summary>The first check of the record <paramref name="type"/> that the fields <paramref name="known"/> gives
    /// fail, or null when every check holds. Each known value is the value its field's slot holds. A check that reads a
    /// field <paramref name="known"/> does not give refuses.</summary>
    internal CoreFailedCheck? FirstFailedRecordCheck(
        BoundType type, IReadOnlyDictionary<string, object?> known, CoreProgramModule module, CoreNode at, int? only = null)
    {
        var info = RecordOf(type, module.Analysis, at);
        var values = new object?[info.FieldNames.Count];
        var given = new bool[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            if (!known.TryGetValue(info.FieldNames[i], out var value))
                continue;
            var (fieldType, fieldAnalysis) = FieldTypeOf(info, type, i, module.Analysis);
            values[i] = Settle(value, fieldType, fieldAnalysis);
            given[i] = true;
        }
        var names = info.FieldNames.ToList();
        var end = only + 1 ?? info.Core.Checks.Length;
        for (var i = only ?? 0; i < end; i++)
        {
            var frame = new Frame(info.Module, CoreProgram.FrameSizeOf(info.Core.Locals))
            {
                BranchTarget = info.CheckTarget,
                SelfField = name => names.IndexOf(name) is >= 0 and var index && given[index]
                    ? values[index]
                    : throw Refuse(at, $"a check of {info.Key} reads {name}, which the build does not know"),
            };
            if (!RunCheck(info.CheckTarget, i, info.Core.Checks[i], frame))
                return new CoreFailedCheck(info.Core.Name, info.Declared.Checks[i]);
        }
        return null;
    }
}
