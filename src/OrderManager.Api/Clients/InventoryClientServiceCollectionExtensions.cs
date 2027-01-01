using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace OrderManager.Api.Clients;

public sealed class InventoryClientResilienceOptions
{
    public int MaxRetryAttempts { get; set; } = 3;
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(200);
    public bool UseJitter { get; set; } = true;
    public double CircuitBreakerFailureRatio { get; set; } = 0.5;
    public int CircuitBreakerMinimumThroughput { get; set; } = 5;
    public TimeSpan CircuitBreakerSamplingDuration { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan CircuitBreakerBreakDuration { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan TotalRequestTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

public static class InventoryClientServiceCollectionExtensions
{
    public static IHttpClientBuilder AddInventoryClient(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<InventoryClientResilienceOptions>? configureResilience = null)
    {
        var resilienceOptions = new InventoryClientResilienceOptions();
        configuration.GetSection("Services:InventoryResilience").Bind(resilienceOptions);
        configureResilience?.Invoke(resilienceOptions);

        var builder = services.AddHttpClient<IInventoryClient, InventoryClient>(client =>
        {
            var inventoryBaseUrl = configuration["Services:Inventory"] ?? "http://inventory-service";
            client.BaseAddress = new Uri(inventoryBaseUrl);
        });

        builder.AddStandardResilienceHandler(options =>
        {
            options.Retry.MaxRetryAttempts = resilienceOptions.MaxRetryAttempts;
            options.Retry.Delay = resilienceOptions.RetryBaseDelay;
            options.Retry.BackoffType = DelayBackoffType.Exponential;
            options.Retry.UseJitter = resilienceOptions.UseJitter;
            options.Retry.ShouldHandle = args => ValueTask.FromResult(
                HttpClientResiliencePredicates.IsTransient(args.Outcome));

            options.CircuitBreaker.FailureRatio = resilienceOptions.CircuitBreakerFailureRatio;
            options.CircuitBreaker.MinimumThroughput = resilienceOptions.CircuitBreakerMinimumThroughput;
            options.CircuitBreaker.SamplingDuration = resilienceOptions.CircuitBreakerSamplingDuration;
            options.CircuitBreaker.BreakDuration = resilienceOptions.CircuitBreakerBreakDuration;
            options.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(
                HttpClientResiliencePredicates.IsTransient(args.Outcome));

            options.AttemptTimeout.Timeout = resilienceOptions.AttemptTimeout;
            options.TotalRequestTimeout.Timeout = resilienceOptions.TotalRequestTimeout;
        });

        return builder;
    }
}
