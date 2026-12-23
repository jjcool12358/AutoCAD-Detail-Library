using CadDetailLibrary.Compat;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadDetailLibrary.Models;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace CadDetailLibrary.Services;

internal sealed class DetailClusterItem
{
    internal int Index { get; set; }
    internal bool IsChecked { get; set; } = true;
    internal string Name { get; set; } = string.Empty;
    internal bool HasExtractedTitle { get; set; }
    internal bool HasGeometry { get; set; } = true;
    internal string DetectMode { get; set; } = string.Empty;
    internal string TargetCategoryDir { get; set; } = string.Empty;
    internal bool CategoryOverriddenByUser { get; set; }
    internal Extents3d Bounds { get; set; }
    internal List<ObjectId> EntityIds { get; set; } = [];
    internal Point3d BasePointWcs { get; set; }
    internal bool IsManualBox { get; set; }

    internal ObjectId BoxEntityId { get; set; } = ObjectId.Null;
    internal ObjectId LabelEntityId { get; set; } = ObjectId.Null;

    internal double WidthMm => Math.Round(Math.Max(0, Bounds.MaxPoint.X - Bounds.MinPoint.X), 1);
    internal double HeightMm => Math.Round(Math.Max(0, Bounds.MaxPoint.Y - Bounds.MinPoint.Y), 1);
}

internal static class DetailClusterEngine
{
    internal const double DefaultTolerance = 800.0;
    internal const double BoxPadding = 50.0;
    internal const string PreviewLayerName = "_CTLIB_PREVIEW";

    private sealed class RawNode
    {
        internal ObjectId Id { get; init; }
        internal Extents3d Bounds { get; init; }
        internal bool IsBlock { get; init; }
        internal bool IsClosedFrame { get; init; }
        internal Point3d BlockPos { get; init; }
        internal double Width => Math.Max(0, Bounds.MaxPoint.X - Bounds.MinPoint.X);
        internal double Height => Math.Max(0, Bounds.MaxPoint.Y - Bounds.MinPoint.Y);
        internal double Area => Width * Height;
    }

    internal static string ExtractSingleTitle(Database db, ObjectId[] ids, out bool hasTitle)
    {
        using Transaction tr = db.TransactionManager.StartTransaction();
        string? title = ExtractDetailTitle(tr, ids);
        tr.Commit();
        if (!string.IsNullOrEmpty(title))
        {
            hasTitle = true;
            return title;
        }

        hasTitle = false;
        return "XZRK" + DateTime.Now.ToString("yyyyMMddHHmmss");
    }

