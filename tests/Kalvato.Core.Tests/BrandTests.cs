using System.Text.RegularExpressions;
using Kalvato.Look;

namespace Kalvato.Core.Tests;

public partial class BrandTests
{
    [Theory]
    [InlineData("#0f766e")]
    [InlineData("#ffdd00")]
    [InlineData("#000")]
    [InlineData("#ffffff")]
    [InlineData("7c3aed")]
    public void Any_brand_color_gives_readable_text(string color)
    {
        var shades = Hex().Matches(BrandColors.Css(color)!).Select(match => BrandColors.Parse(match.Value)!.Value).ToList();

        Assert.Equal(4, shades.Count);
        Assert.True(BrandColors.Contrast(shades[0], (255, 255, 255)) >= 4.5, "links on white");
        Assert.True(BrandColors.Contrast(shades[1], (19, 19, 23)) >= 4.5, "links on dark");
        Assert.True(BrandColors.Contrast(shades[2], (255, 255, 255)) >= 4.5, "white text on buttons");
    }

    [Theory]
    [InlineData("red")]
    [InlineData("#12")]
    [InlineData("#0f766e;}body{display:none")]
    public void Anything_else_is_refused(string color) => Assert.Null(BrandColors.Css(color));

    [GeneratedRegex("#[0-9a-f]{6}")]
    private static partial Regex Hex();
}
