using System;
using System.Collections.Generic;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    // Sound pre-falsifier for prove-only landing checks: if any concrete verify-row input satisfies all
    // parameter domain checks and function preconditions yet throws an unhandled owed landing in this body,
    // the landing VC cannot verify.
    internal static bool TryPreFalsifyLanding(
        FunctionDecl function,
        FunctionDecl verifySource,
        BoundModule hir,
        IReadOnlyList<(CheckedType Type, AstNode Node)> owedLandings)
    {
        if (function.Body is null
            || function.Kind == FunctionKind.Extern
            || function.Capabilities.Count > 0
            || verifySource.VerifyBlocks.Count == 0
            || owedLandings.Count == 0)
        {
            return false;
        }

        var modules = SampleProgram.ModulesFor(hir, function).ToList();
        var at = modules.FindIndex(module => string.Equals(module.Name, hir.Name, StringComparison.Ordinal));
        var declared = modules[at].Declarations.OfType<FunctionDecl>()
            .FirstOrDefault(each => string.Equals(each.Name, function.Name, StringComparison.Ordinal));
        if (declared is null || !ReferenceEquals(declared.VerifyBlocks, verifySource.VerifyBlocks))
        {
            var rowed = function with { VerifyBlocks = verifySource.VerifyBlocks };
            modules[at] = modules[at] with
            {
                Declarations = [.. modules[at].Declarations.Select(each => ReferenceEquals(each, declared) ? rowed : each)],
            };
        }
        var program = SampleProgram.Of(modules);
        if (program.Program.Function(hir.Name, function.Name) is not { } core)
            return false;

        foreach (var block in verifySource.VerifyBlocks)
        {
            foreach (var assertion in block.Assertions)
            {
                if (assertion.Inputs.Count != function.Params.Count)
                    continue;
                var run = new SampleRun(program, core.Target);
                if (run.Evaluator.VerifyRowAt(hir.Name, assertion.Location, assertion.End) is not { } row)
                    continue;
                if (run.Run(() => Falsifies(run, core, row)))
                    return true;
            }
        }
        return false;

        bool Falsifies(SampleRun run, CoreProgramFunction core, CoreVerifyRow row)
        {
            var arguments = new object?[core.Core.Parameters.Length];
            var filled = new bool[arguments.Length];
            try
            {
                foreach (var (slot, value) in run.Evaluator.RowInputs(hir.Name, row))
                {
                    var index = slot.Kind == BoundRowSlotKind.Parameter
                        ? core.Core.Parameters.IndexOf(core.Core.Parameters.FirstOrDefault(parameter => parameter.SourceName == slot.Name)!)
                        : -1;
                    if (index < 0 || filled[index])
                        return false;
                    arguments[index] = value;
                    filled[index] = true;
                }
            }
            catch (OperationCanceledException) { throw; }
#pragma warning disable CA1031 // An input the evaluator cannot build skips the row.
            catch (Exception)
#pragma warning restore CA1031
            {
                return false;
            }
            if (filled.Any(each => !each))
                return false;

            run.BeginRow();
            try
            {
                _ = run.Evaluator.CallBody(core, arguments);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception threw) when (run.LandingOf(threw) is { OutsideBodies: false, InEnclosingBody: true } landing)
            {
                var site = landing.Failure.Site?.Origin.Location;
                return owedLandings.Any(owed =>
                    string.Equals(owed.Type.Name, landing.Failure.Type.Name, StringComparison.Ordinal)
                    && owed.Type.Declaration.Location == landing.Failure.Type.Declaration.Location
                    && site is { } written && owed.Node.Location == written);
            }
#pragma warning disable CA1031 // Any other runtime outcome falls back to Z3.
            catch (Exception)
#pragma warning restore CA1031
            {
                return false;
            }
            return false;
        }
    }
}
