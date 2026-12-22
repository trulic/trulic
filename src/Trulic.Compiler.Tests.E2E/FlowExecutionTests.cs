using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class FlowExecutionTests
{
    [Fact]
    public void TheHostCommitsOneBatchOnlyAfterEveryDeliverySucceeds()
    {
        string[] sources = [
            """
            module Events
            union PaymentEvent { Captured(OrderId: Integer) }
            union OrderEvent { Paid(OrderId: Integer), Cancelled(OrderId: Integer) }
            union Status { Ready, Done }
            error Stop { Blocked }
            """,
            """
            module Stock
            import Events
            entity Shipment(OrderId) {
              OrderId: Integer
              Status: Status
              transitions on Status {
                OrderEvent by OrderId {
                  Paid p: init => Ready
                    check p.OrderId > 0 rejects Stop.Blocked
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
            using Trulic.Generated;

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
                        rejected.Rejection != null, payment.Status == Status.Ready];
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
            4, 4, true, 1L, true, true, "Missing recipient", "Delivery limit reached", "Recipient rejected", true, true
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

    private static object?[] Execute(string[] sources, string host)
    {
        var modules = sources.Select(source => TrulicParser.Parse(source)).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules,
            [.. modules.Select((_, i) => $"Module{i}.trulic")], config: null, mode: EmitMode.Production).ToList();
        emitted.Add(("Host.cs", host));
        var compilation = CSharpCompilation.Create("Flow_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "project flow");
        return (object?[])Assembly.Load(pe.ToArray()).GetType("Probe")!.GetMethod("Run")!.Invoke(null, null)!;
    }
}
