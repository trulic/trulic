using System;
using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;

namespace Trulic.Compiler.Hir;

internal sealed partial class BoundModule
{
    private readonly object _constantGate = new();
    private CoreInterpreter? _constantEvaluator;

    /// <summary>The value the build establishes for the constant <paramref name="constant"/> that this module reads,
    /// computed by the evaluator <see cref="Analysis.ConstantAnalyzer"/> checks it with; false when the build cannot
    /// compute it.</summary>
    internal bool TryConstantValue(BoundDeclarationSymbol constant, out object? value)
    {
        lock (_constantGate)
        {
            try
            {
                _constantEvaluator ??= new CoreInterpreter(
                    CoreProgram.Build([this, .. Analysis.VisibleModules
                        .Where(module => !ReferenceEquals(module, Syntax))
                        .Select(Declaring)]),
                    new CoreEvaluationBudget(), CoreBranchSites.None());
                _constantEvaluator.Budget.Reset();
                value = _constantEvaluator.ConstantValue(constant.Module, constant.Name);
                return true;
            }
            catch (Exception failed) when (failed is not OperationCanceledException)
            {
                value = null;
                return false;
            }
        }
    }
}
