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

    [Fact]
    public async Task GetAllOrders_ReturnsEmptyList_WhenNoOrders()
    {
        using var context = CreateContext();
        var inventoryClient = new Mock<IInventoryClient>();
        var service = new OrderService(context, inventoryClient.Object);

        var orders = await service.GetAllOrdersAsync();

        Assert.Empty(orders);
    }

    [Fact]
    public async Task CreateOrder_ReservesInventoryBeforeSavingOrder()
    {
        using var context = CreateContext();
        var product = await context.Products.FirstAsync();
        var customer = await context.Customers.FirstAsync();

        var events = new List<string>();
        var inventoryClient = new Mock<IInventoryClient>();
        inventoryClient
            .Setup(c => c.ReserveAsync(product.Id, 5, It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                Assert.Empty(context.Orders.ToList());
                events.Add("reserve");
            })
            .Returns(Task.CompletedTask);

        var service = new OrderService(context, inventoryClient.Object);
        var order = await service.CreateOrderAsync(customer.Id, new List<(int, int)> { (product.Id, 5) });
        events.Add("saved");

        Assert.Equal(new[] { "reserve", "saved" }, events);
        Assert.Equal(1, await context.Orders.CountAsync());
        Assert.Equal(product.Price * 5, order.TotalAmount);
        inventoryClient.Verify(c => c.ReserveAsync(product.Id, 5, It.IsAny<CancellationToken>()), Times.Once);
        inventoryClient.Verify(c => c.ReleaseAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrder_ThrowsOnInsufficientStock()
    {
        using var context = CreateContext();
        var product = await context.Products.FirstAsync();
        var customer = await context.Customers.FirstAsync();

        var inventoryClient = new Mock<IInventoryClient>();
        inventoryClient
            .Setup(c => c.ReserveAsync(product.Id, 99999, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"Insufficient stock for product {product.Id}"));

        var service = new OrderService(context, inventoryClient.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateOrderAsync(customer.Id, new List<(int, int)> { (product.Id, 99999) }));

        Assert.Empty(await context.Orders.ToListAsync());
        inventoryClient.Verify(c => c.ReleaseAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrder_ReleasesReservedInventory_WhenSecondItemReservationFails()
    {
        using var context = CreateContext();
        var products = await context.Products.Take(2).ToListAsync();
        var customer = await context.Customers.FirstAsync();

        var inventoryClient = new Mock<IInventoryClient>();
        inventoryClient
            .Setup(c => c.ReserveAsync(products[0].Id, 3, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        inventoryClient
            .Setup(c => c.ReserveAsync(products[1].Id, 999, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"Insufficient stock for product {products[1].Id}"));
        inventoryClient
            .Setup(c => c.ReleaseAsync(products[0].Id, 3, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new OrderService(context, inventoryClient.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateOrderAsync(
                customer.Id,
                new List<(int, int)> { (products[0].Id, 3), (products[1].Id, 999) }));

        Assert.Empty(await context.Orders.ToListAsync());
        inventoryClient.Verify(c => c.ReleaseAsync(products[0].Id, 3, It.IsAny<CancellationToken>()), Times.Once);
        inventoryClient.Verify(c => c.ReleaseAsync(products[1].Id, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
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

        var product = await context.Products.FirstAsync();
        var customer = await context.Customers.FirstAsync();

        var inventoryClient = new Mock<IInventoryClient>();
        inventoryClient
            .Setup(c => c.ReserveAsync(product.Id, 2, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        inventoryClient
            .Setup(c => c.ReleaseAsync(product.Id, 2, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new OrderService(context, inventoryClient.Object);

        await Assert.ThrowsAsync<DbUpdateException>(
            () => service.CreateOrderAsync(customer.Id, new List<(int, int)> { (product.Id, 2) }));

        inventoryClient.Verify(c => c.ReserveAsync(product.Id, 2, It.IsAny<CancellationToken>()), Times.Once);
        inventoryClient.Verify(c => c.ReleaseAsync(product.Id, 2, It.IsAny<CancellationToken>()), Times.Once);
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
