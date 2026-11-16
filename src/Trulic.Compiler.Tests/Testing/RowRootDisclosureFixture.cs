namespace Trulic.Testing;

internal static class RowRootDisclosureFixture
{
    internal static readonly string[] Contexts = ["transition", "rejection", "value"];
    internal static readonly string[] Routes = ["none", "local", "imported"];
    internal static readonly string[] Payloads = ["literal", "ordinary", "receiver"];

    internal static IEnumerable<object[]> Cases()
    {
        foreach (var context in Contexts)
        foreach (var route in Routes)
        foreach (var payload in Payloads)
        {
            if (context == "value" && route == "none") continue;
            yield return [context, route, payload, false];
            if (context != "value" && payload != "literal")
                yield return [context, route, payload, true];
        }
    }

    internal static string Payload(string kind, bool hidden) => kind switch
    {
        "literal" => "9137",
        "ordinary" => hidden ? "Keep([redacted])" : "Keep(9151)",
        "receiver" => hidden ? "[redacted].Keep()" : "9151.Keep()",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    internal static string[] Sources(string context, string route, string payload, bool hidden)
    {
        var function = "pure Take(a: @Secret Boolean, pin: @Secret Integer): Integer\n verify \"own\" { (a: false, pin: 1) == 1 }\n{ return 1; }";
        if (context == "rejection") function = "pure Take(pin: @Secret Integer): Integer\n verify \"own\" { (1) == 1 }\n{ return 1; }";
        var library = "module Probe.Library\ntag Secret propagates blocks [Logging]\n" + function;
        var prelude = route == "local" ? function : route == "imported" ? "import Probe.Library { Take }" : "";
        var expression = payload switch { "literal" => "9137", "ordinary" => "Keep(9151)", _ => "(9151).Keep()" };
        var value = payload == "literal" ? "9137" : "1";
        var helper = "pure Keep(pin: " + (hidden ? "@Secret " : "") + "Integer): Integer\n verify \"keep\" { (1) == 1 }\n{ return 1; }";
        var subject = context switch
        {
            "transition" => "union Seat {\n Open\n Shut(N: Integer)\n transitions {\n init Open\n Take(n: Integer): Open => Shut(n)\n verify \"row\" { Take(Open, " + expression + ") == Shut(" + value + ") }\n }\n}",
            "rejection" => "error Fault { Take(N: Integer) }\npure Subject(x: Integer): Integer rejects Fault\n verify \"row\" { (0) rejects Take(" + expression + ")\n (1) == 1 }\n{ if (x > 0) { return 1; } reject Fault.Take(" + value + "); }",
            "value" => "pure Subject(x: Integer): Integer\n verify \"row\" { (Take(false, " + expression + ")) == 1 }\n{ return x; }",
            _ => throw new ArgumentOutOfRangeException(nameof(context)),
        };
        var source = "module Probe.Use\n" + (route == "imported" ? prelude + "\n" : "")
            + "tag Secret propagates blocks [Logging]\n" + (route == "local" ? prelude + "\n" : "") + helper + "\n" + subject;
        return route == "imported" ? [library, source] : [source];
    }
    internal static string[] RejectionSources(string route, bool qualified, string form, bool distinctSlot = false, string payload = "direct", bool hidden = false)
    {
        var function = "pure Take(pin: String): Boolean verify \"own\" { (\"x\") == true } { return true; }";
        var value = distinctSlot ? "[]" : "9137";
        var expression = payload == "direct" ? value : payload == "ordinary" ? "Keep(9151)" : "(9151).Keep()";
        var head = qualified ? "Fault.Take" : "Take";
        var expected = form == "member" ? head : form == "braced" ? head + " { N: " + expression + " }" : head + "(" + expression + ")";
        var source = "module Probe.Use\n" + (route == "imported" ? "import Probe.Library { Take }\n" : "")
            + (route == "local" ? function + "\n" : "")
            + "error Fault { Take(N: " + (distinctSlot ? "List<Integer>" : "Integer") + ") }\n"
            + "pure Subject(x: Integer): Integer rejects Fault\n verify \"row\" { (0) rejects " + expected + "\n (1) == 1 }\n"
            + "{ if (x > 0) { return 1; } reject Fault.Take(" + value + "); }";
        if (payload != "direct") source += "\npure Keep(pin: " + (hidden ? "@Secret " : "") + "Integer): "
            + (distinctSlot ? "List<Integer>" : "Integer") + " verify \"keep\" { (1) == " + value + " } { return " + value + "; }";
        if (hidden) source = source.Replace("pure Subject", "tag Secret propagates blocks [Logging]\npure Subject", StringComparison.Ordinal);
        return route == "imported" ? ["module Probe.Library\n" + function, source] : [source];
    }

    internal static IEnumerable<object[]> RejectionCases()
    {
        foreach (var route in new[] { "absent", "local", "imported" })
        foreach (var qualified in new[] { false, true })
        foreach (var form in new[] { "positional", "braced", "member" })
        foreach (var distinctSlot in new[] { false, true })
        foreach (var payload in new[] { "direct", "ordinary", "receiver" })
        foreach (var hidden in new[] { false, true })
        {
            // A member-only expectation writes no payload or payload parameter tags.
            if (form == "member" && (payload != "direct" || hidden)) continue;
            if (payload == "direct" && hidden) continue;
            yield return [route, qualified, form, distinctSlot, payload, hidden];
        }
    }

}
