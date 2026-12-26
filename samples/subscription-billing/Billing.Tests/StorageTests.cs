using System.Text.Json;
using Billing.Api.Data;
using Billing.Customers;
using Billing.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.Tests;

public sealed class StorageTests : IAsyncDisposable
{
    private static readonly Subscription Active = SubscriptionExamples.Active;
    private readonly BillingHost _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task ASavedSubscription_KeepsItsState_ButARequestCannotStateIt()
    {
        await SaveAsync();

        var loaded = (await RowAsync()).Restore();
        Assert.Equal(Active.Id, loaded.Id);
        Assert.Equal(Active.Status, loaded.Status);
        Assert.Equal(Active.Price, loaded.Price);
        Assert.Empty(await _host.EventsAsync());

        var request = Subscription.Parse(JsonSerializer.SerializeToElement(Active));
        Assert.Equal([("status", "InvalidInitialState")], request.Errors.Select(error => (error.Path, error.Code)));
    }

    [Theory]
    [InlineData("""{"$type":"Paused"}""", "status", "UnknownUnionTag")]
    [InlineData("""{"$type":"Trial","endsAt":null}""", "status.Trial.endsAt", "MissingRequired")]
    [InlineData("""{"$type":"PaymentPending","payment":"","attempt":1,"periodStart":"2026-02-01T00:00:00Z"}""", "status.PaymentPending.payment", "InvalidPaymentId")]
    public async Task ARowThatFailsACheck_IsRefused_AndStaysAsItIs(string status, string path, string code)
    {
        await SaveAsync();
        await _host.InDbAsync(db => db.Database.ExecuteSqlAsync($"""UPDATE "Subscriptions" SET "Status" = {status}::jsonb"""));
        var before = (await RowAsync()).Version;

        var error = Assert.Throws<InvalidRowException>((await RowAsync()).Restore);
        Assert.Equal([(path, code)], error.Errors.Select(each => (each.Path, each.Code)));

        _host.Clock.Pass(days: 31);
        await _host.Worker.RunAsync();
        Assert.Equal(500, (await _host.SendAsync("GET", $"/subscriptions/{Active.Id.Value}")).Status);
        Assert.Equal(before, (await RowAsync()).Version);
        Assert.Empty(await _host.EventsAsync());
    }

    private Task SaveAsync() => _host.InDbAsync(db =>
    {
        db.Customers.Add(CustomerRow.From(CustomerExamples.Ada));
        db.Subscriptions.Add(SubscriptionRow.From(Active));
        return db.SaveChangesAsync();
    });

    private Task<SubscriptionRow> RowAsync() => _host.InDbAsync(db => db.Subscriptions.SingleAsync());
}
