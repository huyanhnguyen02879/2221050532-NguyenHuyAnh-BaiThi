using baithi.Domain;
using baithi.Infrastructure;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace baithi.Tests;

public sealed class WorkflowTests
{
    [Fact]
    public void ExcelPreview_ReportsInvalidRowsAndCommitsOnlyValidRows()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Scores");
        var headers = new[] { "MSSV", "Nghe", "Doc", "Viet", "Noi", "Trạng thái" };
        for (var i = 0; i < headers.Length; i++)
            sheet.Cell(1, i + 1).Value = headers[i];
        sheet.Cell(2, 1).Value = "SV001";
        sheet.Cell(2, 2).Value = 7;
        sheet.Cell(2, 3).Value = 6;
        sheet.Cell(2, 4).Value = 5;
        sheet.Cell(2, 5).Value = 8;
        sheet.Cell(3, 1).Value = "SV002";
        sheet.Cell(3, 2).Value = 11;
        sheet.Cell(3, 3).Value = 6;
        sheet.Cell(3, 4).Value = 5;
        sheet.Cell(3, 5).Value = 8;
        sheet.Cell(4, 1).Value = "SV003";
        sheet.Cell(4, 6).Value = "Vắng";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var service = new ExcelImportService();
        var preview = service.Preview(stream, 10, "staff@test.vn");

        Assert.Equal(3, preview.Rows.Count);
        Assert.True(preview.Rows[0].IsValid);
        Assert.Contains("0 đến 10", preview.Rows[1].Error);
        Assert.Equal(ResultStatus.Absent, preview.Rows[2].AttendanceStatus);
        Assert.Throws<InvalidOperationException>(() => service.ConsumeValidRows(preview.Token, 11, "staff@test.vn"));
        Assert.Throws<InvalidOperationException>(() => service.ConsumeValidRows(preview.Token, 10, "other@test.vn"));
        Assert.Equal(new[] { "SV001", "SV003" }, service.ConsumeValidRows(preview.Token, 10, "staff@test.vn").Select(x => x.StudentNumber));
        Assert.Throws<InvalidOperationException>(() => service.ConsumeValidRows(preview.Token, 10, "staff@test.vn"));
    }

    [Fact]
    public async Task AppealReview_PreservesPreviousScoreAndWritesAuditLog()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ExamDbContext>().UseSqlite(connection).Options;
        await using var db = new ExamDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var student = new Student { StudentNumber = "SV-100", FullName = "Test Student", Cohort = "K68", ClassName = "CNTT", Email = "sv@test.vn" };
        var policy = new RegulationPolicy { DecisionNumber = "QĐ-TEST", AppliesToCohort = "K68", EffectiveFrom = new DateOnly(2024, 1, 1) };
        var batch = new ExamBatch { Code = "TEST-01", Name = "Đợt test", Status = BatchStatus.Published, ExamDate = new DateOnly(2026, 1, 1), RegulationPolicy = policy };
        var registration = new ExamRegistration { Student = student, ExamBatch = batch, FinalScore = 4m, ResultStatus = ResultStatus.Failed, ResultDate = batch.ExamDate, FeeStatus = FeeStatus.Verified };
        db.ExamRegistrations.Add(registration);
        await db.SaveChangesAsync();
        var service = new AppealService(db);

        var appeal = await service.SubmitAsync(registration.Id, student.Id, "Đề nghị kiểm tra lại bài thi của tôi.", "student@test.vn");
        await service.ReviewAsync(appeal.Id, approve: true, newScore: 6m, actor: "staff@test.vn");

        var savedAppeal = await db.AppealRequests.SingleAsync();
        Assert.Equal(4m, savedAppeal.PreviousScore);
        Assert.Equal(6m, savedAppeal.NewScore);
        Assert.Equal("staff@test.vn", savedAppeal.ApprovedBy);
        Assert.Equal(AppealStatus.Approved, savedAppeal.Status);
        Assert.Equal(6m, (await db.ExamRegistrations.SingleAsync()).FinalScore);
        Assert.Equal(2, await db.AuditLogs.CountAsync());
        Assert.Equal("student@test.vn", (await db.AuditLogs.OrderBy(x => x.Id).FirstAsync()).Actor);
        Assert.Contains(await db.AuditLogs.Select(x => x.EntityId).ToListAsync(), x => x == appeal.Id.ToString());
    }

    [Fact]
    public async Task AppealCannotBeSubmittedForAnotherStudentsRegistration()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ExamDbContext>().UseSqlite(connection).Options;
        await using var db = new ExamDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var student = new Student { StudentNumber = "SV-200", FullName = "Private Student", Cohort = "K68", ClassName = "CNTT", Email = "private@test.vn" };
        var batch = new ExamBatch { Code = "TEST-02", Name = "Đợt test", Status = BatchStatus.Published, ExamDate = new DateOnly(2026, 1, 1), RegulationPolicy = new RegulationPolicy { DecisionNumber = "QĐ", AppliesToCohort = "K68" } };
        var registration = new ExamRegistration { Student = student, ExamBatch = batch, FinalScore = 7m, ResultStatus = ResultStatus.Passed };
        db.ExamRegistrations.Add(registration);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new AppealService(db).SubmitAsync(registration.Id, student.Id + 1, "Tôi đề nghị phúc khảo điểm thi này."));
    }

    [Fact]
    public async Task AttendanceAbsenceClearsScoresAndDoesNotCreateAnAchievement()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ExamDbContext>().UseSqlite(connection).Options;
        await using var db = new ExamDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var student = new Student { StudentNumber = "SV-300", FullName = "Absent Student", Cohort = "K68", ClassName = "CNTT", Email = "absent@test.vn" };
        var policy = new RegulationPolicy { DecisionNumber = "QĐ-ABS", AppliesToCohort = "K68", EffectiveFrom = new DateOnly(2024, 1, 1) };
        var batch = new ExamBatch { Code = "TEST-03", Name = "Đợt test", Status = BatchStatus.Draft, ExamDate = new DateOnly(2026, 1, 1), RegulationPolicy = policy };
        var registration = new ExamRegistration
        {
            Student = student,
            ExamBatch = batch,
            FeeStatus = FeeStatus.Verified,
            Components = [new ScoreComponent { Skill = "Nghe", Score = 8m }]
        };
        db.ExamRegistrations.Add(registration);
        await db.SaveChangesAsync();

        await new ResultEntryService(db).SaveScoresAsync(batch.Id, student, [], ResultStatus.Absent);

        var saved = await db.ExamRegistrations.Include(x => x.Components).SingleAsync();
        Assert.Equal(ResultStatus.Absent, saved.ResultStatus);
        Assert.Null(saved.FinalScore);
        Assert.Empty(saved.Components);
    }

    [Fact]
    public void StudentControllerRequiresStudentRole()
    {
        var attribute = typeof(baithi.Controllers.StudentsController)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), inherit: true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Single();
        Assert.Equal(Roles.Student, attribute.Roles);
    }
}
