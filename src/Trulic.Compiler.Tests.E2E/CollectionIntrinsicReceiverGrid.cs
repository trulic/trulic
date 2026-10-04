using System.Globalization;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Builds one module for each cell of the collection-intrinsic receiver grid
/// (#728). The axes are the two the issue measured — how the list value is
/// PRODUCED, and which §3.12 member is applied to it — plus the BINDING axis,
/// because the issue's table separates <c>xs.filter(…).length</c> from
/// <c>let ys = xs.filter(…); ys.length</c>.
/// </summary>
internal static class CollectionIntrinsicReceiverGrid
{
    /// <summary>How the <c>List&lt;Integer&gt;</c> receiver value is produced.
    /// The last four are the list-producing intrinsics, whose result type is
    /// what #728 is about.</summary>
    public static readonly string[] Source =
        ["param", "literal", "filter", "map", "sort", "chain", "flatten", "flatten-call"];

    /// <summary>Whether the receiver is used inline or bound to a local first.
    /// A discriminator the fix turns on: the emitted type of the intrinsic
    /// result reaches the member either directly or through a <c>var</c>
    /// binding, and only the second shape names the type.</summary>
    public static readonly string[] Binding = ["direct", "let"];

    /// <summary>The §3.12 member applied to the receiver. Every lowering form
    /// is represented: the static generic helper (<c>length</c>), the runtime
    /// instance methods (<c>add</c>/<c>contains</c>/<c>get</c>/<c>set</c>), the
    /// LINQ extensions (<c>any</c>/<c>fold</c>), the Option wrapper
    /// (<c>head</c>), and the three non-member positions the issue measured.
    /// </summary>
    public static readonly string[] Operation =
    [
        "length", "length-call", "text", "text-call", "contains", "any",
        "index", "return", "arg", "add", "get", "set", "fold", "head",
        "take", "drop", "reverse", "distinct", "last",
        // The first-class aggregates (#750): two scalar totals and the two
        // Option-returning extrema, each over a selector.
        "sum", "count", "min", "max",
        // The PARENLESS spelling of every zero-argument member. `length` and
        // `text` already carry both; the rest reached the emitter's verbatim
        // member-access fallthrough and emitted C# that does not exist (#729).
        "head-prop", "firstOrNone-prop", "last-prop", "reverse-prop",
    ];

    private static string SourceExpr(string source) => source switch
    {
        "param" => "xs",
        "literal" => "[1, 2, 3]",
        "filter" => "xs.filter(x => x > 0)",
        "map" => "xs.map(x => x + 1)",
        "sort" => "xs.sort(x => x)",
        "chain" => "xs.filter(x => x > 0).map(x => x + 1)",
        "flatten" => "[[1, 2, 3]].flatten",
        "flatten-call" => "[[1, 2, 3]].flatten()",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "unknown source axis value"),
    };

    /// <summary>The declared result type, the applied expression (with
    /// <c>{0}</c> for the receiver) and a well-typed verify-row value.</summary>
    private static (string Result, string Apply, string Expected) Op(string operation) => operation switch
    {
        "length" => ("Integer", "{0}.length", "3"),
        // The CALL spelling of the same member. Both are legal, and only the
        // reserved set decides whether the analyzer accepts this one (#728).
        "length-call" => ("Integer", "{0}.length()", "3"),
        // `.text` is the other built-in projection (#724). It takes ANY
        // receiver, so a list is one of them, and it carries the same two
        // spellings as `.length`.
        "text" => ("String", "{0}.text", "\"[1, 2, 3]\""),
        "text-call" => ("String", "{0}.text()", "\"[1, 2, 3]\""),
        "contains" => ("Boolean", "{0}.contains(1)", "true"),
        "any" => ("Boolean", "{0}.any(v => v > 0)", "true"),
        "index" => ("Integer", "{0}[0]", "1"),
        "return" => ("List<Integer>", "{0}", "[1, 2, 3]"),
        "arg" => ("Integer", "Count({0})", "3"),
        "add" => ("List<Integer>", "{0}.add(9)", "[1, 2, 3, 9]"),
        "get" => ("Option<Integer>", "{0}.get(0)", "Some(1)"),
        "set" => ("List<Integer>", "{0}.set(0, 9)", "[9, 2, 3]"),
        "fold" => ("Integer", "{0}.fold(0, acc => v => acc + v)", "6"),
        "head" => ("Option<Integer>", "{0}.head()", "Some(1)"),
        // The bounded-truncation members (#729). Total by construction: a count
        // past the length yields the whole list and a non-positive one the
        // empty list, so no cell of this grid can produce a defect.
        "take" => ("List<Integer>", "{0}.take(2)", "[1, 2]"),
        "drop" => ("List<Integer>", "{0}.drop(1)", "[2, 3]"),
        "reverse" => ("List<Integer>", "{0}.reverse()", "[3, 2, 1]"),
        "distinct" => ("List<Integer>", "{0}.distinct()", "[1, 2, 3]"),
        "last" => ("Option<Integer>", "{0}.last()", "Some(3)"),
        "sum" => ("Integer", "{0}.sum(v => v)", "6"),
        "count" => ("Integer", "{0}.count(v => v > 1)", "2"),
        "min" => ("Option<Integer>", "{0}.min(v => v)", "Some(1)"),
        "max" => ("Option<Integer>", "{0}.max(v => v)", "Some(3)"),
        "head-prop" => ("Option<Integer>", "{0}.head", "Some(1)"),
        "firstOrNone-prop" => ("Option<Integer>", "{0}.firstOrNone", "Some(1)"),
        "last-prop" => ("Option<Integer>", "{0}.last", "Some(3)"),
        "reverse-prop" => ("List<Integer>", "{0}.reverse", "[3, 2, 1]"),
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
              return zs.length;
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
