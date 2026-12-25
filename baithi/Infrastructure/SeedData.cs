using baithi.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace baithi.Infrastructure;

public static class SeedData
{
    public static async Task InitializeAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExamDbContext>();
        await db.Database.EnsureCreatedAsync();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        foreach (var role in new[] { Roles.Admin, Roles.ExamStaff, Roles.AcademicOffice, Roles.Student })
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));

        await CreateDemoUser(users, "admin@humg.edu.vn", "Admin123!", Roles.Admin);
        await CreateDemoUser(users, "khaothi@humg.edu.vn", "Exam123!", Roles.ExamStaff);
        await CreateDemoUser(users, "daotao@humg.edu.vn", "Office123!", Roles.AcademicOffice);

        if (!await db.Students.AnyAsync())
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var policies = new[]
            {
                new RegulationPolicy { DecisionNumber = "QĐ-2024-01", AppliesToCohort = "K65-K68", PassingScore = 5m, MinimumComponentScore = 4m, AchievementValidityMonths = 60, ComponentReservationMonths = 24, FeeCode = "MS02", EffectiveFrom = new DateOnly(2024, 1, 1) },
                new RegulationPolicy { DecisionNumber = "QĐ-2025-02", AppliesToCohort = "K69-K72", PassingScore = 5m, MinimumComponentScore = 4m, AchievementValidityMonths = 60, ComponentReservationMonths = 24, FeeCode = "MS04", EffectiveFrom = new DateOnly(2025, 1, 1) }
            };
            db.RegulationPolicies.AddRange(policies);
            var batches = new[]
            {
                new ExamBatch { Code = "CĐR-2026-01", Name = "Đợt thi CĐR tháng 01/2026", ExamDate = today.AddMonths(-2), Status = BatchStatus.Draft, RegulationPolicy = policies[0] },
                new ExamBatch { Code = "CĐR-2026-02", Name = "Đợt thi CĐR tháng 02/2026", ExamDate = today.AddMonths(-1), Status = BatchStatus.Published, RegulationPolicy = policies[1] },
                new ExamBatch { Code = "CĐR-2025-12", Name = "Đợt thi CĐR tháng 12/2025", ExamDate = today.AddMonths(-3), Status = BatchStatus.Locked, RegulationPolicy = policies[0] }
            };
            db.ExamBatches.AddRange(batches);

            for (var i = 1; i <= 20; i++)
            {
                var student = new Student
                {
                    StudentNumber = $"2221050{i:000}",
                    FullName = $"Sinh viên HUMG {i:00}",
                    Cohort = i <= 10 ? "K68" : "K69",
                    ClassName = i <= 10 ? "CNTT K68A" : "CNTT K69B",
                    Email = $"2221050{i:000}@humg.edu.vn"
                };
                db.Students.Add(student);
                if (i <= 3)
                    continue;

                var batch = i <= 12 ? batches[2] : batches[1];
                var registration = new ExamRegistration
                {
                    Student = student,
                    ExamBatch = batch,
                    FeeStatus = i % 4 == 0 ? FeeStatus.Paid : FeeStatus.Verified,
                    FinalScore = i is 7 or 8 ? null : i % 5 == 0 ? 3.5m : i % 6 == 0 ? 5.5m : 7m,
                    ResultStatus = i == 7 ? ResultStatus.Absent : i == 8 ? ResultStatus.Suspended : i % 5 == 0 ? ResultStatus.Failed : ResultStatus.Passed,
                    ResultDate = batch.ExamDate
                };
                registration.Components.Add(new ScoreComponent { Skill = "Nghe", Score = i % 5 == 0 ? 3.5m : 7m });
                registration.Components.Add(new ScoreComponent { Skill = "Đọc", Score = i % 5 == 0 ? 3.5m : 7m });
                db.ExamRegistrations.Add(registration);
                if (registration.ResultStatus == ResultStatus.Passed)
                    db.AchievementRecords.Add(new AchievementRecord { Student = student, ExamRegistration = registration, AchievedOn = batch.ExamDate, ExpiresOn = batch.ExamDate.AddMonths(60) });
                else if (i % 2 == 0)
                    db.ComponentReservations.Add(new ComponentReservation { Student = student, Skill = "Đọc", Score = 6m, ExpiresOn = batch.ExamDate.AddMonths(i == 10 ? -30 : 12) });
            }
            await db.SaveChangesAsync();
        }

        var demoStudent = await db.Students.OrderBy(x => x.Id).Skip(3).FirstAsync();
        var studentUser = await users.FindByEmailAsync(demoStudent.Email);
        if (studentUser is null)
        {
            studentUser = new AppUser { UserName = demoStudent.Email, Email = demoStudent.Email, StudentId = demoStudent.Id, EmailConfirmed = true };
            var result = await users.CreateAsync(studentUser, "Student123!");
            if (!result.Succeeded)
                throw new InvalidOperationException(string.Join("; ", result.Errors.Select(x => x.Description)));
        }
        if (!await users.IsInRoleAsync(studentUser, Roles.Student))
            await users.AddToRoleAsync(studentUser, Roles.Student);
        if (!await db.AppealRequests.AnyAsync())
        {
            var registration = await db.ExamRegistrations.Include(x => x.ExamBatch)
                .Where(x => x.ExamBatch!.Status == BatchStatus.Published && x.FinalScore != null)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();
            if (registration is not null)
            {
                var appeal = new AppealRequest { ExamRegistrationId = registration.Id, PreviousScore = registration.FinalScore!.Value, Reason = "Đề nghị kiểm tra lại kết quả bài thi.", Status = AppealStatus.Pending };
                db.AppealRequests.Add(appeal);
                await db.SaveChangesAsync();
                db.AuditLogs.Add(new AuditLog { Action = "AppealSubmitted", EntityName = nameof(AppealRequest), EntityId = appeal.Id.ToString(), Details = $"Điểm trước phúc khảo: {appeal.PreviousScore}", Actor = "seed" });
                await db.SaveChangesAsync();
            }
        }
    }

    private static async Task CreateDemoUser(UserManager<AppUser> users, string email, string password, string role)
    {
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            user = new AppUser { UserName = email, Email = email, EmailConfirmed = true };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
                throw new InvalidOperationException(string.Join("; ", result.Errors.Select(x => x.Description)));
        }
        if (!await users.IsInRoleAsync(user, role))
            await users.AddToRoleAsync(user, role);
    }
}
