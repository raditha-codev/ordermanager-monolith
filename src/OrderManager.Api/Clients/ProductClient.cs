using System.Net;
using System.Net.Http.Json;

namespace OrderManager.Api.Clients;

public class ProductClient : IProductClient
{
    private readonly HttpClient _httpClient;

    public ProductClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<ProductDto?> GetByIdAsync(int productId, CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync($"/api/products/{productId}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ProductDto>(cancellationToken: ct);
    }

    public async Task<List<ProductDto>> GetAllAsync(CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync("/api/products", ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ProductDto>>(cancellationToken: ct)
            ?? new List<ProductDto>();
    }
}
