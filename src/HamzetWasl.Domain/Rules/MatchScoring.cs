namespace HamzetWasl.Domain.Rules;

/// <summary>One scored factor. Points and MaxPoints are on the 0-100 scale of the final score.</summary>
public sealed record MatchReason(string Code, bool Matched, double Points, double MaxPoints, string Text);

/// <summary>
/// The result of a match. Score is 0-100. Complete is false when no factor could be scored
/// (for example a person who has set no employment preferences), in which case Score is 0.
/// </summary>
public sealed record MatchResult(int Score, bool Complete, IReadOnlyList<MatchReason> Reasons);

public sealed record JobMatchPerson(
    string? WorkArrangement, string? EmploymentType,
    IReadOnlyCollection<int> PreferredAccommodationIds, IReadOnlyCollection<int> SkillIds);

public sealed record JobMatchJob(
    string WorkArrangement, string EmploymentType,
    IReadOnlyCollection<int> AccommodationIds, IReadOnlyCollection<int> RequiredSkillIds);

public sealed record VolunteerMatchRequest(
    string HelpMode, string ApproximateArea, string? Description, string Category, int? SkillId);

public sealed record VolunteerMatchVolunteer(
    string HelpMode, string ServiceArea, string? Governorate, string SkillLevel,
    IReadOnlyCollection<int> SkillIds, IReadOnlyCollection<string> SkillNames,
    double? AverageRating, int RatingsCount);

/// <summary>
/// Deterministic compatibility scores. Every factor has a fixed weight; only the factors that
/// can be evaluated count, and the score is renormalised over them so that missing data
/// neither helps nor hurts.
/// </summary>
public static class MatchScoring
{
    private sealed record Factor(string Code, double Weight, double Earned, bool Matched, string Text);

    public static MatchResult ScoreJob(
        JobMatchPerson person, JobMatchJob job,
        IReadOnlyDictionary<int, string> accommodationNames, IReadOnlyDictionary<int, string> skillNames)
    {
        var factors = new List<Factor>();

        if (person.PreferredAccommodationIds.Count > 0)
        {
            var offered = job.AccommodationIds.ToHashSet();
            var matched = person.PreferredAccommodationIds.Where(offered.Contains).ToList();
            var missing = person.PreferredAccommodationIds.Where(id => !offered.Contains(id)).ToList();
            var text = $"الوظيفة بتوفر {matched.Count} من {person.PreferredAccommodationIds.Count} تسهيلات محتاجها";
            if (missing.Count > 0) text += $" (ناقص: {Names(missing, accommodationNames)})";
            factors.Add(new("accommodations", 40, (double)matched.Count / person.PreferredAccommodationIds.Count, missing.Count == 0, text));
        }

        if (job.RequiredSkillIds.Count > 0)
        {
            var have = person.SkillIds.ToHashSet();
            var matched = job.RequiredSkillIds.Where(have.Contains).ToList();
            var missing = job.RequiredSkillIds.Where(id => !have.Contains(id)).ToList();
            var text = $"عندك {matched.Count} من {job.RequiredSkillIds.Count} مهارات مطلوبة";
            if (missing.Count > 0) text += $" (ناقص: {Names(missing, skillNames)})";
            factors.Add(new("skills", 30, (double)matched.Count / job.RequiredSkillIds.Count, missing.Count == 0, text));
        }

        if (!string.IsNullOrWhiteSpace(person.WorkArrangement))
        {
            double earned = person.WorkArrangement == job.WorkArrangement ? 1
                : (person.WorkArrangement == "hybrid" || job.WorkArrangement == "hybrid") ? 0.5 : 0;
            var text = earned == 1 ? "نظام العمل زي ما تفضّل"
                : earned > 0 ? "نظام العمل قريب من اللي تفضّله (هجين)"
                : "نظام العمل مختلف عن اللي تفضّله";
            factors.Add(new("workArrangement", 15, earned, earned == 1, text));
        }

        if (!string.IsNullOrWhiteSpace(person.EmploymentType))
        {
            var same = person.EmploymentType == job.EmploymentType;
            factors.Add(new("employmentType", 15, same ? 1 : 0, same,
                same ? "نوع الدوام زي ما تفضّل" : "نوع الدوام مختلف عن اللي تفضّله"));
        }

        return Build(factors);
    }

    public static MatchResult ScoreVolunteer(VolunteerMatchRequest request, VolunteerMatchVolunteer volunteer)
    {
        var factors = new List<Factor>();
        var field = request.HelpMode == "field";

        var canServe = !field || volunteer.HelpMode == "online_and_field";
        factors.Add(new("helpMode", 25, canServe ? 1 : 0, canServe,
            field ? (canServe ? "معتمد للمساعدة الميدانية" : "مش معتمد للمساعدة الميدانية") : "المساعدة أونلاين وده مناسب"));

        if (field)
        {
            var area = request.ApproximateArea.Trim();
            var near = ContainsEither(area, volunteer.Governorate) || ContainsEither(area, volunteer.ServiceArea);
            factors.Add(new("area", 25, near ? 1 : 0, near,
                near ? "منطقة خدمته تغطي منطقة الطلب" : "منطقة خدمته مش مذكور إنها تغطي منطقة الطلب"));
        }

        var text = $"{request.Category} {request.Description}";
        var bySkillId = request.SkillId is { } sid && volunteer.SkillIds.Contains(sid);
        var byName = volunteer.SkillNames.Any(n => !string.IsNullOrWhiteSpace(n) && text.Contains(n, StringComparison.OrdinalIgnoreCase));
        if (request.SkillId is not null || !string.IsNullOrWhiteSpace(request.Description))
        {
            var ok = bySkillId || byName;
            factors.Add(new("skills", 20, ok ? 1 : 0, ok, ok ? "عنده مهارة مناسبة لوصف الطلب" : "مفيش مهارة مسجلة بتطابق وصف الطلب"));
        }

        if (volunteer.RatingsCount > 0 && volunteer.AverageRating is { } avg)
        {
            factors.Add(new("rating", 20, Math.Clamp(avg / 5.0, 0, 1), avg >= 4,
                $"متوسط تقييمه {Math.Round(avg, 1)} من 5 ({volunteer.RatingsCount} تقييم)"));
        }

        var level = volunteer.SkillLevel switch { "advanced" => 1.0, "intermediate" => 0.7, _ => 0.4 };
        factors.Add(new("experience", 10, level, level >= 0.7,
            volunteer.SkillLevel switch { "advanced" => "مستوى خبرة متقدم", "intermediate" => "مستوى خبرة متوسط", _ => "مستوى خبرة مبتدئ" }));

        return Build(factors);
    }

    private static MatchResult Build(List<Factor> factors)
    {
        if (factors.Count == 0) return new MatchResult(0, false, []);
        var total = factors.Sum(f => f.Weight);
        var reasons = factors.Select(f => new MatchReason(
            f.Code, f.Matched, Math.Round(f.Weight * f.Earned / total * 100, 1), Math.Round(f.Weight / total * 100, 1), f.Text)).ToList();
        var score = (int)Math.Round(factors.Sum(f => f.Weight * f.Earned) / total * 100, MidpointRounding.AwayFromZero);
        return new MatchResult(Math.Clamp(score, 0, 100), true, reasons);
    }

    private static string Names(IEnumerable<int> ids, IReadOnlyDictionary<int, string> names) =>
        string.Join("، ", ids.Select(i => names.TryGetValue(i, out var n) ? n : i.ToString()));

    private static bool ContainsEither(string a, string? b) =>
        !string.IsNullOrWhiteSpace(b) &&
        (a.Contains(b.Trim(), StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase));
}
