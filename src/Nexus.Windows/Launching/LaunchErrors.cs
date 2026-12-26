using System.ComponentModel;
using Nexus.Core;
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
            15 or 21 or 1005 or 1167 => L.T("The drive that holds {0} is not ready.", subject),
            53 or 64 or 67 or 1203 or 1231 or 1232 => L.T("The network location of {0} cannot be reached right now.", subject),
            AccessDenied => L.T("Windows blocked {0}: this account is not allowed to open it.", name),
            32 or 33 => L.T("{0} is in use by another program. Try again in a moment.", name),
            193 or 192 or 191 or 11 => L.T("{0} is damaged or is not a program Windows can run.", name),
            216 => L.T("{0} was made for a different kind of PC, or is damaged.", name),
            225 or 226 => L.T("Windows blocked {0}: the virus protection reported it as harmful.", name),
            577 or 4551 => L.T("Windows blocked {0}: it is not signed by a publisher this PC trusts.", name),
            740 => L.T("{0} needs administrator rights. Use \"Run as administrator\".", name),
            1260 or 1259 => L.T("Windows blocked {0}: a policy on this PC does not allow it.", name),
            1392 or 1393 => L.T("{0} is damaged and cannot be read.", name),
            NoAssociation when asAdmin => L.T("{0} cannot be run as administrator.", name),
            NoAssociation or 1156 or 1157 => L.T("No installed app can open {0}.", name),
            8 or 14 or 1455 => L.T("There is not enough free memory to start {0}.", name),
            14001 => L.T("{0} is missing a component it needs. Reinstalling it usually helps.", name),
            _ => L.T("{0} did not start.", name) + " " + Describe(code),
        });
    }

    public static string Missing(string path) => L.T("The program this entry points to no longer exists: {0}", path);

    private static string Describe(int code)
    {
        var text = new Win32Exception(code).Message.Trim();
        // Win32Exception answers "Unknown error (0x…)" for codes Windows has no text for.
        return text.Contains("0x", StringComparison.OrdinalIgnoreCase) ? L.T("Windows gave no reason (code {0}).", code < 0 ? $"0x{code:X8}" : code) : L.T("Windows says: {0}", text);
    }
}
