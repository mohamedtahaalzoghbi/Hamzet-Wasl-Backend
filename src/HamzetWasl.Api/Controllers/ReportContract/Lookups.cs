using System.Text.Json;
using HamzetWasl.Application.Interfaces;

namespace HamzetWasl.Api.Controllers.ReportContract;

/// <summary>Turns the mixed id/key/name arrays used by the report (skills, accommodations, interests) into catalogue ids.</summary>
internal static class Lookups
{
    public static int[] Resolve(IEnumerable<JsonElement>? items, IReadOnlyList<(int Id, string Key, string Name)> catalogue)
    {
        var ids = new List<int>();
        foreach (var item in items ?? [])
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var n)) { ids.Add(n); continue; }
            var text = item.ValueKind == JsonValueKind.String ? item.GetString()?.Trim() : null;
            if (string.IsNullOrEmpty(text)) continue;
            if (int.TryParse(text, out var parsed) && catalogue.Any(c => c.Id == parsed)) { ids.Add(parsed); continue; }
            var hit = catalogue.FirstOrDefault(c => string.Equals(c.Key, text, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Name, text, StringComparison.OrdinalIgnoreCase));
            if (hit.Id != 0) ids.Add(hit.Id);
        }

        return ids.Distinct().ToArray();
    }

    public static async Task<IReadOnlyList<(int, string, string)>> SkillsAsync(IMetaService meta, CancellationToken ct) =>
        (await meta.GetSkillsAsync(ct)).Select(x => (x.Id, x.Key, x.NameAr)).ToList();

    public static async Task<IReadOnlyList<(int, string, string)>> InterestsAsync(IMetaService meta, CancellationToken ct) =>
        (await meta.GetInterestsAsync(ct)).Select(x => (x.Id, x.Key, x.NameAr)).ToList();

    public static async Task<IReadOnlyList<(int, string, string)>> AccommodationsAsync(IMetaService meta, CancellationToken ct) =>
        (await meta.GetAccommodationsAsync(ct)).Select(x => (x.Id, x.Key, x.NameAr)).ToList();
}
