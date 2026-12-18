namespace Trulic.Testing;

/// <summary>Supplies hand-kept regression axes rather than a population derived from language declarations.</summary>
/// <remarks>An omitted axis member receives no coverage from consumers of these cases.</remarks>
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
        var function = "pure Take(a: @Secret Boolean, pin: @Secret Integer): Integer\n{\n return 1\n\n verify \"own\" { (a: false, pin: 1) == 1 }\n}";
        if (context == "rejection") function = "pure Take(pin: @Secret Integer): Integer\n{\n return 1\n\n verify \"own\" { (1) == 1 }\n}";
        var library = "module Probe.Library\ntag Secret propagates redacts\n" + function;
        var prelude = route == "local" ? function : route == "imported" ? "import Probe.Library { Take }" : "";
        var expression = payload switch { "literal" => "9137", "ordinary" => "Keep(9151)", _ => "(9151).Keep()" };
        var value = payload == "literal" ? "9137" : "1";
        var helper = "pure Keep(pin: " + (hidden ? "@Secret " : "") + "Integer): Integer\n{ return 1;\n verify \"keep\" { (1) == 1 }\n}";
        var subject = context switch
        {
            "transition" => "union Seat {\n Open\n Shut(N: Integer)\n transitions {\n init Open\n Take(n: Integer): Open => Shut(n)\n verify \"row\" { Take(Open, " + expression + ") == Shut(" + value + ") }\n }\n}",
            "rejection" => "error Fault { Take(N: Integer) }\npure Subject(x: Integer): Integer rejects Fault\n{ if (x > 0) { return 1; } reject Fault.Take(" + value + ");\n verify \"row\" { (0) rejects Take(" + expression + ")\n (1) == 1 }\n}",
            "value" => "pure Subject(x: Integer): Integer\n{ return x;\n verify \"row\" { (Take(false, " + expression + ")) == 1 }\n}",
            _ => throw new ArgumentOutOfRangeException(nameof(context)),
        };
        var source = "module Probe.Use\n" + (route == "imported" ? prelude + "\n" : "")
            + "tag Secret propagates redacts\n" + (route == "local" ? prelude + "\n" : "") + helper + "\n" + subject;
        return route == "imported" ? [library, source] : [source];
    }
    internal static string[] RejectionSources(string route, bool qualified, string form, bool distinctSlot = false, string payload = "direct", bool hidden = false)
    {
        var function = "pure Take(pin: String): Boolean {\n  return true\n\n  verify \"own\" { (\"x\") == true }\n}";
        var value = distinctSlot ? "[]" : "9137";
        var expression = payload == "direct" ? value : payload == "ordinary" ? "Keep(9151)" : "(9151).Keep()";
        var head = qualified ? "Fault.Take" : "Take";
        var expected = form == "member" ? head : form == "braced" ? head + " { N: " + expression + " }" : head + "(" + expression + ")";
        var source = "module Probe.Use\n" + (route == "imported" ? "import Probe.Library { Take }\n" : "")
            + (route == "local" ? function + "\n" : "")
            + "error Fault { Take(N: " + (distinctSlot ? "List<Integer>" : "Integer") + ") }\n"
            + "pure Subject(x: Integer): Integer rejects Fault\n"
            + "{ if (x > 0) { return 1; } reject Fault.Take(" + value + ");\n verify \"row\" { (0) rejects " + expected + "\n (1) == 1 }\n}";
        if (payload != "direct") source += "\npure Keep(pin: " + (hidden ? "@Secret " : "") + "Integer): "
            + (distinctSlot ? "List<Integer>" : "Integer") + " { return " + value + ";\n verify \"keep\" { (1) == " + value + " }\n}";
        if (hidden) source = source.Replace("pure Subject", "tag Secret propagates redacts\npure Subject", StringComparison.Ordinal);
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

    internal static IEnumerable<object[]> OwnerCases()
    {
        foreach (var host in new[] { "function", "union", "shape", "entity" })
        foreach (var route in new[] { "absent", "local", "imported" })
        foreach (var qualified in new[] { false, true })
        foreach (var discriminator in new[] { "result", "slot", "arity" })
        foreach (var form in new[] { "positional", "braced", "member" })
        foreach (var payload in new[] { "literal", "ordinary", "receiver" })
        foreach (var hidden in new[] { false, true })
        {
            if (form == "member" && (payload != "literal" || hidden)) continue;
            if (payload == "literal" && hidden) continue;
            yield return [host, route, qualified, discriminator, form, payload, hidden];
        }
    }

    internal static string[] OwnerSources(string host, string route, bool qualified, string discriminator,
        string form = "positional", string payload = "literal", bool hidden = false)
    {
        var parameters = discriminator == "slot" ? "pin: String" : discriminator == "arity" ? "pin: Integer, other: Integer" : "pin: Integer";
        var inputs = discriminator == "slot" ? "\"x\"" : discriminator == "arity" ? "pin: 0, other: 1" : "0";
        var competitor = "pure Bad(" + parameters + "): Boolean { return true;\n verify \"own\" { (" + inputs + ") == true }\n}";
        var expression = payload == "literal" ? "0" : payload == "ordinary" ? "Keep(9151)" : "(9151).Keep()";
        var head = qualified ? "Fault.Bad" : "Bad";
        var expected = form == "member" ? head : form == "braced" ? head + " { N: " + expression + " }" : head + "(" + expression + ")";
        var receiver = host == "union" ? "Door.Open" : "Seat { " + (host == "entity" ? "Id: 1, " : "") + "Status: Door.Open }";
        var rows = "verify \"rows\" { Close(" + receiver + ", 0) rejects " + expected + "\n Close(" + receiver + ", 1) "
            + (host == "union" ? "== Door.Shut" : "is { Status: Door.Shut }") + " }";
        var block = "transitions" + (host == "union" ? " { init Open\n" : " on Status {\n")
            + "Close(n: Integer): Open => Shut check n > 0 rejects Fault.Bad(0)\n" + rows + "\n}";
        var subject = host == "function" ? "pure Subject(x: Integer): Integer rejects Fault\n{ if (x > 0) { return 1; } reject Fault.Bad(0);\nverify \"rows\" { (0) rejects " + expected
            + "\n (1) == 1 }\n}"
            : host == "union" ? "union Door { Open\n Shut\n" + block + "\n}"
            : "union Door { Open\n Shut }\n" + host + " Seat {\n" + (host == "entity" ? "Id: Integer\n" : "") + "Status: Door\n" + block + "\n}";
        if (host == "fact") subject = "union Ev { Fired(N: Integer) }\nshape Seat { N: Integer\n transitions { init { N: 0 }\nEv { Fired evt: _ => with { N: evt.N } check evt.N > 0 rejects Fault.Bad(0) }\nverify \"rows\" { [Ev.Fired(0)] rejects " + expected + "\n [Ev.Fired(1)] is { N: 1 } }\n} }";
        var source = "module Probe.Use\n" + (route == "imported" ? "import Probe.Library { Bad }\n" : "")
            + "tag Secret propagates redacts\nerror Fault { Bad(N: Integer) }\n"
            + (route == "local" ? competitor + "\n" : "") + subject;
        if (payload != "literal") source += "\npure Keep(pin: " + (hidden ? "@Secret " : "") + "Integer): Integer { return 0;\n verify \"keep\" { (1) == 0 }\n}";
        return route == "imported" ? ["module Probe.Library\n" + competitor, source] : [source];
    }
}
