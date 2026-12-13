namespace Gropik.Core;

public sealed record MaintenanceRequest(string Username, string Pin, string Reason);
public sealed record MaintenanceResult(bool Ok, string? Error, DateTimeOffset? EndsAt);

public static class PinRules
{
    /// <summary>Digits only, at least max(4, minLength), at most 12, and not an obvious pattern.</summary>
    public static bool IsValid(string? pin, int minLength) =>
        pin is not null && pin.Length >= Math.Max(4, minLength) && pin.Length <= 12 && pin.All(char.IsAsciiDigit) && !IsWeak(pin);

    public static bool IsWeak(string pin)
    {
        if (pin.Length < 2) return true;
        if (pin.All(c => c == pin[0])) return true;                                   // 111111
        var up = true; var down = true;
        for (var i = 1; i < pin.Length; i++) { if (pin[i] != pin[i - 1] + 1) up = false; if (pin[i] != pin[i - 1] - 1) down = false; }
        return up || down;                                                              // 123456, 654321
    }
}
