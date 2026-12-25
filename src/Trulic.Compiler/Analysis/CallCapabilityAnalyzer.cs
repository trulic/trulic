using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class CallCapabilityAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, IReadOnlyList<ParsedModule> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        var index = -1;
        for (var i = 0; i < allModules.Count; i++)
            if (ReferenceEquals(allModules[i], module))
            {
                index = i;
                break;
            }
        var bound = index >= 0 ? HirBinder.Bind(allModules)[index] : HirBinder.Bind([module, .. allModules])[0];
        return Analyze(bound);
    }

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;

        foreach (var function in hir.TargetDeclarationsOf<BoundFunctionDecl>())
        {
            var held = function.Kind == FunctionKind.Contextual
                ? function.Capabilities
                : ImmutableArray<string>.Empty;

            if (function.Body is { } body)
                foreach (var call in Calls(body))
                    Check(function, function.Name, held, call, analysis, diagnostics);

            foreach (var check in function.Checks)
            {
                foreach (var call in Calls(check.Condition))
                    Check(function, function.Name, held, call, analysis, diagnostics);
                foreach (var call in Calls(check.Rejects))
                    Check(function, function.Name, held, call, analysis, diagnostics);
            }
        }

        foreach (var declaration in hir.TargetDeclarations)
        {
            var (kind, name, verifyBlocks, examples) = declaration switch
            {
                BoundFunctionDecl fn => ("function", fn.Name, fn.Verify, ImmutableArray<BoundExample>.Empty),
                BoundTypeAliasDecl alias => ("type", alias.Name, alias.Verify, ImmutableArray<BoundExample>.Empty),
                BoundRecordDecl record => (record is BoundEntityDecl ? "entity" : "shape", record.Name,
                    record.Transitions?.Verify ?? ImmutableArray<BoundVerify>.Empty, record.Examples),
                BoundUnionDecl union => ("union", union.Name,
                    union.Transitions?.Verify ?? ImmutableArray<BoundVerify>.Empty, ImmutableArray<BoundExample>.Empty),
                _ => default,
            };
            if (kind is null || name is null) continue;
            var held = declaration switch
            {
                BoundFunctionDecl fn => fn.Capabilities,
                BoundRecordDecl record => record.Transitions?.CapabilitiesInForce ?? [],
                BoundUnionDecl union => union.Transitions?.CapabilitiesInForce ?? [],
                _ => ImmutableArray<string>.Empty,
            };
            var isTransitionVerify = declaration is BoundRecordDecl or BoundUnionDecl;

            foreach (var verify in verifyBlocks)
            {
                foreach (var row in verify.Rows)
                {
                    for (var i = 0; i < row.Inputs.Length; i++)
                    {
                        var inputExpr = row.Inputs[i].Value;
                        var skipTopCall = isTransitionVerify && i == 0 && row.CalledTransition is not null;
                        CheckSpecRoot(inputExpr, skipTopCall, declaration, [], kind, name, analysis, diagnostics);
                    }
                    var query = row.ObservationIn(hir);
                    CheckExpectation(row.Expectation, query ?? declaration, query?.Capabilities ?? (row.IsFactSequence ? [] : held),
                        kind, name, analysis, diagnostics);
                }
            }

            foreach (var example in examples)
                foreach (var field in example.Fields)
                    foreach (var call in Calls(field.Value))
                        Check(declaration, name, ImmutableArray<string>.Empty, call, analysis, diagnostics, new FoldPosition(
                            $"An example of {kind} '{name}' calls",
                            "An example holds no capability.",
                            "Write the value the call returns, or call a function that requires no capability."));
        }

        foreach (var declaration in hir.TargetDeclarations)
        {
            var (kind, name, checks) = declaration switch
            {
                BoundTypeAliasDecl alias => ("type", alias.Name, alias.Checks),
                BoundRecordDecl record => (record is BoundEntityDecl ? "entity" : "shape", record.Name, record.Checks),
                _ => default,
            };
            if (kind is null || name is null || checks.Length == 0) continue;

            var position = new FoldPosition(
                $"A check of {kind} '{name}' calls",
                "A check holds no capability: it runs wherever a value of the type is built.",
                "Call a function that requires no capability, or check the value where the capability is held.");
            foreach (var check in checks)
            {
                foreach (var call in Calls(check.Condition))
                    Check(declaration, name, ImmutableArray<string>.Empty, call, analysis, diagnostics, position);
                foreach (var call in Calls(check.Rejects))
                    Check(declaration, name, ImmutableArray<string>.Empty, call, analysis, diagnostics, position);
            }
        }

        foreach (var declaration in hir.TargetDeclarations)
        {
            var (kind, name, transitions) = declaration switch
            {
                BoundRecordDecl record => (record is BoundEntityDecl ? "entity" : "shape", record.Name, record.Transitions),
                BoundUnionDecl union => ("union", union.Name, union.Transitions),
                _ => default,
            };
            if (kind is null || name is null || transitions is null) continue;

            var blockName = transitions.TargetField is { } governed ? $"{name}.{governed}" : name;
            var held = transitions.CapabilitiesInForce.Length > 0
                ? transitions.CapabilitiesInForce
                : transitions.Capabilities;

            if (transitions.InitRecord is { } initFields)
            {
                var initPos = new FoldPosition(
                    $"The `init` of {kind} '{name}' calls",
                    "The record seed holds no capability: `Initial` takes no argument.",
                    "Write the seed from values and functions that require no capability.");
                foreach (var field in initFields)
                    foreach (var call in Calls(field.Value))
                        Check(transitions, blockName, ImmutableArray<string>.Empty, call, analysis, diagnostics, initPos);
            }

            foreach (var entry in transitions.Entries)
            {
                if (entry.OtherwiseRejects is { } otherwise)
                    foreach (var call in Calls(otherwise))
                        Check(transitions, blockName, held, call, analysis, diagnostics);
                foreach (var arrow in entry.Arrows)
                    CheckArrow(transitions, blockName, held, arrow, analysis, diagnostics, position: null);
            }

            foreach (var lent in transitions.Lent)
            {
                if (lent.Clauses is { } clauses)
                    CheckArrow(transitions, blockName, held, clauses, analysis, diagnostics, position: null);
            }

            foreach (var group in transitions.Handles)
            {
                foreach (var fact in group.Facts)
                {
                    var factPos = new FoldPosition(
                        $"Fact '{fact.Name}' of {kind} '{name}' calls",
                        "A fact holds no capability: `Apply` and `Replay` take only the record and its facts.",
                        "Call a function that requires no capability; a fact reads its payload and the record.");
                    if (fact.OtherwiseRejects is { } otherwise)
                        foreach (var call in Calls(otherwise))
                            Check(transitions, blockName, ImmutableArray<string>.Empty, call, analysis, diagnostics, factPos);
                    foreach (var arrow in fact.Arrows)
                        CheckArrow(transitions, blockName, ImmutableArray<string>.Empty, arrow, analysis, diagnostics, factPos);
                }
            }
        }

        return diagnostics;
    }

    private static void CheckArrow(
        BoundTransitions transitions,
        string blockName,
        ImmutableArray<string> held,
        BoundTransitionArrow arrow,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        FoldPosition? position)
    {
        if (arrow.Guard is { } guard)
            foreach (var call in Calls(guard))
                Check(transitions, blockName, held, call, analysis, diagnostics, position);
        foreach (var check in arrow.Checks)
        {
            foreach (var call in Calls(check.Condition))
                Check(transitions, blockName, held, call, analysis, diagnostics, position);
            foreach (var call in Calls(check.Rejects))
                Check(transitions, blockName, held, call, analysis, diagnostics, position);
        }
        if (!arrow.Inherited && arrow.Target is { } target)
        {
            var unwrapped = HirBinder.Unwrap(target);
            foreach (var call in Calls(target))
            {
                if (ReferenceEquals(call, unwrapped)
                    && HirBinder.Unwrap(call.Callee) is BoundReference or BoundPath
                    && !IsFunctionCall(call, analysis))
                    continue;
                Check(transitions, blockName, held, call, analysis, diagnostics, position);
            }
        }
        foreach (var update in arrow.Updates.Cast<BoundNode>().Concat(arrow.Events))
            foreach (var call in Calls(update))
                Check(transitions, blockName, held, call, analysis, diagnostics, position);
    }

    private static void CheckExpectation(
        BoundExpectation expectation,
        BoundDecl declaration,
        ImmutableArray<string> held,
        string kind,
        string name,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (expectation.Equality is { } eq)
            CheckSpecRoot(eq, skipTopCall: false, declaration, held, kind, name, analysis, diagnostics);
        if (expectation.Law is { } law)
            CheckSpecRoot(law, skipTopCall: false, declaration, held, kind, name, analysis, diagnostics);
        if (expectation.Rejects is { } rej)
            CheckSpecRoot(rej, skipTopCall: true, declaration, held, kind, name, analysis, diagnostics);
        if (expectation.Emits is { } emits)
            foreach (var emitted in emits)
                CheckSpecRoot(emitted, skipTopCall: false, declaration, held, kind, name, analysis, diagnostics);
        if (expectation.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field)
                    CheckSpecRoot(field.Value, skipTopCall: false, declaration, held, kind, name, analysis, diagnostics);
                if (item.Predicate is { } pred)
                    CheckSpecRoot(pred, skipTopCall: false, declaration, held, kind, name, analysis, diagnostics);
            }
        }
    }

    private static void CheckSpecRoot(
        BoundNode root,
        bool skipTopCall,
        BoundDecl declaration,
        ImmutableArray<string> held,
        string kind,
        string name,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var unwrapped = root is BoundExpr expr ? HirBinder.Unwrap(expr) : root;
        foreach (var call in Calls(root))
        {
            if (skipTopCall && ReferenceEquals(call, unwrapped)) continue;
            Check(declaration, name, held, call, analysis, diagnostics, new FoldPosition(
                $"A verify row of {kind} '{name}' calls",
                held.IsEmpty ? "This part of the row holds no capability." : $"The row supplies only `{string.Join(", ", held)}`.",
                "Write the value the call returns, or state the claim with `it(…)` in a "
                + "verify row of the function it calls."));
        }
    }

    /// <summary>A capability that <paramref name="root"/> reads, itself or through a function it calls; null when it
    /// reads none.</summary>
    internal static string? CapabilityReadBy(BoundNode root, BoundModule hir)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
        {
            var read = node switch
            {
                BoundCapabilityReference capability => capability.Name,
                BoundPath { Head: BoundCapabilitySymbol capability } => capability.Name,
                BoundCall call => CalleeOf(call, hir.Owning(call).Analysis) is { Capabilities: { Count: > 0 } required } ? required[0] : null,
                _ => null,
            };
            if (read is not null)
                return read;
        }
        return null;
    }

    private readonly record struct FoldPosition(string Subject, string Holder, string Help);

    private static IEnumerable<BoundCall> Calls(BoundNode root)
    {
        foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            if (node is BoundCall call)
                yield return call;
    }

    private static CalleeCapabilities? CalleeOf(BoundCall call, ModuleAnalysis analysis) =>
        !call.Synthesized && SyntaxView.Of(call.Syntax) is CallExpressionSyntax written ? analysis.CalleeOf(written) : null;

    private static bool IsFunctionCall(BoundCall call, ModuleAnalysis analysis) =>
        CalleeOf(call, analysis) is not null;

    private static void Check(
        BoundNode caller,
        string callerName,
        ImmutableArray<string> held,
        BoundCall call,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        FoldPosition? position = null)
    {
        if (CalleeOf(call, analysis) is not { Capabilities.Count: > 0 } callee)
            return;

        var missing = callee.Capabilities
            .Where(capability => !held.Contains(capability, StringComparer.Ordinal))
            .ToList();
        if (missing.Count == 0)
            return;

        var function = caller as BoundFunctionDecl;
        var subject = position?.Subject
            ?? (function is not null ? $"Function '{callerName}' calls" : $"Transitions on '{callerName}' call");
        var holder = position?.Holder
            ?? (function is not null ? HolderClause(function)
                : held.Length == 0 ? "The block declares no capability."
                : $"The block declares `using [{string.Join(", ", held)}]`.");

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.CallerLacksCalleeCapability,
            $"{subject} contextual function '{callee.Name}', which requires "
            + $"{(missing.Count == 1 ? "capability " : "capabilities ")}{Quoted(missing)}. "
            + holder,
            DiagnosticSeverity.Error,
            call.Location)
        {
            Help = position?.Help ?? (function is not null ? Remedy(function, missing)
                : $"Add {Quoted(missing)} to the `using [...]` clause of '{callerName}', or call a "
                + "function that requires no capability."),
        });
    }

    private static string Quoted(IReadOnlyList<string> names)
    {
        var quoted = names.Select(name => $"'{name}'").ToList();
        return quoted.Count == 1
            ? quoted[0]
            : string.Join(", ", quoted.Take(quoted.Count - 1)) + " and " + quoted[quoted.Count - 1];
    }

    private static string HolderClause(BoundFunctionDecl caller) => caller.Kind switch
    {
        FunctionKind.Extern => "An extern function holds no capability.",
        FunctionKind.Contextual when caller.Capabilities.Length == 0 =>
            $"'{caller.Name}' is contextual and declares no capability.",
        FunctionKind.Contextual =>
            $"'{caller.Name}' declares `using [{string.Join(", ", caller.Capabilities)}]`.",
        _ => "A pure function holds no capability.",
    };

    private static string Remedy(BoundFunctionDecl caller, IReadOnlyList<string> missing) => caller.Kind switch
    {
        FunctionKind.Extern =>
            "Call a function that requires no capability. An extern function cannot declare "
            + "one without losing its host implementation.",
        FunctionKind.Contextual =>
            $"Add {Quoted(missing)} to the `using [...]` clause of '{caller.Name}', or call a "
            + "function that requires no capability.",
        _ =>
            $"Declare '{caller.Name}' as `contextual` with `using [{string.Join(", ", missing)}]`, "
            + "or call a function that requires no capability.",
    };
}
