using iD_Develops.Utilities;

namespace iD_Develops.Tests.Utilities;

public sealed class PublicLevelTestAdviceTests
{
    [Theory]
    [InlineData(0, "CourseAdviceContact", true)]
    [InlineData(44, "CourseAdviceContact", true)]
    [InlineData(44.99, "CourseAdviceContact", true)]
    [InlineData(45, "CourseAdvicePractice", false)]
    [InlineData(50, "CourseAdvicePractice", false)]
    [InlineData(50.5, "CourseAdvicePractice", false)]
    [InlineData(51, "CourseAdviceReady", false)]
    [InlineData(60, "CourseAdviceReady", false)]
    public void AdviceUsesRawPointBoundariesForBothLevels(double score, string expectedKey, bool contact)
    {
        var a1 = PublicLevelTestAdvice.Resolve(PublicLevelTests.A1Slug, score);
        var a2 = PublicLevelTestAdvice.Resolve(PublicLevelTests.A2Slug, score);
        Assert.Equal(new PublicLevelTestAdvice("A1", "A1-A2", expectedKey, contact), a1);
        Assert.Equal(new PublicLevelTestAdvice("A2", "A2-B1", expectedKey, contact), a2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ordinary-course-exam")]
    public void OtherExamsDoNotReceivePublicLevelTestAdvice(string? slug)
        => Assert.Null(PublicLevelTestAdvice.Resolve(slug, 60));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteScoresDoNotProduceARecommendation(double score)
        => Assert.Null(PublicLevelTestAdvice.Resolve(PublicLevelTests.A1Slug, score));

    [Fact]
    public void HistoricalA1DesignationAndNormalizedA2DesignationRemainSupported()
    {
        Assert.Equal("A1", PublicLevelTestAdvice.Resolve("level-test", 51)!.Level);
        Assert.Equal("A2", PublicLevelTestAdvice.Resolve(" LEVEL-TEST-A2 ", 51)!.Level);
    }
}
