using Billing.Api;
using Billing.Api.Data;
using Billing.Customers;
using Billing.Reports;
using Billing.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Trulic.AspNetCore;
using Trulic.Runtime;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<BillingDb>((services, options) =>
    options.UseNpgsql(services.GetRequiredService<IConfiguration>().GetConnectionString("Billing")));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IPaymentProvider, SandboxPaymentProvider>();
builder.Services.AddSingleton<IEventPublisher, LogPublisher>();
builder.Services.AddScoped<SubscriptionCommands>();
builder.Services.AddScoped<Outbox>();
builder.Services.AddSingleton<BillingWorker>();
builder.Services.AddHostedService(services => services.GetRequiredService<BillingWorker>());
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();

// Parsed<T> holds a valid value. A request with an error gets every error, and no handler runs.
app.MapPost("/customers", async (Parsed<Registration> request, BillingDb db, IPaymentProvider provider) =>
{
    var registration = request.Value;
    var customer = await db.DecideAsync(async () =>
    {
        var facts = new RegistrationFacts(
            EmailIsFree: !await db.Customers.AnyAsync(row => row.Email == registration.Email.Value),
            TokenIsValid: await provider.AcceptsAsync(registration.PaymentToken));
        var decision = CustomerId.Create(Guid.CreateVersion7()).Register(registration, facts);
        if (decision.IsOk)
        {
            db.Customers.Add(CustomerRow.From(decision.Value));
            await db.SaveChangesAsync();
        }
        return decision;
    });
    return customer.Match(
        created => Results.Json(new { id = created.Id.Value }, statusCode: 201),
        error => error switch
        {
            RegistrationError.Variants.EmailTaken => Refused(409, "EmailTaken"),
            RegistrationError.Variants.TokenRefused => Refused(422, "TokenRefused"),
        });
});

app.MapPost("/subscriptions", async (Parsed<SubscriptionRequest> request, BillingDb db, TimeProvider clock) =>
{
    var (customer, planId) = request.Value;
    if (!await db.Customers.AnyAsync(row => row.Id == customer.Value)) return Refused(404, "UnknownCustomer");
    if (await db.Plans.FindAsync(planId.Value) is not { } plan) return Refused(404, "UnknownPlan");

    var opened = await db.DecideAsync(async () =>
    {
        var facts = new OpeningFacts(IsSubscribed: await db.Subscriptions.AnyAsync(row => row.CustomerId == customer.Value && row.StatusName != SubscriptionRow.Cancelled));
        var decision = SubscriptionId.Create(Guid.CreateVersion7()).Open(customer, plan.Restore(), facts);
        if (decision.IsOk)
        {
            var started = SubscriptionTransitions.StartTrial(decision.Value, plan.Trial, clock.GetUtcNow()).Value;
            db.Subscriptions.Add(SubscriptionRow.From(started));
            await db.SaveChangesAsync();
            return Result.Ok<Subscription, OpeningError>(started);
        }
        return decision;
    });
    return opened.Match(
        subscription => Results.Created($"/subscriptions/{subscription.Id.Value}", subscription),
        error => error switch
        {
            OpeningError.Variants.AlreadySubscribed => Refused(409, "AlreadySubscribed"),
            OpeningError.Variants.PlanNotOffered => Refused(409, "PlanNotOffered"),
        });
});

app.MapGet("/subscriptions/{id}", async (Parsed<SubscriptionId> id, BillingDb db) =>
    await db.Subscriptions.FindAsync(id.Value.Value) is { } row ? Results.Ok(row.Restore()) : Results.NotFound());

app.MapPost("/subscriptions/{id}/cancel", async (Parsed<SubscriptionId> id, SubscriptionCommands subscriptions) =>
    await subscriptions.RunAsync(id.Value, new Subscription.Command.Cancel()) switch
    {
        null => Results.NotFound(),
        { IsOk: true } cancelled => Results.Ok(cancelled.Value.Result),
        _ => Refused(409, "NotAllowed"),
    });

// A small application can read all events for each report. A large one keeps the result in a table.
app.MapGet("/reports", async (BillingDb db) =>
{
    var events = (await db.Events.OrderBy(row => row.Id).AsNoTracking().ToListAsync()).ConvertAll(row => row.Restore());
    return new
    {
        activeSubscribers = ActiveSubscribersTransitions.Replay(events).Count,
        monthlyRevenue = MonthlyRevenueTransitions.Replay(events).Amount.ToDecimalExact(),
        churnRate = ChurnTransitions.Replay(events).ChurnRate().ToDecimalExact(),
    };
});

// The guide to the rules that this build runs.
if (Path.Combine(AppContext.BaseDirectory, "rules") is var rules && Directory.Exists(rules))
    app.UseFileServer(new FileServerOptions { FileProvider = new PhysicalFileProvider(rules), RequestPath = "/rules" });

if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<BillingDb>().Database.MigrateAsync();
}

app.Run();

static IResult Refused(int status, string code) => Results.Problem(statusCode: status, title: code);

public partial class Program;
