using FluentValidation;

namespace HamzetWasl.Application.Validation;

/// <summary>
/// F-11 password rule. Mohamed's decision (Nov 29 2026): keep 8 characters and allow common passwords while the
/// mobile app is not in use. Before real users: set MinLength to 10 and EnforceCommonList to true
/// (see docs/security-manual-steps.md).
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const bool EnforceCommonList = false;

    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password1", "password12", "password123", "password1234", "password123!", "password@123",
        "passw0rd", "passw0rd1", "passw0rd123", "p@ssw0rd", "p@ssw0rd123", "p@ssword1", "qwerty", "qwerty123",
        "qwertyuiop", "qwerty12345", "1234567890", "12345678910", "123456789012", "0123456789", "0000000000",
        "1111111111", "1q2w3e4r5t", "1qaz2wsx3e", "abcdefghij", "abc1234567", "iloveyou12", "welcome123",
        "welcome1234", "admin12345", "admin@12345", "administrator", "letmein123", "changeme123", "changeme1234",
        "01234567890", "01000000000", "01012345678", "monkey1234", "dragon1234", "football123", "baseball123",
        "master1234", "sunshine123", "princess123", "trustno1234", "hamzetwasl", "hamzet123", "hamzetwasl123",
        "wasl123456", "wasl@123456", "123456789a", "a123456789", "aa123456789", "e10adc3949"
    };

    public static bool IsCommon(string? password) =>
        password is not null && Common.Contains(password.Trim());

    public static IRuleBuilderOptions<T, string> MeetsPasswordPolicy<T>(this IRuleBuilder<T, string> rule, string tooShortMessage) =>
        rule.MinimumLength(MinLength).WithMessage(tooShortMessage)
            .Must(p => !EnforceCommonList || !IsCommon(p)).WithMessage("كلمة المرور شائعة جدًا. اختر كلمة مرور أخرى.");
}
