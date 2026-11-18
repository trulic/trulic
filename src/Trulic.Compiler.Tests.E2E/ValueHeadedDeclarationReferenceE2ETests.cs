using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The #717 boundary between a value-headed path and a declaration
/// reference. The root axis contains every source root from the issue. The
/// binder axis is crossed wherever that root can express it: a transition's
/// arrow holds no <c>let</c>, so only the function root carries one.
/// The roots are the three source roots reported by #717, and the binding and
/// resolution axes are hand-kept. A new root or binder does not enter this
/// issue-bounded cube without an explicit addition.
/// <para>
/// A value name starts lowercase (#1241, D16), so the boundary is the case of
/// the head: <c>tier.Gold</c> is a member of the value <c>tier</c>, and
/// <c>Tier.Gold</c> is the declaration's, beside any binder. A binder spelled
/// like the declaration is refused where it is declared: a parameter or a
/// lambda parameter is <c>TRULIC2165</c>, a pattern names a case
/// (<c>TRULIC2100</c>), and a <c>let</c> does not parse. The same-type cell,
/// once C#'s Color Color reading, is the declaration path beside a value of
/// the declaration's own type.
/// </para>
/// </summary>
public class ValueHeadedDeclarationReferenceE2ETests
{
    private static readonly string[] Roots = ["function", "transition-check", "transition-update"];
    private static readonly string[] Bindings = ["parameter", "let", "lambda", "pattern"];
    private static readonly string[] Resolutions = ["invalid-value", "valid-value", "static", "same-type"];

    private static readonly (string Root, string Binding)[] ExpressibleSites =
    [
        ("function", "parameter"),
        ("function", "let"),
        ("function", "lambda"),
        ("function", "pattern"),
        ("transition-check", "parameter"),
        ("transition-check", "lambda"),
        ("transition-check", "pattern"),
        ("transition-update", "parameter"),
        ("transition-update", "lambda"),
        ("transition-update", "pattern"),
    ];

