namespace PosApi.Endpoints;

// Request and response bodies. Property names are serialized as snake_case (see Program.cs).

public record TokenRequest(string? TerminalId);
public record TokenResponse(string Token, DateTime ExpiresAt, string StoreId);

public record ProductDto(Guid Id, string Sku, string Name, decimal Price);

public record SaleDto(
    Guid Id, string TerminalId, DateTime SoldAt, decimal Total, string Kind, Guid? OriginalSaleId, int Items, bool Refunded);

public record SaleLineRequest(Guid ProductId, int Qty, decimal UnitPrice);
public record SaleRequest(string? Kind, decimal Total, Guid? OriginalSaleId, List<SaleLineRequest>? Lines);
public record CreatedResponse(Guid Id);

public record ErrorResponse(string Error);

public static class ApiResults
{
    public static IResult Error(int statusCode, string message) =>
        Results.Json(new ErrorResponse(message), statusCode: statusCode);
}
