using HamzetWasl.Application.Contracts.Help;
using HamzetWasl.Application.Contracts.Jobs;

namespace HamzetWasl.Application.Contracts.Match;

/// <summary>One scored factor of a match. Points and MaxPoints are on the 0-100 scale of the score.</summary>
public sealed record MatchReasonDto(string Code, bool Matched, double Points, double MaxPoints, string Text);

/// <summary>
/// A compatibility score from 0 to 100 with the reasons behind it. Complete is false when nothing could
/// be scored yet (for example the person has not set employment preferences), and Score is then 0.
/// </summary>
public sealed record MatchDto(int Score, bool Complete, IReadOnlyList<MatchReasonDto> Reasons);

public sealed record JobMatchDto(JobDto Job, MatchDto Match);

public sealed record VolunteerOfferMatchDto(HelpOfferDto Offer, MatchDto Match);
