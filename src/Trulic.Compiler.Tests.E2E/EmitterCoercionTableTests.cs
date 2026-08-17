using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The emitter's TARGET-TYPED coercion table (<c>ExpressionEmitter.EmitCoerced</c>)
/// as a closed enumeration, cross-multiplied against the value-position rule
/// (TRULIC2099, #612).
///
/// <para>Every row of that table is a place where the emitter rewrites a value
/// using its DECLARED target type — which is exactly where a name-only view of
/// the target ("List" without its element) loses the information the refusal
/// needs. Four review rounds in a row found one such shape at a time
/// (PR #624), so the table is pinned here as a cross product rather than
/// sampled: each row declares whether a foreign variant in that position is
/// REFUSED by TRULIC2099 or DECLINED with a recorded reason, and a textual
/// gate asserts the emitter still has exactly the rows enumerated below. A new
/// coercion row shows up as a missing cell here, not as another leaked CS
/// id.</para>
/// </summary>
public class EmitterCoercionTableTests
{
    /// <summary>
    /// One row of the coercion table: the target-type shape the emitter keys
    /// on, the value form it rewrites, and this rule's verdict.
    /// </summary>
    /// <param name="Verdict">
    /// <c>refused</c> — the position carries a union element type, so a
    /// foreign variant there must produce TRULIC2099;
    /// <c>declined</c> — no union element type exists in that position, so the
    /// rule has nothing true to say (the reason is recorded and reviewable).
    /// </param>
    private sealed record CoercionRow(
        string TargetShape,
        string ValueForm,
        string Verdict,
        string Reason,
        string? Module = null,
        string? ExpectedRoslynId = null);

    private static readonly CoercionRow[] Table =
    [
        new("alias chain (2+ hops)", "any value", "declined",
            "the hops are spelled out around whatever the value lowers to; the "
            + "chain is a property of the TARGET, and a variant reference in it "
            + "is refused by the row its terminal type selects",
            Module: """
                type Bit: Boolean
                type Flag: Bit

                pure F(flag: Flag): Integer {
                  return 1;
                }
                """),
        new("Uuid / Instant / DateTime / Date / Time / Duration", "string literal", "declined",
            "a string literal is not a variant reference; the target is not a union"),
        new("any T", "untyped None", "declined",
            "`None` lowers to `default(T)` and places no variant"),
        new("Integer / Int64 / Int32 / Decimal", "call (fold seed width pin)", "declined",
            "the target pins a seeded fold's integer-literal seed to the scalar's C# width; a built-in numeric scalar is never a union"),
        new("Bytes", "list literal", "declined",
            "elements lower to `byte`; a Bytes element type is never a union",
            Module: """
                pure F(flag: Boolean): Bytes {
                  return [1, 2, 3];
                }
                """),
        new("List<T>", "list literal", "refused",
            "elements are coerced to T — `TrulicList.Of<T>(…)`",
            Module: """
                pure F(flag: Boolean): List<Status> {
                  return [Other.Nix];
                }
                """,
            ExpectedRoslynId: "CS1503"),
        new("Option<T>", "Some(x)", "refused",
            "the value is coerced to T — `Option.Some<T>(…)`",
            Module: """
                pure F(flag: Boolean): Option<Status> {
                  return Some(Other.Nix);
                }
                """,
            ExpectedRoslynId: "CS0029"),
    ];

    private const string Preamble = """
        module Table.Cell

        union Other {
          Draft
          Active
          Nix
        }

        union Status {
          Draft
          Active
        }
        """;

