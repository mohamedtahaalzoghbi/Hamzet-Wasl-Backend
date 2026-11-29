namespace HamzetWasl.Api.Security;

public static class FixedOtpGuard
{
    /// <summary>
    /// A fixed OTP code lets anyone verify any phone or email, so in Production it needs the explicit flag
    /// Otp:AllowFixedCodeInProduction. Returns true when the fixed code is active (the caller logs a warning);
    /// throws when it is active in Production without the flag.
    /// </summary>
    public static bool Check(string? fixedCode, bool allowInProduction, bool isProduction)
    {
        if (string.IsNullOrWhiteSpace(fixedCode)) return false;
        if (isProduction && !allowInProduction)
        {
            throw new InvalidOperationException(
                "Otp:FixedCode is set in Production but Otp:AllowFixedCodeInProduction is not true. " +
                "Remove Otp__FixedCode, or set Otp__AllowFixedCodeInProduction=true to confirm this is a demo deployment with test data only.");
        }

        return true;
    }
}
