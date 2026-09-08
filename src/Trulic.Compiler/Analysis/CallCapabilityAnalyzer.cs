using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a call whose <c>contextual</c> callee declares a capability the
/// CALLING FUNCTION does not hold (TRULIC2119, #655's last paragraph and #657).
/// <para>
/// <c>FunctionEmitter</c> appends one required parameter per declared
/// capability (ADR-0011), so a call site fills those parameters from the
/// capabilities the caller itself declares — its <c>using [...]</c> list, which
/// a <c>pure</c> function does not have. Where the caller cannot supply one,
/// <c>ExpressionEmitter.CapabilityArgumentsFor</c> declines to thread it,
/// because threading a name nothing binds turns a missing argument into an
/// unresolved identifier. The program then reached Roslyn as CS7036 with
/// <c>compile check</c> clean, which is the invariant this rule holds.
/// </para>
/// <para>
/// ONE relation, so one code: does the caller's capability set cover the
/// callee's? A <c>pure</c> caller answers with the empty set and a
/// <c>contextual</c> caller with its declared list, and the two quantifiers the
/// issues name are the same question asked of those two sets.
/// </para>
/// <para>
/// SCOPE. The rule reaches a call in a FUNCTION — its body and its
/// <c>check</c> clauses, which <c>FunctionEmitter</c> lowers into one emitted
/// method under one capability scope. It does not reach a call in a scope that
/// holds no <c>using [...]</c> clause at all: a <c>verify</c> row, an
/// <c>example</c> value, a shape or alias check, a projection handler, or a
/// transition arrow. Those still emit CS7036, and
/// <c>probes/979-a-contextual-call-outside-a-function</c> records each one; a
/// rule there would refuse a program whose author has no remedy to apply, which
/// is a language decision this rule does not take.
/// </para>
/// <para>
/// A <c>proof</c> or <c>conjecture</c> row is outside for a different reason
/// and stays outside even if the scope above widens: no emitter lowers one. A
/// proof is encoded for the SMT solver and a conjecture is evaluated by
/// <c>ConjectureSampler</c>'s interpreter, so a contextual call there emits and
/// runs today.
/// </para>
/// <para>
/// What a call target NAMES is <see cref="ModuleAnalysis.CallCapabilities"/>'s
/// answer, not a name test of this rule's own: that index admits a spelling
/// only where the import discipline the emitters read admits it (ADR-0030), so
/// a variant construction sharing a function's name declines there rather than
/// being filtered out here.
/// </para>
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

            foreach (var root in LoweredRoots(function))
                foreach (var call in Calls(root))
                    Check(function, held, call, analysis, diagnostics);
        }

        return diagnostics;
    }

    /// <summary>
    /// The expressions <c>FunctionEmitter</c> lowers into the emitted method,
    /// which is the extent of one capability scope: the body, and each
    /// <c>check</c> clause's condition and rejection payload. The verify /
    /// proof / conjecture rows a function also carries are NOT here — see the
    /// scope paragraphs on this class.
    /// </summary>
    private static IEnumerable<AstNode> LoweredRoots(FunctionDecl function)
    {
        if (function.Body is not null)
            yield return function.Body;
        foreach (var check in function.Checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
    }

    private static IEnumerable<CallExpr> Calls(AstNode root)
    {
        foreach (var node in Descendants(root))
            if (node is CallExpr call)
                yield return call;
    }

    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }

    private static void Check(
        FunctionDecl caller,
        IReadOnlyList<string> held,
        CallExpr call,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (analysis.CallCapabilities(call.Target) is not { Count: > 0 } required)
            return;

        var missing = required
            .Where(capability => !held.Contains(capability, System.StringComparer.Ordinal))
            .ToList();
        if (missing.Count == 0)
            return;

        var callee = CalleeName(call.Target);
        if (callee is null)
            return;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.CallerLacksCalleeCapability,
            $"Function '{caller.Name}' calls contextual function '{callee}', which requires "
            + $"{Capabilities(missing)}. {HolderClause(caller)}",
            DiagnosticSeverity.Error,
            call.Location)
        {
            Help = Remedy(caller, missing),
        });
    }

    /// <summary>The name the emitted call uses, read from the target the same
    /// way <c>ExpressionEmitter.EmitDeclaredCall</c> reads it.</summary>
    private static string? CalleeName(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr { Parts.Count: >= 1 } q => q.Parts[q.Parts.Count - 1],
        MemberAccessExpr member => member.MemberName,
        _ => null,
    };

    /// <summary>Every capability the caller cannot supply, in the callee's
    /// declared order. Naming one of two sends the author round the loop a
    /// second time.</summary>
    private static string Capabilities(IReadOnlyList<string> missing)
    {
        var quoted = missing.Select(capability => $"'{capability}'").ToList();
        var names = quoted.Count == 1
            ? quoted[0]
            : string.Join(", ", quoted.Take(quoted.Count - 1)) + " and " + quoted[quoted.Count - 1];
        return (quoted.Count == 1 ? "capability " : "capabilities ") + names;
    }

    private static string HolderClause(FunctionDecl caller) =>
        caller.Kind == FunctionKind.Contextual
            ? $"'{caller.Name}' declares `using [{string.Join(", ", caller.Capabilities)}]`."
            : "A pure function holds no capability.";

    private static string Remedy(FunctionDecl caller, IReadOnlyList<string> missing) =>
        caller.Kind == FunctionKind.Contextual
            ? $"Add {Names(missing)} to the `using [...]` clause of '{caller.Name}', or call a "
              + "function that requires no capability."
            : $"Declare '{caller.Name}' as `contextual` with `using [{string.Join(", ", missing)}]`, "
              + "or call a function that requires no capability.";

    private static string Names(IReadOnlyList<string> missing)
    {
        var quoted = missing.Select(capability => $"'{capability}'").ToList();
        return quoted.Count == 1
            ? quoted[0]
            : string.Join(", ", quoted.Take(quoted.Count - 1)) + " and " + quoted[quoted.Count - 1];
    }
}
