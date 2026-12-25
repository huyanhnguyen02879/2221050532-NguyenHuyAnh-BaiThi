using System.Collections.Concurrent;
using System.Globalization;
using baithi.Domain;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace baithi.Infrastructure;

public sealed record ImportRow(int RowNumber, string StudentNumber, decimal? Listening, decimal? Reading, decimal? Writing, decimal? Speaking, string? Error, ResultStatus? AttendanceStatus = null)
{
    public bool IsValid => Error is null;
}

public sealed record ImportPreview(string Token, IReadOnlyList<ImportRow> Rows);

public sealed class ExcelImportService
{
    private readonly ConcurrentDictionary<string, (DateTime Expires, List<ImportRow> Rows, int BatchId, string Actor)> _previews = new();

    public ImportPreview Preview(Stream file, int batchId, string actor)
    {
        using var workbook = new XLWorkbook(file);
        var sheet = workbook.Worksheets.FirstOrDefault() ?? throw new InvalidDataException("Tệp Excel không có trang tính.");
        var rows = new List<ImportRow>();
        var headerCells = sheet.Row(1).CellsUsed().Select(cell => (Name: NormalizeHeader(cell.GetString()), Column: cell.Address.ColumnNumber)).ToList();
        if (headerCells.GroupBy(x => x.Name).Any(group => group.Count() > 1))
            throw new InvalidDataException("Tệp có tên cột bị trùng.");
        var headers = headerCells.ToDictionary(x => x.Name, x => x.Column);
        var required = new[] { "mssv", "nghe", "doc", "viet", "noi" };
        if (required.Any(key => !headers.ContainsKey(key)))
            throw new InvalidDataException("Tệp cần có các cột: MSSV, Nghe, Doc, Viet, Noi.");

        foreach (var row in sheet.RowsUsed().Skip(1))
        {
            var number = row.Cell(headers["mssv"]).GetString().Trim();
            if (string.IsNullOrWhiteSpace(number))
                continue;
            ResultStatus? attendance = null;
            if (headers.TryGetValue("trangthai", out var statusColumn))
            {
                var status = row.Cell(statusColumn).GetString().Trim().ToLowerInvariant();
                attendance = status switch
                {
                    "vắng" or "vang" or "absent" => ResultStatus.Absent,
                    "đình chỉ" or "dinh chi" or "suspended" => ResultStatus.Suspended,
                    "" => null,
                    _ => ResultStatus.Failed
                };
            }
            if (attendance == ResultStatus.Failed)
                rows.Add(new ImportRow(row.RowNumber(), number, null, null, null, null, "Trạng thái chỉ nhận Vắng hoặc Đình chỉ; kết quả đạt/không đạt được hệ thống tự tính."));
            if (attendance == ResultStatus.Failed)
                continue;
            var parsed = new Dictionary<string, decimal?>();
            string? error = null;
            if (attendance is not (ResultStatus.Absent or ResultStatus.Suspended))
            {
                foreach (var key in required.Skip(1))
                {
                    var cell = row.Cell(headers[key]);
                    if (!decimal.TryParse(cell.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var score) &&
                        !decimal.TryParse(cell.GetString(), NumberStyles.Number, CultureInfo.GetCultureInfo("vi-VN"), out score) &&
                        !cell.TryGetValue(out score))
                    {
                        error = $"Điểm {key} không hợp lệ.";
                        break;
                    }
                    if (score < 0 || score > 10)
                    {
                        error = $"Điểm {key} phải từ 0 đến 10.";
                        break;
                    }
                    parsed[key] = score;
                }
            }
            rows.Add(new ImportRow(row.RowNumber(), number, parsed.GetValueOrDefault("nghe"), parsed.GetValueOrDefault("doc"),
                parsed.GetValueOrDefault("viet"), parsed.GetValueOrDefault("noi"), error, attendance));
        }
        if (rows.Count == 0)
            throw new InvalidDataException("Tệp không có dòng dữ liệu sinh viên.");

        var token = Guid.NewGuid().ToString("N");
        _previews[token] = (DateTime.UtcNow.AddMinutes(20), rows, batchId, actor);
        RemoveExpired();
        return new ImportPreview(token, rows);
    }

