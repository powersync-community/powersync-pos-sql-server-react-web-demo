using System.Security.Claims;
using Microsoft.Data.SqlClient;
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
    /// Safe to repeat: a device that sends its own sale ID gets 200 for a sale that's already here.
    /// </summary>
    static async Task<IResult> CreateSale(SaleRequest request, ClaimsPrincipal user, PosDb db)
    {
        if (request.Kind is not ("sale" or "refund"))
            return ApiResults.Error(400, "kind must be \"sale\" or \"refund\".");
        var storeId = user.StoreId();

        await using var tx = await db.Database.BeginTransactionAsync();

        // Uploads are retried (e.g. the connection dropped after we committed), so the same sale can arrive twice.
        // If it's already here, say so before any business rule: a retried refund must not be told it's already refunded.
        // Production: an id that exists for another store or terminal also gets 200 here. Return 400 instead,
        // so the device gets a rejection, not a false success.
        if (request.Id is { } id && await db.Sales.AnyAsync(s => s.Id == id))
            return Results.Ok(new CreatedResponse(id));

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
            // `Id != request.Id`: a concurrent copy of this same refund isn't "already refunded" (see the catch below).
            if (await db.Sales.AnyAsync(s => s.OriginalSaleId == original.Id && s.Id != request.Id))
                return ApiResults.Error(409, "This sale was already refunded.");
            // Production: take the refund amount from the original sale, not from the request.
        }

        // The device's IDs and ring-up time, if it sent them. Guid.Empty and default(DateTime) mean "not set",
        // so the database defaults (NEWID(), SYSUTCDATETIME()) apply as before. Store and terminal from the token.
        // Production: check sold_at against the server clock; a device with a wrong clock sends a wrong time.
        var sale = new Sale
        {
            Id = request.Id ?? Guid.Empty,
            SoldAt = request.SoldAt?.UtcDateTime ?? default,
            StoreId = storeId,
            TerminalId = user.TerminalId(),
            Total = request.Total,
            Kind = request.Kind,
            OriginalSaleId = request.Kind == "refund" ? request.OriginalSaleId : null,
            Lines = request.Kind == "refund" ? [] : (request.Lines ?? []).Select(l => new SaleLine
            {
                Id = l.Id ?? Guid.Empty,
                StoreId = storeId,
                ProductId = l.ProductId,
                Qty = l.Qty,
                UnitPrice = l.UnitPrice,
            }).ToList(),
        };
        db.Sales.Add(sale);
        try
        {
            await db.SaveChangesAsync(); // reads back the IDs the database generated, if any
        }
        catch (DbUpdateException e) when (request.Id is not null && e.InnerException is SqlException { Number: 2627 or 2601 })
        {
            // Duplicate key: 200 only if a concurrent copy of this sale committed first; otherwise a line ID is taken.
            await tx.RollbackAsync();
            return await db.Sales.AnyAsync(s => s.Id == request.Id)
                ? Results.Ok(new CreatedResponse(request.Id.Value))
                : ApiResults.Error(400, "A sale line with this ID already exists.");
        }
        await tx.CommitAsync();

        return Results.Created($"/api/sales/{sale.Id}", new CreatedResponse(sale.Id));
    }
}
