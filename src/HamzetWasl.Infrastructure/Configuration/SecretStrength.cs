namespace HamzetWasl.Infrastructure.Configuration;

public static class SecretStrength
{
    private static readonly string[] Placeholders = ["dev-only", "change-me", "changeme", "your_", "your-", "placeholder", "example"];

    /// <summary>Throws unless the secret has at least 32 characters. Outside Development it also rejects
    /// placeholder text and values with fewer than 12 distinct characters.</summary>
    public static string RequireStrongSecret(string name, string? value, bool isDevelopment)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 32)
            throw new InvalidOperationException($"{name} must be at least 32 characters. Set it through the environment.");
        if (isDevelopment) return value;

        var lowered = value.ToLowerInvariant();
        if (Placeholders.Any(lowered.Contains))
            throw new InvalidOperationException($"{name} looks like a placeholder value. Generate a random secret.");
        if (value.Distinct().Count() < 12)
            throw new InvalidOperationException($"{name} has too little variety (fewer than 12 distinct characters). Generate a random secret.");
        return value;
    }
}
