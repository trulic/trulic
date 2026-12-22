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

    [Fact]
    public void AWorkspaceKeepsEachProjectsDeliveriesSeparate()
    {
        const string earlier = """
            module Earlier
            union Notice { Paid(Id: Integer) }
            union Status { Ready, Done }
            entity Receipt {
              Id: Integer
              Status: Status
              transitions on Status {
                Notice by Id {
                  Paid: init => Ready
                  Paid: _ => unchanged
                }
              }
            }
            """;
        const string later = """
            module Later
            import Earlier
            entity Order {
              Id: Integer
              Status: Status
              transitions on Status {
                Pay: Ready => Done
                  emits Notice.Paid(Id)
              }
            }
            """;
        var workspace = DocSystemBuilder.Merge([new("earlier", Build([earlier])),
            new("later", Build([earlier, later], "Later"))], new Dictionary<string, string>());
        var page = DocumentationMarkdownEmitter.EmitFlows(workspace);
        Assert.Contains("See referenced project", page);
        Assert.DoesNotContain("Earlier.Notice.Paid by Id", page);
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
        static string Names(IReadOnlyList<DocEventSite> targets) =>
            string.Join(", ", targets.Select(t => t.Module + "." + t.Name));
        foreach (var system in new[] { docs, workspace })
            Assert.Equal([
                ("Other.Notice.Lost", "Other.Notify", "", ""),
                ("Other.Notice.Sent", "", "", ""),
                ("Sales.Notice.Lost", "", "Sales.Forward", "Read.Summary"),
                ("Sales.Notice.Sent", "Sales.Send, Service.Relay, Service.Start", "Sales.Forward", "Read.Summary"),
            ], system.Events.Select(e => ($"{e.Module}.{e.Union}.{e.Case}", Names(e.Emitters), Names(e.PossibleEmitters), Names(e.Handlers))));
        var page = DocumentationMarkdownEmitter.EmitEvents(docs)!;
        Assert.Equal(page, DocumentationMarkdownEmitter.EmitEvents(workspace));
        Assert.Equal([
            "A dotted line marks a possible case. The compiler knows the union but cannot identify the case.",
            "| [Other.Notice.Sent](Other.md#/declarations/union/4e6f74696365) | No emitter | No fact group |",
            "    n1 -.-> e2",
            "    n1 -.-> e3",
        ], page.Split('\n').Where(line => line.StartsWith("A dotted", StringComparison.Ordinal)
            || line.StartsWith("| [Other.Notice.Sent]", StringComparison.Ordinal) || line.Contains("-.->", StringComparison.Ordinal)));
    }

    [Fact]
    public void ReferencedEndpointsKeepTheirNamesWithoutLinksToAbsentPages()
    {
        var read = Build([Sources[0], Sources[2]], "Read");
        var sales = Build([Sources[0], Sources[2]], "Sales");
        foreach (var single in new[] { read, sales })
        {
            var name = single.System.Modules.Single().Name;
            var merged = DocSystemBuilder.Merge([new(name, single)], new Dictionary<string, string>());
            foreach (var docs in new[] { single.System, merged })
            {
                var sent = Assert.Single(docs.Events, row => row.Case == "Sent");
                Assert.Equal("Send", Assert.Single(sent.Emitters).Name);
                Assert.Equal("Summary", Assert.Single(sent.Handlers).Name);
                var page = DocumentationMarkdownEmitter.EmitEvents(docs)!;
                var links = page.Split('\n').Single(line => line.StartsWith("| ", StringComparison.Ordinal)
                    && line.Contains("Notice.Sent", StringComparison.Ordinal));
                Assert.Equal(name == "Read"
                    ? "| Sales.Notice.Sent | Sales.Send, Sales.Forward (possible) | [Read.Summary](Read.md#/declarations/shape/53756d6d617279) |"
                    : "| [Sales.Notice.Sent](Sales.md#/declarations/union/4e6f74696365) | [Sales.Send](Sales.md#/declarations/function/53656e64), [Sales.Forward](Sales.md#/declarations/function/466f7277617264) (possible) | Read.Summary |", links);
            }
        }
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
    public void GenericEventLabelsKeepTheirTypeArguments()
    {
        var docs = Build(["""
            module Shop
            union Notice(List<Integer>) { Sent }
            pure Relay_On(message: Notice): Integer {
              emit message
              return 1
              verify "sent" { (Notice.Sent) == 1 emits [Notice.Sent] }
            }
            """]).System;
        var page = DocumentationMarkdownEmitter.EmitEvents(docs)!;
        Assert.Equal([
            @"| [Shop.Notice.List\<Integer\>](Shop.md#/declarations/union/4e6f74696365) | [Shop.Relay\_On](Shop.md#/declarations/function/52656c61795f4f6e) (possible) | No fact group |",
            "    e0([\"Shop.Notice.List#lt;Integer#gt;\"])",
        ], page.Split('\n').Where(line => line.Contains("Notice.List", StringComparison.Ordinal)));
        Assert.Equal([
            @"**Event** · [Shop.Notice.List\<Integer\>](EVENT-FLOW.md) (possible) · No fact group",
            @"**Event** · [Shop.Notice.List\<Integer\>](EVENT-FLOW.md) · Emitted by [Shop.Relay\_On](Shop.md#/declarations/function/52656c61795f4f6e) (possible) · No fact group",
        ], DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single()).Split('\n').Where(line => line.Contains("Notice.List", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(22, 23, 0)]
    [InlineData(300, 1, 175)]
    public void LargeDiagramsKeepEachPossibleEdgeWithinTheOfflineLimit(int caseCount, int functionCount, int suffixLength)
    {
        var cases = Enumerable.Range(0, caseCount).Select(i => $"Case{i}" + new string('A', suffixLength)).ToArray();
        var functions = Enumerable.Range(0, functionCount).Select(i => $"Send{i}").ToArray();
        var source = "module Shop\nunion Notice { " + string.Join(", ", cases) + " }\n" +
            string.Join("\n", functions.Select(f => $$"""
                pure {{f}}(message: Notice): Integer {
                  emit message
                  return 1
                  verify "sent" { (Notice.{{cases[0]}}) == 1 emits [Notice.{{cases[0]}}] }
                }
                """));
        var page = DocumentationMarkdownEmitter.EmitEvents(Build([source]).System)!;
        var diagrams = page.Split("```mermaid\n").Skip(1).Select(part => part.Split("```")[0]).ToList();
        Assert.Equal(2, diagrams.Count);
        var edges = new List<string>();
        foreach (var diagram in diagrams)
        {
            Assert.InRange(diagram.Length, 1, 50_000);
            var lines = diagram.Split('\n').Select(l => l.Trim()).ToArray();
            var labels = lines.Where(l => l.Contains('[', StringComparison.Ordinal))
                .ToDictionary(l => l.Split('[')[0].TrimEnd('('), l => l.Split('"')[1]);
            var links = lines.Where(l => l.Contains(" -.-> ", StringComparison.Ordinal)).ToList();
            Assert.InRange(links.Count, 1, 500);
            foreach (var link in links)
            {
                var ids = link.Split(" -.-> ");
                edges.Add(labels[ids[0]] + " " + labels[ids[1]]);
            }
        }
        Assert.Equal(cases.SelectMany(c => functions.Select(f => $"Shop.{f} Shop.Notice.{c}")).Order(StringComparer.Ordinal),
            edges.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void OversizedNamesStayCompleteInTheTableAndDistinctInTheDiagram()
    {
        var source = "module Shop\nunion Notice { Sent }\n";
        var names = new[] { "One", "Two" }.Select(s => "Send" + new string('A', 50_000) + s).ToArray();
        foreach (var name in names)
            source += $$"""
                pure {{name}}(): Integer {
                  emit Notice.Sent
                  return 1
                  verify "sent" { () == 1 emits [Notice.Sent] }
                }

                """;
        var page = DocumentationMarkdownEmitter.EmitEvents(Build([source]).System)!;
        var parts = page.Split("```mermaid\n");
        Assert.Equal(2, parts.Length);
        foreach (var name in names)
            Assert.Contains($"[Shop.{name}]", parts[0], StringComparison.Ordinal);
        var diagram = parts[1].Split("```")[0];
        Assert.InRange(diagram.Length, 1, 50_000);
        var prefix = "Shop.Send" + new string('A', 23);
        var suffix = new string('A', 13);
        Assert.Equal([
            "flowchart LR",
            "    e0([\"Shop.Notice.Sent\"])",
            $"    n0[\"{prefix}…{suffix}One (n0)\"]",
            "    n0 --> e0",
            $"    n1[\"{prefix}…{suffix}Two (n1)\"]",
            "    n1 --> e0",
        ], diagram.TrimEnd().Split('\n'));
    }

    [Fact]
    public void AnUnrelatedUnionHasNoEventPage()
    {
        var docs = Build(["module Shop\nunion State { Draft, Open }"]).System;
        Assert.Empty(docs.Events);
        Assert.Null(DocumentationMarkdownEmitter.EmitEvents(docs));
    }
}
