using Kalvato.Data;

namespace Kalvato.Core.Tests;

public class ValueTests
{
    [Fact]
    public void A_value_comes_back_as_the_type_that_the_code_asks_for()
    {
        Assert.Equal(5, DatabaseValue.As<int>(5L));
        Assert.Equal(5, DatabaseValue.As<int?>(5L));
        Assert.Equal(DayOfWeek.Friday, DatabaseValue.As<DayOfWeek>(5L));
        Assert.Null(DatabaseValue.As<int?>(null));
        Assert.Null(DatabaseValue.As<int?>(long.MaxValue));
        Assert.Equal(5L, DatabaseValue.As<object>(5L));
    }
}
