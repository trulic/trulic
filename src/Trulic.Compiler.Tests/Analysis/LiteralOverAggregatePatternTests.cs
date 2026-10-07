using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// No literal spells a shape, an entity or a map's entry, so a literal arm
/// over one can never match, and the host refuses its case label (CS0029).
/// <c>TRULIC2101</c> refuses it on each route a pattern reaches such a value
/// (#1065): the subject of a match, a generic shape and an entity, a field of
/// a destructure, a <c>Some</c> payload, a table row and a callback. The
/// controls stay clean: a wildcard, a valid destructure and a literal over an
/// alias of a scalar.
/// </summary>
public sealed class LiteralOverAggregatePatternTests
{
    private const string Prelude = """
        module Probe.App

        shape Row {
          X: Integer
        }

        shape Box<T> {
          V: T
        }

        entity Acct {
          Id: Integer
        }

        shape Holder {
          R: Row
        }

        type Qty: Integer

        """;

    private static List<string> Errors(string function) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Prelude + function)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code + " " + d.Message)
            .ToList();

    [Theory]
    [MemberData(nameof(Cells))]
    public void ALiteralOverAnAggregate_IsRefusedWhole(string function, string? expected)
    {
        var errors = Errors(function);
        List<string> want = expected is null ? [] : [expected];
        Assert.True(errors.SequenceEqual(want), "gives\n<<" + string.Join(">>\n<<", errors) + ">>");
    }

    /// <summary>A function over the prelude, and the one error it gives, or
    /// null for a clean control.</summary>
    public static TheoryData<string, string?> Cells() => new()
    {
        // A shape subject.
        { "pure F(row: Row): Integer {\n  return match row {\n    1 => 1\n    _ => 0\n  };\n}",
            "TRULIC2101 Pattern '1' is an Integer literal, and the match subject 'row' has type 'Row', which no "
            + "literal spells, so the arm can never match. A pattern over a value of type 'Row' is only `_`; "
            + "compare with a value in an `if` instead." },
        // A generic shape subject.
        { "pure F(b: Box<Integer>): Integer {\n  return match b {\n    1 => 1\n    _ => 0\n  };\n}",
            "TRULIC2101 Pattern '1' is an Integer literal, and the match subject 'b' has type 'Box', which no "
            + "literal spells, so the arm can never match. A pattern over a value of type 'Box' is only `_`; "
            + "compare with a value in an `if` instead." },
        // An entity subject.
        { "pure F(a: Acct): Integer {\n  return match a {\n    \"a\" => 1\n    _ => 0\n  };\n}",
            "TRULIC2101 Pattern 'a' is a String literal, and the match subject 'a' has type 'Acct', which no "
            + "literal spells, so the arm can never match. A pattern over a value of type 'Acct' is only `_`; "
            + "compare with a value in an `if` instead." },
        // A field of a destructure.
        { "pure F(h: Holder): Integer {\n  return match h {\n    Holder { R: 1 } => 1\n    _ => 0\n  };\n}",
            "TRULIC2101 Pattern '1' is an Integer literal, and the pattern position 'Holder.R' has type 'Row', which "
            + "no literal spells, so the arm can never match. A pattern over a value of type 'Row' is a name "
            + "that binds it or `_`; compare with a value in an `if` instead." },
        // A `Some` payload.
        { "pure F(o: Option<Row>): Integer {\n  return match o {\n    Some(1) => 1\n    _ => 0\n  };\n}",
            "TRULIC2101 Pattern '1' is an Integer literal, and the pattern position 'Some(…)' has type 'Row', "
            + "which no literal spells, so the arm can never match. A pattern over a value of type 'Row' is a "
            + "name that binds it or `_`; compare with a value in an `if` instead." },
        // A table row.
        { "pure F(r: Row, n: Integer): Integer {\n  return table (r, n) {\n    (1, _) => 1\n    (_, _) => 0\n  };\n}",
            "TRULIC2101 Pattern '1' is an Integer literal, and the table input 'r' has type 'Row', which no "
            + "literal spells, so the row can never match. A pattern over a value of type 'Row' is only `_`; "
            + "compare with a value in an `if` instead." },
        // A callback parameter.
        { "pure F(xs: List<Row>): Integer {\n  return xs.count(r => match r {\n    1 => true\n    _ => false\n  });\n}",
            "TRULIC2101 Pattern '1' is an Integer literal, and the match subject 'r' has type 'Row', which no "
            + "literal spells, so the arm can never match. A pattern over a value of type 'Row' is only `_`; "
            + "compare with a value in an `if` instead." },
        // The controls.
        { "pure F(row: Row): Integer {\n  return match row {\n    _ => 0\n  };\n}", null },
        { "pure F(b: Box<Integer>): Integer {\n  return match b {\n    _ => 0\n  };\n}", null },
        { "pure F(h: Holder): Integer {\n  return match h {\n    Holder { R: Row { X: 1 } } => 1\n    _ => 0\n  };\n}", null },
        { "pure F(q: Qty): Integer {\n  return match q {\n    1 => 1\n    _ => 0\n  };\n}", null },
    };
}
