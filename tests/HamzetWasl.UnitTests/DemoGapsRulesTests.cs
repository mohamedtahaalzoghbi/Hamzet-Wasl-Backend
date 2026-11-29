using HamzetWasl.Domain.Rules;
using Xunit;

namespace HamzetWasl.UnitTests;

public class DemoGapsRulesTests
{
    [Theory]
    [InlineData("reading", "reading")]
    [InlineData("Reading", "reading")]
    [InlineData("explain a lesson", "explanation")]
    [InlineData("عايز حد يقرا لي جواب", "reading")]
    [InlineData("محتاج مرافق في مشوار", "accompaniment")]
    [InlineData("حاجة تانية خالص", "other")]
    public void Help_category_is_mapped_to_an_allowed_value(string raw, string expected) =>
        Assert.Equal(expected, HelpCategoryMapper.Map(raw));

    [Fact]
    public void Help_category_blank_is_null_and_exact_values_are_exact()
    {
        Assert.Null(HelpCategoryMapper.Map("  "));
        Assert.True(HelpCategoryMapper.IsExact("other"));
        Assert.False(HelpCategoryMapper.IsExact("transport please"));
    }

    [Fact]
    public void Job_score_is_full_when_everything_matches()
    {
        var r = MatchScoring.ScoreJob(
            new JobMatchPerson("remote", "full_time", [1, 2], [7]),
            new JobMatchJob("remote", "full_time", [1, 2, 3], [7]),
            new Dictionary<int, string> { [1] = "a", [2] = "b", [3] = "c" },
            new Dictionary<int, string> { [7] = "s" });
        Assert.True(r.Complete);
        Assert.Equal(100, r.Score);
        Assert.All(r.Reasons, x => Assert.True(x.Matched));
    }

    [Fact]
    public void Job_score_is_incomplete_without_preferences()
    {
        var r = MatchScoring.ScoreJob(
            new JobMatchPerson(null, null, [], []),
            new JobMatchJob("remote", "full_time", [1], []),
            new Dictionary<int, string>(), new Dictionary<int, string>());
        Assert.False(r.Complete);
        Assert.Equal(0, r.Score);
    }

    [Fact]
    public void Job_score_drops_when_arrangement_and_skills_differ()
    {
        var r = MatchScoring.ScoreJob(
            new JobMatchPerson("onsite", "full_time", [], [1]),
            new JobMatchJob("remote", "full_time", [], [2]),
            new Dictionary<int, string>(), new Dictionary<int, string> { [1] = "x", [2] = "y" });
        Assert.InRange(r.Score, 1, 99);
    }

    [Fact]
    public void Volunteer_with_same_mode_and_better_rating_scores_higher()
    {
        var req = new VolunteerMatchRequest("online", "القاهرة", null, "reading", null);
        var a = MatchScoring.ScoreVolunteer(req, new VolunteerMatchVolunteer("online", "القاهرة", null, "advanced", [], [], 5, 10));
        var b = MatchScoring.ScoreVolunteer(req, new VolunteerMatchVolunteer("field", "الإسكندرية", null, "beginner", [], [], 2, 1));
        Assert.True(a.Score > b.Score);
        Assert.InRange(a.Score, 0, 100);
    }
}
