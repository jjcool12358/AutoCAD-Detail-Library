using CadDetailLibrary.Compat;
using System.IO.Compression;
using System.Text;
using CadDetailLibrary.Models;

namespace CadDetailLibrary.Services;

internal sealed record LibraryImportSummary(int ImportedCount, int SkippedCount);

internal sealed record LibraryCategoryOption(string DisplayPath, string FullPath);

internal sealed class LibraryRepository
{
    internal string BuiltinRootPath { get; }
    internal string UserRootPath { get; private set; }
    internal bool IsBuiltinMaintenanceMode { get; set; }

    internal LibraryRepository(string builtinRootPath, string userRootPath)
    {
        BuiltinRootPath = builtinRootPath;
        UserRootPath = userRootPath;
    }

    internal void UpdateUserRootPath(string newUserRootPath)
    {
        if (!string.IsNullOrWhiteSpace(newUserRootPath))
        {
            UserRootPath = newUserRootPath.Trim();
        }
    }

    internal void EnsureUserRootExists()
    {
        Directory.CreateDirectory(UserRootPath);
    }

    internal string GetRootPath(LibraryRootKind kind) =>
        kind == LibraryRootKind.Builtin ? BuiltinRootPath : UserRootPath;

    internal bool CanEditRoot(LibraryRootKind kind) =>
        kind == LibraryRootKind.User || IsBuiltinMaintenanceMode;

    internal string ResolveRootForPath(string path) =>
        IsInsideBuiltinLibrary(path) ? BuiltinRootPath : UserRootPath;

    internal bool IsWritableTarget(string path) =>
        IsInsideUserLibrary(path) || (IsBuiltinMaintenanceMode && IsInsideBuiltinLibrary(path));

    internal List<LibraryCategoryOption> GetAllUserCategoryDirectories() =>
        GetAllEditableCategoryDirectories(includeBuiltin: false);

    internal List<LibraryCategoryOption> GetAllEditableCategoryDirectories(bool includeBuiltin)
    {
        EnsureUserRootExists();
        var options = new List<LibraryCategoryOption>();

        if (includeBuiltin)
        {
            Directory.CreateDirectory(BuiltinRootPath);
            options.Add(new LibraryCategoryOption("内置院标库（根目录）", BuiltinRootPath));
            CollectDirectories(BuiltinRootPath, BuiltinRootPath, "内置院标库", options);
        }

        options.Add(new LibraryCategoryOption("我的图库（根目录）", UserRootPath));
        CollectDirectories(UserRootPath, UserRootPath, "我的图库", options);
        return options;
    }

