namespace RipClipShip;

public sealed class GameCandidate
{
    public string Title { get; init; } = "";
    public string Store { get; init; } = "";
    public string InstallFolder { get; init; } = "";
    public string ClientLog { get; init; } = "";
    public IReadOnlyList<string> Processes { get; init; } = [];
    public bool Installed { get; init; }

    public string Label => Store.Length == 0 ? Title : Title + " (" + Store + ")";
}

public static class InstalledGames
{
    public static readonly string[] Titles = ["Path of Exile", "Path of Exile 2"];

    public static readonly string[] ExeNames =
    [
        "PathOfExile_x64.exe",
        "PathOfExile.exe",
        "PathOfExile_x64Steam.exe",
        "PathOfExileSteam.exe",
    ];

    public static IReadOnlyList<GameCandidate> Find() => Find(StandaloneRoots(), SteamLibraryRoots());

    public static IReadOnlyList<GameCandidate> FindAll() => FindAll(StandaloneRoots(), SteamLibraryRoots());

    public static IEnumerable<string> StandaloneRoots()
    {
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Grinding Gear Games");
    }

    public static IEnumerable<string> SteamLibraryRoots()
    {
        var roots = new List<string>();
        foreach (var install in SteamInstallFolders())
        {
            AddUnique(roots, install);
            var vdf = Path.Combine(install, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf))
                continue;
            try
            {
                foreach (var path in SteamLibraries(File.ReadAllText(vdf)))
                    AddUnique(roots, path);
            }
            catch
            {
                // A broken library list still leaves the Steam folder itself.
            }
        }

        return roots;
    }

    public static IReadOnlyList<GameCandidate> Find(IEnumerable<string> standaloneRoots, IEnumerable<string> steamLibraries)
    {
        var folders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var title in Titles)
            folders[title] = [];

        foreach (var root in standaloneRoots)
        {
            foreach (var title in Titles)
                folders[title].Add(Path.Combine(root, title));
        }

        foreach (var library in steamLibraries)
        {
            foreach (var title in Titles)
                folders[title].Add(Path.Combine(library, "steamapps", "common", title));
        }

        return Titles.Select(title => Choose(title, folders[title])).ToList();
    }

    public static IReadOnlyList<GameCandidate> FindAll(IEnumerable<string> standaloneRoots, IEnumerable<string> steamLibraries)
    {
        var found = new List<GameCandidate>();
        foreach (var title in Titles)
        {
            var folders = FoldersFor(title, standaloneRoots, steamLibraries);
            var any = false;
            foreach (var folder in folders)
            {
                var game = Describe(title, folder);
                if (!game.Installed)
                    continue;
                any = true;
                found.Add(game);
            }

            if (!any)
                found.Add(Describe(title, folders.Count > 0 ? folders[0] : title));
        }

        return found;
    }

    public static void Seed(AppSettings settings)
    {
        var installed = FindAll().Where(game => game.Installed && game.Processes.Count > 0).ToList();
        if (installed.Count == 0)
            return;
        settings.WatchedProcesses = installed
            .SelectMany(game => game.Processes)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        settings.ClientLogs = installed
            .Where(game => File.Exists(game.ClientLog))
            .Select(game => game.ClientLog)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        settings.KnownInstalls = installed
            .Select(game => game.InstallFolder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool Adopt(AppSettings settings) => Adopt(settings, FindAll());

    public static bool Adopt(AppSettings settings, IEnumerable<GameCandidate> installs)
    {
        var changed = settings.WatchedProcesses.RemoveAll(name => name.Equals("Client.exe", StringComparison.OrdinalIgnoreCase)) > 0;
        settings.KnownInstalls ??= [];
        foreach (var game in installs)
        {
            if (!game.Installed || game.Processes.Count == 0 || game.InstallFolder.Length == 0)
                continue;
            if (settings.KnownInstalls.Contains(game.InstallFolder, StringComparer.OrdinalIgnoreCase))
                continue;
            settings.KnownInstalls.Add(game.InstallFolder);
            changed = true;
            foreach (var name in game.Processes)
            {
                if (!settings.WatchedProcesses.Contains(name, StringComparer.OrdinalIgnoreCase))
                    settings.WatchedProcesses.Add(name);
            }

            if (File.Exists(game.ClientLog) && !settings.ClientLogs.Contains(game.ClientLog, StringComparer.OrdinalIgnoreCase))
                settings.ClientLogs.Add(game.ClientLog);
        }

        return changed;
    }

    public static GameCandidate Describe(string title, string folder)
    {
        var processes = new List<string>();
        var installed = Directory.Exists(folder);
        if (installed)
        {
            foreach (var name in ExeNames)
            {
                if (File.Exists(Path.Combine(folder, name)))
                    processes.Add(name);
            }
        }

        var steam = $"{Path.DirectorySeparatorChar}steamapps{Path.DirectorySeparatorChar}common{Path.DirectorySeparatorChar}";
        return new GameCandidate
        {
            Title = title,
            Store = folder.Contains(steam, StringComparison.OrdinalIgnoreCase) ? "Steam" : "",
            InstallFolder = folder,
            ClientLog = Path.Combine(folder, "logs", "Client.txt"),
            Processes = processes,
            Installed = installed,
        };
    }

    public static GameCandidate Choose(string title, IEnumerable<string> folders)
    {
        GameCandidate? installedWithoutLog = null;
        GameCandidate? missing = null;
        foreach (var folder in folders)
        {
            var game = Describe(title, folder);
            if (!game.Installed)
            {
                missing ??= game;
                continue;
            }

            if (File.Exists(game.ClientLog))
                return game;
            installedWithoutLog ??= game;
        }

        var list = folders.ToList();
        return installedWithoutLog ?? missing ?? Describe(title, list.Count > 0 ? list[0] : title);
    }

    private static List<string> FoldersFor(string title, IEnumerable<string> standaloneRoots, IEnumerable<string> steamLibraries)
    {
        var folders = new List<string>();
        foreach (var root in standaloneRoots)
            AddUnique(folders, Path.Combine(root, title));
        foreach (var library in steamLibraries)
            AddUnique(folders, Path.Combine(library, "steamapps", "common", title));
        return folders;
    }

    private static void AddUnique(List<string> paths, string path)
    {
        path = path.Replace('/', Path.DirectorySeparatorChar).Trim().Trim('"');
        if (path.Length == 0)
            return;
        if (paths.Any(existing => existing.Equals(path, StringComparison.OrdinalIgnoreCase)))
            return;
        paths.Add(path);
    }

    private static IEnumerable<string> SteamInstallFolders()
    {
        var found = new List<string>();
        AddUnique(found, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        try
        {
            using var currentUser = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            AddUnique(found, currentUser?.GetValue("SteamPath") as string ?? "");
        }
        catch
        {
            // Registry access is optional. The default Steam folder still gets checked.
        }

        try
        {
            using var machine = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            AddUnique(found, machine?.GetValue("InstallPath") as string ?? "");
        }
        catch
        {
            // Same as above: a locked key just skips that one location.
        }

        return found;
    }

    public static IEnumerable<string> SteamLibraries(string vdf)
    {
        foreach (var raw in vdf.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("\"path\"", StringComparison.Ordinal))
                continue;
            var open = line.IndexOf('"', 6);
            var close = open >= 0 ? line.IndexOf('"', open + 1) : -1;
            if (open < 0 || close <= open)
                continue;
            var path = line[(open + 1)..close].Replace("\\\\", "\\", StringComparison.Ordinal);
            if (path.Length > 0)
                yield return path;
        }
    }
}
