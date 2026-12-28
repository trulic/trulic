using Billing.Customers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.Tests;

public sealed class RequestTests : IAsyncDisposable
{
    private readonly BillingHost _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task ARequestWithErrors_GetsEachOne()
    {
        var (status, body) = await _host.SendAsync("POST", "/customers", new { name = " ", email = "ada", paymentToken = "4111" });

        Assert.Equal(400, status);
        Assert.Equal(
            """{"name":["InvalidCustomerName"],"email":["InvalidEmail"],"paymentToken":["InvalidPaymentToken"]}""",
            body!["errors"]!.ToJsonString());
        Assert.Equal(0, await _host.InDbAsync(db => db.Customers.CountAsync()));
    }

    [Theory]
    [InlineData("Ada@Example.com")]
    [InlineData(" ada@example.com ")]
    public async Task AnotherFormOfAnAddress_OpensNoSecondAccount(string email)
    {
        Assert.Equal(201, (await _host.SendAsync("POST", "/customers", RegistrationExamples.Ada)).Status);
        Assert.Equal(400, (await _host.SendAsync("POST", "/customers", new { name = "Ada", email, paymentToken = "tok_ada" })).Status);
    }

    [Fact]
    public async Task AFactThatOnlyTheHostKnows_CanRefuseARequest()
    {
        Assert.Equal((422, "TokenRefused"), await RefusalAsync("/customers", new { name = "Ada", email = "ada@example.com", paymentToken = "tok_unknown" }));

        var customer = (await _host.SendAsync("POST", "/customers", RegistrationExamples.Ada)).Body!["id"]!.GetValue<Guid>();
        Assert.Equal((409, "EmailTaken"), await RefusalAsync("/customers", RegistrationExamples.Ada));
        Assert.Equal((409, "PlanNotOffered"), await RefusalAsync("/subscriptions", new { customerId = customer, planId = "classic" }));
        Assert.Equal((404, "UnknownPlan"), await RefusalAsync("/subscriptions", new { customerId = customer, planId = "none" }));
        Assert.Equal((404, "UnknownCustomer"), await RefusalAsync("/subscriptions", new { customerId = Guid.Empty, planId = "solo" }));
    }

    /// <summary>Both requests can read that the address is free. The database refuses one, and the rule then gives the answer.</summary>
    [Fact]
    public async Task TwoRequestsAtTheSameTime_GetTheAnswerOfTheRule()
    {
        var customers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _host.SendAsync("POST", "/customers", RegistrationExamples.Ada)));
        Assert.Equal([201, 409, 409, 409, 409, 409], customers.Select(answer => answer.Status).Order());

        var customer = customers.Single(answer => answer.Status == 201).Body!["id"]!.GetValue<Guid>();
        var subscriptions = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _host.SendAsync("POST", "/subscriptions", new { customerId = customer, planId = "solo" })));
        Assert.Equal([201, 409, 409, 409, 409, 409], subscriptions.Select(answer => answer.Status).Order());
        Assert.All(subscriptions.Where(answer => answer.Status == 409), answer => Assert.Equal("AlreadySubscribed", (string?)answer.Body!["title"]));
    }

    [Fact]
    public async Task TheApplication_ServesTheGuideToItsRules()
    {
        using var client = _host.CreateClient();

        Assert.Contains("Billing.Subscriptions", await client.GetStringAsync("/rules/index.html", TestContext.Current.CancellationToken));
    }

    private async Task<(int, string?)> RefusalAsync(string path, object body)
    {
        var (status, answer) = await _host.SendAsync("POST", path, body);
        return (status, (string?)answer!["title"]);
    }
}
