using System.ComponentModel.DataAnnotations;
using Kalvato.Resources;

namespace Kalvato.Sample.Shop.Admin;

/// <summary>What the shop can change without a developer. The values below count until somebody saves the page.</summary>
public sealed class ShopSettings
{
    [Required, MaxLength(100)]
    public string ShopName { get; set; } = "Northwind Living";

    [Required, EmailAddress]
    public string SupportEmail { get; set; } = "help@northwind.example";

    [Range(0, 10_000)]
    public decimal FreeDeliveryFrom { get; set; } = 150;

    public bool AcceptOrders { get; set; } = true;

    public string? Logo { get; set; }

    [MaxLength(300)]
    public string? BannerText { get; set; }

    public Tone BannerTone { get; set; } = Tone.Info;

    /// <summary>Sets up the page and the message that it controls.</summary>
    public static void Configure(PanelBuilder panel)
    {
        panel.AddSettings<ShopSettings>("Shop settings", s => s.Menu("Settings", 10).Form(f => f
            .Section("Shop", s => s.Field(x => x.ShopName).Field(x => x.SupportEmail).Field(x => x.Logo).Image())
            .Section("Orders", s => s.Field(x => x.AcceptOrders).Field(x => x.FreeDeliveryFrom).Money("USD"))
            .Section("Message at the top of every page", s => s.Field(x => x.BannerText).LongText().Field(x => x.BannerTone).Buttons())));

        panel.ShowBanner(async context =>
        {
            var settings = await context.Get<IKalvatoSettings>().GetAsync<ShopSettings>(cancellationToken: context.CancellationToken);
            return settings.BannerText is { Length: > 0 } text ? new Banner(text, settings.BannerTone) : null;
        });
    }
}
