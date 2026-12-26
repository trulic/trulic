using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Billing.Api;
using Billing.Api.Data;
using Billing.Customers;
using Billing.Plans;
using Billing.Subscriptions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Billing.Tests;

/// <summary>
/// The application with a new database. The test moves the clock, answers for the payment provider and says when the
/// worker runs.
/// </summary>
public sealed class BillingHost : WebApplicationFactory<Program>
{
    private readonly string _database = $"billing_{Guid.NewGuid():N}";

    public TestClock Clock { get; } = new();
    public TestProvider Payments { get; } = new();
    public TestPublisher Publisher { get; } = new();
    public BillingWorker Worker => Services.GetRequiredService<BillingWorker>();

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
        .UseEnvironment("Development")
        .ConfigureLogging(logging => logging.ClearProviders())
        .ConfigureAppConfiguration((context, settings) =>
        {
            var connection = new NpgsqlConnectionStringBuilder(context.Configuration.GetConnectionString("Billing")) { Database = _database };
            settings.AddInMemoryCollection([new("ConnectionStrings:Billing", connection.ConnectionString)]);
        })
        .ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<IPaymentProvider>(Payments);
            services.AddSingleton<IEventPublisher>(Publisher);
        });

    public override async ValueTask DisposeAsync()
    {
        await InDbAsync(db => db.Database.EnsureDeletedAsync());
        await base.DisposeAsync();
    }

    /// <summary>Each call has a new context, so a read comes from PostgreSQL and not from an object in memory.</summary>
    public async Task<T> InDbAsync<T>(Func<BillingDb, Task<T>> use)
    {
        await using var scope = Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<BillingDb>());
    }

    public Task<List<BillingEvent>> EventsAsync() => InDbAsync(async db =>
        (await db.Events.OrderBy(row => row.Id).ToListAsync()).ConvertAll(row => row.Restore()));

    /// <summary>The status and the JSON of a response.</summary>
    public async Task<(int Status, JsonNode? Body)> SendAsync(string method, string path, object? body = null)
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(new(method), path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    /// <summary>Registers Ada and starts a subscription.</summary>
    public async Task<SubscriptionId> SubscribeAsync(string plan = "solo")
    {
        var customer = await SendAsync("POST", "/customers", RegistrationExamples.Ada);
        var subscription = await SendAsync("POST", "/subscriptions", new { customerId = customer.Body!["id"], planId = plan });
        return SubscriptionId.Parse(subscription.Body!["id"]!.GetValue<string>()).Value;
    }
}

public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Pass(int days) => _now += TimeSpan.FromDays(days);
}

public sealed class TestProvider : IPaymentProvider
{
    public bool Approves { get; set; } = true;
    public List<(PaymentId Payment, Money Amount)> Charges { get; } = [];

    public Task<bool> AcceptsAsync(PaymentToken token) => Task.FromResult(token.Value != "tok_unknown");

    public Task<bool> ChargeAsync(PaymentId payment, PaymentToken token, Money amount)
    {
        Charges.Add((payment, amount));
        return Task.FromResult(Approves);
    }
}

public sealed class TestPublisher : IEventPublisher
{
    public bool IsDown { get; set; }

    public Task PublishAsync(long id, BillingEvent value) => IsDown ? throw new IOException("The broker is down.") : Task.CompletedTask;
}
