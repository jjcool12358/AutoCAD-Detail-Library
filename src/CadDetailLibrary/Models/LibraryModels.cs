using System.Text.RegularExpressions;
using CadDetailLibrary.Compat;

namespace CadDetailLibrary.Models;

internal enum LibraryRootKind
{
    Builtin,
    User
}

internal sealed record LibraryCategoryNode(
    string Name,
    string FullPath,
    string RelativePath,
    LibraryRootKind RootKind,
    List<LibraryCategoryNode> Children,
    int DirectItemCount);

internal sealed record LibraryItemInfo(
    string Name,
    string FilePath,
    string CategoryRelativePath,
    LibraryRootKind RootKind,
    long FileSizeBytes,
    DateTime LastWriteTimeUtc);

internal sealed class LibraryItemMetadata
{
    public string? SourceDrawing { get; set; }
    public double WidthMm { get; set; }
    public double HeightMm { get; set; }
    public string? DetectMode { get; set; }
    public DateTime ImportedAtUtc { get; set; }
    public string? ApplicableConditions { get; set; }
    public string? Tags { get; set; }
    public string? Notes { get; set; }

    internal string GetEffectiveConditions()
    {
        if (!string.IsNullOrWhiteSpace(ApplicableConditions))
        {
            return ApplicableConditions.Trim();
        }

        string[] legacy = new[] { Tags, Notes }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .ToArray();
        return legacy.Length == 0 ? string.Empty : string.Join("；", legacy);
    }
}

internal sealed class LibrarySettings
{
    public string? UserLibraryPath { get; set; }
    public double DefaultScale { get; set; } = 1.0;
    public double DefaultRotationDeg { get; set; } = 0.0;
    public bool InsertAsBlock { get; set; } = false;
    public string? LastSelectedCategoryPath { get; set; }
}

internal static class LibrarySettingsCodec
{
    internal static string Encode(LibrarySettings settings) =>
        JsonCompat.Serialize(settings);

    internal static LibrarySettings Decode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new LibrarySettings();
        }

        try
        {
            LibrarySettings? parsed = JsonCompat.Deserialize<LibrarySettings>(json);
            if (parsed is null)
            {
                return new LibrarySettings();
            }

            if (parsed.DefaultScale <= 0 || double.IsNaN(parsed.DefaultScale) || double.IsInfinity(parsed.DefaultScale))
            {
                parsed.DefaultScale = 1.0;
            }

            if (double.IsNaN(parsed.DefaultRotationDeg) || double.IsInfinity(parsed.DefaultRotationDeg))
            {
                parsed.DefaultRotationDeg = 0.0;
            }

            return parsed;
        }
        catch
        {
            return new LibrarySettings();
        }
    }
}

internal static class LibraryIndexCodec
{
    internal static string Encode(IReadOnlyDictionary<string, LibraryItemMetadata> index)
    {
        var sorted = new SortedDictionary<string, LibraryItemMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, LibraryItemMetadata> kv in index)
        {
            sorted[kv.Key] = kv.Value;
        }
        return JsonCompat.Serialize(sorted);
    }

    internal static Dictionary<string, LibraryItemMetadata> Decode(string? json)
    {
        var result = new Dictionary<string, LibraryItemMetadata>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
        {
            return result;
        }

        try
        {
            Dictionary<string, LibraryItemMetadata>? parsed =
                JsonCompat.Deserialize<Dictionary<string, LibraryItemMetadata>>(json);
            if (parsed is null)
            {
                return result;
            }

            foreach (KeyValuePair<string, LibraryItemMetadata> kv in parsed)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value is null) continue;
                string normalizedKey = kv.Key.Replace('\\', '/').Trim();
                result[normalizedKey] = kv.Value;
            }
        }
        catch
        {
        }

        return result;
    }
}

internal sealed class BuiltinLibraryManifest
{
    public string Version { get; set; } = "V1.0";
    public string UpdatedDate { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public string Description { get; set; } = "设计院通用结构大样图库";
}

internal static class BuiltinManifestCodec
{
    internal static string Encode(BuiltinLibraryManifest manifest) =>
        JsonCompat.Serialize(manifest);

    internal static BuiltinLibraryManifest Decode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new BuiltinLibraryManifest();
        }

        try
        {
            BuiltinLibraryManifest? parsed = JsonCompat.Deserialize<BuiltinLibraryManifest>(json);
            if (parsed is null)
            {
                return new BuiltinLibraryManifest();
            }

            if (string.IsNullOrWhiteSpace(parsed.Version))
            {
                parsed.Version = "V1.0";
            }

            if (string.IsNullOrWhiteSpace(parsed.UpdatedDate))
            {
                parsed.UpdatedDate = DateTime.Today.ToString("yyyy-MM-dd");
            }

            return parsed;
        }
        catch
        {
            return new BuiltinLibraryManifest();
        }
    }
}

