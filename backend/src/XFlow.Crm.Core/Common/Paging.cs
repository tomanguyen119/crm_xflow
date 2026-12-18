namespace XFlow.Crm.Core.Common;

public record PageRequest(int Page = 1, int PageSize = 20, string? Search = null, string? SortBy = null, bool SortDesc = true)
{
    public int SafePage => Page < 1 ? 1 : Page;
    public int SafePageSize => PageSize is < 1 ? 20 : PageSize > 200 ? 200 : PageSize;
    public int Offset => (SafePage - 1) * SafePageSize;
}

public record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);
