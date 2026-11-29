namespace HamzetWasl.Infrastructure.Persistence;

/// <summary>The first admin password must come from the environment and be strong outside Development.</summary>
public static class AdminPasswordPolicy
{
    private static readonly string[] Weak = ["admin", "password", "123456", "qwerty", "changeme", "change-me", "letmein", "hamzet", "wasl"];

    public static string? Validate(string? password, bool isDevelopment)
    {
        if (string.IsNullOrWhiteSpace(password))
            return "Seed:AdminPassword is required (set the environment variable Seed__AdminPassword).";
        if (isDevelopment) return null;
        if (password.Length < 12)
            return "Seed:AdminPassword must be at least 12 characters outside Development.";
        var classes = new[] { password.Any(char.IsLower), password.Any(char.IsUpper), password.Any(char.IsDigit), password.Any(c => !char.IsLetterOrDigit(c)) }.Count(x => x);
        if (classes < 3)
            return "Seed:AdminPassword must mix at least 3 of: lower case, upper case, digits, symbols.";
        var lowered = password.ToLowerInvariant();
        if (Weak.Any(lowered.Contains))
            return "Seed:AdminPassword contains a common word. Choose a random value.";
        return null;
    }
}
