using System.Reflection;

namespace CockpitOverlay.Core;

public static class AppVersion
{
    public static string FullInformationalVersion { get; } = ReadInformationalVersion();

    public static string DisplayVersion { get; } = StripBuildMetadata(FullInformationalVersion);

    public static string StripBuildMetadata(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
            return "0.0.0";

        var trimmed = informationalVersion.Trim();
        var plusIdx = trimmed.IndexOf('+');
        var core = plusIdx >= 0 ? trimmed[..plusIdx] : trimmed;
        return string.IsNullOrWhiteSpace(core) ? "0.0.0" : core;
    }

    private static string ReadInformationalVersion()
    {
        var asm = typeof(AppVersion).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
            return info;

        var ver = asm.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "0.0.0";
    }
}
