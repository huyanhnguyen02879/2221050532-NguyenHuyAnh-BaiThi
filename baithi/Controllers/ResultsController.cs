using baithi.Domain;
using baithi.Infrastructure;
using baithi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace baithi.Controllers;

[Authorize(Roles = Roles.Staff + "," + Roles.AcademicOffice)]
public sealed class ResultsController(ExamDbContext db, ExcelImportService imports, ResultEntryService entryService) : Controller
{
    public async Task<IActionResult> Index(string? search, string? cohort, string? className, int? batchId, int page = 1)
    {
        const int pageSize = 10;
        page = Math.Max(1, page);
        var query = db.ExamRegistrations.Include(x => x.Student).Include(x => x.ExamBatch).Include(x => x.Components)
            .Include(x => x.Student!.Achievements).AsQueryable();
        if (User.IsInRole(Roles.AcademicOffice) && !User.IsInRole(Roles.ExamStaff) && !User.IsInRole(Roles.Admin))
            query = query.Where(x => x.ExamBatch!.Status == BatchStatus.Published || x.ExamBatch.Status == BatchStatus.Locked);
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(x => x.Student!.StudentNumber.Contains(search) || x.Student.FullName.Contains(search));
        if (!string.IsNullOrWhiteSpace(cohort))
            query = query.Where(x => x.Student!.Cohort == cohort);
        if (!string.IsNullOrWhiteSpace(className))
            query = query.Where(x => x.Student!.ClassName == className);
        if (batchId.HasValue)
            query = query.Where(x => x.ExamBatchId == batchId);
        var count = await query.CountAsync();
        var model = new ResultsViewModel
        {
            Search = search,
            Cohort = cohort,
            ClassName = className,
            BatchId = batchId,
            Page = page,
            TotalPages = Math.Max(1, (int)Math.Ceiling(count / (double)pageSize)),
            Results = await query.OrderBy(x => x.Student!.StudentNumber).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(),
            Batches = await db.ExamBatches.OrderByDescending(x => x.ExamDate).ToListAsync(),
            Students = Roles.IsStaff(User) ? await db.Students.OrderBy(x => x.StudentNumber).ToListAsync() : []
        };
        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = Roles.Staff)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveScores(int registrationId, decimal? nghe, decimal? doc, decimal? viet, decimal? noi, string? attendance)
    {
        var registration = await db.ExamRegistrations.Include(x => x.Student).SingleOrDefaultAsync(x => x.Id == registrationId);
        if (registration is null)
            return NotFound();
        try
        {
            var attendanceStatus = attendance switch
            {
                null or "" => (ResultStatus?)null,
                "Absent" => ResultStatus.Absent,
                "Suspended" => ResultStatus.Suspended,
                _ => throw new ArgumentException("Trạng thái điểm danh không hợp lệ.")
            };
            var scores = new[] { (Skill: "Nghe", Score: nghe), (Skill: "Đọc", Score: doc), (Skill: "Viết", Score: viet), (Skill: "Nói", Score: noi) }
                .Where(x => x.Score.HasValue)
                .Select(x => new SkillScore(x.Skill, x.Score!.Value))
                .ToList();
            await entryService.SaveScoresAsync(registration.ExamBatchId, registration.Student!,
                scores, attendanceStatus);
            TempData["Success"] = "Đã lưu điểm và tính kết quả theo quy chế.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["Error"] = exception.Message;
        }
        catch (ArgumentException exception)
        {
            TempData["Error"] = exception.Message;
        }
        return RedirectToAction(nameof(Index), new { batchId = registration.ExamBatchId });
    }

    [Authorize(Roles = Roles.Staff)]
    public async Task<IActionResult> Import(int? batchId) =>
        View(new ImportFormViewModel { BatchId = batchId ?? 0, Batches = await EditableBatches() });

