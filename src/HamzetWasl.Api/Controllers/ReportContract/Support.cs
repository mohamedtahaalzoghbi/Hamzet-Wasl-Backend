using FluentValidation;
using HamzetWasl.Application.Common;

namespace HamzetWasl.Api.Controllers.ReportContract;

/// <summary>Helpers shared by the controllers that expose the endpoint contract of the product report.</summary>
internal static class Support
{
    /// <summary>Runs the FluentValidation validator of an internally built request and turns failures into the standard 400 envelope.</summary>
    public static async Task EnsureValidAsync<T>(IValidator<T> validator, T value, CancellationToken ct)
    {
        var result = await validator.ValidateAsync(value, ct);
        if (result.IsValid) return;
        var fields = result.Errors
            .GroupBy(e => string.IsNullOrWhiteSpace(e.PropertyName) ? "body" : e.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
        throw AppException.Validation(fields);
    }

    public static AppException Invalid(string field, string message) =>
        AppException.Validation(new Dictionary<string, string[]> { [field] = [message] });
}
