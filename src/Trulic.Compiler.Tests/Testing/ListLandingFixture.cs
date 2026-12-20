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
              {{(outer ? "check value.Length > 1 && (match value.FirstOrNone { Some(b) => b.N > 0, None => false }) rejects E.Bad\n  verify \"outer failure\" { ([BA(B { N: 0 }), BA(B { N: 7 })]) rejects E.Bad }\n  verify \"outer short\" { ([BA(B { N: 3 })]) rejects E.Bad }" : "")}}
            union Box<T> { Full(V: T) }
            union Later<T> { Full(Seed: T, V: T) }
            shape Holder<T> { V: T }
            pure F({{(route == "inferred" ? "p: Prices, " : "")}}b: B, c: B, xs: List<B>, flag: Boolean): List<Integer>
              {{(state is "carried" or "missing" ? checks == "outer" ? "rejects E.Bad" : checks == "element" ? "rejects E.Element" : "rejects E" : "")}}
            {
              {{body}}

              verify "first result" { ({{Inputs(3)}}) == {{Values(form, true)}} }
              verify "second result" { ({{Inputs(3, false)}}) == {{Values(form, false)}} }
              {{rejectionRows}}
            }
            """;
    }
}

internal static class TypedContainerFixture
{
    internal static string Source(string route, string form, string checks, string state = "open", string flow = "direct")
    {
        var source = ListLandingFixture.Source(route, "literal", checks, state);
        var expression = form switch
        {
            "map" => "Map<String, B> { \"a\": b, \"b\": c }",
            "empty-map" => "Map<String, B> { }",
            "empty-list" => "List<B> { }",
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        if (form != "empty-list")
        {
            source = source.Replace("type Prices: List<BA>", "type Prices: Map<String, BA>", StringComparison.Ordinal)
                .Replace("value[0].N", "value.Values[0].N", StringComparison.Ordinal)
                .Replace("[BA(B { N: 0 }), BA(B { N: 7 })]", "Map { \"a\": BA(B { N: 0 }), \"b\": BA(B { N: 7 }) }", StringComparison.Ordinal)
                .Replace("[BA(B { N: 3 })]", "Map { \"a\": BA(B { N: 3 }) }", StringComparison.Ordinal)
                .Replace("v.map(x => x.N)", "v.Values.map(x => x.N)", StringComparison.Ordinal)
                .Replace("h.V.map(x => x.N)", "h.V.Values.map(x => x.N)", StringComparison.Ordinal)
                .Replace("values.map(x => x.N)", "values.Values.map(x => x.N)", StringComparison.Ordinal);
        }
        if (flow == "branch")
        {
            var other = expression.Replace("\"a\": b, \"b\": c", "\"a\": c, \"b\": b", StringComparison.Ordinal);
            expression = $"if (flag) {{ {expression} }} else {{ {other} }}";
            source = source.Replace("false) == [3, 7]", "false) == [7, 3]", StringComparison.Ordinal);
        }
        if (flow == "nested")
        {
            expression = "[" + expression + "]";
            source = source.Replace("Box<Prices>", "Box<List<Prices>>", StringComparison.Ordinal)
                .Replace("Holder<Prices>", "Holder<List<Prices>>", StringComparison.Ordinal)
                .Replace("values: Prices", "values: List<Prices>", StringComparison.Ordinal)
                .Replace("v.Values", "v[0].Values", StringComparison.Ordinal)
                .Replace("h.V.Values", "h.V[0].Values", StringComparison.Ordinal)
                .Replace("values.Values", "values[0].Values", StringComparison.Ordinal);
        }
        return source.Replace("[b, c]", expression, StringComparison.Ordinal);
    }
}
internal static class MapReceiverFixture
{
    internal const string SiblingReceivers = """
        module Test.SiblingReceivers
        error E { Bad }
        type Other: Map<String, Integer>
        type Prices: Map<String, Integer> check value.Length > 1 rejects E.Bad
          verify "short" { (Map { "a": 1 }) rejects E.Bad }
        pure Direct(o: Other): Integer rejects E.Bad
        {
          let p: Prices = o.set("b", 2); return p.Length

          verify "directOk" { (Other(Map { "a": 1 })) == 2 }
          verify "directBad" { (Other(Map { "b": 1 })) rejects E.Bad }
        }
        pure Branch(o: Other, q: Other, flag: Boolean): Integer rejects E.Bad
        {
          let p: Prices = (flag ? o : q).set("b", 2); return p.Length

          verify "leftOk" { (Other(Map { "a": 1 }), Other(Map { "b": 1 }), true) == 2 }
          verify "rightBad" { (Other(Map { "a": 1 }), Other(Map { "b": 1 }), false) rejects E.Bad }
        }
        """;

    internal static readonly string[] Forms = ["direct", "if", "match", "table", "chain", "mixed"];
    internal static string Source(string route, string form, string checks, string state = "open")
    {
        const string one = "Map<String, B> { \"a\": b }";
        const string other = "Map<String, B> { \"a\": c }";
        var receiver = form switch
        {
            "if" => $"(if (flag) {{ {one} }} else {{ {other} }})",
            "match" => $"(match flag {{ true => {one}, false => {other} }})",
            "table" => $"(match (flag, flag) {{ (true, _) => {one}, (false, _) => {other} }})",
            "mixed" => $"(if (flag) {{ {one} }} else {{ Map {{ \"a\": c }} }})",
            _ => one,
        };
        var expression = receiver + ".set(\"b\", c)" + (form == "chain" ? ".set(\"c\", b)" : "");
        var source = TypedContainerFixture.Source(route, "map", checks, state)
            .Replace("Map<String, B> { \"a\": b, \"b\": c }", expression, StringComparison.Ordinal);
        if (form is "if" or "match" or "table" or "mixed")
            source = source.Replace("false) == [3, 7]", "false) == [7, 7]", StringComparison.Ordinal);
        if (form == "chain") source = source.Replace("== [3, 7]", "== [3, 7, 3]", StringComparison.Ordinal);
        return source;
    }
}

internal static class GenericOuterFixture
{
    internal static string Source(string kind, string form, bool carried)
    {
        var union = kind == "union";
        string Box(string n, bool wide) => union ? $"Box<{(wide ? "Decimal" : "Integer")}>.Full({n})" : $"Box<{(wide ? "Decimal" : "Integer")}> {{ V: {n} }}";
        string Wrap(string value) => form switch { "list" => $"[{value}]", "some" => $"Some({value})", "some-list" => $"Some([{value}])", _ => $"Some(Some({value}))" };
        var target = form switch { "list" => "List<Box<Decimal>>", "some" => "Option<Box<Decimal>>", "some-list" => "Option<List<Box<Decimal>>>", _ => "Option<Option<Box<Decimal>>>" };
        return $$"""
            module Test.GenericOuter
            error E { Bad }
            {{(union ? "union Box<T> { Full(V: T) }" : "shape Box<T> { V: T }")}}

            type Outer: {{target}} check value != {{Wrap(Box("0.0", true))}} rejects E.Bad
              verify "badAlias" { ({{Wrap(Box("0.0", true))}}) rejects E.Bad }
            pure F(n: Box<Integer>): {{(carried ? "Outer rejects E.Bad" : "Integer")}}
            {
              {{(carried ? $"return {Wrap("n")};" : $"let result: Outer = {Wrap("n")}; return 1;")}}

              verify "ok" { ({{Box("3", false)}}) == {{(carried ? Wrap(Box("3.0", true)) : "1")}} } {{(carried ? $"verify \"bad\" {{ ({Box("0", false)}) rejects E.Bad }}" : "")}}
            }
            """;
    }
}
