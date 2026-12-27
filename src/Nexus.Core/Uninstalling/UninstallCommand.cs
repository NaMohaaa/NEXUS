using System.Text.RegularExpressions;

namespace Nexus.Core.Uninstalling;

/// <summary>An uninstall command taken apart into what the shell needs: a program and its arguments, or an address.</summary>
public sealed partial record UninstallCommand(string Target, string? Arguments = null, bool IsAddress = false)
{
    /// <summary>Windows starts nothing longer, and any program can write a record that is.</summary>
    private const int Longest = 32_767;

    /// <summary>Null when the text names no program that is there, and no known launcher.</summary>
    /// <param name="systemFolder">Where a bare "MsiExec.exe" is taken from, and only from there.</param>
    public static UninstallCommand? Parse(string? text, string systemFolder, Func<string, bool> fileExists)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > Longest || text.Any(char.IsControl)) return null;
        if (Address().IsMatch(text)) return Launcher().IsMatch(text) && !text.Contains(' ') && !text.Contains('"') ? new UninstallCommand(text, IsAddress: true) : null;
        if (Split(text, systemFolder, fileExists) is not var (program, arguments)) return null;

        if (Path.GetFileNameWithoutExtension(program).Equals("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            if (ProductCode(arguments) is null) return null;
            // "/I" opens the page to change the app; "/X" removes it.
            arguments = InstallSwitch().Replace(arguments!, "/X", 1);
            return new UninstallCommand(Path.Combine(systemFolder, "msiexec.exe"), arguments);
        }
        return new UninstallCommand(program, string.IsNullOrWhiteSpace(arguments) ? null : arguments);
    }

    /// <summary>The product a Windows Installer command is about.</summary>
    public static string? ProductCode(string? text) => text is not null && Guid().Match(text) is { Success: true } match ? match.Value.ToUpperInvariant() : null;

    /// <summary>The program a command starts, whether or not it exists. Null for bare names and addresses.</summary>
    public static string? ProgramOf(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > Longest || Address().IsMatch(text)) return null;
        var program = text[0] == '"' ? text.IndexOf('"', 1) is > 1 and var end ? text[1..end] : null : Boundaries(text).FirstOrDefault() is { Length: > 0 } first ? first : text;
        return PathGuard.Canonical(program);
    }

    /// <summary>
    /// The same command, told not to ask, if the app has a way for that; otherwise the visible one. Windows can still ask for permission,
    /// and nothing restarts the PC.
    /// </summary>
    public static UninstallCommand Quiet(UninstallRecord record, UninstallCommand visible, string systemFolder, Func<string, bool> fileExists)
    {
        if (IsWindowsInstaller(visible)) return visible with { Arguments = visible.Arguments + Unasked };
        if (Parse(record.QuietUninstallString, systemFolder, fileExists) is not { IsAddress: false } quiet) return visible;
        if (IsWindowsInstaller(quiet)) return quiet with { Arguments = "/X" + ProductCode(quiet.Arguments) + Unasked };
        // Inno Setup restarts Windows in the end when it wants to and was told to be very silent.
        var isInno = record.KeyName.EndsWith("_is1", StringComparison.OrdinalIgnoreCase);
        return isInno && quiet.Arguments?.Contains("/NORESTART", StringComparison.OrdinalIgnoreCase) != true ? quiet with { Arguments = $"{quiet.Arguments} /NORESTART".Trim() } : quiet;
    }

    /// <summary>With "/qn" it could not ask for permission, and would fail without a word.</summary>
    private const string Unasked = " /passive /norestart";

    public static bool IsWindowsInstaller(UninstallCommand command) => !command.IsAddress && Path.GetFileName(command.Target).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase);

    private static (string Program, string? Arguments)? Split(string text, string systemFolder, Func<string, bool> fileExists)
    {
        if (text[0] == '"')
        {
            if (text.IndexOf('"', 1) is not (> 1 and var end)) return null;
            return Locate(text[1..end], systemFolder, fileExists) is { } quoted ? (quoted, text[(end + 1)..].Trim()) : null;
        }
        // "C:\Program Files\App\uninstall.exe /S": without quotes, only the disk can tell where the path ends.
        foreach (var candidate in Boundaries(text))
            if (Locate(candidate, systemFolder, fileExists) is { } found) return (found, text[candidate.Length..].Trim());
        var word = text.Split(' ')[0];
        return !word.Contains('\\') && Locate(word, systemFolder, fileExists) is { } bare ? (bare, text[word.Length..].Trim()) : null;
    }

    private static IEnumerable<string> Boundaries(string text) => ProgramEnd().Matches(text).Select(m => text[..(m.Index + m.Length)]);

    private static string? Locate(string program, string systemFolder, Func<string, bool> fileExists)
    {
        // A bare name would be searched for in folders anyone can write to. Windows' own programs are the only ones registered like that.
        if (!program.Contains('\\') && !program.Contains('/')) program = Path.Combine(systemFolder, Path.HasExtension(program) ? program : program + ".exe");
        return PathGuard.Canonical(program) is { } path && fileExists(path) ? path : null;
    }

    [GeneratedRegex(@"^[a-z][a-z0-9+.\-]+://\S", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    /// <summary>Programs that install games and other apps, and take them away again. Windows opens other addresses as well, but they lead to a program that was not checked, or to somebody's server.</summary>
    [GeneratedRegex(@"^(?:steam|com\.epicgames\.launcher|uplay|ubisoft|origin2?|link2ea|battlenet|blizzard|goggalaxy|amazon-games|itch|itchio|heroic|legendary|playnite|rockstar|riotclient|roblox|roblox-player|minecraft|xbox|ms-xbl-[a-z0-9]+|oculus|itunes|bethesdanet|wargaming|gaijin|nxl|gamejolt|humble)://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Launcher();

    [GeneratedRegex(@"\.(?:exe|com|bat|cmd)(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProgramEnd();

    [GeneratedRegex(@"\{[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Guid();

    [GeneratedRegex(@"[/-]i(?=\s*\{)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstallSwitch();
}
