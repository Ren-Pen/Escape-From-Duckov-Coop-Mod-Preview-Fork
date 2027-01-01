namespace EscapeFromDuckovCoopMod;

internal static class BuildInfo
{
    internal const string Name = "EscapeFromDuckovCoopMod";
    internal const string Copyright = "Copyright ©  2026";
    internal const string ModVersion = "1.5.4-pre";
    // Keep the fork's display version separate from the lobby and handshake version.
    internal const string UnofficialVersion = "1.0.1";
    internal const string DisplayName = Name + " Unofficial-v" + UnofficialVersion + " (base on v" + ModVersion + ")";
    internal const string AssemblyNumericVersion = "1.5.4.0";
    internal static readonly bool RuntimeVerboseLoggingEnabled = false;
    internal static readonly bool RuntimeCriticalLoggingEnabled = true;
    internal static readonly bool RuntimePerfLoggingEnabled = false;
}
