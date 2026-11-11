using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A qualified name in a pattern over a subject that has no variants is
/// refused (#1080, TRULIC2131). A C# <c>switch</c> pattern takes a constant,
/// and a Trulic qualified name there is a value or a variant of another union,
/// so the host refused every such program: CS9135 for a value path, CS1061 for
/// one with an intrinsic segment, CS0029 for a variant.
/// <para>
/// Three axes: the subject type, derived from the built-in type table plus a
/// declared shape and a declared entity; the pattern spelling; and the pattern position. Each refused
/// cell also emits the program and asserts the host refuses it, so the rule
/// never turns away a program that compiles. The language has no or-pattern,
/// so that position does not exist. The spelling and position axes are
/// hand-kept: a pattern position the language adds is not crossed here until a
/// cell names it, and an untested position can refuse a program or miss one
/// unseen. <see cref="PatternPositionGridTests"/> crosses every position,
/// the <c>Option</c> payload included, with each kind of subject.
/// </para>
/// </summary>
public sealed class ValuePathPatternTests : IDisposable
{
    private const string Code = "TRULIC2131";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-value-path-pattern-" + Guid.NewGuid().ToString("N"));

    public ValuePathPatternTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Header = """
        module Test.ValuePath

        shape Holder {
          Count: Integer
          Label: String

          example Sample {
            Count: 3
            Label: "abc"
          }
        }

        entity Ticket {
          Id: Uuid
          N: Integer
        }

        union Status {
          Draft
          Ready(N: Integer)
        }

        union Wrap {
          W(V: Integer)
        }


        """;

    /// <summary>The spellings a qualified pattern can take that name no
    /// variant of the subject: a value path, the same path with an intrinsic
    /// segment, and a variant of another union.</summary>
    private static readonly string[] Spellings =
        ["Holder.Sample.Count", "Holder.Sample.Label.Length", "Status.Draft"];

    /// <summary>The built-in types a function cannot take as a parameter, each
    /// with the reason. Every other built-in is a subject.</summary>
    private static readonly Dictionary<string, string> NotASubject = new(StringComparer.Ordinal)
    {
        ["ExternFault"] = "an extern fault is the error of an extern call, and no parameter declares one",
        ["Collation"] = "a contextual capability, which no parameter may declare (TRULIC2004)",
    };

    /// <summary>
    /// The subject axis: every built-in type with no variants, from
    /// <see cref="SymbolTable"/>'s table and the variant-domain owner, and the
    /// declared types of <see cref="Header"/>. The built-in unions are the other
    /// half and answer to TRULIC2098 and TRULIC2100.
    /// </summary>
    private static IEnumerable<string> NonUnionSubjects() =>
        SymbolTable.BuiltInTypeNames
            .Where(name => !NotASubject.ContainsKey(name))
            .Where(name => !BuiltInUnions().Contains(name))
            .Concat(DeclaredSubjects)
            .OrderBy(name => name, StringComparer.Ordinal);

    /// <summary>The shape and the entity of <see cref="Header"/>. A value of
    /// either takes no literal and no comparison as a pattern.</summary>
    private static readonly string[] DeclaredSubjects = ["Holder", "Ticket"];

    /// <summary>The built-ins whose pattern takes a literal and a comparison:
    /// the ordered numbers.</summary>
    private static readonly HashSet<string> TakesLiteralAndComparison =
        new(["Decimal", "Integer", "Rational"], StringComparer.Ordinal);

    /// <summary>The built-ins whose pattern takes a literal and no comparison:
    /// the host refuses a relational pattern over <c>bool</c> and <c>string</c>
    /// (CS8781). Every other subject has no literal spelling (TRULIC2101) or is
    /// a shape or an entity, and takes only <c>_</c>.</summary>
    private static readonly HashSet<string> TakesLiteralOnly =
        new(["Boolean", "String"], StringComparer.Ordinal);

