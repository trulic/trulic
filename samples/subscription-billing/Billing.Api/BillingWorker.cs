using Billing.Api.Data;
using Billing.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace Billing.Api;

/// <summary>Asks the rules every few seconds what is due, and sends the events.</summary>
public sealed class BillingWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BillingWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        do
        {
            await TryAsync("find the due subscriptions", RunAsync);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunAsync()
    {
        foreach (var id in await FindDueAsync()) await RunStepAsync(id);
        await SendEventsAsync();
    }

    public async Task<IReadOnlyList<SubscriptionId>> FindDueAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var now = clock.GetUtcNow();
        var due = await scope.ServiceProvider.GetRequiredService<BillingDb>().Subscriptions
            .Where(row => row.DueAt <= now).OrderBy(row => row.DueAt).Select(row => row.Id).Take(100).ToListAsync();
        return [.. due.Select(SubscriptionId.Create)];
    }

    /// <summary>One subscription that fails does not stop the others.</summary>
    public Task RunStepAsync(SubscriptionId id) => TryAsync($"run the next step of {id.Value}", async () =>
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SubscriptionCommands>().RunNextStepAsync(id);
    });

    public async Task SendEventsAsync()
    {
        bool sent;
        do
        {
            await using var scope = scopes.CreateAsyncScope();
            sent = await scope.ServiceProvider.GetRequiredService<Outbox>().SendNextAsync();
        }
        while (sent);
    }

    private async Task TryAsync(string action, Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogError(error, "Could not {Action}. The next round tries again.", action);
        }
    }
}
