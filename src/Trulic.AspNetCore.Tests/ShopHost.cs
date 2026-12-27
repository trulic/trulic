using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shop.Orders;
using Trulic.Runtime;
using Xunit;

namespace Trulic.AspNetCore.Tests;

/// <summary>One shop with each endpoint twice: as a Minimal API below <c>/minimal</c>, and as a controller below <c>/mvc</c>.</summary>
public sealed class ShopHost : IAsyncLifetime
{
    private WebApplication? _app;

    public HttpClient Client { get; } = new();

    public static WebApplication Build(Action<WebApplicationBuilder>? configure = null)
    {
        // Development makes ASP.NET Core throw for a request that it cannot bind.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseKestrel(server => server.Limits.MaxRequestBodySize = 4096).UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers(options => options.ModelMetadataDetailsProviders.Add(new WebOnly())).AddApplicationPart(typeof(ShopHost).Assembly).AddTrulic();
        configure?.Invoke(builder);
        return builder.Build();
    }

    public async Task InitializeAsync()
    {
        _app = Build();
        Map(_app);
        _app.MapControllers();
        await _app.StartAsync();
        Client.BaseAddress = new Uri(_app.Urls.Single());
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await _app!.DisposeAsync();
    }

    private static void Map(WebApplication app)
    {
        var shop = app.MapGroup("/minimal");
        shop.MapPost("/orders", (Parsed<Order> order, HttpResponse response) => Handled(response, order.Value));
        shop.MapPut("/orders/{id}", (Parsed<OrderId> id, Parsed<Order> order, HttpResponse response) => Handled(response, $"{id.Value.Value} {order.Value.Id.Value}"));
        shop.MapPost("/orders/bulk", (Parsed<TrulicList<Line>> lines, HttpResponse response) => Handled(response, lines.Value.Length));
        shop.MapPost("/orders/note", (Parsed<Contact>? contact, HttpResponse response) => Handled(response, contact?.Value.Name ?? "nobody"));
        shop.MapGet("/orders", (Parsed<OrderQuery> query, HttpResponse response) => Handled(response, $"{query.Value.Channel} {query.Value.Page.Value}"));
        shop.MapGet("/shops/{shop}/orders", (int shop, Parsed<OrderQuery>? query, HttpResponse response) => Handled(response, $"{shop} {query?.Value.Page.Value.ToString() ?? "all"}"));
        shop.MapGet("/paged", (Parsed<OrderQuery> page, HttpResponse response) => Handled(response, page.Value.Page.Value));
        shop.MapPost("/folders", (Parsed<Folder> folder, HttpResponse response) => Handled(response, folder.Value.Name));
        shop.MapGet("/orders/{id}", (Parsed<OrderId> id, Parsed<Channel>? channel, HttpResponse response) => Handled(response, $"{id.Value.Value} {channel?.Value.ToString() ?? "any"}"));
        shop.MapGet("/status", (Parsed<Status> status, HttpResponse response) => Handled(response, $"{status.Value}"));
        shop.MapGet("/filter", (Parsed<Option<OrderQuery>> query, HttpResponse response) => Handled(response, query.Value.IsSome ? query.Value.Value.Page.Value : "all"));
        shop.MapGet("/batch", (Parsed<TrulicList<Line>>? lines, HttpResponse response) => Handled(response, lines?.Value.Length.ToString() ?? "none"));
        shop.MapGet("/tags", (Parsed<TrulicMap<string, TrulicList<Quantity>>> tags, HttpResponse response) => Handled(response, string.Join(' ', tags.Value.Select(tag => $"{tag.Key}={tag.Value.Length}"))));
        shop.MapGet("/parcels", (Parsed<Parcels> parcels, HttpResponse response) => Handled(response, parcels.Value.Value.Value));
        shop.MapGet("/lines", (Parsed<TrulicList<Quantity>> counts, HttpResponse response) => Handled(response, string.Join('+', counts.Value.Select(count => count.Value))));
        shop.MapPost("/form", (IFormCollection form, HttpResponse response) =>
        {
            var input = Input.From<Order>(form.ToRawInput());
            return input.IsValid ? Handled(response, input.Parse() is { IsSuccess: true } order ? order.Value : "draft") : input.Errors.ToValidationProblem();
        }).DisableAntiforgery();
        shop.MapPost("/form/lines", (IFormCollection form, HttpResponse response) =>
        {
            var input = Input.From<TrulicList<Line>>(form.ToRawInput());
            return input.IsValid ? Handled(response, input.Parse() is { IsSuccess: true } lines ? lines.Value.Length : "draft") : input.Errors.ToValidationProblem();
        }).DisableAntiforgery();
        shop.MapGet("/channels/{channel}", ([AsParameters] ChannelPage page, HttpResponse response) => Handled(response, $"{page.Channel.Value} {page.Page?.Value.Value ?? 1}"));
    }

