namespace UltimateUpdater.Services.Cli;

/// <summary>What a command line run does.</summary>
public enum CliCommandKind
{
    Help,
    List,
    Install,
    Cleanup,
}

/// <summary>The three things <c>--list</c> can print.</summary>
public enum CliListTarget
{
    Updates,
    Programs,
    Profiles,
}

/// <summary>One parsed command line command. Plain values only: nothing here has touched the machine.</summary>
public sealed record CliCommand(CliCommandKind Kind)
{
    public CliListTarget ListTarget { get; init; } = CliListTarget.Updates;

    /// <summary>Print JSON instead of text (<c>--list</c> only).</summary>
    public bool Json { get; init; }

    /// <summary>The <c>source:id</c> keys named after <c>--install</c>, in the order given, without repeats.</summary>
    public IReadOnlyList<string> Ids { get; init; } = [];

    /// <summary><c>--install all</c>.</summary>
    public bool All { get; init; }

    /// <summary><c>--include-major</c>: <c>all</c> also takes updates whose first version number goes up.</summary>
    public bool IncludeMajor { get; init; }

    /// <summary><c>--force</c>: named ids are installed even when they are ignored, snoozed or held back.</summary>
    public bool Force { get; init; }

    /// <summary>The profile id or name after <c>--cleanup</c>.</summary>
    public string? Profile { get; init; }

    /// <summary><c>--mock-sources</c>: fake rows, the way the window uses them for tests.</summary>
    public bool MockSources { get; init; }
}

/// <summary>
/// The outcome of reading the startup arguments: not a command line run at all (<see cref="None"/>, the window starts as
/// before), a command, or a usage error with the reason. Exactly one of the three.
/// </summary>
public sealed record CliParseResult(CliCommand? Command, string? Error)
{
    public static CliParseResult None { get; } = new(null, null);

    public bool IsCli => Command is not null || Error is not null;
}

/// <summary>
/// Reads the arguments of a command line run. Pure: no console, no settings, no process. A start without any of the
/// command switches is not a command line run and gives <see cref="CliParseResult.None"/>; with one, everything else
/// is checked strictly, so a typo never falls through to starting the window or an install.
/// </summary>
public static class CliArguments
{
    /// <summary>The longest <c>source:id</c> accepted.</summary>
    public const int MaxIdLength = 256;

    private const string ListSwitch = "--list";
    private const string InstallSwitch = "--install";
    private const string CleanupSwitch = "--cleanup";
    private const string HelpSwitch = "--help";
    private const string JsonSwitch = "--json";
    private const string IncludeMajorSwitch = "--include-major";
    private const string ForceSwitch = "--force";
    private const string MockSourcesSwitch = "--mock-sources";

    public static CliParseResult Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var commands = args.Where(IsCommandSwitch).ToList();
        if (commands.Count == 0)
            return CliParseResult.None;

        if (commands.Count > 1)
            return Fail("only one of --list, --install, --cleanup and --help can be used at a time");

        var command = commands[0].ToLowerInvariant();
        var index = Array.FindIndex(args, IsCommandSwitch);

        // In front of the command only --mock-sources may stand; a stray word there is an error, never ignored.
        if (args.Take(index).Any(a => !IsMockSwitch(a)))
            return Fail("unexpected argument before " + command);

        var mock = args.Any(IsMockSwitch);
        var others = args.Skip(index + 1).Where(a => !IsMockSwitch(a)).ToList();

