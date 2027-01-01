using Microsoft.EntityFrameworkCore;
using OrderManager.Api.Models;

namespace OrderManager.Api.Data;

public static class SeedData
{
    public static void Initialize(AppDbContext context)
    {
        context.Database.EnsureCreated();
        DropLegacyProductsForeignKeyIfPresent(context);

        if (context.Customers.Any()) return;

        var customers = new[]
        {
            new Customer { Name = "Acme Corp", Email = "orders@acme.com", Phone = "555-0100", Address = "123 Main St", City = "Springfield", State = "IL", ZipCode = "62701" },
            new Customer { Name = "Globex Inc", Email = "purchasing@globex.com", Phone = "555-0200", Address = "456 Oak Ave", City = "Shelbyville", State = "IL", ZipCode = "62565" },
            new Customer { Name = "Initech LLC", Email = "supplies@initech.com", Phone = "555-0300", Address = "789 Pine Rd", City = "Capital City", State = "IL", ZipCode = "62702" },
        };
        context.Customers.AddRange(customers);
        context.SaveChanges();
    }

    private static void DropLegacyProductsForeignKeyIfPresent(AppDbContext context)
    {
        if (!context.Database.IsSqlite())
            return;

        var connection = context.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose)
            connection.Open();

        try
        {
            var hasProductsFk = false;
            using (var checkCmd = connection.CreateCommand())
            {
                checkCmd.CommandText = "PRAGMA foreign_key_list('OrderItems');";
                using var reader = checkCmd.ExecuteReader();
                while (reader.Read())
                {
                    if (string.Equals(reader.GetString(2), "Products", StringComparison.OrdinalIgnoreCase))
                    {
                        hasProductsFk = true;
                        break;
                    }
                }
            }

            if (!hasProductsFk)
                return;

            using var fkOffCmd = connection.CreateCommand();
            fkOffCmd.CommandText = "PRAGMA foreign_keys = OFF;";
            fkOffCmd.ExecuteNonQuery();

            try
            {
                using var tx = connection.BeginTransaction();
                using var migrateCmd = connection.CreateCommand();
                migrateCmd.Transaction = tx;
                migrateCmd.CommandText = """
                    CREATE TABLE "OrderItems_new" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_OrderItems" PRIMARY KEY AUTOINCREMENT,
                        "OrderId" INTEGER NOT NULL,
                        "ProductId" INTEGER NOT NULL,
                        "Quantity" INTEGER NOT NULL,
                        "UnitPrice" decimal(18,2) NOT NULL,
                        CONSTRAINT "FK_OrderItems_Orders_OrderId" FOREIGN KEY ("OrderId") REFERENCES "Orders" ("Id") ON DELETE CASCADE
                    );
                    INSERT INTO "OrderItems_new" ("Id", "OrderId", "ProductId", "Quantity", "UnitPrice")
                    SELECT "Id", "OrderId", "ProductId", "Quantity", "UnitPrice" FROM "OrderItems";
                    DROP TABLE "OrderItems";
                    ALTER TABLE "OrderItems_new" RENAME TO "OrderItems";
                    CREATE INDEX "IX_OrderItems_OrderId" ON "OrderItems" ("OrderId");
                    DROP TABLE IF EXISTS "Products";
                    """;
                migrateCmd.ExecuteNonQuery();
                tx.Commit();
            }
            finally
            {
                using var fkOnCmd = connection.CreateCommand();
                fkOnCmd.CommandText = "PRAGMA foreign_keys = ON;";
                fkOnCmd.ExecuteNonQuery();
            }
        }
        finally
        {
            if (shouldClose)
                connection.Close();
        }
    }
}
