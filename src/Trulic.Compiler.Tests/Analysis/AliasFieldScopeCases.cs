namespace Trulic.Compiler.Tests.Analysis;

public static class AliasFieldScopeCases
{
    public static IEnumerable<object[]> Rows()
    {
        foreach (var route in new[] { "owner", "owner-private", "private-callers", "public-private", "imported", "local", "sole-public" })
        foreach (var ownerReverse in route is "owner" or "owner-private" ? new[] { false, true } : new[] { false })
        foreach (var callerReverse in new[] { false, true })
        foreach (var rightBase in new[] { "Integer", "String" })
        foreach (var api in new[] { "base", "declared" })
            yield return [route, ownerReverse, callerReverse, rightBase, api];
    }

    public static string[] ContradictorySources(bool ownerReverse, bool privateCaller)
    {
        var sources = Sources(privateCaller ? "owner-private" : "owner", ownerReverse, false, "Integer");
        sources[0] += " check value >= 0 rejects TooLow(\"too low\")";
        sources[1] += " check value < 0 rejects TooHigh(\"too high\")";
        return sources;
    }

    public static string[] Sources(string route, bool ownerReverse, bool callerReverse, string rightBase)
    {
        var number = "module Audit.Number\ntype Item: Integer";
        var text = $"module Audit.Text\ntype Item: {rightBase}";
        var privateA = $"module Audit.PrivateA\nprivate type Item: {(route == "private-callers" && rightBase == "String" ? "Boolean" : route == "sole-public" ? rightBase : "Integer")}";
        var privateB = $"module Audit.PrivateB\nprivate type Item: {(route == "private-callers" ? rightBase : "String")}";
        var ownerImports = ownerReverse ? "import Audit.Text\nimport Audit.Number" : "import Audit.Number\nimport Audit.Text";
        var owner = route switch {
            "owner" or "owner-private" => "module Audit.Owner\n" + ownerImports + "\nunion Envelope { Added(Value: Item) }",
            "private-callers" => "module Audit.Owner\nimport Audit.Number\nunion Envelope { Added(Value: Item) }",
            "local" => "module Audit.Owner",
            _ => "module Audit.Owner\ntype Item: Integer\nunion Envelope { Added(Value: Item) }",
        };
        var imports = route switch {
            "owner" => callerReverse ? "import Audit.Number\nimport Audit.Owner" : "import Audit.Owner\nimport Audit.Number",
            "owner-private" => callerReverse ? "import Audit.PrivateB\nimport Audit.Number\nimport Audit.Owner" : "import Audit.Owner\nimport Audit.Number\nimport Audit.PrivateB",
            "private-callers" => callerReverse ? "import Audit.Owner\nimport Audit.PrivateB\nimport Audit.PrivateA" : "import Audit.Owner\nimport Audit.PrivateA\nimport Audit.PrivateB",
            "public-private" => callerReverse ? "import Audit.PrivateB\nimport Audit.Text\nimport Audit.Owner" : "import Audit.Owner\nimport Audit.Text\nimport Audit.PrivateB",
            "local" => callerReverse ? "import Audit.Text\nimport Audit.Number" : "import Audit.Number\nimport Audit.Text",
            "sole-public" => callerReverse ? "import Audit.PrivateA\nimport Audit.Owner" : "import Audit.Owner\nimport Audit.PrivateA",
            _ => callerReverse ? "import Audit.Text\nimport Audit.Owner" : "import Audit.Owner\nimport Audit.Text",
        };
        var use = "module Audit.Use\n" + imports
            + (route == "local" ? "\ntype Wrapper: Item\nunion Envelope { Added(Value: Item) }" : "");
        return [number, text, privateA, privateB, owner, use];
    }
}
