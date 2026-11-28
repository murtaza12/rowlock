using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Orders.Api;

public class Product { public int Id { get; set; } [MaxLength(200)] public string Name { get; set; } = ""; public decimal Price { get; set; } }

public class Customer { public int Id { get; set; } [MaxLength(200)] public string Name { get; set; } = ""; [MaxLength(320)] public string Email { get; set; } = ""; }

public class Order
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public decimal Total { get; set; }
    [MaxLength(20)] public string Status { get; set; } = "New";
    public DateTime? InvoiceDueDate { get; set; }
}

public class Invoice { public int Id { get; set; } public int OrderId { get; set; } public Order Order { get; set; } = null!; public decimal Amount { get; set; } public DateTime IssuedAt { get; set; } }

public class Refund { public int Id { get; set; } public int OrderId { get; set; } public Order Order { get; set; } = null!; public decimal Amount { get; set; } [MaxLength(500)] public string Reason { get; set; } = ""; }

public class AppDbContext : DbContext
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Refund> Refunds => Set<Refund>();

    // Design-time only: dotnet ef migrations add/script don't connect.
    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.UseSqlServer(Environment.GetEnvironmentVariable("ROWLOCK_DEV") ?? "Server=localhost,14330;Database=dev;TrustServerCertificate=True");
}
