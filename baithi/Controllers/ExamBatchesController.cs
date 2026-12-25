using baithi.Domain;
using baithi.Infrastructure;
using baithi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace baithi.Controllers;

[Authorize(Roles = Roles.Staff)]
public sealed class ExamBatchesController(ExamDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Create() =>
        View(new ExamBatchFormViewModel { Policies = await db.RegulationPolicies.OrderByDescending(x => x.EffectiveFrom).ToListAsync() });

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ExamBatchFormViewModel model)
    {
        model.Policies = await db.RegulationPolicies.OrderByDescending(x => x.EffectiveFrom).ToListAsync();
        if (await db.ExamBatches.AnyAsync(x => x.Code == model.Code.Trim()))
            ModelState.AddModelError(nameof(model.Code), "Mã đợt thi đã tồn tại.");
        var policy = await db.RegulationPolicies.SingleOrDefaultAsync(x => x.Id == model.RegulationPolicyId);
        if (policy is null)
            ModelState.AddModelError(nameof(model.RegulationPolicyId), "Vui lòng chọn quy chế hợp lệ.");
        else if (model.ExamDate < policy.EffectiveFrom || (policy.EffectiveTo.HasValue && model.ExamDate > policy.EffectiveTo.Value))
            ModelState.AddModelError(nameof(model.ExamDate), "Ngày thi nằm ngoài thời hạn hiệu lực của quy chế.");
        if (!ModelState.IsValid)
            return View(model);
        db.ExamBatches.Add(new ExamBatch
        {
            Code = model.Code.Trim().ToUpperInvariant(),
            Name = model.Name.Trim(),
            ExamDate = model.ExamDate,
            RegulationPolicyId = model.RegulationPolicyId,
            Status = BatchStatus.Draft
        });
        await db.SaveChangesAsync();
        TempData["Success"] = "Đã tạo đợt thi mới ở trạng thái Nháp.";
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Index() =>
        View(await db.ExamBatches.Include(x => x.RegulationPolicy).Include(x => x.Registrations)
            .OrderByDescending(x => x.ExamDate).ToListAsync());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transition(int id, BatchStatus next)
    {
        var batch = await db.ExamBatches.FindAsync(id);
        if (batch is null)
            return NotFound();
        try
        {
            if (next == BatchStatus.Published)
            {
                if (!await db.ExamRegistrations.AnyAsync(x => x.ExamBatchId == id))
                    throw new InvalidOperationException("Đợt thi chưa có sinh viên đăng ký.");
                var incomplete = await db.ExamRegistrations.AnyAsync(x => x.ExamBatchId == id &&
                    (x.FeeStatus != FeeStatus.Verified || x.ResultStatus == null));
                if (incomplete)
                    throw new InvalidOperationException("Chỉ công bố khi tất cả sinh viên đã xác minh lệ phí và có kết quả.");
            }
            batch.Status = BatchStateMachine.Transition(batch.Status, next);
            db.AuditLogs.Add(new AuditLog { Action = "BatchStateChanged", EntityName = nameof(ExamBatch), EntityId = id.ToString(), Details = $"Trạng thái mới: {next}", Actor = User.Identity?.Name ?? "" });
            await db.SaveChangesAsync();
            TempData["Success"] = "Đã cập nhật trạng thái đợt thi.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["Error"] = exception.Message;
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegisterStudent(int batchId, int studentId)
    {
        var batch = await db.ExamBatches.FindAsync(batchId);
        if (batch is null)
            return NotFound();
        try
        {
            BatchStateMachine.EnsureEditable(batch.Status);
            if (batch.Status != BatchStatus.Draft)
                throw new InvalidOperationException("Chỉ được đăng ký khi đợt thi ở trạng thái Nháp.");
            var exists = await db.ExamRegistrations.AnyAsync(x => x.ExamBatchId == batchId && x.StudentId == studentId);
            if (exists)
                throw new InvalidOperationException("Sinh viên đã có tên trong đợt thi.");
            if (!await db.Students.AnyAsync(x => x.Id == studentId))
                return NotFound();
            db.ExamRegistrations.Add(new ExamRegistration { ExamBatchId = batchId, StudentId = studentId, FeeStatus = FeeStatus.Unpaid });
            await db.SaveChangesAsync();
            var today = DateOnly.FromDateTime(DateTime.Today);
            if (await db.AchievementRecords.AnyAsync(x => x.StudentId == studentId && x.ExpiresOn >= today))
                TempData["Warning"] = "Sinh viên đã có kết quả đạt còn hiệu lực; vui lòng kiểm tra trước khi xếp thi lại.";
            else if (await db.ComponentReservations.AnyAsync(x => x.StudentId == studentId && x.ExpiresOn >= today))
                TempData["Warning"] = "Sinh viên đang có kỹ năng được bảo lưu còn hạn.";
            TempData["Success"] = "Đã đăng ký sinh viên vào đợt thi.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["Error"] = exception.Message;
        }
        return RedirectToAction("Index", "Results", new { batchId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateFeeStatus(int registrationId, FeeStatus next)
    {
        var registration = await db.ExamRegistrations.Include(x => x.ExamBatch).SingleOrDefaultAsync(x => x.Id == registrationId);
        if (registration is null)
            return NotFound();
        try
        {
            if (registration.ExamBatch!.Status != BatchStatus.Draft)
                throw new InvalidOperationException("Chỉ được cập nhật lệ phí khi đợt thi ở trạng thái Nháp.");
            registration.FeeStatus = FeeStateMachine.Transition(registration.FeeStatus, next);
            db.AuditLogs.Add(new AuditLog { Action = "FeeStatusChanged", EntityName = nameof(ExamRegistration), EntityId = registrationId.ToString(), Details = $"Trạng thái lệ phí: {next}", Actor = User.Identity?.Name ?? "" });
            await db.SaveChangesAsync();
            TempData["Success"] = "Đã cập nhật trạng thái lệ phí.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["Error"] = exception.Message;
        }
        return RedirectToAction("Index", "Results", new { batchId = registration.ExamBatchId });
    }
}
