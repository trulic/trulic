using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Trulic.AspNetCore.Tests;

/// <summary>The same request gives the same answer from a Minimal API and from a controller (#352).</summary>
public sealed class RequestTests(ShopHost shop) : IClassFixture<ShopHost>
{
    private const string Json = "application/json", Form = "application/x-www-form-urlencoded";

    private const string Draft = """{"id":1,"channel":"Web","lines":[{"sku":"A","count":2}],"tags":["new"],"contact":null,"gift":false,"status":{"$type":"Draft"}}""";

    public static TheoryData<string, string, string?, string?, string> Requests => new()
    {
        { "POST", "/orders", Json, Draft, $"200 [{Draft}]" },
        // A repository can restore a paid order. A request cannot create one.
        { "POST", "/orders", Json, Draft.Replace("""{"$type":"Draft"}""", """{"$type":"Paid","reference":"p-1"}"""), """400 {"status":["InvalidInitialState"]}""" },
        {
            "POST", "/orders", Json, """{"id":0,"channel":"Fax","lines":[{"sku":"A","count":0},{}],"tags":[1],"contact":{"name":"Ada","phones":{"home":0}},"status":{"$type":"Lost"}}""",
            """400 {"channel":["UnknownEnumValue"],"contact.phones":["InvalidQuantity"],"gift":["MissingRequired"],"id":["InvalidOrderId"],"lines[0].count":["InvalidQuantity"],"lines[1].count":["MissingRequired"],"lines[1].sku":["MissingRequired"],"status":["UnknownUnionTag"],"tags[0]":["InvalidFormat"]}"""
        },
        { "POST", "/orders", Json, "", """400 {"channel":["MissingRequired"],"gift":["MissingRequired"],"id":["MissingRequired"],"lines":["MissingRequired"],"tags":["MissingRequired"]}""" },
        { "POST", "/orders", Json, "{", """400 {"":["InvalidFormat"]}""" },
        { "POST", "/orders", Json, "7", """400 {"":["InvalidFormat"]}""" },
        { "POST", "/orders", Json, """{"id":1,"channel":"\ud800","lines":[{"\ud800":"A","count":2}],"tags":["\ud800"],"gift":"\ud800","status":{"$type":"\ud800"}}""", """400 {"channel":["InvalidFormat"],"gift":["InvalidFormat"],"lines[0]":["InvalidFormat"],"status":["UnknownUnionTag"],"tags[0]":["InvalidFormat"]}""" },
        { "POST", "/orders", "text/plain", Draft, "415" },
        { "POST", "/orders", "application/json; charset=not-a-charset", Draft, "415" },
        { "POST", "/orders", "application/json; charset=\"UTF-8\"", Draft, $"200 [{Draft}]" },
        // The test sends UTF-8.
        { "POST", "/orders", "application/json; charset=utf-16", Draft, """400 {"":["InvalidFormat"]}""" },
        { "POST", "/orders", Json, new string(' ', 5000) + Draft, "413" },
        { "PUT", "/orders/7", Json, Draft, "200 [\"7 1\"]" },
        { "PUT", "/orders/x", "text/plain", Draft, "415" },
        { "PUT", "/orders/x", Json, """{"id":0}""", """400 {"channel":["MissingRequired"],"gift":["MissingRequired"],"id":["InvalidFormat","InvalidOrderId"],"lines":["MissingRequired"],"tags":["MissingRequired"]}""" },
        { "POST", "/orders/bulk", Json, """[{"sku":"A","count":2},{"sku":"B","count":0}]""", """400 {"[1].count":["InvalidQuantity"]}""" },
        { "POST", "/orders/bulk", Json, """[{"sku":"A","count":2}]""", "200 [1]" },
        { "POST", "/orders/note", Json, "", "200 [\"nobody\"]" },
        { "POST", "/orders/note", Json, """{"name":"Ada","phones":{"home":1}}""", "200 [\"Ada\"]" },
        { "GET", "/orders?channel=Phone&page=2", null, null, "200 [\"Some(Phone) 2\"]" },
        { "GET", "/orders?page=2", null, null, "200 [\"None 2\"]" },
        // A name in a query string or a form ignores case, as for the other types of ASP.NET Core.
        { "GET", "/orders?Page=2&CHANNEL=Phone", null, null, "200 [\"Some(Phone) 2\"]" },
        // A parameter can have the name of a field.
        { "GET", "/paged?page=2", null, null, "200 [2]" },
        // A request without a field of the filter has no filter. The shop and an unknown name are no fields.
        { "GET", "/shops/7/orders", null, null, "200 [\"7 all\"]" },
        { "GET", "/shops/7/orders?utm=1", null, null, "200 [\"7 all\"]" },
        { "GET", "/shops/7/orders?Page=2", null, null, "200 [\"7 2\"]" },
        { "GET", "/shops/7/orders?channel=Web", null, null, """400 {"page":["MissingRequired"]}""" },
        { "GET", "/orders?channel=Fax", null, null, """400 {"channel":["UnknownEnumValue"],"page":["MissingRequired"]}""" },
        // The name of the parameter can stand before the names of the fields.
        { "GET", "/shops/7/orders?query.page=2", null, null, "200 [\"7 2\"]" },
        { "GET", "/shops/7/orders?QUERY.PAGE=0", null, null, """400 {"query.page":["InvalidQuantity"]}""" },
        // Only a union has a case to name.
        { "GET", "/shops/7/orders?$type=Draft", null, null, "200 [\"7 all\"]" },
        { "GET", "/filter?utm=1", null, null, "200 [\"all\"]" },
        { "GET", "/filter?page=2", null, null, "200 [2]" },
        { "GET", "/filter?channel=Web", null, null, """400 {"page":["MissingRequired"]}""" },
        { "GET", "/batch?utm=1", null, null, "200 [\"none\"]" },
        { "GET", "/batch?[0].sku=A&[0].count=1", null, null, "200 [\"1\"]" },
        { "GET", "/batch?lines[0].sku=A&lines[0].count=0", null, null, """400 {"lines[0].count":["InvalidQuantity"]}""" },
        // In a map, the same text is a key like each other one.
        { "GET", "/tags?[$TYPE]=1&[size]=1&[size]=2", null, null, "200 [\"$TYPE=1 size=2\"]" },
        { "GET", "/parcels?value=3", null, null, "200 [3]" },
        { "GET", "/status?$type=Draft", null, null, "200 [\"Draft { }\"]" },
        { "GET", "/status?status.$Type=Draft", null, null, "200 [\"Draft { }\"]" },
        { "GET", "/status?$type=Paid", null, null, """400 {"Paid.reference":["MissingRequired"]}""" },
        { "GET", "/orders/7", null, null, "200 [\"7 any\"]" },
        { "GET", "/orders/7?channel=Web", null, null, "200 [\"7 Web\"]" },
        { "GET", "/orders/7?channel=", null, null, "200 [\"7 any\"]" },
        { "GET", "/orders/0?channel=Fax", null, null, """400 {"channel":["UnknownEnumValue"],"id":["InvalidOrderId"]}""" },
        { "GET", "/lines?counts=1&counts=2", null, null, "200 [\"1+2\"]" },
        { "GET", "/lines?counts=1", null, null, "200 [\"1\"]" },
        { "GET", "/lines?counts=1&counts=&counts=x", null, null, """400 {"counts[1]":["MissingRequired"],"counts[2]":["InvalidFormat"]}""" },
        { "GET", "/lines?counts[0]=1&counts[1]=2", null, null, "200 [\"1+2\"]" },
        { "GET", "/lines?counts[0]=0", null, null, """400 {"counts[0]":["InvalidQuantity"]}""" },
        { "GET", "/lines?counts=1&counts[0]=2", null, null, """400 {"counts":["InvalidFormat"]}""" },
        { "GET", "/lines", null, null, "200 [\"\"]" },
        // A form shows the errors of the fields that it has. The missing ones are not errors yet.
        { "POST", "/form", Form, "id=1&lines[0].sku=A&lines[0].count=0&tags=", """400 {"lines[0].count":["InvalidQuantity"]}""" },
        { "POST", "/form", Form, "id=1&tags=new", "200 [\"draft\"]" },
        { "POST", "/form", Form, "gift=true&gift=false&lines[0].sku=true&lines[0].sku=false", """400 {"lines[0].sku":["InvalidFormat"]}""" },
        // An error has the name that the type gives the field.
        { "POST", "/form", Form, "ID=0&LINES[0].COUNT=0&Status.$TYPE=Draft", """400 {"id":["InvalidOrderId"],"lines[0].count":["InvalidQuantity"]}""" },
        { "POST", "/form/lines", Form, "[0].count=0", """400 {"[0].count":["InvalidQuantity"]}""" },
        { "POST", "/form/lines", Form, "[0].count=3", "200 [\"draft\"]" },
        { "POST", "/form/lines", Form, "[0].count=3&[0].sku=A", "200 [1]" },
        {
            "POST", "/form", Form, "id=1&channel=Web&lines[0].sku=A&lines[0].count=2&tags=new&contact.name=Ada&contact.phones[home]=1&gift=true&gift=false&status.$type=Draft",
            "200 [" + Draft.Replace("\"contact\":null", "\"contact\":" + """{"name":"Ada","phones":{"home":1}}""").Replace("false", "true") + "]"
        },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task ARequest_HasOneAnswer(string method, string path, string? type, string? body, string expected)
    {
        Assert.Equal(expected, await AnswerAsync(method, "/minimal" + path, type, body));
        Assert.Equal(expected, await AnswerAsync(method, "/mvc" + path, type, body));
    }

    [Theory]
    [InlineData("/channels/Web?page=2", """200 ["Web 2"]""")]
    [InlineData("/channels/Web", """200 ["Web 1"]""")]
    [InlineData("/channels/Fax?page=0", """400 {"Channel":["UnknownEnumValue"],"Page":["InvalidQuantity"]}""")]
    public async Task ATypeWithAsParameters_HoldsParsedValues(string path, string expected) =>
        Assert.Equal(expected, await AnswerAsync("GET", "/minimal" + path));

    /// <summary>MVC keeps 200 errors by default. A request can have more.</summary>
    [Fact]
    public async Task EachError_IsInTheAnswer()
    {
        var errors = Enumerable.Range(0, 101).SelectMany(at => new[] { $"[{at}].count", $"[{at}].sku" }).Order(StringComparer.Ordinal).Select(path => $"\"{path}\":[\"MissingRequired\"]");
        await ARequest_HasOneAnswer("POST", "/orders/bulk", Json, $"[{string.Join(',', Enumerable.Repeat("{}", 101))}]", $"400 {{{string.Join(',', errors)}}}");
    }

    /// <summary>MVC refuses a name with more than 32 parts, and a JSON body with more than 32 levels.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(60)]
    [InlineData(80)]
    public async Task ADeepRequest_IsAnErrorOfTheClient(int depth)
    {
        var json = "{\"folders\":7}";
        for (var at = 1; at < depth; at++) json = "{\"name\":\"a\",\"folders\":[" + json + "]}";
        foreach (var host in new[] { "/minimal", "/mvc" })
            Assert.StartsWith("400 ", await AnswerAsync("POST", host + "/folders", Json, json));

        var form = string.Concat(Enumerable.Repeat("folders[0].", depth)) + "name=a";
        using var response = await shop.Client.PostAsync("/pages/folder", new StringContent(form, Encoding.UTF8, Form));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((bool)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["isValid"]!);
    }

    [Fact]
    public async Task AHeader_IsReadFromTheHeader()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/mvc/header?X-Order=8&X-Counts=9") { Headers = { { "X-Order", "7" }, { "X-Counts", "1, 2" } } };
        using var response = await shop.Client.SendAsync(request);
        Assert.Equal("[\"7 1+2\"]", await response.Content.ReadAsStringAsync());
        Assert.Equal("""400 {"X-Order":["MissingRequired"]}""", await AnswerAsync("GET", "/mvc/header?X-Order=8"));
    }

