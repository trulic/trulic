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
        { "POST", "/orders", Json, new string(' ', 5000) + Draft, "413" },
        { "PUT", "/orders/7", Json, Draft, "200 [\"7 1\"]" },
        { "PUT", "/orders/x", Json, """{"id":0}""", """400 {"channel":["MissingRequired"],"gift":["MissingRequired"],"id":["InvalidFormat","InvalidOrderId"],"lines":["MissingRequired"],"tags":["MissingRequired"]}""" },
        { "POST", "/orders/bulk", Json, """[{"sku":"A","count":2},{"sku":"B","count":0}]""", """400 {"[1].count":["InvalidQuantity"]}""" },
        { "POST", "/orders/bulk", Json, """[{"sku":"A","count":2}]""", "200 [1]" },
        { "POST", "/orders/note", Json, "", "200 [\"nobody\"]" },
        { "POST", "/orders/note", Json, """{"name":"Ada","phones":{"home":1}}""", "200 [\"Ada\"]" },
        { "GET", "/orders?channel=Phone&page=2", null, null, "200 [\"Some(Phone) 2\"]" },
        { "GET", "/orders?page=2", null, null, "200 [\"None 2\"]" },
        { "GET", "/orders?channel=Fax", null, null, """400 {"channel":["UnknownEnumValue"],"page":["MissingRequired"]}""" },
        { "GET", "/orders/7", null, null, "200 [\"7 any\"]" },
        { "GET", "/orders/7?channel=Web", null, null, "200 [\"7 Web\"]" },
        { "GET", "/orders/0?channel=Fax", null, null, """400 {"channel":["UnknownEnumValue"],"id":["InvalidOrderId"]}""" },
        { "GET", "/lines?counts=1&counts=2", null, null, "200 [\"1+2\"]" },
        { "GET", "/lines?counts=1", null, null, "200 [\"1\"]" },
        { "GET", "/lines?counts=1&counts=&counts=x", null, null, """400 {"counts[1]":["MissingRequired"],"counts[2]":["InvalidFormat"]}""" },
        { "GET", "/lines", null, null, "200 [\"\"]" },
        // A form shows the errors of the fields that it has. The missing ones are not errors yet.
        { "POST", "/form", Form, "id=1&lines[0].sku=A&lines[0].count=0&tags=", """400 {"lines[0].count":["InvalidQuantity"]}""" },
        { "POST", "/form", Form, "id=1&tags=new", "200 [\"draft\"]" },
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

    /// <summary>A page shows the errors beside the fields, and keeps what the user wrote.</summary>
    [Theory]
    [InlineData("/pages/order", "order.id=0&order.lines[0].count=x&order.tags=a&order.tags=b",
        """{"model":null,"errors":{"order.id":["InvalidOrderId"],"order.gift":["MissingRequired"],"order.channel":["MissingRequired"],"order.lines[0].sku":["MissingRequired"],"order.lines[0].count":["InvalidFormat"]},"attempted":{"order.id":"0","order.lines[0].count":"x","order.tags":"a,b"},"isValid":false}""")]
    [InlineData("/pages/order", "id=0&lines[0].count=x",
        """{"model":null,"errors":{"id":["InvalidOrderId"],"gift":["MissingRequired"],"tags":["MissingRequired"],"channel":["MissingRequired"],"lines[0].sku":["MissingRequired"],"lines[0].count":["InvalidFormat"]},"attempted":{"action":"Order","controller":"Pages","id":"0","lines[0].count":"x"},"isValid":false}""")]
    [InlineData("/pages/editor", "edit.id=7&edit.contact.name=Ada&edit.contact.phones[home]=0",
        """{"model":null,"errors":{"edit.Contact.phones[\u0022home\u0022]":["InvalidQuantity"]},"attempted":{"edit.contact.name":"Ada","edit.contact.phones[home]":"0","edit.Id":"7"},"isValid":false}""")]
    [InlineData("/pages/editor", "edit.id=7",
        """{"model":null,"errors":{},"attempted":{"edit.Id":"7"},"isValid":true}""")]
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
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, type!);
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
