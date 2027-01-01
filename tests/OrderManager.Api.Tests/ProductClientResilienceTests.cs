using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OrderManager.Api.Clients;
using Polly.CircuitBreaker;
using Xunit;

namespace OrderManager.Api.Tests;

public class ProductClientResilienceTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _responder;
        public int CallCount { get; private set; }

        public StubHttpMessageHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(_responder(request, CallCount));
        }
    }

    private static (IProductClient Client, StubHttpMessageHandler Handler) BuildClient(
        Func<HttpRequestMessage, int, HttpResponseMessage> responder,
        Action<ProductClientResilienceOptions>? configureResilience = null)
    {
        var handler = new StubHttpMessageHandler(responder);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Services:Products"] = "http://product-service.test"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddProductClient(configuration, options =>
        {
            options.MaxRetryAttempts = 2;
            options.RetryBaseDelay = TimeSpan.FromMilliseconds(10);
            options.UseJitter = false;
            options.CircuitBreakerMinimumThroughput = 3;
            options.CircuitBreakerFailureRatio = 0.5;
            options.CircuitBreakerSamplingDuration = TimeSpan.FromSeconds(10);
            options.CircuitBreakerBreakDuration = TimeSpan.FromMilliseconds(550);
            options.AttemptTimeout = TimeSpan.FromSeconds(2);
            options.TotalRequestTimeout = TimeSpan.FromSeconds(5);
            configureResilience?.Invoke(options);
        }).ConfigurePrimaryHttpMessageHandler(() => handler);

        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IProductClient>(), handler);
    }

    [Fact]
    public async Task GetById_RetriesTransientFailures_AndSucceeds()
    {
        var (client, handler) = BuildClient((_, attempt) =>
        {
            if (attempt <= 2)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ProductDto(1, "Widget A", "Standard widget", "Widgets", 9.99m, "WGT-001", DateTime.UtcNow))
            };
        });

        var product = await client.GetByIdAsync(1);

        Assert.NotNull(product);
        Assert.Equal("WGT-001", product!.Sku);
        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task GetById_DoesNotRetry_OnNotFound404()
    {
        var (client, handler) = BuildClient((_, _) =>
            new HttpResponseMessage(HttpStatusCode.NotFound));

        var product = await client.GetByIdAsync(999);

        Assert.Null(product);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task CircuitBreaker_OpensOnSustainedFailures_AndRecoversAfterBreakDuration()
    {
        var failDownstream = true;
        var (client, handler) = BuildClient((_, _) =>
        {
            if (failDownstream)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ProductDto(1, "Widget A", "Standard widget", "Widgets", 9.99m, "WGT-001", DateTime.UtcNow))
            };
        }, options =>
        {
            options.MaxRetryAttempts = 1;
            options.CircuitBreakerMinimumThroughput = 2;
            options.CircuitBreakerBreakDuration = TimeSpan.FromMilliseconds(550);
        });

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetByIdAsync(1));
        var callsWhenOpened = handler.CallCount;
        Assert.Equal(2, callsWhenOpened);

        await Assert.ThrowsAsync<BrokenCircuitException>(() => client.GetByIdAsync(1));
        Assert.Equal(callsWhenOpened, handler.CallCount);

        failDownstream = false;
        await Task.Delay(650);

        var recovered = await client.GetByIdAsync(1);
        Assert.NotNull(recovered);
        Assert.Equal("Widget A", recovered!.Name);
        Assert.Equal(callsWhenOpened + 1, handler.CallCount);
    }
}
