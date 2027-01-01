using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class FlowExecutionTests
{
    [Fact]
    public void CheckoutCommitsThePaymentAndOnlyPaysItsOrder()
    {
        var topic = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "docs", "guide", "language", "transactions.md"))
            .ReplaceLineEndings("\n");
        var source = ReadmeExampleTests.FencedBlock(topic, "trulic emit", 0);
        var host = "using System.Linq;\n" + ReadmeExampleTests.FencedBlock(topic, "csharp", 0) + """

            public static class Probe
            {
                public static object[] Run()
                {
                    var payment = Payment.Create(Id: 2L, OrderId: 1L);
                    var first = Order.Create(Id: 1L);
                    var second = Order.Create(Id: 2L);
                    var batches = new List<Flow.Batch>();
                    var missing = Checkout.Capture(payment, [second], batches.Add);
                    var before = batches.Count;
                    var success = Checkout.Capture(payment, [first, second], batches.Add);
                    var batch = batches[0];
                    var orders = batch.Instances.OfType<Order>();
                    var paid = orders.Single(o => o.Status == OrderState.Paid);
                    var open = orders.Single(o => o.Status == OrderState.Open);
                    var captured = batch.Instances.OfType<Payment>().Single();
                    return [missing.Failure, before, success.Failure, batches.Count, batch.Instances.Count,
                        captured.Status == PaymentState.Captured, paid.Id, open.Id, batch.Events.Count,
                        batch.Events[0].Equals(CaptureEvent.Captured(1L)), payment.Status == PaymentState.Pending];
                }
            }
            """;

        Assert.Equal<object?>(["Missing recipient", 0, null, 1, 3, true, 1L, 2L, 1, true, true], Execute([source], host));
    }

    [Fact]
    public void TheHostCommitsOneBatchOnlyAfterEveryDeliverySucceeds()
    {
        string[] sources = [
            """
            module Events
            union PaymentEvent { Captured(OrderId: Integer) }
            union OrderEvent { Paid(OrderId: Integer), Cancelled(OrderId: Integer) }
            union Status { Ready, Done }
            """,
            """
            module Stock
            import Events
            private error Stop { Blocked(Id: Integer) }
            private entity Shipment(OrderId) {
              OrderId: Integer
              Status: Status
              transitions on Status {
                OrderEvent by OrderId {
                  Paid p: init => Ready
                    check p.OrderId > 0 rejects Stop.Blocked(p.OrderId)
                  Paid: _ => unchanged
                  Cancelled: init => unchanged
                  Cancelled: _ => unchanged
                }
              }
            }
            """,
            """
            module Sales
            import Events
            entity Order {
              Id: Integer
              Status: Status
              transitions on Status {
                PaymentEvent by OrderId {
                  Captured: Ready => Done
                    emits OrderEvent.Paid(Id)
                    emits OrderEvent.Paid(Id)
                  Captured: _ => unchanged
                }
              }
            }
            """,
            """
            module Audit.Generated
            shape Flow { Number: Integer }
            """,
            """
            module Audit
            import Events
            entity Log {
              Id: Integer
              Status: Status
              transitions on Status {
                PaymentEvent by OrderId {
                  Captured: init => Ready
                  Captured: _ => unchanged
                }
              }
            }
            """,
            """
            module Billing
            import Events
            entity Payment {
              Id: Integer
              Status: Status
              transitions on Status {
                init { Id: 2, Status: Status.Ready }
                Capture(id: Integer): Ready => Done
                  emits PaymentEvent.Captured(id)
                  emits OrderEvent.Cancelled(id)
              }
            }
            """
        ];
        const string host = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Billing;
            using Sales;
            using Stock;
            using Events;
            using Trulic.Runtime;
            using Audit.__Trulic;

            public static class Probe
            {
                public static object[] Run()
                {
                    Order Draft(long id) => new DomainRestorer().Restore<Order>(
                        new Dictionary<string, object> { ["Id"] = id, ["Status"] = Status.Ready }).Value;
                    var batches = new List<Flow.Batch>();
                    var payment = PaymentTransitions.Initial;
                    var capture = PaymentTransitions.Capture(payment, 1L);
                    var ok = Flow.Run([Draft(1)], capture, batches.Add);
                    var missing = Flow.Run([], capture, batches.Add);
                    var limited = Flow.Run([Draft(1)], capture, batches.Add, limit: 3);
                    var rejected = Flow.Run([Draft(0)], PaymentTransitions.Capture(payment, 0L), batches.Add);
                    var batch = batches.Single();
                    var order = batch.Instances.OfType<Order>().Single();
                    var shipment = batch.Instances.OfType<Shipment>().Single();
                    var replay = OrderTransitions.Replay(Draft(1), batch.Events.OfType<PaymentEvent>());
                    return [ok.Failure, Flow.Describe(ok), batch.Events.Count, batch.Instances.Count,
                        order.Status == Status.Done, shipment.OrderId, shipment.Status == Status.Ready,
                        replay.Status == Status.Done, missing.Failure, limited.Failure, rejected.Failure,
                        System.Text.Json.JsonSerializer.Serialize(shipment),
                        shipment.GetType().IsDefined(typeof(System.Text.Json.Serialization.JsonConverterAttribute), false),
                        rejected.Rejection!.GetType().IsDefined(typeof(System.Text.Json.Serialization.JsonConverterAttribute), false),
                        System.Text.Json.JsonSerializer.Serialize(rejected.Rejection), payment.Status == Status.Ready];
                }
            }
            """;

        Assert.Equal<object?>([
            null,
            """
            Events.PaymentEvent.Captured → Audit.Log(1)
            Events.PaymentEvent.Captured → Sales.Order(1)
            Events.OrderEvent.Cancelled → Stock.Shipment(1)
            Events.OrderEvent.Paid → Stock.Shipment(1)
            Events.OrderEvent.Paid → Stock.Shipment(1)
            """.ReplaceLineEndings("\n"),
            4, 4, true, 1L, true, true, "Missing recipient", "Delivery limit reached", "Recipient rejected",
            """{"OrderId":1,"Status":{"$type":"Ready"}}""", true, true, """{"Id":0}""", true
        ], Execute(sources, host));
    }

    [Fact]
    public void ReplayDoesNotEvaluateOutgoingEvents()
    {
        const string source = """
            module Store
            union Counted { Count(N: Integer) }
            union Notice { Added(N: Integer) }
            shape Counter {
              N: Integer
              transitions {
                init { N: 0 }
                Counted {
                  Count c: _ => with { N: c.N }
                    emits Notice.Added(c.N + 1)
                }
              }
            }
            """;
        const string host = """
            using Store;
            using System.Linq;

            public static class Probe
            {
                public static object[] Run()
                {
                    var live = CounterTransitions.Apply(CounterTransitions.Initial, Counted.Count(3L));
                    var replay = CounterTransitions.Replay(new[] { Counted.Count(long.MaxValue) });
                    return [live.Result.N, live.Events.Single().Equals(Notice.Added(4L)), replay.N];
                }
            }
            """;
        Assert.Equal<object?>([3L, true, long.MaxValue], Execute([source], host));
    }

    [Fact]
    public void ReferencedProjectsKeepSeparateQueuesForTheSameEvent()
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
            shape Generated { V: Integer }
            entity Shipment {
              Id: Integer
              Status: Status
              transitions on Status {
                Notice by Id {
                  Paid: init => Ready
                  Paid: _ => unchanged
                }
              }
            }
            entity Order {
              Id: Integer
              Status: Status
              transitions on Status {
                init { Id: 2, Status: Status.Ready }
                Pay: Ready => Done
                  emits Notice.Paid(Id)
              }
            }
            """;
        const string host = """
            using Later;
            using System.Linq;
            public static class Probe
            {
                public static object[] Run()
                {
                    var command = OrderTransitions.Pay(OrderTransitions.Initial);
                    var result = Later.__Trulic.Flow.Run([], command, _ => {});
                    return [result.Failure, result.Steps.Single().Recipient];
                }
            }
            """;
        string[] paths = ["Earlier/Test.trulic", "Later/Test.trulic"];
        var projects = new ProjectBoundaries([
            new("Later", TrulicProjectConfig.Empty, [paths[1]], ["Earlier"]),
            new("Earlier", TrulicProjectConfig.Empty, [paths[0]], [])
        ]);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(earlier), TrulicParser.Parse(later)]);
        var config = projects.WithReferencePrefixes(null, analysis.Modules, paths);
        var emitted = CodeGenPipeline.EmitProject([analysis.Modules[0]], [paths[0]], null, EmitMode.Production).ToList();
        emitted.AddRange(CodeGenPipeline.EmitProject(analysis.Modules, paths, config, EmitMode.Production, new HashSet<string> { "Later" }));
        Assert.Equal<object?>([null, "Later.Shipment"], ExecuteHost(emitted, host));

        var plain = earlier[..earlier.IndexOf("entity Receipt", StringComparison.Ordinal)];
        var unmarked = SemanticAnalyzer.Analyze([TrulicParser.Parse(plain), TrulicParser.Parse(later)],
            modulePaths: paths, projects: projects);
        Assert.Contains(unmarked.Diagnostics, d => d.Code == "TRULIC2189" && d.Message.Contains("Earlier.Notice", StringComparison.Ordinal));

        var invalid = later.Replace("emits Notice.Paid(Id)", """
            emits Notice.Paid(Id)
                verify "other project" {
                  Pay(Order { Id: 2, Status: Status.Ready }) is { Status: Status.Done }
                    given [Receipt { Id: 2, Status: Status.Ready }] expect []
                }
            """, StringComparison.Ordinal);
        var refused = SemanticAnalyzer.Analyze([TrulicParser.Parse(earlier), TrulicParser.Parse(invalid)],
            modulePaths: paths, projects: projects);
        Assert.Contains(refused.Diagnostics, d => d.Code == "TRULIC2006" && d.Message.Contains("project entity", StringComparison.Ordinal));
    }

    private static object?[] Execute(string[] sources, string host)
    {
        var modules = sources.Select(source => TrulicParser.Parse(source)).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules,
            [.. modules.Select((_, i) => $"Module{i}.trulic")], config: null, mode: EmitMode.Production).ToList();
        return ExecuteHost(emitted, host);
    }

    private static object?[] ExecuteHost(List<(string HintName, string SourceText)> emitted, string host)
    {
        emitted.Add(("Host.cs", host));
        var compilation = CSharpCompilation.Create("Flow_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "project flow");
        return (object?[])Assembly.Load(pe.ToArray()).GetType("Probe")!.GetMethod("Run")!.Invoke(null, null)!;
    }
}
