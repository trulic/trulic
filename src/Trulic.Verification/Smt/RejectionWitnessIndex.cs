using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Smt;

internal static class RejectionWitnessIndex
{
    public static IReadOnlySet<string> Build(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<VerificationResult> executedResults)
    {
        var passed = new HashSet<(string Target, string Entry)>();
        foreach (var r in executedResults)
        {
            if (r.State != VerificationState.Verified) continue;
            if (r.Claim != ModuleVcClaim.None) continue;
            passed.Add((r.TargetFunction, r.EntryName));
        }

        var witnessed = new HashSet<string>(StringComparer.Ordinal);
        if (passed.Count == 0) return witnessed;

        foreach (var module in modules)
        {
            RejectionScope? scope = null;
            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDecl fn || fn.Rejects is null) continue;
                var target = $"{module.Name}.{fn.Name}";
                scope ??= RejectionScope.For(module, modules);
                var constructions = RejectionConstructions.For(fn, scope.Value);

                foreach (var block in fn.VerifyBlocks)
                {
                    for (int i = 0; i < block.Assertions.Count; i++)
                    {
                        var rej = block.Assertions[i].Expected.RejectsValue;
                        if (rej is null) continue;
                        var entryName = VerifyEntryNaming.EntryName(
                            fn.Name, block.Name, i, block.Assertions.Count);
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
