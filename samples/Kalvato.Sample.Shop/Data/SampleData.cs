using Microsoft.EntityFrameworkCore;

namespace Kalvato.Sample.Shop.Data;

/// <summary>Fills an empty shop. The same numbers come out every time.</summary>
public static class SampleData
{
    /// <summary>The day the sample data ends.</summary>
    public static readonly DateTime LastDay = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

    public static async Task FillAsync(ShopDb db, int orders = 600, CancellationToken cancellationToken = default)
    {
        if (await db.Customers.AnyAsync(cancellationToken))
        {
            return;
        }

        var random = new Random(7);
        string[] first = ["Amara", "Liam", "Sofia", "Noah", "Zanele", "Mateo", "Yuki", "Elena", "Omar", "Freya", "Thabo", "Ines", "Lucas", "Priya", "Jonas", "Leila"];
        string[] last = ["Okafor", "Smith", "Rossi", "Novak", "Dlamini", "Garcia", "Tanaka", "Petrova", "Haddad", "Larsen", "Mokoena", "Costa"];
        string[] countries = ["South Africa", "Germany", "United States", "Japan", "Brazil", "Norway", "Italy"];
        var customers = Enumerable.Range(0, 80).Select(index =>
        {
            var name = $"{first[index % first.Length]} {last[index * 5 % last.Length]}";
            return new Customer
            {
                Name = name,
                Email = $"{name.ToLowerInvariant().Replace(' ', '.')}{index}@example.com",
                Country = index % 11 == 0 ? null : countries[index % countries.Length],
                CreditLimit = index % 4 == 0 ? null : 500 + (index % 10 * 250),
                IsActive = index % 9 != 0,
                BirthDate = new DateOnly(1960 + (index % 45), 1 + (index % 12), 1 + (index % 28)),
                CreatedAt = LastDay.AddDays(-400 + (index * 4)),
            };
        }).ToList();

        var home = new Category { Name = "Home" };
        var office = new Category { Name = "Office" };
        Category[] categories =
        [
            home, office, new() { Name = "Lighting", Parent = home }, new() { Name = "Kitchen", Parent = home },
            new() { Name = "Desks", Parent = office }, new() { Name = "Chairs", Parent = office },
        ];
        Tag[] tags = [new() { Name = "New" }, new() { Name = "Sale" }, new() { Name = "Handmade" }, new() { Name = "Recycled" }];

        string[] styles = ["Oak", "Linen", "Copper", "Slate", "Birch", "Coral", "Indigo", "Sand"];
        string[] things = ["Lamp", "Kettle", "Desk", "Chair", "Mug", "Shelf"];
        string[] colors = ["#b45309", "#e7e5e4", "#c2410c", "#475569", "#d6d3d1", "#f43f5e", "#4f46e5", "#d4a373"];
        var products = Enumerable.Range(0, 48).Select(index => new Product
        {
            Id = new Guid(index + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]),
            Name = $"{styles[index % styles.Length]} {things[index / styles.Length]}",
            Sku = $"{things[index / styles.Length][..3].ToUpperInvariant()}-{index + 100}",
            Price = 12.5m + (index * 7),
            CostPrice = 6m + (index * 3),
            Stock = index * 13 % 60,
            IsPublished = index % 6 != 0,
            Color = colors[index % colors.Length],
            Description = $"A {things[index / styles.Length].ToLowerInvariant()} in {styles[index % styles.Length].ToLowerInvariant()}.",
            Category = categories[2 + (index % 4)],
            Tags = [.. tags.Where((_, tag) => (index + tag) % 3 == 0)],
        }).ToList();

        var list = Enumerable.Range(0, orders).Select(index =>
        {
            var placed = LastDay.AddHours(-(orders - index) * 14);
            var status = index > orders - 40 ? (OrderStatus)(index % 3) : index % 12 == 0 ? OrderStatus.Cancelled : OrderStatus.Delivered;
            var lines = products.OrderBy(_ => random.Next()).Take(1 + random.Next(4))
                .Select(product => new OrderLine { Product = product, Quantity = 1 + random.Next(3), UnitPrice = product.Price }).ToList();
            return new Order
            {
                Number = $"SO-{index + 1001}",
                Customer = customers[random.Next(customers.Count)],
                Status = status,
                PlacedAt = placed,
                PaidAt = status is OrderStatus.Pending or OrderStatus.Cancelled ? null : placed.AddHours(2),
                Notes = index % 7 == 0 ? "Call before delivery." : null,
                Lines = lines,
                Total = lines.Sum(line => line.Quantity * line.UnitPrice),
            };
        }).ToList();

        db.AddRange(customers);
        db.AddRange(categories);
        db.AddRange(tags);
        db.AddRange(products);
        await db.SaveChangesAsync(cancellationToken);
        db.AddRange(list);
        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
    }
}
