using CadDetailLibrary.Compat;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsSystem;
using CadDetailLibrary.Models;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using DrawingColor = System.Drawing.Color;
using DrawingFont = System.Drawing.Font;
using GsDevice = Autodesk.AutoCAD.GraphicsSystem.Device;
using GsModel = Autodesk.AutoCAD.GraphicsSystem.Model;
using GsView = Autodesk.AutoCAD.GraphicsSystem.View;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace CadDetailLibrary.Services;

internal static class LibraryThumbnailService
{
    private const int ThumbWidth = 480;
    private const int ThumbHeight = 360;
    private const int MaxRecursionDepth = 6;
    private const int MaxCollectedPrimitives = 12000;
    private static readonly DrawingColor BgColor = DrawingColor.FromArgb(24, 28, 36);

    internal static Bitmap? TryGetCachedThumbnail(string dwgPath, DateTime lastWriteUtc)
    {
        if (string.IsNullOrWhiteSpace(dwgPath) || !File.Exists(dwgPath))
        {
            return null;
        }

        string cachePath = GetCacheFilePath(dwgPath, lastWriteUtc);
        if (!File.Exists(cachePath))
        {
            return null;
        }

        try
        {
            using var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var img = System.Drawing.Image.FromStream(fs);
            return new Bitmap(img);
        }
        catch
        {
            return null;
        }
    }

    internal static Bitmap GetOrCreateThumbnailOnUiThread(string dwgPath, DateTime lastWriteUtc)
    {
        if (string.IsNullOrWhiteSpace(dwgPath) || !File.Exists(dwgPath))
        {
            return CreatePlaceholder("文件不存在");
        }

        Bitmap? cached = TryGetCachedThumbnail(dwgPath, lastWriteUtc);
        if (cached is not null)
        {
            return cached;
        }

        (Bitmap generated, bool isPlaceholder) = RenderThumbnailFromDwg(dwgPath);
        if (!isPlaceholder)
        {
            string cachePath = GetCacheFilePath(dwgPath, lastWriteUtc);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                generated.Save(cachePath, ImageFormat.Png);
            }
            catch
            {
            }
        }

