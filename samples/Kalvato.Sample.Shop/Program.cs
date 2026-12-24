var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKalvato();

var app = builder.Build();
app.MapGet("/", () => Results.Redirect("/admin"));
app.MapKalvato("/admin");
app.Run();
