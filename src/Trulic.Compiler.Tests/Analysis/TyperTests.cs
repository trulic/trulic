using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The typing pass (#1241): one table per module that types every value,
/// resolves every name and records the conversion at every slot, and one
/// error at each hole it cannot fill (TRULIC2157). A pattern that compares
/// with a value that is not a constant is TRULIC2158.
/// </summary>
public class TyperTests
{
    private static AnalysisResult Analyze(params string[] sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList());

    private static List<Diagnostic> Errors(params string[] sources) =>
        Analyze(sources).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static (BoundFacts Typed, ParsedModule Module) Table(AnalysisResult result, string moduleName)
    {
        var module = result.Analyses!.Modules.Single(m => m.Name == moduleName);
        return (result.Analyses.For(module).Facts, module);
    }

    private static IEnumerable<SyntaxView> Nodes(ParsedModule module)
    {
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            foreach (var node in Descendants(root.Node))
                yield return node;
    }

    private static IEnumerable<SyntaxView> Descendants(SyntaxView node)
    {
        yield return node;
        foreach (var child in SyntaxWalk.Children(node))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }

    private static string Name(BoundType? type) =>
        type is null ? "Error"
        : type.TypeArguments.Count == 0 ? type.Name.Head
        : type.Name.Head + "<" + string.Join(", ", type.TypeArguments.Select(Name)) + ">";

    [Fact]
    public void AFactsBinding_ReadsTheHandledVariantsPayload()
    {
        // Re-expressed from a projection handler (#744, D5): a fact's binding
        // is the handled variant, so its payload field is the field's type.
        var result = Analyze("""
            module Test.Events

            type Flag: Boolean

            union Events {
              Toggled(Enabled: Flag)
              Reset
            }

            shape Tally {
              Count: Integer

              transitions {
                init { Count: 0 }

                Events {
                  Toggled evt: _ => with {
                    Count: match evt.Enabled {
                      true => 1
                      false => 2
                    }
                  }
                  Reset: _ => with { Count: 0 }
                }

                verify "toggles" {
                  [Events.Toggled(true)] is { Count: 1 }
                  [Events.Reset] is { Count: 0 }
                }
              }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var (typed, module) = Table(result, "Test.Events");
        var enabled = Nodes(module).OfType<MemberAccessExpressionSyntax>().Single(m => m.MemberName == "Enabled");
        Assert.Equal("Flag", Name(typed.TypeOf(enabled)));
    }

    [Fact]
    public void AnExampleThroughAnImportQualifier_IsTheExamplesType()
    {
        var result = Analyze(
            """
            module Lib.Items

            shape Item {
              Total: Integer

              example Ex {
                Total: 4
              }
            }

            pure LibTotal(i: Item): Integer
            {
              return i.Total

              verify "lib" {
                (Item.Ex) == 4
              }
            }
            """,
            """
            module App.Q

            import Lib.Items as L { LibTotal, Item }

            pure T(i: Item): Integer
            {
              return L.LibTotal(i)

              verify "a" {
                (L.Item.Ex) == 4
              }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var (typed, module) = Table(result, "App.Q");
        var example = Nodes(module).OfType<QualifiedNameExpressionSyntax>().Single(q => q.Parts[^1] == "Ex");
        Assert.Equal(new BoundTypeIdentity.Declared("Lib.Items", "Item"), typed.TypeOf(example)!.Identity);
        var callee = Nodes(module).OfType<QualifiedNameExpressionSyntax>().Single(q => q.Parts[^1] == "LibTotal");
        Assert.Equal(new Symbol.Declaration("Lib.Items", "LibTotal"), typed.SymbolOf(callee));
    }

    [Theory]
    [InlineData("n > 0 ? k : n", "Integer")]
    [InlineData("n > 0 ? k : d", "Decimal")]
    [InlineData("match o { Some(j) => j, None => n }", "Integer")]
    [InlineData("n > 0 ? d : k", "Decimal")]
    public void BranchesNoSlotTypes_JoinAtTheWiderNumber(string branch, string joined)
    {
        var result = Analyze($$"""
            module Test.Join

            pure F(n: Integer, k: Integer, d: Decimal, o: Option<Integer>): Integer
            {
              let m = {{branch}}
              return 0
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeNotInferred);
        var (typed, module) = Table(result, "Test.Join");
        var let = Nodes(module).OfType<LetStatementSyntax>().Single();
        Assert.Equal(joined, Name(typed.TypeOf(let)));
    }

    /// <summary>A function only a module this one does not import declares
    /// names nothing here (review N7): the call has no symbol and no type,
    /// and the rule that refuses an undefined function owns the error. With
    /// the import, the same call is that function.</summary>
    [Fact]
    public void AFunctionNoImportReaches_NamesNothing()
    {
        const string Library = """
            module Test.Library

            pure Twice(n: Integer): Integer
            {
              return n * 2

              verify "two" { (1) == 2 }
            }
            """;
        const string Consumer = """
            module Test.Consumer@IMPORT@

            pure F(n: Integer): Integer
            {
              return Twice(n);

              verify "two" { (1) == 2 }
            }
            """;
        var unimported = Analyze(Library, Consumer.Replace("@IMPORT@", "", StringComparison.Ordinal));
        var (typed, module) = Table(unimported, "Test.Consumer");
        var call = Nodes(module).OfType<CallExpressionSyntax>().Single();
        Assert.Null(typed.SymbolOf(call.Target!));
        Assert.Null(typed.TypeOf(call));
        Assert.Contains(unimported.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Location.Line == 5);

        var imported = Analyze(Library, Consumer.Replace("@IMPORT@", "\nimport Test.Library", StringComparison.Ordinal));
        (typed, module) = Table(imported, "Test.Consumer");
        call = Nodes(module).OfType<CallExpressionSyntax>().Single();
        Assert.Equal(new Symbol.Declaration("Test.Library", "Twice"), typed.SymbolOf(call.Target!));
        Assert.Equal("Integer", Name(typed.TypeOf(call)));
        Assert.DoesNotContain(imported.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// A row's subject keyword is typed as the call only where it applies the
    /// function (<see cref="SubjectApplications.AppliedFunction"/>): a bare
    /// <c>it</c> over a function that takes no arguments, and <c>it(…)</c>, are
    /// the function's result; a bare <c>it</c> over one that takes an argument
    /// is no call and has no type (TRULIC2128 refuses it).
    /// </summary>
    [Theory]
    [InlineData("pure F(n: Integer): Integer", "(1) == it(1) - 0", "Integer")]
    [InlineData("pure F(): Integer", "() == it - 0", "Integer")]
    [InlineData("pure F(n: Integer): Integer", "(1) == it - 0", "Error")]
    public void TheSubjectKeyword_IsTypedOnlyWhereItAppliesTheFunction(string header, string row, string type)
    {
        var result = Analyze($$"""
            module Test.Subject

            {{header}}
            {
              return 1;

              verify "rows" {
                {{row}}
              }
            }
            """);
        var (typed, module) = Table(result, "Test.Subject");
        var subject = Nodes(module).Single(node => node is CallExpressionSyntax { Target: ItExpressionSyntax } || (node is ItExpressionSyntax && !Nodes(module).Any(
            parent => parent is CallExpressionSyntax { Target: var target } && ReferenceEquals(target, node))));
        Assert.Equal(type, Name(typed.TypeOf(subject)));
    }

    /// <summary>A hole reports beside another rule's error in the same body
    /// when that error is not its cause (Codex P3): the undefined name and
    /// the independent holes each report. A hole whose statement holds the
    /// other error is that error's cascade and reports nothing.</summary>
    [Fact]
    public void AnIndependentHole_ReportsBesideAnUnrelatedError()
    {
        var errors = Errors("""
            module Test.Hole

            pure F(n: Integer): Integer
            {
              let bad = nowhere
              let o = None
              let c = "ABC"[0]
              return n

              verify "one" { (1) == 1 }
            }
            """);
        Assert.Contains(errors, error => error.Location.Line == 5);
        Assert.Contains(errors, error => error.Location.Line == 6);
        Assert.Contains(errors, error => error.Location.Line == 7 && error.Code == DiagnosticCodes.TypeNotInferred);
    }

    [Fact]
    public void AHoleTheOtherErrorCauses_IsItsCascade()
    {
        var error = Assert.Single(Errors("""
            module Test.Hole

            pure F(n: Integer): Integer
            {
              let c = nowhere[0]
              return n

              verify "one" { (1) == 1 }
            }
            """));
        Assert.Equal(new SourceLocation(5, 11), error.Location);
        Assert.NotEqual(DiagnosticCodes.TypeNotInferred, error.Code);
    }

    /// <summary>Threads that read a module's table first share one table,
    /// typed once (review N6).</summary>
    [Fact]
    public void ThreadsThatReadTheTableFirst_ShareOneTable()
    {
        var module = TrulicParser.Parse("""
            module Test.Threads

            pure F(n: Integer): Integer
            {
              let tags = []
              return tags.add(n).Length

              verify "one" { (1) == 1 }
            }
            """);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var analysis = ModuleAnalysis.Build(module, [module]);
            var tables = new BoundFacts[8];
            System.Threading.Tasks.Parallel.For(0, tables.Length, i => tables[i] = analysis.Facts);
            Assert.All(tables, table => Assert.Same(tables[0], table));
        }
    }

    [Fact]
    public void AValueTheTableCannotType_IsOneErrorAtTheHole()
    {
        var errors = Errors("""
            module Test.Hole

            pure F(n: Integer): Integer
            {
              let c = "ABC"[0]
              let d = c
              return n

              verify "one" { (1) == 1 }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal("the type of `\"ABC\"[0]` cannot be inferred here", error.Message);
        Assert.Equal(new SourceLocation(5, 11), error.Location);
    }

    [Fact]
    public void ANameThatResolvesToNothing_IsOneErrorAtTheName()
    {
        var errors = Errors("""
            module Test.Hole

            error E {
              Bad(X: Integer)
            }

            pure F(n: Integer): Integer
              rejects E
            {
              if (n == 1) { reject E.Bad { X: 2 } }
              return n

              verify "rows" {
                (0) == 0
                (1) rejects Bad { X: Whatever }
              }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal("`Whatever` names nothing here", error.Message);
    }

    [Fact]
    public void AFoldSeed_TakesTheSlotOfTheFold()
    {
        var result = Analyze("""
            module Test.Fold

            pure F(xs: List<Integer>): List<Integer>
            {
              return xs.fold([], (acc, x) => acc.add(x))

              verify "one" { ([1]) == [1] }
            }
            """);
        var (typed, module) = Table(result, "Test.Fold");
        var seed = Nodes(module).OfType<ListExpressionSyntax>().Single(list => list.Elements.Count == 0);
        Assert.Equal("List<Integer>", Name(typed.TypeOf(seed)));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeNotInferred);
    }

    [Theory]
    [InlineData("Decimal")]
    [InlineData("Integer")]
    [InlineData("Rational")]
    public void AConstantFoldSeed_AccumulatesAtTheNumericSlot(string declared)
    {
        var expected = declared == "Integer" ? "Integer" : "Rational";
        var result = Analyze($$"""
            module Test.Fold

            pure F(xs: List<{{declared}}>): {{expected}}
            {
              return xs.fold(0, (acc, x) => acc + x)
            }
            """);
        var (typed, module) = Table(result, "Test.Fold");
        var fold = Nodes(module).OfType<CallExpressionSyntax>().Single(call => call.Arguments.Count == 2);
        var step = Assert.IsType<LambdaExpressionSyntax>(fold.Arguments[1]);
        Assert.Equal(expected, Name(typed.TypeOf(fold)));
        Assert.True(typed.TryGetLambdaParameter(step, 0, out var accumulator));
        Assert.Equal(expected, Name(accumulator));
    }

    [Fact]
    public void AConstantFoldSeed_WithNoSlot_KeepsItsOwnType()
    {
        var result = Analyze("""
            module Test.Fold

            pure F(xs: List<Integer>): Boolean
            {
              let total = xs.fold(0, (acc, x) => acc + x)
              return total > 1
            }
            """);
        var (typed, module) = Table(result, "Test.Fold");
        var fold = Nodes(module).OfType<CallExpressionSyntax>().Single(call => call.Arguments.Count == 2);
        Assert.Equal("Integer", Name(typed.TypeOf(fold)));
    }

    [Theory]
    [InlineData("return Status.Ready;", 11, 10)]
    [InlineData("return Status.Idle;", 0, 0)]
    [InlineData("return Status.Ready(n);", 0, 0)]
    public void AVariantWithAPayload_IsNoValueUncalled(string body, int line, int column)
    {
        var errors = Errors($$"""
            module Test.Variant

            union Status {
              Idle
              Ready(N: Integer)
            }

            pure Make(n: Integer): Status
            {
              let unused = n
              {{body}}

              verify "v" { (1) == Status.Ready(1) }
            }
            """);
        if (line == 0)
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal("`Status.Ready` carries a payload, so it is no value on its own: write `Status.Ready(…)`", error.Message);
        Assert.Equal((line, column), (error.Location.Line, error.Location.Column));
    }

    [Theory]
    [InlineData("is { Status: St.Cancelled }")]
    [InlineData("== Order { Status: St.Cancelled, Note: \"n\" }")]
    public void APayloadVariantInAnExpectedField_IsNoValueOnItsOwn(string expectation)
    {
        var errors = Errors($$"""
            module Test.Variant

            union St {
              Draft
              Cancelled(Reason: String)
            }

            shape Order {
              Status: St
              Note: String

              example Open {
                Status: St.Draft
                Note: "n"
              }

              transitions on Status {
                Cancel(reason: String) {
                  Draft => Cancelled(reason)
                }

                verify "cancels" {
                  Cancel(Order.Open, "r") {{expectation}}
                }
              }
            }
            """);
        Assert.Equal("`St.Cancelled` carries a payload, so it is no value on its own: write `St.Cancelled(…)`",
            Assert.Single(errors, d => d.Code == DiagnosticCodes.TypeNotInferred).Message);
    }

    private static List<Diagnostic> PayloadHoles(string position, string member) =>
        Errors(RejectionPositions.Module(position, member))
            .Where(d => d.Code == DiagnosticCodes.TypeNotInferred)
            .ToList();

    /// <summary>A rejection that names a member with fields and writes no
    /// payload builds no value: the emitted rejection would pass the member
    /// itself where its payload goes, which the host refused. The rule a body
    /// already holds (above) holds at every position that writes one.</summary>
    [Theory]
    [MemberData(nameof(RejectionPositions.All), MemberType = typeof(RejectionPositions))]
    public void ARejectionThatNamesAMemberWithFields_OwesItsPayload(string position)
    {
        foreach (var (member, help) in new[]
                 {
                     ("E.Neg", "write `E.Neg(…)`"),
                     ("E.Range", "write `E.Range { Lo: …, Hi: … }`"),
                 })
        {
            var hole = Assert.Single(PayloadHoles(position, member));
            Assert.Equal($"`{member}` carries a payload, so it is no value on its own: {help}", hole.Message);
            Assert.Equal(RejectionPositions.LocationOf(position, member), (hole.Location.Line, hole.Location.Column));
        }
    }

    /// <summary>A member with no fields is the whole value, and a member
    /// written with its payload is built, at every position.</summary>
    [Theory]
    [MemberData(nameof(RejectionPositions.All), MemberType = typeof(RejectionPositions))]
    public void ARejectionThatIsAValue_IsNoHole(string position)
    {
        foreach (var member in new[] { "E.Zero", "E.Neg(0)", "E.Range { Lo: 0, Hi: 1 }" })
            Assert.Empty(PayloadHoles(position, member));
    }

    /// <summary>An extern's check runs in its wrapper and builds the
    /// rejection there, as a function's does.</summary>
    [Theory]
    [InlineData("E.Neg", 1)]
    [InlineData("E.Neg(a)", 0)]
    [InlineData("E.Zero", 0)]
    public void AnExternCheck_OwesItsMembersPayload(string member, int holes)
    {
        var errors = Errors($$"""
            extern module Test.Rejection impl "Rejection.impl.cs"

            error E {
              Neg(At: Integer)
              Zero
            }

            public extern F(a: Integer): Result<Integer, E>
              check a >= 0 rejects {{member}}
              verify "vector" {
                (1) == 1
              }
            """);
        Assert.Equal(
            Enumerable.Repeat("`E.Neg` carries a payload, so it is no value on its own: write `E.Neg(…)`", holes),
            errors.Where(d => d.Code == DiagnosticCodes.TypeNotInferred).Select(d => d.Message));
    }

    /// <summary>A row's <c>rejects</c> builds nothing: it names the member it
    /// expects and says nothing about a field it does not write
    /// (language reference §6.1.3). An alias's row writes no payload at all.</summary>
    [Theory]
    [InlineData("""
        pure F(a: Integer): Integer
          rejects E
          check a >= 0 rejects E.Range { Lo: a, Hi: 0 }
        {
          return a

          verify "f" {
            (1) == 1
            (2) == 2
            (-1) rejects E.Range
            (-2) rejects Range
            (-3) rejects E.Range { Lo: -3 }
          }
        }
        """)]
    [InlineData("""
        type Count: Integer
          check value >= 0 rejects E.Range { Lo: value, Hi: 0 }
          verify "c" {
            (1) == 1
            (-1) rejects E.Range
          }
        """)]
    [InlineData("""
        union Status {
          Open
          Paid

          transitions {
            init Open
            Go(n: Integer): Open => Paid
              check n > 0 rejects E.Range { Lo: n, Hi: 0 }

            verify "go" {
              Go(Open, 1) == Paid
              Go(Open, 0) rejects E.Range
              Go(Open, -1) rejects E.Range { Hi: 0 }
            }
          }
        }
        """)]
    public void ARowThatExpectsAMemberWithFields_OwesNoPayload(string declaration)
    {
        Assert.Empty(Errors($"""
            module Test.Rejection

            error E {"{"}
              Range(Lo: Integer, Hi: Integer)
            {"}"}

            {declaration}
            """));
    }

    [Fact]
    public void ACallOfARejectingFunctionOnItsFirstArgument_IsItsSuccessType()
    {
        // The typing reads `Bytes.Risky()` as `Risky(Bytes)`; a parameter
        // named like a built-in type is still the value.
        var module = TrulicParser.Parse("""
            module Test.Ufcs

            error E {
              Bad(Why: String)
            }

            pure Risky(n: Integer): Integer
              rejects E
            {
              if (n < 0) {
                reject E.Bad("negative")
              }
              return n * 2
            }

            pure Bump(Bytes: Integer): Integer
              rejects E
            {
              let safe = Bytes.Risky()
              return safe + 1
            }
            """);
        var typed = ModuleAnalysis.Build(module, [module]).Facts;
        var bump = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Bump");
        var call = ((LetStatementSyntax)bump.Body!.Statements[0]).Value!;

        Assert.Equal("Integer", typed.TypeOf(call)?.Name.Head);
    }

    /// <summary>An alias beside its base joins at the base (§3.7.5), so an
    /// <c>?:</c> of a <c>Count</c> and an <c>Integer</c> is an
    /// <c>Integer</c> and its comparison with a constant is legal; the alias
    /// beside a constant on its own is still TRULIC2094.</summary>
    [Theory]
    [InlineData("(p ? c : n) == 3", "Integer", false)]
    [InlineData("(p ? c : c) == 3", "Count", true)]
    public void AnAliasBesideItsBase_JoinsAtTheBase(string comparison, string join, bool refused)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Join
            type Count: Integer
            pure F(c: Count, n: Integer, p: Boolean): Boolean
            {
              return {{comparison}}

              verify "v" { (Count(3), 3, true) == true }
            }
            """);
        var typed = ModuleAnalysis.Build(module, [module]).Facts;
        var body = module.Declarations.OfType<FunctionDeclarationSyntax>().Single().Body!;
        var equality = (BinaryExpressionSyntax)((ReturnStatementSyntax)body.Statements[0]).Value!;

        Assert.Equal(join, typed.TypeOf(equality.Left!)?.Name.Head);
        Assert.Equal(refused, SemanticAnalyzer.Analyze([module]).Diagnostics
            .Any(d => d.Code == DiagnosticCodes.AliasBaseComparison));
    }

    [Theory]
    [InlineData("evt.Items.LastOrNone", "Option", "Integer")]
    [InlineData("evt.Items", "List", "Integer")]
    public void AnEventPayloadField_KeepsItsElement(string read, string type, string element)
    {
        // A name-keyed reading of the field gives `List` with no element,
        // which is no type a value has.
        // Re-expressed from a projection handler's `let` (#744, D5): the read
        // is a fact's `with` value, over the fact's binding.
        var module = TrulicParser.Parse($$"""
            module Test.Payload

            union Event {
              Added(Items: List<Integer>)
            }
            shape State {
              R: {{type}}<{{element}}>

              transitions {
                Event {
                  Added evt: _ => with { R: {{read}} }
                }
              }
            }
            """);
        var typed = ModuleAnalysis.Build(module, [module]).Facts;
        var fact = module.Declarations.OfType<ShapeDeclarationSyntax>().Single().Transitions!.Handles.Single().Facts.Single();
        var value = fact.Arrows.Single().WithUpdates.Single().Value!;

        Assert.Equal(type, typed.TypeOf(value)?.Name.Head);
        Assert.Equal(element, Assert.Single(typed.TypeOf(value)!.TypeArguments).Name.Head);
    }

    [Theory]
    [InlineData("Door<Integer> { Payload: 1, Status: DoorState.Open }")]
    [InlineData("Door.Opened")]
    public void ATransitionRowOnAGenericHost_IsTheInstantiationItsSubjectSpells(string subject)
    {
        var result = Analyze($$"""
            module Test.Door

            union DoorState {
              Open
              Shut
            }

            shape Door<T> {
              Payload: T
              Status: DoorState

              example Opened: Door<Integer> {
                Payload: 1
                Status: DoorState.Open
              }

              transitions on Status {
                verify "close" {
                  Close({{subject}}) is { Status: DoorState.Shut }
                }

                Close() {
                  Open => Shut
                }
              }
            }
            """);
        var (typed, module) = Table(result, "Test.Door");
        var row = module.Declarations.OfType<ShapeDeclarationSyntax>().Single().Transitions!.VerifyBlocks[0].Assertions[0];
        var type = typed.TypeOf(row.Inputs[0]);

        Assert.Equal("Door", type?.Name.Head);
        Assert.Equal(["Integer"], type!.TypeArguments.Select(a => a.Name.Head));
    }

    /// <summary>A transition row's head names an entry of its block: the
    /// table resolves it to that transition, and a head that names none is
    /// one error at the head that lists the entries (#743, D15).</summary>
    [Theory]
    [InlineData("Close", null)]
    [InlineData("Slam", "`Slam` names no transition of `Door`; the block declares `Close`")]
    public void ATransitionRowHead_NamesAnEntryOfItsBlock(string head, string? error)
    {
        var source = $$"""
            module Test.Door

            union DoorState {
              Open
              Shut
            }

            shape Door {
              Status: DoorState

              example Opened {
                Status: DoorState.Open
              }

              transitions on Status {
                verify "close" {
                  {{head}}(Door.Opened) is { Status: DoorState.Shut }
                }

                Close {
                  Open => Shut
                }
              }
            }
            """;
        var result = Analyze(source);
        var (typed, module) = Table(result, "Test.Door");
        var row = module.Declarations.OfType<ShapeDeclarationSyntax>().Single().Transitions!.VerifyBlocks[0].Assertions[0];
        var target = row.TransitionHead()!.Target!;

        if (error is null)
        {
            Assert.Empty(Errors(source));
            var transition = Assert.IsType<Symbol.Transition>(typed.SymbolOf(target));
            Assert.Equal(("Door", "Close"), (transition.Owner?.Name.Head, transition.Name));
        }
        else
        {
            var hole = Assert.Single(Errors(source));
            Assert.Equal((DiagnosticCodes.TypeNotInferred, 17, 7), (hole.Code, hole.Location.Line, hole.Location.Column));
            Assert.Contains(error, hole.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>A hole beside another rule's error that it does not read is
    /// its own error: the empty list's rule refuses `seed`, and `"ABC"[0]`
    /// reads nothing of it (Codex P3; this pinned the root-wide suppression
    /// before).</summary>
    [Fact]
    public void AHoleBesideAnotherRulesError_ThatItDoesNotRead_IsReported()
    {
        var errors = Errors("""
            module Test.Hole

            pure F(xs: List<Integer>): Integer
            {
              let seed = []
              let c = "ABC"[0]
              return 1

              verify "one" { ([1]) == 1 }
            }
            """);
        Assert.Contains(errors, d => d.Code == DiagnosticCodes.ListLiteralNeedsElementType);
        var hole = Assert.Single(errors, d => d.Code == DiagnosticCodes.TypeNotInferred);
        Assert.Equal(new SourceLocation(6, 11), hole.Location);
    }

    [Theory]
    [InlineData("> 10 => 1")]
    [InlineData("<= 0 => 1")]
    [InlineData(">= 10 => 1")]
    public void AConstantPatternOperand_IsAccepted(string arm)
    {
        Assert.Empty(Errors($$"""
            module Test.Pattern

            pure F(w: Integer): Integer
            {
              return match w {
                {{arm}}
                _ => 0
              }

              verify "one" { (11) == 1 }
            }
            """));
    }

    [Theory]
    [InlineData("Integer", "match w {\n    >= Limit => 1\n    _ => 0\n  }")]
    [InlineData("Integer", "match w {\n    >= Test.Pattern.Limit => 1\n    _ => 0\n  }")]
    [InlineData("Integer", "match w {\n    > (Limit - 1) => 1\n    < (-Limit) => 2\n    _ => 0\n  }")]
    [InlineData("Integer", "match (w, w) {\n    (>= Limit, _) => 1\n    (_, _) => 0\n  }")]
    [InlineData("Decimal", "match w {\n    >= Limit => 1\n    _ => 0\n  }")]
    public void AModuleConstant_IsAPatternOperand(string subject, string decision)
    {
        Assert.Empty(Errors($$"""
            module Test.Pattern

            const Limit: Integer = 10

            pure F(w: {{subject}}): Integer
            {
              return {{decision}}

              verify "one" { (11) == 1 }
            }
            """));
    }

    [Theory]
    [InlineData("Integer", "> Rate", 7, "`Rate` is `Decimal`, and this pattern compares a whole number")]
    [InlineData("Integer", "> (-Rate)", 8, "`-Rate` is `Rational`, and this pattern compares a whole number")]
    [InlineData("Decimal", "< (-Rate)", 8, "`-Rate` is `Rational`, and this pattern compares a `Decimal`")]
    public void ANarrowingConstantOperand_IsToldToUseAGuard(string subject, string arm, int column, string lead)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Pattern

            const Rate: Decimal = 1.5

            pure F(w: {{subject}}): Integer
            {
              return match w {
                {{arm}} => 1
                _ => 0
              }

              verify "one" { (2) == 1 }
            }
            """));
        Assert.Equal(
            (DiagnosticCodes.LiteralPatternTypeMismatch, new SourceLocation(8, column), lead + ": compare in a guard (`_ when …`)"),
            (error.Code, error.Location, error.Message));
    }

    [Theory]
    [InlineData("> limits.Heavy => 1", "limits.Heavy")]
    [InlineData("> cap => 1", "cap")]
    [InlineData("> (Limit + cap) => 1", "cap")]
    public void APatternOperandThatIsNoConstant_IsRefused(string arm, string named)
    {
        var errors = Errors($$"""
            module Test.Pattern

            const Limit: Integer = 1

            shape Limits {
              Heavy: Integer
            }

            pure F(w: Integer, cap: Integer, limits: Limits): Integer
            {
              return match w {
                {{arm}}
                _ => 0
              }

              verify "one" { (11, 10, Limits { Heavy: 10 }) == 1 }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.PatternOperandNotConstant, error.Code);
        Assert.Equal($"a pattern compares with a constant, and `{named}` is not one", error.Message);
    }

    [Theory]
    [InlineData("return [] == [None] && n == 0;", "List<Option<Integer>>")]
    [InlineData("return List.Repeat([], 2) == [[None]] && n == 0;", "List<List<Option<Integer>>>")]
    public void TwoConstantLists_TypeAtTheirJoin(string body, string joined)
    {
        var result = Analyze($$"""
            module Test.Lists

            pure F(n: Integer): Boolean
            {
              {{body}}

              verify "one" { (0) == true }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeNotInferred);
        var (typed, module) = Table(result, "Test.Lists");
        var equality = Nodes(module).OfType<BinaryExpressionSyntax>().Single(b => b.Operator == "==" && b.Left is not NameExpressionSyntax);
        Assert.Equal(joined, Name(typed.TypeOf(equality.Left!)));
        Assert.Equal(joined, Name(typed.TypeOf(equality.Right!)));
    }

    [Fact]
    public void ANestedBranch_TypesAtTheJoinOfAllResults()
    {
        var result = Analyze("""
            module Test.Nested

            trait Totalled {
              Total: Integer
            }

            shape Bill : Totalled {
              Total: Integer
            }

            shape Card : Totalled {
              Total: Integer
            }

            pure F(p: Boolean, q: Boolean, t: Totalled, bill: Bill, card: Card): Integer
            {
              let v = p ? t : (q ? card : bill)
              return v.Total
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeNotInferred);
        var (typed, module) = Table(result, "Test.Nested");
        var inner = Nodes(module).OfType<TernaryExpressionSyntax>().Single(i => i.Condition is NameExpressionSyntax { Name: "q" });
        Assert.Equal("Totalled", Name(typed.TypeOf(inner)));
    }

    [Theory]
    [InlineData("return xs.map(x => None);", "List<Option<Integer>>")]
    [InlineData("return [Outer.Holds(None)].map(o => None);", "List<Option<Integer>>")]
    public void AHoleInACallbackOrAPayload_TakesItsSlot(string body, string returns)
    {
        var result = Analyze($$"""
            module Test.Slots

            union Outer {
              Holds(Slot: Option<Integer>)
              Nothing
            }

            pure F(xs: List<Integer>): {{returns}}
            {
              {{body}}

              verify "one" { ([1]) == [None] }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeNotInferred);
    }

    [Fact]
    public void AnAliasValue_ReadsItsBaseOneHop()
    {
        var result = Analyze("""
            module Test.Alias

            type Quantity: Integer
            type Small: Quantity

            pure F(q: Small): Boolean
            {
              return q.Value.Value != 0

              verify "one" { (5) == true }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeNotInferred);
        var (typed, module) = Table(result, "Test.Alias");
        var reads = Nodes(module).OfType<MemberAccessExpressionSyntax>().Where(m => m.MemberName == "Value").ToList();
        Assert.Equal(["Integer", "Quantity"], reads.Select(read => Name(typed.TypeOf(read))));
    }

    /// <summary>A field pattern over a built-in scalar reads the member the
    /// same access reads, at the type the access has (#1249): a binder takes
    /// that type, so <c>String { Length: n }</c> binds an <c>Integer</c> and
    /// <c>Date { DayOfWeek: d }</c> a Trulic <c>DayOfWeek</c>.</summary>
    [Theory]
    [InlineData("s: String", "String { Length: n } => n", "Integer")]
    [InlineData("b: Bytes", "Bytes { Length: n } => n", "Integer")]
    [InlineData("d: Date", "Date { Year: n } => n", "Integer")]
    [InlineData("d: Date", "Date { DayOfWeek: _n } => 0", "DayOfWeek")]
    [InlineData("t: LocalDateTime", "LocalDateTime { Date: n } => 0", "Date")]
    [InlineData("i: Integer", "Integer { Text: n } => 0", "String")]
    public void AScalarMemberPattern_TypesItsBindingAsTheAccess(string parameter, string arm, string bound)
    {
        var result = Analyze($$"""
            module Test.Member

            pure F({{parameter}}): Integer {
              return match {{parameter.Split(':')[0]}} {
                {{arm}}
              };
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var (typed, module) = Table(result, "Test.Member");
        var binder = Nodes(module).OfType<FieldAssignmentSyntax>().Single().Value!;
        Assert.Equal(bound, Name(typed.TypeOf(binder)));
    }

    /// <summary>A field a scalar does not give a pattern is one error at the
    /// field. It names the members the scalar does give, or, for a member that
    /// takes an argument, the guard that can pass one.</summary>
    [Theory]
    [InlineData("u: Uuid", "Uuid { Variant: v } => 1", DiagnosticCodes.UndeclaredMember,
        "a pattern over a `Uuid` reads no member `Variant`; it reads `Text`", 5, 12)]
    [InlineData("s: String", "String { length: 3 } => 1", DiagnosticCodes.UndeclaredMember,
        "a pattern over a `String` reads no member `length`; it reads `Length`, `Text`", 5, 14)]
    [InlineData("d: Date", "Date { daysUntil: 3 } => 1", DiagnosticCodes.IntrinsicCallTypeMismatch,
        "`daysUntil` on a `Date` takes an argument, so a pattern cannot read it; read it in a guard: `_ when … => …`", 5, 12)]
    public void AMemberAPatternCannotRead_IsOneErrorAtTheField(
        string parameter, string arm, string code, string message, int line, int column)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Member

            pure F({{parameter}}): Integer {
              return match {{parameter.Split(':')[0]}} {
                {{arm}}
                _ => 0
              }
            }
            """));
        Assert.Equal(code, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(new SourceLocation(line, column), error.Location);
    }

    /// <summary>A pattern over a built-in scalar that names no field reads no
    /// member, and keeps its behaviour: a type test that every value of the
    /// subject passes.</summary>
    [Fact]
    public void AFieldlessPatternOverAScalar_StaysAsItWas()
    {
        var result = Analyze("""
            module Test.Member

            pure F(u: Uuid): Integer {
              return match u {
                Uuid { } => 1
                _ => 0
              }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var (typed, module) = Table(result, "Test.Member");
        var pattern = Nodes(module).OfType<RecordPatternSyntax>().Single();
        Assert.Equal("Uuid", Name(typed.TypeOf(pattern)));
    }

    [Fact]
    public void ASubjectReadInAGuard_IsTyped()
    {
        var result = Analyze("""
            module Test.Member

            pure F(s: String): Integer
            {
              return match s {
                _ when s.Length > 3 => 1
                _ => 0
              }

              verify "long" { ("abcd") == 1 }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var (typed, module) = Table(result, "Test.Member");
        var read = Nodes(module).OfType<MemberAccessExpressionSyntax>().Single(m => m.MemberName == "Length");
        Assert.Equal("Integer", Name(typed.TypeOf(read)));
    }

    [Fact]
    public void AMemberPatternOverADeclaredField_TypesItsBinding()
    {
        var result = Analyze("""
            module Test.Member

            shape Box {
              X: Integer
            }

            pure F(b: Box): Integer
            {
              return match b {
                Box { X: x } => x
              }

              verify "x" { (Box { X: 2 }) == 2 }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var (typed, module) = Table(result, "Test.Member");
        var binder = Nodes(module).OfType<NamePatternSyntax>().First(i => i.Name == "x");
        Assert.Equal("Integer", Name(typed.TypeOf(binder)));
    }

    /// <summary>A time component the language declares (#1106) is a field
    /// a destructure can read.</summary>
    [Fact]
    public void AMemberPatternOverATimeComponent_IsTyped()
    {
        Assert.Empty(Errors("""
            module Test.Member

            pure F(d: Date): Integer
            {
              return match d {
                Date { Year: 2026 } => 1
                _ => 0
              }

              verify "this year" { (Date("2026-01-01")) == 1 }
            }
            """));
    }

    [Fact]
    public void AMemberPatternAShapeDoesNotDeclare_IsOneError()
    {
        var errors = Errors("""
            module Test.Member

            shape Box {
              X: Integer
            }

            pure F(b: Box): Integer {
              return match b {
                Box { Y: y } => y
                _ => 0
              }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UndeclaredMember, error.Code);
        Assert.Equal("`Box` declares no field `Y` to match", error.Message);
    }

    /// <summary>A record head over a position that holds no record, and a
    /// literal over a position no literal spells, are one error at the
    /// pattern (§3.15.12). The controls fit their position.</summary>
    [Theory]
    [InlineData("n: Integer", "n", "Box { X: 1 }", DiagnosticCodes.DeclaredTypeMismatch, 5)]
    [InlineData("o: Option<Box>", "o", "Box { X: 1 }", DiagnosticCodes.DeclaredTypeMismatch, 5)]
    [InlineData("o: Option<Integer>", "o", "Some(Box { X: 1 })", DiagnosticCodes.DeclaredTypeMismatch, 10)]
    [InlineData("c: Color", "c", "3", DiagnosticCodes.LiteralPatternTypeMismatch, 5)]
    [InlineData("c: Hue", "c", "\"red\"", DiagnosticCodes.LiteralPatternTypeMismatch, 5)]
    [InlineData("e: Oops", "e", "true", DiagnosticCodes.LiteralPatternTypeMismatch, 5)]
    [InlineData("o: Option<Integer>", "o", "3", DiagnosticCodes.LiteralPatternTypeMismatch, 5)]
    [InlineData("xs: List<Integer>", "xs", "3", DiagnosticCodes.LiteralPatternTypeMismatch, 5)]
    [InlineData("xs: List<Box>", "xs", "Box { X: 1 }", DiagnosticCodes.DeclaredTypeMismatch, 5)]
    [InlineData("b: Holder", "b", "Holder { C: 3 }", DiagnosticCodes.LiteralPatternTypeMismatch, 17)]
    [InlineData("b: Box", "b", "Box { X: 1 }", null, 0)]
    [InlineData("o: Option<Integer>", "o", "Some(3)", null, 0)]
    [InlineData("b: Holder", "b", "Holder { C: Red }", null, 0)]
    public void APatternItsPositionCannotHold_IsOneErrorAtIt(
        string parameter, string subject, string arm, string? code, int column)
    {
        var errors = Errors($$"""
            module Test.Fit

            shape Box {
              X: Integer
            }

            union Color {
              Red
              Blue
            }

            type Hue: Color

            error Oops {
              Bad
            }

            shape Holder {
              C: Color
            }

            pure F({{parameter}}): Integer {
              return match {{subject}} {
                {{arm}} => 1
                _ => 0
              }
            }
            """);
        if (code is null)
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(code, error.Code);
        Assert.Equal((24, column), (error.Location!.Line, error.Location.Column));
    }

    private const string Wildcard = "write `_`, which matches any value at this position and so broadens the arm";

    private static string Literal(string literal, string type, string position, string help) =>
        $"the pattern `{literal}` is `{type}`, and the position it matches is `{position}`, which no literal spells, "
        + $"so it can never match; {help}";

    /// <summary>A literal over a union with a type case (§3.5.3), whether or
    /// not it fills one: a pattern matches a case of the union, not a value
    /// inside a case.</summary>
    private static string FilledCase(string literal, string type, string position, string help) =>
        $"the pattern `{literal}` is `{type}`, and the position it matches is `{position}`, a union of types: a pattern "
        + $"matches one of its cases, not a value inside a case, so it can never match; {help}";

    /// <summary>
    /// The help names no case and writes no field template: which case holds
    /// a value, and whether an arm spelled for it compiles and matches, is
    /// the author's to decide in context. Over a union of types (in either
    /// order of a type and its alias or of two numbers), an alias-only union,
    /// a union with no case the literal fits, an <c>Option</c> whose payload
    /// takes the literal or not, a list and a map, a literal says "match a
    /// case, or write `_`"; a field read off a union, an error or an enum
    /// says to match a case first, and says so when no case holds it; a
    /// record head over another record or a built-in says to write `_`. The
    /// wildcard is said to broaden the arm. Whole messages.
    /// </summary>
    [Theory]
    [InlineData("v: Num", "v", "3", "Integer", "Num", true)]
    [InlineData("v: NumR", "v", "3", "Integer", "NumR", true)]
    [InlineData("u: Mail", "u", "\"x\"", "String", "Mail", true)]
    [InlineData("u: MailR", "u", "\"x\"", "String", "MailR", true)]
    [InlineData("u: OnlyMail", "u", "\"x\"", "String", "OnlyMail", true)]
    [InlineData("v: Num", "v", "true", "Boolean", "Num", true)]
    [InlineData("h: Hold", "h", "3", "Integer", "Hold", true)]
    [InlineData("c: Color", "c", "3", "Integer", "Color", false)]
    [InlineData("ch: Channel", "ch", "0", "Integer", "Channel", false)]
    [InlineData("e: Oops", "e", "true", "Boolean", "Oops", false)]
    [InlineData("o: Option<Integer>", "o", "3", "Integer", "Option<Integer>", false)]
    [InlineData("o: Option<String>", "o", "3", "Integer", "Option<String>", false)]
    public void ALiteralOverAPositionWithCases_SaysToMatchACaseOrWriteAWildcard(
        string parameter, string subject, string arm, string type, string position, bool filled) =>
        Assert.Equal(
            (filled ? FilledCase(arm, type, position, $"match a case of `{position}`, or {Wildcard}")
                : Literal(arm, type, position, $"match a case of `{position}`, or {Wildcard}")),
            Assert.Single(RemedyErrors(parameter, subject, arm)).Message);

    /// <summary>
    /// A `0` over an enum, at the top of an arm and in a table cell, is
    /// refused like any literal over an enum. Before #1374 the host took it:
    /// C# converts the constant 0 to any enum, so the arm matched the enum's
    /// first case, a meaning Trulic does not give a literal. Whole messages.
    /// </summary>
    [Theory]
    [InlineData("match c {\n    0 => 1\n    _ => 0\n  }", 10, 5)]
    [InlineData("match (c, n) {\n    (0, 1) => 1\n    (_, _) => 0\n  }", 10, 6)]
    public void AZeroOverAnEnum_IsRefusedInAnArmAndATableCell(string decision, int line, int column)
    {
        var errors = Errors($$"""
            module Test.Zero

            enum Channel {
              Email
              Sms
            }

            pure F(c: Channel, n: Integer): Integer {
              return {{decision}}
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(
            (DiagnosticCodes.LiteralPatternTypeMismatch,
                Literal("0", "Integer", "Channel", $"match a case of `Channel`, or {Wildcard}"), line, column),
            (error.Code, error.Message, error.Location!.Line, error.Location.Column));
    }

    [Theory]
    [InlineData("xs: List<Integer>", "xs", "3", "List<Integer>")]
    [InlineData("m: Map<Integer, Integer>", "m", "3", "Map<Integer, Integer>")]
    public void ALiteralOverAContainer_SaysToWriteAWildcard(string parameter, string subject, string arm, string position) =>
        Assert.Equal(
            Literal(arm, "Integer", position, Wildcard),
            Assert.Single(RemedyErrors(parameter, subject, arm)).Message);

    [Theory]
    [InlineData("b: Box", "Box { K.T: 1 }", "`Kind` is a union, so this position has no field `T` to read directly; "
        + "match a case of `Kind` that holds `T` first, and read `T` in that case's pattern")]
    [InlineData("b: Box", "Box { Pair.T: 1 }", "`Twin` is a union, so this position has no field `T` to read directly; "
        + "match a case of `Twin` that holds `T` first, and read `T` in that case's pattern")]
    [InlineData("b: Box", "Box { H.X: 1 }", "`Hold` is a union, so this position has no field `X` to read directly; "
        + "match a case of `Hold` that holds `X` first, and read `X` in that case's pattern")]
    [InlineData("b: Box", "Box { K.Zz: 1 }", "`Kind` is a union, and no case of it holds a field `Zz` to match")]
    [InlineData("b: Box", "Box { F.Why: \"x\" }", "`Oops` is an error, so this position has no field `Why` to read directly; "
        + "match a case of `Oops` that holds `Why` first, and read `Why` in that case's pattern")]
    [InlineData("b: Box", "Box { C.Zz: 1 }", "`Color` is a union, and no case of it holds a field `Zz` to match")]
    public void AFieldReadOffCases_SaysToMatchACaseFirst(string parameter, string arm, string message) =>
        Assert.Equal(message, Assert.Single(RemedyErrors(parameter, "b", arm)).Message);

    [Theory]
    [InlineData("n: Integer", "n", "Box { X: 1 }",
        "the arm head `Box` names a record, and the position it matches is `Integer`, which is not a record, so it can never match; " + Wildcard)]
    [InlineData("o: Option<Box>", "o", "Box { X: 1 }",
        "the arm head `Box` names a record, and the position it matches is `Option<Box>`, which is not a record, so it can never match; " + Wildcard)]
    [InlineData("w: Other", "w", "Box { X: 1 }",
        "the arm head `Box` is not the type of the position it matches, `Other`, so it can never match; " + Wildcard)]
    public void ARecordHeadAtAnotherPosition_SaysToWriteAWildcard(string parameter, string subject, string arm, string message) =>
        Assert.Equal(message, Assert.Single(RemedyErrors(parameter, subject, arm)).Message);

    /// <summary>Two records of one short name from two modules: the message
    /// names each with its module, so it does not say a type is not
    /// itself.</summary>
    [Fact]
    public void ARecordHeadOfAnotherModulesSameNamedType_NamesBothModules()
    {
        var errors = Errors("""
            module Test.Lib

            shape Inner {
              A: Integer
            }

            shape Box {
              In: Inner
            }
            """, """
            module Test.Host

            import Test.Lib { Box }

            shape Inner {
              A: Integer
            }

            pure F(b: Box): Integer {
              return match b {
                Box { In: Inner { A: 1 } } => 1
                _ => 0
              }
            }
            """);
        Assert.Equal(
            "the arm head `Test.Host.Inner` is not the type of the position it matches, `Test.Lib.Inner`, so it can never match; "
            + Wildcard,
            Assert.Single(errors).Message);
    }

    /// <summary>One generic of a third module over two records of one short
    /// name: the message names each type argument with its module too.</summary>
    [Fact]
    public void ARecordHeadOverAnotherModulesSameNamedTypeArgument_NamesBothModules()
    {
        var errors = Errors("""
            module Test.Core

            shape Wrap<T> {
              V: T
            }
            """, """
            module Test.Lib

            import Test.Core

            shape Inner {
              A: Integer
            }

            shape Box {
              W: Wrap<Inner>
            }
            """, """
            module Test.Host

            import Test.Core
            import Test.Lib { Box }

            shape Inner {
              A: Integer
            }

            pure F(b: Box): Integer {
              return match b {
                Box { W: Wrap<Inner> { V: { A: 1 } } } => 1
                _ => 0
              }
            }
            """);
        Assert.Equal(
            "the arm head `Test.Core.Wrap<Test.Host.Inner>` is not the type of the position it matches, "
            + "`Test.Core.Wrap<Test.Lib.Inner>`, so it can never match; " + Wildcard,
            Assert.Single(errors).Message);
    }

    private static List<Diagnostic> RemedyErrors(string parameter, string subject, string arm) => Errors($$"""
        module Test.Fit

        type Email: String

        shape Other {
          Y: Integer
        }

        union Color {
          Red
          Blue
        }

        enum Channel {
          Post
          Sms
        }

        union Kind {
          Plain
          Tagged(T: Integer)
        }

        union Twin {
          P(T: Integer)
          Q(T: Integer)
        }

        error Oops {
          Bad(Why: String)
        }

        union Num(Decimal, Integer)

        union NumR(Integer, Decimal)

        union Mail(Email, String)

        union MailR(String, Email)

        union OnlyMail(Email)

        union Hold(Other, Inner)

        shape Inner {
          X: Integer
        }

        shape Box {
          X: Integer
          K: Kind
          Pair: Twin
          H: Hold
          F: Oops
          C: Color
        }

        pure F({{parameter}}): Integer {
          return match {{subject}} {
            {{arm}} => 1
            _ => 0
          }
        }
        """);

    /// <summary>A path in a record pattern types each segment as the field it
    /// reads, so a name at its end binds the type of the last field.</summary>
    [Fact]
    public void APathInARecordPattern_TypesTheFieldAtItsEnd()
    {
        var result = Analyze("""
            module Test.Path

            shape Inner {
              A: Decimal
            }

            shape Box {
              In: Inner
            }

            pure F(b: Box): Decimal {
              return match b {
                Box { In.A: a } => a
                _ => 0
              }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var (typed, module) = Table(result, "Test.Path");
        var binder = Nodes(module).OfType<NamePatternSyntax>().First(id => id.Name == "a");
        Assert.Equal("Decimal", Name(typed.TypeOf(binder)));
    }

    [Fact]
    public void AnExampleReachedThroughAnAliasArgument_IsTyped()
    {
        var result = Analyze(
            """
            module Probe.GenLib

            shape Foo {
              N: Integer

              example Low {
                N: 1
              }
            }

            type Mid: List<Foo>
            """,
            """
            module Consumer.GenArg

            import Probe.GenLib { Mid }

            pure First(m: Mid): Integer
            {
              return Foo.Low.N

              verify "reads the element type's example" {
                ([Foo.Low]) == 1
              }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeNotInferred);
        var (typed, module) = Table(result, "Consumer.GenArg");
        var read = Nodes(module).OfType<QualifiedNameExpressionSyntax>().Single(q => q.Parts.Count == 3);
        Assert.Equal("Integer", Name(typed.TypeOf(read)));
    }

    [Fact]
    public void AMatchWhoseArmEndsInAStatementMatch_IsAStatement()
    {
        var result = Analyze("""
            module Test.Statements

            union Tri { A, B }

            pure F(t: Tri): Integer
            {
              match t {
                A => {
                  match t {
                    A => { return 1 }
                    B => { return 2 }
                  }
                }
                B => { return 3 }
              }

              verify "a" { (Tri.A) == 1 }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeNotInferred);
        var (typed, module) = Table(result, "Test.Statements");
        var outer = Nodes(module).OfType<MatchExpressionSyntax>().First();
        Assert.Equal("Unit", Name(typed.TypeOf(outer)));
    }

    // Retired (#744, D5): AProjectionStateItsShapeDeclares_ReadsTheShapesMembers
    // and AProjectionStateNoShapeDeclares_IsOneErrorAtTheProjection typed a
    // projection's implicit `state`. `projection` is TRULIC2160 now; a read
    // model is its shape's `transitions` block, whose facts read the shape's
    // fields by name, so no state is left to type apart from its shape.

    [Theory]
    [InlineData("Integer")]
    [InlineData("Box")]
    public void ATypeNameWhereAValueGoes_IsOneErrorThatSaysSo(string name)
    {
        var error = Assert.Single(Errors($$"""
            module Test.TypeAsValue

            shape Box {
              N: Integer
            }

            pure F(n: Integer): Integer
            {
              let a = {{name}}
              return n

              verify "one" { (1) == 1 }
            }
            """));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal($"`{name}` names a type, not a value", error.Message);
    }

    [Theory]
    [InlineData("c ? w : n", "the branches of this `? :` conditional share no type")]
    [InlineData("match c { true => w, false => n }", "the arms of this `match` share no type")]
    public void BranchesThatShareNoType_AreOneErrorAtTheBranch(string branch, string message)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Branches

            pure F(c: Boolean, at: Instant, w: Duration, n: Integer): Instant
            {
              return at + ({{branch}})

              verify "one" { (true, "2026-01-01T00:00:00Z", "PT1S", 1) == "2026-01-01T00:00:01Z" }
            }
            """));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(new SourceLocation(5, 16), error.Location);
    }

    /// <summary>A branch no slot types joins at the least upper bound over
    /// the conversion lattice. The lattice has no step between a
    /// <c>LocalDateTime</c> and an <c>Instant</c>, so the two have no join, and
    /// the refusal names the zone the author must supply (#835, §3.15.1).</summary>
    [Fact]
    public void ALocalDateTimeBesideAnInstant_HasNoJoin()
    {
        var error = Assert.Single(Errors("""
            module Test.Zone

            pure F(p: Boolean, local: LocalDateTime, at: Instant): Boolean
            {
              let picked = p ? local : at
              return picked == picked

              verify "one" { (true, LocalDateTime("2026-01-20T12:00:00"), Instant("2026-01-20T12:00:00Z")) == true }
            }
            """));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Contains("the conversion lattice has no step between a `LocalDateTime` and an `Instant`", error.Message);
        Assert.Contains("`.at(zone)`", error.Message);
    }

    [Fact]
    public void TwoInstants_JoinAtInstant()
    {
        var result = Analyze("""
            module Test.Zone

            pure F(p: Boolean, a: Instant, b: Instant): Instant
            {
              let picked = p ? a : b
              return picked

              verify "one" { (true, Instant("2026-01-20T12:00:00Z"), Instant("2026-01-21T12:00:00Z")) == Instant("2026-01-20T12:00:00Z") }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var (typed, module) = Table(result, "Test.Zone");
        var let = Nodes(module).OfType<LetStatementSyntax>().Single();
        Assert.Equal("Instant", Name(typed.TypeOf(let)));
    }

    /// <summary>
    /// #857: a sum types from both operands. A shift fed by a <c>?:</c> over
    /// two instants is an <c>Instant</c>; with an operand that names nothing
    /// the sum has no type, and the one error is at that operand, never a
    /// type guessed from the other operand (the removed
    /// <c>ResolveDeclaredType</c> answered <c>Duration</c>).
    /// </summary>
    [Theory]
    [InlineData("(a <= b ? a : b) + (b - a)", "Instant", null)]
    [InlineData("nowhere + (b - a)", "Error", "Value 'nowhere' is not defined")]
    public void ASum_TypesFromBothOperands(string sum, string type, string? hole)
    {
        var result = Analyze($$"""
            module Test.Shift

            pure Shift(a: Instant, b: Instant): Instant
            {
              return {{sum}}

              verify "one" { (Instant("2026-01-20T12:00:00Z"), Instant("2026-01-21T12:00:00Z")) == Instant("2026-01-22T12:00:00Z") }
            }
            """);
        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (hole is null)
            Assert.Empty(errors);
        else
            Assert.Equal(hole, Assert.Single(errors).Message);
        var (typed, module) = Table(result, "Test.Shift");
        var plus = Nodes(module).OfType<BinaryExpressionSyntax>().Single(binary => binary.Operator == "+");
        Assert.Equal(type, Name(typed.TypeOf(plus)));
    }

    [Fact]
    public void ASubjectApplication_TypesItsCapabilityArguments()
    {
        var result = Analyze("""
            module Test.Stamp

            contextual Stamp(n: Integer): Integer
              using [Moment, CauseId]
            {
              return n

              verify "rows" {
                (1) == it(1, CauseId: "00000000-0000-0000-0000-000000000002", Moment: "2026-03-01T00:00:00Z")
              }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var (typed, module) = Table(result, "Test.Stamp");
        var application = Nodes(module).OfType<CallExpressionSyntax>().Single(call => call.Target is ItExpressionSyntax);
        Assert.Equal(
            ["Integer", "Uuid", "Instant"],
            application.Arguments.Select(argument => Name(typed.SlotAt(argument))));
        Assert.Equal(
            ["Integer", "Uuid", "Instant"],
            application.Arguments.Select(argument => Name(typed.TypeOf(argument))));
    }

    [Fact]
    public void DeepBinarySum_CompletesWithoutStackOverflow()
    {
        var body = string.Concat(Enumerable.Range(1, 200).Select(i =>
            $"let q{i} = [Box {{ V: n }}]; let a{i} = q{i}.map(x => x.V).fold(0, (acc, y) => acc + y); "))
            + "return " + string.Join(" + ", Enumerable.Range(1, 200).Select(i => $"a{i}")) + ";";
        var source = $$"""
            module Test.DeepSum

            shape Box<T> {
              V: T
            }

            private pure F(n: Integer): Integer {
              {{body}}
            }
            """;
        Assert.Empty(Errors(source));
    }

    [Fact]
    public void NestedListReduce_TypesBothParametersAndRejectsIncompatibleResult()
    {
        var ok = Analyze("""
            module Probe
            shape Pair<T> { A: T, B: T }
            private pure Expected(): List<Pair<Integer>> { return [Pair { A: 2, B: 2 }] }
            pure F(): List<Pair<Integer>>
            {
              return [[Pair { A: 1, B: 1 }], [Pair { A: 2, B: 2 }]].reduce((a, b) => a.Length == b.Length ? b : a)

              verify "selects last list" { () == Expected() }
            }
            """);
        Assert.DoesNotContain(ok.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var (typed, module) = Table(ok, "Probe");
        var reduce = Nodes(module).OfType<CallExpressionSyntax>().Single(call => call.Target is MemberAccessExpressionSyntax { MemberName: "reduce" });
        var combine = Assert.IsType<LambdaExpressionSyntax>(reduce.Arguments[0]);
        Assert.True(typed.TryGetLambdaParameter(combine, 0, out var aType));
        Assert.True(typed.TryGetLambdaParameter(combine, 1, out var bType));
        Assert.Equal("List<Pair<Integer>>", Name(aType));
        Assert.Equal("List<Pair<Integer>>", Name(bType));

        var bad = Errors("""
            module Probe
            shape Pair<T> { A: T, B: T }
            pure Broken(): List<Pair<Integer>>
            {
              return [[Pair { A: 1, B: 1 }]].reduce((a, b) => true)

              verify "row" { () == [Pair { A: 1, B: 1 }] }
            }
            """);
        Assert.Contains(bad, d => d.Code == DiagnosticCodes.ScalarSlotTypeMismatch && d.Location.Line == 5);
    }

    [Fact]
    public void SeededFoldOverNestedGenericLists_RecordsInstantiatedElementTypeOnTheElementParameter()
    {
        var result = Analyze("""
            module ReviewFoldResidual
            shape Pair<T> { A: T, B: T }
            pure NestedGenericFold(): Integer
            {
              return [[Pair { A: 1, B: 1 }], [Pair { A: 2, B: 2 }]].fold(0, (a, b) => a + b.Length)

              verify "lengths" { () == 2 }
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var (typed, module) = Table(result, "ReviewFoldResidual");
        var fold = Nodes(module).OfType<CallExpressionSyntax>().Single(call => call.Target is MemberAccessExpressionSyntax { MemberName: "fold" });
        var step = Assert.IsType<LambdaExpressionSyntax>(fold.Arguments[1]);
        Assert.True(typed.TryGetLambdaParameter(step, 0, out var accType));
        Assert.True(typed.TryGetLambdaParameter(step, 1, out var elemType));
        Assert.Equal("Integer", Name(accType));
        Assert.Equal("List<Pair<Integer>>", Name(elemType));
    }

    /// <summary>A literal outside the range has a type, so the typing errors elsewhere in the same value stay.</summary>
    [Theory]
    [InlineData("Pair<Integer>", "Pair.Full { V: \"wrong\", N: 9223372036854775808 }", DiagnosticCodes.ScalarSlotTypeMismatch)]
    [InlineData("Kept", "Kept { V: \"wrong\", N: 9223372036854775808 }", DiagnosticCodes.ScalarSlotTypeMismatch)]
    [InlineData("Pair<Integer>", "c ? Pair.Full { V: 9223372036854775808, N: 1 } : z", DiagnosticCodes.DeclaredTypeMismatch)]
    [InlineData("Held<Integer>", "c ? Held.One(9223372036854775808) : z", DiagnosticCodes.DeclaredTypeMismatch)]
    [InlineData("Kept", "c ? Kept { V: 9223372036854775808, N: 1 } : z", DiagnosticCodes.DeclaredTypeMismatch)]
    public void AnOutOfRangeLiteral_HidesNoOtherTypingError(string result, string value, string code)
    {
        var errors = Errors($$"""
            module Probe
            enum Choice { One, Two }
            union Pair<T> { Full(V: T, N: Integer) }
            union Held<T> { One(V: T), Empty }
            shape Kept { V: Integer, N: Integer }
            private pure F(c: Boolean, z: Choice): {{result}} {
              return {{value}}
            }
            """);

        Assert.Equal(new[] { code, DiagnosticCodes.IntegerCheckOutOfRange }.Order(), errors.Select(d => d.Code).Order());
    }

    /// <summary>A field keeps the type that its own module names, also where the caller does not import that name or
    /// gives it another meaning.</summary>
    [Theory]
    [InlineData("Box<Integer>", "Box.Full { V: 9223372036854775808 }")]
    [InlineData("Box<Integer>", "Box.Full(9223372036854775808)")]
    [InlineData("Plain", "Plain.Full { V: 9223372036854775808 }")]
    [InlineData("Plain", "Plain.Full(9223372036854775808)")]
    [InlineData("Kept", "Kept { V: 9223372036854775808 }")]
    [InlineData("Boolean", "Take(9223372036854775808)")]
    public void AFieldOfAnotherModule_IsJudgedByItsOwnType(string result, string value)
    {
        foreach (var own in new[] { "", "type Id: Boolean" })
        {
            var error = Assert.Single(Errors($$"""
                module Probe
                import Lib { Box, Plain, Kept, Take }
                {{own}}
                private pure F(): {{result}} {
                  return {{value}}
                }
                """, """
                module Lib
                type Id: Integer
                union Box<T> { Full(V: Id), Other(Y: T) }
                union Plain { Full(V: Id), Empty }
                shape Kept { V: Id }
                pure Take(v: Id): Boolean { return true }
                """));

            Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, error.Code);
        }
    }

    /// <summary>Each name of a type argument is resolved by the module that declares it, at any depth of the instance.</summary>
    [Theory]
    [InlineData("Box<Alias>", "Box.Full { V: # }", "\"text\"", null)]
    [InlineData("Box<Alias>", "Box.Full(#)", "\"text\"", null)]
    [InlineData("Box<Alias>", "Full(#)", "\"text\"", null)]
    [InlineData("Kept<Alias>", "k with { V: # }", "\"text\"", null)]
    [InlineData("Box<Date>", "Box.Full { V: # }", "\"text\"", DiagnosticCodes.ScalarLiteralNamesNoValue)]
    [InlineData("Outer<Date>", "o with { A.V: # }", "\"text\"", DiagnosticCodes.ScalarLiteralNamesNoValue)]
    [InlineData("Outer<Date>", "o with { B[0].V: # }", "\"text\"", DiagnosticCodes.ScalarLiteralNamesNoValue)]
    [InlineData("Kept<Shade>", "k2 with { V: # }", "Shade.Dark", null)]
    [InlineData("Box<Shade>", "Box.Full(#)", "Dark", null)]
    [InlineData("Box<Shade>", "Box.Full(#)", "Tone.Dark", DiagnosticCodes.ForeignUnionVariantValue)]
    [InlineData("Box<DayOfWeek>", "Box.Full(#)", "Shade.Dark", DiagnosticCodes.DeclaredTypeMismatch)]
    [InlineData("Box<DayOfWeek>", "Box.Full(#)", "Monday", null)]
    [InlineData("Box<DayOfWeek>", "Full { V: # }", "Monday", null)]
    public void ATypeArgument_KeepsTheModuleThatDeclaresIt(string result, string form, string value, string? code)
    {
        foreach (var parameter in new[] { "T", "Free" })
        {
            var errors = Errors($$"""
                module Probe
                import Lib { Alias, Shade }
                type Stamp: Date
                type {{parameter}}: Date
                enum Tone { Dark, Monday }
                enum Week { Monday }
                union Box<T> { Full(V: T), Empty }
                shape Kept<T> { V: T }
                shape Outer<T> { A: Kept<T>, B: List<Kept<T>> }
                private pure F(k: Kept<Alias>, k2: Kept<Shade>, o: Outer<Date>): {{result}} {
                  return {{form.Replace("#", value)}}
                }
                """, """
                module Lib
                type Stamp: String
                type Alias: Stamp
                enum Shade { Dark, Light }
                """);

            Assert.Equal(code is null ? [] : [code], errors.Select(d => d.Code));
        }
    }

    /// <summary>An item of an expected event or rejection is judged by the type of the field it names, whether a nested
    /// block or a dotted name spells it.</summary>
    [Theory]
    [InlineData("P: { Tint: Red }", null)]
    [InlineData("P.Tint: Red", null)]
    [InlineData("P: { Tints: [Red] }", null)]
    [InlineData("P: { Tint: Pink }", DiagnosticCodes.ForeignUnionVariantValue)]
    [InlineData("P: { N: 9223372036854775808 }", DiagnosticCodes.IntegerCheckOutOfRange)]
    [InlineData("P.N: 9223372036854775808", DiagnosticCodes.IntegerCheckOutOfRange)]
    public void AnExpectedPayloadItem_IsJudgedByTheTypeOfItsField(string item, string? code)
    {
        foreach (var expected in new[] { "event", "bare event", "rejection", "bare rejection", "transition" })
        {
            string Row(string kind, string written, string otherwise) => kind == expected ? written.Replace("#", item) : otherwise;
            var errors = Errors($$"""
                module Probe
                enum Hue { Red, Blue }
                enum Other { Red, Pink }
                shape Paint { Tint: Hue, Tints: List<Hue>, N: Integer }
                union Note { Add(P: Paint), Quiet }
                error Bad { Low(P: Paint) }
                pure Make(yes: Boolean): Paint { return Paint { Tint: Hue.Red, Tints: [Hue.Red], N: 1 } }
                pure Get(yes: Boolean): Integer rejects Bad {
                  if (!yes) { reject Bad.Low(Make(yes)) }
                  emit Note.Add(Make(yes))
                  return 1
                  verify "rows" {
                    (true) == 1 {{Row("event", "emits [Note.Add { # }]", "")}} {{Row("bare event", "emits [Add { # }]", "")}}
                    (false) rejects {{Row("rejection", "Bad.Low { # }", Row("bare rejection", "Low { # }", "Bad.Low"))}}
                  }
                }
                union Door {
                  Open
                  Shut
                  transitions {
                    Fit: init => Open
                    Close(yes: Boolean): Open => Shut
                      check yes rejects Bad.Low(Make(yes))
                    verify "door" {
                      Close(Open, true) == Door.Shut
                      Close(Open, false) rejects {{Row("transition", "Bad.Low { # }", "Bad.Low")}}
                    }
                  }
                }
                """);

            Assert.Equal(code is null ? [] : [code], errors.Select(d => d.Code));
        }
    }
}
