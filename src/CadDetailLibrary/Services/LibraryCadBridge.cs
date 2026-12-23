using CadDetailLibrary.Compat;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Internal;
using CadDetailLibrary.Models;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace CadDetailLibrary.Services;

internal sealed record LibraryInsertRequest(
    string FilePath,
    string DisplayName,
    double Scale,
    double RotationDegrees,
    bool InsertAsBlock);

internal sealed record SingleCaptureConfirmResult(
    string Name,
    string TargetCategoryDir,
    bool OverwriteExisting);

internal static class LibraryCadBridge
{
    internal static double CalculateCenterLabelHeight(double boxWidth, double boxHeight)
    {
        double minSide = Math.Min(boxWidth, boxHeight);
        return Math.Max(600.0, minSide * 0.45);
    }

    internal static bool InsertDetail(Document doc, LibraryInsertRequest request, out string message)
    {
        if (string.IsNullOrWhiteSpace(request.FilePath) || !File.Exists(request.FilePath))
        {
            message = $"找不到大样文件：{request.FilePath}";
            return false;
        }

        double scale = request.Scale > 0 ? request.Scale : 1.0;
        double rotationRad = request.RotationDegrees * Math.PI / 180.0;

        Database targetDb = doc.Database;
        Editor ed = doc.Editor;

        string targetBlockName = request.InsertAsBlock
            ? ResolveBlockName(targetDb, request.DisplayName)
            : $"_CTLIB_TMP_{Guid.NewGuid():N}";

        ObjectId blockDefId;
        using (doc.LockDocument())
        {
            using (var sourceDb = new Database(false, true))
            {
                sourceDb.ReadDwgFile(request.FilePath, FileOpenMode.OpenForReadAndAllShare, true, null);
                sourceDb.CloseInput(true);
                blockDefId = targetDb.Insert(targetBlockName, sourceDb, false);
            }

            using Transaction tr = targetDb.TransactionManager.StartTransaction();
            var space = (BlockTableRecord)tr.GetObject(targetDb.CurrentSpaceId, OpenMode.ForWrite);
            using var bref = new BlockReference(Point3d.Origin, blockDefId)
            {
                ScaleFactors = new Scale3d(scale, scale, scale),
                Rotation = rotationRad
            };

            var jig = new LibraryInsertJig(bref, scale, rotationRad);
            PromptResult res = ed.Drag(jig);

            if (res.Status != PromptStatus.OK)
            {
                tr.Abort();
                CleanupTemporaryBlockDefinition(targetDb, targetBlockName, request.InsertAsBlock);
                message = "已取消插入大样。";
                return false;
            }

            if (request.InsertAsBlock)
            {
                space.AppendEntity(bref);
                tr.AddNewlyCreatedDBObject(bref, true);
                tr.Commit();
                message = $"已以块形式插入大样：{targetBlockName}";
                return true;
            }

            space.AppendEntity(bref);
            tr.AddNewlyCreatedDBObject(bref, true);
            bref.ExplodeToOwnerSpace();
            bref.Erase(true);

            if (tr.GetObject(blockDefId, OpenMode.ForWrite, false) is BlockTableRecord tempBtr && !tempBtr.IsErased)
            {
                tempBtr.Erase(true);
            }

            tr.Commit();
            message = $"已插入大样（独立图元）：{request.DisplayName}";
            return true;
        }
    }

