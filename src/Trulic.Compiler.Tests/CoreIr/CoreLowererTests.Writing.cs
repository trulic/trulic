using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CoreIr;

/// <summary>Values a C# writer reads from the core IR alone: a narrowed option a receiver call reads, a case built with
/// braces, and a function called on an enum member.</summary>
public sealed partial class CoreLowererTests
{
    private const string Writing = """
        module Core.Writing

        error Bad {
          Worse
          Said(Detail: String)
        }

        type Code: Integer
          check value > 0 rejects Low("low")

        enum Color {
          Red
          Blue
        }

        union Choice {
          Nothing
          Emit(Code: String)
        }

        union Room {
          Free
          Booked(Guest: String)

          transitions {
            Book(guest: String) {
              Free => Booked { Guest: guest }
            }
          }
        }

        shape Subject {
          Items: List<Integer>

          example Sample {
            Items: [1, 2]
          }
        }

        shape Page {
          Number: Integer

          check Number >= 1 rejects Bad.Said("num")
        }

        shape Holder {
          N: Option<String>

          check N != None && N.startsWith("a") rejects Bad.Worse
        }

        pure Starts(s: Option<String>): Boolean
          verify "some" { (Some("ab")) == true }
          verify "none" { (None) == false }
        {
          if (s != None) {
            return s.startsWith("a");
          }
          return false;
        }

        pure FieldStarts(b: Holder): Boolean
          verify "some" { (Holder { N: Some("ab") }) == true }
        {
          if (b.N != None) {
            return b.N.startsWith("a");
          }
          return false;
        }

        pure Braced(n: Integer): Choice
          verify "emit" { (1) == Choice.Emit { Code: "x" } }
          verify "nothing" { (0) == Choice.Nothing }
        {
          return table (n) {
            (1) => Choice.Emit { Code: "x" }
            (_) => Choice.Nothing
          };
        }

        pure Describe(c: Color): String
          verify "red" { (Color.Red) == "red" }
          verify "blue" { (Color.Blue) == "blue" }
        {
          return match c {
            Color.Red => "red"
            Color.Blue => "blue"
          };
        }

        pure Positive(n: Integer): Integer
          rejects Code.Low
          verify "ok" { (1) == 1 }
          verify "low" { (0) rejects Code.Low }
        {
          if (n <= 0) {
            reject Code.Low;
          }
          return n;
        }

        pure Small(n: Integer): Integer
          rejects Bad.Worse
          check n < 10 rejects Bad.Worse
          verify "ok" { (1) == 1 }
          verify "big" { (10) rejects Bad.Worse }
        {
          return n;
        }

        shape LastView {
          Last: Option<Integer>
          example Sample { Last: Subject.Sample.Items.Last }
        }

        pure LowMessage(): String
          verify "m" { () == "low" }
        {
          let m = Code.Low.Message;
          return m;
        }

        pure DescribeRed(): String
          verify "red" { () == "red" }
        {
          return Color.Red.Describe();
        }
        """;

    private static CoreFunction Written(string name) => Function(Writing, name);

    /// <summary>A receiver call on an option a presence test narrows reads the value the option holds, whether the
    /// receiver is a parameter, a field of a parameter, or a field a record's check reads.</summary>
    [Fact]
    public void NarrowedReceiverOfACall_ReadsTheValueTheOptionHolds()
    {
        var parameter = Assert.IsType<CoreIf>(Written("Starts").Body!.Block.Statements[0]).Then;
        Assert.Equal("return !startsWith(s#0.value, a);", CoreText.Of(Assert.Single(parameter.Statements)));

        var field = Assert.IsType<CoreIf>(Written("FieldStarts").Body!.Block.Statements[0]).Then;
        Assert.Equal("return !startsWith(b#0.N.value, a);", CoreText.Of(Assert.Single(field.Statements)));

        var check = Assert.Single(Declaration<CoreShape>(Lower(Writing), "Holder").Checks);
        Assert.Equal("check ((self.N != None) && !startsWith(self.N.value, a)) else Bad.Worse", CoreText.Of(check));
    }

    /// <summary>A case written with braces builds that case, its fields named.</summary>
    [Fact]
    public void BracedCase_BuildsTheCase()
    {
        var decision = Assert.IsType<CoreDecision>(Returned(Written("Braced")));
        var built = Assert.IsType<CoreCaseConstruct>(decision.Branches[0].Body);
        Assert.Equal("Emit", built.Case);
        Assert.Equal("Choice", built.Owner?.Name.Format());
        Assert.Equal(["Code"], built.Payload.Select(field => field.Field));
    }

