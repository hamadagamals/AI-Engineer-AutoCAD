using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace AIEngineer.AutoCAD
{
    internal static partial class CadToolExecutor
    {
        // ==================== Phase 2: 2D Spatial Grid & Block Geometry Cache ====================

        private sealed class SpatialGrid2D<T>
        {
            private readonly double _invCellSize;
            private readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
            private readonly List<T> _items = new List<T>();
            private readonly List<int> _oversized = new List<int>();
            private int[] _seenStamp = new int[256];
            private int _stamp = 1;

            public SpatialGrid2D(double cellSize)
            {
                if (double.IsNaN(cellSize) || double.IsInfinity(cellSize) || cellSize <= 1e-6)
                    cellSize = 1.0;
                _invCellSize = 1.0 / cellSize;
            }

            public int Count
            {
                get { return _items.Count; }
            }

            private static long EncodeCellKey(int cx, int cy)
            {
                return (((long)cx) << 32) ^ (uint)cy;
            }

            public void Add(double minX, double minY, double maxX, double maxY, T item)
            {
                if (double.IsNaN(minX) || double.IsNaN(minY) || double.IsNaN(maxX) || double.IsNaN(maxY))
                    return;
                if (minX > maxX) { double tmp = minX; minX = maxX; maxX = tmp; }
                if (minY > maxY) { double tmp = minY; minY = maxY; maxY = tmp; }

                int idx = _items.Count;
                _items.Add(item);
                if (idx >= _seenStamp.Length)
                {
                    int newLen = _seenStamp.Length * 2;
                    while (newLen <= idx) newLen *= 2;
                    Array.Resize(ref _seenStamp, newLen);
                }

                int cx0 = (int)Math.Floor(minX * _invCellSize);
                int cy0 = (int)Math.Floor(minY * _invCellSize);
                int cx1 = (int)Math.Floor(maxX * _invCellSize);
                int cy1 = (int)Math.Floor(maxY * _invCellSize);

                long cellSpanX = (long)cx1 - (long)cx0 + 1L;
                long cellSpanY = (long)cy1 - (long)cy0 + 1L;
                if (cellSpanX <= 0 || cellSpanY <= 0 || cellSpanX > 64 || cellSpanY > 64 || (cellSpanX * cellSpanY) > 64)
                {
                    _oversized.Add(idx);
                    return;
                }

                for (int cx = cx0; cx <= cx1; cx++)
                {
                    for (int cy = cy0; cy <= cy1; cy++)
                    {
                        long key = EncodeCellKey(cx, cy);
                        List<int> bucket;
                        if (!_cells.TryGetValue(key, out bucket))
                        {
                            bucket = new List<int>(4);
                            _cells[key] = bucket;
                        }
                        bucket.Add(idx);
                    }
                }
            }

            public void Query(double minX, double minY, double maxX, double maxY, List<T> results)
            {
                results.Clear();
                if (_items.Count == 0) return;
                if (double.IsNaN(minX) || double.IsNaN(minY) || double.IsNaN(maxX) || double.IsNaN(maxY))
                    return;
                if (minX > maxX) { double tmp = minX; minX = maxX; maxX = tmp; }
                if (minY > maxY) { double tmp = minY; minY = maxY; maxY = tmp; }

                _stamp++;
                if (_stamp == int.MaxValue)
                {
                    Array.Clear(_seenStamp, 0, _seenStamp.Length);
                    _stamp = 1;
                }

                int cx0 = (int)Math.Floor(minX * _invCellSize);
                int cy0 = (int)Math.Floor(minY * _invCellSize);
                int cx1 = (int)Math.Floor(maxX * _invCellSize);
                int cy1 = (int)Math.Floor(maxY * _invCellSize);

                long cellSpanX = (long)cx1 - (long)cx0 + 1L;
                long cellSpanY = (long)cy1 - (long)cy0 + 1L;
                if (cellSpanX <= 0 || cellSpanY <= 0 || cellSpanX > 200 || cellSpanY > 200 || (cellSpanX * cellSpanY) > 2500)
                {
                    results.AddRange(_items);
                    return;
                }

                for (int cx = cx0; cx <= cx1; cx++)
                {
                    for (int cy = cy0; cy <= cy1; cy++)
                    {
                        List<int> bucket;
                        if (!_cells.TryGetValue(EncodeCellKey(cx, cy), out bucket)) continue;
                        for (int bi = 0; bi < bucket.Count; bi++)
                        {
                            int idx = bucket[bi];
                            if (_seenStamp[idx] == _stamp) continue;
                            _seenStamp[idx] = _stamp;
                            results.Add(_items[idx]);
                        }
                    }
                }

                for (int oi = 0; oi < _oversized.Count; oi++)
                {
                    int idx = _oversized[oi];
                    if (_seenStamp[idx] == _stamp) continue;
                    _seenStamp[idx] = _stamp;
                    results.Add(_items[idx]);
                }
            }
        }

        private sealed class CachedBlockEntry
        {
            public ObjectId Id;
            public string Handle;
            public string BlockName;
            public string Layer;
            public int ColorIndex;
            public BlockReference Br;
            public Extents3d Bounds;
            public double Span;
            public double CenterX;
            public double CenterY;
            public bool IsTerminator;
            public bool IsPanelRoot;
            public bool IsContainer;
            public string AttributeText;
        }

        private sealed class CachedTextTagEntry
        {
            public ObjectId Id;
            public string Text;
            public double X;
            public double Y;
            public string CircuitTag;
            public string PanelPrefix;
        }

        private sealed class DrawingBlockGeometryCache
        {
            public double CellSize;
            public double MaxFixtureSpan;
            public double MaxTerminatorSpan;
            public List<CachedBlockEntry> AllBlocks = new List<CachedBlockEntry>();
            public List<CachedBlockEntry> FixtureBlocks = new List<CachedBlockEntry>();
            public List<CachedBlockEntry> TerminatorBlocks = new List<CachedBlockEntry>();
            public List<CachedTextTagEntry> TextTags = new List<CachedTextTagEntry>();
            public SpatialGrid2D<CachedBlockEntry> FixtureGrid;
            public SpatialGrid2D<CachedBlockEntry> TerminatorGrid;
            public SpatialGrid2D<CachedTextTagEntry> TextTagGrid;

            public void QueryNearbyCircuitTag(
                List<CircuitTerminatorInfo> terminators,
                List<Point2d> openWireTips,
                double searchRadius,
                out string circuitName,
                out string panelName,
                out string terminationType)
            {
                circuitName = "";
                panelName = "";
                terminationType = "open_end";

                if (terminators != null && terminators.Count > 0)
                {
                    bool hasPanel = false;
                    for (int i = 0; i < terminators.Count; i++)
                    {
                        if (terminators[i].Kind == "panel_connection") { hasPanel = true; break; }
                    }
                    terminationType = hasPanel ? "panel_connection" : "home_run_arrow";

                    for (int ti = 0; ti < terminators.Count; ti++)
                    {
                        string lbl = terminators[ti].Label;
                        if (string.IsNullOrWhiteSpace(lbl)) continue;
                        string pPref;
                        string tag = ExtractBestCircuitTagFromText(lbl, out pPref);
                        if (!string.IsNullOrEmpty(tag))
                        {
                            circuitName = tag;
                            if (!string.IsNullOrEmpty(pPref)) panelName = pPref;
                            else if (!string.IsNullOrEmpty(terminators[ti].PanelName)) panelName = terminators[ti].PanelName;
                            return;
                        }
                    }
                }

                List<Point2d> anchors = new List<Point2d>();
                if (terminators != null)
                {
                    for (int i = 0; i < terminators.Count; i++)
                        anchors.Add(new Point2d(terminators[i].X, terminators[i].Y));
                }
                if (anchors.Count == 0 && openWireTips != null)
                    anchors.AddRange(openWireTips);
                if (anchors.Count == 0 || TextTagGrid == null) return;

                double minAx = anchors[0].X;
                double maxAx = anchors[0].X;
                double minAy = anchors[0].Y;
                double maxAy = anchors[0].Y;
                for (int i = 1; i < anchors.Count; i++)
                {
                    if (anchors[i].X < minAx) minAx = anchors[i].X;
                    if (anchors[i].X > maxAx) maxAx = anchors[i].X;
                    if (anchors[i].Y < minAy) minAy = anchors[i].Y;
                    if (anchors[i].Y > maxAy) maxAy = anchors[i].Y;
                }

                List<CachedTextTagEntry> nearbyTags = new List<CachedTextTagEntry>();
                TextTagGrid.Query(minAx - searchRadius, minAy - searchRadius, maxAx + searchRadius, maxAy + searchRadius, nearbyTags);

                double bestDist = double.MaxValue;
                for (int ti = 0; ti < nearbyTags.Count; ti++)
                {
                    CachedTextTagEntry tg = nearbyTags[ti];
                    Point2d pos = new Point2d(tg.X, tg.Y);
                    double minAnchorDist = double.MaxValue;
                    for (int ai = 0; ai < anchors.Count; ai++)
                    {
                        double d = anchors[ai].GetDistanceTo(pos);
                        if (d < minAnchorDist) minAnchorDist = d;
                    }
                    if (minAnchorDist > searchRadius) continue;
                    if (minAnchorDist < bestDist)
                    {
                        bestDist = minAnchorDist;
                        circuitName = tg.CircuitTag;
                        panelName = tg.PanelPrefix;
                    }
                }

                if (string.IsNullOrEmpty(panelName) && terminators != null)
                {
                    for (int ti = 0; ti < terminators.Count; ti++)
                    {
                        if (!string.IsNullOrEmpty(terminators[ti].PanelName))
                        {
                            panelName = terminators[ti].PanelName;
                            break;
                        }
                    }
                }
            }
        }

        private static string ResolveCachedBlockTag(Transaction tr, BlockReference br)
        {
            if (br == null) return "";
            string attrText = "";
            try
            {
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    AttributeReference ar = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                    if (ar != null && !string.IsNullOrWhiteSpace(ar.TextString))
                        attrText += " " + ar.TextString.Trim();
                }
            }
            catch (System.Exception __swallowed1) { CadDiagnosticLog.Warn("CadSpatialIndex:L288", __swallowed1); }
            return attrText.Trim();
        }

        private static DrawingBlockGeometryCache BuildDrawingBlockGeometryCache(
            Database db,
            Transaction tr,
            Dictionary<string, bool> hiddenMap,
            bool visibleOnly,
            double unitsPerM,
            double medianFixtureSpan,
            double drawingSpan,
            bool includeContainerBlocks,
            List<string> excludeBlocks,
            string blockFilter)
        {
            double cellSize = medianFixtureSpan > 1e-3
                ? Math.Max(0.25, medianFixtureSpan * 3.0)
                : Math.Max(1.0, drawingSpan > 1e-3 ? (drawingSpan / 48.0) : 2.5);

            DrawingBlockGeometryCache cache = new DrawingBlockGeometryCache();
            cache.CellSize = cellSize;
            cache.FixtureGrid = new SpatialGrid2D<CachedBlockEntry>(cellSize);
            cache.TerminatorGrid = new SpatialGrid2D<CachedBlockEntry>(cellSize);
            cache.TextTagGrid = new SpatialGrid2D<CachedTextTagEntry>(cellSize);

            RXClass rxBlock = RXObject.GetClass(typeof(BlockReference));
            RXClass rxText = RXObject.GetClass(typeof(DBText));
            RXClass rxMText = RXObject.GetClass(typeof(MText));
            RXClass rxMLeader = RXObject.GetClass(typeof(MLeader));

            BlockTableRecord ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            foreach (ObjectId mid in ms)
            {
                if (mid.IsErased) continue;
                RXClass oc = mid.ObjectClass;
                if (oc == null || !(oc.IsDerivedFrom(rxBlock) || oc.IsDerivedFrom(rxText) || oc.IsDerivedFrom(rxMText) || oc.IsDerivedFrom(rxMLeader)))
                    continue;
                Entity ent = tr.GetObject(mid, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (IsLegendOrHighlightLayer(ent.Layer) || IsAiAnnotationLayer(ent.Layer)) continue;
                if (visibleOnly && !IsEntityVisible(ent, hiddenMap)) continue;

                BlockReference br = ent as BlockReference;
                if (br != null)
                {
                    string bn = ResolveBlockName(tr, br);
                    if (string.IsNullOrEmpty(bn) || IsAnonymousBlockName(bn)) continue;
                    if (IsSystemBlockName(bn) || string.Equals(ent.Layer, "ASHADE", StringComparison.OrdinalIgnoreCase)) continue;

                    if (excludeBlocks != null && excludeBlocks.Count > 0)
                    {
                        bool excluded = false;
                        for (int ei = 0; ei < excludeBlocks.Count; ei++)
                        {
                            string pat = excludeBlocks[ei];
                            if (string.IsNullOrWhiteSpace(pat)) continue;
                            if (string.Equals(bn, pat.Trim(), StringComparison.OrdinalIgnoreCase) || MatchesPatternOrSubstring(bn, pat))
                            {
                                excluded = true;
                                break;
                            }
                        }
                        if (excluded) continue;
                    }

                    Extents3d bex;
                    try { bex = br.GeometricExtents; }
                    catch { continue; }
                    if (!IsFiniteBounds(bex)) continue;

                    double span = Math.Max(Math.Max(0.0, bex.MaxPoint.X - bex.MinPoint.X), Math.Max(0.0, bex.MaxPoint.Y - bex.MinPoint.Y));
                    bool isTerminator = IsCircuitTerminatorArrowBlock(bn);
                    bool isPanelRoot = IsPanelDistributionBlockName(bn);
                    bool isContainer = IsLikelyArchitecturalContainerBlock(bn, span, medianFixtureSpan, drawingSpan, unitsPerM, includeContainerBlocks, blockFilter);

                    string attrTag = (isTerminator || isPanelRoot) ? ResolveCachedBlockTag(tr, br) : "";
                    CachedBlockEntry entry = new CachedBlockEntry
                    {
                        Id = mid,
                        Handle = ent.Handle.ToString(),
                        BlockName = bn,
                        Layer = ent.Layer ?? "0",
                        ColorIndex = ent.ColorIndex,
                        Br = br,
                        Bounds = bex,
                        Span = span,
                        CenterX = (bex.MinPoint.X + bex.MaxPoint.X) * 0.5,
                        CenterY = (bex.MinPoint.Y + bex.MaxPoint.Y) * 0.5,
                        IsTerminator = isTerminator,
                        IsPanelRoot = isPanelRoot,
                        IsContainer = isContainer,
                        AttributeText = attrTag
                    };
                    cache.AllBlocks.Add(entry);

                    if (isTerminator || isPanelRoot)
                    {
                        cache.TerminatorBlocks.Add(entry);
                        if (span > cache.MaxTerminatorSpan) cache.MaxTerminatorSpan = span;
                        cache.TerminatorGrid.Add(bex.MinPoint.X, bex.MinPoint.Y, bex.MaxPoint.X, bex.MaxPoint.Y, entry);
                    }
                    else if (!isContainer)
                    {
                        cache.FixtureBlocks.Add(entry);
                        if (span > cache.MaxFixtureSpan) cache.MaxFixtureSpan = span;
                        cache.FixtureGrid.Add(bex.MinPoint.X, bex.MinPoint.Y, bex.MaxPoint.X, bex.MaxPoint.Y, entry);
                    }
                    continue;
                }

                string txt = null;
                Point2d pos = Point2d.Origin;
                DBText dbt = ent as DBText;
                MText mt = ent as MText;
                MLeader ml = ent as MLeader;
                if (dbt != null) { txt = dbt.TextString; pos = new Point2d(dbt.Position.X, dbt.Position.Y); }
                else if (mt != null) { txt = mt.Text; pos = new Point2d(mt.Location.X, mt.Location.Y); }
                else if (ml != null && ml.ContentType == ContentType.MTextContent && ml.MText != null)
                {
                    txt = ml.MText.Text;
                    pos = new Point2d(ml.MText.Location.X, ml.MText.Location.Y);
                }
                if (string.IsNullOrWhiteSpace(txt)) continue;

                string pPref;
                string circTag = ExtractBestCircuitTagFromText(txt, out pPref);
                if (string.IsNullOrEmpty(circTag)) continue;

                CachedTextTagEntry tagEntry = new CachedTextTagEntry
                {
                    Id = mid,
                    Text = txt,
                    X = pos.X,
                    Y = pos.Y,
                    CircuitTag = circTag,
                    PanelPrefix = pPref ?? ""
                };
                cache.TextTags.Add(tagEntry);
                cache.TextTagGrid.Add(pos.X, pos.Y, pos.X, pos.Y, tagEntry);
            }

            return cache;
        }

        private sealed class CrossingObstacleSegment
        {
            public ObjectId Id;
            public string Layer;
            public string ColorKey;
            public Point2d StartXY;
            public Point2d EndXY;
            public double MinX;
            public double MinY;
            public double MaxX;
            public double MaxY;
            public double DirX;
            public double DirY;
            public bool HasDir;
        }

        private static bool SegmentsIntersect2D(Point2d a1, Point2d a2, Point2d b1, Point2d b2)
        {
            double d1x = a2.X - a1.X;
            double d1y = a2.Y - a1.Y;
            double d2x = b2.X - b1.X;
            double d2y = b2.Y - b1.Y;
            double denom = d1x * d2y - d1y * d2x;
            double rx = b1.X - a1.X;
            double ry = b1.Y - a1.Y;
            if (Math.Abs(denom) < 1e-10) return false;
            double t = (rx * d2y - ry * d2x) / denom;
            double u = (rx * d1y - ry * d1x) / denom;
            return t >= -1e-6 && t <= 1.0 + 1e-6 && u >= -1e-6 && u <= 1.0 + 1e-6;
        }

        private static CrossingObstacleSegment TryCreateObstacleSegment(
            ObjectId id,
            Curve cv,
            Dictionary<string, SavedColorState> layerColorMap)
        {
            if (cv == null || cv.IsErased) return null;
            Point2d sp, ep;
            if (!TryGetCurveEndpointsXY(cv, out sp, out ep)) return null;
            double minX = Math.Min(sp.X, ep.X);
            double maxX = Math.Max(sp.X, ep.X);
            double minY = Math.Min(sp.Y, ep.Y);
            double maxY = Math.Max(sp.Y, ep.Y);
            try
            {
                Extents3d ex = cv.GeometricExtents;
                if (IsFiniteBounds(ex))
                {
                    minX = Math.Min(minX, ex.MinPoint.X);
                    minY = Math.Min(minY, ex.MinPoint.Y);
                    maxX = Math.Max(maxX, ex.MaxPoint.X);
                    maxY = Math.Max(maxY, ex.MaxPoint.Y);
                }
            }
            catch (System.Exception __swallowed2) { CadDiagnosticLog.Warn("CadSpatialIndex:L479", __swallowed2); }

            double dx = ep.X - sp.X;
            double dy = ep.Y - sp.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            bool nn;
            string cKey = ResolveEntityEffectiveColorKey(cv, layerColorMap, out nn);
            return new CrossingObstacleSegment
            {
                Id = id,
                Layer = cv.Layer ?? "0",
                ColorKey = cKey,
                StartXY = sp,
                EndXY = ep,
                MinX = minX,
                MinY = minY,
                MaxX = maxX,
                MaxY = maxY,
                DirX = len > 1e-6 ? dx / len : 0.0,
                DirY = len > 1e-6 ? dy / len : 0.0,
                HasDir = len > 1e-6
            };
        }

        private static bool HasCrossingObstacleInGap(
            Point2d a,
            Point2d b,
            ObjectId ignoreId1,
            ObjectId ignoreId2,
            string circuitColorKey,
            SpatialGrid2D<CrossingObstacleSegment> obstacleGrid,
            double tol,
            List<CrossingObstacleSegment> scratch)
        {
            if (obstacleGrid == null || obstacleGrid.Count == 0) return false;
            double qMinX = Math.Min(a.X, b.X) - tol;
            double qMinY = Math.Min(a.Y, b.Y) - tol;
            double qMaxX = Math.Max(a.X, b.X) + tol;
            double qMaxY = Math.Max(a.Y, b.Y) + tol;
            obstacleGrid.Query(qMinX, qMinY, qMaxX, qMaxY, scratch);

            double gDx = b.X - a.X;
            double gDy = b.Y - a.Y;
            double gLen = Math.Sqrt(gDx * gDx + gDy * gDy);
            if (gLen <= 1e-6) return false;
            double gUx = gDx / gLen;
            double gUy = gDy / gLen;
            Point2d mid = new Point2d((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
            double effTol = Math.Min(tol, gLen * 0.28);

            for (int i = 0; i < scratch.Count; i++)
            {
                CrossingObstacleSegment obs = scratch[i];
                if (obs.Id == ignoreId1 || obs.Id == ignoreId2) continue;

                // Strictly require an actually transverse obstacle (never trigger a bridge on a parallel line!)
                bool transverse = obs.HasDir && Math.Abs(obs.DirX * gUx + obs.DirY * gUy) < 0.65;
                if (!transverse) continue;

                // Strict interior segment intersection (t strictly inside (0.08..0.92) along the bridge gap)
                double oDx = obs.EndXY.X - obs.StartXY.X;
                double oDy = obs.EndXY.Y - obs.StartXY.Y;
                double denom = gDx * oDy - gDy * oDx;
                if (Math.Abs(denom) > 1e-10)
                {
                    double rx = obs.StartXY.X - a.X;
                    double ry = obs.StartXY.Y - a.Y;
                    double t = (rx * oDy - ry * oDx) / denom;
                    double u = (rx * gDy - ry * gDx) / denom;
                    if (t >= 0.08 && t <= 0.92 && u >= -1e-4 && u <= 1.0 + 1e-4)
                        return true;
                }

                if (PointToSegmentDist2D(mid, obs.StartXY, obs.EndXY) <= effTol)
                    return true;
            }
            return false;
        }

        // ==================== Phase 10: Single-Pass Document Room & Text Snapshot Cache ====================

        private sealed class CachedRawRoomPoly
        {
            public string Handle = "";
            public string LayerName = "";
            public List<Point2d> VerticesRaw = new List<Point2d>();
            public double AreaRaw;
            public double PerimeterRaw;
            public double MinXRaw;
            public double MinYRaw;
            public double MaxXRaw;
            public double MaxYRaw;
            public double PolySpanRaw;
            public bool HasCurves;
            public bool IsCircularLike;
        }

        private sealed class DocumentRoomAndTextSnapshot
        {
            public long DbVersion;
            public string LayerSignature = "";
            public bool IncludeExcludedBoundaries;
            public double UnitsPerM = 1000.0;
            public bool ScaleInferred;
            public string ScaleWarning = "";
            public Extents3d? MainDrawingExtents;
            public List<NearbyTextItem> AllTextsM = new List<NearbyTextItem>();
            public SpatialGrid2D<NearbyTextItem> TextGridM = new SpatialGrid2D<NearbyTextItem>(2.5);
            public List<CachedRawRoomPoly> CandidateRooms = new List<CachedRawRoomPoly>();
        }

        private static readonly object s_snapCacheLock = new object();
        private static readonly Dictionary<IntPtr, long> s_dbVersionByDb = new Dictionary<IntPtr, long>();
        private static readonly Dictionary<IntPtr, long> s_nonAiDbVersionByDb = new Dictionary<IntPtr, long>();
        private static readonly HashSet<IntPtr> s_dbVersionHooked = new HashSet<IntPtr>();
        private static readonly Dictionary<IntPtr, DocumentRoomAndTextSnapshot> s_roomTextSnapByDb =
            new Dictionary<IntPtr, DocumentRoomAndTextSnapshot>();

        private static void EnsureDbVersionTrackerHooked(Database db)
        {
            if (db == null || db.UnmanagedObject == IntPtr.Zero) return;
            IntPtr key = db.UnmanagedObject;
            lock (s_snapCacheLock)
            {
                if (s_dbVersionHooked.Contains(key)) return;
                s_dbVersionHooked.Add(key);
                if (!s_dbVersionByDb.ContainsKey(key)) s_dbVersionByDb[key] = 1L;
                if (!s_nonAiDbVersionByDb.ContainsKey(key)) s_nonAiDbVersionByDb[key] = 1L;
            }
            try
            {
                db.ObjectAppended += OnDbVersionMutated;
                db.ObjectModified += OnDbVersionMutated;
                db.ObjectErased += OnDbVersionErased;
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("CadSpatialIndex.HookDbVersion", ex);
            }
        }

        private static void BumpDbVersion(DBObject obj)
        {
            if (obj == null || obj.Database == null || obj.Database.UnmanagedObject == IntPtr.Zero) return;
            IntPtr key = obj.Database.UnmanagedObject;
            Entity ent = obj as Entity;
            bool isNonAi = ent == null || !IsAiAnnotationLayer(ent.Layer ?? "");
            lock (s_snapCacheLock)
            {
                long cur = 0;
                s_dbVersionByDb.TryGetValue(key, out cur);
                s_dbVersionByDb[key] = cur + 1L;
                if (isNonAi)
                {
                    long curNonAi = 0;
                    s_nonAiDbVersionByDb.TryGetValue(key, out curNonAi);
                    s_nonAiDbVersionByDb[key] = curNonAi + 1L;
                }
            }
        }

        internal static long GetShopNonAiDbVersion(Database db)
        {
            if (db == null || db.UnmanagedObject == IntPtr.Zero) return 0L;
            EnsureDbVersionTrackerHooked(db);
            lock (s_snapCacheLock)
            {
                long v = 1L;
                s_nonAiDbVersionByDb.TryGetValue(db.UnmanagedObject, out v);
                return v;
            }
        }

        private static void OnDbVersionMutated(object sender, ObjectEventArgs e)
        {
            if (e == null) return;
            BumpDbVersion(e.DBObject);
        }

        private static void OnDbVersionErased(object sender, ObjectErasedEventArgs e)
        {
            if (e == null) return;
            BumpDbVersion(e.DBObject);
        }

        private static void EvictSpatialCachesForDb(Database db, IntPtr dbPtr)
        {
            if (db != null)
            {
                try
                {
                    db.ObjectAppended -= OnDbVersionMutated;
                    db.ObjectModified -= OnDbVersionMutated;
                    db.ObjectErased -= OnDbVersionErased;
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("CadSpatialIndex.UnhookDbVersion", ex);
                }
            }
            if (dbPtr != IntPtr.Zero)
            {
                lock (s_snapCacheLock)
                {
                    s_dbVersionHooked.Remove(dbPtr);
                    s_dbVersionByDb.Remove(dbPtr);
                    s_nonAiDbVersionByDb.Remove(dbPtr);
                    s_roomTextSnapByDb.Remove(dbPtr);
                }
            }
        }

        private static string ComputeHiddenLayersSignature(Dictionary<string, bool> layerHiddenFlags)
        {
            if (layerHiddenFlags == null || layerHiddenFlags.Count == 0) return "";
            List<string> hidden = new List<string>();
            foreach (KeyValuePair<string, bool> kv in layerHiddenFlags)
            {
                if (kv.Value && !string.IsNullOrEmpty(kv.Key))
                    hidden.Add(kv.Key.ToUpperInvariant());
            }
            if (hidden.Count == 0) return "";
            hidden.Sort(StringComparer.Ordinal);
            return string.Join("|", hidden.ToArray());
        }

        internal static List<Point2d> TessellateClosedBoundaryPoints(
            Entity ent,
            double scaleToOut,
            out bool hasCurves,
            out bool isCircularLike,
            out double exactAreaOut2,
            out double exactPerimeterOut)
        {
            hasCurves = false;
            isCircularLike = false;
            exactAreaOut2 = 0.0;
            exactPerimeterOut = 0.0;
            List<Point2d> pts = new List<Point2d>();
            if (ent == null || ent.IsErased) return pts;

            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                if (!pl.Closed || pl.NumberOfVertices < 3) return pts;
                int nv = pl.NumberOfVertices;
                double perim = 0.0;
                for (int v = 0; v < nv; v++)
                {
                    Point2d p0 = pl.GetPoint2dAt(v);
                    Point2d p1 = pl.GetPoint2dAt((v + 1) % nv);
                    double b = pl.GetBulgeAt(v);
                    pts.Add(new Point2d(p0.X * scaleToOut, p0.Y * scaleToOut));

                    double dx = (p1.X - p0.X) * scaleToOut;
                    double dy = (p1.Y - p0.Y) * scaleToOut;
                    double chord = Math.Sqrt(dx * dx + dy * dy);
                    if (Math.Abs(b) > 1e-4 && chord > 1e-9)
                    {
                        hasCurves = true;
                        double sweep = 4.0 * Math.Atan(b);
                        double sweepAbs = Math.Abs(sweep);
                        int steps = Math.Max(6, Math.Min(36, (int)Math.Ceiling((sweepAbs * 180.0 / Math.PI) / 10.0)));
                        double cotHalf = (1.0 - b * b) / (2.0 * b);
                        double sx0 = p0.X * scaleToOut, sy0 = p0.Y * scaleToOut;
                        double sx1 = p1.X * scaleToOut, sy1 = p1.Y * scaleToOut;
                        double cx = 0.5 * (sx0 + sx1) - 0.5 * cotHalf * (sy1 - sy0);
                        double cy = 0.5 * (sy0 + sy1) + 0.5 * cotHalf * (sx1 - sx0);
                        double radius = Math.Sqrt((sx0 - cx) * (sx0 - cx) + (sy0 - cy) * (sy0 - cy));
                        double startAng = Math.Atan2(sy0 - cy, sx0 - cx);
                        for (int s = 1; s < steps; s++)
                        {
                            double ang = startAng + sweep * ((double)s / steps);
                            pts.Add(new Point2d(cx + radius * Math.Cos(ang), cy + radius * Math.Sin(ang)));
                        }
                        perim += radius * sweepAbs;
                    }
                    else
                    {
                        perim += chord;
                    }
                }
                try { exactAreaOut2 = Math.Abs(pl.Area) * scaleToOut * scaleToOut; }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("CadSpatialIndex.PolyArea", ex); }
                exactPerimeterOut = perim;
                return pts;
            }

            Circle cr = ent as Circle;
            if (cr != null)
            {
                double r = Math.Abs(cr.Radius) * scaleToOut;
                if (r <= 1e-6) return pts;
                hasCurves = true;
                isCircularLike = true;
                int segs = 36;
                double cx = cr.Center.X * scaleToOut;
                double cy = cr.Center.Y * scaleToOut;
                for (int i = 0; i < segs; i++)
                {
                    double ang = (2.0 * Math.PI * i) / segs;
                    pts.Add(new Point2d(cx + r * Math.Cos(ang), cy + r * Math.Sin(ang)));
                }
                exactAreaOut2 = Math.PI * r * r;
                exactPerimeterOut = 2.0 * Math.PI * r;
                return pts;
            }

            Curve cv = ent as Curve;
            if (cv != null && (ent is Ellipse || ent is Spline))
            {
                bool looksClosed = false;
                try
                {
                    if (ent is Ellipse && Math.Abs(cv.EndParam - cv.StartParam) >= 2.0 * Math.PI - 0.05) looksClosed = true;
                    else if (cv.StartPoint.DistanceTo(cv.EndPoint) <= 1e-2) looksClosed = true;
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("CadSpatialIndex.CurveClosed", ex); }
                if (!looksClosed) return pts;

                hasCurves = true;
                int segs = 36;
                double p0 = cv.StartParam;
                double p1 = cv.EndParam;
                if (p1 - p0 <= 1e-6) return pts;
                for (int i = 0; i < segs; i++)
                {
                    double pr = p0 + (p1 - p0) * ((double)i / segs);
                    try
                    {
                        Point3d pt = cv.GetPointAtParameter(pr);
                        pts.Add(new Point2d(pt.X * scaleToOut, pt.Y * scaleToOut));
                    }
                    catch (System.Exception ex)
                    {
                        CadDiagnosticLog.Warn("CadSpatialIndex.CurvePt", ex);
                    }
                }
                if (pts.Count < 3) { pts.Clear(); return pts; }
                try { exactAreaOut2 = Math.Abs(cv.Area) * scaleToOut * scaleToOut; }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("CadSpatialIndex.CurveArea", ex); }
                double perim = 0.0;
                for (int i = 0; i < pts.Count; i++)
                    perim += pts[i].GetDistanceTo(pts[(i + 1) % pts.Count]);
                exactPerimeterOut = perim;
                return pts;
            }

            return pts;
        }

        private static DocumentRoomAndTextSnapshot GetOrBuildRoomAndTextSnapshot(
            Document doc,
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            Dictionary<string, bool> layerHiddenFlags,
            Func<string, bool> isExcludedBoundaryLayer,
            bool includeExcludedBoundaries = false)
        {
            EnsureDocDestroyedHook();
            EnsureDbVersionTrackerHooked(db);

            IntPtr dbPtr = (db != null) ? db.UnmanagedObject : IntPtr.Zero;
            string lyrSig = ComputeHiddenLayersSignature(layerHiddenFlags);
            long curVer = 1L;
            if (dbPtr != IntPtr.Zero)
            {
                lock (s_snapCacheLock)
                {
                    s_dbVersionByDb.TryGetValue(dbPtr, out curVer);
                    DocumentRoomAndTextSnapshot cached;
                    if (s_roomTextSnapByDb.TryGetValue(dbPtr, out cached) &&
                        cached != null &&
                        cached.DbVersion == curVer &&
                        (cached.IncludeExcludedBoundaries || !includeExcludedBoundaries) &&
                        string.Equals(cached.LayerSignature, lyrSig, StringComparison.Ordinal))
                    {
                        return cached;
                    }
                }
            }

            DocumentRoomAndTextSnapshot snap = new DocumentRoomAndTextSnapshot();
            snap.DbVersion = curVer;
            snap.LayerSignature = lyrSig;
            snap.IncludeExcludedBoundaries = includeExcludedBoundaries;

            List<double> rawFixSpans = new List<double>();
            List<double> rawPolySpans = new List<double>();
            List<NearbyTextItem> rawTexts = new List<NearbyTextItem>();

            foreach (ObjectId id in ms)
            {
                if (id.IsErased) continue;
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (IsAiAnnotationLayer(ent.Layer)) continue;
                bool isLegendLyr = IsLegendOrHighlightLayer(ent.Layer);
                bool isVis = IsEntityVisible(ent, layerHiddenFlags);

                Extents3d ex = new Extents3d();
                bool hasBounds = false;
                try
                {
                    ex = ent.GeometricExtents;
                    hasBounds = IsFiniteBounds(ex);
                }
                catch (System.Exception exBnd) { CadDiagnosticLog.Warn("CadSpatialIndex.SnapExt", exBnd); }

                if (hasBounds)
                {
                    if (!snap.MainDrawingExtents.HasValue) snap.MainDrawingExtents = ex;
                    else { Extents3d u = snap.MainDrawingExtents.Value; u.AddExtents(ex); snap.MainDrawingExtents = u; }
                }

                bool isHiddenDynRoomRef = !isVis && (ent is Polyline) && string.Equals(ent.Layer ?? "", "A-ROOMS", StringComparison.OrdinalIgnoreCase);
                if (!isVis && !isHiddenDynRoomRef) continue;

                BlockReference br = ent as BlockReference;
                if (br != null && !isLegendLyr && hasBounds)
                {
                    string bn = ResolveBlockName(tr, br);
                    if (!string.IsNullOrEmpty(bn) && !IsAnonymousBlockName(bn) && !IsSystemBlockName(bn) &&
                        !IsPanelOrFrameBlockName(bn) && !IsCircuitTerminatorArrowBlock(bn) && !IsPanelDistributionBlockName(bn))
                    {
                        double sp = Math.Max(ex.MaxPoint.X - ex.MinPoint.X, ex.MaxPoint.Y - ex.MinPoint.Y);
                        if (sp > 1e-4) rawFixSpans.Add(sp);
                    }
                    continue;
                }

                if (isLegendLyr) continue;

                if (ent is DBText || ent is MText)
                {
                    string txt = ExtractEntityTextString(ent);
                    if (string.IsNullOrWhiteSpace(txt) || !hasBounds) continue;
                    rawTexts.Add(new NearbyTextItem
                    {
                        Handle = ent.Handle.ToString(),
                        Text = txt,
                        Cx = (ex.MinPoint.X + ex.MaxPoint.X) * 0.5,
                        Cy = (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5,
                        Bounds = ex
                    });
                    continue;
                }

                bool isRoomGeomCandidate = (ent is Polyline) || (ent is Circle) || (ent is Ellipse) || (ent is Spline);
                if (!isRoomGeomCandidate) continue;
                bool isExclLyr = isExcludedBoundaryLayer != null && isExcludedBoundaryLayer(ent.Layer);
                if (!includeExcludedBoundaries && isExclLyr) continue;

                bool hasCurves, isCirc;
                double areaRaw, perimRaw;
                List<Point2d> vertsRaw = TessellateClosedBoundaryPoints(ent, 1.0, out hasCurves, out isCirc, out areaRaw, out perimRaw);
                if (vertsRaw.Count < 3) continue;

                if (areaRaw <= 1e-6)
                {
                    double sa = 0.0;
                    for (int vi = 0; vi < vertsRaw.Count; vi++)
                    {
                        Point2d va = vertsRaw[vi];
                        Point2d vb = vertsRaw[(vi + 1) % vertsRaw.Count];
                        sa += va.X * vb.Y - vb.X * va.Y;
                    }
                    areaRaw = Math.Abs(sa) * 0.5;
                }

                double pMinX = double.MaxValue, pMinY = double.MaxValue, pMaxX = double.MinValue, pMaxY = double.MinValue;
                for (int vi = 0; vi < vertsRaw.Count; vi++)
                {
                    Point2d vp = vertsRaw[vi];
                    if (vp.X < pMinX) pMinX = vp.X;
                    if (vp.Y < pMinY) pMinY = vp.Y;
                    if (vp.X > pMaxX) pMaxX = vp.X;
                    if (vp.Y > pMaxY) pMaxY = vp.Y;
                }
                double polySpan = Math.Max(pMaxX - pMinX, pMaxY - pMinY);
                if (!isExclLyr && polySpan > 0.2) rawPolySpans.Add(polySpan);

                snap.CandidateRooms.Add(new CachedRawRoomPoly
                {
                    Handle = ent.Handle.ToString(),
                    LayerName = ent.Layer ?? "",
                    VerticesRaw = vertsRaw,
                    AreaRaw = areaRaw,
                    PerimeterRaw = perimRaw,
                    MinXRaw = pMinX,
                    MinYRaw = pMinY,
                    MaxXRaw = pMaxX,
                    MaxYRaw = pMaxY,
                    PolySpanRaw = polySpan,
                    HasCurves = hasCurves,
                    IsCircularLike = isCirc
                });
            }

            // Infer UnitsPerM in the same pass (zero extra DB scans!)
            double rawUnitsPerM = Convert.ToDouble(GetUnitsInfo(db)["units_per_m"], CultureInfo.InvariantCulture);
            if (rawUnitsPerM <= 1e-9) rawUnitsPerM = 1000.0;

            double dwgSpan = 0.0;
            if (snap.MainDrawingExtents.HasValue)
            {
                Extents3d me = snap.MainDrawingExtents.Value;
                dwgSpan = Math.Max(me.MaxPoint.X - me.MinPoint.X, me.MaxPoint.Y - me.MinPoint.Y);
            }
            double medFixSpan = 0.0;
            List<double> smallSpans = new List<double>();
            for (int i = 0; i < rawFixSpans.Count; i++)
            {
                if (dwgSpan <= 1e-3 || rawFixSpans[i] < dwgSpan * 0.08) smallSpans.Add(rawFixSpans[i]);
            }
            if (smallSpans.Count > 0)
            {
                smallSpans.Sort();
                medFixSpan = smallSpans[smallSpans.Count / 2];
            }

            bool scInf;
            string scWarn;
            double unitsPerM = ResolveEffectiveUnitsPerMeter(db, rawUnitsPerM, dwgSpan, medFixSpan, out scInf, out scWarn);
            if (!scInf && rawPolySpans.Count > 0)
            {
                rawPolySpans.Sort();
                double medRoomSpan = rawPolySpans[rawPolySpans.Count / 2];
                UnitsValue iu = db.Insunits;
                if (medRoomSpan >= 1.5 && medRoomSpan <= 35.0 && (iu == UnitsValue.Undefined || iu == UnitsValue.Millimeters || iu == UnitsValue.Centimeters || iu == UnitsValue.Inches))
                {
                    if (iu != UnitsValue.Meters)
                    {
                        scInf = true;
                        scWarn = "تم اكتشاف أن الغرف مرسومة بالمتر (1 وحدة = 1 متر) رغم ضبط INSUNITS على " + iu + "؛ تم توحيد المقياس تلقائياً.";
                    }
                    unitsPerM = 1.0;
                }
                else if (medRoomSpan >= 150.0 && medRoomSpan < 950.0 && (iu == UnitsValue.Undefined || iu == UnitsValue.Meters))
                {
                    if (iu != UnitsValue.Centimeters)
                    {
                        scInf = true;
                        scWarn = "تم اكتشاف أن الغرف مرسومة بالسنتيمتر رغم ضبط INSUNITS على " + iu + "؛ تم توحيد المقياس تلقائياً.";
                    }
                    unitsPerM = 100.0;
                }
                else if (medRoomSpan >= 950.0 && medRoomSpan <= 35000.0 && (iu == UnitsValue.Undefined || iu == UnitsValue.Meters || iu == UnitsValue.Centimeters || iu == UnitsValue.Inches))
                {
                    if (iu != UnitsValue.Millimeters)
                    {
                        scInf = true;
                        scWarn = "تم اكتشاف أن الغرف مرسومة بالمليمتر رغم ضبط INSUNITS على " + iu + "؛ تم توحيد المقياس تلقائياً.";
                    }
                    unitsPerM = 1000.0;
                }
            }

            if (unitsPerM <= 1e-9) unitsPerM = 1000.0;
            snap.UnitsPerM = unitsPerM;
            snap.ScaleInferred = scInf;
            snap.ScaleWarning = scWarn ?? "";

            snap.TextGridM = new SpatialGrid2D<NearbyTextItem>(2.5);
            for (int ti = 0; ti < rawTexts.Count; ti++)
            {
                NearbyTextItem src = rawTexts[ti];
                NearbyTextItem mItem = new NearbyTextItem
                {
                    Handle = src.Handle,
                    Text = src.Text,
                    Cx = src.Cx / unitsPerM,
                    Cy = src.Cy / unitsPerM,
                    Bounds = src.Bounds
                };
                snap.AllTextsM.Add(mItem);
                snap.TextGridM.Add(mItem.Cx - 0.1, mItem.Cy - 0.1, mItem.Cx + 0.1, mItem.Cy + 0.1, mItem);
            }

            if (dbPtr != IntPtr.Zero)
            {
                lock (s_snapCacheLock)
                {
                    long latestVer;
                    if (s_dbVersionByDb.TryGetValue(dbPtr, out latestVer))
                        snap.DbVersion = latestVer;
                    s_roomTextSnapByDb[dbPtr] = snap;
                }
            }
            return snap;
        }
    }
}
