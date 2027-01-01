namespace OrderManager.Api.Clients;

public record ProductDto(
    int Id,
    string Name,
    string Description,
    string Category,
    decimal Price,
    string Sku,
    DateTime CreatedAt);

public interface IProductClient
{
    Task<ProductDto?> GetByIdAsync(int productId, CancellationToken ct = default);
    Task<List<ProductDto>> GetAllAsync(CancellationToken ct = default);
}
