namespace Kalvato.Core.Tests;

public class DependencyTests
{
    [Fact]
    public void Core_does_not_depend_on_the_web_framework_or_a_database()
    {
        var references = typeof(KalvatoVersion).Assembly.GetReferencedAssemblies().Select(name => name.Name!).ToList();

        Assert.Contains("System.Runtime", references);
        string[] forbidden = ["Microsoft.AspNetCore", "Microsoft.EntityFrameworkCore", "Dapper", "Npgsql", "Microsoft.Data.SqlClient"];
        Assert.DoesNotContain(references, name => forbidden.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)));
    }
}
