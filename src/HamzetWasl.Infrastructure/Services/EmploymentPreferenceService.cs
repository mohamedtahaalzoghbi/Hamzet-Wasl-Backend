using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Employment;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using HamzetWasl.Domain.Entities;
using HamzetWasl.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HamzetWasl.Infrastructure.Services;

/// <summary>
/// Job preferences of a person with a disability. The preferences (including the extra
/// accommodations in free text) are needs data, so they are stored only while the needs consent
/// is active and are deleted when it is withdrawn. Skills live in USER_SKILL, like PUT /me/skills.
/// </summary>
public sealed class EmploymentPreferenceService(HamzetWaslDbContext db, IClock clock) : IEmploymentPreferenceService
{
    private static readonly string[] Arrangements = ["remote", "onsite", "hybrid"];
    private static readonly string[] Types = ["full_time", "part_time", "internship"];
    private static readonly string[] Shifts = ["day", "evening", "night", "flexible"];

    private static AppException Invalid(string field, string message) =>
        AppException.Validation(new Dictionary<string, string[]> { [field] = [message] });

    private Task<bool> HasConsentAsync(Guid userId, CancellationToken ct) =>
        db.ConsentRecords.AnyAsync(c => c.UserId == userId && c.Purpose == ConsentPurposes.Accessibility && c.WithdrawnAt == null, ct);

    public async Task<EmploymentPreferenceDto> GetAsync(Guid userId, CancellationToken ct = default)
    {
        var consent = await HasConsentAsync(userId, ct);
        var pref = consent ? await db.EmploymentPreferences.Include(p => p.Accommodations).FirstOrDefaultAsync(p => p.UserId == userId, ct) : null;
        return await ToDtoAsync(userId, consent, pref, ct);
    }

    public async Task<EmploymentPreferenceDto> UpsertAsync(Guid userId, UpsertEmploymentPreferenceRequest r, CancellationToken ct = default)
    {
        var arrangement = Clean(r.WorkArrangement);
        var type = Clean(r.EmploymentType);
        var shift = Clean(r.ShiftType);
        if (arrangement is not null && !Arrangements.Contains(arrangement)) throw Invalid("workArrangement", "نظام العمل غير صحيح (remote أو onsite أو hybrid).");
        if (type is not null && !Types.Contains(type)) throw Invalid("employmentType", "نوع الدوام غير صحيح (full_time أو part_time أو internship).");
        if (shift is not null && !Shifts.Contains(shift)) throw Invalid("shiftType", "نوع الوردية غير صحيح (day أو evening أو night أو flexible).");
        var extra = string.IsNullOrWhiteSpace(r.ExtraAccommodations) ? null : r.ExtraAccommodations.Trim();
        if (extra is { Length: > 2000 }) throw Invalid("extraAccommodations", "وصف التسهيلات الإضافية طويل جدًا (حتى 2000 حرف).");

        var accommodationIds = (r.AccommodationIds ?? []).Distinct().ToList();
        var accommodations = accommodationIds.Count == 0
            ? []
            : await db.Accommodations.Where(a => accommodationIds.Contains(a.AccommodationId)).ToListAsync(ct);
        if (accommodations.Count != accommodationIds.Count) throw Invalid("accommodationIds", "فيه تسهيل غير معروف.");

        List<Skill>? skills = null;
        if (r.SkillIds is not null)
        {
            var skillIds = r.SkillIds.Distinct().ToList();
            skills = skillIds.Count == 0 ? [] : await db.Skills.Where(s => skillIds.Contains(s.SkillId)).ToListAsync(ct);
            if (skills.Count != skillIds.Count) throw Invalid("skillIds", "فيه مهارة غير معروفة.");
        }

        if (!await HasConsentAsync(userId, ct))
        {
            throw AppException.Business("NEEDS_CONSENT_REQUIRED", "لازم توافق على حفظ احتياجاتك الأول (PUT /api/v1/me/accessibility/consent).");
        }

        var pref = await db.EmploymentPreferences.Include(p => p.Accommodations).FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (pref is null)
        {
            pref = new EmploymentPreference { UserId = userId };
            db.EmploymentPreferences.Add(pref);
        }

        pref.WorkArrangement = arrangement;
        pref.EmploymentType = type;
        pref.ShiftType = shift;
        pref.ExtraAccommodations = extra;
        pref.UpdatedAt = clock.UtcNow;
        pref.Accommodations.Clear();
        foreach (var a in accommodations) pref.Accommodations.Add(a);

        if (skills is not null)
        {
            var user = await db.UserAccounts.Include(u => u.Skills).FirstAsync(u => u.UserId == userId, ct);
            user.Skills.Clear();
            foreach (var s in skills) user.Skills.Add(s);
        }

        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(userId, true, pref, ct);
    }

    public async Task DeleteAsync(Guid userId, CancellationToken ct = default)
    {
        var pref = await db.EmploymentPreferences.Include(p => p.Accommodations).FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (pref is null) return;
        pref.Accommodations.Clear();
        db.EmploymentPreferences.Remove(pref);
        await db.SaveChangesAsync(ct);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<EmploymentPreferenceDto> ToDtoAsync(Guid userId, bool consent, EmploymentPreference? pref, CancellationToken ct)
    {
        var skills = await db.UserAccounts.Where(u => u.UserId == userId).SelectMany(u => u.Skills)
            .OrderBy(s => s.Name).Select(s => new PreferenceSkillDto(s.SkillId, s.Name)).ToListAsync(ct);
        if (pref is null) return new EmploymentPreferenceDto(consent, false, null, null, null, [], null, skills, null);
        return new EmploymentPreferenceDto(consent, true, pref.WorkArrangement, pref.EmploymentType, pref.ShiftType,
            pref.Accommodations.OrderBy(a => a.Name).Select(a => new PreferenceAccommodationDto(a.AccommodationId, a.Name)).ToList(),
            pref.ExtraAccommodations, skills, pref.UpdatedAt);
    }
}
