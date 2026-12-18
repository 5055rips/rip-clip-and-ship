using System.Text.RegularExpressions;

namespace RipClipShip.Death;

public static partial class DeathLine
{
    // Path of Exile writes ": Name has been slain." when something else gets the kill.
    // A self-kill is ": Name has committed suicide." A mana flask that removes life is one of those.
    // "You have died N times." is the login counter and must not match.
    // Chat is a different shape (`#name:` or `$name:`) and must not match.
    [GeneratedRegex(@"\[INFO Client \d+\] : (?<name>.+) has (?:been slain|committed suicide)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex Slain();

    public static bool TryParse(string line, out string name)
    {
        name = "";
        if (string.IsNullOrEmpty(line))
            return false;
        var match = Slain().Match(line.TrimEnd('\r', '\n', ' '));
        if (!match.Success)
            return false;
        name = match.Groups["name"].Value.Trim();
        return name.Length > 0;
    }

    public static bool Matches(string line, string? nameFilter, out string name)
    {
        if (!TryParse(line, out name))
            return false;
        if (string.IsNullOrWhiteSpace(nameFilter))
            return true;
        return name.Contains(nameFilter.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
