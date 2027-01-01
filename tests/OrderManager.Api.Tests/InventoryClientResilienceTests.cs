using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OrderManager.Api.Clients;
using Polly.CircuitBreaker;
using Xunit;

namespace OrderManager.Api.Tests;

public class InventoryClientResilienceTests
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

    private static (IInventoryClient Client, StubHttpMessageHandler Handler) BuildClient(
        Func<HttpRequestMessage, int, HttpResponseMessage> responder,
        Action<InventoryClientResilienceOptions>? configureResilience = null)
    {
        var handler = new StubHttpMessageHandler(responder);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Services:Inventory"] = "http://inventory-service.test"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInventoryClient(configuration, options =>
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
        return (provider.GetRequiredService<IInventoryClient>(), handler);
    }

    [Fact]
    public async Task GetByProductId_RetriesTransientFailures_AndSucceeds()
    {
        var (client, handler) = BuildClient((_, attempt) =>
        {
            if (attempt <= 2)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new InventoryItemDto(1, 1, 50, 10, "A-01", DateTime.UtcNow))
            };
        });

        var item = await client.GetByProductIdAsync(1);

        Assert.NotNull(item);
        Assert.Equal(50, item.QuantityOnHand);
        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task Reserve_DoesNotRetry_OnConflict409()
    {
        var (client, handler) = BuildClient((_, _) =>
            new HttpResponseMessage(HttpStatusCode.Conflict));

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ReserveAsync(1, 999));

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
                Content = JsonContent.Create(new InventoryItemDto(1, 1, 42, 10, "A-01", DateTime.UtcNow))
            };
        }, options =>
        {
            options.MaxRetryAttempts = 1;
            options.CircuitBreakerMinimumThroughput = 2;
            options.CircuitBreakerBreakDuration = TimeSpan.FromMilliseconds(550);
        });

        // First call exhausts initial attempt + 1 retry = 2 failures, meeting MinimumThroughput = 2 and tripping the circuit.
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetByProductIdAsync(1));
        var callsWhenOpened = handler.CallCount;
        Assert.Equal(2, callsWhenOpened);

        // Next call should fail fast with BrokenCircuitException without invoking the downstream handler.
        await Assert.ThrowsAsync<BrokenCircuitException>(() => client.GetByProductIdAsync(1));
        Assert.Equal(callsWhenOpened, handler.CallCount);

        // After BreakDuration elapses, circuit transitions to half-open and succeeds when downstream recovers.
        failDownstream = false;
        await Task.Delay(650);

        var recovered = await client.GetByProductIdAsync(1);
        Assert.NotNull(recovered);
        Assert.Equal(42, recovered.QuantityOnHand);
        Assert.Equal(callsWhenOpened + 1, handler.CallCount);
    }
}
