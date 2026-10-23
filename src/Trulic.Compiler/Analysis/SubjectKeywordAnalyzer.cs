using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces where the subject keyword <c>it</c> (ADR-0012) may appear: only
/// inside the verify rows of the function it is attached
/// to, where it denotes that function's subject. Anywhere else — a function
/// body, a <c>check</c>, a field default, a transition arrow, a projection
/// handler, or a transition / projection verify row (which names its subject
/// explicitly) — <c>it</c> is unresolved and is reported as
/// <see cref="DiagnosticCodes.SubjectKeywordOutsideVerify"/> (TRULIC2069),
/// rather than reaching codegen as an internal error on invalid input.
/// </summary>
public static class SubjectKeywordAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var c in fn.Checks) { Flag(c.Condition, false, diagnostics); Flag(c.RejectsExpr, false, diagnostics); }
                    if (fn.Body is not null) Flag(fn.Body, false, diagnostics);
                    // `it` is the subject inside the function's own rows.
                    foreach (var a in fn.VerifyBlocks.SelectMany(b => b.Assertions)) FlagAssertion(a, true, diagnostics);
                    foreach (var p in fn.ForallBlocks) { Flag(p.Where, false, diagnostics); foreach (var a in p.Assertions) FlagAssertion(a, true, diagnostics); }
                    break;
                case ShapeDecl s:
                    FlagStructure(s.Fields, s.Checks, s.Transitions, s.Examples, diagnostics);
                    break;
                case EntityDecl e:
                    FlagStructure(e.Fields, e.Checks, e.Transitions, e.Examples, diagnostics);
                    break;
                case UnionDecl u:
                    FlagStructure([], [], u.Transitions, [], diagnostics);
                    break;
                case ProjectionDecl proj:
                    Flag(proj.InitBlock, false, diagnostics);
                    foreach (var h in proj.Handlers) Flag(h.Body, false, diagnostics);
                    // Projection verifies name their subject via the event list; `it` is not theirs.
                    foreach (var a in proj.VerifyBlocks.SelectMany(b => b.Assertions)) FlagAssertion(a, false, diagnostics);
                    break;
                case TypeAliasDecl alias:
                    foreach (var c in alias.Checks) { Flag(c.Condition, false, diagnostics); Flag(c.RejectsExpr, false, diagnostics); }
                    foreach (var a in alias.VerifyBlocks.SelectMany(b => b.Assertions)) FlagAssertion(a, false, diagnostics);
                    break;
                case ExampleBlock ex:
                    foreach (var a in ex.Assignments) Flag(a, false, diagnostics);
                    break;
            }
        }
        return diagnostics;
    }

    private static void FlagStructure(
        IReadOnlyList<FieldDecl> fields, IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions, IReadOnlyList<ExampleBlock> examples,
        List<Diagnostic> diagnostics)
    {
        foreach (var f in fields)
            if (f.Default is not null) Flag(f.Default, false, diagnostics);
        foreach (var c in checks) { Flag(c.Condition, false, diagnostics); Flag(c.RejectsExpr, false, diagnostics); }
        if (transitions is not null)
        {
            foreach (var arrow in transitions.Entries.SelectMany(entry => entry.Arrows))
            {
                Flag(arrow.Inherited ? null : arrow.TargetVariant, false, diagnostics);
                Flag(arrow.Guard, false, diagnostics);
                foreach (var chk in arrow.Checks) { Flag(chk.Condition, false, diagnostics); Flag(chk.RejectsExpr, false, diagnostics); }
                foreach (var upd in arrow.WithUpdates) Flag(upd, false, diagnostics);
            }
            foreach (var entry in transitions.Entries)
                Flag(entry.OtherwiseRejects, false, diagnostics);
            // Transition verifies name the transition explicitly; `it` is not theirs.
            foreach (var a in transitions.VerifyBlocks.SelectMany(b => b.Assertions)) FlagAssertion(a, false, diagnostics);
        }
        foreach (var a in examples.SelectMany(ex => ex.Assignments)) Flag(a, false, diagnostics);
    }

    private static void FlagAssertion(VerifyAssertion assertion, bool allowed, List<Diagnostic> diagnostics)
    {
        if (assertion.SubjectExplicit && !allowed)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.SubjectKeywordOutsideVerify,
                "The subject keyword 'it' is only valid inside a verify row of the function it is attached to; it has no meaning here.",
                DiagnosticSeverity.Error,
                assertion.Location));
        }
        foreach (var input in assertion.Inputs) Flag(input, allowed, diagnostics);
        var e = assertion.Expected;
        Flag(e.EqualityValue, allowed, diagnostics);
        Flag(e.RejectsValue, allowed, diagnostics);
        if (e.EmitsValues is not null) foreach (var v in e.EmitsValues) Flag(v, allowed, diagnostics);
        if (e.PatternItems is not null)
            foreach (var item in e.PatternItems)
            {
                Flag(item.Field, allowed, diagnostics);
                Flag(item.Predicate, allowed, diagnostics);
            }
    }

    private static void Flag(AstNode? node, bool allowed, List<Diagnostic> diagnostics)
    {
        if (node is null) return;
        if (node is ItExpr it && !allowed)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.SubjectKeywordOutsideVerify,
                "The subject keyword 'it' is only valid inside a verify row of the "
                + "function it is attached to; it has no meaning here.",
                DiagnosticSeverity.Error,
                it.Location));
            return;
        }
        // `it` stays valid (or invalid) throughout the subtree, so carry the
        // flag down. Shared traversal so a new node kind can't hide an `it`.
        foreach (var child in AstWalk.Children(node))
            Flag(child, allowed, diagnostics);
    }
}
