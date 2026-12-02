using Microsoft.EntityFrameworkCore;
using SharedKernel.Pagination;

namespace Infrastructure.Database;

internal static class QueryableExtensions
{
    /// <summary>
    /// One page of an ordered query, with the total. The page is read first: when it is not full it is the last one,
    /// and the total follows from it — the count runs only for a full page or one past the end.
    /// </summary>
    public static async Task<PagedList<T>> ToPagedListAsync<T>(
        this IOrderedQueryable<T> query,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);

        long offset = (long)(page - 1) * pageSize;

        // An offset beyond int.MaxValue cannot be sent to the database, and there is nothing that far anyway.
        List<T> items = offset > int.MaxValue
            ? []
            : await query.Skip((int)offset).Take(pageSize).ToListAsync(cancellationToken);

        int totalCount = items.Count switch
        {
            > 0 when items.Count < pageSize => (int)offset + items.Count,
            0 when offset == 0 => 0,
            _ => await query.CountAsync(cancellationToken)
        };

        return new PagedList<T>(items, page, pageSize, totalCount);
    }

    /// <summary>Escapes <c>%</c>, <c>_</c> and <c>\</c> so user input is matched literally by LIKE/ILIKE.</summary>
    public static string EscapeLikePattern(this string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
}
