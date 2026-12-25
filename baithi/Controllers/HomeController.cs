using System.Diagnostics;
using baithi.Domain;
using baithi.Infrastructure;
using baithi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace baithi.Controllers;

[Authorize]
public sealed class HomeController(ExamDbContext db) : Controller
{
    public async Task<IActionResult> Index()
    {
        var registrations = db.ExamRegistrations.Include(x => x.Student).Include(x => x.ExamBatch).AsQueryable();
        int? studentId = null;
        if (User.IsInRole(Roles.Student))
        {
            studentId = (await db.Users.SingleAsync(x => x.UserName == User.Identity!.Name)).StudentId;
            registrations = StudentVisibility.Restrict(registrations, true, studentId);
            registrations = registrations.Where(x => x.ExamBatch!.Status == BatchStatus.Published || x.ExamBatch.Status == BatchStatus.Locked);
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var total = await registrations.CountAsync(x => x.ResultStatus != null);
        var passed = await registrations.CountAsync(x => x.ResultStatus == ResultStatus.Passed);
        var model = new DashboardViewModel
        {
            StudentCount = studentId.HasValue ? 1 : await db.Students.CountAsync(),
            PassCount = passed,
            PassRate = total == 0 ? 0 : Math.Round((double)passed / total * 100, 1),
            ExpiringCount = studentId.HasValue
                ? await db.AchievementRecords.CountAsync(x => x.StudentId == studentId && x.ExpiresOn <= today.AddMonths(6) && x.ExpiresOn >= today)
                : await db.AchievementRecords.CountAsync(x => x.ExpiresOn <= today.AddMonths(6) && x.ExpiresOn >= today),
            PendingAppeals = studentId.HasValue
                ? await db.AppealRequests.CountAsync(x => x.Status == AppealStatus.Pending && x.ExamRegistration!.StudentId == studentId)
                : await db.AppealRequests.CountAsync(x => x.Status == AppealStatus.Pending),
            RecentResults = await registrations.Where(x => x.ResultStatus != null).OrderByDescending(x => x.ResultDate).Take(8).ToListAsync(),
            Batches = studentId.HasValue ? [] : await db.ExamBatches.OrderByDescending(x => x.ExamDate).Take(5).ToListAsync()
        };
        return View(model);
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() => View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}
