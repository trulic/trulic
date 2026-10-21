using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A value whose arithmetic holds a <c>rounded</c> term or a <c>/</c> (#749),
/// at every governed scalar slot (<see cref="ScalarSlotFit.GovernedNames"/>),
/// at a return, a call argument, a <c>let</c> that is returned and a
/// <c>let</c> that is rounded again. The binder
/// types neither term where it stands, so the slot rules read the type the
/// emitter writes (<c>ExpressionTypes.HostArithmeticType</c>).
/// <para>
/// The oracle is the host, read independently of the rules: each program is
/// emitted and compiled whatever analysis says. Analysis refuses exactly
/// where the host refuses, with TRULIC2115 or, for a direct division at an
/// integer slot, TRULIC2076, and is silent where the host compiles.
/// </para>
/// </summary>
public class RoundedResultSlotGridTests
{
    /// <summary>The value axis: each kind of result the rounding and
    /// division rules tell apart, alone, inside a sum and among the results
    /// of a branch, a <c>match</c> arm's own binder among them. It is
    /// hand-kept, read off <c>Rounding.ResultIsWhole</c> and
    /// <c>ExpressionTypes.HostArithmeticType</c>, and nothing enumerates it: a
    /// value form those rules type differently and that is missing here is
    /// never compiled against the host. The position axis is hand-kept
    /// too.</summary>
    private static readonly (string Id, string Value)[] Values =
    [
        ("whole-of-decimal", "d rounded HalfUp to 0"),
        ("whole-grid-of-integer", "n rounded HalfUp by 10"),
        ("whole-grid-of-int32", "k rounded HalfUp by 10"),
        ("whole-grid-of-decimal", "d rounded HalfUp by 10"),
        ("places", "d rounded HalfUp to 2"),
        ("fractional-grid-of-integer", "n rounded HalfUp by 0.3"),
        ("quotient", "n / 4"),
        ("rounded-quotient", "n / 4 rounded Floor to 0"),
        ("whole-term-in-sum", "n + (d rounded HalfUp to 0)"),
        ("places-term-in-sum", "n + (d rounded HalfUp to 2)"),
        ("quotient-in-sum", "n + d / 2"),
        ("whole-grid-of-mixed-branch", "(if (n > 0) { n } else { k }) rounded HalfUp by 10"),
        ("mixed-branch-of-whole-term", "if (n > 0) { k } else { d rounded HalfUp to 0 }"),
        ("mixed-branch-of-places-term", "if (n > 0) { k } else { d rounded HalfUp to 2 }"),
        ("arm-binder-branch-of-whole-term", "match o { Some(j) => j, None => d rounded HalfUp to 0 }"),
        ("whole-grid-of-arm-binder-branch", "(match o { Some(j) => j, None => n }) rounded HalfUp by 10"),
    ];

    /// <summary>The position axis. A banded <c>let</c> rounds the name again,
    /// so the type the <c>let</c> infers decides the outer result.</summary>
    private static readonly string[] Positions = ["return", "argument", "let", "banded-let"];

    private static readonly HashSet<string> SlotCodes =
        new(StringComparer.Ordinal) { DiagnosticCodes.ScalarSlotTypeMismatch, DiagnosticCodes.DivisionResultRequiresExplicitRounding };

    [Theory]
    [MemberData(nameof(Cells))]
    public void ARoundedOrDividedValue_FitsASlotExactlyWhereTheHostAccepts(string value, string position, string slot)
    {
        var expression = Values.Single(entry => entry.Id == value).Value;
        var body = position switch
        {
            "return" => $"return {expression};",
            "argument" => $"return Echo({expression});",
            "let" => $"let m = {expression};\n  return m;",
            "banded-let" => $"let m = {expression};\n  return m rounded HalfUp by 10;",
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        var module = TrulicParser.Parse($$"""
            module Test.RoundedSlot

            pure Echo(v: {{slot}}): {{slot}} {
              return v;
            }

            pure F(n: Integer, k: Int32, d: Decimal, o: Option<Int32>): {{slot}} {
              {{body}}
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .ToList();
        var hostRefuses = HostRefuses(module);

        Assert.True(
            errors.All(SlotCodes.Contains) && (errors.Count > 0) == hostRefuses,
            $"`{expression}` at a `{slot}` slot ({position}): analysis gives [{string.Join(", ", errors)}], "
            + $"and the host {(hostRefuses ? "refuses" : "compiles")} it.");
    }

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (id, _) in Values)
            foreach (var position in Positions)
                foreach (var slot in ScalarSlotFit.GovernedNames.Order(StringComparer.Ordinal))
                    data.Add(id, position, slot);
        return data;
    }

    private static bool HostRefuses(Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "RoundedSlot_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new System.IO.MemoryStream();
        return !compilation.Emit(stream).Success;
    }
}