    [HttpPost]
    [Authorize(Roles = Roles.Staff)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Preview(ImportFormViewModel model)
    {
        model.Batches = await EditableBatches();
        var batch = await db.ExamBatches.FindAsync(model.BatchId);
        if (batch is null || batch.Status != BatchStatus.Draft)
            ModelState.AddModelError(nameof(model.BatchId), "Chọn đợt thi đang ở trạng thái Nháp.");
        if (model.File is null || model.File.Length == 0 || !Path.GetExtension(model.File.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(model.File), "Vui lòng chọn tệp Excel .xlsx.");
        if (!ModelState.IsValid)
            return View("Import", model);

        try
        {
            await using var stream = model.File!.OpenReadStream();
            var preview = imports.Preview(stream, model.BatchId, User.Identity?.Name ?? "");
            var rows = preview.Rows.ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (!row.IsValid)
                    continue;
                var error = !seen.Add(row.StudentNumber) ? "MSSV bị trùng trong tệp."
                    : !await db.Students.AnyAsync(x => x.StudentNumber == row.StudentNumber) ? "Không tìm thấy MSSV."
                    : !await db.ExamRegistrations.AnyAsync(x => x.ExamBatchId == model.BatchId && x.Student!.StudentNumber == row.StudentNumber)
                        ? "Sinh viên chưa đăng ký đợt thi."
                    : await db.ExamRegistrations.AnyAsync(x => x.ExamBatchId == model.BatchId && x.Student!.StudentNumber == row.StudentNumber && x.FeeStatus != FeeStatus.Verified)
                        ? "Lệ phí chưa được xác minh." : null;
                if (error is not null)
                    rows[i] = row with { Error = error };
            }
            imports.UpdatePreview(preview.Token, rows);
            model.Token = preview.Token;
            model.Rows = rows;
            return View("Import", model);
        }
        catch (InvalidDataException exception)
        {
            ModelState.AddModelError(nameof(model.File), exception.Message);
            return View("Import", model);
        }
    }

    [HttpPost]
    [Authorize(Roles = Roles.Staff)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Commit(string token, int batchId)
    {
        try
        {
            var batch = await db.ExamBatches.Include(x => x.RegulationPolicy).SingleOrDefaultAsync(x => x.Id == batchId);
            if (batch is null)
                return NotFound();
            BatchStateMachine.EnsureEditable(batch.Status);
            if (batch.Status != BatchStatus.Draft)
                throw new InvalidOperationException("Chỉ được nhập điểm cho đợt thi Nháp.");
            var rows = imports.ConsumeValidRows(token, batchId, User.Identity?.Name ?? "");
            foreach (var row in rows)
            {
                var student = await db.Students.SingleAsync(x => x.StudentNumber == row.StudentNumber);
                var scores = row.AttendanceStatus is ResultStatus.Absent or ResultStatus.Suspended
                    ? []
                    : new[]
                    {
                        new SkillScore("Nghe", row.Listening!.Value), new SkillScore("Đọc", row.Reading!.Value),
                        new SkillScore("Viết", row.Writing!.Value), new SkillScore("Nói", row.Speaking!.Value)
                    };
                await entryService.SaveScoresAsync(batchId, student, scores, row.AttendanceStatus);
            }
            TempData["Success"] = $"Đã nhập {rows.Count} dòng hợp lệ.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["Error"] = exception.Message;
        }
        catch (ArgumentException exception)
        {
            TempData["Error"] = exception.Message;
        }
        return RedirectToAction(nameof(Index), new { batchId });
    }

    public async Task<IActionResult> Export(string? cohort, string? className, int? batchId)
    {
        var query = db.ExamRegistrations.Include(x => x.Student).ThenInclude(x => x!.Achievements).Include(x => x.ExamBatch).AsQueryable();
        if (User.IsInRole(Roles.AcademicOffice) && !User.IsInRole(Roles.ExamStaff) && !User.IsInRole(Roles.Admin))
            query = query.Where(x => x.ExamBatch!.Status == BatchStatus.Published || x.ExamBatch.Status == BatchStatus.Locked);
        if (!string.IsNullOrWhiteSpace(cohort))
            query = query.Where(x => x.Student!.Cohort == cohort);
        if (!string.IsNullOrWhiteSpace(className))
            query = query.Where(x => x.Student!.ClassName == className);
        if (batchId.HasValue)
            query = query.Where(x => x.ExamBatchId == batchId);
        var bytes = ResultExcelService.Export(await query.OrderBy(x => x.Student!.StudentNumber).ToListAsync());
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "danh-sach-xet-tot-nghiep.xlsx");
    }

    private Task<List<ExamBatch>> EditableBatches() => db.ExamBatches.Where(x => x.Status == BatchStatus.Draft).OrderByDescending(x => x.ExamDate).ToListAsync();
}