    public IReadOnlyList<ImportRow> ConsumeValidRows(string token, int batchId, string actor)
    {
        if (!_previews.TryGetValue(token, out var preview) || preview.Expires < DateTime.UtcNow)
            throw new InvalidOperationException("Bản xem trước không tồn tại hoặc đã hết hạn. Vui lòng tải lại tệp.");
        if (preview.BatchId != batchId || !preview.Actor.Equals(actor, StringComparison.Ordinal))
            throw new InvalidOperationException("Bản xem trước không thuộc đợt thi hoặc tài khoản hiện tại.");
        if (!_previews.TryRemove(token, out preview))
            throw new InvalidOperationException("Bản xem trước đã được sử dụng.");
        return preview.Rows.Where(x => x.IsValid).ToList();
    }

    public void UpdatePreview(string token, IReadOnlyList<ImportRow> rows)
    {
        if (!_previews.TryGetValue(token, out var item) || item.Expires < DateTime.UtcNow)
            throw new InvalidOperationException("Bản xem trước đã hết hạn. Vui lòng tải lại tệp.");
        _previews[token] = (item.Expires, rows.ToList(), item.BatchId, item.Actor);
    }

    private void RemoveExpired()
    {
        foreach (var item in _previews.Where(x => x.Value.Expires < DateTime.UtcNow))
            _previews.TryRemove(item.Key, out _);
    }

    private static string NormalizeHeader(string value) => value.Trim().ToLowerInvariant() switch
    {
        "mã sv" or "mã sinh viên" or "studentnumber" => "mssv",
        "reading" => "doc",
        "writing" => "viet",
        "speaking" => "noi",
        "listening" => "nghe",
        "trạng thái" or "trang thai" => "trangthai",
        _ => value.Trim().ToLowerInvariant()
    };
}

