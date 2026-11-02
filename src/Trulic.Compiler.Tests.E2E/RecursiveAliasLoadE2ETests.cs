using System;
using System.Linq;
using System.Reflection;
using Xunit;
using static Trulic.Compiler.Tests.E2E.AliasLandingE2ETests;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An alias that names itself inside an <c>Option</c> or a <c>Result</c> that
/// a container holds (<c>type Pile: List&lt;Result&lt;Account, Pile&gt;&gt;</c>), or
/// through another alias over one, is a finite value: the list holds its
/// items behind a reference. Analysis passes it, and the host loads it (#751).
/// The alias's record struct held its base inline, and the CLR refuses a value
/// type whose field is a generic value type over an instantiation that holds
/// the type itself inline ("invalid self-referential generic field"), so the
/// emitted assembly could not load the alias. Such an alias now holds its
/// value behind a reference, so the alias stays a value with value equality
/// and <c>default</c> stays the one unchecked construction.
/// </summary>
public class RecursiveAliasLoadE2ETests
{
    private const string Header = """
        shape Account {
          Balance: Integer
        }

        """;

    /// <summary>Each alias that names itself through an inline generic value
    /// type; the module's <c>Pile</c> is the alias.</summary>
    public static TheoryData<string, string> Recursions => new()
    {
        { "ResultInList", "type Pile: List<Result<Account, Pile>>" },
        { "OptionInList", "type Pile: List<Option<Pile>>" },
        { "ResultInMap", "type Pile: Map<String, Result<Integer, Pile>>" },
        { "AliasLayer", "type Layer: Result<Account, Pile>\n\ntype Pile: List<Layer>" },
        { "CheckedLayer", "type Layer: Option<Pile>\n  check value != None rejects Empty\n\ntype Pile: List<Layer>" },
    };

    private static Assembly Load(string name, string declarations)
    {
        var empty = declarations.Contains("Pile: Map", StringComparison.Ordinal) ? "Map { }" : "[]";
        return CompileAndLoad($$"""
            module Rec.{{name}}

            {{Header}}
            {{declarations}}

            pure Size(p: Pile): Integer
              verify "rows" { ({{empty}}) == 0 }
            {
              return p.Length;
            }
            """);
    }

    private static Type PileIn(Assembly assembly) => assembly.GetTypes().Single(t => t.Name == "Pile");

    [Theory]
    [MemberData(nameof(Recursions))]
    public void TheAlias_Loads_AndHoldsItsValue(string name, string declarations)
    {
        var assembly = Load(name, declarations);
        var pile = PileIn(assembly);
        var valueType = pile.GetProperty("Value")!.PropertyType;

        // `default` is the one unchecked construction, and reads the base's
        // own default.
        var unset = Activator.CreateInstance(pile)!;
        Assert.Equal(Activator.CreateInstance(valueType), pile.GetProperty("Value")!.GetValue(unset));

        var built = Activator.CreateInstance(pile, Activator.CreateInstance(valueType))!;
        Assert.Equal(0L, CallIn(assembly, "Size", built));
        Assert.Equal(unset, built);
        Assert.Equal(unset.GetHashCode(), built.GetHashCode());
    }

    [Fact]
    public void ANestedValue_BuiltInTrulic_IsReadAndComparedByValue()
    {
        var assembly = CompileAndLoad($$"""
            module Rec.Nested

            type Pile: List<Option<Pile>>

            pure Nest(n: Integer): Pile
              verify "rows" { (0) == [Some([None]), None] }
            {
              return [Some([None]), None];
            }

            pure Depth(p: Pile): Integer
              verify "rows" { ([None]) == 1 }
            {
              return p.Length;
            }
            """);

        var nested = CallIn(assembly, "Nest", 0L)!;
        Assert.Equal(2L, CallIn(assembly, "Depth", nested));
        Assert.Equal(nested, CallIn(assembly, "Nest", 1L));
        Assert.Equal(nested.GetHashCode(), CallIn(assembly, "Nest", 1L)!.GetHashCode());
        Assert.Equal("[Some([None]), None]", nested.ToString());
    }
}
