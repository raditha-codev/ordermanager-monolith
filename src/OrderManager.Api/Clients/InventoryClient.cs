using System.Net;
using System.Net.Http.Json;

namespace OrderManager.Api.Clients;

public class InventoryClient : IInventoryClient
{
    private readonly HttpClient _httpClient;

    public InventoryClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<InventoryItemDto?> GetByProductIdAsync(int productId, CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync($"/api/inventory/{productId}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InventoryItemDto>(cancellationToken: ct);
    }

    public async Task ReserveAsync(int productId, int quantity, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync(
            "/api/inventory/reserve",
            new { productId, quantity },
            ct);

        if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"Insufficient stock for product {productId}");

        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException($"No inventory record for product {productId}");

        response.EnsureSuccessStatusCode();
    }

    public async Task ReleaseAsync(int productId, int quantity, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync(
            "/api/inventory/release",
            new { productId, quantity },
            ct);

        response.EnsureSuccessStatusCode();
    }
}
