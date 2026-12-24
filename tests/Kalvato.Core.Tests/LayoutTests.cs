using Kalvato.Forms;
using Xunit;

namespace Kalvato.Core.Tests;

public class LayoutTests
{
    [Fact]
    public void Parts_stay_when_they_hold_a_visible_field_or_only_text()
    {
        static LayoutNode Tab(string title, params LayoutNode[] children) => new() { Kind = LayoutKind.Tab, Title = title, Children = [.. children] };
        static LayoutNode Field(string name) => new() { Kind = LayoutKind.Field, Field = name };
        var text = new LayoutNode { Kind = LayoutKind.Text, Text = "Read this" };
        var layout = new LayoutNode
        {
            Kind = LayoutKind.Tabs,
            Children = [Tab("Open", Field("name"), Field("secret")), Tab("Closed", text, Field("secret")), Tab("Notes", text), Tab("Empty")],
        };

        var seen = layout.Only(new HashSet<string> { "name" });

        Assert.Equal(["Open", "Notes"], seen.Children.Select(tab => tab.Title));
        Assert.Equal(["name"], seen.All.Where(node => node.Field is not null).Select(node => node.Field));
    }
}
