using CadDetailLibrary.Models;
using CadDetailLibrary.Services;
using Xunit;

namespace CadDetailLibrary.Tests;

public sealed class DrawingLibraryTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _builtinRoot;
    private readonly string _userRoot;

    public DrawingLibraryTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ctlib_pub_test_{Guid.NewGuid():N}");
        _builtinRoot = Path.Combine(_tempRoot, "builtin");
        _userRoot = Path.Combine(_tempRoot, "user");
        Directory.CreateDirectory(_builtinRoot);
        Directory.CreateDirectory(_userRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void LibrarySettingsCodec_往返与损坏容错()
    {
        var original = new LibrarySettings
        {
            UserLibraryPath = @"D:\TeamLibrary",
            DefaultScale = 2.5,
            DefaultRotationDeg = 90,
            InsertAsBlock = true,
            LastSelectedCategoryPath = @"D:\TeamLibrary\节点"
        };

        string json = LibrarySettingsCodec.Encode(original);
        LibrarySettings decoded = LibrarySettingsCodec.Decode(json);

        Assert.Equal(original.UserLibraryPath, decoded.UserLibraryPath);
        Assert.Equal(2.5, decoded.DefaultScale);
        Assert.Equal(90, decoded.DefaultRotationDeg);
        Assert.True(decoded.InsertAsBlock);

        LibrarySettings fallback = LibrarySettingsCodec.Decode("{bad json");
        Assert.Equal(1.0, fallback.DefaultScale);
        Assert.False(fallback.InsertAsBlock);
    }

    [Fact]
    public void LibraryPathHelper_多框架共享同一Library目录()
    {
        string net48Dll = Path.Combine(_tempRoot, "Windows", "net48", "CadDetailLibrary.dll");
        string net8Dll = Path.Combine(_tempRoot, "Windows", "net8", "CadDetailLibrary.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(net48Dll)!);
        Directory.CreateDirectory(Path.GetDirectoryName(net8Dll)!);

        string expected = Path.Combine(_tempRoot, "Windows", "Library", "User");
        Assert.Equal(expected, LibraryPathHelper.GetDefaultUserLibraryPath(net48Dll));
        Assert.Equal(expected, LibraryPathHelper.GetDefaultUserLibraryPath(net8Dll));
    }

    [Fact]
    public void MaintenanceMode_口令校验与院标版本及内置库解锁编辑()
    {
        Assert.True(LibraryMaintenanceAuth.VerifyPasscode("88888888"));
        Assert.False(LibraryMaintenanceAuth.VerifyPasscode("123456"));

        var manifest = new BuiltinLibraryManifest { Version = "V2.1", UpdatedDate = "2026-12-23" };
        Assert.True(BuiltinManifestStore.Save(_builtinRoot, manifest, out _));
        BuiltinLibraryManifest loaded = BuiltinManifestStore.Load(_builtinRoot);
        Assert.Equal("V2.1", loaded.Version);
        Assert.Equal("2026-12-23", loaded.UpdatedDate);

        var repo = new LibraryRepository(_builtinRoot, _userRoot);
        string builtinCat = Path.Combine(_builtinRoot, "01_基础");
        Directory.CreateDirectory(builtinCat);
        string builtinDwg = Path.Combine(builtinCat, "独立基础.dwg");
        File.WriteAllText(builtinDwg, "dwg");

        Assert.False(repo.RenameItem(builtinDwg, "新名称", out _, out _));

        repo.IsBuiltinMaintenanceMode = true;
        LibraryIndexStore.Upsert(_builtinRoot, builtinDwg, new LibraryItemMetadata { ApplicableConditions = "独立基础通用" });
        Assert.True(repo.RenameItem(builtinDwg, "扩展基础", out string renamed, out _));
        Assert.True(File.Exists(renamed));
        Assert.Equal("独立基础通用", LibraryIndexStore.TryGet(_builtinRoot, renamed)?.GetEffectiveConditions());
    }

    [Fact]
    public void ExportAndImportZip_保留分类与适用条件并防重名()
    {
        var repoA = new LibraryRepository(_builtinRoot, _userRoot);
        Assert.True(repoA.CreateCategory(_userRoot, "楼梯节点", out string stairDir, out _));
        string dwgA = Path.Combine(stairDir, "AT楼梯.dwg");
        File.WriteAllText(dwgA, "stair-dwg-bytes");
        LibraryIndexStore.Upsert(_userRoot, dwgA, new LibraryItemMetadata
        {
            ApplicableConditions = "抗震设防烈度 7 度"
        });

        string zipPath = Path.Combine(_tempRoot, "export.zip");
        Assert.True(repoA.ExportUserLibraryToZip(zipPath, out int dwgCount, out _));
        Assert.Equal(1, dwgCount);
        Assert.True(File.Exists(zipPath));

        string userB = Path.Combine(_tempRoot, "userB");
        var repoB = new LibraryRepository(_builtinRoot, userB);
        repoB.EnsureUserRootExists();

        Assert.True(repoB.ImportLibraryZip(zipPath, userB, out int imported1, out _, out _));
        Assert.Equal(1, imported1);
        string importedFile1 = Path.Combine(userB, "楼梯节点", "AT楼梯.dwg");
        Assert.True(File.Exists(importedFile1));
        Assert.Equal("抗震设防烈度 7 度", LibraryIndexStore.TryGet(userB, importedFile1)?.GetEffectiveConditions());

        Assert.True(repoB.ImportLibraryZip(zipPath, userB, out int imported2, out _, out _));
        Assert.Equal(1, imported2);
        string importedFile2 = Path.Combine(userB, "楼梯节点", "AT楼梯_2.dwg");
        Assert.True(File.Exists(importedFile2));
    }
}
