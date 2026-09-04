using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates the <c>Bytes</c> compile-time constructors — <c>Bytes.Empty</c>,
/// <c>Bytes.FromHex("…")</c>, <c>Bytes.FromString("…")</c> — wherever they
/// appear: function bodies, check clauses (on functions, type aliases, shapes,
/// entities, and transition arrows), verify/proof/conjecture assertions,
/// projection init/handler bodies, example blocks, and field defaults. They
/// are total and <em>literal-argument-only</em>: runtime or partial decoding
/// stays <c>Standard.Encoding.FromHex</c> (which returns a <c>Result</c>). A
/// non-literal argument, the wrong argument count, an invalid hex literal, or
/// a string literal UTF-8 cannot encode is reported as <c>TRULIC2042</c> at
/// compile time, so a bad crypto test vector fails the build with a precise
/// location rather than surfacing as a runtime decode error.
/// </summary>
public static class BytesConstructorAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    if (fn.Body is not null) Walk(fn.Body, diagnostics);
                    foreach (var check in fn.Checks) WalkCheck(check, diagnostics);
                    foreach (var v in fn.VerifyBlocks)
                        WalkAssertions(v.Assertions, diagnostics);
                    foreach (var p in fn.ProofBlocks)
                    {
                        Walk(p.Where, diagnostics);
                        WalkAssertions(p.Assertions, diagnostics);
                    }
                    foreach (var c in fn.ConjectureBlocks)
                    {
                        Walk(c.Where, diagnostics);
                        WalkAssertions(c.Assertions, diagnostics);
                    }
                    break;
                case TypeAliasDecl alias:
                    foreach (var check in alias.Checks) WalkCheck(check, diagnostics);
                    break;
                case ShapeDecl shape:
                    WalkTypeMembers(shape.Fields, shape.Checks, shape.Transitions, shape.Examples, diagnostics);
                    break;
                case EntityDecl entity:
                    WalkTypeMembers(entity.Fields, entity.Checks, entity.Transitions, entity.Examples, diagnostics);
                    break;
                case UnionDecl union:
                    foreach (var variant in union.Variants) WalkFieldDefaults(variant.Fields, diagnostics);
                    break;
                case ErrorDecl error:
                    foreach (var variant in error.Variants) WalkFieldDefaults(variant.Fields, diagnostics);
                    break;
                case TraitDecl trait:
                    WalkFieldDefaults(trait.Fields, diagnostics);
                    break;
                case ProjectionDecl projection:
                    Walk(projection.InitBlock, diagnostics);
                    foreach (var handler in projection.Handlers)
                        Walk(handler.Body, diagnostics);
                    foreach (var v in projection.VerifyBlocks)
                        WalkAssertions(v.Assertions, diagnostics);
                    break;
            }
        }
        return diagnostics;
    }

    /// <summary>Expression surfaces shared by shapes and entities: field
    /// defaults, check clauses, transitions (arrow checks, with-updates,
    /// targets, and verify blocks), and example blocks.</summary>
    private static void WalkTypeMembers(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions,
        IReadOnlyList<ExampleBlock> examples,
        List<Diagnostic> diagnostics)
    {
        WalkFieldDefaults(fields, diagnostics);
        foreach (var check in checks) WalkCheck(check, diagnostics);
        foreach (var example in examples)
            foreach (var assignment in example.Assignments)
                Walk(assignment, diagnostics);
        if (transitions is null) return;
        foreach (var entry in transitions.Entries)
            foreach (var arrow in entry.Arrows)
            {
                Walk(arrow.TargetVariant, diagnostics);
                foreach (var check in arrow.Checks) WalkCheck(check, diagnostics);
                foreach (var update in arrow.WithUpdates) Walk(update, diagnostics);
            }
        foreach (var v in transitions.VerifyBlocks)
            WalkAssertions(v.Assertions, diagnostics);
    }

    private static void WalkFieldDefaults(IReadOnlyList<FieldDecl> fields, List<Diagnostic> diagnostics)
    {
        foreach (var field in fields)
            Walk(field.Default, diagnostics);
    }

    private static void WalkCheck(CheckClause check, List<Diagnostic> diagnostics)
    {
        Walk(check.Condition, diagnostics);
        Walk(check.RejectsExpr, diagnostics);
    }

    private static void WalkAssertions(IReadOnlyList<VerifyAssertion> assertions, List<Diagnostic> diagnostics)
    {
        foreach (var a in assertions)
        {
            foreach (var input in a.Inputs) Walk(input, diagnostics);
            var e = a.Expected;
            Walk(e.EqualityValue, diagnostics);
            Walk(e.RejectsValue, diagnostics);
            if (e.PatternItems is not null)
                foreach (var item in e.PatternItems) Walk(item.Field?.Value ?? item.Predicate, diagnostics);
            if (e.EmitsValues is not null)
                foreach (var ev in e.EmitsValues) Walk(ev, diagnostics);
        }
    }

    private static void Walk(AstNode? node, List<Diagnostic> diagnostics)
    {
        if (node is null) return;
        if (node is CallExpr { Target: QualifiedIdentifierExpr { Parts: { Count: 2 } parts } } call && parts[0] == "Bytes")
            Validate(parts[1], call, diagnostics);
        foreach (var child in Children(node))
            Walk(child, diagnostics);
    }

    private static void Validate(string ctor, CallExpr call, List<Diagnostic> diagnostics)
    {
        switch (ctor)
        {
            case "FromHex":
                if (!TrySingleStringLiteral(call, "Bytes.FromHex", diagnostics, out var hex)) return;
                if (hex.Length % 2 != 0 || !hex.All(IsHexDigit))
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidBytesLiteral,
                        $"'Bytes.FromHex(\"{hex}\")' is not a valid even-length hexadecimal literal.",
                        DiagnosticSeverity.Error,
                        call.Location));
                break;
            case "FromString":
                if (!TrySingleStringLiteral(call, "Bytes.FromString", diagnostics, out var text)) return;
                var unpaired = UnpairedSurrogateAt(text);
                if (unpaired >= 0)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidBytesLiteral,
                        $"'Bytes.FromString' cannot encode this literal: the code unit at "
                        + $"index {unpaired} is an unpaired surrogate, which has no UTF-8 "
                        + "encoding.",
                        DiagnosticSeverity.Error,
                        call.Location));
                break;
            // `Bytes.Empty` parses as a bare QualifiedIdentifierExpr, not a
            // call; an `Empty(...)` call form is the only thing to flag here.
            case "Empty":
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidBytesLiteral,
                    "'Bytes.Empty' is a value, not a function — write it without parentheses.",
                    DiagnosticSeverity.Error,
                    call.Location));
                break;
        }
    }

    private static bool TrySingleStringLiteral(
        CallExpr call, string name, List<Diagnostic> diagnostics, out string value)
    {
        value = "";
        if (call.Arguments.Count == 1 && call.Arguments[0] is LiteralExpr { Kind: LiteralKind.String } lit)
        {
            value = lit.RawValue;
            return true;
        }
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.InvalidBytesLiteral,
            $"'{name}' is a compile-time constructor and requires exactly one string literal argument.",
            DiagnosticSeverity.Error,
            call.Location));
        return false;
    }

    /// <summary>
    /// The index of the first UTF-16 code unit the literal cannot encode, or
    /// -1. A surrogate carries half a character, so it encodes only next to its
    /// pair; alone it has no UTF-8 form, and the runtime constructor throws on
    /// it. The argument is a literal, so the answer is known here — the same
    /// reason a bad hexadecimal literal is refused rather than run.
    /// </summary>
    private static int UnpairedSurrogateAt(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (char.IsHighSurrogate(text[i])
                && i + 1 < text.Length
                && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }
            return i;
        }
        return -1;
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    /// <summary>Direct sub-expressions/statements of <paramref name="node"/>
    /// that may themselves contain a <c>Bytes</c> constructor.</summary>
    private static IEnumerable<AstNode> Children(AstNode node)
    {
        switch (node)
        {
            case Block b:
                foreach (var s in b.Statements) yield return s;
                if (b.TrailingExpr is not null) yield return b.TrailingExpr;
                break;
            case ExprStatement s: yield return s.Expression; break;
            case ReturnStatement s: if (s.Value is not null) yield return s.Value; break;
            case LetStatement s: yield return s.Value; break;
            case RejectStatement s: yield return s.Error; break;
            case EmitStatement s: yield return s.Event; break;
            case IfStatement s:
                yield return s.Condition;
                yield return s.ThenBlock;
                if (s.ElseBlock is not null) yield return s.ElseBlock;
                break;
            case BinaryExpr e: yield return e.Left; yield return e.Right; break;
            case UnaryExpr e: yield return e.Operand; break;
            case RoundedDivisionExpr e: yield return e.Left; yield return e.Right; break;
            case CallExpr e:
                yield return e.Target;
                foreach (var a in e.Arguments) yield return a;
                break;
            case MemberAccessExpr e: yield return e.Object; break;
            case IndexExpr e: yield return e.Collection; yield return e.Index; break;
            case ListExpr e: foreach (var el in e.Elements) yield return el; break;
            case SomeExpr e: yield return e.Value; break;
            case IfExpr e:
                yield return e.Condition; yield return e.ThenBranch; yield return e.ElseBranch;
                break;
            case WithExpr e:
                yield return e.Base;
                foreach (var a in e.Assignments) yield return a;
                break;
            case FieldAssignment e:
                // A map entry's KEY is an expression too. The grammar admits no
                // constructor call there today, so nothing reaches this arm
                // and no fixture can make it red — it is here because the walk
                // must cover the node, not because a defect is open.
                if (e.Key is not null) yield return e.Key;
                yield return e.Value;
                break;
            case IndexedFieldAssignment e:
                foreach (var seg in e.Segments) if (seg.Index is not null) yield return seg.Index;
                yield return e.Value;
                break;
            case ConstructExpr e:
                foreach (var a in e.Assignments) yield return a.Value;
                break;
            case MatchExpr e:
                yield return e.Subject;
                foreach (var arm in e.Arms)
                {
                    yield return arm.Pattern;
                    if (arm.Guard is not null) yield return arm.Guard;
                    yield return arm.Body;
                }
                break;
            case TableExpr e:
                foreach (var v in e.InputVars) yield return v;
                foreach (var row in e.Rows)
                {
                    foreach (var pat in row.Patterns) yield return pat;
                    yield return row.Result;
                }
                break;
            case LambdaExpr e: yield return e.Body; break;
        }
    }
}
