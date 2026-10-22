using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces ADR-0001: <c>extern</c> declarations are only legal inside modules
/// introduced as <c>extern module Foo</c>, and an extern module may contain only
/// extern declarations plus the error and union types referenced in their
/// signatures. Also enforces the converse boundary rule: a declared
/// <c>Result&lt;T,E&gt;</c> return type is the extern form (the host impl
/// constructs the Result), so a non-extern function declaring one is rejected
/// with <c>TRULIC2044</c> — Trulic bodies express failure with <c>rejects</c>.
/// </summary>
public static class ExternModuleAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        var diagnostics = new List<Diagnostic>();

        // ADR-0005: the `impl "…"` clause binds an extern module to its host C#
        // implementation. It is only meaningful on an extern module.
        if (!module.IsExtern && module.ImplPaths.Count > 0)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ImplClauseOnNonExternModule,
                $"module '{module.Name}' has an 'impl' clause but is not an 'extern module'. " +
                "The 'impl' clause binds an extern module to its host C# implementation; " +
                "remove it, or declare the module 'extern module'.",
                DiagnosticSeverity.Error,
                module.Location));
        }

        if (module.IsExtern)
        {
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl fn when fn.Kind == FunctionKind.Extern:
                        // verify rows are legal (they execute against the
                        // bundled impl); a forall claim is not — neither Z3 nor
                        // the sampler can see through the host body.
                        foreach (var claim in fn.ForallBlocks)
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.ForallClaimOnExtern,
                                $"extern '{fn.Name}' cannot carry a 'verify … forall' claim ('{claim.Name}'): an extern's body is " +
                                "opaque to Z3 and to the sampler, so the claim can never be answered. Use 'verify' rows, which " +
                                "execute against the bundled implementation.",
                                DiagnosticSeverity.Error,
                                claim.Location));
                        }
                        // Check clauses guard the wrapper by constructing a
                        // variant of the extern's declared error type; without
                        // a Result<T, E> return the effective error is the
                        // synthetic ExternFault and the rejection could never
                        // be constructed (TRULIC2064).
                        if (fn.Checks.Count > 0
                            && fn.ReturnType is not { Name: "Result", TypeArgs.Count: 2 })
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.ExternCheckRequiresResultReturn,
                                $"extern '{fn.Name}' has 'check' clauses but no 'Result<T, E>' return type: a check rejects into the " +
                                "extern's declared error type, which only exists on the Result form. Declare the return as " +
                                "'Result<T, E>' with the error type the checks reject into.",
                                DiagnosticSeverity.Error,
                                fn.Checks[0].Location));
                        }
                        // The exported surface should publish test vectors that
                        // pin the bundled impl. A vector-less `public extern`
                        // warns (TRULIC3014); bare internal externs are exempt.
                        if (fn.IsPublic && fn.VerifyBlocks.Count == 0)
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.ExternMissingTestVectors,
                                $"public extern '{fn.Name}' has no 'verify' test vectors: its bundled implementation ships unconstrained. " +
                                "Add a 'verify' block with known-answer vectors (escalate to an error via trulic.json if required).",
                                DiagnosticSeverity.Warning,
                                fn.Location));
                        }
                        // A blank reason records nothing, so it is no reason.
                        if (fn.IsPublic && string.IsNullOrWhiteSpace(fn.Because))
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.ExternMissingJustification,
                                (fn.Because is null
                                    ? $"public extern '{fn.Name}' has no 'because' clause: "
                                    : $"public extern '{fn.Name}' has an empty 'because' clause: ")
                                + "nothing records what the domain relies on in its host implementation, or why that is believed. "
                                + (fn.Because is null ? "Add 'because \"…\"' after the signature " : "Write the reason in 'because \"…\"' ")
                                + "(escalate to an error, or silence it, via trulic.json).",
                                DiagnosticSeverity.Warning,
                                fn.Location));
                        }
                        break;
                    case ErrorDecl:
                    case UnionDecl:
                    case EnumDecl:
                        break;
                    case FunctionDecl fn:
                        diagnostics.Add(NonExternMember(
                            fn.Name,
                            fn.Kind == FunctionKind.Pure ? "pure" : "contextual",
                            "function",
                            fn.Location));
                        break;
                    case ShapeDecl shape:
                        diagnostics.Add(NonExternMember(shape.Name, "shape", "declaration", shape.Location));
                        break;
                    case EntityDecl entity:
                        diagnostics.Add(NonExternMember(entity.Name, "entity", "declaration", entity.Location));
                        break;
                    case TraitDecl trait:
                        diagnostics.Add(NonExternMember(trait.Name, "trait", "declaration", trait.Location));
                        break;
                    case TypeAliasDecl alias:
                        diagnostics.Add(NonExternMember(alias.Name, "type alias", "declaration", alias.Location));
                        break;
                    case TagDecl tag:
                        diagnostics.Add(NonExternMember(tag.Name, "tag", "declaration", tag.Location));
                        break;
                    case ProjectionDecl projection:
                        diagnostics.Add(NonExternMember(projection.Name, "projection", "declaration", projection.Location));
                        break;
                }
            }
        }
        else
        {
            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDecl fn) continue;

                if (fn.Kind == FunctionKind.Extern)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ExternOutsideExternModule,
                        $"'extern' declaration '{fn.Name}' is only allowed in an 'extern module'. " +
                        "To use host primitives, import an extern module from the stdlib or a trusted library; " +
                        "do not declare new externs in application code.",
                        DiagnosticSeverity.Error,
                        fn.Location));
                }
                // A declared Result<T,E> return is the extern form: the host
                // impl constructs the Result. A Trulic body has no Ok/Error
                // constructor syntax, so a non-extern function with this
                // return type can never produce a value of it — the emitted
                // C# would not even compile. Failure paths use `rejects`,
                // which wraps the return in Result automatically.
                else if (fn.ReturnType is { Name: "Result" })
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ResultReturnOnNonExtern,
                        $"function '{fn.Name}' declares a 'Result<...>' return type, which is reserved for extern declarations. " +
                        "Express failure with a 'rejects' clause instead; the compiler wraps the return in Result automatically.",
                        DiagnosticSeverity.Error,
                        fn.Location));
                }
            }
        }

        return diagnostics;
    }

    private static Diagnostic NonExternMember(string name, string kindLabel, string noun, SourceLocation location) =>
        new(
            DiagnosticCodes.ExternModuleHasNonExternMember,
            $"'extern module' may contain only extern declarations, error types, and unions; " +
            $"'{name}' is a {kindLabel} {noun}.",
            DiagnosticSeverity.Error,
            location);
}