    [Fact]
    public void EveryCoercionRow_MatchesItsRecordedVerdict()
    {
        var report = new StringBuilder();
        foreach (var row in Table.Where(r => r.Module is not null))
        {
            var module = TrulicParser.Parse(Preamble + "\n\n" + row.Module);
            var fired = SemanticAnalyzer.Analyze([module]).Diagnostics
                .Any(d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
            var expected = row.Verdict == "refused";
            if (fired != expected)
            {
                report.AppendLine(
                    $"Row '{row.TargetShape}' + '{row.ValueForm}' is recorded as {row.Verdict} " +
                    $"({row.Reason}) but TRULIC2099 {(fired ? "fired" : "did not fire")}.");
            }
        }

        Assert.True(report.Length == 0, report.ToString());
    }

    [Fact]
    public void EveryRefusedRow_ReplacesTheRoslynErrorItWouldHaveLeaked()
    {
        // A refusal is only a REPLACEMENT if the unrefused program really was
        // uncompilable — pin the exact CS id per row.
        foreach (var row in Table.Where(r => r.Verdict == "refused"))
        {
            Assert.NotNull(row.ExpectedRoslynId);
            var module = TrulicParser.Parse(Preamble + "\n\n" + row.Module);

            var diag = Assert.Single(
                SemanticAnalyzer.Analyze([module]).Diagnostics,
                d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
            Assert.Equal(DiagnosticSeverity.Error, diag.Severity);

            var emitted = CSharpEmitter.Emit(module).Concat(ManifestEmitter.Emit(module)).ToList();
            var compilation = CSharpCompilation.Create(
                "CoercionRow_" + Guid.NewGuid().ToString("N"),
                emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
                RoslynReferences.Shared,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var peStream = new MemoryStream();
            var result = compilation.Emit(peStream);
            Assert.False(result.Success, $"Row '{row.TargetShape}' was expected to leak {row.ExpectedRoslynId}.");
            Assert.Contains(
                result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
                d => d.Id == row.ExpectedRoslynId);
        }
    }

    [Fact]
    public void CoercionTable_HasExactlyTheEnumeratedTargetShapes()
    {
        // The textual gate: every `targetType is { Name: "X" … }` test in
        // EmitCoerced must appear in the table above. A new coercion shape
        // fails here — a missing ROW — instead of shipping as an unchecked
        // position (PR #624 rounds 2-5 each found one shape at a time).
        var source = File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "CodeGen", "ExpressionEmitter.cs"));
        var body = ExtractEmitCoercedBody(source);

        var names = new SortedSet<string>(StringComparer.Ordinal);
        // An `or`-pattern (`Name: "Integer" or "Int64" …`) keys one coercion
        // on several names — every alternative counts, not just the first.
        foreach (Match m in Regex.Matches(body, @"targetType is \{\s*Name:\s*""(?<n>\w+)""(?:\s+or\s+""(?<n>\w+)"")*"))
        {
            foreach (Capture c in m.Groups["n"].Captures)
                names.Add(c.Value);
        }
        // The string-literal row's SET moved to CommonEmitter, where the
        // manifest emitter reads it too. It is derived from that owner rather
        // than scraped back out of this body. It moved because two consumers
        // each held a list. What is checked HERE is that the body still ROUTES
        // to the owner. A deleted call would otherwise drop the whole set
        // silently, which is the blindness this gate exists for.
        if (Regex.IsMatch(body, @"CommonEmitter\.EmitStringLiteralScalar"))
        {
            foreach (var name in CommonEmitter.StringLiteralScalarNames)
                names.Add(name);
        }
        // The alias-chain row keys on the target's alias CHAIN rather than on
        // any one name (#645), so it has no `Name:` test to find; derive it
        // from the walk it calls.
        if (Regex.IsMatch(body, @"AliasChain\(targetType\)"))
            names.Add("AliasChain");

        var enumerated = new SortedSet<string>(
            ["Uuid", "Instant", "DateTime", "Date", "Time", "Duration", "Bytes", "List", "Option",
             "Integer", "Int64", "Int32", "Decimal", "AliasChain"], StringComparer.Ordinal);

        Assert.True(names.SetEquals(enumerated),
            "ExpressionEmitter.EmitCoerced coerces target shapes {" + string.Join(", ", names) +
            "} but this table enumerates {" + string.Join(", ", enumerated) + "}. " +
            "Add the new shape as a CoercionRow with a verdict (refused / declined + reason) " +
            "and, if refused, a value-position test — do not delete a row to get green.");
    }

    private static string ExtractEmitCoercedBody(string source)
    {
        var start = source.IndexOf("public static string EmitCoerced(", StringComparison.Ordinal);
        Assert.True(start > 0, "EmitCoerced not found — update this gate's anchor.");
        var end = source.IndexOf("public static bool CanEmit(", start, StringComparison.Ordinal);
        Assert.True(end > start, "EmitCoerced end anchor not found — update this gate.");
        return source[start..end];
    }
}
