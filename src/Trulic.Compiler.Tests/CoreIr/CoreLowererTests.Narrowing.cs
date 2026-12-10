using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CoreIr;

/// <summary>Values read through an alias or a narrowed option inside a pattern or a dotted name, and the contracts of
/// called functions and externs.</summary>
public sealed partial class CoreLowererTests
{
    private const string Narrowing = """
        module Core.Narrowing

        error Bad {
          Worse
          Broken
        }

        error Other {
          Gone
        }

        shape Pair {
          A: Integer
          B: Integer
        }

        type Copy: Pair

        shape Box {
          Count: Integer
        }

        shape Holder {
          N: Option<String>
          Item: Option<Box>

          check N != None && N.Length > 0 rejects Bad.Worse
        }

        pure First(p: Copy): Integer
          verify "v" {
            (Pair { A: 2, B: 1 }) == 1
            (Pair { A: 3, B: 1 }) == 0
          }
        {
          return match p {
            Pair { A: 2 } => 1
            _ => 0
          };
        }

        pure Size(s: Option<String>): Integer
          verify "some" { (Some("ab")) == 2 }
          verify "none" { (None) == 0 }
        {
          if (s != None) {
            return s.Length;
          }
          return 0;
        }

        pure Nested(b: Holder): Integer
          verify "some" { (Holder { N: Some("ab"), Item: Some(Box { Count: 1 }) }) == 3 }
          verify "none" { (Holder { N: Some("ab"), Item: None }) == 0 }
        {
          if (b.N != None && b.Item != None) {
            return b.N.Length + b.Item.Count;
          }
          return 0;
        }

        pure Total(xs: List<Decimal>): Integer
          verify "v" { ([1.5]) == 1 }
        {
          return xs.Length;
        }

        pure Held(o: Option<List<Integer>>): Integer
          verify "some" { (Some([1, 2])) == 2 }
          verify "none" { (None) == 0 }
        {
          if (o != None) {
            return Total(o);
          }
          return 0;
        }

        pure Member(n: Integer): Integer
          rejects Bad.Worse
          verify "ok" { (1) == 1 }
          verify "bad" { (0) rejects Bad.Worse }
        {
          if (n <= 0) {
            reject Bad.Worse;
          }
          return n;
        }

        pure Both(n: Integer): Integer
          rejects Bad | Other
          verify "ok" { (5) == 5 }
          verify "worse" { (0) rejects Bad.Worse }
          verify "broken" { (1) rejects Bad.Broken }
          verify "gone" { (2) rejects Other.Gone }
        {
          if (n == 0) {
            reject Bad.Worse;
          }
          if (n == 1) {
            reject Bad.Broken;
          }
          if (n == 2) {
            reject Other.Gone;
          }
          return n;
        }

        pure Calls(n: Integer): Integer
          rejects Bad | Other
          verify "ok" { (5) == 10 }
          verify "worse" { (0) rejects Bad.Worse }
          verify "broken" { (1) rejects Bad.Broken }
          verify "gone" { (2) rejects Other.Gone }
        {
          let m = Member(n);
          return m + Both(n);
        }
        """;

    private static CoreFunction Narrowed(string name) => Function(Narrowing, name);

    /// <summary>A record pattern over a value whose type aliases the record reads the record's field past the alias.</summary>
    [Fact]
    public void RecordPatternOverAnAlias_ReadsTheFieldPastTheAlias()
    {
        var decision = Assert.IsType<CoreDecision>(Returned(Narrowed("First")));

        Assert.Equal("convert(match#1 -> Pair).A == 2", CoreText.Of(decision.Branches[0].Test));
        Assert.Equal(new BoundConversionKind.ToBase(1), CoreWalk.DescendantsAndSelf(decision.Branches[0].Test).OfType<CoreConversion>().Single().Conversion);
    }

