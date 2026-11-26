namespace Kasa.Api;

internal static class SupplierTradeRoutes
{
    internal static void MapSupplierTrade(this RouteGroupBuilder api, RouteGroupBuilder platform, RouteGroupBuilder store)
    {
        platform.MapPost("/supplier-accounts", async (CreatePlatformSupplierAccount body, PlatformService service, HttpContext context, CancellationToken ct) =>
            {context.Response.Headers.CacheControl="no-store";return TypedResults.Ok(await service.CreateSupplierAccount(context,body,ct));}).RequireRateLimiting("platform-identity");

        var supplier = api.MapGroup("/supplier-trade");
        supplier.MapGet("/me", async (PosService service, HttpContext context, CancellationToken ct) =>
            TypedResults.Ok(await service.ReadTradeSupplier(context,ct)));
        supplier.MapGet("/catalog", async (string? q, int? offset, PosService service, HttpContext context, CancellationToken ct) =>
            TypedResults.Ok(await service.ListTradeItems(context,null,null,q,offset??0,ct)));
        supplier.MapPut("/catalog", async (TradeItem body, PosService service, HttpContext context, CancellationToken ct) =>
            TypedResults.Ok(await service.WriteTradeItem(context,body,ct)));
        supplier.MapGet("/links", async (int? offset, PosService service, HttpContext context, CancellationToken ct) =>
            TypedResults.Ok(await service.ListTradeLinks(context,null,offset??0,ct)));
        supplier.MapPost("/links", async (RequestTradeLink body, PosService service, HttpContext context, CancellationToken ct) =>
            TypedResults.Ok(await service.RequestTradeLink(context,body,ct)));
        supplier.MapGet("/links/{id:guid}/stock", async (Guid id,int? offset,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.ListTradeStock(context,id,offset??0,ct)));
        supplier.MapGet("/orders", async (int? offset,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.ListTradeOrders(context,null,offset??0,ct)));
        supplier.MapPost("/orders/{id:guid}/dispatch", async (Guid id,DispatchTradeOrder body,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.DispatchTradeOrder(context,id,body,ct)));

        var purchase = store.MapGroup("/supplier-trade");
        purchase.MapPost("/invite", async (Guid storeId,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.CreateSupplierStockCode(context,storeId,ct)));
        purchase.MapGet("/links", async (Guid storeId,int? offset,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.ListTradeLinks(context,storeId,offset??0,ct)));
        purchase.MapPost("/links/{id:guid}", async (Guid storeId,Guid id,DecideTradeLink body,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.DecideTradeLink(context,storeId,id,body,ct)));
        purchase.MapGet("/links/{id:guid}/catalog", async (Guid storeId,Guid id,string? q,int? offset,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.ListTradeItems(context,storeId,id,q,offset??0,ct)));
        purchase.MapGet("/orders", async (Guid storeId,int? offset,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.ListTradeOrders(context,storeId,offset??0,ct)));
        purchase.MapPost("/orders", async (Guid storeId,CreateTradeOrder body,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.CreateTradeOrder(context,storeId,body,ct)));
        purchase.MapPost("/orders/{id:guid}/review", async (Guid storeId,Guid id,ReviewTradeOrder body,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.ReviewTradeOrder(context,storeId,id,body,ct)));
        purchase.MapPost("/orders/{id:guid}/accept", async (Guid storeId,Guid id,AcceptTradeOrder body,PosService service,HttpContext context,CancellationToken ct) =>
            TypedResults.Ok(await service.AcceptTradeOrder(context,storeId,id,body,ct)));
    }
}
