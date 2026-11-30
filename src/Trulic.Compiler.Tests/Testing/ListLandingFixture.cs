using System;

namespace Trulic.Testing;

internal static class ListLandingFixture
{
    internal static readonly string[] Routes = ["explicit", "context", "qualified", "named", "inferred", "holder", "let"];
    internal static readonly string[] Forms = ["literal", "add", "repeat", "chain", "branch-receiver", "mixed-receiver", "branch", "stored", "parameter-add"];
    internal static readonly string[] Checks = ["outer", "element", "both"];

    internal static string Expression(string form) => form switch
    {
        "literal" => "[b, c]",
        "add" => "[b].add(c)",
        "repeat" => "List.Repeat(b, 2)",
        "chain" => "[b].add(c).add(b)",
        "branch-receiver" => "(if (flag) { [b] } else { [c] }).add(b)",
        "mixed-receiver" => "(if (flag) { [b] } else { xs }).add(c)",
        "branch" => "if (flag) { [b, c] } else { [c, b] }",
        "stored" => "xs",
        "parameter-add" => "xs.add(c)",
        _ => throw new ArgumentOutOfRangeException(nameof(form)),
    };

    internal static int Parts(string form) => form switch
    {
        "literal" or "add" or "mixed-receiver" => 2,
        "repeat" => 1,
        "chain" or "branch-receiver" => 3,
        "branch" => 4,
        "stored" or "parameter-add" => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(form)),
    };

    internal static string Values(string form, bool flag) => form switch
    {
        "repeat" => "[3, 3]",
        "chain" => "[3, 7, 3]",
        "branch-receiver" => flag ? "[3, 3]" : "[7, 3]",
        "branch" => flag ? "[3, 7]" : "[7, 3]",
        "mixed-receiver" => flag ? "[3, 7]" : "[3, 7, 7]",
        "parameter-add" => "[3, 7, 7]",
        _ => "[3, 7]",
    };

    internal static string Source(string route, string form, string checks, string state = "open")
    {
        var outer = checks is "outer" or "both";
        var element = checks is "element" or "both";
        var expression = Expression(form);
        var body = route switch
        {
            "explicit" => $"let h = Box<Prices>.Full({expression}); return match h {{ Box.Full(v) => v.map(x => x.N) }};",
            "context" => $"let h: Box<Prices> = Box.Full({expression}); return match h {{ Box.Full(v) => v.map(x => x.N) }};",
            "qualified" => $"let h: Box<Prices> = Test.ListLanding.Box.Full({expression}); return match h {{ Box.Full(v) => v.map(x => x.N) }};",
            "named" => $"let h: Box<Prices> = Box.Full {{ V: {expression} }}; return match h {{ Box.Full(v) => v.map(x => x.N) }};",
            "inferred" => $"let h = Later.Full {{ Seed: p, V: {expression} }}; return match h {{ Later.Full {{ Seed: _, V: v }} => v.map(x => x.N) }};",
            "let" => $"let values: Prices = {expression}; return values.map(x => x.N);",
            "holder" => $"let h = Holder<Prices> {{ V: {expression} }}; return h.V.map(x => x.N);",
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        string Inputs(int n, bool flag = true) => (route == "inferred" ? "[B { N: 3 }, B { N: 7 }], " : "")
            + $"B {{ N: {n} }}, B {{ N: 7 }}, [B {{ N: {n} }}, B {{ N: 7 }}], {(flag ? "true" : "false")}";
        var rejectionRows = state == "carried"
            ? (outer ? $"verify \"outer failure\" {{ ({Inputs(0)}) rejects E.Bad }}" : "")
                + (element ? $"\nverify \"element failure\" {{ ({Inputs(-1)}) rejects E.Element }}" : "")
            : "";
        return $$"""
            module Test.ListLanding
            error E { Bad, Element }
            shape B { N: Integer }
            type BA: B
              {{(element ? "check value.N >= 0 rejects E.Element\n  verify \"element failure\" { (B { N: -1 }) rejects E.Element }" : "")}}
            type Prices: List<BA>
              {{(outer ? "check value.Length > 1 && value[0].N > 0 rejects E.Bad\n  verify \"outer failure\" { ([BA(B { N: 0 }), BA(B { N: 7 })]) rejects E.Bad }\n  verify \"outer short\" { ([BA(B { N: 3 })]) rejects E.Bad }" : "")}}
            union Box<T> { Full(V: T) }
            union Later<T> { Full(Seed: T, V: T) }
            shape Holder<T> { V: T }
            pure F({{(route == "inferred" ? "p: Prices, " : "")}}b: B, c: B, xs: List<B>, flag: Boolean): List<Integer>
              {{(state is "carried" or "missing" ? checks == "outer" ? "rejects E.Bad" : checks == "element" ? "rejects E.Element" : "rejects E" : "")}}
              verify "first result" { ({{Inputs(3)}}) == {{Values(form, true)}} }
              verify "second result" { ({{Inputs(3, false)}}) == {{Values(form, false)}} }
              {{rejectionRows}}
            { {{body}} }
            """;
    }
}