    private static void CollectDirectories(
        string currentDir,
        string rootPath,
        string prefix,
        List<LibraryCategoryOption> options)
    {
        try
        {
            foreach (string sub in Directory.EnumerateDirectories(currentDir)
                         .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase))
            {
                string rel = NetCompat.GetRelativePath(rootPath, sub).Replace('\\', '/');
                options.Add(new LibraryCategoryOption($"{prefix} / {rel}", sub));
                CollectDirectories(sub, rootPath, prefix, options);
            }
        }
        catch
        {
        }
    }

    internal LibraryCategoryNode ScanTree(LibraryRootKind kind, string rootPath)
    {
        string rootTitle;
        if (kind == LibraryRootKind.Builtin)
        {
            BuiltinLibraryManifest manifest = BuiltinManifestStore.Load(BuiltinRootPath);
            string tag = IsBuiltinMaintenanceMode ? "维护中" : "只读";
            rootTitle = $"内置院标库 [{manifest.Version} · {manifest.UpdatedDate}]（{tag}）";
        }
        else
        {
            rootTitle = "我的图库";
        }

        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            return new LibraryCategoryNode(rootTitle, rootPath, string.Empty, kind, [], 0);
        }

        return BuildCategoryNode(rootTitle, rootPath, rootPath, kind);
    }

    internal List<LibraryItemInfo> GetItemsInCategory(
        string directoryPath,
        string rootPath,
        LibraryRootKind kind,
        bool recursive,
        string? keyword)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return [];
        }

        SearchOption option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        string trimmedKeyword = keyword?.Trim() ?? string.Empty;

        var items = new List<LibraryItemInfo>();
        foreach (string file in Directory.EnumerateFiles(directoryPath, "*.dwg", option))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (!string.IsNullOrWhiteSpace(trimmedKeyword)
                && !NetCompat.ContainsIgnoreCase(name, trimmedKeyword))
            {
                continue;
            }

            var info = new FileInfo(file);
            string relDir = NetCompat.GetRelativePath(rootPath, Path.GetDirectoryName(file) ?? rootPath);
            if (relDir == ".")
            {
                relDir = string.Empty;
            }

            items.Add(new LibraryItemInfo(
                name,
                file,
                relDir,
                kind,
                info.Length,
                info.LastWriteTimeUtc));
        }

        return items
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    internal bool CreateCategory(string parentDir, string folderName, out string createdPath, out string error)
    {
        createdPath = string.Empty;
        string clean = LibraryPathHelper.SanitizeName(folderName);
        if (string.IsNullOrWhiteSpace(clean))
        {
            error = "分类名称不能为空或包含非法字符。";
            return false;
        }

        if (!IsWritableTarget(parentDir))
        {
            error = "内置院标库当前为只读锁定状态，请先解锁维护模式或在【我的图库】下新建分类。";
            return false;
        }

        Directory.CreateDirectory(parentDir);
        string target = Path.Combine(parentDir, clean);
        if (Directory.Exists(target))
        {
            error = $"分类“{clean}”已存在。";
            return false;
        }

        Directory.CreateDirectory(target);
        createdPath = target;
        error = string.Empty;
        return true;
    }

    internal bool RenameCategory(string dirPath, string newName, out string newPath, out string error)
    {
        newPath = dirPath;
        if (!IsWritableTarget(dirPath) || PathsEqual(dirPath, UserRootPath) || PathsEqual(dirPath, BuiltinRootPath))
        {
            error = "不能重命名锁定的内置库或根分类。";
            return false;
        }

        string clean = LibraryPathHelper.SanitizeName(newName);
        if (string.IsNullOrWhiteSpace(clean))
        {
            error = "新分类名称无效。";
            return false;
        }

        string? parent = Path.GetDirectoryName(dirPath);
        if (string.IsNullOrWhiteSpace(parent))
        {
            error = "无法确定上级目录。";
            return false;
        }

        string target = Path.Combine(parent, clean);
        if (PathsEqual(dirPath, target))
        {
            error = string.Empty;
            return true;
        }

        if (Directory.Exists(target))
        {
            error = $"同名分类“{clean}”已存在。";
            return false;
        }

        Directory.Move(dirPath, target);
        newPath = target;
        error = string.Empty;
        return true;
    }

    internal bool DeleteCategory(string dirPath, out string error)
    {
        if (!IsWritableTarget(dirPath) || PathsEqual(dirPath, UserRootPath) || PathsEqual(dirPath, BuiltinRootPath))
        {
            error = "不能删除锁定的内置库或根分类。";
            return false;
        }

        if (!Directory.Exists(dirPath))
        {
            error = "目标分类目录不存在。";
            return false;
        }

        Directory.Delete(dirPath, recursive: true);
        error = string.Empty;
        return true;
    }

    internal bool RenameItem(string dwgPath, string newBaseName, out string newPath, out string error)
    {
        newPath = dwgPath;
        if (!IsWritableTarget(dwgPath))
        {
            error = "内置院标库当前为只读锁定状态，请先解锁维护模式或复制到【我的图库】后再重命名。";
            return false;
        }

        string clean = LibraryPathHelper.SanitizeName(newBaseName);
        if (clean.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean.Substring(0, clean.Length - 4);
        }

        if (string.IsNullOrWhiteSpace(clean))
        {
            error = "新大样名称无效。";
            return false;
        }

        string? dir = Path.GetDirectoryName(dwgPath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            error = "无法确定所在目录。";
            return false;
        }

        string target = Path.Combine(dir, $"{clean}.dwg");
        if (PathsEqual(dwgPath, target))
        {
            error = string.Empty;
            return true;
        }

        if (File.Exists(target))
        {
            error = $"同名大样“{clean}”已存在。";
            return false;
        }

        File.Move(dwgPath, target);
        string indexRoot = ResolveRootForPath(dwgPath);
        LibraryIndexStore.RenameKey(indexRoot, dwgPath, target);
        newPath = target;
        error = string.Empty;
        return true;
    }

    internal bool DeleteItem(string dwgPath, out string error)
    {
        if (!IsWritableTarget(dwgPath))
        {
            error = "内置院标库当前为只读锁定状态，不能删除。";
            return false;
        }

        if (!File.Exists(dwgPath))
        {
            error = "目标大样文件不存在。";
            return false;
        }

        File.Delete(dwgPath);
        LibraryIndexStore.RemoveKey(ResolveRootForPath(dwgPath), dwgPath);
        error = string.Empty;
        return true;
    }

    internal bool MoveItem(string dwgPath, string targetDir, out string newPath, out string error)
    {
        newPath = dwgPath;
        if (!IsWritableTarget(dwgPath))
        {
            error = "内置院标库当前为只读锁定状态，不能移动。";
            return false;
        }

        if (!IsWritableTarget(targetDir))
        {
            error = "目标目录不可写（内置库未解锁维护模式）。";
            return false;
        }

        if (!File.Exists(dwgPath))
        {
            error = "源文件不存在。";
            return false;
        }

        Directory.CreateDirectory(targetDir);

        string? srcDir = Path.GetDirectoryName(dwgPath);
        if (!string.IsNullOrWhiteSpace(srcDir) && PathsEqual(srcDir, targetDir))
        {
            error = string.Empty;
            return true;
        }

        string baseName = Path.GetFileNameWithoutExtension(dwgPath);
        newPath = LibraryPathHelper.ResolveUniqueDwgPath(targetDir, baseName);
        File.Move(dwgPath, newPath);

        string oldRoot = ResolveRootForPath(dwgPath);
        string newRoot = ResolveRootForPath(newPath);
        if (PathsEqual(oldRoot, newRoot))
        {
            LibraryIndexStore.RenameKey(oldRoot, dwgPath, newPath);
        }
        else
        {
            LibraryItemMetadata? meta = LibraryIndexStore.TryGet(oldRoot, dwgPath);
            if (meta is not null)
            {
                LibraryIndexStore.RemoveKey(oldRoot, dwgPath);
                LibraryIndexStore.Upsert(newRoot, newPath, meta);
            }
        }

        error = string.Empty;
        return true;
    }

    internal (int MovedCount, int SkippedCount, List<string> NewPaths) MoveItems(
        IEnumerable<string> dwgPaths,
        string targetDir)
    {
        int moved = 0;
        int skipped = 0;
        var newPaths = new List<string>();

        foreach (string path in dwgPaths)
        {
            string? srcDir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(srcDir) && PathsEqual(srcDir, targetDir))
            {
                skipped++;
                continue;
            }

            if (MoveItem(path, targetDir, out string newPath, out _))
            {
                moved++;
                newPaths.Add(newPath);
            }
            else
            {
                skipped++;
            }
        }

        return (moved, skipped, newPaths);
    }

    internal bool CopyItemToUserLibrary(string sourceDwgPath, string targetUserDir, out string destPath, out string error)
    {
        destPath = string.Empty;
        if (!File.Exists(sourceDwgPath))
        {
            error = "源文件不存在。";
            return false;
        }

        string destDir = IsInsideUserLibrary(targetUserDir) ? targetUserDir : UserRootPath;
        Directory.CreateDirectory(destDir);

        string baseName = Path.GetFileNameWithoutExtension(sourceDwgPath);
        destPath = LibraryPathHelper.ResolveUniqueDwgPath(destDir, baseName);
        File.Copy(sourceDwgPath, destPath, overwrite: false);

        string srcRoot = ResolveRootForPath(sourceDwgPath);
        LibraryItemMetadata? meta = LibraryIndexStore.TryGet(srcRoot, sourceDwgPath);
        if (meta is not null)
        {
            LibraryIndexStore.Upsert(UserRootPath, destPath, new LibraryItemMetadata
            {
                SourceDrawing = meta.SourceDrawing,
                WidthMm = meta.WidthMm,
                HeightMm = meta.HeightMm,
                DetectMode = meta.DetectMode,
                ImportedAtUtc = DateTime.UtcNow,
                ApplicableConditions = meta.ApplicableConditions,
                Tags = meta.Tags,
                Notes = meta.Notes
            });
        }

        error = string.Empty;
        return true;
    }

    internal LibraryImportSummary ImportDwgFiles(
        IEnumerable<string> sourceFiles,
        string targetDir,
        bool overwriteExisting)
    {
        string destDir = IsWritableTarget(targetDir) ? targetDir : UserRootPath;
        Directory.CreateDirectory(destDir);

        int imported = 0;
        int skipped = 0;

        foreach (string src in sourceFiles)
        {
            if (string.IsNullOrWhiteSpace(src)
                || !File.Exists(src)
                || !src.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
                continue;
            }

            string baseName = LibraryPathHelper.SanitizeName(Path.GetFileNameWithoutExtension(src));
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "未命名大样";
            }

            string directDest = Path.Combine(destDir, $"{baseName}.dwg");
            if (File.Exists(directDest))
            {
                if (PathsEqual(src, directDest))
                {
                    skipped++;
                    continue;
                }

                if (overwriteExisting)
                {
                    File.Copy(src, directDest, overwrite: true);
                    imported++;
                }
                else
                {
                    string unique = LibraryPathHelper.ResolveUniqueDwgPath(destDir, baseName);
                    File.Copy(src, unique, overwrite: false);
                    imported++;
                }
            }
            else
            {
                File.Copy(src, directDest, overwrite: false);
                imported++;
            }
        }

        return new LibraryImportSummary(imported, skipped);
    }

    internal LibraryImportSummary ImportFolder(
        string sourceFolder,
        string targetDir,
        bool overwriteExisting)
    {
        if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
        {
            return new LibraryImportSummary(0, 0);
        }

        string baseDest = IsWritableTarget(targetDir) ? targetDir : UserRootPath;
        string rootFolderName = LibraryPathHelper.SanitizeName(Path.GetFileName(sourceFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        string targetSubRoot = string.IsNullOrWhiteSpace(rootFolderName)
            ? baseDest
            : Path.Combine(baseDest, rootFolderName);

        int imported = 0;
        int skipped = 0;

        foreach (string srcFile in Directory.EnumerateFiles(sourceFolder, "*.dwg", SearchOption.AllDirectories))
        {
            string relDir = NetCompat.GetRelativePath(sourceFolder, Path.GetDirectoryName(srcFile) ?? sourceFolder);
            string destDir = relDir == "." ? targetSubRoot : Path.Combine(targetSubRoot, relDir);
            LibraryImportSummary single = ImportDwgFiles([srcFile], destDir, overwriteExisting);
            imported += single.ImportedCount;
            skipped += single.SkippedCount;
        }

        return new LibraryImportSummary(imported, skipped);
    }

    internal bool ExportUserLibraryToZip(string zipFilePath, out int dwgCount, out string error)
    {
        dwgCount = 0;
        error = string.Empty;
        try
        {
            EnsureUserRootExists();
            if (File.Exists(zipFilePath))
            {
                File.Delete(zipFilePath);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(zipFilePath)!);
            using ZipArchive archive = ZipFile.Open(zipFilePath, ZipArchiveMode.Create);

            foreach (string file in Directory.EnumerateFiles(UserRootPath, "*.dwg", SearchOption.AllDirectories))
            {
                string rel = NetCompat.GetRelativePath(UserRootPath, file).Replace('\\', '/');
                archive.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                dwgCount++;
            }

            string indexPath = LibraryIndexStore.GetIndexPath(UserRootPath);
            if (File.Exists(indexPath))
            {
                archive.CreateEntryFromFile(indexPath, "index.json", CompressionLevel.Optimal);
            }

            return true;
        }
        catch (System.Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal bool ImportLibraryZip(
        string zipFilePath,
        string targetBaseDir,
        out int importedCount,
        out int skippedCount,
        out string error)
    {
        importedCount = 0;
        skippedCount = 0;
        error = string.Empty;

        if (!File.Exists(zipFilePath))
        {
            error = "找不到图库压缩包文件。";
            return false;
        }

        string destBase = IsWritableTarget(targetBaseDir) ? targetBaseDir : UserRootPath;
        string destRoot = ResolveRootForPath(destBase);
        Directory.CreateDirectory(destBase);

        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zipFilePath);
            Dictionary<string, LibraryItemMetadata> sourceIndex = new(StringComparer.OrdinalIgnoreCase);

            ZipArchiveEntry? indexEntry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/'), "index.json", StringComparison.OrdinalIgnoreCase));
            if (indexEntry is not null)
            {
                using Stream s = indexEntry.Open();
                using var sr = new StreamReader(s, Encoding.UTF8);
                sourceIndex = LibraryIndexCodec.Decode(sr.ReadToEnd());
            }

            Dictionary<string, LibraryItemMetadata> destIndex = LibraryIndexStore.Load(destRoot);

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string relRaw = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrWhiteSpace(relRaw)
                    || relRaw.EndsWith("/")
                    || !relRaw.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // 防止压缩包内的路径穿越攻击
                if (relRaw.Split('/').Any(seg => seg == ".." || string.IsNullOrWhiteSpace(seg)))
                {
                    skippedCount++;
                    continue;
                }

                string? relDir = Path.GetDirectoryName(relRaw.Replace('/', Path.DirectorySeparatorChar));
                string targetDir = string.IsNullOrEmpty(relDir)
                    ? destBase
                    : Path.Combine(destBase, relDir);
                Directory.CreateDirectory(targetDir);

                string baseName = Path.GetFileNameWithoutExtension(relRaw);
                string finalPath = LibraryPathHelper.ResolveUniqueDwgPath(targetDir, baseName);
                entry.ExtractToFile(finalPath, overwrite: false);
                importedCount++;

                if (sourceIndex.TryGetValue(relRaw, out LibraryItemMetadata? meta))
                {
                    string newKey = LibraryPathHelper.NormalizeRelativeKey(destRoot, finalPath);
                    destIndex[newKey] = meta;
                }
            }

            LibraryIndexStore.Save(destRoot, destIndex);
            return true;
        }
        catch (System.Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal bool IsInsideUserLibrary(string path) =>
        IsInsideDirectory(path, UserRootPath);

    internal bool IsInsideBuiltinLibrary(string path) =>
        IsInsideDirectory(path, BuiltinRootPath);

    private static bool IsInsideDirectory(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        string normalizedTarget = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return string.Equals(normalizedTarget, normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || normalizedTarget.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static LibraryCategoryNode BuildCategoryNode(
        string displayName,
        string dirPath,
        string rootPath,
        LibraryRootKind kind)
    {
        int directCount = 0;
        try
        {
            directCount = Directory.EnumerateFiles(dirPath, "*.dwg", SearchOption.TopDirectoryOnly).Count();
        }
        catch
        {
        }

        var children = new List<LibraryCategoryNode>();
        try
        {
            foreach (string subDir in Directory.EnumerateDirectories(dirPath)
                         .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase))
            {
                string subName = Path.GetFileName(subDir);
                children.Add(BuildCategoryNode(subName, subDir, rootPath, kind));
            }
        }
        catch
        {
        }

        string rel = NetCompat.GetRelativePath(rootPath, dirPath);
        if (rel == ".")
        {
            rel = string.Empty;
        }

        return new LibraryCategoryNode(displayName, dirPath, rel, kind, children, directCount);
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
}

internal static class BuiltinManifestStore
{
    private const string FileName = "builtin-manifest.json";

    internal static string GetManifestPath(string builtinRootPath) =>
        Path.Combine(builtinRootPath, FileName);

    internal static BuiltinLibraryManifest Load(string builtinRootPath)
    {
        string path = GetManifestPath(builtinRootPath);
        try
        {
            if (!File.Exists(path))
            {
                return new BuiltinLibraryManifest();
            }

            string json = File.ReadAllText(path, Encoding.UTF8);
            return BuiltinManifestCodec.Decode(json);
        }
        catch
        {
            return new BuiltinLibraryManifest();
        }
    }

    internal static bool Save(string builtinRootPath, BuiltinLibraryManifest manifest, out string error)
    {
        error = string.Empty;
        try
        {
            Directory.CreateDirectory(builtinRootPath);
            string path = GetManifestPath(builtinRootPath);
            File.WriteAllText(path, BuiltinManifestCodec.Encode(manifest), new UTF8Encoding(false));
            return true;
        }
        catch (System.Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

internal static class LibraryIndexStore
{
    private const string IndexFileName = "index.json";

    internal static string GetIndexPath(string rootPath) =>
        Path.Combine(rootPath, IndexFileName);

    internal static Dictionary<string, LibraryItemMetadata> Load(string rootPath)
    {
        string path = GetIndexPath(rootPath);
        try
        {
            if (!File.Exists(path))
            {
                return new Dictionary<string, LibraryItemMetadata>(StringComparer.OrdinalIgnoreCase);
            }

            string json = File.ReadAllText(path, Encoding.UTF8);
            return LibraryIndexCodec.Decode(json);
        }
        catch
        {
            return new Dictionary<string, LibraryItemMetadata>(StringComparer.OrdinalIgnoreCase);
        }
    }

    internal static void Save(string rootPath, IReadOnlyDictionary<string, LibraryItemMetadata> index)
    {
        try
        {
            Directory.CreateDirectory(rootPath);
            string path = GetIndexPath(rootPath);
            File.WriteAllText(path, LibraryIndexCodec.Encode(index), new UTF8Encoding(false));
        }
        catch
        {
        }
    }

    internal static LibraryItemMetadata? TryGet(string rootPath, string dwgPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(dwgPath))
        {
            return null;
        }

        Dictionary<string, LibraryItemMetadata> index = Load(rootPath);
        string key = LibraryPathHelper.NormalizeRelativeKey(rootPath, dwgPath);
        return index.TryGetValue(key, out LibraryItemMetadata? meta) ? meta : null;
    }

    internal static void Upsert(string rootPath, string dwgPath, LibraryItemMetadata metadata)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(dwgPath))
        {
            return;
        }

        Dictionary<string, LibraryItemMetadata> index = Load(rootPath);
        string key = LibraryPathHelper.NormalizeRelativeKey(rootPath, dwgPath);
        index[key] = metadata;
        Save(rootPath, index);
    }

    internal static void RenameKey(string rootPath, string oldDwgPath, string newDwgPath)
    {
        Dictionary<string, LibraryItemMetadata> index = Load(rootPath);
        string oldKey = LibraryPathHelper.NormalizeRelativeKey(rootPath, oldDwgPath);
        if (!index.TryGetValue(oldKey, out LibraryItemMetadata? meta))
        {
            return;
        }

        index.Remove(oldKey);
        string newKey = LibraryPathHelper.NormalizeRelativeKey(rootPath, newDwgPath);
        index[newKey] = meta;
        Save(rootPath, index);
    }

    internal static void RemoveKey(string rootPath, string dwgPath)
    {
        Dictionary<string, LibraryItemMetadata> index = Load(rootPath);
        string key = LibraryPathHelper.NormalizeRelativeKey(rootPath, dwgPath);
        if (index.Remove(key))
        {
            Save(rootPath, index);
        }
    }
}

internal static class LibrarySettingsStore
{
    internal static LibrarySettings Load(string? assemblyLocation = null)
    {
        string path = LibraryPathHelper.GetSettingsFilePath(assemblyLocation);
        try
        {
            if (!File.Exists(path))
            {
                return new LibrarySettings();
            }

            string json = File.ReadAllText(path, Encoding.UTF8);
            return LibrarySettingsCodec.Decode(json);
        }
        catch
        {
            return new LibrarySettings();
        }
    }

    internal static void Save(LibrarySettings settings, string? assemblyLocation = null)
    {
        try
        {
            string path = LibraryPathHelper.GetSettingsFilePath(assemblyLocation);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, LibrarySettingsCodec.Encode(settings), new UTF8Encoding(false));
        }
        catch
        {
        }
    }
}
