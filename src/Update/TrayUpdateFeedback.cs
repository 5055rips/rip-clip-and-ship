namespace RipClipShip;

// UI-thread state shared by scheduled lookups and explicit tray checks.
internal sealed class TrayUpdateFeedback
{
    public bool Pending { get; private set; }

    public bool ReviewRequested { get; private set; }

    public void Request(bool review = false)
    {
        Pending = true;
        ReviewRequested |= review;
    }

    public bool Complete()
    {
        bool notify = Pending;
        Pending = ReviewRequested = false;
        return notify;
    }

    public const string Command = "Check for updates";

    public static string MenuText(UpdateReminder? reminder) =>
        reminder == null ? Command : $"Review update (v{reminder.Version})…";

    public static string Current(string version) => $"You're running the latest version (v{version}).";

    public static string Available(string version) =>
        $"Version {version} is available. Open Settings to review the update.";
}
