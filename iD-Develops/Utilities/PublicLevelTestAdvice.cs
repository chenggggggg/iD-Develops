namespace iD_Develops.Utilities;

public sealed record PublicLevelTestAdvice(string Level, string Course, string MessageKey, bool ContactRequired)
{
    public static PublicLevelTestAdvice? Resolve(string? publicSlug, double score)
    {
        var level = PublicLevelTests.LevelForSlug(publicSlug);
        if (level == null || !double.IsFinite(score)) return null;

        var messageKey = score >= 51 ? "CourseAdviceReady"
            : score >= 45 ? "CourseAdvicePractice" : "CourseAdviceContact";
        return new(level.ToUpperInvariant(), level == "a1" ? "A1-A2" : "A2-B1", messageKey, score < 45);
    }
}
