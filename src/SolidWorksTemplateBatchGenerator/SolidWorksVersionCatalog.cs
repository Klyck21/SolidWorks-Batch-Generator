using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace SolidWorksTemplateBatchGenerator;

internal static class SolidWorksVersionCatalog
{
    public static IReadOnlyList<SolidWorksInstallationInfo> Discover()
    {
        var result = new List<SolidWorksInstallationInfo>();

        using var uninstallKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        if (uninstallKey != null)
        {
            foreach (var subKeyName in uninstallKey.GetSubKeyNames())
            {
                using var subKey = uninstallKey.OpenSubKey(subKeyName);
                var displayName = subKey?.GetValue("DisplayName") as string;
                if (string.IsNullOrWhiteSpace(displayName) || !displayName!.StartsWith("SOLIDWORKS ", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!TryExtractYear(displayName, out var year))
                {
                    continue;
                }

                var majorVersion = year - 1992;
                var progId = "SldWorks.Application." + majorVersion;
                var installLocation = (subKey?.GetValue("InstallLocation") as string ?? string.Empty).Trim();
                var executablePath = ResolveExecutablePath(installLocation);

                result.Add(new SolidWorksInstallationInfo
                {
                    DisplayName = displayName,
                    Year = year,
                    MajorVersion = majorVersion,
                    ProgId = progId,
                    InstallLocation = installLocation,
                    ExecutablePath = executablePath
                });
            }
        }

        using var classRoot = Registry.ClassesRoot;
        foreach (var progId in classRoot.GetSubKeyNames().Where(name => name.StartsWith("SldWorks.Application.", StringComparison.OrdinalIgnoreCase)))
        {
            if (!int.TryParse(progId.Split('.').Last(), out var majorVersion))
            {
                continue;
            }

            if (result.Any(item => string.Equals(item.ProgId, progId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            result.Add(new SolidWorksInstallationInfo
            {
                DisplayName = "SOLIDWORKS " + (1992 + majorVersion),
                Year = 1992 + majorVersion,
                MajorVersion = majorVersion,
                ProgId = progId
            });
        }

        if (!result.Any())
        {
            result.Add(new SolidWorksInstallationInfo
            {
                DisplayName = "默认 SolidWorks",
                Year = 0,
                MajorVersion = 0,
                ProgId = "SldWorks.Application"
            });
        }

        return result
            .GroupBy(item => item.PersistedKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderByDescending(item => item.Year)
            .ToList();
    }

    private static bool TryExtractYear(string displayName, out int year)
    {
        year = 0;
        var parts = displayName.Split(' ');
        foreach (var part in parts)
        {
            if (part.Length == 4 && int.TryParse(part, out year) && year >= 2000 && year <= 2100)
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveExecutablePath(string installLocation)
    {
        if (string.IsNullOrWhiteSpace(installLocation))
        {
            return string.Empty;
        }

        var directPath = Path.Combine(installLocation, "SLDWORKS.exe");
        if (File.Exists(directPath))
        {
            return directPath;
        }

        return string.Empty;
    }
}

internal static class AppSettingsStore
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SolidWorksTemplateBatchGenerator");

    private static readonly string SettingsPath = Path.Combine(SettingsDirectory, "settings.txt");

    public static string LoadPreferredVersionKey()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return File.ReadAllText(SettingsPath).Trim();
            }
        }
        catch
        {
        }

        return string.Empty;
    }

    public static void SavePreferredVersionKey(string versionKey)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(SettingsPath, versionKey ?? string.Empty);
        }
        catch
        {
        }
    }
}
