namespace Trulic.Testing;

public static class PreconditionRefusalCases
{
    private const string Code = """
        type Code: Integer
          check value > 0 rejects Low("too low")
          check value < 100 rejects High("too high")
          verify "code" { (1) == 1
            (0) rejects Low
            (100) rejects High }

        """;

    public static IEnumerable<object[]> Cases()
    {
        yield return [Integer("""
            type Code: Integer check value > 0 rejects Worse("declared here")
              verify "code" { (1) == 1
                (0) rejects Worse }
            """, "Code.Worse", """let w = Code.Worse("x"); if (n == 7) { reject w; }"""),
            """
            TRULIC3003 5:1 Rejection 'Code.Worse' is declared in `rejects Code.Worse` but never used in function 'F'
            TRULIC2157 8:9 the type of `Code.Worse("x")` cannot be inferred here
            """, "", ""];
        yield return [String("""let t = s + ""; if (t == "x") { reject t.Trim(); }"""),
            UnusedBad(3) + "\nTRULIC2175 6:42 `Trim` is a value, not a call: write `.Trim` without parentheses. `trulic compile fix` drops them.", "Trim()", "Trim"];
        yield return [Integer("error E { A, B }", "E", "if (n == 2) { reject es.first(); }",
            ", es: List<E>", ", [E.A]"), """
            TRULIC2002 6:22 Member call 'first' is not a Trulic intrinsic or a known function
            TRULIC3003 3:1 Rejection variant 'A' is declared in 'E' but never used in function 'F'
            TRULIC3003 3:1 Rejection variant 'B' is declared in 'E' but never used in function 'F'
            """, "", ""];
        yield return [Integer("error E { Bad }\nerror Other { X }", "E",
            "let e = Other.X; if (n != 1) { reject e; }"),
            "TRULIC3004 7:39 Rejection value of 'Other' is not carried by 'rejects E' in function 'F'\n" + UnusedBad(4), "", ""];
        yield return [Integer("error E { A, B, C }", "E.A | E.B",
            "let e = E.C; if (n != 1) { reject e; }"),
            """
            TRULIC3004 6:35 Rejection value of 'E' is not carried by 'rejects E.A | E.B' in function 'F'
            TRULIC3002 3:1 Rejection 'E.A' is used in function 'F' but has no verification
            TRULIC3002 3:1 Rejection 'E.B' is used in function 'F' but has no verification
            """, "", ""];
        yield return [Integer("error E { Bad }", "E",
            """let fault = ExternFault.Unexpected { Extern: "f", ExceptionType: "first", Detail: "x" }; if (n != 1) { reject fault; }"""),
            "TRULIC3004 6:111 Rejection value of 'ExternFault' is not carried by 'rejects E' in function 'F'\n" + UnusedBad(3), "", ""];
        yield return [String("""if (s == "x") { reject if (s.Length() == 0) { true } else { false }; }"""),
            UnusedBad(3) + "\nTRULIC2175 6:30 `Length` is a value, not a call: write `.Length` without parentheses. `trulic compile fix` drops them.", "Length()", "Length"];
        yield return [Integer("error E { A, B, C }", "E.A | E.B",
            "if (n != 1) { reject if (n == 2) { E.A } else { C }; }"),
            """
            TRULIC3004 6:22 Rejection value of 'E' is not carried by 'rejects E.A | E.B' in function 'F'
            TRULIC3003 3:1 Rejection 'E.A' is declared in `rejects E.A | E.B` but never used in function 'F'
            TRULIC3003 3:1 Rejection 'E.B' is declared in `rejects E.A | E.B` but never used in function 'F'
            """, "", ""];
        yield return [Integer(Code, "Code.Low | Code.High",
            """if (n != 1) { reject if (n == 2) { Code.Low("x") } else { Code.High }; }"""),
            """
            TRULIC2172 12:36 'Code.Low' gets its message from the check that declares it. Write the member alone, without arguments.
            TRULIC3002 9:1 Rejection 'Code.Low' is used in function 'F' but has no verification
            TRULIC3002 9:1 Rejection 'Code.High' is used in function 'F' but has no verification
            """, "", ""];
    }

    private static string UnusedBad(int line) =>
        $"TRULIC3003 {line}:1 Rejection variant 'Bad' is declared in 'E' but never used in function 'F'";

    private static string Integer(string declarations, string channel, string guard, string parameters = "", string arguments = "") =>
        $"module P.Adv\n{declarations}\npure F(n: Integer{parameters}): Integer rejects {channel}\n"
        + $"verify \"f\" {{ (1{arguments}) == 1 }}\n{{\n{guard}\nreturn n;\n}}\n";

    private static string String(string guard) =>
        "module P.Adv\nerror E { Bad }\npure F(s: String): String rejects E\nverify \"f\" { (\"b\") == \"b\" }\n"
        + $"{{\n{guard}\nreturn s;\n}}\n";
}
