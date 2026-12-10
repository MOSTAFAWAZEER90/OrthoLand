using Microsoft.AspNetCore.Http;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Infrastructure.Repositories;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Tests;

public class DashboardChartTests
{
    [Fact]
    public async Task Both_charts_name_the_last_twelve_months_in_order()
    {
        await using var db = new TestDb().Create(TestDb.ClinicA);
        var service = new DashboardService(new UnitOfWork(db, new HttpContextAccessor()));
        var first = new DateOnly(ClinicClock.Today.Year, ClinicClock.Today.Month, 1).AddMonths(-11);
        var expected = Enumerable.Range(0, 12).Select(i => first.AddMonths(i)).ToList();

        Assert.Equal(expected, (await service.GetRevenueChartAsync(TestDb.ClinicA)).Data!.DataPoints.Select(p => p.Month));
        Assert.Equal(expected, (await service.GetAppointmentChartAsync(TestDb.ClinicA)).Data!.DataPoints.Select(p => p.Month));
    }
}
