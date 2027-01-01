using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OrderManager.Api.Clients;
using OrderManager.Api.Data;
using OrderManager.Api.Models;

namespace OrderManager.Api.Services;

public class OrderService
{
    private readonly AppDbContext _context;
    private readonly IInventoryClient _inventoryClient;
    private readonly IProductClient _productClient;
    private readonly ILogger<OrderService> _logger;

    public OrderService(
        AppDbContext context,
        IInventoryClient inventoryClient,
        IProductClient productClient,
        ILogger<OrderService>? logger = null)
    {
        _context = context;
        _inventoryClient = inventoryClient;
        _productClient = productClient;
        _logger = logger ?? NullLogger<OrderService>.Instance;
    }

    public async Task<List<Order>> GetAllOrdersAsync()
    {
        return await _context.Orders
            .Include(o => o.Customer)
            .Include(o => o.Items)
            .OrderByDescending(o => o.OrderDate)
            .ToListAsync();
    }

    public async Task<Order?> GetOrderByIdAsync(int id)
    {
        return await _context.Orders
            .Include(o => o.Customer)
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == id);
    }

    public async Task<Order> CreateOrderAsync(int customerId, List<(int ProductId, int Quantity)> items)
    {
        var customer = await _context.Customers.FindAsync(customerId)
            ?? throw new ArgumentException($"Customer {customerId} not found");

        var resolvedItems = new List<(ProductDto Product, int Quantity)>(items.Count);
        foreach (var (productId, quantity) in items)
        {
            var product = await _productClient.GetByIdAsync(productId)
                ?? throw new ArgumentException($"Product {productId} not found");
            resolvedItems.Add((product, quantity));
        }

        var order = new Order
        {
            CustomerId = customerId,
            ShippingAddress = $"{customer.Address}, {customer.City}, {customer.State} {customer.ZipCode}"
        };

        var reserved = new List<(int ProductId, int Quantity)>();
        try
        {
            foreach (var (product, quantity) in resolvedItems)
            {
                await _inventoryClient.ReserveAsync(product.Id, quantity);
                reserved.Add((product.Id, quantity));

                order.Items.Add(new OrderItem
                {
                    ProductId = product.Id,
                    Quantity = quantity,
                    UnitPrice = product.Price
                });
            }

            order.TotalAmount = order.Items.Sum(i => i.Quantity * i.UnitPrice);
            _context.Orders.Add(order);
            await _context.SaveChangesAsync();
            return order;
        }
        catch
        {
            foreach (var (productId, quantity) in reserved)
            {
                try
                {
                    await _inventoryClient.ReleaseAsync(productId, quantity);
                }
                catch (Exception releaseEx)
                {
                    _logger.LogError(
                        releaseEx,
                        "Failed to compensate inventory reservation for product {ProductId} (quantity {Quantity})",
                        productId,
                        quantity);
                }
            }

            throw;
        }
    }

    public async Task<Order> UpdateOrderStatusAsync(int orderId, string status)
    {
        var order = await _context.Orders.FindAsync(orderId)
            ?? throw new ArgumentException($"Order {orderId} not found");
        order.Status = status;
        await _context.SaveChangesAsync();
        return order;
    }
}
