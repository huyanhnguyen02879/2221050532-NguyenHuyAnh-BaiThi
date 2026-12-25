using baithi.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace baithi.Infrastructure;

public sealed class ExamDbContext(DbContextOptions<ExamDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Student> Students => Set<Student>();
    public DbSet<RegulationPolicy> RegulationPolicies => Set<RegulationPolicy>();
    public DbSet<ExamBatch> ExamBatches => Set<ExamBatch>();
    public DbSet<ExamRegistration> ExamRegistrations => Set<ExamRegistration>();
    public DbSet<ScoreComponent> ScoreComponents => Set<ScoreComponent>();
    public DbSet<AchievementRecord> AchievementRecords => Set<AchievementRecord>();
    public DbSet<ComponentReservation> ComponentReservations => Set<ComponentReservation>();
    public DbSet<AppealRequest> AppealRequests => Set<AppealRequest>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<Student>().HasIndex(x => x.StudentNumber).IsUnique();
        builder.Entity<ExamBatch>().HasIndex(x => x.Code).IsUnique();
        builder.Entity<ExamRegistration>().HasIndex(x => new { x.StudentId, x.ExamBatchId }).IsUnique();
        builder.Entity<ScoreComponent>().HasIndex(x => new { x.ExamRegistrationId, x.Skill }).IsUnique();
        builder.Entity<RegulationPolicy>().Property(x => x.PassingScore).HasPrecision(4, 2);
        builder.Entity<ScoreComponent>().Property(x => x.Score).HasPrecision(4, 2);
    }
}
