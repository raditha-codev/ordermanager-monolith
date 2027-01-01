using Microsoft.EntityFrameworkCore;
using Moq;
using OrderManager.Api.Clients;
using OrderManager.Api.Data;
using OrderManager.Api.Services;
using Xunit;

namespace OrderManager.Api.Tests;

public class OrderServiceTests
{
    private AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        var context = new AppDbContext(options);
        SeedData.Initialize(context);
        return context;
    }

    private static Mock<IProductClient> CreateDefaultProductClient()
    {
        var productClient = new Mock<IProductClient>();
        productClient
            .Setup(c => c.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProductDto(1, "Widget A", "Standard widget", "Widgets", 9.99m, "WGT-001", DateTime.UtcNow));
        productClient
            .Setup(c => c.GetByIdAsync(2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProductDto(2, "Widget B", "Premium widget", "Widgets", 19.99m, "WGT-002", DateTime.UtcNow));
        return productClient;
    }

    [Fact]
    public async Task GetAllOrders_ReturnsEmptyList_WhenNoOrders()
    {
        using var context = CreateContext();
        var inventoryClient = new Mock<IInventoryClient>();
        var productClient = CreateDefaultProductClient();
        var service = new OrderService(context, inventoryClient.Object, productClient.Object);

        var orders = await service.GetAllOrdersAsync();

        Assert.Empty(orders);
    }

    [Fact]
    public async Task CreateOrder_FetchesProductAndReservesInventoryBeforeSavingOrder()
    {
        using var context = CreateContext();
        var customer = await context.Customers.FirstAsync();

        var events = new List<string>();
        var productClient = new Mock<IProductClient>();
        productClient
            .Setup(c => c.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                Assert.Empty(context.Orders.ToList());
                events.Add("fetch-product");
            })
            .ReturnsAsync(new ProductDto(1, "Widget A", "Standard widget", "Widgets", 9.99m, "WGT-001", DateTime.UtcNow));

        var inventoryClient = new Mock<IInventoryClient>();
        inventoryClient
            .Setup(c => c.ReserveAsync(1, 5, It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                Assert.Empty(context.Orders.ToList());
                events.Add("reserve");
            })
            .Returns(Task.CompletedTask);

        var service = new OrderService(context, inventoryClient.Object, productClient.Object);
        var order = await service.CreateOrderAsync(customer.Id, new List<(int, int)> { (1, 5) });
        events.Add("saved");

        Assert.Equal(new[] { "fetch-product", "reserve", "saved" }, events);
        Assert.Equal(1, await context.Orders.CountAsync());
        Assert.Equal(9.99m * 5, order.TotalAmount);
        productClient.Verify(c => c.GetByIdAsync(1, It.IsAny<CancellationToken>()), Times.Once);
        inventoryClient.Verify(c => c.ReserveAsync(1, 5, It.IsAny<CancellationToken>()), Times.Once);
        inventoryClient.Verify(c => c.ReleaseAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrder_ThrowsArgumentException_WhenProductNotFound_WithoutReservingInventory()
    {
        using var context = CreateContext();
        var customer = await context.Customers.FirstAsync();

        var productClient = new Mock<IProductClient>();
        productClient
            .Setup(c => c.GetByIdAsync(999, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProductDto?)null);

        var inventoryClient = new Mock<IInventoryClient>();
        var service = new OrderService(context, inventoryClient.Object, productClient.Object);

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CreateOrderAsync(customer.Id, new List<(int, int)> { (999, 2) }));

        Assert.Empty(await context.Orders.ToListAsync());
        inventoryClient.Verify(c => c.ReserveAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrder_ThrowsOnInsufficientStock()
    {
        using var context = CreateContext();
        var customer = await context.Customers.FirstAsync();
        var productClient = CreateDefaultProductClient();

        var inventoryClient = new Mock<IInventoryClient>();
        inventoryClient
            .Setup(c => c.ReserveAsync(1, 99999, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Insufficient stock for product 1"));

        var service = new OrderService(context, inventoryClient.Object, productClient.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateOrderAsync(customer.Id, new List<(int, int)> { (1, 99999) }));

        Assert.Empty(await context.Orders.ToListAsync());
        inventoryClient.Verify(c => c.ReleaseAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrder_ReleasesReservedInventory_WhenSecondItemReservationFails()
    {
        using var context = CreateContext();
        var customer = await context.Customers.FirstAsync();
        var productClient = CreateDefaultProductClient();

        var inventoryClient = new Mock<IInventoryClient>();
        inventoryClient
            .Setup(c => c.ReserveAsync(1, 3, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        inventoryClient
            .Setup(c => c.ReserveAsync(2, 999, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Insufficient stock for product 2"));
        inventoryClient
            .Setup(c => c.ReleaseAsync(1, 3, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new OrderService(context, inventoryClient.Object, productClient.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateOrderAsync(
                customer.Id,
                new List<(int, int)> { (1, 3), (2, 999) }));

        Assert.Empty(await context.Orders.ToListAsync());
        inventoryClient.Verify(c => c.ReleaseAsync(1, 3, It.IsAny<CancellationToken>()), Times.Once);
        inventoryClient.Verify(c => c.ReleaseAsync(2, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrder_ReleasesReservedInventory_WhenOrderSaveFails()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        using var context = new FailingSaveAppDbContext(options);
        SeedData.Initialize(context);
        context.FailNextSave = true;

        var customer = await context.Customers.FirstAsync();
        var productClient = CreateDefaultProductClient();

        var inventoryClient = new Mock<IInventoryClient>();
        inventoryClient
            .Setup(c => c.ReserveAsync(1, 2, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        inventoryClient
            .Setup(c => c.ReleaseAsync(1, 2, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new OrderService(context, inventoryClient.Object, productClient.Object);

        await Assert.ThrowsAsync<DbUpdateException>(
            () => service.CreateOrderAsync(customer.Id, new List<(int, int)> { (1, 2) }));

        inventoryClient.Verify(c => c.ReserveAsync(1, 2, It.IsAny<CancellationToken>()), Times.Once);
        inventoryClient.Verify(c => c.ReleaseAsync(1, 2, It.IsAny<CancellationToken>()), Times.Once);
    }

    private sealed class FailingSaveAppDbContext : AppDbContext
    {
        public bool FailNextSave { get; set; }

        public FailingSaveAppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new DbUpdateException("Simulated database write failure");
            }

            return base.SaveChangesAsync(cancellationToken);
        }
    }
}