        return generated;
    }

    internal static void InvalidateCache(string dwgPath)
    {
        try
        {
            string cacheDir = LibraryPathHelper.GetThumbnailCacheDirectory();
            if (!Directory.Exists(cacheDir) || !File.Exists(dwgPath))
            {
                return;
            }

            string exact = GetCacheFilePath(dwgPath, File.GetLastWriteTimeUtc(dwgPath));
            if (File.Exists(exact))
            {
                File.Delete(exact);
            }
        }
        catch
        {
        }
    }

    private static (Bitmap Bitmap, bool IsPlaceholder) RenderThumbnailFromDwg(string dwgPath)
    {
        try
        {
            using var db = new Database(false, true);
            db.ReadDwgFile(dwgPath, FileOpenMode.OpenForReadAndAllShare, true, null);
            db.CloseInput(true);

            // Tier 1：AutoCAD 原生离屏图形系统（真彩色、真实线宽、标注、填充、字体完全还原）
            Bitmap? gsBmp = TryRenderWithAutoCadGs(db);
            if (gsBmp is not null)
            {
                return (gsBmp, false);
            }

            // Tier 2：全彩 GDI+ 矢量回退渲染（完整解析 ByLayer / ByBlock / TrueColor / ACI 255 色）
            Bitmap? vectorBmp = TryRenderModelSpaceVector(db);
            if (vectorBmp is not null)
            {
                return (vectorBmp, false);
            }

            // Tier 3：DWG 内嵌缩略图兜底
            using Bitmap? embedded = db.ThumbnailBitmap;
            if (embedded is not null && embedded.Width >= 32 && embedded.Height >= 32)
            {
                var canvas = new Bitmap(ThumbWidth, ThumbHeight);
                using Graphics g = Graphics.FromImage(canvas);
                g.Clear(BgColor);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                float scale = Math.Min((ThumbWidth - 16f) / embedded.Width, (ThumbHeight - 16f) / embedded.Height);
                float w = embedded.Width * scale;
                float h = embedded.Height * scale;
                g.DrawImage(embedded, (ThumbWidth - w) / 2f, (ThumbHeight - h) / 2f, w, h);
                return (canvas, false);
            }
        }
        catch
        {
        }

        return (CreatePlaceholder("暂无预览"), true);
    }

    private static Bitmap? TryRenderWithAutoCadGs(Database db)
    {
        Document? activeDoc = AcadApplication.DocumentManager?.MdiActiveDocument;
        Manager? gsMgr = activeDoc?.GraphicsManager;
        if (gsMgr is null)
        {
            return null;
        }

        if (!TryComputeModelSpaceExtents(db, out Extents3d ext))
        {
            return null;
        }

        double spanX = Math.Max(ext.MaxPoint.X - ext.MinPoint.X, 1e-3);
        double spanY = Math.Max(ext.MaxPoint.Y - ext.MinPoint.Y, 1e-3);
        double aspect = (double)ThumbWidth / ThumbHeight;
        double fieldW;
        double fieldH;
        if (spanX / spanY >= aspect)
        {
            fieldW = spanX * 1.08;
            fieldH = fieldW / aspect;
        }
        else
        {
            fieldH = spanY * 1.08;
            fieldW = fieldH * aspect;
        }

        var center = new Point3d(
            (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
            (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
            0);
        var eye = new Point3d(center.X, center.Y, 100.0);

        GraphicsKernel? kernel = null;
        GsDevice? device = null;
        GsModel? model = null;
        GsView? view = null;

        try
        {
            var descriptor = new KernelDescriptor();
            descriptor.addRequirement(KernelDescriptor.Drawing3D);
            kernel = Manager.AcquireGraphicsKernel(descriptor);

            device = gsMgr.CreateAutoCADOffScreenDevice(kernel);
            device.OnSize(new Size(ThumbWidth, ThumbHeight));
            device.BackgroundColor = BgColor;

            model = gsMgr.CreateAutoCADModel(kernel);
            view = new GsView();
            view.SetView(eye, center, Vector3d.YAxis, fieldW, fieldH, Projection.Parallel);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                view.Add(ms, model);
                device.Add(view);
                device.Update();
                tr.Commit();
            }

            Bitmap snap = view.GetSnapshot(new Rectangle(0, 0, ThumbWidth, ThumbHeight));
            if (snap is null || !HasNonBackgroundPixels(snap))
            {
                snap?.Dispose();
                return null;
            }

            return snap;
        }
        catch
        {
            return null;
        }
        finally
        {
            try
            {
                if (view is not null)
                {
                    view.EraseAll();
                    device?.Erase(view);
                    view.Dispose();
                }
            }
            catch { }

            try { model?.Dispose(); } catch { }
            try { device?.Dispose(); } catch { }
            try
            {
                if (kernel is not null)
                {
                    Manager.ReleaseGraphicsKernel(kernel);
                }
            }
            catch { }
        }
    }

    private static bool HasNonBackgroundPixels(Bitmap bmp)
    {
        int stepX = Math.Max(1, bmp.Width / 24);
        int stepY = Math.Max(1, bmp.Height / 18);
        for (int x = 0; x < bmp.Width; x += stepX)
        {
            for (int y = 0; y < bmp.Height; y += stepY)
            {
                DrawingColor c = bmp.GetPixel(x, y);
                if (Math.Abs(c.R - BgColor.R) > 10
                    || Math.Abs(c.G - BgColor.G) > 10
                    || Math.Abs(c.B - BgColor.B) > 10)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool TryComputeModelSpaceExtents(Database db, out Extents3d result)
    {
        result = default;
        bool hasAny = false;

        using Transaction tr = db.TransactionManager.StartTransaction();
        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

        foreach (ObjectId id in ms)
        {
            if (id.IsErased) continue;
            if (tr.GetObject(id, OpenMode.ForRead) is not Entity ent) continue;
            if (ent is Xline || ent is Ray) continue;

            try
            {
                Extents3d ext = ent.GeometricExtents;
                if (double.IsNaN(ext.MinPoint.X) || double.IsNaN(ext.MinPoint.Y)
                    || Math.Abs(ext.MinPoint.X) > 1e8 || Math.Abs(ext.MaxPoint.X) > 1e8
                    || Math.Abs(ext.MinPoint.Y) > 1e8 || Math.Abs(ext.MaxPoint.Y) > 1e8)
                {
                    continue;
                }

                if (!hasAny)
                {
                    result = ext;
                    hasAny = true;
                }
                else
                {
                    result.AddExtents(ext);
                }
            }
            catch { }
        }

        tr.Commit();
        return hasAny;
    }

    private static Bitmap? TryRenderModelSpaceVector(Database db)
    {
        var segments = new List<(Point2d A, Point2d B, DrawingColor Color)>();
        var circles = new List<(Point2d Center, double Radius, DrawingColor Color)>();
        var texts = new List<(Point2d Pos, double Height, string Text, DrawingColor Color)>();

        double minX = double.MaxValue;
        double minY = double.MaxValue;
        double maxX = double.MinValue;
        double maxY = double.MinValue;

        void Expand(double x, double y)
        {
            if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y)) return;
            if (Math.Abs(x) > 1e8 || Math.Abs(y) > 1e8) return;
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }

        using Transaction tr = db.TransactionManager.StartTransaction();
        Dictionary<ObjectId, DrawingColor> layerColors = LoadLayerColors(tr, db);
        DrawingColor defaultColor = DrawingColor.FromArgb(229, 231, 235);

        void CollectEntity(Entity ent, Matrix3d xform, DrawingColor parentBlockColor, int depth)
        {
            if (depth > MaxRecursionDepth || (segments.Count + circles.Count) > MaxCollectedPrimitives)
            {
                return;
            }

            if (ent is Xline || ent is Ray)
            {
                return;
            }

            DrawingColor color = ResolveEntityColor(ent, layerColors, parentBlockColor);
            double xformScale = Math.Max(1e-3, xform.GetScale());

            switch (ent)
            {
                case Line line:
                    Point3d pA = line.StartPoint.TransformBy(xform);
                    Point3d pB = line.EndPoint.TransformBy(xform);
                    segments.Add((new Point2d(pA.X, pA.Y), new Point2d(pB.X, pB.Y), color));
                    Expand(pA.X, pA.Y);
                    Expand(pB.X, pB.Y);
                    break;

                case Polyline pl when pl.NumberOfVertices >= 2:
                    int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                    for (int i = 0; i < segCount; i++)
                    {
                        int next = (i + 1) % pl.NumberOfVertices;
                        double bulge = pl.GetBulgeAt(i);
                        if (Math.Abs(bulge) > 1e-4)
                        {
                            try
                            {
                                CircularArc2d arc2d = pl.GetArcSegment2dAt(i);
                                Point2d[] pts = arc2d.GetSamplePoints(10);
                                for (int k = 0; k < pts.Length - 1; k++)
                                {
                                    Point3d sp1 = new Point3d(pts[k].X, pts[k].Y, 0).TransformBy(xform);
                                    Point3d sp2 = new Point3d(pts[k + 1].X, pts[k + 1].Y, 0).TransformBy(xform);
                                    segments.Add((new Point2d(sp1.X, sp1.Y), new Point2d(sp2.X, sp2.Y), color));
                                    Expand(sp1.X, sp1.Y);
                                    Expand(sp2.X, sp2.Y);
                                }
                                continue;
                            }
                            catch { }
                        }

                        Point3d v1 = pl.GetPoint3dAt(i).TransformBy(xform);
                        Point3d v2 = pl.GetPoint3dAt(next).TransformBy(xform);
                        segments.Add((new Point2d(v1.X, v1.Y), new Point2d(v2.X, v2.Y), color));
                        Expand(v1.X, v1.Y);
                        Expand(v2.X, v2.Y);
                    }
                    break;

                case Polyline2d pl2d:
                    SampleVertexCurve(tr, pl2d, xform, color, segments, Expand);
                    break;

                case Polyline3d pl3d:
                    SampleVertexCurve(tr, pl3d, xform, color, segments, Expand);
                    break;

                case Circle circle:
                    Point3d center = circle.Center.TransformBy(xform);
                    double r = circle.Radius * xformScale;
                    circles.Add((new Point2d(center.X, center.Y), r, color));
                    Expand(center.X - r, center.Y - r);
                    Expand(center.X + r, center.Y + r);
                    break;

                case Curve curve when ent is Arc or Ellipse or Spline:
                    try
                    {
                        double startParam = curve.StartParam;
                        double endParam = curve.EndParam;
                        const int steps = 16;
                        Point3d prev = curve.GetPointAtParameter(startParam).TransformBy(xform);
                        Expand(prev.X, prev.Y);
                        for (int i = 1; i <= steps; i++)
                        {
                            double param = startParam + (endParam - startParam) * i / steps;
                            Point3d cur = curve.GetPointAtParameter(param).TransformBy(xform);
                            segments.Add((new Point2d(prev.X, prev.Y), new Point2d(cur.X, cur.Y), color));
                            Expand(cur.X, cur.Y);
                            prev = cur;
                        }
                    }
                    catch { }
                    break;

                case Leader leader when leader.NumVertices >= 2:
                    for (int i = 0; i < leader.NumVertices - 1; i++)
                    {
                        Point3d lp1 = leader.VertexAt(i).TransformBy(xform);
                        Point3d lp2 = leader.VertexAt(i + 1).TransformBy(xform);
                        segments.Add((new Point2d(lp1.X, lp1.Y), new Point2d(lp2.X, lp2.Y), color));
                        Expand(lp1.X, lp1.Y);
                        Expand(lp2.X, lp2.Y);
                    }
                    break;

                case Solid solid:
                    try
                    {
                        var pts = new Point3d[4];
                        for (short i = 0; i < 4; i++)
                        {
                            pts[i] = solid.GetPointAt(i).TransformBy(xform);
                            Expand(pts[i].X, pts[i].Y);
                        }
                        segments.Add((new Point2d(pts[0].X, pts[0].Y), new Point2d(pts[1].X, pts[1].Y), color));
                        segments.Add((new Point2d(pts[1].X, pts[1].Y), new Point2d(pts[3].X, pts[3].Y), color));
                        segments.Add((new Point2d(pts[3].X, pts[3].Y), new Point2d(pts[2].X, pts[2].Y), color));
                        segments.Add((new Point2d(pts[2].X, pts[2].Y), new Point2d(pts[0].X, pts[0].Y), color));
                    }
                    catch { }
                    break;

                case DBText dbText:
                    try
                    {
                        Point3d pos = dbText.Position.TransformBy(xform);
                        string txt = LibraryNameCleaner.CleanExtractedTitle(dbText.TextString);
                        if (!string.IsNullOrWhiteSpace(txt))
                        {
                            texts.Add((new Point2d(pos.X, pos.Y), dbText.Height * xformScale, txt, color));
                        }
                        Extents3d ext = dbText.GeometricExtents;
                        Point3d eMin = ext.MinPoint.TransformBy(xform);
                        Point3d eMax = ext.MaxPoint.TransformBy(xform);
                        Expand(eMin.X, eMin.Y);
                        Expand(eMax.X, eMax.Y);
                    }
                    catch { }
                    break;

                case MText mText:
                    try
                    {
                        Point3d pos = mText.Location.TransformBy(xform);
                        string txt = LibraryNameCleaner.CleanExtractedTitle(mText.Text);
                        if (!string.IsNullOrWhiteSpace(txt))
                        {
                            texts.Add((new Point2d(pos.X, pos.Y), mText.TextHeight * xformScale, txt, color));
                        }
                        Extents3d ext = mText.GeometricExtents;
                        Point3d eMin = ext.MinPoint.TransformBy(xform);
                        Point3d eMax = ext.MaxPoint.TransformBy(xform);
                        Expand(eMin.X, eMin.Y);
                        Expand(eMax.X, eMax.Y);
                    }
                    catch { }
                    break;

                case Dimension dim:
                    if (dim.DimBlockId.IsValid && !dim.DimBlockId.IsErased
                        && tr.GetObject(dim.DimBlockId, OpenMode.ForRead) is BlockTableRecord dimBtr)
                    {
                        foreach (ObjectId subId in dimBtr)
                        {
                            if (subId.IsErased) continue;
                            if (tr.GetObject(subId, OpenMode.ForRead) is Entity subEnt)
                            {
                                CollectEntity(subEnt, xform, color, depth + 1);
                            }
                        }
                    }
                    break;

                case BlockReference br:
                    Matrix3d nextXform = xform * br.BlockTransform;
                    ObjectId btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                    if (btrId.IsValid && !btrId.IsErased
                        && tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr)
                    {
                        foreach (ObjectId subId in btr)
                        {
                            if (subId.IsErased) continue;
                            if (tr.GetObject(subId, OpenMode.ForRead) is Entity subEnt && subEnt is not AttributeDefinition)
                            {
                                CollectEntity(subEnt, nextXform, color, depth + 1);
                            }
                        }
                    }
                    break;

                default:
                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        Point3d eMin = ext.MinPoint.TransformBy(xform);
                        Point3d eMax = ext.MaxPoint.TransformBy(xform);
                        Expand(eMin.X, eMin.Y);
                        Expand(eMax.X, eMax.Y);
                        segments.Add((new Point2d(eMin.X, eMin.Y), new Point2d(eMax.X, eMin.Y), color));
                        segments.Add((new Point2d(eMax.X, eMin.Y), new Point2d(eMax.X, eMax.Y), color));
                        segments.Add((new Point2d(eMax.X, eMax.Y), new Point2d(eMin.X, eMax.Y), color));
                        segments.Add((new Point2d(eMin.X, eMax.Y), new Point2d(eMin.X, eMin.Y), color));
                    }
                    catch { }
                    break;
            }
        }

        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

        foreach (ObjectId id in ms)
        {
            if (id.IsErased) continue;
            if (tr.GetObject(id, OpenMode.ForRead) is Entity ent)
            {
                CollectEntity(ent, Matrix3d.Identity, defaultColor, 0);
            }
        }
        tr.Commit();

        if (minX >= maxX || minY >= maxY || (segments.Count == 0 && circles.Count == 0 && texts.Count == 0))
        {
            return null;
        }

        double spanX = Math.Max(maxX - minX, 1e-3);
        double spanY = Math.Max(maxY - minY, 1e-3);
        const float pad = 20f;
        float drawW = ThumbWidth - pad * 2;
        float drawH = ThumbHeight - pad * 2;
        double scale = Math.Min(drawW / spanX, drawH / spanY);
        float offsetX = (float)((ThumbWidth - spanX * scale) / 2.0);
        float offsetY = (float)((ThumbHeight - spanY * scale) / 2.0);

        PointF ToScreen(Point2d pt) => new(
            (float)((pt.X - minX) * scale) + offsetX,
            ThumbHeight - ((float)((pt.Y - minY) * scale) + offsetY));

        var bmp = new Bitmap(ThumbWidth, ThumbHeight);
        using Graphics g = Graphics.FromImage(bmp);
        g.Clear(BgColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        foreach (var seg in segments)
        {
            using var pen = new Pen(seg.Color, 1.3f);
            g.DrawLine(pen, ToScreen(seg.A), ToScreen(seg.B));
        }

        foreach (var c in circles)
        {
            PointF center = ToScreen(c.Center);
            float r = Math.Max(1.5f, (float)(c.Radius * scale));
            using var pen = new Pen(c.Color, 1.3f);
            g.DrawEllipse(pen, center.X - r, center.Y - r, r * 2, r * 2);
        }

        foreach (var t in texts.Take(60))
        {
            float pxSize = (float)NetCompat.Clamp(t.Height * scale, 6.0, 14.0);
            PointF pos = ToScreen(t.Pos);
            using var font = new DrawingFont("Microsoft YaHei UI", pxSize);
            using var brush = new SolidBrush(DrawingColor.FromArgb(220, t.Color));
            g.DrawString(t.Text, font, brush, pos.X, pos.Y - pxSize);
        }

        return bmp;
    }

    private static void SampleVertexCurve(
        Transaction tr,
        System.Collections.IEnumerable vertices,
        Matrix3d xform,
        DrawingColor color,
        List<(Point2d A, Point2d B, DrawingColor Color)> segments,
        Action<double, double> expand)
    {
        Point3d? prev = null;
        foreach (ObjectId vId in vertices)
        {
            if (tr.GetObject(vId, OpenMode.ForRead) is not DBObject obj) continue;
            Point3d pt;
            if (obj is Vertex2d v2) pt = v2.Position;
            else if (obj is PolylineVertex3d v3) pt = v3.Position;
            else continue;

            Point3d world = pt.TransformBy(xform);
            expand(world.X, world.Y);
            if (prev.HasValue)
            {
                segments.Add((new Point2d(prev.Value.X, prev.Value.Y), new Point2d(world.X, world.Y), color));
            }
            prev = world;
        }
    }

    private static Dictionary<ObjectId, DrawingColor> LoadLayerColors(Transaction tr, Database db)
    {
        var map = new Dictionary<ObjectId, DrawingColor>();
        var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        foreach (ObjectId id in lt)
        {
            if (id.IsErased) continue;
            if (tr.GetObject(id, OpenMode.ForRead) is LayerTableRecord ltr)
            {
                map[id] = ConvertAcadColorForDarkBg(ltr.Color);
            }
        }
        return map;
    }

    private static DrawingColor ResolveEntityColor(
        Entity ent,
        Dictionary<ObjectId, DrawingColor> layerColors,
        DrawingColor parentBlockColor)
    {
        AcadColor c = ent.Color;
        if (c.IsByLayer)
        {
            return layerColors.TryGetValue(ent.LayerId, out DrawingColor layerColor)
                ? layerColor
                : DrawingColor.FromArgb(229, 231, 235);
        }

        if (c.IsByBlock)
        {
            return parentBlockColor;
        }

        return ConvertAcadColorForDarkBg(c);
    }

    private static DrawingColor ConvertAcadColorForDarkBg(AcadColor acadColor)
    {
        DrawingColor raw = acadColor.ColorValue;
        // CAD 默认白/黑（ACI 7）或极暗色在深色背景下自动提亮，其余彩色保留原色
        if ((raw.R < 35 && raw.G < 35 && raw.B < 35) || acadColor.ColorIndex == 7)
        {
            return DrawingColor.FromArgb(229, 231, 235);
        }

        return DrawingColor.FromArgb(raw.R, raw.G, raw.B);
    }

    private static Bitmap CreatePlaceholder(string text)
    {
        var bmp = new Bitmap(ThumbWidth, ThumbHeight);
        using Graphics g = Graphics.FromImage(bmp);
        g.Clear(DrawingColor.FromArgb(30, 35, 44));
        using var borderPen = new Pen(DrawingColor.FromArgb(55, 65, 81));
        g.DrawRectangle(borderPen, 0, 0, ThumbWidth - 1, ThumbHeight - 1);
        using var font = new DrawingFont("Microsoft YaHei UI", 10f);
        using var brush = new SolidBrush(DrawingColor.FromArgb(148, 163, 184));
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, new RectangleF(0, 0, ThumbWidth, ThumbHeight), sf);
        return bmp;
    }

    private static string GetCacheFilePath(string dwgPath, DateTime lastWriteUtc)
    {
        string key = $"v3|{Path.GetFullPath(dwgPath).ToLowerInvariant()}|{lastWriteUtc.Ticks}";
        string hex = NetCompat.ComputeShortSha256Hex(key);
        return Path.Combine(LibraryPathHelper.GetThumbnailCacheDirectory(), $"{hex}.png");
    }
}