internal static class LibraryMaintenanceAuth
{
    private const string MaintenancePasscode = "88888888";

    internal static bool VerifyPasscode(string? input) =>
        string.Equals(input?.Trim(), MaintenancePasscode, StringComparison.Ordinal);
}

internal static class LibraryNameCleaner
{
    internal static string CleanExtractedTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string s = Regex.Replace(raw, @"\\[fFhHwWcCaApPqQtT][^;]*;", string.Empty);
        s = s.Replace("\\P", " ").Replace("\r", " ").Replace("\n", " ");
        s = LibraryPathHelper.SanitizeName(s);
        s = s.Trim(' ', '.', '-');
        if (s.Length > 45)
        {
            s = s.Substring(0, 45).TrimEnd();
        }

        return s;
    }
}

internal static class LibraryPathHelper
{
    internal static string SanitizeName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        char[] invalidChars = Path.GetInvalidFileNameChars();
        string cleaned = new string(rawName.Trim().Where(ch => !invalidChars.Contains(ch)).ToArray()).Trim();
        return cleaned.TrimEnd('.');
    }

    internal static string ResolveUniqueDwgPath(string targetDirectory, string baseName)
    {
        string safeBase = SanitizeName(baseName);
        if (string.IsNullOrWhiteSpace(safeBase))
        {
            safeBase = "未命名大样";
        }

        if (safeBase.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
        {
            safeBase = safeBase.Substring(0, safeBase.Length - 4);
        }

        string candidate = Path.Combine(targetDirectory, $"{safeBase}.dwg");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        for (int i = 2; i < 10000; i++)
        {
            string next = Path.Combine(targetDirectory, $"{safeBase}_{i}.dwg");
            if (!File.Exists(next))
            {
                return next;
            }
        }

        return Path.Combine(targetDirectory, $"{safeBase}_{Guid.NewGuid():N}.dwg");
    }

    internal static string NormalizeRelativeKey(string rootPath, string fullPath)
    {
        string rel = NetCompat.GetRelativePath(rootPath, fullPath);
        return rel.Replace('\\', '/').Trim();
    }

    internal static string GetFallbackConfigDirectory()
    {
        string? custom = Environment.GetEnvironmentVariable("CADTOOLBOX_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(custom))
        {
            return custom.Trim();
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "CadDetailLibrary");
    }

    internal static string GetPluginLibraryDirectory(string? assemblyLocation)
    {
        string baseDir = string.IsNullOrWhiteSpace(assemblyLocation)
            ? AppContext.BaseDirectory
            : Path.GetDirectoryName(assemblyLocation) ?? AppContext.BaseDirectory;
        string trimmed = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string folderName = Path.GetFileName(trimmed);
        if (string.Equals(folderName, "net48", StringComparison.OrdinalIgnoreCase)
            || string.Equals(folderName, "net8", StringComparison.OrdinalIgnoreCase)
            || string.Equals(folderName, "net8.0-windows", StringComparison.OrdinalIgnoreCase))
        {
            string? parent = Path.GetDirectoryName(trimmed);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                baseDir = parent;
            }
        }

        return Path.Combine(baseDir, "Library");
    }

    internal static string GetDefaultBuiltinLibraryPath(string? assemblyLocation) =>
        Path.Combine(GetPluginLibraryDirectory(assemblyLocation), "Builtin");

    internal static string GetDefaultUserLibraryPath(string? assemblyLocation = null)
    {
        string pluginUserDir = Path.Combine(GetPluginLibraryDirectory(assemblyLocation), "User");
        if (CanUseWritableDirectory(pluginUserDir))
        {
            return pluginUserDir;
        }

        return Path.Combine(GetFallbackConfigDirectory(), "Library");
    }

    internal static string GetSettingsFilePath(string? assemblyLocation = null)
    {
        string pluginLibDir = GetPluginLibraryDirectory(assemblyLocation);
        if (CanUseWritableDirectory(pluginLibDir))
        {
            return Path.Combine(pluginLibDir, "library-settings.json");
        }

        return Path.Combine(GetFallbackConfigDirectory(), "library-settings.json");
    }

    internal static string GetThumbnailCacheDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CadDetailLibrary",
            "ThumbCache");

    internal static bool CanUseWritableDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, $".write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
