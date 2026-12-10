using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Domain.Interfaces;

namespace OrthoFlowAI.Infrastructure.Services;

public class InvoiceService : IInvoiceService
{
    private readonly IUnitOfWork _unitOfWork;

    public const string DiscountTooBigMessage = "The discount can't be more than the total.";

    public InvoiceService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<ApiResponse<Invoice>> GetByIdAsync(string id)
    {
        var invoices = await _unitOfWork.Invoices.FindAsync(
            i => i.Id == id,
            i => i.Patient!,
            i => i.Doctor!);

        var invoice = invoices.FirstOrDefault();
        if (invoice is null)
        {
            return ApiResponse<Invoice>.FailResponse("Invoice not found.");
        }

        return ApiResponse<Invoice>.SuccessResponse(invoice);
    }

    public async Task<ApiResponse<PagedResult<Invoice>>> GetAllAsync(
        int pageNumber, int pageSize, string? patientId = null, InvoiceStatus? status = null,
        PaymentStatus? paymentStatus = null, DateTime? startDate = null, DateTime? endDate = null)
    {
        Expression<Func<Invoice, bool>>? filter = BuildFilter(patientId, status, paymentStatus, startDate, endDate);

        var query = _unitOfWork.Invoices.Query()
            .Include(i => i.Patient)
            .Include(i => i.Doctor).ThenInclude(d => d!.User)
            .AsQueryable();
        if (filter != null) query = query.Where(filter);

        var total = await query.CountAsync();
        var items = await query
            .OrderByDescending(i => i.CreatedAt)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var result = new PagedResult<Invoice> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
        return ApiResponse<PagedResult<Invoice>>.SuccessResponse(result);
    }