public sealed class ResultEntryService(ExamDbContext db)
{
    public async Task<ExamRegistration> SaveScoresAsync(
        int batchId,
        Student student,
        IReadOnlyCollection<SkillScore> scores,
        ResultStatus? attendance = null,
        CancellationToken cancellationToken = default)
    {
        var batch = await db.ExamBatches.Include(x => x.RegulationPolicy).SingleAsync(x => x.Id == batchId, cancellationToken);
        BatchStateMachine.EnsureEditable(batch.Status);
        if (batch.Status != BatchStatus.Draft)
            throw new InvalidOperationException("Chỉ được nhập hoặc sửa điểm khi đợt thi ở trạng thái Nháp.");
        var isAttendanceException = attendance is ResultStatus.Absent or ResultStatus.Suspended;
        if (attendance.HasValue && !isAttendanceException)
            throw new ArgumentException("Trạng thái có mặt không được nhập thủ công; hệ thống tự tính Đạt, Không đạt hoặc Bảo lưu.", nameof(attendance));
        var expectedSkills = new[] { "Nghe", "Đọc", "Viết", "Nói" };
        if (!isAttendanceException &&
            (scores.Count != expectedSkills.Length ||
             expectedSkills.Except(scores.Select(x => x.Skill), StringComparer.OrdinalIgnoreCase).Any() ||
             scores.Any(x => x.Score < 0 || x.Score > 10) ||
             scores.Select(x => x.Skill).Distinct(StringComparer.OrdinalIgnoreCase).Count() != scores.Count))
            throw new ArgumentException("Điểm phải từ 0 đến 10 và không được trùng kỹ năng.", nameof(scores));
        var registration = await db.ExamRegistrations.Include(x => x.Components)
            .SingleOrDefaultAsync(x => x.ExamBatchId == batchId && x.StudentId == student.Id, cancellationToken);
        if (registration is null)
            throw new InvalidOperationException("Sinh viên chưa đăng ký đợt thi.");
        if (registration.FeeStatus != FeeStatus.Verified)
            throw new InvalidOperationException("Chỉ được nhập điểm khi lệ phí đã được xác minh.");
        if (isAttendanceException)
        {
            db.ScoreComponents.RemoveRange(registration.Components);
            registration.Components.Clear();
        }
        if (!isAttendanceException)
            foreach (var score in scores)
            {
                var existing = registration.Components.SingleOrDefault(x => x.Skill == score.Skill);
                if (existing is null)
                    registration.Components.Add(new ScoreComponent { Skill = score.Skill, Score = score.Score });
                else
                    existing.Score = score.Score;
            }

        var activeReservations = await db.ComponentReservations.Where(x => x.StudentId == student.Id && x.ExpiresOn >= batch.ExamDate).ToListAsync(cancellationToken);
        var evaluation = RuleEngine.Evaluate(registration.Components.Select(x => new SkillScore(x.Skill, x.Score)), activeReservations,
            batch.RegulationPolicy!, batch.ExamDate, attendance);
        registration.FinalScore = evaluation.FinalScore;
        registration.ResultStatus = evaluation.Status;
        registration.ResultDate = batch.ExamDate;
        if (evaluation.Status == ResultStatus.Passed)
        {
            var achievement = await db.AchievementRecords.SingleOrDefaultAsync(x => x.ExamRegistrationId == registration.Id, cancellationToken);
            if (achievement is null)
                db.AchievementRecords.Add(new AchievementRecord { StudentId = student.Id, ExamRegistration = registration, AchievedOn = batch.ExamDate, ExpiresOn = evaluation.ExpiresOn!.Value });
            else
            {
                achievement.AchievedOn = batch.ExamDate;
                achievement.ExpiresOn = evaluation.ExpiresOn!.Value;
            }
            var reservations = await db.ComponentReservations.Where(x => x.StudentId == student.Id).ToListAsync(cancellationToken);
            db.ComponentReservations.RemoveRange(reservations);
        }
        else
        {
            var achievement = await db.AchievementRecords.SingleOrDefaultAsync(x => x.ExamRegistrationId == registration.Id, cancellationToken);
            if (achievement is not null)
                db.AchievementRecords.Remove(achievement);
            if (!isAttendanceException)
            {
                var reservations = await db.ComponentReservations.Where(x => x.StudentId == student.Id && x.ExpiresOn >= batch.ExamDate).ToListAsync(cancellationToken);
                foreach (var score in scores)
                {
                    var existing = reservations.SingleOrDefault(x => x.Skill.Equals(score.Skill, StringComparison.OrdinalIgnoreCase));
                    if (score.Score >= batch.RegulationPolicy!.MinimumComponentScore)
                    {
                        if (existing is null)
                            db.ComponentReservations.Add(new ComponentReservation { StudentId = student.Id, Skill = score.Skill, Score = score.Score, ExpiresOn = batch.ExamDate.AddMonths(batch.RegulationPolicy.ComponentReservationMonths) });
                        else
                        {
                            existing.Score = score.Score;
                            existing.ExpiresOn = batch.ExamDate.AddMonths(batch.RegulationPolicy.ComponentReservationMonths);
                        }
                    }
                    else if (existing is not null)
                        db.ComponentReservations.Remove(existing);
                }
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        return registration;
    }
}

public sealed class AppealService(ExamDbContext db)
{
    public async Task<AppealRequest> SubmitAsync(int registrationId, int studentId, string reason, string actor = "", CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Vui lòng nhập lý do phúc khảo.", nameof(reason));
        var registration = await db.ExamRegistrations.Include(x => x.ExamBatch)
            .SingleOrDefaultAsync(x => x.Id == registrationId && x.StudentId == studentId, cancellationToken)
            ?? throw new InvalidOperationException("Không tìm thấy kết quả của sinh viên.");
        if (registration.ExamBatch!.Status is not (BatchStatus.Published or BatchStatus.Locked))
            throw new InvalidOperationException("Chỉ được phúc khảo kết quả đã công bố.");
        if (registration.FinalScore is null)
            throw new InvalidOperationException("Kết quả chưa có điểm để phúc khảo.");
        if (await db.AppealRequests.AnyAsync(x => x.ExamRegistrationId == registrationId && x.Status == AppealStatus.Pending, cancellationToken))
            throw new InvalidOperationException("Kết quả này đã có yêu cầu phúc khảo đang chờ xử lý.");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var appeal = new AppealRequest { ExamRegistrationId = registrationId, PreviousScore = registration.FinalScore.Value, Reason = reason.Trim() };
        db.AppealRequests.Add(appeal);
        await db.SaveChangesAsync(cancellationToken);
        AddAudit("AppealSubmitted", appeal, $"Điểm trước phúc khảo: {appeal.PreviousScore}", actor);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return appeal;
    }

    public async Task ReviewAsync(int appealId, bool approve, decimal? newScore, string actor, CancellationToken cancellationToken = default)
    {
        var appeal = await db.AppealRequests.Include(x => x.ExamRegistration).ThenInclude(x => x!.ExamBatch)
            .SingleOrDefaultAsync(x => x.Id == appealId, cancellationToken)
            ?? throw new InvalidOperationException("Không tìm thấy yêu cầu phúc khảo.");
        if (appeal.Status != AppealStatus.Pending)
            throw new InvalidOperationException("Yêu cầu này đã được xử lý.");
        if (approve && (newScore is null || newScore < 0 || newScore > 10))
            throw new ArgumentOutOfRangeException(nameof(newScore), "Điểm mới phải từ 0 đến 10.");

        appeal.Status = approve ? AppealStatus.Approved : AppealStatus.Rejected;
        appeal.NewScore = approve ? newScore : null;
        appeal.ApprovedBy = actor;
        appeal.ApprovedAt = DateTime.UtcNow;
        if (approve)
        {
            appeal.ExamRegistration!.FinalScore = newScore;
            var policy = await db.RegulationPolicies.FindAsync([appeal.ExamRegistration.ExamBatch!.RegulationPolicyId], cancellationToken);
            appeal.ExamRegistration.ResultStatus = newScore >= policy!.PassingScore ? ResultStatus.Passed : ResultStatus.Failed;
            var achievement = await db.AchievementRecords.SingleOrDefaultAsync(x => x.ExamRegistrationId == appeal.ExamRegistration.Id, cancellationToken);
            if (appeal.ExamRegistration.ResultStatus == ResultStatus.Passed)
            {
                var expires = appeal.ExamRegistration.ResultDate!.Value.AddMonths(policy.AchievementValidityMonths);
                if (achievement is null)
                    db.AchievementRecords.Add(new AchievementRecord { StudentId = appeal.ExamRegistration.StudentId, ExamRegistrationId = appeal.ExamRegistration.Id, AchievedOn = appeal.ExamRegistration.ResultDate.Value, ExpiresOn = expires });
                else
                    achievement.ExpiresOn = expires;
            }
            else if (achievement is not null)
                db.AchievementRecords.Remove(achievement);
        }
        AddAudit(approve ? "AppealApproved" : "AppealRejected", appeal,
            $"Điểm: {appeal.PreviousScore} -> {appeal.NewScore?.ToString(CultureInfo.InvariantCulture) ?? "(giữ nguyên)"}; lý do: {appeal.Reason}", actor);
        await db.SaveChangesAsync(cancellationToken);
    }

    private void AddAudit(string action, AppealRequest appeal, string details, string actor) =>
        db.AuditLogs.Add(new AuditLog { Action = action, EntityName = nameof(AppealRequest), EntityId = appeal.Id.ToString(), Details = details, Actor = actor });
}

public static class ResultExcelService
{
    public static byte[] Export(IEnumerable<ExamRegistration> registrations)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("KetQua");
        var headers = new[] { "MSSV", "Họ tên", "Khóa", "Lớp", "Đợt thi", "Điểm", "Kết quả", "Hạn đạt" };
        for (var i = 0; i < headers.Length; i++)
            sheet.Cell(1, i + 1).Value = headers[i];
        var row = 2;
        foreach (var item in registrations)
        {
            sheet.Cell(row, 1).Value = item.Student!.StudentNumber;
            sheet.Cell(row, 2).Value = item.Student.FullName;
            sheet.Cell(row, 3).Value = item.Student.Cohort;
            sheet.Cell(row, 4).Value = item.Student.ClassName;
            sheet.Cell(row, 5).Value = item.ExamBatch!.Name;
            sheet.Cell(row, 6).Value = item.FinalScore;
            sheet.Cell(row, 7).Value = item.ResultStatus?.ToString();
            sheet.Cell(row, 8).Value = item.Student.Achievements.OrderByDescending(x => x.ExpiresOn).FirstOrDefault()?.ExpiresOn.ToString("yyyy-MM-dd");
            row++;
        }
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
