using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a value that is not an event where Trulic takes one
/// (<see cref="DiagnosticCodes.NotAnEvent"/>, §7.5, #1374).
/// <para>
/// An <c>emit</c> takes a value of a union: the union becomes an event union
/// (<see cref="IntentInferrer.InferEventUnionNames(IReadOnlyList{ModuleDecl})"/>),
/// so the host's intent list takes it. A value of no union, and a case of an
/// error, have no place there.
/// </para>
/// <para>
/// An <c>emits</c> expectation of a function's row is a case of an event
/// union, written through its union in any spelling §7.5 lists, so the run
/// has a case to compare. A call of a function stays legal: the reference
/// leaves its row unverified, since the run does not compare a called value.
/// </para>
/// <para>
/// Both read the typed table of the rewritten module by place, and stay
/// quiet where it records no type, since another rule reports that value.
/// An expectation is refused as a case of a union no function emits only
/// when every <c>emit</c> of the program has a union: an <c>emit</c> analysis
/// refuses may have meant that union, and its own error is the one to fix.
/// </para>
/// </summary>
internal static class EventValueAnalyzer
{
    internal static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module,
        ModuleAnalysis analysis,
        HashSet<string> eventUnions,
        bool eventUnionsKnown)
    {
        foreach (var emit in IntentInferrer.EmitStatementsOf(module))
        {
            var value = emit.Event;
            if (analysis.Typed.TypeOf(value) is not { } type
                || IntentInferrer.EmittedUnion(value, analysis) is not null)
                continue;
            yield return Refusal(value,
                ErrorOf(type, analysis) is { } error
                    ? $"`emit` takes an event, and {Spelled(value)} is a case of the error `{error}`: "
                      + "an error is rejected, never emitted"
                    : $"`emit` takes an event, and {Spelled(value)} is a value of `{InferredTypes.Spell(type)}`: "
                      + (WriteThroughItsUnion(type, analysis, module, union => true)
                         ?? "an event is a case of a union"));
        }

        foreach (var value in module.Declarations.OfType<FunctionDecl>()
                     .SelectMany(function => function.VerifyBlocks.SelectMany(block => block.Assertions)
                         .Concat(function.ForallBlocks.SelectMany(block => block.Assertions)))
                     .SelectMany(assertion => assertion.Expected.EmitsValues ?? []))
        {
            if (ExpectationRefusal(
                    value, analysis, module, eventUnions, eventUnionsKnown) is { } message)
                yield return Refusal(value, message);
        }
    }

    /// <summary>
    /// The case <paramref name="value"/> names as its spelling writes it, or
    /// null: a case value (<c>Seen</c>, <c>Ev.Seen</c>), a construction
    /// (<c>Seen(1)</c>, <c>Ev.Seen { N: 1 }</c>), each with any qualifier.
    /// Whether the name is a case of the value's union is the caller's
    /// question.
    /// </summary>
    internal static string? CaseNameOf(AstNode value, TypedModule typed) => value switch
    {
        ConstructExpr construct => construct.Type.Name.Split('.')[^1],
        CallExpr { Target: var head } => (typed.SymbolOf(head) as Symbol.Variant)?.Name,
        IdentifierExpr head => head.Name,
        QualifiedIdentifierExpr head => head.Parts[^1],
        _ => null,
    };

    private static string? ExpectationRefusal(
        AstNode value,
        ModuleAnalysis analysis,
        ModuleDecl module,
        HashSet<string> eventUnions,
        bool eventUnionsKnown)
    {
        if (analysis.Typed.TypeOf(value) is not { } type)
            return null;
        var spelled = $"{Spelled(value)} in an `emits` list";
        if (ErrorOf(type, analysis) is { } error)
            return $"{spelled} is a case of the error `{error}`, not an event: an error is rejected, never emitted";
        if (IntentInferrer.EmittedUnion(value, analysis) is not { } union)
            return $"{spelled} is a value of `{InferredTypes.Spell(type)}`, not an event: "
                   + (WriteThroughItsUnion(type, analysis, module,
                          holder => eventUnions.Contains(IntentInferrer.QualifiedName(holder)))
                      ?? "an event is a case of a union that a function emits");
        if (!eventUnions.Contains(IntentInferrer.QualifiedName(union)))
        {
            // A type case whose type is a union reads as a case of that
            // union; the fix is the case of the event union that holds it.
            return eventUnionsKnown
                ? $"{spelled} names a case of `{union.Name}`, which no function emits, so no event can match it"
                  + (WriteThroughItsUnion(type, analysis, module,
                         holder => eventUnions.Contains(IntentInferrer.QualifiedName(holder))) is { } hint
                      ? $": {hint}"
                      : "")
                : null;
        }
        if (value is CallExpr { Target: var called } && analysis.CallCallee(called) is not null)
            return null;
        return CaseNameOf(value, analysis.Typed) is { } caseName && union.PayloadOf(caseName) is not null
            ? null
            : $"{spelled} names no case: write the event as a case through its union";
    }

    /// <summary>The name of the error <paramref name="type"/> is a case of,
    /// or null.</summary>
    private static string? ErrorOf(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is { } resolved
        && analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is { IsError: true } error
            ? error.Name
            : null;

    /// <summary>
    /// The fix for a value of a type a union holds as a type case: write the
    /// case through the union, naming each union <paramref name="holds"/>
    /// admits whose type case is <paramref name="type"/> by identity, with
    /// its module where another module declares it. Only a union the module
    /// can see is a fix: its own and those its imports bring, as their lists
    /// allow. Null where no such union holds the type.
    /// </summary>
    private static string? WriteThroughItsUnion(
        BoundType type,
        ModuleAnalysis analysis,
        ModuleDecl module,
        Func<VariantDomain, bool> holds)
    {
        if (analysis.DomainsOfModule(module.Name) is not { } visible)
            return null;
        var scope = analysis.VariantInjectionScope();
        var caseName = UnionCases.NameOf(type.Type);
        var holders = visible.Domains
            .Where(candidate => candidate.DeclaringModule is { } declaring
                && !visible.IsForeignPrivate(candidate)
                && !candidate.IsError
                && holds(candidate)
                && candidate.TypeCaseOf(caseName) is not null
                && analysis.CaseTypeOf(
                    new BoundType(TypeRef.Simple(candidate.Name),
                        new BoundTypeIdentity.Declared(declaring, candidate.Name), []),
                    caseName, scope) is { } held
                && ModuleAnalysis.SameType(held, type))
            .Select(candidate => string.Equals(candidate.DeclaringModule, module.Name, StringComparison.Ordinal)
                ? $"`{candidate.Name}.{caseName}(…)`"
                : $"`{candidate.DeclaringModule}.{candidate.Name}.{caseName}(…)`")
            .ToList();
        return holders.Count == 0 ? null : $"write the case through its union, as {string.Join(" or ", holders)}";
    }

    /// <summary>The value as written, quoted, or what it is where the
    /// formatter writes no Trulic text for it.</summary>
    private static string Spelled(AstNode value) => value switch
    {
        IfExpr => "an `if`",
        MatchExpr => "a `match`",
        TableExpr => "a `table`",
        _ => $"`{TrulicExpressionFormatter.Format(value)}`",
    };

    private static Diagnostic Refusal(AstNode value, string message) =>
        new Diagnostic(DiagnosticCodes.NotAnEvent, message, DiagnosticSeverity.Error, value.Location);
}