    internal static IResult Handled(HttpResponse response, object value)
    {
        response.Headers["X-Handled"] = "yes";
        return Results.Ok(new[] { value });
    }
}

public sealed record ChannelPage(Parsed<Channel> Channel, Parsed<Quantity>? Page);

[ApiController, Route("mvc")]
public sealed class OrdersController : ControllerBase
{
    [HttpPost("orders")]
    public IActionResult Create(Order order) => Handled(order);

    [HttpPut("orders/{id}")]
    public IActionResult Replace(OrderId id, Order order) => Handled($"{id.Value} {order.Id.Value}");

    [HttpPost("orders/bulk")]
    public IActionResult Lines([FromBody] TrulicList<Line> lines) => Handled(lines.Length);

    [HttpPost("orders/note")]
    public IActionResult Note([FromBody] Contact? contact) => Handled(contact?.Name ?? "nobody");

    [HttpGet("orders")]
    public IActionResult List([FromQuery] OrderQuery query) => Handled($"{query.Channel} {query.Page.Value}");

    [HttpGet("shops/{shop}/orders")]
    public IActionResult ListOf(int shop, [FromQuery] OrderQuery? query) => Handled($"{shop} {query?.Page.Value.ToString() ?? "all"}");

    [HttpGet("paged")]
    public IActionResult Paged([FromQuery] OrderQuery page) => Handled(page.Page.Value);

    [HttpPost("folders")]
    public IActionResult Folders(Folder folder) => Handled(folder.Name);

    [HttpGet("header")]
    public IActionResult Header([FromHeader(Name = "X-Order")] OrderId id, [FromHeader(Name = "X-Counts")] TrulicList<Quantity> counts) =>
        Handled($"{id.Value} {string.Join('+', counts.Select(count => count.Value))}");

    [HttpGet("stored")]
    public IActionResult Stored([ModelBinder(typeof(StoredQuery))] OrderQuery query) => Handled(query.Page.Value);

    [HttpPost("envelope")]
    public IActionResult Enveloped(Envelope envelope) => Handled(envelope.Contact.Name);

    [HttpGet("orders/{id}")]
    public IActionResult Get(OrderId id, Channel? channel) => Handled($"{id.Value} {channel?.ToString() ?? "any"}");

    [HttpGet("status")]
    public IActionResult State([FromQuery] Status status) => Handled($"{status}");

    [HttpGet("filter")]
    public IActionResult Filter([FromQuery] Option<OrderQuery> query) => Handled(query.IsSome ? query.Value.Page.Value : "all");

    [HttpGet("batch")]
    public IActionResult Batch([FromQuery] TrulicList<Line>? lines) => Handled(lines?.Length.ToString() ?? "none");

    [HttpGet("restricted")]
    public IActionResult Restricted([FromQuery] Channel? restricted) => Handled($"{restricted}");

    [HttpGet("tags")]
    public IActionResult Tags([FromQuery] TrulicMap<string, TrulicList<Quantity>> tags) => Handled(string.Join(' ', tags.Select(tag => $"{tag.Key}={tag.Value.Length}")));

