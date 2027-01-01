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

    [Fact]
    public async Task SeedData_DropsLegacyProductsForeignKey_SoUpgradedSqliteDbAcceptsNewCatalogProducts()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"legacy-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            // Create a legacy monolith SQLite schema containing the old Products table and OrderItems FK -> Products
            using (var setupContext = new AppDbContext(options))
            {
                await setupContext.Database.OpenConnectionAsync();
                await setupContext.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE "Customers" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Customers" PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT NOT NULL,
                        "Email" TEXT NOT NULL,
                        "Phone" TEXT NOT NULL,
                        "Address" TEXT NOT NULL,
                        "City" TEXT NOT NULL,
                        "State" TEXT NOT NULL,
                        "ZipCode" TEXT NOT NULL,
                        "CreatedAt" TEXT NOT NULL
                    );
                    CREATE TABLE "Products" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Products" PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT NOT NULL,
                        "Description" TEXT NOT NULL,
                        "Category" TEXT NOT NULL,
                        "Price" decimal(18,2) NOT NULL,
                        "Sku" TEXT NOT NULL,
                        "CreatedAt" TEXT NOT NULL
                    );
                    CREATE TABLE "Orders" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Orders" PRIMARY KEY AUTOINCREMENT,
                        "CustomerId" INTEGER NOT NULL,
                        "OrderDate" TEXT NOT NULL,
                        "Status" TEXT NOT NULL,
                        "TotalAmount" decimal(18,2) NOT NULL,
                        "ShippingAddress" TEXT NOT NULL,
                        CONSTRAINT "FK_Orders_Customers_CustomerId" FOREIGN KEY ("CustomerId") REFERENCES "Customers" ("Id") ON DELETE CASCADE
                    );
                    CREATE TABLE "OrderItems" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_OrderItems" PRIMARY KEY AUTOINCREMENT,
                        "OrderId" INTEGER NOT NULL,
                        "ProductId" INTEGER NOT NULL,
                        "Quantity" INTEGER NOT NULL,
                        "UnitPrice" decimal(18,2) NOT NULL,
                        CONSTRAINT "FK_OrderItems_Orders_OrderId" FOREIGN KEY ("OrderId") REFERENCES "Orders" ("Id") ON DELETE CASCADE,
                        CONSTRAINT "FK_OrderItems_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE CASCADE
                    );
                    INSERT INTO "Customers" ("Id", "Name", "Email", "Phone", "Address", "City", "State", "ZipCode", "CreatedAt")
                    VALUES (1, 'Acme Corp', 'orders@acme.com', '555-0100', '123 Main St', 'Springfield', 'IL', '62701', '2027-01-01T00:00:00Z');
                    INSERT INTO "Products" ("Id", "Name", "Description", "Category", "Price", "Sku", "CreatedAt")
                    VALUES (1, 'Legacy Widget', 'Unmigrated local product', 'Widgets', 9.99, 'LEG-001', '2027-01-01T00:00:00Z');
                    """);
            }

            using var context = new AppDbContext(options);
            SeedData.Initialize(context);

            var legacyProductCount = context.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM \"Products\"")
                .AsEnumerable()
                .Single();
            Assert.Equal(1, legacyProductCount);

            var productClient = new Mock<IProductClient>();
            productClient
                .Setup(c => c.GetByIdAsync(42, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProductDto(42, "New Catalog Product", "From product-service", "Widgets", 15.00m, "NEW-042", DateTime.UtcNow));

            var inventoryClient = new Mock<IInventoryClient>();
            inventoryClient
                .Setup(c => c.ReserveAsync(42, 2, It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var service = new OrderService(context, inventoryClient.Object, productClient.Object);
            var order = await service.CreateOrderAsync(1, new List<(int, int)> { (42, 2) });

            Assert.Equal(30.00m, order.TotalAmount);
            Assert.Single(order.Items);
            Assert.Equal(42, order.Items.First().ProductId);
        }
        finally
        {
            if (File.Exists(dbPath))
                File.Delete(dbPath);
        }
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