        return command switch
        {
            HelpSwitch => others.Count == 0 ? Ok(new CliCommand(CliCommandKind.Help) { MockSources = mock }) : Fail("--help takes no arguments"),
            ListSwitch => ParseList(others, mock),
            InstallSwitch => ParseInstall(others, mock),
            CleanupSwitch => ParseCleanup(others, mock),
            _ => Fail("unknown command"),
        };
    }

    private static CliParseResult ParseList(List<string> words, bool mock)
    {
        var json = false;
        CliListTarget? target = null;
        foreach (var word in words)
        {
            if (string.Equals(word, JsonSwitch, StringComparison.OrdinalIgnoreCase))
            {
                json = true;
                continue;
            }

            var named = word.ToLowerInvariant() switch
            {
                "updates" => CliListTarget.Updates,
                "programs" => CliListTarget.Programs,
                "profiles" => CliListTarget.Profiles,
                _ => (CliListTarget?)null,
            };

            if (named is null)
                return Fail("unknown list kind: " + Shown(word));

            if (target is not null)
                return Fail("--list takes one kind only");

            target = named;
        }

        return Ok(new CliCommand(CliCommandKind.List)
        {
            ListTarget = target ?? CliListTarget.Updates,
            Json = json,
            MockSources = mock,
        });
    }

    private static CliParseResult ParseInstall(List<string> words, bool mock)
    {
        var includeMajor = false;
        var force = false;
        var named = new List<string>();
        foreach (var word in words)
        {
            if (string.Equals(word, IncludeMajorSwitch, StringComparison.OrdinalIgnoreCase))
                includeMajor = true;
            else if (string.Equals(word, ForceSwitch, StringComparison.OrdinalIgnoreCase))
                force = true;
            else if (word.StartsWith("--", StringComparison.Ordinal))
                return Fail("unknown switch: " + Shown(word));
            else
                named.Add(word);
        }

        if (named.Count == 0)
            return Fail("--install needs <source:id> or all");

        var all = named.Any(w => string.Equals(w, "all", StringComparison.OrdinalIgnoreCase));
        if (all)
        {
            if (force)
                return Fail("--force only goes with named ids");

            return named.Count == 1
                ? Ok(new CliCommand(CliCommandKind.Install) { All = true, IncludeMajor = includeMajor, MockSources = mock })
                : Fail("all cannot be combined with ids");
        }

        if (includeMajor)
            return Fail("--include-major only goes with --install all");

        var ids = new List<string>();
        foreach (var word in named)
        {
            if (!IsValidId(word, out var problem))
                return Fail($"{problem}: {Shown(word)}");

            if (!ids.Contains(word, StringComparer.Ordinal))
                ids.Add(word);
        }

        return Ok(new CliCommand(CliCommandKind.Install) { Ids = ids, MockSources = mock, Force = force });
    }

    private static CliParseResult ParseCleanup(List<string> words, bool mock)
    {
        // The fake sources only exist for scans; a cleanup would still run for real, so the switch is refused, not ignored.
        if (mock)
            return Fail("--mock-sources does not go with --cleanup");

        if (words.Count == 0)
            return Fail("--cleanup needs a profile");

        if (words.Count > 1)
            return Fail("--cleanup takes one profile (put a name with spaces in quotes)");

        var profile = words[0].Trim();
        if (profile.Length == 0 || profile.Length > MaxIdLength || profile.StartsWith("--", StringComparison.Ordinal)
            || profile.Any(char.IsControl))
            return Fail("not a profile: " + Shown(words[0]));

        return Ok(new CliCommand(CliCommandKind.Cleanup) { Profile = profile });
    }

    /// <summary>
    /// True for <c>source:id</c> with both parts non-empty and free of whitespace, quotes and shell characters (the
    /// tools' own rule, <see cref="Processes.ProcessRunner.IsSafePositionalArgument"/>), at most
    /// <see cref="MaxIdLength"/> long. Only the first colon separates: an id may contain more.
    /// </summary>
    public static bool IsValidId(string? key, out string problem)
    {
        problem = string.Empty;
        if (string.IsNullOrEmpty(key) || key.Length > MaxIdLength)
        {
            problem = "id is empty or too long";
            return false;
        }

        var colon = key.IndexOf(':');
        if (colon <= 0 || colon == key.Length - 1)
        {
            problem = "an id needs the form <source:id>";
            return false;
        }

        if (!Processes.ProcessRunner.IsSafePositionalArgument(key[..colon])
            || !Processes.ProcessRunner.IsSafePositionalArgument(key[(colon + 1)..]))
        {
            problem = "id has a character that is not allowed";
            return false;
        }

        return true;
    }

    /// <summary>True when the argument is one of the four command switches (any case).</summary>
    private static bool IsCommandSwitch(string arg) =>
        string.Equals(arg, ListSwitch, StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, InstallSwitch, StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, CleanupSwitch, StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, HelpSwitch, StringComparison.OrdinalIgnoreCase);

    private static bool IsMockSwitch(string arg) => string.Equals(arg, MockSourcesSwitch, StringComparison.OrdinalIgnoreCase);

    private static CliParseResult Ok(CliCommand command) => new(command, null);

    private static CliParseResult Fail(string message) => new(null, message);

    /// <summary>A user word in an error line: cut short and stripped of control characters, so a hostile argument cannot
    /// steer the terminal through the message.</summary>
    internal static string Shown(string word)
    {
        var text = word.Length > 80 ? word[..80] + "..." : word;
        return new string([.. text.Select(c => char.IsControl(c) ? '?' : c)]);
    }
}
