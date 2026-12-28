namespace SoulPilates.SharedKernel;

/// <summary>
/// Generic paginated result wrapper used by list endpoints
/// (invoices, bookings, etc.) to return both items and pagination metadata.
/// </summary>
public class PagedResult<T>
{
    public List<T> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages { get; set; }
}
