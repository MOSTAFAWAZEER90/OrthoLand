using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Pdf;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class InvoicesController : ControllerBase
{
    private readonly IInvoiceService _invoiceService;
    private readonly IInstallmentService _installmentService;
    private readonly ApplicationDbContext _db;
    private readonly ILogger<InvoicesController> _logger;

    public InvoicesController(IInvoiceService invoiceService, IInstallmentService installmentService,
        ApplicationDbContext db, ILogger<InvoicesController> logger)
    {
        _invoiceService = invoiceService;
        _installmentService = installmentService;
        _db = db;
        _logger = logger;
    }

    /// <summary>
    /// Download the invoice as PDF (Arabic RTL or English, by clinic language), including
    /// the payments made and the instalment schedule.
    /// </summary>
    [HttpGet("{id}/pdf")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK, "application/pdf")]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DownloadPdf(string id)
    {
        // All queries go through the tenant filter: other clinics' invoices are not found.
        var invoice = await _db.Invoices.AsNoTracking()
            .Include(i => i.Patient)
            .Include(i => i.Doctor).ThenInclude(d => d!.User)
            .FirstOrDefaultAsync(i => i.Id == id);
        if (invoice?.Patient is null)
            return NotFound(ApiResponse.FailResponse("Invoice not found"));

        var model = new InvoicePdfModel
        {
            Invoice = invoice,
            Patient = invoice.Patient,
            Clinic = await _db.Clinics.AsNoTracking().FirstOrDefaultAsync(c => c.Id == invoice.ClinicId),
            DoctorName = invoice.Doctor?.User is { } u ? $"{u.FirstName} {u.LastName}" : null,
            Payments = await _db.Payments.AsNoTracking().Where(p => p.InvoiceId == id).ToListAsync(),
            Installments = await _db.Installments.AsNoTracking().Where(i => i.InvoiceId == id).ToListAsync(),
        };

        var bytes = InvoicePdfGenerator.Generate(model);
        _logger.LogInformation("Generated PDF for invoice {InvoiceNumber} ({Bytes} bytes)", invoice.InvoiceNumber, bytes.Length);
        return File(bytes, "application/pdf", $"invoice-{invoice.InvoiceNumber}.pdf");
    }

    /// <summary>
    /// The list page shows the patient's name; the raw entity has no such field, so map to
    /// InvoiceResponse (PatientName/DoctorName) instead of returning the entity.
    /// </summary>
    private static ApiResponse<PagedResult<InvoiceResponse>> ToResponsePage(ApiResponse<PagedResult<Invoice>> result)
    {
        if (!result.Success || result.Data is null)
            return ApiResponse<PagedResult<InvoiceResponse>>.FailResponse(result.Message, result.Errors);

        var page = result.Data;
        return ApiResponse<PagedResult<InvoiceResponse>>.SuccessResponse(new PagedResult<InvoiceResponse>
        {
            TotalCount = page.TotalCount,
            PageNumber = page.PageNumber,
            PageSize = page.PageSize,
            Items = page.Items.Select(i => new InvoiceResponse
            {
                Id = i.Id,
                InvoiceNumber = i.InvoiceNumber,
                PatientId = i.PatientId,
                PatientName = i.Patient is null ? string.Empty : $"{i.Patient.FirstName} {i.Patient.LastName}",
                DoctorId = i.DoctorId,
                DoctorName = i.Doctor?.User is { } u ? $"{u.FirstName} {u.LastName}" : null,
                TotalAmount = i.TotalAmount,
                PaidAmount = i.PaidAmount,
                RemainingAmount = i.RemainingAmount,
                Discount = i.Discount,
                Tax = i.Tax,
                Status = i.Status,
                PaymentStatus = i.PaymentStatus,
                DueDate = i.DueDate,
                Notes = i.Notes,
                ItemsJson = i.ItemsJson,
                CreatedAt = i.CreatedAt,
                UpdatedAt = i.UpdatedAt,
            }).ToList(),
        });
    }

    /// <summary>Get the instalment plan (أقساط) of an invoice.</summary>
    [HttpGet("{id}/installments")]
    [ProducesResponseType(typeof(ApiResponse<InstallmentPlanResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInstallments(string id)
    {
        var result = await _installmentService.GetPlanAsync(id);
        return result.Success ? Ok(result) : NotFound(result);
    }

    /// <summary>
    /// Split the invoice's remaining balance into instalments. Re-posting replaces the
    /// unpaid instalments (paid ones are kept).
    /// </summary>
    [HttpPost("{id}/installments")]
    [ProducesResponseType(typeof(ApiResponse<InstallmentPlanResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateInstallments(string id, [FromBody] CreateInstallmentPlanRequest request)
    {
        _logger.LogInformation("Creating {Count} instalments for invoice {InvoiceId}", request.Count, id);
        var result = await _installmentService.CreatePlanAsync(id, request);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<Invoice>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll([FromQuery] InvoiceFilterRequest filter)
    {
        _logger.LogInformation("Getting invoices - Page: {PageNumber}, Size: {PageSize}", filter.PageNumber, filter.PageSize);
        var result = await _invoiceService.GetAllAsync(
            filter.PageNumber, filter.PageSize, filter.PatientId, filter.Status,
            filter.PaymentStatus, filter.DueDateFrom, filter.DueDateTo);
        return Ok(ToResponsePage(result));
    }

    [HttpPost("filter")]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<Invoice>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Filter([FromBody] InvoiceFilterRequest filter)
    {
        _logger.LogInformation("Filtering invoices - Page: {PageNumber}, Size: {PageSize}", filter.PageNumber, filter.PageSize);
        var result = await _invoiceService.GetAllAsync(
            filter.PageNumber, filter.PageSize, filter.PatientId, filter.Status,
            filter.PaymentStatus, filter.DueDateFrom, filter.DueDateTo);
        return Ok(ToResponsePage(result));
    }

    [HttpGet("{id}")]
    [ProducesResponseType(typeof(ApiResponse<Invoice>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(string id)
    {
        _logger.LogInformation("Getting invoice: {InvoiceId}", id);
        var result = await _invoiceService.GetByIdAsync(id);
        if (!result.Success) return NotFound(result);
        return Ok(result);
    }

    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<Invoice>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateInvoiceRequest request)
    {
        _logger.LogInformation("Creating invoice for patient {PatientId}", request.PatientId);
        var clinicId = HttpContext.Items["ClinicId"]?.ToString() ?? string.Empty;

        var invoice = new Invoice
        {
            PatientId = request.PatientId,
            DoctorId = request.DoctorId,
            TotalAmount = request.TotalAmount,
            Discount = request.Discount,
            Tax = request.Tax,
            DueDate = request.DueDate,
            Notes = request.Notes,
            ItemsJson = request.ItemsJson,
            ClinicId = clinicId,
            Status = InvoiceStatus.Draft,
            PaymentStatus = PaymentStatus.Pending
        };

        invoice.CreatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var result = await _invoiceService.CreateAsync(invoice);
        if (!result.Success) return BadRequest(result);

        _logger.LogInformation("Invoice created: {Id}", result.Data!.Id);
        return CreatedAtAction(nameof(GetById), new { id = result.Data.Id }, result);
    }

    [HttpPut("{id}")]
    [Authorize(Roles = "ClinicOwner,Doctor,Receptionist")]
    [ProducesResponseType(typeof(ApiResponse<Invoice>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateInvoiceRequest request)
    {
        _logger.LogInformation("Updating invoice: {InvoiceId}", id);
        var existing = await _invoiceService.GetByIdAsync(id);
        if (!existing.Success || existing.Data == null) return NotFound(existing);

        var invoice = existing.Data;
        if (request.TotalAmount.HasValue) invoice.TotalAmount = request.TotalAmount.Value;
        // What was paid only changes by recording a payment, so there is always a trace of it.
        if (request.Discount.HasValue) invoice.Discount = request.Discount.Value;
        if (request.Tax.HasValue) invoice.Tax = request.Tax.Value;
        if (request.Status.HasValue) invoice.Status = request.Status.Value;
        if (request.DueDate.HasValue) invoice.DueDate = request.DueDate;
        if (request.Notes != null) invoice.Notes = request.Notes;
        if (request.ItemsJson != null) invoice.ItemsJson = request.ItemsJson;

        invoice.UpdatedAt = DateTime.UtcNow;
        invoice.UpdatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier);

        var result = await _invoiceService.UpdateAsync(invoice);
        if (!result.Success) return BadRequest(result);
        return Ok(result);
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = "ClinicOwner,Doctor,Receptionist")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(string id)
    {
        _logger.LogInformation("Deleting invoice: {InvoiceId}", id);
        var result = await _invoiceService.DeleteAsync(id);
        if (!result.Success) return NotFound(result);
        return Ok(result);
    }

    [HttpPost("{id}/payments")]
    [ProducesResponseType(typeof(ApiResponse<Payment>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AddPayment(string id, [FromBody] CreatePaymentRequest request)
    {
        _logger.LogInformation("Adding payment to invoice {InvoiceId}: {Amount}", id, request.Amount);

        var payment = new Payment
        {
            InvoiceId = id,
            PatientId = request.PatientId,
            Amount = request.Amount,
            PaymentMethod = request.PaymentMethod,
            TransactionId = request.TransactionId,
            Notes = request.Notes,
            PaymentDate = DateTime.UtcNow
        };

        payment.CreatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var result = await _invoiceService.AddPaymentAsync(payment);
        if (!result.Success) return BadRequest(result);

        _logger.LogInformation("Payment added: {PaymentId}", result.Data!.Id);
        return CreatedAtAction(nameof(GetById), new { id }, result);
    }

    [HttpGet("overdue")]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<Invoice>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOverdue([FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 20)
    {
        _logger.LogInformation("Getting overdue invoices");
        var result = await _invoiceService.GetOverdueInvoicesAsync(pageNumber, pageSize);
        return Ok(result);
    }

    [HttpGet("revenue-report")]
    [ProducesResponseType(typeof(ApiResponse<decimal>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRevenueReport(
        [FromQuery] DateTime? startDate = null,
        [FromQuery] DateTime? endDate = null)
    {
        var clinicId = HttpContext.Items["ClinicId"]?.ToString() ?? string.Empty;
        _logger.LogInformation("Getting revenue report for clinic {ClinicId}", clinicId);
        var result = await _invoiceService.GetTotalRevenueAsync(clinicId, startDate, endDate);
        return Ok(result);
    }
}
