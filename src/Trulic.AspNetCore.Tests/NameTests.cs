using System.Text.Json;
using Microsoft.Extensions.Primitives;
using Shop.Orders;
using Trulic.Runtime;
using Xunit;

namespace Trulic.AspNetCore.Tests;

/// <summary>The names of a form give the raw input that JSON would give.</summary>
public sealed class NameTests
{
    [Theory]
    [InlineData("a=1&b.c=2", """{"a":["1"],"b":{"c":["2"]}}""")]
    [InlineData("a=1&a=2", """{"a":["1","2"]}""")]
    [InlineData("a=&b= &c.d=", """{"b":[" "]}""")]
    [InlineData("a=1&a=&a=2", """{"a":["1",null,"2"]}""")]
    [InlineData("a[1].b=2&a[0].b=1", """{"a":[{"b":["1"]},{"b":["2"]}]}""")]
    [InlineData("a[0].b=1&a[1].b=&a[2].b=3", """{"a":[{"b":["1"]},null,{"b":["3"]}]}""")]
    [InlineData("a[1]=1&a[2]=2", """{"a":{"1":["1"],"2":["2"]}}""")]
    [InlineData("""a["x.y"]=1&a["q\"]"]=2&a[z]=3""", """{"a":{"x.y":["1"],"q\u0022]":["2"],"z":["3"]}}""")]
    [InlineData("a=1&A=2", """{"a":["1","2"]}""")]
    [InlineData("a=&a.b=2", """{"a":{"b":["2"]}}""")]
    [InlineData("[0].a=1", """[{"a":["1"]}]""")]
    [InlineData("s.$type=Paid&s.reference=p", """{"s":{"$type":["Paid"],"reference":["p"]}}""")]
    // A name in another form is one name.
    [InlineData("a[=1&a[]=2&a..b=3&.c=4&d.=5&a[0]x=6&a[\"q=7&=8&a[\"r\"=9", """{"a[":["1"],"a[]":["2"],"a..b":["3"],".c":["4"],"d.":["5"],"a[0]x":["6"],"a[\u0022q":["7"],"":["8"],"a[\u0022r\u0022":["9"]}""")]
    public void AName_IsAPath(string form, string expected)
    {
        var values = form.Split('&').Select(pair => pair.Split('=')).GroupBy(pair => pair[0], pair => pair[1])
            .Select(group => KeyValuePair.Create(group.Key, new StringValues([.. group])));
        var raw = values.ToRawInput();
        // The serializer writes an object that is a list and a map as the map.
        Assert.Equal(expected, Text(raw));

        static string Text(object? value) => value switch
        {
            null => "null",
            string text => JsonSerializer.Serialize(text),
            IReadOnlyList<object?> list => $"[{string.Join(",", list.Select(Text))}]",
            IReadOnlyDictionary<string, object?> map => $"{{{string.Join(",", map.Select(each => $"{JsonSerializer.Serialize(each.Key)}:{Text(each.Value)}"))}}}",
            _ => throw new ArgumentException(value.GetType().Name),
        };
    }

    /// <summary>The numbers from 0 are places of a list, and keys of a map.</summary>
    [Fact]
    public void ANumber_IsAPlaceOrAKey()
    {
        var raw = new Dictionary<string, StringValues> { ["name"] = "Ada", ["phones[0]"] = "2" }.ToRawInput();
        Assert.Equal(TrulicMap.Empty<string, Quantity>().Set("0", Quantity.Parse(2).Value), Contact.Parse(raw).Value.Phones);
    }

    [Fact]
    public void ADeepName_IsOneName() =>
        Assert.Equal(["a" + string.Concat(Enumerable.Repeat(".a", 64))], new Dictionary<string, StringValues> { ["a" + string.Concat(Enumerable.Repeat(".a", 64))] = "1" }.ToRawInput().Keys);
}
