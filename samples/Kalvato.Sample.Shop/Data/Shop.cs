using System.ComponentModel.DataAnnotations;
using Kalvato.Resources;

namespace Kalvato.Sample.Shop.Data;

public enum OrderStatus
{
    [Choice(Tone = Tone.Warning, Icon = "clock")]
    Pending,

    [Choice(Tone = Tone.Info, Icon = "credit-card")]
    Paid,

    [Choice(Tone = Tone.Primary, Icon = "truck")]
    Shipped,

    [Choice(Tone = Tone.Success, Icon = "check")]
    Delivered,

    [Choice(Tone = Tone.Danger, Icon = "x")]
    Cancelled,
}

public class Customer
{
    public int Id { get; set; }

    [Required, MaxLength(120)]
    public string Name { get; set; } = "";

    [Required, MaxLength(200), EmailAddress]
    public string Email { get; set; } = "";

    [MaxLength(60)]
    public string? Country { get; set; }

    [Range(0, 1_000_000)]
    public decimal? CreditLimit { get; set; }

    public bool IsActive { get; set; } = true;

    public DateOnly? BirthDate { get; set; }

    public DateTime CreatedAt { get; set; }

    public List<Order> Orders { get; set; } = [];
}

public class Category
{
    public int Id { get; set; }

    [Required, MaxLength(80)]
    public string Name { get; set; } = "";

    public int? ParentId { get; set; }

    public Category? Parent { get; set; }

    public List<Category> Children { get; set; } = [];

    public List<Product> Products { get; set; } = [];
}

public class Tag
{
    public int Id { get; set; }

    [Required, MaxLength(40)]
    public string Name { get; set; } = "";

    public List<Product> Products { get; set; } = [];
}

public class Product
{
    public Guid Id { get; set; }

    [Required, MaxLength(120)]
    public string Name { get; set; } = "";

    [Required, MaxLength(20)]
    public string Sku { get; set; } = "";

    [Range(0, 100_000)]
    public decimal Price { get; set; }

    public decimal? CostPrice { get; set; }

    [Range(0, int.MaxValue)]
    public int Stock { get; set; }

    public bool IsPublished { get; set; }

    [MaxLength(9)]
    public string? Color { get; set; }

    [MaxLength(300)]
    public string? Photo { get; set; }

    [MaxLength(4000)]
    public string? Description { get; set; }

    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;

    public List<Tag> Tags { get; set; } = [];
}

public class Order
{
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string Number { get; set; } = "";

    public int CustomerId { get; set; }

    public Customer Customer { get; set; } = null!;

    public OrderStatus Status { get; set; }

    public DateTime PlacedAt { get; set; }

    public DateTime? PaidAt { get; set; }

    public decimal Total { get; set; }

    [MaxLength(2000)]
    public string? Notes { get; set; }

    public DateTime? DeletedAt { get; set; }

    public List<OrderLine> Lines { get; set; } = [];
}

public class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order Order { get; set; } = null!;

    public Guid ProductId { get; set; }

    public Product Product { get; set; } = null!;

    [Range(1, 1000)]
    public int Quantity { get; set; } = 1;

    public decimal UnitPrice { get; set; }
}
