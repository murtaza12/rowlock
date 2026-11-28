# Regenerates the demo from scratch with real dotnet ef (needs the .NET 10 SDK; run dotnet tool restore first):
#   1. Orders.Api migrations, renamed to the parity-test IDs from CLAUDE.md
#   2. collision/: two branches that each add a migration on top of them
#   3. db/NN_*.sql: one idempotent script per migration, used by db/seed.sh
# The hand-written db/dev_temp_index.sql and db/prod_hotfix_status_length.sql are not touched.
$ErrorActionPreference = 'Stop'
$demo = $PSScriptRoot
$proj = "$demo\Orders.Api"

function Model([int]$v, [string]$extra = '') {
    $product  = 'public class Product { public int Id { get; set; } [MaxLength(200)] public string Name { get; set; } = ""; public decimal Price { get; set; } }'
    $customer = 'public class Customer { public int Id { get; set; } [MaxLength(200)] public string Name { get; set; } = ""; [MaxLength(320)] public string Email { get; set; } = ""; }'
    $status   = if ($v -ge 4) { "`n    [MaxLength(20)] public string Status { get; set; } = `"New`";" } else { '' }
    $due      = if ($v -ge 6) { "`n    public DateTime? InvoiceDueDate { get; set; }" } else { '' }
    $priority = if ($extra -eq 'priority') { "`n    public int Priority { get; set; }" } else { '' }
    $order    = "public class Order`n{`n    public int Id { get; set; }`n    public int CustomerId { get; set; }`n    public Customer Customer { get; set; } = null!;`n    public DateTime CreatedAt { get; set; }`n    public decimal Total { get; set; }$status$due$priority`n}"
    $invoice  = 'public class Invoice { public int Id { get; set; } public int OrderId { get; set; } public Order Order { get; set; } = null!; public decimal Amount { get; set; } public DateTime IssuedAt { get; set; } }'
    $refund   = 'public class Refund { public int Id { get; set; } public int OrderId { get; set; } public Order Order { get; set; } = null!; public decimal Amount { get; set; } [MaxLength(500)] public string Reason { get; set; } = ""; }'

    $types = @($product); $sets = @('public DbSet<Product> Products => Set<Product>();')
    if ($v -ge 2) { $types += $customer; $sets += 'public DbSet<Customer> Customers => Set<Customer>();' }
    if ($v -ge 3) { $types += $order;    $sets += 'public DbSet<Order> Orders => Set<Order>();' }
    if ($v -ge 5) { $types += $invoice;  $sets += 'public DbSet<Invoice> Invoices => Set<Invoice>();' }
    if ($extra -eq 'refunds') { $types += $refund; $sets += 'public DbSet<Refund> Refunds => Set<Refund>();' }
    $onModel = if ($extra -eq 'priority') { "`n    protected override void OnModelCreating(ModelBuilder modelBuilder) =>`n        modelBuilder.Entity<Order>().HasIndex(o => o.Status);`n" } else { '' }

    @"
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Orders.Api;

$($types -join "`n`n")

public class AppDbContext : DbContext
{
    $($sets -join "`n    ")

    // Design-time only: dotnet ef migrations add/script don't connect.
    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.UseSqlServer(Environment.GetEnvironmentVariable("ROWLOCK_DEV") ?? "Server=localhost,14330;Database=dev;TrustServerCertificate=True");
$onModel}
"@ | Set-Content -Encoding utf8 "$proj\Model.cs"
}

function Add([string]$name, [string]$id) {
    Push-Location $demo
    dotnet ef migrations add $name --project Orders.Api 2>&1 | Select-String 'error|Done' | Out-Host
    Pop-Location
    $files = Get-ChildItem "$proj\Migrations" -Filter "*_$name*.cs"
    $old = ($files | Where-Object Name -like '*.Designer.cs').Name -replace '\.Designer\.cs$', ''
    foreach ($f in $files) {
        $text = [IO.File]::ReadAllText($f.FullName).Replace("[Migration(""$old"")]", "[Migration(""$id"")]")
        [IO.File]::WriteAllText($f.FullName, $text)
        Rename-Item $f.FullName ($f.Name.Replace($old, $id))
    }
    "$old -> $id"
}

if (Test-Path "$proj\Migrations") { Remove-Item "$proj\Migrations" -Recurse -Force }
Push-Location $demo; dotnet restore Orders.Api 2>&1 | Select-String 'error' | Out-Host; Pop-Location

Model 1; Add 'InitialCreate'     '20261002101500_InitialCreate'
Model 2; Add 'AddCustomers'      '20261018143000_AddCustomers'
Model 3; Add 'AddOrders'         '20261103090000_AddOrders'
Model 4; Add 'AddOrderStatus'    '20261112161500_AddOrderStatus'
Model 5; Add 'AddInvoices'       '20261120110000_AddInvoices'
Model 6; Add 'AddInvoiceDueDate' '20261126094500_AddInvoiceDueDate'

# Two branches that both add a migration on top of main (for pr-check). Each is generated from the v6 model.
$snapshot = [IO.File]::ReadAllText("$proj\Migrations\AppDbContextModelSnapshot.cs")
foreach ($b in @(
        @{ Dir = 'team-order-priority'; Extra = 'priority'; Name = 'AddOrderPriority'; Id = '20261128090000_AddOrderPriority' },
        @{ Dir = 'feature-refunds';     Extra = 'refunds';  Name = 'AddRefunds';       Id = '20261127100000_AddRefunds' })) {
    Model 6 $b.Extra; Add $b.Name $b.Id
    $out = "$demo\collision\$($b.Dir)"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    New-Item -ItemType Directory "$out\Orders.Api\Migrations" | Out-Null
    Copy-Item "$proj\Model.cs" "$out\Orders.Api\"
    Copy-Item "$proj\Migrations\$($b.Id)*.cs", "$proj\Migrations\AppDbContextModelSnapshot.cs" "$out\Orders.Api\Migrations\"
    Remove-Item "$proj\Migrations\$($b.Id)*.cs"
    [IO.File]::WriteAllText("$proj\Migrations\AppDbContextModelSnapshot.cs", $snapshot)
}
Model 6

# 3. One idempotent SQL script per migration.
Push-Location $demo
$ids = (Get-ChildItem "$proj\Migrations" -Filter '*.Designer.cs' | Sort-Object Name).Name -replace '\.Designer\.cs$', ''
$prev = '0'
for ($i = 0; $i -lt $ids.Count; $i++) {
    $out = 'db\{0:D2}_{1}.sql' -f ($i + 1), $ids[$i].Substring(15)
    dotnet ef migrations script $prev $ids[$i] --idempotent --project Orders.Api -o $out 2>&1 | Select-String 'error' | Out-Host
    $prev = $ids[$i]
}
Pop-Location
Get-ChildItem "$proj\Migrations" -Name