    /// <summary>The remedy the message must name for a value of
    /// <paramref name="type"/>. A payload position also takes a name that
    /// binds it, as in <c>W(h)</c>; the top level of an arm takes none.</summary>
    private static string Remedy(string type, bool atPayload)
    {
        var forms = new List<string>();
        if (atPayload) forms.Add("a name that binds it");
        if (TakesLiteralAndComparison.Contains(type)) forms.AddRange(["a literal", "a comparison"]);
        else if (TakesLiteralOnly.Contains(type)) forms.Add("a literal");
        forms.Add("`_`");
        return forms.Count == 1
            ? "only `_`"
            : string.Join(", ", forms.Take(forms.Count - 1)) + " or " + forms[^1];
    }

    /// <summary>The whole TRULIC2131 message.</summary>
    private static string Message(string spelling, string position, string type, bool atPayload) =>
        $"Pattern '{spelling}' is not a variant of {position}, whose type "
        + $"'{type}' has no variants. A pattern over a value of type '{type}' is "
        + Remedy(type, atPayload) + "; compare with a value in an `if` instead.";

    private static HashSet<string> BuiltInUnions() =>
        VariantDomains.BuiltInUnionDomains.Concat(VariantDomains.BuiltInErrorDomains)
            .Select(domain => domain.Name)
            .ToHashSet(StringComparer.Ordinal);