    public static TheoryData<string, string> InvalidValueCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (root, binding) in ExpressibleSites)
            data.Add(root, binding);
        return data;
    }

    /// <summary>Every site that can spell the declaration's name as a
    /// binder, crossed with each resolution that binds a value.</summary>
    public static TheoryData<string, string, string> CollidingBinderCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (root, binding) in ExpressibleSites)
        foreach (var resolution in new[] { "invalid-value", "valid-value", "same-type" })
            if (binding != "let")
                data.Add(root, binding, resolution);
        return data;
    }

    public static TheoryData<string, string, string> LegalCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (root, binding) in ExpressibleSites)
        foreach (var resolution in new[] { "valid-value", "static", "same-type" })
            data.Add(root, binding, resolution);
        return data;
    }

    [Fact]
    public void Axes_BoundTheSourceExpressibleCubeAndOutcomes()
    {
        Assert.Equal(["function", "transition-check", "transition-update"], Roots);
        Assert.Equal(["parameter", "let", "lambda", "pattern"], Bindings);
        Assert.Equal(["invalid-value", "valid-value", "static", "same-type"], Resolutions);
        Assert.Equal(10, ExpressibleSites.Length);
        Assert.Equal(10, InvalidValueCells().Count);
        Assert.Equal(30, LegalCells().Count);
        Assert.Equal(27, CollidingBinderCells().Count);
        Assert.Equal(40, InvalidValueCells().Count + LegalCells().Count);
        Assert.Equal(48, LegalCells()
            .Sum(cell => (string)cell[0] == "function" ? 1 : 2));

        Assert.Equal(
            [("transition-check", "let"), ("transition-update", "let")],
            Roots.SelectMany(root => Bindings.Select(binding => (root, binding)))
                .Except(ExpressibleSites)
                .ToArray());

        var rejection = Assert.Throws<ParseException>(() => TrulicParser.Parse("""
            module Test.Axis
            pure Probe(): Integer {
              let Tier = 1;
              return Tier;
            }
            """));
        Assert.Contains("expected an identifier after `let`", rejection.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(InvalidValueCells))]
    public void AResolvedValueWithNoMember_IsRefusedAtTheMember(
        string root, string binding)
    {
        var source = Source(root, binding, "invalid-value");
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UndeclaredMember, error.Code);
        Assert.Equal("Member 'Gold' is not declared for this value", error.Message);
        Assert.Equal(OffendingGold(source, "tier"), error.Location);
    }

    /// <summary>
    /// A binder spelled like the declaration is refused once, where it is
    /// declared. A parameter or a lambda parameter is <c>TRULIC2165</c>, and
    /// its reads still resolve to it, so the only other error is the one the
    /// renamed program keeps: a member the value does not declare. In a
    /// pattern the spelling is a case, and the payload's type declares no such
    /// case (<c>TRULIC2100</c>).
    /// </summary>
    [Theory]
    [MemberData(nameof(CollidingBinderCells))]
    public void ABinderSpelledLikeTheDeclaration_IsRefusedAtTheBinder(
        string root, string binding, string resolution)
    {
        var source = Source(root, binding, resolution, binder: "Tier");
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();

        string[] expected = binding == "pattern"
            ? [DiagnosticCodes.UnknownVariantPattern]
            : resolution == "invalid-value"
                ? [DiagnosticCodes.PascalCaseValueName, DiagnosticCodes.UndeclaredMember]
                : [DiagnosticCodes.PascalCaseValueName];
        Assert.Equal(expected, errors.Select(error => error.Code).ToArray());
        if (binding != "pattern")
            Assert.Contains("rename it to 'tier'", errors[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(LegalCells))]
    public void ValueMembersAndDeclarationReferences_CompileAndRun(
        string root, string binding, string resolution)
    {
        var source = Source(root, binding, resolution);
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var emitted = CodeGenPipeline.EmitProject([module], ["Cell.trulic"], config: null).ToList();
        Assert.NotEmpty(emitted);
        var compilation = CSharpCompilation.Create(
            "ValueHeadedPath_" + Guid.NewGuid().ToString("N"),
            emitted.Select(output => CSharpSyntaxTree.ParseText(output.SourceText, path: output.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);

        using var stream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(
            compilation, stream, emitted,
            $"Legal {root}/{binding}/{resolution} cell did not compile");
        stream.Position = 0;
        var assembly = Assembly.Load(stream.ToArray());
        var entries = EmittedManifest.EntriesIn(assembly);
        Assert.Equal(root == "function" ? 1 : 2, entries.Count);
        foreach (var entry in entries)
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            Assert.Equal(VerifyOutcome.Pass, context.Outcome);
        }
    }

    private static string Source(string root, string binding, string resolution, string binder = "tier")
    {
        Assert.Contains(root, Roots);
        Assert.Contains(binding, Bindings);
        Assert.Contains(resolution, Resolutions);

        var colliding = resolution != "static";
        if (!colliding)
            binder = "value";
        var binderType = resolution switch
        {
            "invalid-value" => "Integer",
            "valid-value" => "Box",
            "static" => "Integer",
            "same-type" => "Tier",
            _ => throw new ArgumentOutOfRangeException(nameof(resolution)),
        };
        var binderValue = resolution switch
        {
            "valid-value" => "Box.Sample",
            "same-type" => "Tier.Basic",
            _ => "1",
        };
        var memberValue = resolution == "valid-value" ? "Tier.Basic" : "Tier.Gold";
        var otherValue = resolution == "valid-value" ? "Tier.Gold" : "Tier.Basic";
        // The value resolutions read the binder's member; the others read
        // the declaration's, beside a binder of another spelling.
        var predicate = resolution is "invalid-value" or "valid-value"
            ? $"{binder}.Gold == expected"
            : "Tier.Gold == expected";

        return root == "function"
            ? FunctionSource(binding, binder, binderType, binderValue, predicate, memberValue)
            : TransitionSource(
                root, binding, binder, binderType, binderValue, predicate,
                memberValue, otherValue);
    }

    private static string FunctionSource(
        string binding, string binder, string binderType, string binderValue,
        string predicate, string memberValue)
    {
        var parameters = binding switch
        {
            "parameter" => $"{binder}: {binderType}, expected: Tier",
            "pattern" => "holder: Holder, expected: Tier",
            _ => "expected: Tier",
        };
        var arguments = binding switch
        {
            "parameter" => $"{binderValue}, {memberValue}",
            "pattern" => $"{HolderValue(binderType, binderValue)}, {memberValue}",
            _ => memberValue,
        };
        var result = binding switch
        {
            "lambda" => $"[{binderValue}].any({binder} => {predicate})",
            "pattern" => $"match holder {{ {HolderPattern(binderType, binder)} => {predicate}\n_ => false }}",
            _ => predicate,
        };

        var body = binding == "let"
            ? $"let {binder} = {binderValue};\n  return {result};"
            : $"return {result};";
        return $$"""
            module Test.ValueHeadedPath
            {{Declarations}}
            pure Probe({{parameters}}): Boolean
              verify "value path" { ({{arguments}}) == true }
            {
              {{body}}
            }
            """;
    }

    private static string TransitionSource(
        string root, string binding, string binder, string binderType,
        string binderValue, string predicate, string memberValue, string otherValue)
    {
        var parameters = binding == "parameter" ? $"{binder}: {binderType}, expected: Tier" : "expected: Tier";
        var memberArguments = binding == "parameter" ? $", {binderValue}, {memberValue}" : $", {memberValue}";
        var otherArguments = binding == "parameter" ? $", {binderValue}, {otherValue}" : $", {otherValue}";
        var payload = binding == "pattern" ? HolderValue(binderType, binderValue) : "Holder.Number(1)";
        var condition = binding switch
        {
            "lambda" => $"[{binderValue}].any({binder} => {predicate})",
            "pattern" => $"match Payload {{ {HolderPattern(binderType, binder)} => {predicate}\n_ => false }}",
            _ => predicate,
        };
        var arrow = root == "transition-check"
            ? $"check {condition} rejects Bad.Blocked"
            : $"with {{ Level: if ({condition}) {{ WhenTrue }} else {{ WhenFalse }} }}";
        var memberOutcome = root == "transition-update"
            ? $"is {{ Level: {memberValue}, Status: DoorState.Shut }}"
            : "is { Status: DoorState.Shut }";
        var otherOutcome = root == "transition-update"
            ? $"is {{ Level: {otherValue}, Status: DoorState.Shut }}"
            : "rejects Bad.Blocked";

        return $$"""
            module Test.ValueHeadedPath
            {{Declarations}}
            union DoorState {
              Open
              Shut
            }
            error Bad {
              Blocked
            }
            shape Door {
              Level: Tier
              WhenTrue: Tier
              WhenFalse: Tier
              Payload: Holder
              Status: DoorState

              example Opened {
                Level: {{otherValue}}
                WhenTrue: {{memberValue}}
                WhenFalse: {{otherValue}}
                Payload: {{payload}}
                Status: DoorState.Open
              }

              transitions on Status {
                verify "value path" {
                  Close(Door.Opened{{memberArguments}}) {{memberOutcome}}
                  Close(Door.Opened{{otherArguments}}) {{otherOutcome}}
                }

                Close({{parameters}}) {
                  Open => Shut
                    {{arrow}}
                }
              }
            }
            """;
    }

    private const string Declarations = """
        union Tier {
          Gold
          Basic
        }
        shape Box {
          Gold: Tier
          example Sample {
            Gold: Tier.Basic
          }
        }
        union Holder {
          Number(Value: Integer)
          Boxed(Value: Box)
          Tiered(Value: Tier)
        }
        """;

    private static string HolderValue(string type, string value) => type switch
    {
        "Box" => $"Holder.Boxed({value})",
        "Tier" => $"Holder.Tiered({value})",
        _ => $"Holder.Number({value})",
    };

    private static string HolderPattern(string type, string binder) => type switch
    {
        "Box" => $"Boxed({binder})",
        "Tier" => $"Tiered({binder})",
        _ => $"Number({binder})",
    };

    private static Trulic.Compiler.Ast.SourceLocation OffendingGold(string source, string head)
    {
        var offset = source.LastIndexOf(head + ".Gold", StringComparison.Ordinal);
        Assert.True(offset >= 0);
        offset += head.Length + 1;
        var prefix = source[..offset];
        return new Trulic.Compiler.Ast.SourceLocation(
            prefix.Count(character => character == '\n') + 1,
            offset - prefix.LastIndexOf('\n'));
    }
}
