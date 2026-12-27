namespace CareFlow.Domain;

public static class TicketQrParser
{
    public static string? ExtractBookingCode(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return null;
        var trimmed = rawInput.Trim();

        if (trimmed.StartsWith("CAREFLOW|", StringComparison.OrdinalIgnoreCase))
        {
            var parts = trimmed.Split('|', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                trimmed = parts[1].Trim();
            }
        }

        var upper = trimmed.ToUpperInvariant();
        if (!upper.StartsWith("CF-", StringComparison.Ordinal) || upper.Length < 8 || upper.Length > 32)
        {
            return null;
        }

        foreach (char ch in upper)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-')) return null;
        }

        return upper;
    }
}