    /// <summary>A rejection kind names the error or the alias the written name qualifies it by, a check's rejection
    /// included, and a member read of the kind reads it from that kind.</summary>
    [Fact]
    public void AliasRejectionKind_NamesItsAlias_AndItsMembersReadFromIt()
    {
        var reject = Assert.IsType<CoreReject>(Assert.IsType<CoreIf>(Written("Positive").Body!.Block.Statements[0]).Then.Statements.Single());
        var kind = Assert.IsType<CoreCaseConstruct>(reject.Error);
        Assert.Equal(("Code", "Low"), (kind.Owner?.Name.Format(), kind.Case));

        var check = Assert.IsType<CoreCaseConstruct>(Assert.Single(Written("Small").Checks).Rejects);
        Assert.Equal(("Bad", "Worse"), (check.Owner?.Name.Format(), check.Case));

        var said = Assert.IsType<CoreCaseConstruct>(Assert.Single(Declaration<CoreShape>(Lower(Writing), "Page").Checks).Rejects);
        Assert.Equal(("Bad", "Said"), (said.Owner?.Name.Format(), said.Case));

        var message = Assert.IsType<CoreMember>(Assert.IsType<CoreLet>(Written("LowMessage").Body!.Block.Statements[0]).Value);
        Assert.Equal("Message", message.Member);
        var owner = Assert.IsType<CoreCaseConstruct>(message.Object);
        Assert.Equal(("Code", "Low"), (owner.Owner?.Name.Format(), owner.Case));
    }

    /// <summary>A case written by its bare name with braces, as a transition's target, builds that case.</summary>
    [Fact]
    public void BareBracedCaseTarget_BuildsTheCase()
    {
        var machine = Declaration<CoreUnion>(Lower(Writing), "Room").Transitions!;
        var target = Assert.IsType<CoreCaseConstruct>(Assert.Single(Assert.Single(machine.Operations).Arms).NextState);
        Assert.Equal(("Room", "Booked"), (target.Owner?.Name.Format(), target.Case));
    }

    /// <summary>A field of an example, and a built-in member of that field, read from the example.</summary>
    [Fact]
    public void ExampleFieldPath_ReadsTheExample_ThenItsField()
    {
        var view = Declaration<CoreShape>(Lower(Writing), "LastView");
        var last = Assert.IsType<CoreIntrinsicCall>(view.Examples.Single().Fields.Single().Value);
        Assert.Equal("Last", last.Name);
        var items = Assert.IsType<CoreMember>(Assert.Single(last.Arguments));
        Assert.Equal("Items", items.Member);
        var example = Assert.IsType<CoreSymbolRef>(items.Object);
        Assert.Equal((CoreSymbolKind.Example, "Sample"), (example.Kind, example.Name));
    }

    /// <summary>A call through an import's alias names the module that declares the function, also where a type of that
    /// module shares the function's name, and where a module the caller does not import is named as the alias is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CallThroughAnImportAlias_NamesTheDeclaringModule(bool unrelatedModuleNamedAsTheAlias)
    {
        var right = """
            module Links.Right
            shape Item { V: String }
            pure Item(n: Integer): Integer verify "one" { (1) == 1 } { return n; }
            pure Leaf(n: Integer): Integer verify "one" { (1) == 1 } { return n; }
            """;
        var use = """
            module Links.Use
            import Links.Right as R { Item, Leaf }
            pure Run(n: Integer): Integer verify "two" { (1) == 2 } { return R.Item(R.Leaf(n)); }
            """;
        var unrelated = """
            module R
            pure Other(n: Integer): Integer verify "one" { (1) == 1 } { return n; }
            """;
        string[] sources = unrelatedModuleNamedAsTheAlias ? [unrelated, right, use] : [right, use];
        var result = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var run = CoreLowerer.Lower(result.Hir.Single(module => module.Name == "Links.Use")).DeclarationsOf<CoreFunction>().Single();
        var calls = CoreWalk.DescendantsAndSelf(run.Body!).OfType<CoreCall>().Select(call => $"{call.Target?.Module}.{call.Name}");
        Assert.Equal(["Links.Right.Item", "Links.Right.Leaf"], calls);
    }

    /// <summary>A field of an example named through an import's alias reads the example the qualified root names, then
    /// each field after it.</summary>
    [Fact]
    public void ImportQualifiedExampleFieldPath_ReadsTheExample_ThenItsField()
    {
        var data = """
            module Links.Data
            shape Subject {
              Items: List<Integer>
              example Sample { Items: [1, 2] }
            }
            """;
        var use = """
            module Links.Reader
            import Links.Data as D { Subject }
            shape LastView {
              Last: Option<Integer>
              example Sample { Last: D.Subject.Sample.Items.Last }
            }
            """;
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(data), TrulicParser.Parse(use)]);
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var view = CoreLowerer.Lower(result.Hir.Single(module => module.Name == "Links.Reader")).DeclarationsOf<CoreShape>().Single();
        var last = Assert.IsType<CoreIntrinsicCall>(view.Examples.Single().Fields.Single().Value);
        Assert.Equal("Last", last.Name);
        var items = Assert.IsType<CoreMember>(Assert.Single(last.Arguments));
        Assert.Equal("Items", items.Member);
        var example = Assert.IsType<CoreSymbolRef>(items.Object);
        Assert.Equal((CoreSymbolKind.Example, "Sample"), (example.Kind, example.Name));
    }

    /// <summary>A function called on an enum member takes the member as its receiver.</summary>
    [Fact]
    public void CallOnAnEnumMember_CallsTheFunction_WithTheMemberAsReceiver()
    {
        var call = Assert.IsType<CoreCall>(Returned(Written("DescribeRed")));
        Assert.Equal("Describe", call.Name);
        Assert.Equal(CoreCallForm.Receiver, call.Form);
        var receiver = Assert.IsType<CoreSymbolRef>(Assert.Single(call.Arguments));
        Assert.Equal(CoreSymbolKind.EnumMember, receiver.Kind);
    }
}
