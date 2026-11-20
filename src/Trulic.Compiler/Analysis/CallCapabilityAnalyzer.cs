using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses calls whose required capabilities the enclosing function or
/// transition block does not hold (TRULIC2119). A block's record seed and
/// its facts (#744) hold none: the fold takes no capability. A declaration's
/// own <c>check</c> (alias, shape, entity) holds none either: it runs wherever
/// a value of the type is built (#979). A verify row and an example value
/// hold none: the run passes capabilities only to the subject a row applies
/// (#1374). The language reference 4.4 states the scope boundary;
/// ContextualCapabilityThreadingTests pins it.
/// <see cref="Binding.CodeRootEnumerator"/> owns evaluated roots and
/// <see cref="ModuleAnalysis.CallCallee"/> resolves the callee.
/// </summary>
public static class CallCapabilityAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            var held = function.Kind == FunctionKind.Contextual
                ? function.Capabilities
                : System.Array.Empty<string>();

            foreach (var root in Binding.CodeRootEnumerator.Enumerate(module, function, analysis.BuiltOver))
                foreach (var call in Calls(root.Node))
                    Check(function, function.Name, held, call, analysis, diagnostics);
        }

        // A verify row and an example value hold no capability: the manifest
        // passes capabilities only to the subject a row applies, and an example
        // is built in a static initializer (#1374). A `forall` row is not
        // emitted, and runs on the frozen capability values.
        foreach (var declaration in module.Declarations)
        {
            var (kind, name) = declaration switch
            {
                FunctionDecl function => ("function", function.Name),
                TypeAliasDecl alias => ("type", alias.Name),
                ShapeDecl shape => ("shape", shape.Name),
                EntityDecl entity => ("entity", entity.Name),
                UnionDecl union => ("union", union.Name),
                _ => (null, null),
            };
            if (kind is null || name is null) continue;
            var subject = declaration as FunctionDecl;
            foreach (var root in Binding.ExpressionRootEnumerator.EmittedSpecificationRoots(declaration))
                foreach (var call in Calls(root.Node))
                {
                    // A transition row's head names its entry, and a `rejects`
                    // row's head names an error form: neither calls a function.
                    if (root.PayloadOnly && ReferenceEquals(call, root.Node)) continue;
                    // The callee is the subject when it resolves to the
                    // subject's name and to no other module's declaration,
                    // however the call is spelled (bare, qualified, receiver).
                    var callsSubject = subject is not null
                        && string.Equals(analysis.CallCallee(call.Target)?.Name, subject.Name, System.StringComparison.Ordinal)
                        && !(analysis.Typed.SymbolOf(call.Target) is Binding.Symbol.Declaration other
                             && !string.Equals(other.Module, module.Name, System.StringComparison.Ordinal));
                    Check(declaration, name, [], call, analysis, diagnostics, new FoldPosition(
                        $"A verify row of {kind} '{name}' calls",
                        "A row holds no capability: the run passes capabilities only to the subject the row applies.",
                        callsSubject
                            ? $"Write `it(…)` to apply '{name}': a value past its parameters supplies a "
                              + "capability, and a capability it leaves out takes the run's default."
                            : "Write the value the call returns, or state the claim with `it(…)` in a "
                              + "verify row of the function it calls."));
                }
            foreach (var root in Binding.ExpressionRootEnumerator.ExampleValueRoots(declaration))
                foreach (var call in Calls(root.Node))
                    Check(declaration, name, [], call, analysis, diagnostics, new FoldPosition(
                        $"An example of {kind} '{name}' calls",
                        "An example holds no capability: it is built once, where none is passed.",
                        "Write the value the call returns, or call a function that requires no capability."));
        }

        foreach (var declaration in module.Declarations)
        {
            var declared = declaration switch
            {
                TypeAliasDecl alias => (Kind: "type", alias.Name, alias.Checks),
                ShapeDecl shape => (Kind: "shape", shape.Name, shape.Checks),
                EntityDecl entity => (Kind: "entity", entity.Name, entity.Checks),
                _ => default,
            };
            if (declared.Checks is { Count: > 0 } checks)
            {
                var position = new FoldPosition(
                    $"A check of {declared.Kind} '{declared.Name}' calls",
                    "A check holds no capability: it runs wherever a value of the type is built.",
                    "Call a function that requires no capability, or check the value where the capability is held.");
                foreach (var check in checks)
                    foreach (var call in Calls(check.Condition).Concat(Calls(check.RejectsExpr)))
                        Check(declaration, declared.Name, [], call, analysis, diagnostics, position);
            }
        }

        foreach (var declaration in module.Declarations)
        {
            var host = declaration switch
            {
                ShapeDecl shape => (Kind: "shape", shape.Name, shape.Fields, shape.Transitions),
                EntityDecl entity => (Kind: "entity", entity.Name, entity.Fields, entity.Transitions),
                UnionDecl union => (Kind: "union", union.Name, Fields: (IReadOnlyList<FieldDecl>)[], union.Transitions),
                _ => default,
            };
            if (host.Transitions is not { } transitions) continue;
            var blockName = transitions.TargetField is { } governed ? $"{host.Name}.{governed}" : host.Name;
            var facts = FactRoots(transitions);
            var calls = TransitionTargets.CallsBy(analysis);
            foreach (var root in Binding.CodeRootEnumerator.TransitionRoots(module, host.Name, host.Fields, transitions, analysis.BuiltOver))
                foreach (var call in Calls(root.Node))
                {
                    // A target whose head constructs a state calls no
                    // function there, whatever function shares the state's
                    // name: only its payload can (Codex 4408041126). A target
                    // that calls a function (`Idle => Build()`,
                    // `=> n.Build()`, `=> Lib.Held(1)`) calls it like any
                    // other code, and the callee resolution answers for it
                    // (Codex 4406570139).
                    if (root.Kind == Binding.CodeRootKind.TransitionTarget && ReferenceEquals(call, root.Node)
                        && call.Target is IdentifierExpr or QualifiedIdentifierExpr && !calls(call))
                        continue;
                    // The fold (#744) — `Initial`, `Apply`, `Replay` — takes
                    // the record and the facts and nothing else, so the
                    // seed and a fact hold no capability whatever the
                    // block's `using [...]` says.
                    var position = root.Kind == Binding.CodeRootKind.TransitionInit
                        ? new FoldPosition(
                            $"The `init` of {host.Kind} '{host.Name}' calls",
                            "The record seed holds no capability: `Initial` takes no argument.",
                            "Write the seed from values and functions that require no capability.")
                        : facts.TryGetValue(root.Node, out var fact)
                            ? new FoldPosition(
                                $"Fact '{fact}' of {host.Kind} '{host.Name}' calls",
                                "A fact holds no capability: `Apply` and `Replay` take only the record and its facts.",
                                "Call a function that requires no capability; a fact reads its payload and the record.")
                            : (FoldPosition?)null;
                    Check(transitions, blockName, position is null ? transitions.Capabilities : [],
                        call, analysis, diagnostics, position);
                }
        }

        return diagnostics;
    }

    /// <summary>Where in a fold a call sits, in the refusal's own words.</summary>
    private readonly record struct FoldPosition(string Subject, string Holder, string Help);

    /// <summary>
    /// Each node a fact's arrow roots (#744) — its guard, its checks and their
    /// rejections, its target and its <c>with</c> values — mapped to the
    /// fact's name. These are the nodes
    /// <see cref="Binding.CodeRootEnumerator.TransitionRoots"/> yields for a
    /// fact, so a root is a fact's exactly when its node is here.
    /// </summary>
    private static Dictionary<AstNode, string> FactRoots(TransitionsBlock transitions)
    {
        var roots = new Dictionary<AstNode, string>(ByReference.Instance);
        foreach (var fact in transitions.Handles.SelectMany(group => group.Facts))
        {
            foreach (var arrow in fact.Arrows)
            {
                if (arrow.Guard is { } guard) roots[guard] = fact.Name;
                foreach (var check in arrow.Checks)
                {
                    roots[check.Condition] = fact.Name;
                    roots[check.RejectsExpr] = fact.Name;
                }
                if (arrow.TargetVariant is { } target) roots[target] = fact.Name;
                foreach (var update in arrow.WithUpdates) roots[update.Value] = fact.Name;
            }
            if (fact.OtherwiseRejects is { } otherwise) roots[otherwise] = fact.Name;
        }
        return roots;
    }

    private static IEnumerable<CallExpr> Calls(AstNode root)
    {
        foreach (var node in Descendants(root))
            if (node is CallExpr call)
                yield return call;
    }

    /// <summary>
    /// The evaluated walk. This rule is an EDGE consumer — does this code reach
    /// a capability-bearing callee — so a pattern position is not a call
    /// position, and <see cref="AstWalk.EvaluatedChildren"/> is what excludes
    /// them. An arm's body, an arm's guard and a table row's result stay in.
    /// </summary>
    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.EvaluatedChildren(node))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }

    private static void Check(
        AstNode caller,
        string callerName,
        IReadOnlyList<string> held,
        CallExpr call,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        FoldPosition? position = null)
    {
        // One resolution answers both halves, so the name this message carries
        // is the name the index resolved rather than a second reading of the
        // same node.
        if (analysis.CallCallee(call.Target) is not { Capabilities.Count: > 0 } callee)
            return;

        var missing = callee.Capabilities
            .Where(capability => !held.Contains(capability, System.StringComparer.Ordinal))
            .ToList();
        if (missing.Count == 0)
            return;

        var function = caller as FunctionDecl;
        var subject = position?.Subject
            ?? (function is not null ? $"Function '{callerName}' calls" : $"Transitions on '{callerName}' call");
        var holder = position?.Holder
            ?? (function is not null ? HolderClause(function)
                : held.Count == 0 ? "The block declares no capability."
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

    /// <summary>A quoted, comma-joined list, the last two joined by "and".</summary>
    private static string Quoted(IReadOnlyList<string> names)
    {
        var quoted = names.Select(name => $"'{name}'").ToList();
        return quoted.Count == 1
            ? quoted[0]
            : string.Join(", ", quoted.Take(quoted.Count - 1)) + " and " + quoted[quoted.Count - 1];
    }

    /// <summary>
    /// What the caller holds, in the caller's own spelling. A
    /// <c>contextual</c> function may declare no capability at all, and it has
    /// no <c>using [...]</c> clause to name when it does not.
    /// </summary>
    private static string HolderClause(FunctionDecl caller) => caller.Kind switch
    {
        FunctionKind.Extern => "An extern function holds no capability.",
        FunctionKind.Contextual when caller.Capabilities.Count == 0 =>
            $"'{caller.Name}' is contextual and declares no capability.",
        FunctionKind.Contextual =>
            $"'{caller.Name}' declares `using [{string.Join(", ", caller.Capabilities)}]`.",
        _ => "A pure function holds no capability.",
    };

    /// <summary>
    /// The remedy, per caller kind. An <c>extern</c> gets a different one on
    /// purpose: turning it <c>contextual</c> would take away the host
    /// implementation its declaration exists for (ADR-0005), so the remedy stops
    /// at the call.
    /// </summary>
    private static string Remedy(FunctionDecl caller, IReadOnlyList<string> missing) => caller.Kind switch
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

    /// <summary>AST nodes are records, so two equal subtrees compare equal;
    /// a root is matched by identity.</summary>
    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