    internal static bool ExportToDwg2018(
        Database sourceDb,
        ObjectId[] entityIds,
        Point3d baseWcs,
        string destPath,
        out string? errorMsg)
    {
        errorMsg = null;
        if (entityIds is null || entityIds.Length == 0)
        {
            errorMsg = "选中范围内没有可导出的有效实体。";
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            var objIds = new ObjectIdCollection(entityIds);
            using var destDb = new Database(true, true);
            destDb.Insunits = UnitsValue.Millimeters;
            destDb.Insbase = Point3d.Origin;

            var mapping = new IdMapping();
            ObjectId destMsId = SymbolUtilityServices.GetBlockModelSpaceId(destDb);
            sourceDb.WblockCloneObjects(objIds, destMsId, mapping, DuplicateRecordCloning.Replace, false);

            Vector3d disp = Point3d.Origin - baseWcs;
            if (disp.Length > 1e-6)
            {
                Matrix3d moveMatrix = Matrix3d.Displacement(disp);
                using Transaction tr = destDb.TransactionManager.StartTransaction();
                foreach (IdPair pair in mapping)
                {
                    if (pair.IsPrimary && pair.IsCloned && pair.Value.IsValid
                        && tr.GetObject(pair.Value, OpenMode.ForWrite, false, true) is Entity clonedEnt)
                    {
                        clonedEnt.TransformBy(moveMatrix);
                    }
                }
                tr.Commit();
            }

            destDb.SaveAs(destPath, DwgVersion.AC1032);
            return true;
        }
        catch (System.Exception ex)
        {
            errorMsg = ex.Message;
            return false;
        }
    }

    internal static bool SelectEntitiesForBatch(Document doc, out ObjectId[] selectedIds)
    {
        Editor ed = doc.Editor;
        Utils.SetFocusToDwgView();

        PromptSelectionResult psr = ed.SelectImplied();
        if (psr.Status != PromptStatus.OK || psr.Value.Count == 0)
        {
            var pso = new PromptSelectionOptions
            {
                MessageForAdding = "\n请框选要批量拆分入库的大样区域图元: "
            };
            psr = ed.GetSelection(pso);
        }

        if (psr.Status != PromptStatus.OK || psr.Value.Count == 0)
        {
            selectedIds = [];
            return false;
        }

        selectedIds = psr.Value.GetObjectIds();
        try { ed.SetImpliedSelection(Array.Empty<ObjectId>()); } catch { }
        return true;
    }

