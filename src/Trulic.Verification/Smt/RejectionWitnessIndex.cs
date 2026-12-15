using System;
using System.Collections.Generic;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class RejectionWitnessIndex
{
    public static IReadOnlySet<string> Build(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<VerificationResult> executedResults)
    {
        var passed = PassedSet(executedResults);
        if (passed.Count == 0)
            return new HashSet<string>(StringComparer.Ordinal);

        var bound = new List<BoundModule>(modules.Count);
        foreach (var module in modules)
            if (HasPassedTarget(passed, module.Name))
                bound.Add(EngineModules.Bind(module, modules));
        return Build(bound, passed);
    }

    internal static IReadOnlySet<string> Build(
        IReadOnlyList<BoundModule> modules,
        IReadOnlyList<VerificationResult> executedResults) =>
        Build(modules, PassedSet(executedResults));

    private static HashSet<(string Target, string Entry)> PassedSet(
        IReadOnlyList<VerificationResult> executedResults)
    {
        var passed = new HashSet<(string Target, string Entry)>();
        foreach (var r in executedResults)
        {
            if (r.State != VerificationState.Verified) continue;
            if (r.Claim != ModuleVcClaim.None) continue;
            passed.Add((r.TargetFunction, r.EntryName));
        }
        return passed;
    }

    private static bool HasPassedTarget(HashSet<(string Target, string Entry)> passed, string moduleName)
    {
        foreach (var (target, _) in passed)
            if (target.Length > moduleName.Length
                && target[moduleName.Length] == '.'
                && target.StartsWith(moduleName, StringComparison.Ordinal))
                return true;
        return false;
    }

    private static HashSet<string> Build(
        IReadOnlyList<BoundModule> modules,
        HashSet<(string Target, string Entry)> passed)
    {
        var witnessed = new HashSet<string>(StringComparer.Ordinal);
        if (passed.Count == 0) return witnessed;

        foreach (var hir in modules)
        {
            foreach (var decl in hir.Declarations)
            {
                if (decl is not BoundFunctionDecl { Rejects.Length: > 0 } fn) continue;
                var target = $"{hir.Name}.{fn.Name}";
                var constructions = RejectionConstructions.For(fn, hir.Analysis.RejectionScope, hir);

                foreach (var block in fn.Verify)
                {
                    for (int i = 0; i < block.Rows.Length; i++)
                    {
                        var rej = block.Rows[i].Expectation.Rejects;
                        if (rej is null) continue;
                        var entryName = VerifyEntryNaming.EntryName(
                            fn.Name, block.Name, i, block.Rows.Length);
                        if (passed.Contains((target, entryName))
                            && constructions.RowIdentityOf(rej) is { } identity)
                            witnessed.Add(Key(target, identity));
                    }
                }
            }
        }
        return witnessed;
    }

    public static string Key(string target, string identity) => $"{target}::{identity}";
}
