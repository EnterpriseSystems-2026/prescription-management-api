using PrescriptionManagement.Api.Authentication;
using PrescriptionManagement.Application.Stock;
using static PrescriptionManagement.Api.Authentication.SessionEndpoints;

namespace PrescriptionManagement.Api.Stock;

internal sealed class StockRoute;

internal static class StockEndpoints
{
    internal static void MapStockRoutes(this WebApplication app)
    {
        const string root = "/api/v1/stores/{storeId}/";
        static WorkspacePolicy Policy(Operation operation) => new(operation, http =>
            Task.FromResult(new AccessTarget([(string)http.Request.RouteValues["storeId"]!])));

        app.MapGet(root + "availability", (HttpContext http) =>
            http.Features.Get<StockRead>()?.Value is { } value
                ? Results.Ok(value.Summary) : Failure(http, 503, "unavailable"))
            .WithMetadata(new StockRoute(), Policy(Operation.Availability))
            .WithName("getAvailability").Produces<StockSummary>();
        app.MapGet(root + "inventory", (HttpContext http) =>
            http.Features.Get<StockRead>()?.Value is { } value
                ? Results.Ok(value) : Failure(http, 503, "unavailable"))
            .WithMetadata(new StockRoute(), Policy(Operation.Inventory))
            .WithName("getInventory").Produces<InventoryView>();
    }
}

internal sealed record StockRead(InventoryView? Value, int Status, string? Error)
{
    internal static StockRead From(StockResult result) => result switch
    {
        StockResult.Success success => new(success.Inventory, 200, null),
        StockResult.MissingStore => new(null, 403, "accessDenied"),
        StockResult.UnknownMedicine => new(null, 404, "unknownMedicine"),
        _ => new(null, 503, "unavailable")
    };
}