    internal static bool CaptureSingleToLibrary(
        Document doc,
        LibraryRepository repo,
        string defaultCategoryDir,
        Func<string, string, SingleCaptureConfirmResult?> confirmCallback,
        Action<ObjectId[]> switchToBatchCallback,
        out string? savedPath,
        out string message)
    {
        savedPath = null;
        Editor ed = doc.Editor;
        Database db = doc.Database;

        Utils.SetFocusToDwgView();

        PromptSelectionResult psr = ed.SelectImplied();
        if (psr.Status != PromptStatus.OK || psr.Value.Count == 0)
        {
            var pso = new PromptSelectionOptions
            {
                MessageForAdding = "\n请选择或框选要入库的大样图元: "
            };
            psr = ed.GetSelection(pso);
        }

        if (psr.Status != PromptStatus.OK || psr.Value.Count == 0)
        {
            message = "未选择任何图元，已取消入库。";
            return false;
        }

        ObjectId[] selectedIds = psr.Value.GetObjectIds();
        Extents3d overallBounds = DetailClusterEngine.GetOverallBounds(db, selectedIds);

        var transients = new List<Drawable>();
        ShowSingleRangeTransient(overallBounds, transients);
        ed.UpdateScreen();

        try
        {
            var ppo = new PromptPointOptions("\n指定基准点(单件入库) 或 [批量拆分入库(M)] <直接回车 = 左下角基准点>: ")
            {
                AllowNone = true
            };
            ppo.Keywords.Add("Multiple", "M", "批量拆分入库(M)");

            PromptPointResult ppr = ed.GetPoint(ppo);
            if (ppr.Status == PromptStatus.Cancel)
            {
                message = "已取消入库。";
                return false;
            }

            if (ppr.Status == PromptStatus.Keyword && ppr.StringResult == "Multiple")
            {
                ClearTransients(transients);
                ed.UpdateScreen();
                try { ed.SetImpliedSelection(Array.Empty<ObjectId>()); } catch { }
                switchToBatchCallback(selectedIds);
                message = "已切换到批量拆分入库窗口。";
                return false;
            }

            Point3d baseWcs = ppr.Status == PromptStatus.OK
                ? ppr.Value.TransformBy(ed.CurrentUserCoordinateSystem)
                : overallBounds.MinPoint;

            string extractedName = DetailClusterEngine.ExtractSingleTitle(db, selectedIds, out _);
            SingleCaptureConfirmResult? confirmed = confirmCallback(extractedName, defaultCategoryDir);
            if (confirmed is null || string.IsNullOrWhiteSpace(confirmed.Name))
            {
                message = "已取消入库。";
                return false;
            }

            string targetDir = repo.IsWritableTarget(confirmed.TargetCategoryDir)
                ? confirmed.TargetCategoryDir
                : repo.UserRootPath;
            Directory.CreateDirectory(targetDir);

            string cleanName = LibraryPathHelper.SanitizeName(confirmed.Name);
            if (string.IsNullOrWhiteSpace(cleanName)) cleanName = "未命名大样";

            string destPath = confirmed.OverwriteExisting
                ? Path.Combine(targetDir, $"{cleanName}.dwg")
                : LibraryPathHelper.ResolveUniqueDwgPath(targetDir, cleanName);

            using (doc.LockDocument())
            {
                if (!ExportToDwg2018(db, selectedIds, baseWcs, destPath, out string? exportErr))
                {
                    message = $"导出大样失败：{exportErr}";
                    return false;
                }
            }

            string indexRoot = repo.ResolveRootForPath(destPath);
            LibraryIndexStore.Upsert(indexRoot, destPath, new LibraryItemMetadata
            {
                SourceDrawing = Path.GetFileName(doc.Name),
                WidthMm = Math.Round(Math.Max(0, overallBounds.MaxPoint.X - overallBounds.MinPoint.X), 1),
                HeightMm = Math.Round(Math.Max(0, overallBounds.MaxPoint.Y - overallBounds.MinPoint.Y), 1),
                DetectMode = "单件入库",
                ImportedAtUtc = DateTime.UtcNow
            });

            savedPath = destPath;
            message = $"已入库（DWG 2018）：{Path.GetFileName(destPath)}";
            return true;
        }
        finally
        {
            ClearTransients(transients);
            ed.UpdateScreen();
        }
    }

    private static void ShowSingleRangeTransient(Extents3d bounds, List<Drawable> transients)
    {
        TransientManager tm = TransientManager.CurrentTransientManager;
        var viewNums = new IntegerCollection();
        double pad = DetailClusterEngine.BoxPadding;

        double minX = bounds.MinPoint.X - pad;
        double minY = bounds.MinPoint.Y - pad;
        double maxX = bounds.MaxPoint.X + pad;
        double maxY = bounds.MaxPoint.Y + pad;

        var box = new Polyline(4);
        box.AddVertexAt(0, new Point2d(minX, minY), 0, 0, 0);
        box.AddVertexAt(1, new Point2d(maxX, minY), 0, 0, 0);
        box.AddVertexAt(2, new Point2d(maxX, maxY), 0, 0, 0);
        box.AddVertexAt(3, new Point2d(minX, maxY), 0, 0, 0);
        box.Closed = true;
        box.ColorIndex = 6;

        double txtH = CalculateCenterLabelHeight(maxX - minX, maxY - minY);
        var centerPt = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0);
        var centerNum = new DBText
        {
            Height = txtH,
            TextString = "1",
            ColorIndex = 1,
            HorizontalMode = TextHorizontalMode.TextCenter,
            VerticalMode = TextVerticalMode.TextVerticalMid,
            Position = centerPt,
            AlignmentPoint = centerPt
        };

