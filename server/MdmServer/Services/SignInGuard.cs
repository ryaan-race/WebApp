using System.Collections.Concurrent;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>
/// Slows down password guessing against one account, whichever addresses the guesses come from (the rate limits in
/// Program.cs count per address only). Kept in memory: a restart only gives an attacker a few more tries.
/// </summary>
public static class SignInGuard
{
    const int MaxWrong = 20, MaxNames = 5000;
    static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    static readonly ConcurrentDictionary<string, List<DateTime>> wrong = new();
    static readonly ConcurrentDictionary<int, long> usedCodes = new();

    public static bool Blocked(string name)
    {
        if (!wrong.TryGetValue(name, out var times)) return false;
        lock (times)
        {
            times.RemoveAll(t => t < DateTime.UtcNow - Window);
            return times.Count >= MaxWrong;
        }
    }

    /// <summary>Counts one wrong try. True when this try is the one that starts the block.</summary>
    public static bool Wrong(string name)
    {
        if (wrong.Count > MaxNames)
            foreach (var (key, old) in wrong)
                lock (old) if (old.Count == 0 || old[^1] < DateTime.UtcNow - Window) wrong.TryRemove(key, out _);
        var times = wrong.GetOrAdd(name, _ => []);
        lock (times)
        {
            times.RemoveAll(t => t < DateTime.UtcNow - Window);
            if (times.Count >= MaxWrong) return false;
            times.Add(DateTime.UtcNow);
            return times.Count == MaxWrong;
        }
    }

    public static void Clear(string name) => wrong.TryRemove(name, out _);

    /// <summary>
    /// An address this user signed in from in the last 30 days may still try, so a stranger who guesses on purpose
    /// cannot lock the real admin out.
    /// </summary>
    public static async Task<bool> KnownAddress(MdmDb db, int userId, string? ip)
    {
        var since = DateTime.UtcNow.AddDays(-30);
        return ip != null && await db.UserSessions.AnyAsync(s => s.UserId == userId && s.Ip == ip && s.CreatedAt > since);
    }

    /// <summary>Checks a two-factor code and accepts each code only once, so a code seen over a shoulder is worthless.</summary>
    public static bool UseCode(int userId, string secret, string? code)
    {
        if (Totp.Match(secret, code) is not { } step) return false;
        lock (usedCodes)
        {
            if (usedCodes.TryGetValue(userId, out var last) && step <= last) return false;
            usedCodes[userId] = step;
            return true;
        }
    }

    static readonly HashSet<string> Common =
    [
        "password", "passwort", "pasword", "admin", "administrator", "welcome", "qwerty", "qwertyuiop", "asdfghjkl", "letmein", "iloveyou",
        "changeme", "primeshield", "primefixel", "prime", "shield", "mdmadmin", "test", "india", "abc", "abcd", "abcdef", "abcdefghij", "secret", "login", "root"
    ];

    /// <summary>What is wrong with a new password, or null when it is fine.</summary>
    public static string? PasswordProblem(string? password, string? username)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 10) return "The password must be at least 10 characters.";
        if (password.Length > 200) return "The password is too long.";
        var lower = password.ToLowerInvariant();
        // "P@ssword123" is one of the first guesses, so look at the word without the numbers and signs around it.
        var core = System.Text.RegularExpressions.Regex.Replace(lower, "^[^a-z@$]+|[^a-z@$]+$", "");
        var words = new[] { core.Trim('@', '$'), core.Replace('@', 'a').Replace('$', 's').Replace('0', 'o').Replace('1', 'i') };
        if (words[0].Length < 3 || lower.Distinct().Count() < 5 || words.Any(Common.Contains))
            return "That password is easy to guess. Use a few unrelated words, or a password manager.";
        if (username is { Length: >= 4 } && words[0] == username.ToLowerInvariant()) return "The password must not be your username.";
        return null;
    }
}
