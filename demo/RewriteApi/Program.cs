// RewriteApi: the "new" service in the ShadowDiff demo. It is a copy of LegacyApi (kept standalone,
// no shared project) with EXACTLY 3 deliberate bugs, each marked "// DELIBERATE BUG n". The proxy
// mirrors GETs here and reports where the responses drift from LegacyApi. The meta block is fresh
// per call in both services on purpose (noise that the proxy's default ignore rules filter out).

var builder = WebApplication.CreateBuilder(args);

// Default port 8082 (appsettings "DefaultUrls"), unless ASPNETCORE_URLS / --urls / ASPNETCORE_HTTP_PORTS is set.
if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(builder.Configuration["http_ports"]))
{
    builder.WebHost.UseUrls(builder.Configuration["DefaultUrls"] ?? "http://localhost:8082");
}

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapGet("/orders/{id:int}", (int id) =>
{
    if (id < 1)
    {
        return Results.NotFound();
    }

    var items = OrderData.ItemsFor(id);
    // DELIBERATE BUG 1: the total is rounded to a whole number (42.75 -> 43). Shows as ValueMismatch at $.total.
    var total = Math.Round(items.Sum(i => i.UnitPrice * i.Quantity), MidpointRounding.AwayFromZero);

    // DELIBERATE BUG 2: "no coupon" is returned as "" instead of null. Shows as NullMismatch at $.couponCode.
    return Results.Ok(new Order(id, total, "USD", CouponCode: "", items, Meta.Fresh()));
});

// A bare JSON array, so the order-insensitive rule for this response is the root path "$".
// DELIBERATE BUG 3: users come back in reverse order. With no order-insensitive rule (the demo default)
// this shows as ValueMismatch diffs per element field ($[0].id, $[0].name, ...); adding "$" to OrderInsensitiveArrayPaths hides it.
app.MapGet("/users", () => Results.Ok(OrderData.Users.Reverse().ToList()));

app.Run();

internal static class OrderData
{
    public static readonly IReadOnlyList<User> Users =
    [
        new(1, "Ada Lovelace", "ada@example.com"),
        new(2, "Alan Turing", "alan@example.com"),
        new(3, "Grace Hopper", "grace@example.com"),
        new(4, "Edsger Dijkstra", "edsger@example.com"),
        new(5, "Barbara Liskov", "barbara@example.com"),
    ];

    // Quantities vary with the id. The gadget quantity is always odd (1 or 3), so its line ends in .75 or .25
    // and the total keeps cents for every id (42.75 for id 1).
    public static IReadOnlyList<OrderItem> ItemsFor(int id) =>
    [
        new("WIDGET", "Widget", Quantity: 1 + (id % 3), UnitPrice: 12.50m),
        new("GADGET", "Gadget", Quantity: 1 + (2 * (id / 2 % 2)), UnitPrice: 17.75m),
    ];
}

internal sealed record Order(int Id, decimal Total, string Currency, string? CouponCode, IReadOnlyList<OrderItem> Items, Meta Meta);

internal sealed record OrderItem(string Sku, string Name, int Quantity, decimal UnitPrice);

internal sealed record User(int Id, string Name, string Email);

internal sealed record Meta(DateTimeOffset Timestamp, string RequestId)
{
    public static Meta Fresh() => new(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"));
}

/// <summary>Entry point; public partial for in-process test hosts.</summary>
public partial class Program;
