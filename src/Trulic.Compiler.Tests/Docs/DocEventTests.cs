using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

public sealed class DocEventTests
{
    private static readonly string[] Sources =
    [
        """
        module Sales
        union Notice { Sent(Value: Integer), Lost }
        pure Send(n: Integer): Integer {
          emit Sent(n)
          emit Notice.Sent(n)
          return n
          verify "example" { (1) == 1 emits [Notice.Sent(1), Notice.Sent(1)] }
        }
        pure Forward(message: Notice): Integer {
          emit message
          return 1
          verify "example" { (Notice.Lost) == 1 emits [Notice.Lost] }
        }
        """,
        """
        module Service
        import Sales as S
        pure Relay(n: Integer): Integer {
          return S.Send(n)
          verify "example" { (2) == 2 }
        }
        pure Start(n: Integer): Integer {
          return Relay(n)
          verify "example" { (3) == 3 }
        }
        """,
        """
        module Read
        import Sales
        shape Summary {
          Count: Integer
          transitions {
            init { Count: 0 }
            Notice {
              Sent: _ => with { Count: Count + 1 }
              Lost: _ => unchanged
            }
          }
        }
        """,
        """
        module Other
        union Notice { Sent, Lost }
        pure Notify(): Integer {
          emit Notice.Lost
          return 0
          verify "example" { () == 0 emits [Notice.Lost] }
        }
        """,
    ];

    private static DocBuild Build(IEnumerable<string> sources, string? documented = null)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        return DocSystemBuilder.Build(modules, analysis, documented: documented is null ? null : new HashSet<string> { documented });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CasesKeepTheirDeclaringModuleAcrossCallsAndWorkspaceMembers(bool reverse)
    {
        var sources = reverse ? Sources.Reverse() : Sources;
        var docs = Build(sources).System;
        var members = new[]
        {
            new DocMemberBuild("sales", Build([Sources[0]])),
            new DocMemberBuild("read", Build([Sources[0], Sources[2]], "Read")),
            new DocMemberBuild("service", Build([Sources[0], Sources[1]], "Service")),
            new DocMemberBuild("other", Build([Sources[3]])),
        };
        var workspace = DocSystemBuilder.Merge(reverse ? members.Reverse().ToList() : members, new Dictionary<string, string>());
        static string Names(IReadOnlyList<DocDeclarationTarget> targets) =>
            string.Join(", ", targets.Select(t => t.Module + "." + t.Name));
        foreach (var system in new[] { docs, workspace })
            Assert.Equal([
                ("Other.Notice.Lost", "Other.Notify", "", ""),
                ("Other.Notice.Sent", "", "", ""),
                ("Sales.Notice.Lost", "", "Sales.Forward", "Read.Summary"),
                ("Sales.Notice.Sent", "Sales.Send, Service.Relay, Service.Start", "Sales.Forward", "Read.Summary"),
            ], system.Events.Select(e => ($"{e.Module}.{e.Union}.{e.Case}", Names(e.Emitters), Names(e.PossibleEmitters), Names(e.Handlers))));
        Assert.Equal(DocumentationMarkdownEmitter.EmitEvents(docs), DocumentationMarkdownEmitter.EmitEvents(workspace));
    }

    [Fact]
    public void AHostCanSupplyATypeCaseWithoutAnEmitter()
    {
        var docs = Build(["""
            module Shop
            shape Payment { Amount: Integer }
            union Notice(Payment) { Cancelled }
            union Order {
              Draft
              Paid
              transitions {
                Notice {
                  Payment: Draft => Paid
                  Payment: Paid => unchanged
                  Cancelled: _ => unchanged
                }
              }
            }
            """]).System;
        Assert.Equal([("Cancelled", true, "Order"), ("Payment", true, "Order")],
            docs.Events.Select(e => (e.Case, e.HostSupplied, Assert.Single(e.Handlers).Name)));
    }

    [Fact]
    public void AnUnrelatedUnionHasNoEventPage()
    {
        var docs = Build(["module Shop\nunion State { Draft, Open }"]).System;
        Assert.Empty(docs.Events);
        Assert.Null(DocumentationMarkdownEmitter.EmitEvents(docs));
    }
}
