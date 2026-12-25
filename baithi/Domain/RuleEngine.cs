namespace baithi.Domain;

public sealed record SkillScore(string Skill, decimal Score);
public sealed record Evaluation(ResultStatus Status, decimal? FinalScore, DateOnly? ExpiresOn);

public static class RuleEngine
{
    public static Evaluation Evaluate(
        IEnumerable<SkillScore> currentScores,
        IEnumerable<ComponentReservation> activeReservations,
        RegulationPolicy policy,
        DateOnly examDate,
        ResultStatus? attendance = null)
    {
        if (attendance is ResultStatus.Absent or ResultStatus.Suspended)
            return new Evaluation(attendance.Value, null, null);

        var merged = activeReservations
            .Where(x => x.ExpiresOn >= examDate)
            .GroupBy(x => x.Skill, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ExpiresOn).First().Score, StringComparer.OrdinalIgnoreCase);
        foreach (var component in currentScores)
            merged[component.Skill] = component.Score;

        if (merged.Count == 0)
            return new Evaluation(ResultStatus.Failed, null, null);

        var finalScore = decimal.Round(merged.Values.Average(), 2, MidpointRounding.AwayFromZero);
        var anyPassingSkill = merged.Values.Any(score => score >= policy.MinimumComponentScore);
        var passed = merged.Values.All(score => score >= policy.MinimumComponentScore) && finalScore >= policy.PassingScore;
        if (!passed)
            return new Evaluation(anyPassingSkill ? ResultStatus.Reserved : ResultStatus.Failed, finalScore, null);

        return new Evaluation(ResultStatus.Passed, finalScore, examDate.AddMonths(policy.AchievementValidityMonths));
    }

    public static IReadOnlyList<ComponentReservation> GetReservations(
        IEnumerable<SkillScore> scores,
        RegulationPolicy policy,
        DateOnly examDate) =>
        scores.Where(x => x.Score >= policy.MinimumComponentScore)
            .Select(x => new ComponentReservation
            {
                Skill = x.Skill,
                Score = x.Score,
                ExpiresOn = examDate.AddMonths(policy.ComponentReservationMonths)
            }).ToList();
}

public static class BatchStateMachine
{
    public static BatchStatus Transition(BatchStatus current, BatchStatus next)
    {
        var allowed = (current, next) switch
        {
            (BatchStatus.Draft, BatchStatus.PendingReview) => true,
            (BatchStatus.PendingReview, BatchStatus.Published) => true,
            (BatchStatus.Published, BatchStatus.Locked) => true,
            _ => false
        };
        if (!allowed)
            throw new InvalidOperationException($"Không thể chuyển đợt thi từ {current} sang {next}.");
        return next;
    }

    public static void EnsureEditable(BatchStatus status)
    {
        if (status == BatchStatus.Locked)
            throw new InvalidOperationException("Đợt thi đã khóa sổ, không thể sửa điểm.");
    }
}

public static class FeeStateMachine
{
    public static FeeStatus Transition(FeeStatus current, FeeStatus next) => (current, next) switch
    {
        (FeeStatus.Unpaid, FeeStatus.Paid) => FeeStatus.Paid,
        (FeeStatus.Paid, FeeStatus.Verified) => FeeStatus.Verified,
        _ => throw new InvalidOperationException($"Không thể chuyển lệ phí từ {current} sang {next}.")
    };
}
