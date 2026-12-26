namespace Nexus.Core.Store;

/// <summary>What WinGet reports, as sentences that say what to do.</summary>
public static class StoreErrors
{
    public static string Unreachable => L.T("NaRa can't reach the list of apps. Check your internet connection and try again.");
    public static string Gone => L.T("This app is no longer offered for this PC.");
    public static string Terms => L.T("This app has terms that have to be accepted first. Try again.");

    /// <summary>The setup did its work, and only a restart of Windows is missing. WinGet has a field for that, but never fills it in.</summary>
    public static bool IsRestart(int error, uint installer) => (uint)error == 0x8A15010B || installer is 3010 or 1641;

    /// <param name="status">Name of WinGet's InstallResultStatus, or empty.</param>
    /// <param name="error">Its HRESULT, or 0.</param>
    /// <param name="installer">The exit code of the app's own setup, or 0.</param>
    public static string Explain(string status, int error, uint installer) => ((uint)error, installer, status) switch
    {
        // Declined at the question of Windows: as such, from the setup, or as the message of msiexec.
        (0x800704C7, _, _) or (_, 1223 or 1602, _) or (0x8A15010C, _, _) => L.T("It was cancelled."),
        (0x8A150011, _, _) => L.T("The downloaded file is not the one the maker announced, so it was not opened. Try again in a day or two."),
        (0x800700E1 or 0x800700E2 or 0x8A15002D, _, _) => L.T("Windows or your virus scanner blocked the downloaded file, so it was not opened."),
        (0x8A150056, _, _) => L.T("This app can't be installed while NaRa runs as administrator. Start NaRa normally and try again."),
        (0x8A150101 or 0x8A150102, _, _) or (_, 1618, _) => L.T("The app is open, or another installation is running. Close it and try again."),
        (0x8A150103 or 0x8A150111, _, _) => L.T("A file of the app is in use. Close the app and try again."),
        (0x8A150105 or 0x80070070, _, _) => L.T("There is not enough space on the drive."),
        (0x8A15010A or 0x8A150109, _, _) => L.T("Restart Windows and try again."),
        (0x8A15010F or 0x8A15003A, _, _) or (_, _, "BlockedByPolicy") => L.T("An administrator has blocked this on this PC."),
        (0x8A15010D, _, _) or (_, _, "NoApplicableUpgrade") => L.T("It is already installed."),
        (_, _, "NoApplicableInstallers") => Gone,
        (_, _, "DownloadError") or (0x8A150107, _, _) => L.T("The download didn't finish. Check your internet connection and try again."),
        (_, _, "PackageAgreementsNotAccepted") => Terms,
        (_, not 0, _) => L.T("The app's own setup stopped with error {0}.", installer),
        (not 0, _, _) => L.T("Windows reports error {0}.", $"0x{error:X8}"),
        _ => L.T("The installation didn't finish."),
    };
}
