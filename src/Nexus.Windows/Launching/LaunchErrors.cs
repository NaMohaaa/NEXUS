using System.ComponentModel;
using Nexus.Core.Model;

namespace Nexus.Windows.Launching;

/// <summary>Turns Windows error codes into sentences a person can act on.</summary>
internal static class LaunchErrors
{
    public const int FileNotFound = 2;
    public const int PathNotFound = 3;
    public const int AccessDenied = 5;
    public const int NoAssociation = 1155;
    public const int Cancelled = 1223;

    /// <param name="code">A Win32 error, or an HRESULT.</param>
    /// <param name="subject">What the user tried to open: a path, an app name or an address.</param>
    public static LaunchResult From(int code, string subject, bool asAdmin = false)
    {
        const int facilityWin32 = 0x0007;
        if (code < 0 && ((code >> 16) & 0x1FFF) == facilityWin32) code &= 0xFFFF;
        const int copyEngineUserCancelled = unchecked((int)0x80270000), abort = unchecked((int)0x80004004);
        if (code is Cancelled or copyEngineUserCancelled or abort) return LaunchResult.UserCancelled;

        var name = Path.GetFileName(subject.TrimEnd('\\')) is { Length: > 0 } file ? file : subject;
        return LaunchResult.Fail(code switch
        {
            FileNotFound or PathNotFound => Missing(subject),
            15 or 21 or 1005 or 1167 => $"The drive that holds {subject} is not ready.",
            53 or 64 or 67 or 1203 or 1231 or 1232 => $"The network location of {subject} cannot be reached right now.",
            AccessDenied => $"Windows blocked {name}: this account is not allowed to open it.",
            32 or 33 => $"{name} is in use by another program. Try again in a moment.",
            193 or 192 or 191 or 11 => $"{name} is damaged or is not a program Windows can run.",
            216 => $"{name} was made for a different kind of PC, or is damaged.",
            225 or 226 => $"Windows blocked {name}: the virus protection reported it as harmful.",
            577 or 4551 => $"Windows blocked {name}: it is not signed by a publisher this PC trusts.",
            740 => $"{name} needs administrator rights. Use \"Run as administrator\".",
            1260 or 1259 => $"Windows blocked {name}: a policy on this PC does not allow it.",
            1392 or 1393 => $"{name} is damaged and cannot be read.",
            NoAssociation when asAdmin => $"{name} cannot be run as administrator.",
            NoAssociation or 1156 or 1157 => $"No installed app can open {name}.",
            8 or 14 or 1455 => $"There is not enough free memory to start {name}.",
            14001 => $"{name} is missing a component it needs. Reinstalling it usually helps.",
            _ => $"{name} did not start. {Describe(code)}",
        });
    }

    public static string Missing(string path) => $"The program this entry points to no longer exists: {path}";

    private static string Describe(int code)
    {
        var text = new Win32Exception(code).Message.Trim();
        // Win32Exception answers "Unknown error (0x…)" for codes Windows has no text for.
        return text.Contains("0x", StringComparison.OrdinalIgnoreCase) ? $"Windows gave no reason (code {(code < 0 ? $"0x{code:X8}" : code)})." : $"Windows says: {text}";
    }
}
