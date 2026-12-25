using baithi.Domain;
using baithi.Infrastructure;
using baithi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace baithi.Controllers;

[Authorize(Roles = Roles.Student)]
public sealed class StudentsController(ExamDbContext db, UserManager<AppUser> users, AppealService appeals) : Controller
{
    public async Task<IActionResult> MyResults()
    {
        var user = await users.GetUserAsync(User);
        if (user?.StudentId is null)
            return Forbid();
        var ownResults = StudentVisibility.Restrict(db.ExamRegistrations, true, user.StudentId);
        return View(await ownResults.Include(x => x.ExamBatch).Include(x => x.Components).Include(x => x.Appeals)
            .Where(x => x.ExamBatch!.Status == BatchStatus.Published || x.ExamBatch.Status == BatchStatus.Locked)
            .OrderByDescending(x => x.ResultDate).ToListAsync());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Appeal(AppealViewModel model)
    {
        var user = await users.GetUserAsync(User);
        if (user?.StudentId is null)
            return Forbid();
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Lý do phúc khảo cần từ 10 đến 1.000 ký tự.";
            return RedirectToAction(nameof(MyResults));
        }
        try
        {
            await appeals.SubmitAsync(model.RegistrationId, user.StudentId.Value, model.Reason, User.Identity?.Name ?? "");
            TempData["Success"] = "Đã gửi yêu cầu phúc khảo.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["Error"] = exception.Message;
        }
        return RedirectToAction(nameof(MyResults));
    }
}
