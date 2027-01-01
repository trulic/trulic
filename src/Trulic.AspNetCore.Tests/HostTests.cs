using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shop.Orders;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Xunit;

namespace Trulic.AspNetCore.Tests;

/// <summary>What a host sees of the adapter beside the answers: the published errors, the endpoint description and the
/// options.</summary>
public sealed class HostTests(ShopHost shop) : IClassFixture<ShopHost>
{
    /// <summary>The build of a host publishes the errors of an order in <c>openapi.json</c>.</summary>
    [Theory]
    [InlineData("""{"id":0,"channel":"Fax","lines":[{"sku":"A","count":0},{}],"tags":[1],"contact":{"name":7,"phones":{"home":0,"work":"x"}},"status":{"$type":"Lost"}}""")]
    [InlineData("""{"id":1,"channel":1,"lines":[],"tags":[],"contact":7,"gift":false,"status":{"$type":"Paid","reference":"p-1"}}""")]
    [InlineData("""{"status":{"$type":"Paid"}}""")]
    [InlineData("[]")]
    [InlineData("{")]
    public async Task TheErrors_MatchThePublishedSchema(string body)
    {
        var (config, _) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "casing": "camel" }, "docs": { "formats": ["openapi"] } }""", "trulic.json");
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Shop", "Orders.trulic")))], config);
        var document = JsonNode.Parse(DocumentationOpenApiEmitter.Emit(DocSystemBuilder.Build(analysis.Modules, analysis, config: config).System))!;
        document["$ref"] = "#/components/schemas/Shop.Orders.Order.Errors";
        var schema = JsonSchema.FromText(document.ToJsonString());

        foreach (var host in new[] { "/minimal", "/mvc" })
        {
            using var response = await shop.Client.PostAsync(host + "/orders", new StringContent(body, Encoding.UTF8, "application/json"));
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(400, (int)response.StatusCode);
            Assert.True(schema.Evaluate(JsonNode.Parse(text)).IsValid, text);
            Assert.DoesNotContain("home", text);
        }
    }

    /// <summary>The description that OpenAPI tools read.</summary>
    [Fact]
    public async Task AnEndpoint_DescribesItsBodyAndItsErrors()
    {
        await using var app = ShopHost.Build();
        app.MapPost("/orders", (Parsed<Order> order) => order.Value.Id.Value);
        app.MapPost("/notes", (Parsed<Contact>? contact) => "");
        app.MapGet("/orders/{id}", (Parsed<OrderId> id, Parsed<Channel>? channel) => "");
        app.MapGet("/orders", (Parsed<OrderQuery> query) => "");
        app.MapMethods("/query", ["DELETE", "oPtIoNs", "head"], (Parsed<OrderQuery> query) => "");
        app.MapMethods("/mixed", ["GET", "PATCH"], (Parsed<OrderQuery> query) => "");
        app.MapControllers();
        await app.StartAsync();

        Assert.Equal(
            [
                "DELETE /query: 400 HttpValidationProblemDetails application/problem+json",
                "GET /mixed: application/json OrderQuery, 400 HttpValidationProblemDetails application/problem+json",
                "GET /orders/{id}: 400 HttpValidationProblemDetails application/problem+json",
                "GET /orders: 400 HttpValidationProblemDetails application/problem+json",
                "POST /notes: application/json Contact optional, 400 HttpValidationProblemDetails application/problem+json",
                "POST /orders: application/json Order, 400 HttpValidationProblemDetails application/problem+json",
            ],
            ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Where(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor>() is null).Select(Describe).Order(StringComparer.Ordinal));

        var actions = app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items.SelectMany(group => group.Items)
            .Where(item => item.RelativePath!.StartsWith("mvc/orders", StringComparison.Ordinal))
            .Select(item => $"{item.HttpMethod} {item.RelativePath}: {string.Join(", ", item.ParameterDescriptions.Select(p => $"{p.Name} {p.Source.Id} {p.Type.Name}"))}").Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "GET mvc/orders/{id}: channel Query Channel, id Path OrderId",
                "GET mvc/orders: query Query OrderQuery",
                "POST mvc/orders/bulk: lines Body TrulicList`1",
                "POST mvc/orders/note: contact Body Contact",
                "POST mvc/orders: order Body Order",
                "PUT mvc/orders/{id}: order Body Order, id Path OrderId",
            ], actions);

        static string Describe(RouteEndpoint endpoint) => $"{endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods[0]} {endpoint.RoutePattern.RawText}: "
            + string.Join(", ", endpoint.Metadata.OfType<IAcceptsMetadata>().Select(body => $"{body.ContentTypes[0]} {body.RequestType!.Name}{(body.IsOptional ? " optional" : "")}")
                .Concat(endpoint.Metadata.OfType<IProducesResponseTypeMetadata>().Where(answer => answer.StatusCode == 400).Select(answer => $"400 {answer.Type!.Name} {answer.ContentTypes.Single()}")));
    }

    public static TheoryData<Delegate, string> Refused => new()
    {
        { (Parsed<Order> order, Parsed<Contact> contact) => "", "The endpoint 'HTTP: POST /refused' reads its body for the parameter 'contact' and for another one. Use one type for the whole body." },
        { ([FromBody] JsonElement other, Parsed<Contact> contact) => "", "The endpoint 'HTTP: POST /refused' reads its body for the parameter 'contact' and for another one. Use one type for the whole body." },
        { ([FromBody] Parsed<Contact> contact) => "", BoundByAttribute("contact") },
        { ([FromBody] Parsed<Channel> channel) => "", BoundByAttribute("channel") },
        { (Parsed<string> name) => "", "The parameter 'name' holds System.String, which Trulic did not generate. Bind it without Parsed<T>." },
    };

    private static string BoundByAttribute(string name) =>
        $"The parameter '{name}' has the attribute [FromBody]. Parsed<T> finds its value itself: the body, or the route and the query string. Remove the attribute.";

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task AnEndpointThatCannotWork_StopsTheStart(Delegate handler, string message)
    {
        await using var app = ShopHost.Build();
        app.MapPost("/refused", handler);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => app.StartAsync());
        Assert.Equal(message, error.GetBaseException().Message);
    }

    /// <summary>One option gives the messages of both kinds of endpoint.</summary>
    [Fact]
    public async Task TheOption_ChangesTheTextOfEachError()
    {
        await using var app = ShopHost.Build(builder => builder.Services.Configure<TrulicOptions>(options => options.ErrorText = error => $"{error.Path} has {error.Code}"));
        app.MapGet("/minimal/orders/{id}", (Parsed<OrderId> id) => "");
        app.MapControllers();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        foreach (var host in new[] { "/minimal", "/mvc" })
        {
            using var response = await client.GetAsync(host + "/orders/0");
            Assert.Equal("""["id has InvalidOrderId"]""", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errors"]!["id"]!.ToJsonString());
        }
    }

    [Fact]
    public void AResult_GivesTheProblemOfItsErrors()
    {
        var problem = OrderId.Parse(0).Errors.ToValidationProblem();
        Assert.Equal((400, "InvalidOrderId"), (problem.StatusCode, problem.ProblemDetails.Errors[""].Single()));
        Assert.Throws<ArgumentException>(() => OrderId.Parse(1).Errors.ToValidationProblem());
    }

    /// <summary>A unit test calls the handler without a host.</summary>
    [Fact]
    public void AHandler_TakesAValueInATest()
    {
        static Ok<long> Handle(Parsed<OrderId> id) => TypedResults.Ok(id.Value.Value);
        Assert.Equal(7, Handle(new(OrderId.Parse(7).Value)).Value);
    }
}