    /// <summary>A dotted name whose prefix a presence test narrows reads the value that prefix holds before its member.</summary>
    [Fact]
    public void NarrowedPathPrefixes_ReadTheValueTheOptionHolds()
    {
        var size = Assert.IsType<CoreIf>(Narrowed("Size").Body!.Block.Statements[0]).Then;
        Assert.Equal("return s#0.value.!Length;", CoreText.Of(Assert.Single(size.Statements)));
        Assert.Equal("String", CoreWalk.DescendantsAndSelf(size).OfType<CoreIntrinsicCall>().Single().Owner?.Type.Format());

        var nested = Assert.IsType<CoreIf>(Narrowed("Nested").Body!.Block.Statements[0]).Then;
        Assert.Equal("return (b#0.N.value.!Length + b#0.Item.value.Count);", CoreText.Of(Assert.Single(nested.Statements)));
        Assert.Equal("String", CoreWalk.DescendantsAndSelf(nested).OfType<CoreIntrinsicCall>().Single().Owner?.Type.Format());

        var check = Assert.Single(Declaration<CoreShape>(Lower(Narrowing), "Holder").Checks);
        Assert.Equal("check ((self.N != None) && (self.N.value.!Length > 0)) else ValidationError.Worse", CoreText.Of(check));
    }

    /// <summary>A called function's contract names the owner of a member channel and every channel of a written union.</summary>
    [Fact]
    public void CalleeContract_ResolvesMemberChannels_AndKeepsEveryChannel()
    {
        var calls = Narrowed("Calls").Body!.Block;
        var member = Assert.IsType<CoreCall>(Assert.IsType<CoreLet>(calls.Statements[0]).Value).Callee!;
        Assert.Equal(["Bad"], member.Rejects.Select(type => type.Type.Format()));
        Assert.Equal(["Bad.Worse"], member.Kinds.ToArray());

        var both = CoreWalk.DescendantsAndSelf(calls).OfType<CoreCall>().Single(call => call.Name == "Both").Callee!;
        Assert.Equal(["Bad", "Other"], both.Rejects.Select(type => type.Type.Format()));
        Assert.Equal(["Bad.Worse", "Bad.Broken", "Other.Gone"], both.Kinds.ToArray());
    }

    /// <summary>A row of an extern that answers <c>Result&lt;T, E&gt;</c> checks a <c>T</c>.</summary>
    [Fact]
    public void ExternRows_CheckTheSuccessValue()
    {
        var shapes = TrulicParser.Parse("""
            module Core.Shapes

            shape Pair {
              A: Integer
              B: Integer
            }
            """);
        var remote = TrulicParser.Parse("""
            extern module Core.Remote impl "Remote.impl.cs"

            import Core.Shapes

            error FetchError {
              Missing
            }

            public extern Fetch(id: Integer): Result<Pair, FetchError>
              because "the host looks the pair up"
              verify "finds" {
                (1) is { A + B == 3 }
              }
            """);
        var analysis = SemanticAnalyzer.Analyze([shapes, remote]);
        Assert.Empty(analysis.Diagnostics.Where(diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));

        var fetch = Declaration<CoreFunction>(CoreLowerer.Lower(analysis.Hir.Single(module => module.Name == "Core.Remote")), "Fetch");
        var row = fetch.Verify.Single().Rows.Single();
        Assert.All(CoreWalk.DescendantsAndSelf(row).OfType<CoreIt>(), subject => Assert.Equal("Pair", subject.Type?.Type.Format()));
        Assert.Equal(["A:Integer", "B:Integer"], CoreWalk.DescendantsAndSelf(row).OfType<CoreMember>().Select(member => $"{member.Member}:{member.Type?.Type.Format()}"));
    }

    /// <summary>A narrowed option of a container that fills a slot of wider element types holds its values at the slot's
    /// types.</summary>
    [Fact]
    public void NarrowedContainerInAWiderSlot_ConvertsItsContents()
    {
        var then = Assert.IsType<CoreIf>(Narrowed("Held").Body!.Block.Statements[0]).Then;
        var call = Assert.IsType<CoreCall>(Assert.IsType<CoreReturn>(Assert.Single(then.Statements)).Value);

        Assert.Equal("Total(convert(o#0.value -> List<Decimal>))", CoreText.Of(call));
        Assert.Equal(new BoundConversionKind.Contents(), Assert.IsType<CoreConversion>(Assert.Single(call.Arguments)).Conversion);
    }
}
