namespace OrderManager.Api.Clients;

public record InventoryItemDto(
    int Id,
    int ProductId,
    int QuantityOnHand,
    int ReorderLevel,
    string WarehouseLocation,
    DateTime LastRestocked);

public interface IInventoryClient
{
    Task<InventoryItemDto?> GetByProductIdAsync(int productId, CancellationToken ct = default);
    Task ReserveAsync(int productId, int quantity, CancellationToken ct = default);
    Task ReleaseAsync(int productId, int quantity, CancellationToken ct = default);
}
