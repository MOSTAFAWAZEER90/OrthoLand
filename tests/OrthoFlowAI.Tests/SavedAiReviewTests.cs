using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrthoFlowAI.Api.Controllers;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Tests;

/// <summary>AI case reviews are saved per patient and can be read again or removed.</summary>
public class SavedAiReviewTests
{
    private sealed class FakeAi : IAIService
    {
        public int Calls;
        public Task<ApiResponse<string>> AnalyzePatientCaseAsync(string caseSummary, string? language = null)
        {
            Calls++;
            return Task.FromResult(ApiResponse<string>.SuccessResponse($"## Review {Calls}"));
        }
        public Task<ApiResponse<string>> GenerateTreatmentReportAsync(TreatmentReportRequest request) => throw new NotImplementedException();
        public Task<ApiResponse<string>> GenerateTreatmentSummaryAsync(string patientId, List<TreatmentVisitData> visits) => throw new NotImplementedException();
        public Task<ApiResponse<string>> AnalyzePainReportAsync(string patientId, List<PainReportData> reports) => throw new NotImplementedException();
        public Task<ApiResponse<List<string>>> GenerateRecommendationsAsync(string patientProfile, string? language = null) => throw new NotImplementedException();
        public Task<ApiResponse<string>> ClinicalChatAsync(string question, string? language = null) => throw new NotImplementedException();
        public Task<ApiResponse<string>> GenerateClinicalNotesAsync(string appointmentId, ClinicalNotesRequest request) => throw new NotImplementedException();
    }

    private static AIController Controller(ApplicationDbContext db, IAIService ai, string userId)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["OpenAI:Model"] = "gpt-4o-mini" }).Build();
        return new AIController(ai, NullLogger<AIController>.Instance, db, config)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "test")),
                },
            },
        };
    }

    private static async Task<TestDb> SeedAsync()
    {
        var db = new TestDb();
        await using var ctx = db.Create();
        ctx.ApplicationUsers.Add(new ApplicationUser { Id = "u-omar", FirstName = "Omar", LastName = "Ali" });
        ctx.Doctors.AddRange(
            new Doctor { Id = "d-omar", ClinicId = TestDb.ClinicA, UserId = "u-omar" },
            new Doctor { Id = "d-sara", ClinicId = TestDb.ClinicA, UserId = "u-sara" });
        ctx.Patients.AddRange(
            new Patient { Id = "p-omar", ClinicId = TestDb.ClinicA, FirstName = "Mona", AssignedDoctorId = "d-omar" },
            new Patient { Id = "p-sara", ClinicId = TestDb.ClinicA, FirstName = "Hala", AssignedDoctorId = "d-sara" });
        await ctx.SaveChangesAsync();
        return db;
    }

    private static T Data<T>(IActionResult result) =>
        Assert.IsType<ApiResponse<T>>(Assert.IsType<OkObjectResult>(result).Value).Data!;

    [Fact]
    public async Task A_review_is_saved_and_comes_back_newest_first()
    {
        var db = await SeedAsync();
        var ai = new FakeAi();
        await using (var ctx = db.Create(TestDb.ClinicA))
        {
            var api = Controller(ctx, ai, "u-omar");
            await api.AnalyzePatient("p-omar", new PatientAnalysisRequest { Language = "ar" });
            var second = Data<PatientAnalysisResponse>(await api.AnalyzePatient("p-omar", new PatientAnalysisRequest()));
            Assert.False(string.IsNullOrEmpty(second.Id));
            Assert.Equal("Omar Ali", second.RequestedBy);
        }

        await using var read = db.Create(TestDb.ClinicA);
        var list = Data<List<PatientAnalysisResponse>>(await Controller(read, ai, "u-omar").GetPatientAnalyses("p-omar"));
        Assert.Equal(["## Review 2", "## Review 1"], list.Select(r => r.Analysis));
        Assert.All(list, r => Assert.DoesNotContain("Mona", r.SentToAi)); // still no name in what was sent
        Assert.Equal(2, ai.Calls); // reading saved reviews costs nothing
    }

    [Fact]
    public async Task Deleted_review_disappears_from_the_list()
    {
        var db = await SeedAsync();
        string id;
        await using (var ctx = db.Create(TestDb.ClinicA))
            id = Data<PatientAnalysisResponse>(await Controller(ctx, new FakeAi(), "u-omar").AnalyzePatient("p-omar", new())).Id;

        await using (var ctx = db.Create(TestDb.ClinicA))
            Assert.IsType<OkObjectResult>(await Controller(ctx, new FakeAi(), "u-omar").DeletePatientAnalysis("p-omar", id));

        await using var read = db.Create(TestDb.ClinicA);
        Assert.Empty(Data<List<PatientAnalysisResponse>>(await Controller(read, new FakeAi(), "u-omar").GetPatientAnalyses("p-omar")));
    }

    [Fact]
    public async Task Another_clinic_or_another_doctor_cannot_read_them()
    {
        var db = await SeedAsync();
        await using (var ctx = db.Create(TestDb.ClinicA))
            await Controller(ctx, new FakeAi(), "u-omar").AnalyzePatient("p-sara", new());

        await using (var other = db.Create(TestDb.ClinicB))
            Assert.IsType<NotFoundObjectResult>(await Controller(other, new FakeAi(), "x").GetPatientAnalyses("p-sara"));

        await using var omar = db.Create(TestDb.ClinicA);
        await omar.ApplyDoctorScopeAsync("u-omar");
        Assert.IsType<NotFoundObjectResult>(await Controller(omar, new FakeAi(), "u-omar").GetPatientAnalyses("p-sara"));
        Assert.Empty(await omar.PatientAiReviews.ToListAsync());
    }
}
