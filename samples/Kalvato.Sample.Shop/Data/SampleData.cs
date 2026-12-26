using Microsoft.EntityFrameworkCore;

namespace Kalvato.Sample.Shop.Data;

/// <summary>Fills an empty shop. The same numbers come out every time, only the days move along, so that the last weeks are never empty.</summary>
public static class SampleData
{
    /// <summary>The moment that new sample data ends: the last time it was nine in the morning, UTC. So no order lies in the future.</summary>
    public static DateTime LastDay => DateTime.UtcNow.AddHours(-9).Date.AddHours(9);

    /// <summary>Fills the shop if it is empty. The data ends at <paramref name="until"/>, or at <see cref="LastDay"/>.</summary>
    public static async Task FillAsync(ShopDb db, int orders = 600, DateTime? until = null, CancellationToken cancellationToken = default)
    {
        var lastDay = until ?? LastDay;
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
                CreatedAt = lastDay.AddDays(-400 + (index * 4)),
            };
        }).ToList();

        var home = new Category { Name = "Home" };
        var office = new Category { Name = "Office" };
        Category[] categories =
        [
            home, office, new() { Name = "Lighting", Parent = home, Position = 1 }, new() { Name = "Kitchen", Parent = home, Position = 2 },
            new() { Name = "Desks", Parent = office, Position = 1 }, new() { Name = "Chairs", Parent = office, Position = 2 },
        ];
        (home.Position, office.Position) = (1, 2);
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
            var placed = lastDay.AddHours(-(orders - index) * 14);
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

        string[] makers = ["Northwood Joinery", "Copper and Clay", "Bright Lamps", "Sitwell Chairs", "Harbor Textiles", "Table Mountain Tools", "Lumen Works", "Fjord Furniture"];
        string[] cities = ["Cape Town", "Oslo", "Berlin", "Porto"];
        db.AddRange(makers.Select((name, index) => new Supplier
        {
            Name = name,
            Email = $"orders@{name.ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal)}.example",
            Phone = $"+27 21 555 01{index:00}",
            Website = $"https://{name.ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal)}.example",
            TaxNumber = $"ZA-{4100 + (index * 37)}-{10 + index}",
            City = cities[index % cities.Length],
            Rating = index == 5 ? null : 2 + (index * 3 % 4),
            OnTime = 58 + (index * 17 % 42),
            Channels = index % 2 == 0 ? "email,phone" : "portal",
            DeliveryDays = index % 3 == 0 ? "monday,thursday" : "tuesday,wednesday,friday",
            ReviewMonth = new DateOnly(lastDay.Year + 1, 1 + (index % 6), 1),
            ContractFrom = new DateOnly(lastDay.Year - 1, 1 + index, 1),
            ContractTo = new DateOnly(lastDay.Year + 1, 1 + index, 1).AddDays(-1),
            LastOrderAt = lastDay.AddHours(-(5 + (index * index * 31))),
            Page = """[{"type":"text","values":{"Title":"Who we are","Body":"<p>A family workshop that delivers to shops <strong>every week</strong>.</p>"}},{"type":"quote","values":{"Text":"Good wood needs time.","Name":"The founder"}}]""",
            Contacts = [new() { Name = "Sales desk", Position = 1, Email = $"sales{index}@example.com" }, new() { Name = "Accounts", Position = 2 }],
        }));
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
