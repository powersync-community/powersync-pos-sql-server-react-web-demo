using System.Text.Json.Serialization;

namespace PosApi.Endpoints;

// Request and response bodies. Property names are serialized as snake_case (see Program.cs).

public record TokenRequest(string? TerminalId);
public record TokenResponse(string Token, DateTime ExpiresAt, string StoreId);

public record ProductDto(Guid Id, string Sku, string Name, decimal Price);

public record SaleDto(
    Guid Id, string TerminalId, DateTime SoldAt, decimal Total, string Kind, Guid? OriginalSaleId, int Items, bool Refunded);

// Id, SoldAt and a line's Id are optional: an offline device sends its own, older app versions send neither.
// Money may be a JSON number (older app versions) or a string ("8.85", the offline app); both parse straight into
// decimal, invariantly. Anything else is a 400.
public record SaleLineRequest(
    Guid? Id, Guid ProductId, int Qty,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal UnitPrice);
public record SaleRequest(
    Guid? Id, string? Kind,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Total,
    Guid? OriginalSaleId, DateTimeOffset? SoldAt, List<SaleLineRequest>? Lines);
public record CreatedResponse(Guid Id);

public record ErrorResponse(string Error);

public static class ApiResults
{
    public static IResult Error(int statusCode, string message) =>
        Results.Json(new ErrorResponse(message), statusCode: statusCode);
}
