using Kalvato.Sample.Shop;

// With Demo=true, every visitor gets a shop of their own. Demo.cs explains how.
if (new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build().GetValue<bool>("Demo"))
{
    await Demo.RunAsync(args);
}
else
{
    await using var app = await ShopApp.CreateAsync(WebApplication.CreateBuilder(args));
    await app.RunAsync();
}