    [HttpGet("parcels")]
    public IActionResult Count([FromQuery] Parcels parcels) => Handled(parcels.Value.Value);

    [HttpGet("limited")]
    public IActionResult Limited([Required, AllowedValues(Channel.Web, null), FromQuery] Channel? channel) => Handled($"{channel}");

    [HttpGet("lines")]
    public IActionResult Counts(TrulicList<Quantity> counts) => Handled(string.Join('+', counts.Select(count => count.Value)));

    [HttpPost("form")]
    public IActionResult Form([FromForm] Input<Order> order) => Handled(order.Parse() is { IsSuccess: true } parsed ? parsed.Value : "draft");

    [HttpPost("form/lines")]
    public IActionResult Drafts([FromForm] Input<TrulicList<Line>> lines) => Handled(lines.Parse() is { IsSuccess: true } parsed ? parsed.Value.Length : "draft");

    private OkObjectResult Handled(object value)
    {
        Response.Headers["X-Handled"] = "yes";
        return Ok(new[] { value });
    }
}

/// <summary>A rule of the host for each parameter with the name <c>restricted</c>.</summary>
public sealed class WebOnly : IValidationMetadataProvider
{
    public void CreateValidationMetadata(ValidationMetadataProviderContext context)
    {
        if (context.Key.ParameterInfo?.Name == "restricted") context.ValidationMetadata.ValidatorMetadata.Add(new AllowedValuesAttribute(Channel.Web));
    }
}

/// <summary>A type of the host that JSON fills. The binder of the adapter does not see the contact.</summary>
public sealed record Envelope(Contact Contact);

/// <summary>A binder of the host, which reads a saved value.</summary>
public sealed class StoredQuery : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        bindingContext.Result = ModelBindingResult.Success(OrderQuery.Parse(new Dictionary<string, object?> { ["page"] = 9 }).Value);
        return Task.CompletedTask;
    }
}

/// <summary>A controller that takes an order as a property, as a Razor Page does.</summary>
[Route("bound")]
public sealed class BoundController : Controller
{
    [BindProperty]
    public Contact Posted { get; set; } = null!;

    [HttpPost]
    public IActionResult Post() => Json(ModelState.Where(entry => entry.Value!.Errors.Count != 0).ToDictionary(entry => entry.Key, entry => entry.Value!.Errors.Select(error => error.ErrorMessage)));
}

/// <summary>A controller for pages, which reads the errors from <see cref="ModelStateDictionary"/> itself.</summary>
[Route("pages")]
public sealed class PagesController : Controller
{
    /// <summary>A model of the host with a generated type in it.</summary>
    public sealed class Editor
    {
        public OrderId Id { get; set; }
        public Contact? Contact { get; set; }
    }

    [HttpPost("order")]
    public IActionResult Order(Order order) => State(order);

    [HttpPost("typed/{id?}")]
    public IActionResult Typed(OrderId id) => State(id.Value);

    [HttpPost("folder")]
    public IActionResult Folder(Folder folder) => State(folder?.Name);

    [HttpPost("editor")]
    public IActionResult Edit([FromForm(Name = "edit")] Editor editor) => State(editor.Contact?.Name);

    [HttpPost("merge")]
    public IActionResult Merge()
    {
        ModelState.Merge(Contact.Parse(Request.Form.ToRawInput()).Errors, "contact", error => error.Code.ToUpperInvariant());
        return State(null);
    }

    private JsonResult State(object? model) => Json(new
    {
        model,
        errors = ModelState.Where(entry => entry.Value!.Errors.Count != 0).ToDictionary(entry => entry.Key, entry => entry.Value!.Errors.Select(error => error.ErrorMessage)),
        attempted = ModelState.Where(entry => entry.Value!.AttemptedValue is not null).OrderBy(entry => entry.Key).ToDictionary(entry => entry.Key, entry => entry.Value!.AttemptedValue),
        ModelState.IsValid,
    });
}
