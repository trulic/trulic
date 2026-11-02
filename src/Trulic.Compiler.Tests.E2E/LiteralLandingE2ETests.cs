using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Runtime;
using Xunit;
using static Trulic.Compiler.Tests.E2E.AliasLandingE2ETests;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A literal the slot types as an alias lands like any other value (#751):
/// <c>[]</c>, a list literal and <c>Some(…)</c> at an alias over a container
/// run the alias's checks, and under a clause that carries the failed check's
/// rejection the function returns it instead of throwing. Each form is
/// crossed with the positions a value lands at (a <c>let</c>, a
/// <c>return</c>, an argument and a record field), with and without the
/// clause, and so is the same value stored first at the alias's base type
/// and landed from there. Input 0 lands a valid value and input 1 one that
/// fails.
/// <para>
/// Each check here is one the build's constant judge cannot decide on the
/// literal (<c>count</c>, <c>contains</c> of an unknown item, a <c>Some</c>
/// of an unknown payload, a call), so the run, not the build, answers it.
/// A <c>None</c> at an alias runs the checks too: <c>default</c> stays the
/// host's one unchecked construction, never a landing's.
/// </para>
/// </summary>
public class LiteralLandingE2ETests
{
    /// <summary>A form: the alias, its rejection, the literal that fails at
    /// input 1, and a value of the alias for a row's expectation.</summary>
    private sealed record Form(string Name, string Alias, string Rejection, string Literal, string Valid, string Base);

    private static readonly Form[] Forms =
    [
        // `[]` lands only at input 1; input 0 lands `[1]`.
        new("Empty", "Busy", "Idle", "[]", "[1]", "List<Integer>"),
        new("Listed", "Tagged", "Untagged", "[n]", "[0]", "List<Integer>"),
        new("Some", "NotZero", "Zeroed", "Some(n - 1)", "Some(-1)", "Option<Integer>"),
        // `None` lands only at input 1, as `[]` does; input 0 lands `Some(1)`.
        new("None", "Seeded", "Unseeded", "None", "Some(1)", "Option<Integer>"),
    ];

    private static readonly string[] Positions = ["Let", "Return", "Argument", "Field", "Stored"];

    private static readonly Lazy<System.Reflection.Assembly> Loaded = new(() => CompileAndLoad(Source()));

    private static string Source()
    {
        var source = new StringBuilder("""
            module Ll.Literals

            type Busy: List<Integer>
              check value.count(x => x > 0) > 0 rejects Idle("a busy list holds a positive item")

            type Tagged: List<Integer>
              check value.contains(0) rejects Untagged("a tagged list holds a zero")

            type NotZero: Option<Integer>
              check value != Some(0) rejects Zeroed("not a zero")

            pure Seed(): Option<Integer>
              verify "rows" { () == Some(1) }
            {
              return Some(1);
            }

            type Seeded: Option<Integer>
              check value == Seed() rejects Unseeded("seeded with the seed")

            """);
        foreach (var form in Forms)
        {
            source.Append($$"""

                shape {{form.Alias}}Box {
                  V: {{form.Alias}}
                }

                pure Take{{form.Alias}}(v: {{form.Alias}}): Integer
                  verify "rows" { ({{form.Valid}}) == 1 }
                {
                  return 1;
                }

                """);
            foreach (var position in Positions)
                foreach (var carried in new[] { true, false })
                    source.Append(Function(form, position, carried));
        }
        return source.ToString();
    }

    /// <summary>One cell: at input 1 the literal lands at the position and
    /// fails; at input 0 it lands a valid value, or, for <c>[]</c>, which is
    /// the same at every input, the code takes a path where it does not
    /// land.</summary>
    private static string Function(Form form, string position, bool carried)
    {
        var name = $"{position}{form.Name}{(carried ? "Carried" : "Thrown")}";
        var returnType = position == "Return" ? form.Alias : "Integer";
        var ok = position == "Return" ? form.Valid : "1";
        var clause = carried ? $"\n  rejects {form.Alias}.{form.Rejection}" : "";
        var rejectRow = carried ? $"\n    (1) rejects {form.Alias}.{form.Rejection}" : "";
        var body = position switch
        {
            "Let" => $"let v: {form.Alias} = {form.Literal};\n    return 1;",
            "Return" => $"return {form.Literal};",
            "Argument" => $"return Take{form.Alias}({form.Literal});",
            "Stored" => $"let stored: {form.Base} = {form.Literal};\n    let v: {form.Alias} = stored;\n    return 1;",
            _ => $"let b = {form.Alias}Box {{ V: {form.Literal} }};\n    return 1;",
        };
        // `[]` is the same at every input, so input 0 takes a path where it
        // does not land.
        var guarded = form.Name is "Empty" or "None"
            ? $"if (n > 0) {{\n    {body}\n  }}\n  {(position == "Return" ? $"return {form.Valid};" : "return 1;")}"
            : body;
        return $$"""

            pure {{name}}(n: Integer): {{returnType}}{{clause}}
              verify "rows" {
                (0) == {{ok}}{{rejectRow}}
              }
            {
              {{guarded}}
            }

            """;
    }

    public static TheoryData<string, string> Cells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var form in Forms)
            foreach (var position in Positions)
                cells.Add(position, form.Name);
        return cells;
    }

    private static Form FormNamed(string name) => Forms.Single(f => f.Name == name);

    [Theory]
    [MemberData(nameof(Cells))]
    public void ALiteral_UnderACarryingClause_ReturnsItsRejection(string position, string form)
    {
        var shape = FormNamed(form);
        Assert.True(Outcome(CallIn(Loaded.Value, $"{position}{form}Carried", 0L)).IsOk);

        var rejected = Outcome(CallIn(Loaded.Value, $"{position}{form}Carried", 1L));
        Assert.False(rejected.IsOk);
        Assert.Equal(shape.Rejection, rejected.Payload!.GetType().Name);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ALiteral_WithoutAClause_ThrowsItsRejection(string position, string form)
    {
        var shape = FormNamed(form);
        Assert.NotNull(CallIn(Loaded.Value, $"{position}{form}Thrown", 0L));

        var thrown = Assert.Throws<AliasValidationException>(() => CallIn(Loaded.Value, $"{position}{form}Thrown", 1L));
        Assert.Equal(shape.Rejection, thrown.Rejection!.GetType().Name);
    }
}
