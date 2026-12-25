using baithi.Domain;
using baithi.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace baithi.Controllers;

[Authorize(Roles = Roles.Staff)]
public sealed class AppealsController(ExamDbContext db, AppealService appeals) : Controller
{
    public async Task<IActionResult> Index() =>
        View(await db.AppealRequests.Include(x => x.ExamRegistration).ThenInclude(x => x!.Student)
            .Include(x => x.ExamRegistration).ThenInclude(x => x!.ExamBatch)
            .OrderBy(x => x.Status).ThenByDescending(x => x.CreatedAt).ToListAsync());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(int id, bool approve, decimal? newScore)
    {
        try
        {
            await appeals.ReviewAsync(id, approve, newScore, User.Identity?.Name ?? "");
            TempData["Success"] = approve ? "Đã duyệt và cập nhật điểm phúc khảo." : "Đã từ chối yêu cầu phúc khảo.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["Error"] = exception.Message;
        }
        catch (ArgumentOutOfRangeException exception)
        {
            TempData["Error"] = exception.Message;
        }
        return RedirectToAction(nameof(Index));
    }
}