    public static TheoryData<string, string> SubjectCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var subject in NonUnionSubjects())
            foreach (var spelling in Spellings)
                data.Add(subject, spelling);
        return data;
    }

    [Fact]
    public void TheSubjectAxis_IsTheBuiltInTableAShapeAndAnEntity()
    {
        var builtIns = SymbolTable.BuiltInTypeNames.ToHashSet(StringComparer.Ordinal);
        Assert.Empty(NotASubject.Keys.Except(builtIns));
        Assert.Empty(DeclaredSubjects.Intersect(builtIns));
        Assert.Equal(16, NonUnionSubjects().Count());
    }

    [Theory]
    [MemberData(nameof(SubjectCells))]
    public void AQualifiedPatternOverASubjectWithNoVariants_IsRefused(string subject, string spelling)
    {
        var source = Header + $$"""
            pure F(n: {{subject}}): Integer {
              return match n {
                {{spelling}} => 1
                _ => 0
              };
            }
            """;

        AssertRefusedAndHostRefuses(
            source, subject, spelling,
            Message(spelling, "the match subject 'n'", subject, atPayload: false));
    }

    /// <summary>One subject of each remedy class: an ordered number, a type
    /// with a literal and no comparison, a type with no literal, and a shape.</summary>
    private static readonly string[] RemedyClassSubjects = ["Integer", "String", "Uuid", "Holder"];

    /// <summary>The pattern positions: a top-level arm, a <c>table</c> row,
    /// and a variant payload in each spelling the language writes. Each is the
    /// template, whether it is a payload, and how the message names it.</summary>
    private static readonly (string Name, string Template, bool AtPayload, string Position)[] Positions =
    [
        ("arm", "match n {\n    {0} => 1\n    _ => 0\n  }", false, "the match subject 'n'"),
        ("table-row", "table (n) {\n    ({0}) => 1\n    (_) => 0\n  }", false, "the table input 'n'"),
        ("payload", "match w {\n    S({0}) => 1\n    _ => 0\n  }", true, "the pattern position 'S(1)'"),
        ("qualified-payload", "match w {\n    Slot.S({0}) => 1\n    _ => 0\n  }", true,
            "the pattern position 'S(1)'"),
        ("named-payload", "match w {\n    S { V: {0} } => 1\n    _ => 0\n  }", true,
            "the pattern position 'S.V'"),
    ];

    public static TheoryData<string, string> PositionCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var position in Positions)
            foreach (var subject in RemedyClassSubjects)
                data.Add(position.Name, subject);
        return data;
    }

    /// <summary>
    /// The pattern positions crossed with the remedy classes, because the
    /// remedy depends on both: a payload position binds a name, and the top
    /// level of an arm does not. The position's type comes from
    /// <c>Binding/PatternPositions</c> over the typed table, the owner every slot consumer reads.
    /// </summary>
    [Theory]
    [MemberData(nameof(PositionCells))]
    public void EveryPatternPosition_IsJudged(string positionName, string subject)
    {
        var position = Positions.Single(p => p.Name == positionName);
        foreach (var spelling in Spellings)
        {
            var source = Header + $$"""
                union Slot {
                  S(V: {{subject}})
                }

                pure F(n: {{subject}}, w: Slot): Integer {
                  return {{position.Template.Replace("{0}", spelling, StringComparison.Ordinal)}};
                }
                """;

            AssertRefusedAndHostRefuses(
                source, $"{positionName} over {subject}", spelling,
                Message(spelling, position.Position, subject, position.AtPayload));
        }
    }

    /// <summary>
    /// The whole message, so its claims stay true: the pattern, the subject and
    /// its type, and what a pattern over that type may be.
    /// </summary>
    [Fact]
    public void TheRefusal_NamesThePatternTheSubjectAndTheRemedy()
    {
        var source = Header + """
            pure F(n: Integer): Integer {
              return match n {
                Holder.Sample.Count => 1
                _ => 0
              };
            }
            """;
        var diagnostic = Assert.Single(Errors(source));
        var line = 1 + Array.FindIndex(
            source.Split('\n'), l => l.Contains("Holder.Sample.Count =>", StringComparison.Ordinal));

        Assert.Equal(Code, diagnostic.Code);
        Assert.Equal(
            "Pattern 'Holder.Sample.Count' is not a variant of the match subject 'n', whose type "
            + "'Integer' has no variants. A pattern over a value of type 'Integer' is a literal, "
            + "a comparison or `_`; compare with a value in an `if` instead.",
            diagnostic.Message);
        Assert.Equal(new Ast.SourceLocation(line, 5), diagnostic.Location);
    }

    [Fact]
    public void TheRefusal_IsNonOverridable()
    {
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, Code));
    }

    /// <summary>
    /// What stays legal, run end to end: a variant over its own union and over
    /// a subject spelled like its union less the case (a value name starts
    /// lowercase, #1241 D16, so the Color Color spelling is no value), a
    /// literal, a comparison and a payload pattern. No diagnostic at any
    /// severity, and every row verifies. <paramref name="miss"/> is an input
    /// the pattern does not match, so the fallback arm has its row (#302).
    /// </summary>
    [Theory]
    [InlineData("s: Status", "Status.Draft", "Status.Draft", "Status.Ready(1)")]
    [InlineData("s: Status", "Draft", "Status.Draft", "Status.Ready(1)")]
    [InlineData("status: Status", "Status.Draft", "Status.Draft", "Status.Ready(1)")]
    [InlineData("s: Integer", "3", "3", "0")]
    [InlineData("s: Integer", "(> 2)", "3", "0")]
    [InlineData("s: Wrap", "W(3)", "Wrap.W(3)", "Wrap.W(4)")]
    [InlineData("s: Wrap", "Wrap.W(3)", "Wrap.W(3)", "Wrap.W(4)")]
    public void APatternTheHostLowers_StaysSilentAndRuns(string parameter, string pattern, string input, string miss)
    {
        var subject = parameter.Split(':')[0];
        AssertRuns(("M.trulic", Header + $$"""
            pure F({{parameter}}): Integer
              verify "matches" {
                ({{input}}) == 1
                ({{miss}}) == 0
              }
            {
              return match {{subject}} {
                {{pattern}} => 1
                _ => 0
              };
            }
            """));
    }

    /// <summary>The remedy a payload position names: a name that binds the
    /// payload, here a shape, runs.</summary>
    [Fact]
    public void ANameThatBindsAPayload_StaysSilentAndRuns()
    {
        AssertRuns(("M.trulic", Header + """
            union Slot {
              S(V: Holder)
            }

            pure F(w: Slot): Integer
              verify "binds" {
                (Slot.S(Holder.Sample)) == 3
              }
            {
              return match w {
                S(h) => h.Count
              };
            }
            """));
    }

    [Fact]
    public void AVariantOfAnImportedUnion_StaysSilentAndRuns()
    {
        AssertRuns(
            ("Lib.trulic", """
                module Test.Lib

                union Phase {
                  Open
                  Closed
                }
                """),
            ("App.trulic", """
                module Test.App

                import Test.Lib as L

                pure F(p: Phase): Integer
                  verify "matches" {
                    (Phase.Open) == 1
                    (Phase.Closed) == 0
                  }
                {
                  return match p {
                    L.Phase.Open => 1
                    _ => 0
                  };
                }
                """));
    }

    /// <summary>A variant of each built-in union over its own union, from the
    /// variant-domain owner, so a built-in union added there is crossed here.
    /// The second variant is the row the fallback arm owes (#302).</summary>
    public static TheoryData<string, string, string> BuiltInUnionVariants()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var domain in VariantDomains.BuiltInUnionDomains)
            data.Add(domain.Name, domain.EffectiveVariants[0].Name, domain.EffectiveVariants[1].Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(BuiltInUnionVariants))]
    public void AVariantOfABuiltInUnion_StaysSilentAndRuns(string union, string variant, string other)
    {
        var path = $"{union}.{variant}";
        AssertRuns(("M.trulic", Header + $$"""
            pure F(s: {{union}}): Integer
              verify "matches" {
                ({{path}}) == 1
                ({{union}}.{{other}}) == 0
              }
            {
              return match s {
                {{path}} => 1
                _ => 0
              };
            }
            """));
    }

    /// <summary>
    /// A subject that is a rejecting call is the handling form (language
    /// reference §4.2): a qualified arm is judged against the callee's error
    /// union, not the success type, so a kind of that union is silent. A
    /// function call and a civil conversion are both crossed
    /// (<c>probes/860-match-handles-a-rejecting-call</c>).
    /// </summary>
    [Fact]
    public void ARejectionKindOverARejectingCall_IsJudgedAgainstTheErrorUnion()
    {
        var source = Header + """
            error MathError {
              DivideByZero
            }

            pure Predecessor(n: Integer): Integer
              rejects MathError
              check n > 0 rejects MathError.DivideByZero
            {
              return n - 1;
            }

            pure F(n: Integer): Integer {
              return match Predecessor(n) {
                MathError.DivideByZero => 1
                _ => 0
              };
            }

            pure G(local: LocalDateTime, zone: Zone): Integer {
              return match local.at(zone) {
                DaylightSavingFault.SkippedByDaylightSaving => 1
                _ => 0
              };
            }
            """;

        Assert.DoesNotContain(Errors(source), d => d.Code == Code);
    }

    [Fact]
    public void TheBuiltInUnionAxis_HasTwoUnions() =>
        Assert.Equal(2, VariantDomains.BuiltInUnionDomains.Count);

    private void AssertRefusedAndHostRefuses(
        string source, string described, string spelling, string? message = null)
    {
        var errors = Errors(source);
        Assert.True(errors.Count == 1 && errors[0].Code == Code,
            $"`{spelling}` at {described}: expected one {Code}, got "
            + $"[{string.Join(", ", errors.Select(e => $"{e.Code} {e.Message}"))}].");
        if (message is not null) Assert.Equal(message, errors[0].Message);

        var host = HostRefusals(TrulicParser.Parse(source));
        Assert.True(host.Count > 0,
            $"`{spelling}` at {described} compiles in the host, so {Code} refuses a working program.");
    }

    private void AssertRuns(params (string File, string Source)[] modules)
    {
        foreach (var (file, source) in modules)
            File.WriteAllText(Path.Combine(_root, file), source.ReplaceLineEndings("\n"));

        var run = VerifyRunner.Run(_root);

        Assert.Empty(run.Diagnostics);
        Assert.NotEmpty(run.Results);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    /// <summary>The host's error codes for the emitted program. An emitter
    /// that will not lower a refused program counts as a host refusal.</summary>
    private static List<string> HostRefusals(Ast.ModuleDecl module)
    {
        List<(string HintName, string SourceText)> emitted;
        try
        {
            emitted = CSharpEmitter.Emit(module).ToList();
        }
        catch (UnlowerableMemberException)
        {
            return ["UnlowerableMember"];
        }
        var compilation = CSharpCompilation.Create(
            "ValuePath_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        return compilation.Emit(stream).Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
