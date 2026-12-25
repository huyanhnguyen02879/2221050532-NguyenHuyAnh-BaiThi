using baithi.Domain;
using System.Security.Claims;
using Xunit;

namespace baithi.Tests;

public sealed class RuleEngineTests
{
    private static readonly RegulationPolicy Policy = new()
    {
        PassingScore = 5m,
        MinimumComponentScore = 4m,
        AchievementValidityMonths = 60,
        ComponentReservationMonths = 24
    };
    private static readonly DateOnly ExamDay = new(2026, 1, 15);

    [Fact]
    public void Evaluate_PassesWhenAverageAndEverySkillReachThreshold()
    {
        var result = RuleEngine.Evaluate([new("Nghe", 6m), new("Đọc", 5m)], [], Policy, ExamDay);
        Assert.Equal(ResultStatus.Passed, result.Status);
        Assert.Equal(5.5m, result.FinalScore);
        Assert.Equal(ExamDay.AddMonths(60), result.ExpiresOn);
    }

    [Fact]
    public void Evaluate_FailsWhenAnySkillIsBelowMinimum()
    {
        var result = RuleEngine.Evaluate([new("Nghe", 3m), new("Đọc", 3.9m)], [], Policy, ExamDay);
        Assert.Equal(ResultStatus.Failed, result.Status);
        Assert.Null(result.ExpiresOn);
    }

    [Fact]
    public void Evaluate_ReservesSkillsWhenOnlyPartOfTheResultPasses()
    {
        var result = RuleEngine.Evaluate([new("Nghe", 7m), new("Đọc", 3m)], [], Policy, ExamDay);
        Assert.Equal(ResultStatus.Reserved, result.Status);
        Assert.Equal(5m, result.FinalScore);
    }

    [Theory]
    [InlineData(ResultStatus.Absent)]
    [InlineData(ResultStatus.Suspended)]
    public void Evaluate_PreservesAttendanceStatusWithoutScore(ResultStatus status)
    {
        var result = RuleEngine.Evaluate([], [], Policy, ExamDay, status);
        Assert.Equal(status, result.Status);
        Assert.Null(result.FinalScore);
    }

    [Fact]
    public void Evaluate_CombinesActiveReservationsWithRetakeSkills()
    {
        var reservations = new[] { new ComponentReservation { Skill = "Nghe", Score = 7m, ExpiresOn = ExamDay } };
        var result = RuleEngine.Evaluate([new("Đọc", 5m)], reservations, Policy, ExamDay);
        Assert.Equal(ResultStatus.Passed, result.Status);
        Assert.Equal(6m, result.FinalScore);
    }

    [Fact]
    public void Evaluate_DoesNotUseExpiredReservation()
    {
        var reservations = new[] { new ComponentReservation { Skill = "Nghe", Score = 9m, ExpiresOn = ExamDay.AddDays(-1) } };
        var result = RuleEngine.Evaluate([new("Đọc", 6m)], reservations, Policy, ExamDay);
        Assert.Equal(6m, result.FinalScore);
        Assert.Equal(ResultStatus.Passed, result.Status);
    }

    [Fact]
    public void GetReservations_ReservesOnlyPassingSkillsForConfiguredDuration()
    {
        var result = RuleEngine.GetReservations([new("Nghe", 7m), new("Đọc", 3m)], Policy, ExamDay);
        var reservation = Assert.Single(result);
        Assert.Equal("Nghe", reservation.Skill);
        Assert.Equal(ExamDay.AddMonths(24), reservation.ExpiresOn);
    }

    [Fact]
    public void BatchStateMachine_AllowsOnlyForwardTransitions()
    {
        Assert.Equal(BatchStatus.PendingReview, BatchStateMachine.Transition(BatchStatus.Draft, BatchStatus.PendingReview));
        Assert.Equal(BatchStatus.Published, BatchStateMachine.Transition(BatchStatus.PendingReview, BatchStatus.Published));
        Assert.Equal(BatchStatus.Locked, BatchStateMachine.Transition(BatchStatus.Published, BatchStatus.Locked));
        Assert.Throws<InvalidOperationException>(() => BatchStateMachine.Transition(BatchStatus.Locked, BatchStatus.Published));
    }

    [Fact]
    public void BatchStateMachine_LockedBatchCannotBeEdited()
    {
        Assert.Throws<InvalidOperationException>(() => BatchStateMachine.EnsureEditable(BatchStatus.Locked));
        BatchStateMachine.EnsureEditable(BatchStatus.Draft);
    }

    [Fact]
    public void FeeStateMachine_RequiresPaymentBeforeVerification()
    {
        Assert.Equal(FeeStatus.Paid, FeeStateMachine.Transition(FeeStatus.Unpaid, FeeStatus.Paid));
        Assert.Equal(FeeStatus.Verified, FeeStateMachine.Transition(FeeStatus.Paid, FeeStatus.Verified));
        Assert.Throws<InvalidOperationException>(() => FeeStateMachine.Transition(FeeStatus.Unpaid, FeeStatus.Verified));
        Assert.Throws<InvalidOperationException>(() => FeeStateMachine.Transition(FeeStatus.Verified, FeeStatus.Paid));
    }

    [Fact]
    public void StudentVisibility_OnlyReturnsTheSignedInStudentsRegistrations()
    {
        var registrations = new[]
        {
            new ExamRegistration { StudentId = 2 },
            new ExamRegistration { StudentId = 9 }
        }.AsQueryable();
        var visible = StudentVisibility.Restrict(registrations, true, 9);
        Assert.Equal(9, Assert.Single(visible).StudentId);
        Assert.Empty(StudentVisibility.Restrict(registrations, true, null));
    }

    [Fact]
    public void StudentVisibility_LeavesStaffResultsUnfiltered()
    {
        var registrations = new[] { new ExamRegistration { StudentId = 2 }, new ExamRegistration { StudentId = 9 } }.AsQueryable();
        Assert.Equal(2, StudentVisibility.Restrict(registrations, false, null).Count());
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.ExamStaff)]
    public void Roles_RecognizesEachStaffRoleIndividually(string role)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));
        Assert.True(Roles.IsStaff(user));
    }
}
