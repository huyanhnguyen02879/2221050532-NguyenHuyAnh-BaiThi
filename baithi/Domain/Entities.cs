using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
using System.ComponentModel.DataAnnotations;

namespace baithi.Domain;

public static class Roles
{
    public const string Admin = "Admin";
    public const string ExamStaff = "ExamStaff";
    public const string AcademicOffice = "AcademicOffice";
    public const string Student = "Student";
    public const string Staff = Admin + "," + ExamStaff;

    public static bool IsStaff(ClaimsPrincipal user) => user.IsInRole(Admin) || user.IsInRole(ExamStaff);
}

public static class StudentVisibility
{
    public static IQueryable<ExamRegistration> Restrict(
        IQueryable<ExamRegistration> registrations,
        bool isStudent,
        int? ownStudentId) =>
        !isStudent ? registrations : ownStudentId.HasValue
            ? registrations.Where(x => x.StudentId == ownStudentId.Value)
            : registrations.Where(_ => false);
}

public enum BatchStatus { Draft, PendingReview, Published, Locked }
public enum FeeStatus { Unpaid, Paid, Verified }
public enum ResultStatus { Passed, Failed, Absent, Suspended, Reserved }
public enum AppealStatus { Pending, Approved, Rejected }

public static class StatusText
{
    public static string Vietnamese(this BatchStatus status) => status switch
    {
        BatchStatus.Draft => "Nháp",
        BatchStatus.PendingReview => "Chờ duyệt",
        BatchStatus.Published => "Đã công bố",
        BatchStatus.Locked => "Đã khóa",
        _ => status.ToString()
    };

    public static string Vietnamese(this FeeStatus status) => status switch
    {
        FeeStatus.Unpaid => "Chưa nộp",
        FeeStatus.Paid => "Đã nộp",
        FeeStatus.Verified => "Đã xác minh",
        _ => status.ToString()
    };

    public static string Vietnamese(this ResultStatus status) => status switch
    {
        ResultStatus.Passed => "Đạt",
        ResultStatus.Failed => "Không đạt",
        ResultStatus.Absent => "Vắng",
        ResultStatus.Suspended => "Đình chỉ",
        ResultStatus.Reserved => "Bảo lưu",
        _ => status.ToString()
    };

    public static string Vietnamese(this AppealStatus status) => status switch
    {
        AppealStatus.Pending => "Chờ xử lý",
        AppealStatus.Approved => "Đã duyệt",
        AppealStatus.Rejected => "Từ chối",
        _ => status.ToString()
    };
}

public sealed class AppUser : IdentityUser
{
    public int? StudentId { get; set; }
}

public sealed class RegulationPolicy
{
    public int Id { get; set; }
    [MaxLength(100)] public string DecisionNumber { get; set; } = "";
    [MaxLength(30)] public string AppliesToCohort { get; set; } = "";
    public decimal PassingScore { get; set; } = 5m;
    public decimal MinimumComponentScore { get; set; } = 4m;
    public int AchievementValidityMonths { get; set; } = 60;
    public int ComponentReservationMonths { get; set; } = 24;
    [MaxLength(10)] public string FeeCode { get; set; } = "MS02";
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public ICollection<ExamBatch> ExamBatches { get; set; } = new List<ExamBatch>();
}

public sealed class Student
{
    public int Id { get; set; }
    [MaxLength(20)] public string StudentNumber { get; set; } = "";
    [MaxLength(120)] public string FullName { get; set; } = "";
    [MaxLength(30)] public string Cohort { get; set; } = "";
    [MaxLength(50)] public string ClassName { get; set; } = "";
    [MaxLength(160)] public string Email { get; set; } = "";
    public ICollection<ExamRegistration> Registrations { get; set; } = new List<ExamRegistration>();
    public ICollection<AchievementRecord> Achievements { get; set; } = new List<AchievementRecord>();
    public ICollection<ComponentReservation> Reservations { get; set; } = new List<ComponentReservation>();
}

public sealed class ExamBatch
{
    public int Id { get; set; }
    [MaxLength(30)] public string Code { get; set; } = "";
    [MaxLength(120)] public string Name { get; set; } = "";
    public DateOnly ExamDate { get; set; }
    public BatchStatus Status { get; set; }
    public int RegulationPolicyId { get; set; }
    public RegulationPolicy? RegulationPolicy { get; set; }
    public ICollection<ExamRegistration> Registrations { get; set; } = new List<ExamRegistration>();
}

public sealed class ExamRegistration
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public Student? Student { get; set; }
    public int ExamBatchId { get; set; }
    public ExamBatch? ExamBatch { get; set; }
    public FeeStatus FeeStatus { get; set; }
    public decimal? FinalScore { get; set; }
    public ResultStatus? ResultStatus { get; set; }
    public DateOnly? ResultDate { get; set; }
    public ICollection<ScoreComponent> Components { get; set; } = new List<ScoreComponent>();
    public ICollection<AppealRequest> Appeals { get; set; } = new List<AppealRequest>();
}

public sealed class ScoreComponent
{
    public int Id { get; set; }
    public int ExamRegistrationId { get; set; }
    public ExamRegistration? ExamRegistration { get; set; }
    [MaxLength(40)] public string Skill { get; set; } = "";
    public decimal Score { get; set; }
}

public sealed class AchievementRecord
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public Student? Student { get; set; }
    public int ExamRegistrationId { get; set; }
    public ExamRegistration? ExamRegistration { get; set; }
    public DateOnly AchievedOn { get; set; }
    public DateOnly ExpiresOn { get; set; }
}

public sealed class ComponentReservation
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public Student? Student { get; set; }
    [MaxLength(40)] public string Skill { get; set; } = "";
    public decimal Score { get; set; }
    public DateOnly ExpiresOn { get; set; }
}

public sealed class AppealRequest
{
    public int Id { get; set; }
    public int ExamRegistrationId { get; set; }
    public ExamRegistration? ExamRegistration { get; set; }
    public decimal PreviousScore { get; set; }
    public decimal? NewScore { get; set; }
    [MaxLength(1000)] public string Reason { get; set; } = "";
    public AppealStatus Status { get; set; } = AppealStatus.Pending;
    [MaxLength(256)] public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class AuditLog
{
    public int Id { get; set; }
    [MaxLength(100)] public string Action { get; set; } = "";
    [MaxLength(100)] public string EntityName { get; set; } = "";
    [MaxLength(100)] public string EntityId { get; set; } = "";
    [MaxLength(1000)] public string Details { get; set; } = "";
    [MaxLength(256)] public string Actor { get; set; } = "";
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}
