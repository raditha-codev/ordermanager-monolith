using System.Net;
using System.Text.Json;
using OrderManager.Api.Clients;
using PactNet;
using PactNet.Matchers;
using Xunit;

namespace OrderManager.Api.Tests;

public class InventoryClientPactTests
{
    private readonly IPactBuilderV4 _pactBuilder;

    public InventoryClientPactTests()
    {
        var pactDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "pacts"));
        var config = new PactConfig
        {
            PactDir = pactDir,
            DefaultJsonSettings = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            }
        };
        _pactBuilder = Pact.V4("OrderManager.Api", "InventoryService", config).WithHttpInteractions();
    }

    [Fact]
    public async Task GetByProductId_ReturnsInventoryItem_WhenExists()
    {
        _pactBuilder
            .UponReceiving("a request to get inventory for product 1")
                .Given("inventory exists for product 1 with quantity 50")
                .WithRequest(HttpMethod.Get, "/api/inventory/1")
            .WillRespond()
                .WithStatus(HttpStatusCode.OK)
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(new
                {
                    id = Match.Integer(1),
                    productId = 1,
                    quantityOnHand = Match.Integer(50),
                    reorderLevel = Match.Integer(10),
                    warehouseLocation = Match.Type("A-01"),
                    lastRestocked = Match.Type("2027-01-01T00:00:00Z")
                });

        await _pactBuilder.VerifyAsync(async ctx =>
        {
            using var httpClient = new HttpClient { BaseAddress = ctx.MockServerUri };
            var client = new InventoryClient(httpClient);

            var item = await client.GetByProductIdAsync(1);

            Assert.NotNull(item);
            Assert.Equal(1, item!.ProductId);
            Assert.Equal(50, item.QuantityOnHand);
        });
    }

    [Fact]
    public async Task GetByProductId_ReturnsNull_WhenNotFound()
    {
        _pactBuilder
            .UponReceiving("a request to get inventory for unknown product 999")
                .Given("no inventory exists for product 999")
                .WithRequest(HttpMethod.Get, "/api/inventory/999")
            .WillRespond()
                .WithStatus(HttpStatusCode.NotFound);

        await _pactBuilder.VerifyAsync(async ctx =>
        {
            using var httpClient = new HttpClient { BaseAddress = ctx.MockServerUri };
            var client = new InventoryClient(httpClient);

            var item = await client.GetByProductIdAsync(999);

            Assert.Null(item);
        });
    }

    [Fact]
    public async Task Reserve_Succeeds_WhenSufficientStock()
    {
        _pactBuilder
            .UponReceiving("a request to reserve 5 units of product 1")
                .Given("inventory exists for product 1 with quantity 50")
                .WithRequest(HttpMethod.Post, "/api/inventory/reserve")
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(new { productId = 1, quantity = 5 })
            .WillRespond()
                .WithStatus(HttpStatusCode.OK)
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(new
                {
                    id = Match.Integer(1),
                    productId = 1,
                    quantityOnHand = Match.Integer(45),
                    reorderLevel = Match.Integer(10),
                    warehouseLocation = Match.Type("A-01"),
                    lastRestocked = Match.Type("2027-01-01T00:00:00Z")
                });

        await _pactBuilder.VerifyAsync(async ctx =>
        {
            using var httpClient = new HttpClient { BaseAddress = ctx.MockServerUri };
            var client = new InventoryClient(httpClient);

            await client.ReserveAsync(1, 5);
        });
    }

    [Fact]
    public async Task Reserve_ThrowsInvalidOperationException_WhenInsufficientStock()
    {
        _pactBuilder
            .UponReceiving("a request to reserve 999 units of product 1 exceeding stock")
                .Given("inventory exists for product 1 with quantity 50")
                .WithRequest(HttpMethod.Post, "/api/inventory/reserve")
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(new { productId = 1, quantity = 999 })
            .WillRespond()
                .WithStatus(HttpStatusCode.Conflict)
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(new { error = Match.Type("Insufficient stock for product 1.") });

        await _pactBuilder.VerifyAsync(async ctx =>
        {
            using var httpClient = new HttpClient { BaseAddress = ctx.MockServerUri };
            var client = new InventoryClient(httpClient);

            await Assert.ThrowsAsync<InvalidOperationException>(() => client.ReserveAsync(1, 999));
        });
    }

    [Fact]
    public async Task Release_Succeeds_WhenInventoryExists()
    {
        _pactBuilder
            .UponReceiving("a request to release 5 units of product 1")
                .Given("inventory exists for product 1 with quantity 45")
                .WithRequest(HttpMethod.Post, "/api/inventory/release")
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(new { productId = 1, quantity = 5 })
            .WillRespond()
                .WithStatus(HttpStatusCode.OK)
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(new
                {
                    id = Match.Integer(1),
                    productId = 1,
                    quantityOnHand = Match.Integer(50),
                    reorderLevel = Match.Integer(10),
                    warehouseLocation = Match.Type("A-01"),
                    lastRestocked = Match.Type("2027-01-01T00:00:00Z")
                });

        await _pactBuilder.VerifyAsync(async ctx =>
        {
            using var httpClient = new HttpClient { BaseAddress = ctx.MockServerUri };
            var client = new InventoryClient(httpClient);

            await client.ReleaseAsync(1, 5);
        });
    }
}