        tm.AddTransient(box, TransientDrawingMode.DirectTopmost, 128, viewNums);
        tm.AddTransient(centerNum, TransientDrawingMode.DirectTopmost, 128, viewNums);
        transients.Add(box);
        transients.Add(centerNum);
    }

    private static void ClearTransients(List<Drawable> transients)
    {
        if (transients.Count == 0) return;
        TransientManager tm = TransientManager.CurrentTransientManager;
        var viewNums = new IntegerCollection();
        foreach (Drawable d in transients)
        {
            tm.EraseTransient(d, viewNums);
            d.Dispose();
        }
        transients.Clear();
    }

    private static string ResolveBlockName(Database db, string rawName)
    {
        string clean = LibraryPathHelper.SanitizeName(rawName);
        if (string.IsNullOrWhiteSpace(clean))
        {
            clean = "CAD大样";
        }

        using Transaction tr = db.TransactionManager.StartTransaction();
        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        if (!bt.Has(clean))
        {
            tr.Commit();
            return clean;
        }

        for (int i = 2; i < 1000; i++)
        {
            string candidate = $"{clean}_{i}";
            if (!bt.Has(candidate))
            {
                tr.Commit();
                return candidate;
            }
        }

        tr.Commit();
        return $"{clean}_{Guid.NewGuid().ToString("N").Substring(0, 6)}";
    }

    private static void CleanupTemporaryBlockDefinition(Database db, string blockName, bool insertAsBlock)
    {
        if (insertAsBlock) return;
        try
        {
            using Transaction tr = db.TransactionManager.StartTransaction();
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(blockName) && tr.GetObject(bt[blockName], OpenMode.ForWrite, false) is BlockTableRecord btr && !btr.IsErased)
            {
                btr.Erase(true);
            }
            tr.Commit();
        }
        catch
        {
        }
    }

    private sealed class LibraryInsertJig : EntityJig
    {
        private Point3d _position = Point3d.Origin;
        private double _scale;
        private double _rotationRad;

        internal LibraryInsertJig(BlockReference entity, double scale, double rotationRad)
            : base(entity)
        {
            _scale = scale;
            _rotationRad = rotationRad;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var opts = new JigPromptPointOptions("\n指定插入点 [比例(S)/旋转90°(R)]: ");
            opts.Keywords.Add("S", "S", "比例(S)");
            opts.Keywords.Add("R", "R", "旋转90°(R)");
            opts.UserInputControls =
                UserInputControls.Accept3dCoordinates
                | UserInputControls.NullResponseAccepted
                | UserInputControls.NoNegativeResponseAccepted;

            PromptPointResult res = prompts.AcquirePoint(opts);
            if (res.Status == PromptStatus.Keyword)
            {
                if (res.StringResult == "R")
                {
                    _rotationRad = (_rotationRad + Math.PI / 2.0) % (Math.PI * 2.0);
                    return SamplerStatus.OK;
                }

                if (res.StringResult == "S")
                {
                    Editor ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Editor;
                    var doubleOpts = new PromptDoubleOptions($"\n输入缩放比例 <{_scale:G4}>: ")
                    {
                        AllowZero = false,
                        AllowNegative = false,
                        DefaultValue = _scale,
                        UseDefaultValue = true
                    };
                    PromptDoubleResult scaleRes = ed.GetDouble(doubleOpts);
                    if (scaleRes.Status == PromptStatus.OK && scaleRes.Value > 0)
                    {
                        _scale = scaleRes.Value;
                    }

                    return SamplerStatus.OK;
                }
            }

            if (res.Status != PromptStatus.OK)
            {
                return SamplerStatus.Cancel;
            }

            if (res.Value.DistanceTo(_position) < 1e-6)
            {
                return SamplerStatus.NoChange;
            }

            _position = res.Value;
            return SamplerStatus.OK;
        }

        protected override bool Update()
        {
            var bref = (BlockReference)Entity;
            bref.Position = _position;
            bref.ScaleFactors = new Scale3d(_scale, _scale, _scale);
            bref.Rotation = _rotationRad;
            return true;
        }
    }
}