    public async Task<ApiResponse<Invoice>> CreateAsync(Invoice invoice)
    {
        if (invoice.TotalAmount - invoice.Discount + invoice.Tax < 0)
            return ApiResponse<Invoice>.FailResponse(DiscountTooBigMessage);

        var clinicId = string.IsNullOrEmpty(invoice.ClinicId) ? _unitOfWork.GetCurrentClinicId() : invoice.ClinicId;
        var nextNumber = await NextNumberAsync(clinicId);
        invoice.InvoiceNumber = $"INV-{nextNumber:D6}";
        invoice.CreatedAt = DateTime.UtcNow;
        invoice.Status = InvoiceStatus.Draft;
        invoice.PaymentStatus = PaymentStatus.Pending;
        invoice.RemainingAmount = invoice.TotalAmount - invoice.PaidAmount - invoice.Discount + invoice.Tax;

        await _unitOfWork.Invoices.AddAsync(invoice);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _unitOfWork.CommitAsync();
                break;
            }
            catch (DbUpdateException) when (attempt < 4)
            {
                // Someone at the clinic saved an invoice at the same moment and took the number.
                var free = await NextNumberAsync(clinicId);
                if (free == nextNumber) throw; // not about the number
                nextNumber = free;
                invoice.InvoiceNumber = $"INV-{nextNumber:D6}";
            }
        }

        return ApiResponse<Invoice>.SuccessResponse(invoice, "Invoice created successfully.");
    }

    /// <summary>
    /// Each clinic counts its own invoices. Deleted ones and those a doctor can't see count too
    /// (so without the query filters): their numbers are taken.
    /// </summary>
    private async Task<int> NextNumberAsync(string clinicId)
    {
        var numbers = await _unitOfWork.Invoices.Query().IgnoreQueryFilters()
            .Where(i => i.ClinicId == clinicId && i.InvoiceNumber.StartsWith("INV-"))
            .Select(i => i.InvoiceNumber)
            .ToListAsync();
        // "INV-000012" counts; older shapes such as "INV-2026-003" don't.
        return numbers.Select(x => int.TryParse(x.AsSpan(4), out var number) && number > 0 ? number : 0).DefaultIfEmpty(0).Max() + 1;
    }

    public async Task<ApiResponse<Invoice>> UpdateAsync(Invoice invoice)
    {
        var existing = await _unitOfWork.Invoices.GetByIdAsync(invoice.Id);
        if (existing is null)
        {
            return ApiResponse<Invoice>.FailResponse("Invoice not found.");
        }

        var net = invoice.TotalAmount - invoice.Discount + invoice.Tax;
        if (net < 0) return ApiResponse<Invoice>.FailResponse(DiscountTooBigMessage);
        if (net < existing.PaidAmount)
        {
            return ApiResponse<Invoice>.FailResponse("The total can't be less than what was already paid.");
        }

        existing.PatientId = invoice.PatientId;
        existing.DoctorId = invoice.DoctorId;
        existing.TotalAmount = invoice.TotalAmount;
        existing.Discount = invoice.Discount;
        existing.Tax = invoice.Tax;
        existing.DueDate = invoice.DueDate;
        existing.Notes = invoice.Notes;
        existing.ItemsJson = invoice.ItemsJson;
        existing.RemainingAmount = net - existing.PaidAmount;
        SetPaymentStatus(existing);

        _unitOfWork.Invoices.Update(existing);
        await _unitOfWork.CommitAsync();

        return ApiResponse<Invoice>.SuccessResponse(existing, "Invoice updated successfully.");
    }

    public async Task<ApiResponse> DeleteAsync(string id)
    {
        var invoice = await _unitOfWork.Invoices.GetByIdAsync(id);
        if (invoice is null)
        {
            return ApiResponse.FailResponse("Invoice not found.");
        }

        // Deleting it would hide money the clinic received.
        if (invoice.PaidAmount > 0)
        {
            return ApiResponse.FailResponse("An invoice with payments can't be deleted.");
        }

        invoice.IsDeleted = true;
        _unitOfWork.Invoices.Update(invoice);
        await _unitOfWork.CommitAsync();

        return ApiResponse.SuccessResponse("Invoice deleted successfully.");
    }

    public async Task<ApiResponse<Payment>> AddPaymentAsync(Payment payment)
    {
        var invoice = await _unitOfWork.Invoices.GetByIdAsync(payment.InvoiceId);
        if (invoice is null)
        {
            return ApiResponse<Payment>.FailResponse("Invoice not found.");
        }

        if (invoice.Status == InvoiceStatus.Cancelled)
        {
            return ApiResponse<Payment>.FailResponse("This invoice is cancelled.");
        }

        // Money has two decimals; a third one would make the totals drift.
        payment.Amount = Math.Round(payment.Amount, 2, MidpointRounding.AwayFromZero);
        if (payment.Amount <= 0)
        {
            return ApiResponse<Payment>.FailResponse("Payment amount must be greater than zero.");
        }

        var outstanding = InstallmentService.NetTotal(invoice) - invoice.PaidAmount;
        if (payment.Amount > outstanding)
        {
            return ApiResponse<Payment>.FailResponse($"Payment exceeds the remaining balance ({outstanding:0.##}).");
        }

        payment.CreatedAt = DateTime.UtcNow;
        payment.PaymentDate = DateTime.UtcNow;
        payment.ClinicId = invoice.ClinicId;
        payment.PatientId = invoice.PatientId; // always the invoice's patient, whatever was sent
        await _unitOfWork.Payments.AddAsync(payment);

        // Settle instalments oldest-first, if this invoice is paid in instalments.
        var installments = await _unitOfWork.Installments.Query()
            .Where(i => i.InvoiceId == invoice.Id)
            .OrderBy(i => i.Number)
            .ToListAsync();
        if (installments.Count > 0)
        {
            InstallmentService.AllocatePayment(installments, payment.Amount, payment.PaymentDate);
            foreach (var inst in installments) _unitOfWork.Installments.Update(inst);
            var next = installments.FirstOrDefault(i => i.Status != InstallmentStatus.Paid);
            if (next != null) invoice.DueDate = next.DueDate;
        }

        invoice.PaidAmount += payment.Amount;
        invoice.RemainingAmount = invoice.TotalAmount - invoice.PaidAmount - invoice.Discount + invoice.Tax;

        SetPaymentStatus(invoice);
        _unitOfWork.Invoices.Update(invoice);

        // The patient's file and the patient list show the balance: keep it in step.
        var patient = await _unitOfWork.Patients.GetByIdAsync(invoice.PatientId);
        if (patient != null)
        {
            patient.AmountPaid += payment.Amount;
            patient.AmountRemaining = Math.Max(0, patient.TotalTreatmentCost - patient.AmountPaid);
            _unitOfWork.Patients.Update(patient);
        }
        await _unitOfWork.CommitAsync();

        return ApiResponse<Payment>.SuccessResponse(payment, "Payment recorded successfully.");
    }

    /// <summary>Paid, partly paid or unpaid follows from the amounts, never from what a form sends.</summary>
    private static void SetPaymentStatus(Invoice invoice)
    {
        if (invoice.Status == InvoiceStatus.Cancelled) return;

        var net = invoice.TotalAmount - invoice.Discount + invoice.Tax;
        if (invoice.PaidAmount > 0 && invoice.PaidAmount >= net)
        {
            invoice.PaymentStatus = PaymentStatus.Paid;
            invoice.Status = InvoiceStatus.Paid;
        }
        else if (invoice.PaidAmount > 0)
        {
            invoice.PaymentStatus = PaymentStatus.Partial;
            invoice.Status = InvoiceStatus.Partial;
        }
        else if (invoice.PaymentStatus is PaymentStatus.Paid or PaymentStatus.Partial)
        {
            invoice.PaymentStatus = PaymentStatus.Pending;
            invoice.Status = InvoiceStatus.Sent;
        }
    }

    public async Task<ApiResponse<List<Payment>>> GetPaymentsAsync(string invoiceId)
    {
        var payments = await _unitOfWork.Payments.FindAsync(
            p => p.InvoiceId == invoiceId,
            p => p.Patient!);

        return ApiResponse<List<Payment>>.SuccessResponse(payments.OrderBy(p => p.PaymentDate).ToList());
    }

    public async Task<ApiResponse<Invoice>> UpdateStatusAsync(string id, InvoiceStatus status)
    {
        var invoice = await _unitOfWork.Invoices.GetByIdAsync(id);
        if (invoice is null)
        {
            return ApiResponse<Invoice>.FailResponse("Invoice not found.");
        }

        invoice.Status = status;
        _unitOfWork.Invoices.Update(invoice);
        await _unitOfWork.CommitAsync();

        return ApiResponse<Invoice>.SuccessResponse(invoice, $"Invoice status updated to {status}.");
    }

    public async Task<ApiResponse<decimal>> GetTotalRevenueAsync(
        string clinicId, DateTime? startDate = null, DateTime? endDate = null)
    {
        Expression<Func<Payment, bool>> filter = p =>
            p.ClinicId == clinicId && !p.IsDeleted;

        if (startDate.HasValue)
        {
            filter = p => p.ClinicId == clinicId && !p.IsDeleted && p.PaymentDate >= startDate.Value;
        }

        if (endDate.HasValue)
        {
            var end = endDate.Value.Date.AddDays(1);
            filter = startDate.HasValue
                ? p => p.ClinicId == clinicId && !p.IsDeleted && p.PaymentDate >= startDate.Value && p.PaymentDate < end
                : p => p.ClinicId == clinicId && !p.IsDeleted && p.PaymentDate < end;
        }

        var payments = await _unitOfWork.Payments.FindAsync(filter);
        var total = payments.Sum(p => p.Amount);

        return ApiResponse<decimal>.SuccessResponse(total);
    }

    public async Task<ApiResponse<PagedResult<Invoice>>> GetOverdueInvoicesAsync(int pageNumber, int pageSize)
    {
        var result = await _unitOfWork.Invoices.GetPagedAsync(
            pageNumber,
            pageSize,
            i => i.Status == InvoiceStatus.Overdue || (i.DueDate < DateTime.UtcNow && i.Status != InvoiceStatus.Paid && i.Status != InvoiceStatus.Cancelled),
            q => q.OrderBy(i => i.DueDate));

        return ApiResponse<PagedResult<Invoice>>.SuccessResponse(result);
    }

    private static Expression<Func<Invoice, bool>>? BuildFilter(
        string? patientId, InvoiceStatus? status, PaymentStatus? paymentStatus,
        DateTime? startDate, DateTime? endDate)
    {
        Expression<Func<Invoice, bool>>? filter = null;

        if (!string.IsNullOrWhiteSpace(patientId))
        {
            filter = CombineFilters(filter, i => i.PatientId == patientId);
        }

        if (status.HasValue)
        {
            filter = CombineFilters(filter, i => i.Status == status.Value);
        }

        if (paymentStatus.HasValue)
        {
            filter = CombineFilters(filter, i => i.PaymentStatus == paymentStatus.Value);
        }

        if (startDate.HasValue)
        {
            filter = CombineFilters(filter, i => i.CreatedAt >= startDate.Value);
        }

        if (endDate.HasValue)
        {
            var end = endDate.Value.Date.AddDays(1);
            filter = CombineFilters(filter, i => i.CreatedAt < end);
        }

        return filter;
    }

    private static Expression<Func<Invoice, bool>>? CombineFilters(
        Expression<Func<Invoice, bool>>? first, Expression<Func<Invoice, bool>> second)
    {
        if (first is null)
        {
            return second;
        }

        var parameter = Expression.Parameter(typeof(Invoice), "i");
        var body = Expression.AndAlso(
            Expression.Invoke(first, parameter),
            Expression.Invoke(second, parameter));

        return Expression.Lambda<Func<Invoice, bool>>(body, parameter);
    }
}
