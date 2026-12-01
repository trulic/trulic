using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The body-ending grid for #1355: each way a function body can end, with and
/// without a closing <c>return</c>. A body whose end can be reached is
/// <c>TRULIC2185</c>, located at the function; every other cell analyses clean
/// and its emitted C# compiles. Before the fix, each refused cell reached the
/// host as CS0161, and <c>arm-if-else</c> did too though every path returns.
/// </summary>
public class BodyEndGridTests
{
    private const string Header = """
        module Test.Ends

        union U {
          A
          B
        }

        error E {
          Neg
        }

        pure F(n: Integer, u: U): Integer
          rejects E
          verify "v" {
            (1, U.A) == 1
            (-1, U.A) rejects E.Neg
          }
        {

        """;

    /// <summary>Each ending, its statements, and whether its end is reachable.
    /// The line named in a refusal is the statement the analysis stops at,
    /// counted from the body's first line.</summary>
    private static readonly (string Name, string Body, int? OpenLine)[] Endings =
    [
        ("return", "  return n;", null),
        ("if-else", "  if (n > 0) {\n    return 1;\n  } else {\n    return 0;\n  }", null),
        ("if-reject-else", "  if (n < 0) {\n    reject E.Neg;\n  } else {\n    return n;\n  }", null),
        ("if-no-else", "  if (n > 0) {\n    return 1;\n  }", 1),
        ("if-else-open", "  if (n > 0) {\n    return 1;\n  } else {\n    let k = n;\n  }", 4),
        ("nested-if", "  if (n > 0) {\n    return 1;\n  } else {\n    if (n < 0) {\n      return -1;\n    }\n  }", 4),
        ("match", "  match u {\n    A => {\n      return 1;\n    }\n    B => {\n      return 0;\n    }\n  };", null),
        ("match-arm-open", "  match u {\n    A => {\n      return 1;\n    }\n    B => {\n      let k = n;\n    }\n  };", 6),
        ("match-arm-empty", "  match u {\n    A => {\n      return 1;\n    }\n    B => {\n    }\n  };", 5),
        ("arm-if-else", "  match u {\n    A => {\n      if (n > 0) {\n        return 1;\n      } else {\n        return 0;\n      }\n    }\n    B => {\n      return 0;\n    }\n  };", null),
        ("match-mid", "  match u {\n    A => {\n      return 1;\n    }\n    B => {\n      return 0;\n    }\n  };\n  let k = n;", null),
        ("match-mid-open", "  match u {\n    A => {\n      return 1;\n    }\n    B => {\n      let j = n;\n    }\n  };\n  let k = n;", 9),
        ("match-nested", "  match u {\n    A => match n > 0 {\n      true => {\n        return 1;\n      }\n      false => {\n        return 2;\n      }\n    }\n    B => {\n      return 0;\n    }\n  };", null),
        ("match-nested-deep", "  match u {\n    A => match n > 0 {\n      true => match n > 5 {\n        true => {\n          return 1;\n        }\n        false => {\n          return 2;\n        }\n      }\n      false => {\n        return 3;\n      }\n    }\n    B => {\n      return 0;\n    }\n  };", null),
        ("match-nested-open", "  match u {\n    A => match n > 0 {\n      true => {\n        return 1;\n      }\n      false => {\n        let k = n;\n      }\n    }\n    B => {\n      return 0;\n    }\n  };", 7),
        ("match-dead-arm-open", "  match u {\n    A => {\n      return 1;\n    }\n    _ => {\n      return 0;\n    }\n    B => {\n      let k = n;\n    }\n  };", null),
        ("match-mid-all-nested", "  match u {\n    A => match n > 0 {\n      true => {\n        return 1;\n      }\n      false => {\n        return 2;\n      }\n    }\n    B => match n > 0 {\n      true => {\n        return 3;\n      }\n      false => {\n        return 4;\n      }\n    }\n  };\n  let k = n;", null),
        ("match-all-nested", "  match u {\n    A => match n > 0 {\n      true => {\n        return 1;\n      }\n      false => {\n        return 2;\n      }\n    }\n    B => match n > 0 {\n      true => {\n        return 3;\n      }\n      false => {\n        return 4;\n      }\n    }\n  };", null),
        ("let", "  let k = n;", 1),
        ("empty", "", 0),
    ];

    private static readonly string[] Closings = ["none", "return"];

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var ending in Endings)
        foreach (var closing in Closings)
            data.Add(ending.Name, closing);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_RefusesExactlyAReachableEnd(string ending, string closing)
    {
        var (_, body, openLine) = Endings.Single(e => e.Name == ending);
        var source = Source(body, closing);
        var outcome = InvariantClassifier.ClassifySources([("Ends.trulic", source)]);
        var refused = closing == "none" && openLine is not null;

        if (!refused)
        {
            Assert.True(outcome.Status == "clean",
                $"Cell '{ending}|{closing}' is {outcome.Render()}; every path returns.\n{outcome.Detail}");
            return;
        }

        Assert.True(outcome.Render() == $"rejected [{DiagnosticCodes.BodyEndsWithoutValue}]",
            $"Cell '{ending}|{closing}' is {outcome.Render()}.\n{outcome.Detail}");
        var module = TrulicParser.Parse(source);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var diagnostic = Assert.Single(
            Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.BodyEndsWithoutValue);
        Assert.Equal(function.Location, diagnostic.Location);
        var line = function.Body!.Location.Line + openLine!.Value;
        var path = ending switch
        {
            "empty" => "the body is empty",
            "match-arm-empty" => $"the block at line {line} is empty",
            "if-no-else" or "nested-if" => $"the `if` at line {line} has no `else`, so the body ends when its condition is false",
            _ => $"the body ends after the statement at line {line}",
        };
        Assert.Equal($"Function 'F' can end without a value: {path}.", diagnostic.Message);
    }

    /// <summary>
    /// The ending axis holds every statement kind the rule reads: each kind
    /// <c>Statements.cs</c> declares, found by reflection, occurs in some cell's
    /// body, so a new statement kind fails here until it has a cell.
    /// <c>emit</c> is the one kind a pure function cannot write.
    /// </summary>
    [Fact]
    public void EndingAxis_HoldsEveryStatementKind()
    {
        var declared = typeof(LetStatement).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(LetStatement).Namespace
                && t.IsSubclassOf(typeof(AstNode))
                && (t.Name.EndsWith("Statement", StringComparison.Ordinal) || t == typeof(Block)))
            .Select(t => t.Name)
            .Where(name => name != nameof(EmitStatement))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var declaredNames = declared.ToHashSet(StringComparer.Ordinal);

        var ended = Endings
            .Select(e => TrulicParser.Parse(Source(e.Body, "none")).Declarations.OfType<FunctionDecl>().Single().Body!)
            .SelectMany(body => Nodes(body))
            .Select(node => node.GetType().Name)
            .Where(declaredNames.Contains)
            .Distinct()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(declared, ended);
    }

    private static IEnumerable<AstNode> Nodes(AstNode node) =>
        Analysis.AstWalk.Children(node).SelectMany(Nodes).Prepend(node);

    private static string Source(string body, string closing)
    {
        var header = Header.ReplaceLineEndings("\n");
        if (!body.Contains("reject E.Neg;", StringComparison.Ordinal))
            header = header.Replace("  rejects E\n", "", StringComparison.Ordinal)
                .Replace("    (-1, U.A) rejects E.Neg\n", "", StringComparison.Ordinal);
        return header + body + (closing == "return" ? "\n  return 0;" : "") + "\n}\n";
    }
}
