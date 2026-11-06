using System.Globalization;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Builds one module for each cell of the collection-intrinsic receiver grid
/// (#728). The axes are the two the issue measured — how the list value is
/// PRODUCED, and which §3.12 member is applied to it — plus the BINDING axis,
/// because the issue's table separates <c>xs.filter(…).Length</c> from
/// <c>let ys = xs.filter(…); ys.Length</c>.
/// </summary>
internal static class CollectionIntrinsicReceiverGrid
{
    /// <summary>How the <c>List&lt;Integer&gt;</c> receiver value is produced.
    /// The last four are the list-producing intrinsics, whose result type is
    /// what #728 is about.</summary>
    public static readonly string[] Source =
        ["param", "literal", "filter", "map", "sort", "chain", "Flatten"];

    /// <summary>Whether the receiver is used inline or bound to a local first.
    /// A discriminator the fix turns on: the emitted type of the intrinsic
    /// result reaches the member either directly or through a <c>var</c>
    /// binding, and only the second shape names the type.</summary>
    public static readonly string[] Binding = ["direct", "let"];

    /// <summary>The §3.12 member applied to the receiver. Every lowering form
    /// is represented: the static generic helper (<c>Length</c>), the runtime
    /// instance methods (<c>add</c>/<c>contains</c>/<c>get</c>/<c>set</c>), the
    /// LINQ extensions (<c>any</c>/<c>fold</c>), the Option wrapper
    /// (<c>Head</c>), and the three non-member positions the issue measured.
    /// A member that takes no argument is a value with one spelling (#1249);
    /// before it, its parenless spelling reached the emitter's verbatim
    /// member-access fallthrough and emitted C# that does not exist (#729).
    /// </summary>
    public static readonly string[] Operation =
    [
        "Length", "Text", "contains", "any",
        "index", "return", "arg", "add", "get", "set", "fold", "Head", "FirstOrNone",
        "take", "drop", "Reverse", "Distinct", "Last", "join",
        // The first-class aggregates (#750): two scalar totals and the two
        // Option-returning extrema, each over a selector.
        "sum", "count", "min", "max",
    ];

    private static string SourceExpr(string source) => source switch
    {
        "param" => "xs",
        "literal" => "[1, 2, 3]",
        "filter" => "xs.filter(x => x > 0)",
        "map" => "xs.map(x => x + 1)",
        "sort" => "xs.sort(x => x)",
        "chain" => "xs.filter(x => x > 0).map(x => x + 1)",
        "Flatten" => "[[1, 2, 3]].Flatten",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "unknown source axis value"),
    };

    /// <summary>The declared result type, the applied expression (with
    /// <c>{0}</c> for the receiver) and a well-typed verify-row value.</summary>
    private static (string Result, string Apply, string Expected) Op(string operation) => operation switch
    {
        "Length" => ("Integer", "{0}.Length", "3"),
        // `.Text` is the other built-in projection (#724). It takes ANY
        // receiver, so a list is one of them.
        "Text" => ("String", "{0}.Text", "\"[1, 2, 3]\""),
        "contains" => ("Boolean", "{0}.contains(1)", "true"),
        "any" => ("Boolean", "{0}.any(v => v > 0)", "true"),
        "index" => ("Integer", "{0}[0]", "1"),
        "return" => ("List<Integer>", "{0}", "[1, 2, 3]"),
        "arg" => ("Integer", "Count({0})", "3"),
        "add" => ("List<Integer>", "{0}.add(9)", "[1, 2, 3, 9]"),
        "get" => ("Option<Integer>", "{0}.get(0)", "Some(1)"),
        "set" => ("List<Integer>", "{0}.set(0, 9)", "[9, 2, 3]"),
        "fold" => ("Integer", "{0}.fold(0, acc => v => acc + v)", "6"),
        "Head" => ("Option<Integer>", "{0}.Head", "Some(1)"),
        "FirstOrNone" => ("Option<Integer>", "{0}.FirstOrNone", "Some(1)"),
        // The bounded-truncation members (#729). Total by construction: a count
        // past the length yields the whole list and a non-positive one the
        // empty list, so no cell of this grid can produce a defect.
        "take" => ("List<Integer>", "{0}.take(2)", "[1, 2]"),
        "drop" => ("List<Integer>", "{0}.drop(1)", "[2, 3]"),
        "Reverse" => ("List<Integer>", "{0}.Reverse", "[3, 2, 1]"),
        "Distinct" => ("List<Integer>", "{0}.Distinct", "[1, 2, 3]"),
        "Last" => ("Option<Integer>", "{0}.Last", "Some(3)"),
        // `join` takes a `List<String>`, so the receiver is rendered first.
        "join" => ("String", "{0}.map(v => v.Text).join(\",\")", "\"1,2,3\""),
        "sum" => ("Integer", "{0}.sum(v => v)", "6"),
        "count" => ("Integer", "{0}.count(v => v > 1)", "2"),
        "min" => ("Option<Integer>", "{0}.min(v => v)", "Some(1)"),
        "max" => ("Option<Integer>", "{0}.max(v => v)", "Some(3)"),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "unknown operation axis value"),
    };

    public static IReadOnlyList<(string Name, string Source)> Build(
        string source, string binding, string operation)
    {
        var receiver = SourceExpr(source);
        var (result, apply, expected) = Op(operation);

        var body = binding == "let"
            ? $"  let ys = {receiver};\n  return {Fill(apply, "ys")};"
            : $"  return {Fill(apply, receiver)};";

        var module = $$"""
            module Probe

            pure Count(zs: List<Integer>): Integer
              verify "counts" { ([1, 2, 3]) == 3 }
            {
              return zs.Length;
            }

            pure F(xs: List<Integer>): {{result}}
              verify "applies" { ([1, 2, 3]) == {{expected}} }
            {
            {{body}}
            }
            """;

        return [("Probe.trulic", module)];
    }

    private static string Fill(string template, string receiver) =>
        string.Format(CultureInfo.InvariantCulture, template, receiver);
}
