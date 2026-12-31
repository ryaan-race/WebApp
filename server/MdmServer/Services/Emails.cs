using System.Net.Mail;

namespace MdmServer.Services;

/// <summary>Checks email addresses when they are saved, so a typing mistake does not silently stop the emails later.</summary>
public static class Emails
{
    /// <summary>Returns a message for the admin, or null when every address is fine. Empty is fine too.</summary>
    /// <param name="many">Allow several addresses separated by commas or semicolons.</param>
    public static string? Error(string? value, bool many = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = many ? value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [value.Trim()];
        foreach (var part in parts)
        {
            var ok = MailAddress.TryCreate(part, out var a) && a.Host.Contains('.') && !a.Host.StartsWith('.') && !a.Host.EndsWith('.')
                && (a.Address == part || part.Contains('<'))
                && !a.Address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or ',' or ';');
            if (!ok) return $"\"{(part.Length > 60 ? part[..60] + "…" : part)}\" is not a valid email address.";
        }
        return null;
    }
}
