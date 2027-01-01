using System.Net;
using System.Text.Json;
using OrderManager.Api.Clients;
using PactNet;
using PactNet.Matchers;
using Xunit;

namespace OrderManager.Api.Tests;

public class ProductClientPactTests
{
    private readonly IPactBuilderV4 _pactBuilder;

    public ProductClientPactTests()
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
        _pactBuilder = Pact.V4("OrderManager.Api", "ProductService", config).WithHttpInteractions();
    }

    [Fact]
    public async Task GetById_ReturnsProduct_WhenExists()
    {
        _pactBuilder
            .UponReceiving("a request to get product 1")
                .Given("product 1 exists")
                .WithRequest(HttpMethod.Get, "/api/products/1")
            .WillRespond()
                .WithStatus(HttpStatusCode.OK)
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(new
                {
                    id = 1,
                    name = Match.Type("Widget A"),
                    description = Match.Type("Standard widget"),
                    category = Match.Type("Widgets"),
                    price = Match.Decimal(9.99m),
                    sku = Match.Type("WGT-001"),
                    createdAt = Match.Type("2027-01-01T00:00:00Z")
                });

        await _pactBuilder.VerifyAsync(async ctx =>
        {
            using var httpClient = new HttpClient { BaseAddress = ctx.MockServerUri };
            var client = new ProductClient(httpClient);

            var product = await client.GetByIdAsync(1);

            Assert.NotNull(product);
            Assert.Equal(1, product!.Id);
            Assert.Equal("Widget A", product.Name);
            Assert.Equal(9.99m, product.Price);
        });
    }

    [Fact]
    public async Task GetById_ReturnsNull_WhenNotFound()
    {
        _pactBuilder
            .UponReceiving("a request to get unknown product 999")
                .Given("no product exists with id 999")
                .WithRequest(HttpMethod.Get, "/api/products/999")
            .WillRespond()
                .WithStatus(HttpStatusCode.NotFound);

        await _pactBuilder.VerifyAsync(async ctx =>
        {
            using var httpClient = new HttpClient { BaseAddress = ctx.MockServerUri };
            var client = new ProductClient(httpClient);

            var product = await client.GetByIdAsync(999);

            Assert.Null(product);
        });
    }

    [Fact]
    public async Task GetAll_ReturnsProducts_WhenProductsExist()
    {
        _pactBuilder
            .UponReceiving("a request to get all products")
                .Given("product 1 exists")
                .WithRequest(HttpMethod.Get, "/api/products")
            .WillRespond()
                .WithStatus(HttpStatusCode.OK)
                .WithHeader("Content-Type", "application/json; charset=utf-8")
                .WithJsonBody(Match.MinType(new
                {
                    id = Match.Integer(1),
                    name = Match.Type("Widget A"),
                    description = Match.Type("Standard widget"),
                    category = Match.Type("Widgets"),
                    price = Match.Decimal(9.99m),
                    sku = Match.Type("WGT-001"),
                    createdAt = Match.Type("2027-01-01T00:00:00Z")
                }, 1));

        await _pactBuilder.VerifyAsync(async ctx =>
        {
            using var httpClient = new HttpClient { BaseAddress = ctx.MockServerUri };
            var client = new ProductClient(httpClient);

            var products = await client.GetAllAsync();

            Assert.NotEmpty(products);
            Assert.Equal("Widget A", products[0].Name);
        });
    }
}
