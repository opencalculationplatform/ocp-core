namespace OCP.Core.Persistence;

/// <summary>One file type OCP can be the app for: its extension and the ProgID that opens it.</summary>
/// <param name="ClaimWhenUnowned">
/// Whether registering may make OCP the default for this extension when no other app has claimed
/// it. True for OCP's own worksheets; false for <c>.mcdx</c>, which belongs to Mathcad and is only
/// offered in "Open with" until the user picks OCP in Windows' settings.
/// </param>
public sealed record AssociatedFileType(string Extension, string ProgId, string Description, bool ClaimWhenUnowned);

/// <summary>A value to write under HKEY_CURRENT_USER: the key path, the value name (null for the key's default value) and the text.</summary>
public sealed record RegistryEntry(string Key, string? Name, string Value);

/// <summary>
/// What OCP writes to the current user's registry so Windows offers it for worksheets and lists
/// it in Settings &gt; Apps &gt; Default apps. Per user (HKCU): no administrator rights, which
/// suits both the setup (installed for the user) and the ZIP (unpacked anywhere). The worksheet
/// ProgID is the setup's own (installer/OpenCalculationPlatform.iss), so the two write the same.
/// </summary>
/// <remarks>
/// Windows 10 and 11 do not let an app make itself the default for an extension the user has
/// already chosen an app for: that choice is the user's, made in Settings or "Open with". So this
/// only registers OCP as a candidate (and the default where nothing else is), and the window then
/// opens OCP's page in Default apps.
/// </remarks>
public static class FileAssociations
{
    /// <summary>The value name OCP is registered under in RegisteredApplications (and Settings' address for its page).</summary>
    public const string RegisteredName = "OpenCalculationPlatform";

    /// <summary>The name Default apps and "Open with" show.</summary>
    public const string ApplicationName = "Open Calculation Platform";

    public const string CapabilitiesKey = @"Software\OpenCalculationPlatform\Capabilities";
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";
    public const string ClassesKey = @"Software\Classes";

    public static IReadOnlyList<AssociatedFileType> FileTypes { get; } =
    [
        new(WorksheetFile.Extension, "OpenCalculationPlatform.Worksheet", "OCP worksheet", ClaimWhenUnowned: true),
        new(WorksheetFile.LegacyExtension, "OpenCalculationPlatform.LegacyWorksheet", "OCP worksheet (EngCal)", ClaimWhenUnowned: true),
        new(".mcdx", "OpenCalculationPlatform.MathcadWorksheet", "Mathcad Prime worksheet", ClaimWhenUnowned: false),
    ];

    /// <summary>The command Windows runs to open a file: the program, quoted, then the file, quoted.</summary>
    public static string OpenCommand(string exePath) => $"\"{exePath}\" \"%1\"";

    /// <summary>The key "Open with" lists the program under, named after the program's file name.</summary>
    public static string ApplicationKey(string exePath) => $@"{ClassesKey}\Applications\{exePath[(exePath.LastIndexOfAny(['\\', '/']) + 1)..]}";

    /// <summary>
    /// Every value registering writes, in order. The extensions' own default values are not here:
    /// see <see cref="ShouldClaim"/>, since whether to write them depends on what is already there.
    /// </summary>
    public static IReadOnlyList<RegistryEntry> Entries(string exePath)
    {
        var command = OpenCommand(exePath);
        var icon = $"\"{exePath}\",0";
        var application = ApplicationKey(exePath);
        var entries = new List<RegistryEntry>();

        foreach (var type in FileTypes)
        {
            var progId = $@"{ClassesKey}\{type.ProgId}";
            entries.Add(new(progId, null, type.Description));
            entries.Add(new($@"{progId}\DefaultIcon", null, icon));
            entries.Add(new($@"{progId}\shell\open\command", null, command));
            entries.Add(new($@"{ClassesKey}\{type.Extension}\OpenWithProgids", type.ProgId, string.Empty));
        }

        entries.Add(new(application, "FriendlyAppName", ApplicationName));
        entries.Add(new($@"{application}\DefaultIcon", null, icon));
        entries.Add(new($@"{application}\shell\open\command", null, command));
        foreach (var type in FileTypes)
            entries.Add(new($@"{application}\SupportedTypes", type.Extension, string.Empty));

        entries.Add(new(CapabilitiesKey, "ApplicationName", ApplicationName));
        entries.Add(new(CapabilitiesKey, "ApplicationDescription", "Engineering calculations written as worksheets"));
        entries.Add(new(CapabilitiesKey, "ApplicationIcon", icon));
        foreach (var type in FileTypes)
            entries.Add(new($@"{CapabilitiesKey}\FileAssociations", type.Extension, type.ProgId));
        entries.Add(new(RegisteredApplicationsKey, RegisteredName, CapabilitiesKey));

        return entries;
    }

    /// <summary>
    /// Whether to set <paramref name="type"/>'s extension to open with OCP's ProgID, given the
    /// ProgID the current user's registry names for it now (null or empty when none).
    /// </summary>
    public static bool ShouldClaim(AssociatedFileType type, string? currentProgId) =>
        type.ClaimWhenUnowned && (string.IsNullOrEmpty(currentProgId) || currentProgId == type.ProgId);

    /// <summary>The keys unregistering deletes, with everything under them.</summary>
    public static IReadOnlyList<string> KeysToDelete(string exePath) =>
        [.. FileTypes.Select(t => $@"{ClassesKey}\{t.ProgId}"), ApplicationKey(exePath), CapabilitiesKey];

    /// <summary>
    /// Whether <paramref name="command"/>, a registered open command, runs the program at
    /// <paramref name="exePath"/>: false after OCP's folder was moved, so the registration should
    /// be written again.
    /// </summary>
    public static bool RunsProgram(string? command, string exePath)
    {
        if (string.IsNullOrWhiteSpace(command))
            return false;

        var text = command.Trim();
        string program;
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            program = end < 0 ? text[1..] : text[1..end];
        }
        else
        {
            var space = text.IndexOf(' ');
            program = space < 0 ? text : text[..space];
        }

        try
        {
            return string.Equals(Path.GetFullPath(program), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
