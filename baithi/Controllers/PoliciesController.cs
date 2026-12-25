using System.ComponentModel.DataAnnotations;
using baithi.Domain;
using baithi.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace baithi.Controllers;

[Authorize(Roles = Roles.Admin)]
public sealed class PoliciesController(ExamDbContext db) : Controller
{
    public async Task<IActionResult> Index() => View(await db.RegulationPolicies.OrderByDescending(x => x.EffectiveFrom).ToListAsync());

    [HttpGet]
    public IActionResult Create() => View(new PolicyForm());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(PolicyForm model)
    {
        if (!ModelState.IsValid)
            return View(model);
        db.RegulationPolicies.Add(new RegulationPolicy
        {
            DecisionNumber = model.DecisionNumber.Trim(),
            AppliesToCohort = model.AppliesToCohort.Trim(),
            PassingScore = model.PassingScore,
            MinimumComponentScore = model.MinimumComponentScore,
            AchievementValidityMonths = model.AchievementValidityMonths,
            ComponentReservationMonths = model.ComponentReservationMonths,
            FeeCode = model.FeeCode.Trim().ToUpperInvariant(),
            EffectiveFrom = model.EffectiveFrom,
            EffectiveTo = model.EffectiveTo
        });
        await db.SaveChangesAsync();
        TempData["Success"] = "Đã thêm quy chế.";
        return RedirectToAction(nameof(Index));
    }

    public sealed class PolicyForm
    {
        [Required, StringLength(100)] public string DecisionNumber { get; set; } = "";
        [Required, StringLength(30)] public string AppliesToCohort { get; set; } = "";
        [Range(0, 10)] public decimal PassingScore { get; set; } = 5m;
        [Range(0, 10)] public decimal MinimumComponentScore { get; set; } = 4m;
        [Range(1, 120)] public int AchievementValidityMonths { get; set; } = 60;
        [Range(1, 120)] public int ComponentReservationMonths { get; set; } = 24;
        [Required, StringLength(10)] public string FeeCode { get; set; } = "MS02";
        public DateOnly EffectiveFrom { get; set; } = DateOnly.FromDateTime(DateTime.Today);
        public DateOnly? EffectiveTo { get; set; }
    }
}