    internal static void RecalculateItemByCustomBox(
        Database db,
        ObjectId[] candidateIds,
        HashSet<ObjectId>? excludedPreviewIds,
        DetailClusterItem item,
        Extents3d customBox,
        bool snapBoundsToEntities)
    {
        var matchedIds = new List<ObjectId>();
        Extents3d? exactBounds = null;
        Point3d? blockBase = null;
        int blockCount = 0;

        using Transaction tr = db.TransactionManager.StartTransaction();
        foreach (ObjectId id in candidateIds)
        {
            if (!id.IsValid || id.IsErased) continue;
            if (excludedPreviewIds is not null && excludedPreviewIds.Contains(id)) continue;
            if (tr.GetObject(id, OpenMode.ForRead) is not Entity ent) continue;
            if (!TryGetValidExtents(ent, out Extents3d ext)) continue;

            var center = new Point3d(
                (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                0.0);

            bool centerInBox = center.X >= customBox.MinPoint.X && center.X <= customBox.MaxPoint.X
                && center.Y >= customBox.MinPoint.Y && center.Y <= customBox.MaxPoint.Y;

            if (centerInBox || IsStrictlyInside2D(customBox, ext, 25.0))
            {
                matchedIds.Add(id);
                if (!exactBounds.HasValue)
                {
                    exactBounds = ext;
                }
                else
                {
                    Extents3d cur = exactBounds.Value;
                    cur.AddExtents(ext);
                    exactBounds = cur;
                }

                if (ent is BlockReference br)
                {
                    blockCount++;
                    blockBase = br.Position;
                }
            }
        }

        item.EntityIds = matchedIds;
        item.IsManualBox = true;

        if (exactBounds.HasValue && matchedIds.Count > 0)
        {
            item.HasGeometry = true;
            item.DetectMode = "边界微调";
            item.Bounds = snapBoundsToEntities ? exactBounds.Value : customBox;
            item.BasePointWcs = (blockCount == 1 && blockBase.HasValue) ? blockBase.Value : exactBounds.Value.MinPoint;
            string? extracted = ExtractDetailTitle(tr, matchedIds);
            if (!string.IsNullOrEmpty(extracted))
            {
                item.Name = extracted;
                item.HasExtractedTitle = true;
            }
        }
        else
        {
            item.HasGeometry = false;
            item.IsChecked = false;
            item.DetectMode = "空范围";
            item.Bounds = customBox;
            item.BasePointWcs = customBox.MinPoint;
        }

        tr.Commit();
    }

    internal static List<DetailClusterItem> AnalyzeAndCluster(
        Database db,
        ObjectId[] ids,
        double tol,
        string defaultCategoryDir)
    {
        var nodes = new List<RawNode>();

        using Transaction tr = db.TransactionManager.StartTransaction();
        foreach (ObjectId id in ids)
        {
            if (!id.IsValid || id.IsErased) continue;
            if (tr.GetObject(id, OpenMode.ForRead) is not Entity ent) continue;
            if (!TryGetValidExtents(ent, out Extents3d ext)) continue;

            bool isBlk = ent is BlockReference;
            bool isFrame = ent is Polyline pl && pl.Closed && pl.NumberOfVertices is >= 4 and <= 8;

            nodes.Add(new RawNode
            {
                Id = id,
                Bounds = ext,
                IsBlock = isBlk,
                IsClosedFrame = isFrame,
                BlockPos = isBlk ? ((BlockReference)ent).Position : ext.MinPoint
            });
        }

        if (nodes.Count == 0)
        {
            tr.Commit();
            return [];
        }

        double maxArea = nodes.Max(n => n.Area);
        List<RawNode> containers = nodes
            .Where(n => (n.IsBlock || n.IsClosedFrame) && n.Area > Math.Max(40000.0, maxArea * 0.05))
            .OrderBy(n => n.Area)
            .ToList();

        var validContainers = new List<RawNode>();
        foreach (RawNode c in containers)
        {
            int enclosedChildren = validContainers.Count(vc => IsStrictlyInside2D(c.Bounds, vc.Bounds, 50.0));
            if (enclosedChildren >= 2)
            {
                continue;
            }

            if (enclosedChildren == 1)
            {
                RawNode child = validContainers.First(vc => IsStrictlyInside2D(c.Bounds, vc.Bounds, 50.0));
                if (child.Area < c.Area * 0.18)
                {
                    validContainers.Remove(child);
                    validContainers.Add(c);
                }
                continue;
            }

            validContainers.Add(c);
        }

        var groups = new List<DetailClusterItem>();
        var assigned = new HashSet<ObjectId>();

        foreach (RawNode vc in validContainers)
        {
            assigned.Add(vc.Id);
            var item = new DetailClusterItem
            {
                Bounds = vc.Bounds,
                BasePointWcs = vc.IsBlock ? vc.BlockPos : vc.Bounds.MinPoint,
                DetectMode = vc.IsBlock ? "大样图块" : "图框边界",
                TargetCategoryDir = defaultCategoryDir
            };
            item.EntityIds.Add(vc.Id);
            groups.Add(item);
        }

        foreach (RawNode node in nodes)
        {
            if (assigned.Contains(node.Id)) continue;

            int ownerIdx = -1;
            double minContainerArea = double.MaxValue;
            for (int i = 0; i < validContainers.Count; i++)
            {
                RawNode vc = validContainers[i];
                if (IsStrictlyInside2D(vc.Bounds, node.Bounds, 30.0) && vc.Area < minContainerArea)
                {
                    minContainerArea = vc.Area;
                    ownerIdx = i;
                }
            }

            if (ownerIdx < 0 && node.Height < 1200.0)
            {
                double bestGap = double.MaxValue;
                double maxTitleReach = Math.Min(tol, 600.0);
                for (int i = 0; i < validContainers.Count; i++)
                {
                    RawNode vc = validContainers[i];
                    if (!IsTitleBelowAttached(vc.Bounds, node.Bounds, maxTitleReach, out double gap))
                    {
                        continue;
                    }

                    bool blockedByOther = false;
                    for (int j = 0; j < validContainers.Count; j++)
                    {
                        if (i == j) continue;
                        if (IsStrictlyInside2D(validContainers[j].Bounds, node.Bounds, 50.0)
                            || BoxesIntersect2D(validContainers[j].Bounds, node.Bounds, 20.0))
                        {
                            blockedByOther = true;
                            break;
                        }
                    }

                    if (!blockedByOther && gap < bestGap)
                    {
                        bestGap = gap;
                        ownerIdx = i;
                    }
                }
            }

            if (ownerIdx >= 0)
            {
                DetailClusterItem targetGroup = groups[ownerIdx];
                targetGroup.EntityIds.Add(node.Id);
                assigned.Add(node.Id);
                Extents3d combined = targetGroup.Bounds;
                combined.AddExtents(node.Bounds);
                targetGroup.Bounds = combined;
                if (!validContainers[ownerIdx].IsBlock)
                {
                    targetGroup.BasePointWcs = combined.MinPoint;
                }
            }
        }

        List<DetailClusterItem> looseGroups = nodes
            .Where(n => !assigned.Contains(n.Id))
            .Select(n => new DetailClusterItem
            {
                Bounds = n.Bounds,
                EntityIds = [n.Id],
                BasePointWcs = n.IsBlock ? n.BlockPos : n.Bounds.MinPoint,
                DetectMode = n.IsBlock ? "独立图块" : "散线聚类",
                TargetCategoryDir = defaultCategoryDir
            })
            .ToList();

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < looseGroups.Count; i++)
            {
                for (int j = i + 1; j < looseGroups.Count; j++)
                {
                    if (!IsOverlappingOrTitleBelow(looseGroups[i].Bounds, looseGroups[j].Bounds, tol))
                    {
                        continue;
                    }

                    Extents3d testUnion = looseGroups[i].Bounds;
                    testUnion.AddExtents(looseGroups[j].Bounds);
                    if (validContainers.Any(vc => IsStrictlyInside2D(testUnion, vc.Bounds, -50.0)))
                    {
                        continue;
                    }

                    looseGroups[i].EntityIds.AddRange(looseGroups[j].EntityIds);
                    looseGroups[i].Bounds = testUnion;
                    looseGroups[i].BasePointWcs = testUnion.MinPoint;
                    looseGroups[i].DetectMode = "散线聚类";
                    looseGroups.RemoveAt(j);
                    changed = true;
                    break;
                }

                if (changed) break;
            }
        }