    [Theory]
    [InlineData("limited?channel=Web", "200 [\"Web\"]")]
    [InlineData("limited", """400 {"channel":["The channel field is required."]}""")]
    [InlineData("limited?channel=Phone", """400 {"channel":["The channel field does not equal any of the values specified in AllowedValuesAttribute."]}""")]
    [InlineData("limited?channel=Fax", """400 {"channel":["UnknownEnumValue"]}""")]
    [InlineData("restricted?restricted=Web", "200 [\"Web\"]")]
    [InlineData("restricted?restricted=Phone", """400 {"restricted":["The restricted field does not equal any of the values specified in AllowedValuesAttribute."]}""")]
    public async Task AValidationRule_OfTheHost_StillApplies(string path, string expected) =>
        Assert.Equal(expected, await AnswerAsync("GET", "/mvc/" + path));

    [Fact]
    public async Task ABinderOfTheHost_ReadsItsOwnValue() =>
        Assert.Equal("200 [9]", await AnswerAsync("GET", "/mvc/stored?page=2"));

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"contact":null}""")]
    public async Task ATypeOfTheHost_StillNeedsItsParts(string body) =>
        Assert.Equal("""400 {"Contact":["The Contact field is required."]}""", await AnswerAsync("POST", "/mvc/envelope", Json, body));

    [Theory]
    [InlineData("phones[home]=0", """{"name":["MissingRequired"],"phones[\u0022home\u0022]":["InvalidQuantity"]}""")]
    [InlineData("name=Ada&phones[home]=1", "{}")]
    public async Task ABoundProperty_HasTheErrorsOfTheParser(string form, string expected)
    {
        using var response = await shop.Client.PostAsync("/bound", new StringContent(form, Encoding.UTF8, Form));
        Assert.Equal(expected, await response.Content.ReadAsStringAsync());
    }

    /// <summary>A page shows the errors beside the fields, and keeps what the user wrote.</summary>
    [Theory]
    [InlineData("/pages/order", "order.id=0&order.lines[0].count=x&order.tags=a&order.tags=b",
        """{"model":null,"errors":{"order.id":["InvalidOrderId"],"order.gift":["MissingRequired"],"order.channel":["MissingRequired"],"order.lines[0].sku":["MissingRequired"],"order.lines[0].count":["InvalidFormat"]},"attempted":{"order.id":"0","order.lines[0].count":"x","order.tags":"a,b"},"isValid":false}""")]
    [InlineData("/pages/order", "id=0&lines[0].count=x",
        """{"model":null,"errors":{"id":["InvalidOrderId"],"gift":["MissingRequired"],"tags":["MissingRequired"],"channel":["MissingRequired"],"lines[0].sku":["MissingRequired"],"lines[0].count":["InvalidFormat"]},"attempted":{"id":"0","lines[0].count":"x"},"isValid":false}""")]
    [InlineData("/pages/typed", "id=7", """{"model":7,"errors":{},"attempted":{"id":"7"},"isValid":true}""")]
    [InlineData("/pages/typed/7", "", """{"model":7,"errors":{},"attempted":{"id":"7"},"isValid":true}""")]
    [InlineData("/pages/editor", "edit.id=7&edit.contact.name=Ada&edit.contact.phones[home]=0",
        """{"model":null,"errors":{"edit.Contact.phones[\u0022home\u0022]":["InvalidQuantity"]},"attempted":{"edit.contact.name":"Ada","edit.contact.phones[home]":"0","edit.id":"7"},"isValid":false}""")]
    [InlineData("/pages/editor", "edit.id=7",
        """{"model":null,"errors":{},"attempted":{"edit.id":"7"},"isValid":true}""")]
    [InlineData("/pages/editor", "edit.contact.name=Ada&edit.contact.phones[home]=1",
        """{"model":"Ada","errors":{"edit.Id":["MissingRequired"]},"attempted":{"edit.contact.name":"Ada","edit.contact.phones[home]":"1"},"isValid":false}""")]
    [InlineData("/pages/merge", "phones[home]=0",
        """{"model":null,"errors":{"contact.name":["MISSINGREQUIRED"],"contact.phones[\u0022home\u0022]":["INVALIDQUANTITY"]},"attempted":{},"isValid":false}""")]
    public async Task APage_ReadsTheModelState(string path, string form, string expected)
    {
        using var response = await shop.Client.PostAsync(path, new StringContent(form, Encoding.UTF8, Form));
        Assert.Equal(expected, await response.Content.ReadAsStringAsync());
    }

    private async Task<string> AnswerAsync(string method, string url, string? type = null, string? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Content.Headers.TryAddWithoutValidation("Content-Type", type);
        }
        using var response = await shop.Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(response.StatusCode == HttpStatusCode.OK, response.Headers.Contains("X-Handled"));
        return $"{(int)response.StatusCode}{response.StatusCode switch
        {
            HttpStatusCode.OK => " " + text,
            HttpStatusCode.BadRequest => " " + Problem(text, response.Content.Headers.ContentType?.MediaType),
            _ => "",
        }}";
    }

    private static string Problem(string text, string? type)
    {
        Assert.Equal("application/problem+json", type);
        // MVC gives the errors in an order of its own.
        return new JsonObject(JsonNode.Parse(text)!["errors"]!.AsObject().OrderBy(error => error.Key, StringComparer.Ordinal).Select(error => KeyValuePair.Create(error.Key, error.Value?.DeepClone())))
            .ToJsonString();
    }
}
