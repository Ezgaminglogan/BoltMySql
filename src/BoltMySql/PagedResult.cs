using System.Collections.Generic;

namespace BoltMySql
{
    public sealed record PagedResult<T>(
        IReadOnlyList<T> Items,
        long TotalCount,
        int Page,
        int PageSize);
}

#if NETSTANDARD2_0
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
#endif
