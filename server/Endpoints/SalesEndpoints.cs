using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PosApi.Auth;
using PosApi.Data;

namespace PosApi.Endpoints;

public static class SalesEndpoints
{
    public static void MapSalesEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        // Active products, by name.
        api.MapGet("/products", async (PosDb db) =>
            await db.Products
                .Where(p => p.Active)
                .OrderBy(p => p.Name)
                .Select(p => new ProductDto(p.Id, p.Sku, p.Name, p.Price))
                .ToListAsync());

        // The store's 20 most recent sales and refunds, from every terminal, newest first.
        api.MapGet("/sales", async (ClaimsPrincipal user, PosDb db) =>
        {
            var storeId = user.StoreId();
            return await db.Sales
                .Where(s => s.StoreId == storeId)
                .OrderByDescending(s => s.SoldAt)
                .Take(20)
                .Select(s => new SaleDto(
                    s.Id, s.TerminalId, s.SoldAt, s.Total, s.Kind, s.OriginalSaleId,
                    s.Lines.Sum(l => (int?)l.Qty) ?? 0,
                    db.Sales.Any(r => r.OriginalSaleId == s.Id)))
                .ToListAsync();
        });

        api.MapPost("/sales", CreateSale);
    }

    /// <summary>
    /// Records a sale or a refund. The business rule lives here, on the server: a sale is always accepted
    /// (the money has changed hands); a sale can be refunded only once.
    /// </summary>
    static async Task<IResult> CreateSale(SaleRequest request, ClaimsPrincipal user, PosDb db)
    {
        if (request.Kind is not ("sale" or "refund"))
            return ApiResults.Error(400, "kind must be \"sale\" or \"refund\".");
        var storeId = user.StoreId();

        await using var tx = await db.Database.BeginTransactionAsync();

        if (request.Kind == "refund")
        {
            // Lock the sale being refunded until we commit (SQL Server's SELECT ... FOR UPDATE), so two
            // refunds of the same sale queue up here instead of both passing the check below.
            var original = await db.Sales
                .FromSql($"SELECT * FROM sales WITH (UPDLOCK, HOLDLOCK) WHERE id = {request.OriginalSaleId} AND store_id = {storeId}")
                .AsNoTracking()
                .SingleOrDefaultAsync();
            if (original is null)
                return ApiResults.Error(404, "Sale not found.");
            if (await db.Sales.AnyAsync(s => s.OriginalSaleId == original.Id))
                return ApiResults.Error(409, "This sale was already refunded.");
            // Production: take the refund amount from the original sale, not from the request.
        }

        // The ID and sold_at come from the database (NEWID(), SYSUTCDATETIME()); store and terminal from the token.
        var sale = new Sale
        {
            StoreId = storeId,
            TerminalId = user.TerminalId(),
            Total = request.Total,
            Kind = request.Kind,
            OriginalSaleId = request.Kind == "refund" ? request.OriginalSaleId : null,
            Lines = request.Kind == "refund" ? [] : (request.Lines ?? []).Select(l => new SaleLine
            {
                StoreId = storeId,
                ProductId = l.ProductId,
                Qty = l.Qty,
                UnitPrice = l.UnitPrice,
            }).ToList(),
        };
        db.Sales.Add(sale);
        await db.SaveChangesAsync(); // reads back the IDs the database generated
        await tx.CommitAsync();

        return Results.Created($"/api/sales/{sale.Id}", new CreatedResponse(sale.Id));
    }
}