        groups.AddRange(looseGroups);
        ResolveMutualEnclosure(groups);

        groups = groups
            .OrderByDescending(g => Math.Round(g.Bounds.MaxPoint.Y / 1500.0))
            .ThenBy(g => g.Bounds.MinPoint.X)
            .ToList();

        string tsPrefix = "XZRK" + DateTime.Now.ToString("yyyyMMddHHmmss");
        for (int i = 0; i < groups.Count; i++)
        {
            groups[i].Index = i + 1;
            groups[i].IsChecked = true;
            groups[i].HasGeometry = groups[i].EntityIds.Count > 0;
            string? extracted = ExtractDetailTitle(tr, groups[i].EntityIds);
            if (!string.IsNullOrEmpty(extracted))
            {
                groups[i].Name = extracted;
                groups[i].HasExtractedTitle = true;
            }
            else
            {
                groups[i].Name = $"{tsPrefix}_{i + 1}";
                groups[i].HasExtractedTitle = false;
            }
        }

        tr.Commit();
        return groups;
    }

    internal static bool TryGetValidExtents(Entity ent, out Extents3d bounds)
    {
        bounds = default;
        if (ent is Xline || ent is Ray)
        {
            return false;
        }

        try
        {
            bounds = ent.GeometricExtents;
            if (double.IsNaN(bounds.MinPoint.X)
                || double.IsNaN(bounds.MinPoint.Y)
                || Math.Abs(bounds.MinPoint.X) > 1e8
                || Math.Abs(bounds.MaxPoint.X) > 1e8
                || Math.Abs(bounds.MinPoint.Y) > 1e8
                || Math.Abs(bounds.MaxPoint.Y) > 1e8)
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static Extents3d GetOverallBounds(Database db, ObjectId[] ids)
    {
        Extents3d? overall = null;
        using Transaction tr = db.TransactionManager.StartTransaction();
        foreach (ObjectId id in ids)
        {
            if (!id.IsValid || id.IsErased) continue;
            if (tr.GetObject(id, OpenMode.ForRead) is not Entity ent) continue;
            if (!TryGetValidExtents(ent, out Extents3d ext)) continue;

            if (!overall.HasValue)
            {
                overall = ext;
            }
            else
            {
                Extents3d cur = overall.Value;
                cur.AddExtents(ext);
                overall = cur;
            }
        }

        tr.Commit();
        return overall ?? new Extents3d(Point3d.Origin, Point3d.Origin);
    }

    private static void ResolveMutualEnclosure(List<DetailClusterItem> groups)
    {
        for (int i = 0; i < groups.Count; i++)
        {
            for (int j = 0; j < groups.Count; j++)
            {
                if (i == j) continue;
                if (IsStrictlyInside2D(groups[i].Bounds, groups[j].Bounds, 80.0)
                    && groups[i].EntityIds.Count == 1)
                {
                    groups.RemoveAt(i);
                    i--;
                    break;
                }
            }
        }
    }

    private static bool IsStrictlyInside2D(Extents3d outer, Extents3d inner, double margin) =>
        inner.MinPoint.X >= outer.MinPoint.X - margin
        && inner.MaxPoint.X <= outer.MaxPoint.X + margin
        && inner.MinPoint.Y >= outer.MinPoint.Y - margin
        && inner.MaxPoint.Y <= outer.MaxPoint.Y + margin;

    private static bool BoxesIntersect2D(Extents3d b1, Extents3d b2, double tol) =>
        !(b1.MinPoint.X - tol > b2.MaxPoint.X
          || b1.MaxPoint.X + tol < b2.MinPoint.X
          || b1.MinPoint.Y - tol > b2.MaxPoint.Y
          || b1.MaxPoint.Y + tol < b2.MinPoint.Y);

    private static bool IsTitleBelowAttached(Extents3d mainBox, Extents3d subBox, double verticalReach, out double gap)
    {
        gap = mainBox.MinPoint.Y - subBox.MaxPoint.Y;
        bool xOverlap = !(subBox.MaxPoint.X < mainBox.MinPoint.X - 50.0
                          || subBox.MinPoint.X > mainBox.MaxPoint.X + 50.0);
        return xOverlap && gap >= -30.0 && gap <= verticalReach;
    }

    private static bool IsOverlappingOrTitleBelow(Extents3d b1, Extents3d b2, double tol)
    {
        if (BoxesIntersect2D(b1, b2, tol)) return true;
        double titleReach = Math.Min(tol, 600.0);
        return IsTitleBelowAttached(b1, b2, titleReach, out _) || IsTitleBelowAttached(b2, b1, titleReach, out _);
    }

    private static string? ExtractDetailTitle(Transaction tr, IEnumerable<ObjectId> ids)
    {
        var candidates = new List<(string Text, double Height, double Y, int Priority)>();
        foreach (ObjectId id in ids)
        {
            if (!id.IsValid || id.IsErased) continue;
            if (tr.GetObject(id, OpenMode.ForRead) is Entity ent)
            {
                CollectTextsRecursive(tr, ent, Matrix3d.Identity, 0, candidates);
            }
        }

        string? bestName = null;
        double bestScore = double.MinValue;

        foreach (var c in candidates)
        {
            string cleaned = LibraryNameCleaner.CleanExtractedTitle(c.Text);
            if (cleaned.Length >= 2
                && !double.TryParse(cleaned, out _)
                && !Regex.IsMatch(cleaned, @"^[±\+\-]?\d+(\.\d+)?$")
                && !Regex.IsMatch(cleaned, @"^[A-Za-z]?\d+[@/]\d+"))
            {
                double score = c.Priority * 1000.0 + (c.Height > 0 ? c.Height : 3.5) * 100.0 - c.Y * 0.01;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestName = cleaned;
                }
            }
        }

        return bestName;
    }

    private static void CollectTextsRecursive(
        Transaction tr,
        Entity ent,
        Matrix3d parentTransform,
        int depth,
        List<(string Text, double Height, double Y, int Priority)> results)
    {
        if (depth > 5) return;
        double scale = parentTransform.GetScale();
        if (scale <= 1e-6) scale = 1.0;

        if (ent is DBText dbText)
        {
            Point3d wcsPos = dbText.Position.TransformBy(parentTransform);
            results.Add((dbText.TextString, dbText.Height * scale, wcsPos.Y, 2));
        }
        else if (ent is MText mText)
        {
            Point3d wcsPos = mText.Location.TransformBy(parentTransform);
            results.Add((mText.Text, mText.TextHeight * scale, wcsPos.Y, 2));
        }
        else if (ent is BlockReference br)
        {
            foreach (ObjectId attId in br.AttributeCollection)
            {
                if (tr.GetObject(attId, OpenMode.ForRead) is AttributeReference attRef)
                {
                    Point3d wcsPos = attRef.Position.TransformBy(parentTransform);
                    results.Add((attRef.TextString, attRef.Height * scale, wcsPos.Y, 3));
                }
            }

            Matrix3d combined = parentTransform * br.BlockTransform;
            ObjectId btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
            if (btrId.IsValid && tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr)
            {
                foreach (ObjectId subId in btr)
                {
                    if (tr.GetObject(subId, OpenMode.ForRead) is Entity subEnt && subEnt is not AttributeDefinition)
                    {
                        CollectTextsRecursive(tr, subEnt, combined, depth + 1, results);
                    }
                }

                string effName = btr.Name;
                if (!string.IsNullOrEmpty(effName)
                    && !effName.StartsWith("*")
                    && !effName.StartsWith("A$C", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add((effName, 1.0, br.Position.TransformBy(parentTransform).Y, 1));
                }
            }
        }
    }
}
