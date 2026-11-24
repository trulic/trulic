using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// An <c>add</c>/<c>set</c> receiver whose element type its own items infer (a list or map
/// literal, a chain on one, or an unannotated <c>let</c> of one) is no target for the added item
/// (§3.3.1): a sibling pair in the item is TRULIC2093 at the pair, read or unread. A receiver
/// whose type is declared (an annotated <c>let</c>, a parameter) is a target, and so is a literal
/// receiver that takes the call's written slot; there each leaf lands and the program is accepted.
/// </summary>
public class InferredReceiverEvidenceTests
{
    private const string Header = "type UserId: Integer\ntype OrderId: Integer\nunion Id(UserId, OrderId)\n"
        + "shape Pair<T> { A: T, B: T }\nunion Two<T> {\n Both(X: T, Y: T)\n None2\n}\n";

    /// <summary>A receiver: statements before the value, the value over the item <c>E</c>, and
    /// the slot a reader gives it.</summary>
    private sealed record Receiver(string Before, string Value, string Slot);

    private static Receiver ReceiverOf(string name) => name switch
    {
        "list-literal" => new("", "[Pair { A: 1, B: 1 }].add(E)", "List<Pair<Integer>>"),
        "unannotated-let" => new("let r = [Pair { A: 1, B: 1 }];", "r.add(E)", "List<Pair<Integer>>"),
        "map-literal" => new("", "Map { \"k\": Pair { A: 1, B: 1 } }.set(\"j\", E)", "Map<String, Pair<Integer>>"),
        "chain" => new("", "[Pair { A: 1, B: 1 }].add(Pair { A: 1, B: 1 }).add(E)", "List<Pair<Integer>>"),
        "variant-receiver" => new("", "[Two.Both { X: 1, Y: 1 }].add(F)", "List<Two<Integer>>"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private const string Evidence = "Pair { A: u, B: o }";
    private const string VariantEvidence = "Two.Both { X: u, Y: o }";

    private static readonly string[] Receivers = ["list-literal", "unannotated-let", "map-literal", "chain", "variant-receiver"];

    public static IEnumerable<object[]> Cells() =>
        from receiver in Receivers
        from reader in new[] { "return", "argument", "annotated-let" }
        select new object[] { receiver, reader };

    private static string Source(Receiver receiver, string reader, string item, string variantItem, string? declared = null)
    {
        var value = receiver.Value.Replace("E", item, StringComparison.Ordinal).Replace("F", variantItem, StringComparison.Ordinal);
        var (returns, read) = reader switch
        {
            "return" => (receiver.Slot, "return x;"),
            "annotated-let" => (receiver.Slot, $"let n: {receiver.Slot} = x; return n;"),
            "argument" => ("Integer", "return Take(x);"),
            _ => ("Integer", "return 1;"),
        };
        return "module Probe\n" + Header
            + $"private pure Take(v: {receiver.Slot}): Integer {{ return 1; }}\n"
            + $"private pure F(u: UserId, o: OrderId{declared}): {returns}\n"
            + $"{{ {receiver.Before} let x = {value}; {read} }}";
    }

    private static Diagnostic Refusal(string source, string second)
    {
        var at = source.LastIndexOf(second, StringComparison.Ordinal) + second.Length - 1;
        return new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void AnItemAddedToAReceiverItsItemsInfer_IsOneRefusalReadOrUnread(string receiver, string reader)
    {
        var r = ReceiverOf(receiver);
        var second = receiver == "variant-receiver" ? "Y: o" : "B: o";
        var read = Source(r, reader, Evidence, VariantEvidence);
        Assert.Equal([Refusal(read, second)], SemanticAnalyzer.Analyze([TrulicParser.Parse(read)]).Diagnostics);
        var unread = Source(r, "none", Evidence, VariantEvidence);
        Assert.Equal([Refusal(unread, second)], SemanticAnalyzer.Analyze([TrulicParser.Parse(unread)]).Diagnostics);
    }

    public static IEnumerable<object[]> Controls() =>
    [
        // A declared receiver: an annotated `let`, a parameter.
        ["let r: List<Pair<Integer>> = [Pair { A: 1, B: 1 }]; let x = r.add(Pair { A: u, B: o }); return 1;", ""],
        ["let x = r.add(Pair { A: u, B: o }); return 1;", ", r: List<Pair<Integer>>"],
        // A literal receiver that takes the call's written slot.
        ["let x: List<Pair<Integer>> = [Pair { A: 1, B: 1 }].add(Pair { A: u, B: o }); return 1;", ""],
        ["let x: List<Pair<Integer>> = [].add(Pair { A: u, B: o }); return 1;", ""],
        // A union of the aliases as the declared element: each leaf keeps its case.
        ["let r: List<Pair<Id>> = [Pair { A: u, B: u }]; let x = r.add(Pair { A: u, B: o }); return 1;", ""],
        // No sibling pair: the same alias, and an alias beside its base.
        ["let x = [Pair { A: 1, B: 1 }].add(Pair { A: u, B: u }); return 1;", ""],
        ["let x = [Pair { A: 1, B: 1 }].add(Pair { A: u, B: 1 }); return 1;", ""],
    ];

    [Theory]
    [MemberData(nameof(Controls))]
    public void ADeclaredOrWrittenReceiver_IsATarget(string body, string parameters)
    {
        var source = "module Probe\n" + Header + $"private pure F(u: UserId, o: OrderId{parameters}): Integer\n{{ {body} }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }
}
