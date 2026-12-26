using System.Diagnostics;

namespace Nexus.Core;

/// <summary>NaRa was called NEXUS up to version 1.1.0. What it left on a PC under that name still belongs to it.</summary>
public static class OwnName
{
    public const string Now = "NaRa";
    public const string Before = "NEXUS";
    public const string Publisher = "NaMoha";

    public static bool Is(string? name) => Now.Equals(name, StringComparison.OrdinalIgnoreCase) || Before.Equals(name, StringComparison.OrdinalIgnoreCase);

    public static bool IsProgram(string? file) => file is not null && Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase) && Is(Path.GetFileNameWithoutExtension(file));

    /// <summary>Other programs are called Nexus.exe too, so the file has to say who made it. If it says nothing, it counts as ours: better safe.</summary>
    public static bool IsOwnProgram(string? file)
    {
        if (!IsProgram(file)) return false;
        try { return FileVersionInfo.GetVersionInfo(file!).CompanyName is not { Length: > 0 } company || Publisher.Equals(company.Trim(), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }
}
