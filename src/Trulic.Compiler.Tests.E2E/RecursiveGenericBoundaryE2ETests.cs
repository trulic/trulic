using System.Reflection;
using System.Text.Json;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A recursive generic shape whose arguments stay finite crosses the
/// boundary at every depth (#1576): the parser reads a nested value, checks
/// each level, and the writer writes it back in the form the parser reads.
/// A recursion that grows its argument is TRULIC2193 instead.
/// </summary>
public class RecursiveGenericBoundaryE2ETests
{
    private const string Module = """
        module Test.Trees

        error E { Invalid }

        shape Node<T> {
          Count: Integer
          Value: T
          Left: Option<Node<T>>
          Fixed: Option<Node<String>>

          check Count >= 0 rejects E.Invalid
        }

        shape Page<T> {
          Items: List<T>
          Size: Integer
        }

        shape Root {
          Tree: Node<Integer>
          Page: Page<String>
        }
        """;

    private const string Nested =
        """{"Tree":{"Count":1,"Value":7,"Left":{"Count":2,"Value":8,"Left":null,"Fixed":null},"Fixed":{"Count":3,"Value":"s","Left":{"Count":4,"Value":"t","Left":null,"Fixed":null},"Fixed":null}},"Page":{"Items":["a","b"],"Size":2}}""";

    [Fact]
    public void ANestedValue_RoundTripsThroughTheBoundaryParserAndWriter()
    {
        var root = MapFieldJsonE2ETests.Compile(Module).GetType("Test.Trees.Root", throwOnError: true)!;

        var parsed = MapFieldJsonE2ETests.Parse(root, Nested);
        var written = JsonSerializer.Serialize(parsed, root);

        Assert.Equal(Nested, written);
        Assert.Equal(parsed, MapFieldJsonE2ETests.Parse(root, written));
        Assert.Equal(parsed, JsonSerializer.Deserialize(written, root));
    }

    [Fact]
    public void TheParser_ChecksEveryNestedLevel()
    {
        var root = MapFieldJsonE2ETests.Compile(Module).GetType("Test.Trees.Root", throwOnError: true)!;
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(
            Nested.Replace("\"Count\":2", "\"Count\":-2", StringComparison.Ordinal)
                .Replace("\"Count\":4", "\"Count\":-4", StringComparison.Ordinal))!;

        var result = root.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;

        Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
        Assert.Equal(
            ["OutOfRange at \"Tree.Left.Count\"", "OutOfRange at \"Tree.Fixed.Left.Count\""],
            ((System.Collections.IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!)
                .Cast<object>().Select(error => error.ToString()));
    }
}
