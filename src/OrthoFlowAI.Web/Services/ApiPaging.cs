using OrthoFlowAI.Application.DTOs.Common;

namespace OrthoFlowAI.Web.Services;

public static class ApiPaging
{
    /// <summary>Every row of a filtered list; the API sends at most 500 at a time.</summary>
    public static async Task<List<T>> AllPagesAsync<T>(this IApiService api, string endpoint, PaginationRequest filter)
    {
        filter.PageNumber = 1;
        filter.PageSize = 500;
        var all = new List<T>();
        while (true)
        {
            var page = await api.PostAsync<PaginatedApiResponse<T>>(endpoint, filter);
            if (page?.Success != true) return all;
            all.AddRange(page.Data);
            if (page.Data.Count == 0 || all.Count >= page.TotalCount) return all;
            filter.PageNumber++;
        }
    }
}
