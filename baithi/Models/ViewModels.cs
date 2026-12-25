using System.ComponentModel.DataAnnotations;
using baithi.Domain;
using baithi.Infrastructure;

namespace baithi.Models;

public sealed class DashboardViewModel
{
    public int StudentCount { get; set; }
    public int PassCount { get; set; }
    public int ExpiringCount { get; set; }
    public int PendingAppeals { get; set; }
    public double PassRate { get; set; }
    public IReadOnlyList<ExamRegistration> RecentResults { get; set; } = [];
    public IReadOnlyList<ExamBatch> Batches { get; set; } = [];
}

public sealed class ResultsViewModel
{
    public IReadOnlyList<ExamRegistration> Results { get; set; } = [];
    public string? Search { get; set; }
    public string? Cohort { get; set; }
    public string? ClassName { get; set; }
    public int? BatchId { get; set; }
    public int Page { get; set; }
    public int TotalPages { get; set; }
    public IReadOnlyList<ExamBatch> Batches { get; set; } = [];
    public IReadOnlyList<Student> Students { get; set; } = [];
}

public sealed class LoginViewModel
{
    [Required, EmailAddress] public string Email { get; set; } = "";
    [Required, DataType(DataType.Password)] public string Password { get; set; } = "";
    public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}

public sealed class AppealViewModel
{
    public int RegistrationId { get; set; }
    [Required, StringLength(1000, MinimumLength = 10)]
    public string Reason { get; set; } = "";
}

public sealed class ImportFormViewModel
{
    public int BatchId { get; set; }
    public IFormFile? File { get; set; }
    public IReadOnlyList<ExamBatch> Batches { get; set; } = [];
    public string? Token { get; set; }
    public IReadOnlyList<ImportRow> Rows { get; set; } = [];
}

public sealed class ExamBatchFormViewModel
{
    [Required, StringLength(30)] public string Code { get; set; } = "";
    [Required, StringLength(120)] public string Name { get; set; } = "";
    public DateOnly ExamDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    [Range(1, int.MaxValue)] public int RegulationPolicyId { get; set; }
    public IReadOnlyList<RegulationPolicy> Policies { get; set; } = [];
}
