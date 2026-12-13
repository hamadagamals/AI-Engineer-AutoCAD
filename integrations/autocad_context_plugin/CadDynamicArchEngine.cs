using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AIEngineer.AutoCAD
{
    internal static partial class CadToolExecutor
    {
        private const string DynRoomCtrlLayer = "A-DYN-ROOM-CTRL";
        internal const string DynWallLayer = "A-WALLS";
        private const string DynWallHatchLayer = "A-WALLS-HATCH";
        private const string DynDoorWinLayer = "A-DOORS-WINDOWS";
        private const string DynRoomRefLayer = "A-ROOMS";
        private const string DynTextLayer = "A-TEXT";
        private const string DynDimLayer = "A-DIM";
        private const string DynColLayer = "A-COLS";
        private const string DynBackupLayer = "A-ORIG-BACKUP";

        internal const string DynRoomRegApp = "AIENG_DYN_ROOM";
        internal const string DynOpeningRegApp = "AIENG_DYN_OPENING";
        internal const string DynColRegApp = "AIENG_DYN_COL";
        internal const string DynWallRegApp = "AIENG_DYN_WALL";
        private const string DynDictName = "AIENG_DYN_ARCH_V1";

        private static readonly Dictionary<IntPtr, DynArchState> s_dynArchStateByDb = new Dictionary<IntPtr, DynArchState>();

        internal sealed class DynVertex2d
        {
            public double X;
            public double Y;
            public double Bulge;
        }

        internal sealed class DynRoomRecord
        {
            public string RoomId = "";
            public string Name = "";
            public string Category = "room";
            public string ControlPolyHandle = "";
            public string RefPolyHandle = "";
            public string LabelHandle = "";
            public double WallThicknessM = 0.0; // 0 => use state default
            public double AreaSqm = 0.0;
            public string LastGeometrySig = ""; // In-memory write-skip signature
            public List<DynVertex2d> Vertices = new List<DynVertex2d>();
            public List<double> EdgeThicknessesM = new List<double>(); // 0 => use room/state thickness
        }

        internal static double GetRoomEdgeThicknessM(DynArchState state, DynRoomRecord rm, int edgeIdx)
        {
            double baseT = (rm != null && rm.WallThicknessM > 0.05)
                ? rm.WallThicknessM
                : (state != null && state.DefaultExtWallThicknessM > 0.05 ? state.DefaultExtWallThicknessM : 0.20);
            if (rm != null && rm.EdgeThicknessesM != null && edgeIdx >= 0 && edgeIdx < rm.EdgeThicknessesM.Count)
            {
                double et = rm.EdgeThicknessesM[edgeIdx];
                if (et > 0.05) return et;
            }
            return baseT;
        }

        private static void EnsureRoomEdgeThicknessCount(DynRoomRecord rm)
        {
            if (rm == null) return;
            while (rm.EdgeThicknessesM.Count < rm.Vertices.Count)
                rm.EdgeThicknessesM.Add(0.0);
            if (rm.EdgeThicknessesM.Count > rm.Vertices.Count)
                rm.EdgeThicknessesM.RemoveRange(rm.Vertices.Count, rm.EdgeThicknessesM.Count - rm.Vertices.Count);
        }

        internal sealed class DynOpeningRecord
        {
            public string OpeningId = "";
            public string Kind = "door"; // door | window
            public string BlockRefHandle = "";
            public double WidthM = 0.90;
            public double WallThicknessM = 0.20;
            public bool CustomThickness = false;
            public string RoomId = "";
            public int SegmentIndex = 0;
            public double StationRatio = 0.5;
            public double X = 0.0;
            public double Y = 0.0;
            public double AngleRad = 0.0;
            public bool FlipSwing = false;
            public bool FlipHinge = false;
            public double SillHeightM = 1.00;
            public string Tag = "";
        }

        internal sealed class DynColumnRecord
        {
            public string ColumnId = "";
            public double X = 0.0;
            public double Y = 0.0;
            public double WidthM = 0.30;
            public double DepthM = 0.50;
            public double AngleRad = 0.0;
            public string Handle = "";
            public string HatchHandle = "";
        }

        internal sealed class DynArchState
        {
            public bool Active = true;
            public string SnapMode = "centerline"; // centerline | clear_interior
            public double DefaultExtWallThicknessM = 0.20;
            public double DefaultIntWallThicknessM = 0.15;
            public double DefaultJambClearanceM = 0.12;
            public bool AutoDimensions = false;
            public bool AutoHatchWalls = true;
            public bool ShowControlPolylines = false;
            public string ActiveDimRoomId = "";
            public int ActiveDimEdgeIdx = -1;
            public string BackupLayerName = DynBackupLayer;
            public List<DynRoomRecord> Rooms = new List<DynRoomRecord>();
            public List<DynOpeningRecord> Openings = new List<DynOpeningRecord>();
            public List<DynColumnRecord> Columns = new List<DynColumnRecord>();
            public List<string> GeneratedWallHandles = new List<string>();
            public List<string> GeneratedDimHandles = new List<string>();
            public List<string> GeneratedHatchHandles = new List<string>();
            public List<string> BackupEntityHandles = new List<string>();
        }

        // ==================== NOD Persistence & XData Helpers ====================

        internal static DynArchState GetOrLoadDynArchStateSnapshot(Database db)
        {
            return GetOrLoadDynArchState(db);
        }

        internal static DynArchState GetCachedDynArchStateIfPresent(Database db)
        {
            if (db == null || db.IsDisposed) return null;
            IntPtr key = db.UnmanagedObject;
            if (key == IntPtr.Zero) return null;
            lock (s_lastCoordLock)
            {
                DynArchState cached;
                if (s_dynArchStateByDb.TryGetValue(key, out cached) && cached != null)
                    return cached;
            }
            return null;
        }

        private static DynArchState GetOrLoadDynArchState(Database db)
        {
            if (db == null) return new DynArchState();
            IntPtr key = db.UnmanagedObject;
            lock (s_lastCoordLock)
            {
                DynArchState cached;
                if (s_dynArchStateByDb.TryGetValue(key, out cached) && cached != null)
                    return cached;
            }
            DynArchState loaded = LoadDynArchStateFromDwgNod(db);
            lock (s_lastCoordLock)
            {
                EnsureDocDestroyedHook();
                s_dynArchStateByDb[key] = loaded;
            }
            return loaded;
        }

        internal static void InvalidateDynArchStateCache(Database db)
        {
            if (db == null) return;
            IntPtr key = db.UnmanagedObject;
            if (key == IntPtr.Zero) return;
            lock (s_lastCoordLock)
            {
                s_dynArchStateByDb.Remove(key);
            }
        }

        private static DynArchState LoadDynArchStateFromDwgNod(Database db)
        {
            DynArchState state = new DynArchState();
            if (db == null) return state;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DBDictionary nod = tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                    if (nod != null && nod.Contains(DynDictName))
                    {
                        Xrecord xrec = tr.GetObject(nod.GetAt(DynDictName), OpenMode.ForRead) as Xrecord;
                        if (xrec != null && xrec.Data != null)
                        {
                            using (ResultBuffer rb = xrec.Data)
                            {
                                StringBuilder sb = new StringBuilder();
                                foreach (TypedValue tv in rb)
                                {
                                    if (tv.Value != null) sb.Append(tv.Value.ToString());
                                }
                                string json = sb.ToString().Trim();
                                if (!string.IsNullOrEmpty(json))
                                {
                                    Dictionary<string, object> parsed = SimpleJson.DeserializeObject(json) as Dictionary<string, object>;
                                    if (parsed != null) state = DeserializeDynArchState(parsed);
                                }
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("DynArch.LoadState", ex);
            }
            return state;
        }

        private static void SaveDynArchStateToDwgNod(Database db, Transaction tr, DynArchState state)
        {
            if (db == null || tr == null || state == null) return;
            lock (s_lastCoordLock)
            {
                EnsureDocDestroyedHook();
                s_dynArchStateByDb[db.UnmanagedObject] = state;
            }
            try
            {
                string json = SimpleJson.Serialize(SerializeDynArchState(state));
                DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
                Xrecord xrec;
                if (nod.Contains(DynDictName))
                {
                    xrec = (Xrecord)tr.GetObject(nod.GetAt(DynDictName), OpenMode.ForWrite);
                }
                else
                {
                    xrec = new Xrecord();
                    nod.SetAt(DynDictName, xrec);
                    tr.AddNewlyCreatedDBObject(xrec, true);
                }
                List<TypedValue> tvs = new List<TypedValue>();
                const int chunkSize = 200;
                for (int i = 0; i < json.Length; i += chunkSize)
                {
                    int len = Math.Min(chunkSize, json.Length - i);
                    tvs.Add(new TypedValue((int)DxfCode.Text, json.Substring(i, len)));
                }
                if (tvs.Count == 0) tvs.Add(new TypedValue((int)DxfCode.Text, "{}"));
                using (ResultBuffer rb = new ResultBuffer(tvs.ToArray()))
                {
                    xrec.Data = rb;
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("DynArch.SaveState", ex);
            }
        }

        private static Dictionary<string, object> SerializeDynArchState(DynArchState s)
        {
            List<object> roomsList = new List<object>();
            for (int i = 0; i < s.Rooms.Count; i++)
            {
                DynRoomRecord rm = s.Rooms[i];
                List<object> verts = new List<object>();
                for (int vi = 0; vi < rm.Vertices.Count; vi++)
                {
                    verts.Add(new double[]
                    {
                        Math.Round(rm.Vertices[vi].X, 4),
                        Math.Round(rm.Vertices[vi].Y, 4),
                        Math.Round(rm.Vertices[vi].Bulge, 6)
                    });
                }
                List<double> etList = new List<double>();
                for (int ei = 0; ei < rm.EdgeThicknessesM.Count; ei++)
                    etList.Add(Math.Round(rm.EdgeThicknessesM[ei], 4));
                roomsList.Add(new Dictionary<string, object>
                {
                    { "room_id", rm.RoomId },
                    { "name", rm.Name },
                    { "category", rm.Category },
                    { "control_handle", rm.ControlPolyHandle },
                    { "ref_handle", rm.RefPolyHandle },
                    { "label_handle", rm.LabelHandle },
                    { "wall_thickness_m", Math.Round(rm.WallThicknessM, 4) },
                    { "area_sqm", Math.Round(rm.AreaSqm, 3) },
                    { "vertices", verts },
                    { "edge_thicknesses", etList }
                });
            }

            List<object> openList = new List<object>();
            for (int i = 0; i < s.Openings.Count; i++)
            {
                DynOpeningRecord op = s.Openings[i];
                openList.Add(new Dictionary<string, object>
                {
                    { "opening_id", op.OpeningId },
                    { "kind", op.Kind },
                    { "block_handle", op.BlockRefHandle },
                    { "width_m", Math.Round(op.WidthM, 3) },
                    { "wall_thickness_m", Math.Round(op.WallThicknessM, 3) },
                    { "custom_t", op.CustomThickness },
                    { "room_id", op.RoomId },
                    { "segment_index", op.SegmentIndex },
                    { "station_ratio", Math.Round(op.StationRatio, 4) },
                    { "x", Math.Round(op.X, 4) },
                    { "y", Math.Round(op.Y, 4) },
                    { "angle_rad", Math.Round(op.AngleRad, 6) },
                    { "flip_swing", op.FlipSwing },
                    { "flip_hinge", op.FlipHinge },
                    { "sill_height_m", Math.Round(op.SillHeightM, 3) },
                    { "tag", op.Tag }
                });
            }

            List<object> colList = new List<object>();
            for (int i = 0; i < s.Columns.Count; i++)
            {
                DynColumnRecord col = s.Columns[i];
                colList.Add(new Dictionary<string, object>
                {
                    { "column_id", col.ColumnId },
                    { "x", Math.Round(col.X, 4) },
                    { "y", Math.Round(col.Y, 4) },
                    { "width_m", Math.Round(col.WidthM, 3) },
                    { "depth_m", Math.Round(col.DepthM, 3) },
                    { "angle_rad", Math.Round(col.AngleRad, 6) },
                    { "handle", col.Handle },
                    { "hatch_handle", col.HatchHandle }
                });
            }

            return new Dictionary<string, object>
            {
                { "active", s.Active },
                { "snap_mode", s.SnapMode },
                { "ext_wall_m", Math.Round(s.DefaultExtWallThicknessM, 4) },
                { "int_wall_m", Math.Round(s.DefaultIntWallThicknessM, 4) },
                { "jamb_clearance_m", Math.Round(s.DefaultJambClearanceM, 4) },
                { "auto_dims", s.AutoDimensions },
                { "auto_hatch", s.AutoHatchWalls },
                { "show_control", s.ShowControlPolylines },
                { "active_dim_room_id", s.ActiveDimRoomId },
                { "active_dim_edge_idx", s.ActiveDimEdgeIdx },
                { "backup_layer", s.BackupLayerName },
                { "rooms", roomsList },
                { "openings", openList },
                { "columns", colList },
                { "wall_handles", s.GeneratedWallHandles.ToArray() },
                { "dim_handles", s.GeneratedDimHandles.ToArray() },
                { "hatch_handles", s.GeneratedHatchHandles.ToArray() },
                { "backup_handles", s.BackupEntityHandles.ToArray() }
            };
        }

        private static DynArchState DeserializeDynArchState(Dictionary<string, object> d)
        {
            DynArchState s = new DynArchState();
            if (d == null) return s;
            s.Active = GetBool(d, "active", true);
            string sm = GetStr(d, "snap_mode");
            if (sm == "centerline" || sm == "clear_interior") s.SnapMode = sm;
            s.DefaultExtWallThicknessM = Math.Max(0.08, Math.Min(0.60, GetDouble(d, "ext_wall_m", 0.20)));
            s.DefaultIntWallThicknessM = Math.Max(0.08, Math.Min(0.50, GetDouble(d, "int_wall_m", 0.15)));
            s.DefaultJambClearanceM = Math.Max(0.0, Math.Min(0.50, GetDouble(d, "jamb_clearance_m", 0.12)));
            s.AutoDimensions = GetBool(d, "auto_dims", false);
            s.AutoHatchWalls = GetBool(d, "auto_hatch", true);
            s.ShowControlPolylines = GetBool(d, "show_control", false);
            s.ActiveDimRoomId = GetStr(d, "active_dim_room_id") ?? "";
            s.ActiveDimEdgeIdx = GetInt(d, "active_dim_edge_idx", -1);
            string bl = GetStr(d, "backup_layer");
            if (!string.IsNullOrWhiteSpace(bl)) s.BackupLayerName = bl;

            foreach (object ro in AsList(d.ContainsKey("rooms") ? d["rooms"] : null))
            {
                Dictionary<string, object> rd = AsDict(ro);
                if (rd == null) continue;
                DynRoomRecord rm = new DynRoomRecord();
                rm.RoomId = GetStr(rd, "room_id") ?? ("R" + (s.Rooms.Count + 1));
                rm.Name = GetStr(rd, "name") ?? rm.RoomId;
                rm.Category = GetStr(rd, "category") ?? "room";
                rm.ControlPolyHandle = GetStr(rd, "control_handle") ?? "";
                rm.RefPolyHandle = GetStr(rd, "ref_handle") ?? "";
                rm.LabelHandle = GetStr(rd, "label_handle") ?? "";
                rm.WallThicknessM = GetDouble(rd, "wall_thickness_m", 0.0);
                rm.AreaSqm = GetDouble(rd, "area_sqm", 0.0);
                foreach (object vo in AsList(rd.ContainsKey("vertices") ? rd["vertices"] : null))
                {
                    List<object> arr = AsList(vo);
                    if (arr.Count >= 2)
                    {
                        DynVertex2d v = new DynVertex2d();
                        v.X = Convert.ToDouble(arr[0], CultureInfo.InvariantCulture);
                        v.Y = Convert.ToDouble(arr[1], CultureInfo.InvariantCulture);
                        v.Bulge = arr.Count >= 3 ? Convert.ToDouble(arr[2], CultureInfo.InvariantCulture) : 0.0;
                        rm.Vertices.Add(v);
                    }
                }
                foreach (object eto in AsList(rd.ContainsKey("edge_thicknesses") ? rd["edge_thicknesses"] : null))
                {
                    try { rm.EdgeThicknessesM.Add(Convert.ToDouble(eto, CultureInfo.InvariantCulture)); }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.ReadEdgeThick", ex); }
                }
                s.Rooms.Add(rm);
            }

            foreach (object oo in AsList(d.ContainsKey("openings") ? d["openings"] : null))
            {
                Dictionary<string, object> od = AsDict(oo);
                if (od == null) continue;
                DynOpeningRecord op = new DynOpeningRecord();
                op.OpeningId = GetStr(od, "opening_id") ?? ("OP" + (s.Openings.Count + 1));
                op.Kind = (GetStr(od, "kind") ?? "door").ToLowerInvariant() == "window" ? "window" : "door";
                op.BlockRefHandle = GetStr(od, "block_handle") ?? "";
                op.WidthM = Math.Max(0.40, GetDouble(od, "width_m", op.Kind == "window" ? 1.50 : 0.90));
                op.WallThicknessM = Math.Max(0.06, GetDouble(od, "wall_thickness_m", s.DefaultExtWallThicknessM));
                op.CustomThickness = GetBool(od, "custom_t", false);
                op.RoomId = GetStr(od, "room_id") ?? "";
                op.SegmentIndex = GetInt(od, "segment_index", 0);
                op.StationRatio = GetDouble(od, "station_ratio", 0.5);
                op.X = GetDouble(od, "x", 0.0);
                op.Y = GetDouble(od, "y", 0.0);
                op.AngleRad = GetDouble(od, "angle_rad", 0.0);
                op.FlipSwing = GetBool(od, "flip_swing", false);
                op.FlipHinge = GetBool(od, "flip_hinge", false);
                op.SillHeightM = GetDouble(od, "sill_height_m", 1.00);
                op.Tag = GetStr(od, "tag") ?? "";
                s.Openings.Add(op);
            }

            foreach (object co in AsList(d.ContainsKey("columns") ? d["columns"] : null))
            {
                Dictionary<string, object> cd = AsDict(co);
                if (cd == null) continue;
                DynColumnRecord col = new DynColumnRecord();
                col.ColumnId = GetStr(cd, "column_id") ?? ("C" + (s.Columns.Count + 1));
                col.X = GetDouble(cd, "x", 0.0);
                col.Y = GetDouble(cd, "y", 0.0);
                col.WidthM = Math.Max(0.15, GetDouble(cd, "width_m", 0.30));
                col.DepthM = Math.Max(0.15, GetDouble(cd, "depth_m", 0.50));
                col.AngleRad = GetDouble(cd, "angle_rad", 0.0);
                col.Handle = GetStr(cd, "handle") ?? "";
                col.HatchHandle = GetStr(cd, "hatch_handle") ?? "";
                s.Columns.Add(col);
            }

            s.GeneratedWallHandles.AddRange(GetStringList(d, "wall_handles"));
            s.GeneratedDimHandles.AddRange(GetStringList(d, "dim_handles"));
            s.GeneratedHatchHandles.AddRange(GetStringList(d, "hatch_handles"));
            s.BackupEntityHandles.AddRange(GetStringList(d, "backup_handles"));
            return s;
        }

        private static void AttachDynXData(Database db, Transaction tr, Entity ent, string appName, string payload)
        {
            if (db == null || tr == null || ent == null) return;
            EnsureRegApp(db, tr, appName);
            List<TypedValue> list = new List<TypedValue>();
            list.Add(new TypedValue((int)DxfCode.ExtendedDataRegAppName, appName));
            const int chunk = 200;
            string s = payload ?? "";
            for (int i = 0; i < s.Length; i += chunk)
                list.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, s.Substring(i, Math.Min(chunk, s.Length - i))));
            if (s.Length == 0)
                list.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, ""));
            using (ResultBuffer rb = new ResultBuffer(list.ToArray()))
            {
                ent.XData = rb;
            }
        }

        private static string ReadDynXData(Entity ent, string appName)
        {
            if (ent == null) return null;
            using (ResultBuffer rb = ent.GetXDataForApplication(appName))
            {
                if (rb == null) return null;
                StringBuilder sb = new StringBuilder();
                bool first = true;
                foreach (TypedValue tv in rb)
                {
                    if (first) { first = false; continue; }
                    if (tv.Value != null) sb.Append(tv.Value.ToString());
                }
                return sb.ToString();
            }
        }

        private static void EraseDynHandles(Database db, Transaction tr, List<string> handles, List<ObjectId> erasedIds)
        {
            if (db == null || tr == null || handles == null) return;
            for (int i = 0; i < handles.Count; i++)
            {
                ObjectId oid = ResolveHandle(db, handles[i]);
                if (oid.IsNull || oid.IsErased) continue;
                try
                {
                    Entity ent = tr.GetObject(oid, OpenMode.ForWrite, false) as Entity;
                    if (ent != null && !ent.IsErased)
                    {
                        ent.Erase(true);
                        if (erasedIds != null) erasedIds.Add(oid);
                    }
                }
                catch (Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArch.EraseHandle", ex);
                }
            }
            handles.Clear();
        }

        private static double GetDynUnitsPerM(Database db)
        {
            double unitsPerM = 1.0;
            try
            {
                Dictionary<string, object> ui = GetUnitsInfo(db);
                if (ui != null && ui.ContainsKey("units_per_m") && ui["units_per_m"] != null)
                    unitsPerM = Convert.ToDouble(ui["units_per_m"], CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("DynArch.GetUnits", ex);
                unitsPerM = 1.0;
            }
            return unitsPerM > 1e-6 ? unitsPerM : 1.0;
        }

        // ==================== Parametric Architectural Door & Window Blocks ====================

        private static void AddBlockLine(BlockTableRecord btr, Transaction tr, double x0, double y0, double x1, double y1, short colorIndex)
        {
            Line ln = new Line(new Point3d(x0, y0, 0.0), new Point3d(x1, y1, 0.0));
            ln.ColorIndex = colorIndex;
            btr.AppendEntity(ln);
            tr.AddNewlyCreatedDBObject(ln, true);
        }

        private static void AddBlockRect(BlockTableRecord btr, Transaction tr, double x0, double y0, double x1, double y1, short colorIndex)
        {
            Polyline pl = new Polyline();
            pl.ColorIndex = colorIndex;
            pl.AddVertexAt(0, new Point2d(x0, y0), 0.0, 0.0, 0.0);
            pl.AddVertexAt(1, new Point2d(x1, y0), 0.0, 0.0, 0.0);
            pl.AddVertexAt(2, new Point2d(x1, y1), 0.0, 0.0, 0.0);
            pl.AddVertexAt(3, new Point2d(x0, y1), 0.0, 0.0, 0.0);
            pl.Closed = true;
            btr.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
        }

        private static ObjectId EnsureDynamicDoorBlockDef(Database db, Transaction tr, DynOpeningRecord op, double unitsPerM)
        {
            int wMm = Math.Max(400, (int)Math.Round(op.WidthM * 1000.0));
            int tMm = Math.Max(80, (int)Math.Round(op.WallThicknessM * 1000.0));
            string blkName = string.Format(
                CultureInfo.InvariantCulture,
                "AIENG_DYN_DOOR_{0}_{1}_{2}_{3}",
                wMm, tMm, op.FlipSwing ? 1 : 0, op.FlipHinge ? 1 : 0);

            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(blkName)) return bt[blkName];

            bt.UpgradeOpen();
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = blkName;
            btr.Origin = Point3d.Origin;
            bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            double w = op.WidthM * unitsPerM;
            double t = op.WallThicknessM * unitsPerM;
            double halfW = w * 0.5;
            double halfT = t * 0.5;
            double jambW = Math.Min(0.055 * unitsPerM, w * 0.09);
            double stopDepth = Math.Min(0.02 * unitsPerM, t * 0.15);
            double leafClear = Math.Max(0.30 * unitsPerM, w - 2.0 * jambW);
            double leafThick = Math.Max(0.035 * unitsPerM, Math.Min(0.05 * unitsPerM, jambW));

            // Left & right full-depth frames (jambs) with subtle rabbet step
            AddBlockRect(btr, tr, -halfW, -halfT, -halfW + jambW, halfT, 30);
            AddBlockRect(btr, tr, halfW - jambW, -halfT, halfW, halfT, 30);

            // Threshold / wall sill hairlines
            AddBlockLine(btr, tr, -halfW + jambW, -halfT, halfW - jambW, -halfT, 8);
            AddBlockLine(btr, tr, -halfW + jambW, halfT, halfW - jambW, halfT, 8);

            // Hinge & swing geometry
            double swingDir = op.FlipSwing ? -1.0 : 1.0;
            double hingeX = op.FlipHinge ? (halfW - jambW) : (-halfW + jambW);
            double hingeY = swingDir * (halfT - stopDepth * 0.5);
            double latchX = op.FlipHinge ? (-halfW + jambW) : (halfW - jambW);

            // Door leaf panel rectangle
            double leafX0 = op.FlipHinge ? (hingeX - leafThick) : hingeX;
            double leafX1 = op.FlipHinge ? hingeX : (hingeX + leafThick);
            double leafY0 = Math.Min(hingeY, hingeY + swingDir * leafClear);
            double leafY1 = Math.Max(hingeY, hingeY + swingDir * leafClear);
            AddBlockRect(btr, tr, leafX0, leafY0, leafX1, leafY1, 4);

            // 90-degree swing arc from closed latch position to open leaf tip
            double openTipY = hingeY + swingDir * leafClear;
            double closedAng = op.FlipHinge ? Math.PI : 0.0;
            double openAng = swingDir > 0.0 ? (Math.PI * 0.5) : (Math.PI * 1.5);
            double startAng = openAng;
            double endAng = closedAng;
            if ((!op.FlipHinge && !op.FlipSwing) || (op.FlipHinge && op.FlipSwing))
            {
                startAng = closedAng;
                endAng = openAng;
            }
            Arc swingArc = new Arc(new Point3d(hingeX, hingeY, 0.0), leafClear, startAng, endAng);
            swingArc.ColorIndex = 9;
            btr.AppendEntity(swingArc);
            tr.AddNewlyCreatedDBObject(swingArc, true);

            // Subtle width marker text inside door frame
            DBText widthTxt = new DBText();
            widthTxt.Position = new Point3d((hingeX + latchX) * 0.5, 0.0, 0.0);
            widthTxt.Height = Math.Max(0.055 * unitsPerM, Math.Min(0.09 * unitsPerM, t * 0.42));
            widthTxt.TextString = (wMm / 10).ToString(CultureInfo.InvariantCulture);
            widthTxt.ColorIndex = 8;
            widthTxt.HorizontalMode = TextHorizontalMode.TextCenter;
            widthTxt.VerticalMode = TextVerticalMode.TextVerticalMid;
            widthTxt.AlignmentPoint = new Point3d((hingeX + latchX) * 0.5, 0.0, 0.0);
            btr.AppendEntity(widthTxt);
            tr.AddNewlyCreatedDBObject(widthTxt, true);

            return btr.ObjectId;
        }

        private static ObjectId EnsureDynamicWindowBlockDef(Database db, Transaction tr, DynOpeningRecord op, double unitsPerM)
        {
            int wMm = Math.Max(400, (int)Math.Round(op.WidthM * 1000.0));
            int tMm = Math.Max(80, (int)Math.Round(op.WallThicknessM * 1000.0));
            string blkName = string.Format(CultureInfo.InvariantCulture, "AIENG_DYN_WIN_{0}_{1}", wMm, tMm);

            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(blkName)) return bt[blkName];

            bt.UpgradeOpen();
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = blkName;
            btr.Origin = Point3d.Origin;
            bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            double w = op.WidthM * unitsPerM;
            double t = op.WallThicknessM * unitsPerM;
            double halfW = w * 0.5;
            double halfT = t * 0.5;
            double jambW = Math.Min(0.055 * unitsPerM, w * 0.08);
            double sillOverhang = 0.025 * unitsPerM;
            double glassOffset = Math.Min(0.025 * unitsPerM, t * 0.22);

            // Outer & inner sill lines (with subtle architectural sill overhang)
            AddBlockRect(btr, tr, -halfW, -(halfT + sillOverhang), halfW, halfT + sillOverhang, 8);

            // Left & right full-depth frames
            AddBlockRect(btr, tr, -halfW, -halfT, -halfW + jambW, halfT, 4);
            AddBlockRect(btr, tr, halfW - jambW, -halfT, halfW, halfT, 4);

            // Double-glazing parallel glass lines + centerline
            AddBlockLine(btr, tr, -halfW + jambW, -glassOffset, halfW - jambW, -glassOffset, 4);
            AddBlockLine(btr, tr, -halfW + jambW, 0.0, halfW - jambW, 0.0, 5);
            AddBlockLine(btr, tr, -halfW + jambW, glassOffset, halfW - jambW, glassOffset, 4);

            // Center mullion for windows >= 1.30 m
            if (op.WidthM >= 1.30)
            {
                double mulHalf = jambW * 0.45;
                AddBlockRect(btr, tr, -mulHalf, -halfT * 0.65, mulHalf, halfT * 0.65, 4);
            }

            return btr.ObjectId;
        }

        // ==================== ACIS Region Wall Fusion Helpers ====================

        private static void DisposeCollection(DBObjectCollection col)
        {
            if (col == null) return;
            for (int i = 0; i < col.Count; i++)
            {
                DBObject obj = col[i] as DBObject;
                if (obj != null && !obj.IsDisposed && obj.ObjectId.IsNull)
                {
                    try { obj.Dispose(); }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.DisposeCol", ex); }
                }
            }
            col.Dispose();
        }

        private static Region CreateSingleRegionFromCurve(Curve cv)
        {
            if (cv == null) return null;
            DBObjectCollection inCol = new DBObjectCollection();
            DBObjectCollection regs = null;
            try
            {
                inCol.Add(cv);
                regs = Region.CreateFromCurves(inCol);
                if (regs == null || regs.Count == 0) return null;
                Region first = regs[0] as Region;
                for (int i = 1; i < regs.Count; i++)
                {
                    Region extra = regs[i] as Region;
                    if (extra != null)
                    {
                        try
                        {
                            if (first != null) first.BooleanOperation(BooleanOperationType.BoolUnite, extra);
                        }
                        catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.UniteSubReg", ex); }
                        extra.Dispose();
                    }
                }
                return first;
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("DynArch.CreateRegion", ex);
                return null;
            }
            finally
            {
                inCol.Dispose();
                if (regs != null) regs.Dispose();
            }
        }

        private static Region CreateRegionFromCollection(DBObjectCollection curves)
        {
            if (curves == null || curves.Count == 0) return null;
            Region combined = null;
            for (int i = 0; i < curves.Count; i++)
            {
                Curve cv = curves[i] as Curve;
                if (cv == null) continue;
                Region sub = CreateSingleRegionFromCurve(cv);
                if (sub == null) continue;
                if (combined == null)
                {
                    combined = sub;
                }
                else
                {
                    try
                    {
                        combined.BooleanOperation(BooleanOperationType.BoolUnite, sub);
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.UniteColReg", ex); }
                    sub.Dispose();
                }
            }
            return combined;
        }

        private static Region BuildRectRegion(double cx, double cy, double w, double h, double angleRad)
        {
            double hw = w * 0.5;
            double hh = h * 0.5;
            double ca = Math.Cos(angleRad);
            double sa = Math.Sin(angleRad);
            double[,] local = new double[4, 2]
            {
                { -hw, -hh },
                { hw, -hh },
                { hw, hh },
                { -hw, hh }
            };
            using (Polyline pl = new Polyline())
            {
                for (int i = 0; i < 4; i++)
                {
                    double rx = cx + local[i, 0] * ca - local[i, 1] * sa;
                    double ry = cy + local[i, 0] * sa + local[i, 1] * ca;
                    pl.AddVertexAt(i, new Point2d(rx, ry), 0.0, 0.0, 0.0);
                }
                pl.Closed = true;
                return CreateSingleRegionFromCurve(pl);
            }
        }

        private static Region BuildFallbackSegmentWallBand(Polyline poly, double wallThickU)
        {
            if (poly == null || poly.NumberOfVertices < 2) return null;
            Region acc = null;
            int n = poly.NumberOfVertices;
            int segCount = poly.Closed ? n : (n - 1);
            double halfT = wallThickU * 0.5;
            for (int i = 0; i < segCount; i++)
            {
                Point2d a = poly.GetPoint2dAt(i);
                Point2d b = poly.GetPoint2dAt((i + 1) % n);
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-6) continue;
                double ang = Math.Atan2(dy, dx);
                Region segReg = BuildRectRegion((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5, len + wallThickU, wallThickU, ang);
                if (segReg == null) continue;
                if (acc == null) acc = segReg;
                else
                {
                    try { acc.BooleanOperation(BooleanOperationType.BoolUnite, segReg); }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.FallbackSegUnite", ex); }
                    segReg.Dispose();
                }
            }
            return acc;
        }

        private static Region BuildRoomWallRegion(Polyline poly, double wallThickU, string snapMode, out Region interiorReg)
        {
            interiorReg = null;
            if (poly == null || poly.NumberOfVertices < 3) return null;

            Region baseReg = CreateSingleRegionFromCurve(poly);
            double halfT = wallThickU * 0.5;

            if (snapMode == "clear_interior")
            {
                interiorReg = baseReg;
                DBObjectCollection offPos = null;
                DBObjectCollection offNeg = null;
                Region regPos = null;
                Region regNeg = null;
                try
                {
                    try { offPos = poly.GetOffsetCurves(wallThickU); }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.OffClearPos", ex); }
                    try { offNeg = poly.GetOffsetCurves(-wallThickU); }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.OffClearNeg", ex); }

                    regPos = CreateRegionFromCollection(offPos);
                    regNeg = CreateRegionFromCollection(offNeg);
                    Region outer = null;
                    if (regPos != null && regNeg != null)
                    {
                        if (regPos.Area >= regNeg.Area) { outer = regPos; regNeg.Dispose(); regNeg = null; }
                        else { outer = regNeg; regPos.Dispose(); regPos = null; }
                    }
                    else
                    {
                        outer = regPos ?? regNeg;
                    }
                    if (outer != null && baseReg != null)
                    {
                        using (Region cloneBase = baseReg.Clone() as Region)
                        {
                            if (cloneBase != null)
                                outer.BooleanOperation(BooleanOperationType.BoolSubtract, cloneBase);
                        }
                        return outer;
                    }
                    if (outer != null) outer.Dispose();
                }
                finally
                {
                    DisposeCollection(offPos);
                    DisposeCollection(offNeg);
                }
                return BuildFallbackSegmentWallBand(poly, wallThickU);
            }

            // Default centerline mode: offset +t/2 and -t/2, subtract smaller from larger
            if (baseReg != null)
            {
                // Shrink interior slightly so clear room cutouts leave centerlines free to fuse
                DBObjectCollection offIn = null;
                try
                {
                    try { offIn = poly.GetOffsetCurves(-halfT); }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.OffInChk", ex); }
                    Region rIn = CreateRegionFromCollection(offIn);
                    if (rIn != null && rIn.Area < baseReg.Area)
                    {
                        interiorReg = rIn;
                        baseReg.Dispose();
                    }
                    else
                    {
                        if (rIn != null) rIn.Dispose();
                        baseReg.Dispose();
                    }
                }
                finally
                {
                    DisposeCollection(offIn);
                }
            }

            DBObjectCollection colA = null;
            DBObjectCollection colB = null;
            Region regA = null;
            Region regB = null;
            try
            {
                try { colA = poly.GetOffsetCurves(halfT); }
                catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.OffCenterA", ex); }
                try { colB = poly.GetOffsetCurves(-halfT); }
                catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.OffCenterB", ex); }

                regA = CreateRegionFromCollection(colA);
                regB = CreateRegionFromCollection(colB);
                if (regA != null && regB != null)
                {
                    Region outer = regA.Area >= regB.Area ? regA : regB;
                    Region inner = ReferenceEquals(outer, regA) ? regB : regA;
                    if (interiorReg == null)
                    {
                        interiorReg = inner.Clone() as Region;
                    }
                    outer.BooleanOperation(BooleanOperationType.BoolSubtract, inner);
                    inner.Dispose();
                    return outer;
                }
                if (regA != null) regA.Dispose();
                if (regB != null) regB.Dispose();
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("DynArch.CenterBand", ex);
                if (regA != null) regA.Dispose();
                if (regB != null) regB.Dispose();
            }
            finally
            {
                DisposeCollection(colA);
                DisposeCollection(colB);
            }

            return BuildFallbackSegmentWallBand(poly, wallThickU);
        }

        private static Region BuildRoomWallRegionForRoom(
            DynArchState state,
            DynRoomRecord rm,
            Polyline poly,
            double defaultThickU,
            string snapMode,
            double unitsPerM,
            out Region interiorReg)
        {
            interiorReg = null;
            if (rm == null || poly == null || poly.NumberOfVertices < 3)
                return BuildRoomWallRegion(poly, defaultThickU, snapMode, out interiorReg);

            bool hasCustomEdgeThick = false;
            double baseRoomT = rm.WallThicknessM > 0.05 ? rm.WallThicknessM : (defaultThickU / Math.Max(1e-6, unitsPerM));
            if (rm.EdgeThicknessesM != null && rm.EdgeThicknessesM.Count > 0)
            {
                for (int i = 0; i < rm.Vertices.Count; i++)
                {
                    if (i < rm.EdgeThicknessesM.Count && rm.EdgeThicknessesM[i] > 0.05 &&
                        Math.Abs(rm.EdgeThicknessesM[i] - baseRoomT) > 0.005)
                    {
                        hasCustomEdgeThick = true;
                        break;
                    }
                }
            }
            if (!hasCustomEdgeThick)
                return BuildRoomWallRegion(poly, defaultThickU, snapMode, out interiorReg);

            Region baseReg = CreateSingleRegionFromCurve(poly);
            double minEdgeT = baseRoomT;
            for (int i = 0; i < rm.Vertices.Count; i++)
            {
                double t = GetRoomEdgeThicknessM(state, rm, i);
                if (t < minEdgeT) minEdgeT = t;
            }
            double minHalfTU = minEdgeT * 0.5 * unitsPerM;
            if (snapMode == "clear_interior")
            {
                interiorReg = baseReg;
            }
            else if (baseReg != null)
            {
                DBObjectCollection offIn = null;
                try
                {
                    try { offIn = poly.GetOffsetCurves(-minHalfTU); }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.CustomOffIn", ex); }
                    Region rIn = CreateRegionFromCollection(offIn);
                    if (rIn != null && rIn.Area < baseReg.Area)
                    {
                        interiorReg = rIn;
                        baseReg.Dispose();
                    }
                    else
                    {
                        if (rIn != null) rIn.Dispose();
                        interiorReg = baseReg;
                    }
                }
                finally { DisposeCollection(offIn); }
            }

            Region acc = null;
            int n = poly.NumberOfVertices;
            double roomSignedArea = 0.0;
            for (int i = 0; i < n; i++)
            {
                Point2d pa = poly.GetPoint2dAt(i);
                Point2d pb = poly.GetPoint2dAt((i + 1) % n);
                roomSignedArea += (pa.X * pb.Y - pb.X * pa.Y);
            }
            bool ccw = roomSignedArea >= 0.0;

            for (int i = 0; i < n; i++)
            {
                Point2d a = poly.GetPoint2dAt(i);
                Point2d b = poly.GetPoint2dAt((i + 1) % n);
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-6) continue;
                double tU = GetRoomEdgeThicknessM(state, rm, i) * unitsPerM;
                double prevTU = GetRoomEdgeThicknessM(state, rm, (i - 1 + n) % n) * unitsPerM;
                double nextTU = GetRoomEdgeThicknessM(state, rm, (i + 1) % n) * unitsPerM;
                double extStart = (snapMode == "clear_interior") ? prevTU : (prevTU * 0.5);
                double extEnd = (snapMode == "clear_interior") ? nextTU : (nextTU * 0.5);

                double ux = dx / len, uy = dy / len;
                double outNx = ccw ? uy : -uy;
                double outNy = ccw ? -ux : ux;
                double shiftOut = (snapMode == "clear_interior") ? (tU * 0.5) : 0.0;

                double bulge = poly.GetBulgeAt(i);
                Region segReg = null;
                if (Math.Abs(bulge) > 0.01)
                {
                    using (Polyline arcSeg = new Polyline())
                    {
                        arcSeg.AddVertexAt(0, a, bulge, 0.0, 0.0);
                        arcSeg.AddVertexAt(1, b, 0.0, 0.0, 0.0);
                        DBObjectCollection offA = null, offB = null;
                        try
                        {
                            double innerOff = (snapMode == "clear_interior") ? 0.0 : -tU * 0.5;
                            double outerOff = (snapMode == "clear_interior") ? tU : tU * 0.5;
                            if (Math.Abs(innerOff) > 1e-4) offA = arcSeg.GetOffsetCurves(ccw ? -innerOff : innerOff);
                            offB = arcSeg.GetOffsetCurves(ccw ? -outerOff : outerOff);
                            Curve cA = (offA != null && offA.Count > 0) ? (offA[0] as Curve) : arcSeg;
                            Curve cB = (offB != null && offB.Count > 0) ? (offB[0] as Curve) : null;
                            if (cA != null && cB != null)
                            {
                                Polyline band = new Polyline();
                                band.AddVertexAt(0, new Point2d(cA.StartPoint.X, cA.StartPoint.Y), bulge, 0.0, 0.0);
                                band.AddVertexAt(1, new Point2d(cA.EndPoint.X, cA.EndPoint.Y), 0.0, 0.0, 0.0);
                                band.AddVertexAt(2, new Point2d(cB.EndPoint.X, cB.EndPoint.Y), -bulge, 0.0, 0.0);
                                band.AddVertexAt(3, new Point2d(cB.StartPoint.X, cB.StartPoint.Y), 0.0, 0.0, 0.0);
                                band.Closed = true;
                                segReg = CreateSingleRegionFromCurve(band);
                                band.Dispose();
                            }
                        }
                        catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.CustomArcWall", ex); }
                        finally
                        {
                            DisposeCollection(offA);
                            DisposeCollection(offB);
                        }
                    }
                }
                if (segReg == null)
                {
                    double ang = Math.Atan2(dy, dx);
                    double alongShift = (extEnd - extStart) * 0.5;
                    double cx = (a.X + b.X) * 0.5 + ux * alongShift + outNx * shiftOut;
                    double cy = (a.Y + b.Y) * 0.5 + uy * alongShift + outNy * shiftOut;
                    segReg = BuildRectRegion(cx, cy, len + extStart + extEnd, tU, ang);
                }
                if (segReg == null) continue;
                if (acc == null) acc = segReg;
                else
                {
                    try { acc.BooleanOperation(BooleanOperationType.BoolUnite, segReg); }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.CustomWallUnite", ex); }
                    segReg.Dispose();
                }
            }
            if (acc != null && interiorReg != null)
            {
                using (Region cloneInt = interiorReg.Clone() as Region)
                {
                    if (cloneInt != null)
                    {
                        try { acc.BooleanOperation(BooleanOperationType.BoolSubtract, cloneInt); }
                        catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.CustomWallClearInt", ex); }
                    }
                }
            }
            return acc ?? BuildFallbackSegmentWallBand(poly, defaultThickU);
        }

        private static void ExplodeRegionToBoundaryCurves(Region reg, List<Curve> outCurves, int depth)
        {
            if (reg == null || depth > 4) return;
            DBObjectCollection exploded = new DBObjectCollection();
            try
            {
                reg.Explode(exploded);
                for (int i = 0; i < exploded.Count; i++)
                {
                    DBObject item = exploded[i];
                    if (item is Region)
                    {
                        Region sub = (Region)item;
                        ExplodeRegionToBoundaryCurves(sub, outCurves, depth + 1);
                        sub.Dispose();
                    }
                    else if (item is Curve)
                    {
                        outCurves.Add((Curve)item);
                    }
                    else if (item != null)
                    {
                        item.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("DynArch.ExplodeReg", ex);
            }
            finally
            {
                exploded.Dispose();
            }
        }

        // ==================== Geometry Snap & Annotation Helpers ====================

        private static double NormalizeAngleRad(double a)
        {
            while (a > Math.PI) a -= 2.0 * Math.PI;
            while (a <= -Math.PI) a += 2.0 * Math.PI;
            return a;
        }

        private static void SnapOpeningToRooms(
            DynArchState state,
            DynOpeningRecord op,
            List<Polyline> roomPolys,
            List<DynRoomRecord> activeRooms,
            double unitsPerM)
        {
            if (roomPolys.Count == 0) return;
            Point3d probe = new Point3d(op.X * unitsPerM, op.Y * unitsPerM, 0.0);
            double bestDist = double.MaxValue;
            int bestRoomIdx = 0;
            Point3d bestPt = probe;
            double bestParam = 0.0;

            for (int ri = 0; ri < roomPolys.Count; ri++)
            {
                Polyline pl = roomPolys[ri];
                try
                {
                    Point3d cp = pl.GetClosestPointTo(probe, false);
                    double d = probe.DistanceTo(cp);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestRoomIdx = ri;
                        bestPt = cp;
                        bestParam = pl.GetParameterAtPoint(cp);
                    }
                }
                catch (Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArch.ClosestPt", ex);
                }
            }

            Polyline hostPoly = roomPolys[bestRoomIdx];
            DynRoomRecord hostRoom = activeRooms[bestRoomIdx];
            int segCount = hostPoly.Closed ? hostPoly.NumberOfVertices : Math.Max(1, hostPoly.NumberOfVertices - 1);
            int segIdx = Math.Max(0, Math.Min(segCount - 1, (int)Math.Floor(bestParam)));
            if (bestParam >= segCount - 1e-6) segIdx = segCount - 1;

            // Enforce Auto-Jamb corner clearance on straight segments (or curved segments)
            double segStartParam = (double)segIdx;
            double segEndParam = (double)(segIdx + 1);
            double segStartDist = hostPoly.GetDistanceAtParameter(segStartParam);
            double segEndDist = hostPoly.GetDistanceAtParameter(segEndParam);
            double segLenU = Math.Max(0.01, segEndDist - segStartDist);
            double curDistAlong = hostPoly.GetDistanceAtParameter(bestParam) - segStartDist;
            double halfClearU = (op.WidthM * 0.5 + state.DefaultJambClearanceM) * unitsPerM;
            if (segLenU > halfClearU * 2.02)
            {
                if (curDistAlong < halfClearU) curDistAlong = halfClearU;
                else if (curDistAlong > segLenU - halfClearU) curDistAlong = segLenU - halfClearU;
            }
            else
            {
                curDistAlong = segLenU * 0.5;
            }

            Point3d snappedPt = bestPt;
            double snappedAngle = op.AngleRad;
            try
            {
                snappedPt = hostPoly.GetPointAtDist(segStartDist + curDistAlong);
                double pAt = hostPoly.GetParameterAtPoint(snappedPt);
                Vector3d deriv = hostPoly.GetFirstDerivative(pAt);
                if (deriv.Length > 1e-6)
                    snappedAngle = Math.Atan2(deriv.Y, deriv.X);
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("DynArch.Tangent", ex);
            }

            op.RoomId = hostRoom.RoomId;
            op.SegmentIndex = segIdx;
            op.StationRatio = segLenU > 1e-6 ? (curDistAlong / segLenU) : 0.5;
            op.X = snappedPt.X / unitsPerM;
            op.Y = snappedPt.Y / unitsPerM;
            op.AngleRad = NormalizeAngleRad(snappedAngle);
            if (!op.CustomThickness)
            {
                if (hostRoom.WallThicknessM > 0.05)
                    op.WallThicknessM = hostRoom.WallThicknessM;
                else
                    op.WallThicknessM = state.DefaultExtWallThicknessM;
            }
        }

        private static Point2d ComputePolygonCentroidM(List<Point2d> pts)
        {
            if (pts == null || pts.Count == 0) return new Point2d(0.0, 0.0);
            double area2 = 0.0;
            double cx = 0.0;
            double cy = 0.0;
            for (int i = 0; i < pts.Count; i++)
            {
                Point2d a = pts[i];
                Point2d b = pts[(i + 1) % pts.Count];
                double cross = a.X * b.Y - b.X * a.Y;
                area2 += cross;
                cx += (a.X + b.X) * cross;
                cy += (a.Y + b.Y) * cross;
            }
            if (Math.Abs(area2) > 1e-6)
                return new Point2d(cx / (3.0 * area2), cy / (3.0 * area2));

            double sx = 0.0, sy = 0.0;
            for (int i = 0; i < pts.Count; i++) { sx += pts[i].X; sy += pts[i].Y; }
            return new Point2d(sx / pts.Count, sy / pts.Count);
        }

        private static List<Point2d> TessellatePolylineM(Polyline pl, double unitsPerM)
        {
            List<Point2d> pts = new List<Point2d>();
            if (pl == null || pl.NumberOfVertices < 2) return pts;
            int n = pl.NumberOfVertices;
            int segCount = pl.Closed ? n : (n - 1);
            for (int i = 0; i < segCount; i++)
            {
                Point2d p0 = pl.GetPoint2dAt(i);
                pts.Add(new Point2d(p0.X / unitsPerM, p0.Y / unitsPerM));
                double bulge = pl.GetBulgeAt(i);
                if (Math.Abs(bulge) > 1e-4)
                {
                    double d0 = pl.GetDistanceAtParameter((double)i);
                    double d1 = pl.GetDistanceAtParameter((double)(i + 1));
                    int steps = 10;
                    for (int s = 1; s < steps; s++)
                    {
                        double ds = d0 + (d1 - d0) * ((double)s / steps);
                        Point3d mp = pl.GetPointAtDist(ds);
                        pts.Add(new Point2d(mp.X / unitsPerM, mp.Y / unitsPerM));
                    }
                }
            }
            return pts;
        }

        // ==================== Interactive Wall Editing, Magnetic Snap & Minimalist Dimension Helpers ====================

        private static void SweepEntitiesByRegApp(
            BlockTableRecord ms,
            Transaction tr,
            string regApp,
            string layerFilter,
            List<ObjectId> erasedIds)
        {
            if (ms == null || tr == null || string.IsNullOrEmpty(regApp)) return;
            foreach (ObjectId oid in ms)
            {
                if (oid.IsErased) continue;
                Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (!string.IsNullOrEmpty(layerFilter) && !string.Equals(ent.Layer ?? "", layerFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (ReadDynXData(ent, regApp) != null)
                {
                    try
                    {
                        ent.UpgradeOpen();
                        ent.Erase(true);
                        if (erasedIds != null) erasedIds.Add(oid);
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.SweepRegApp", ex); }
                }
            }
        }

        private static void SetLayerOffState(Database db, Transaction tr, string layerName, bool isOff)
        {
            if (db == null || tr == null || string.IsNullOrWhiteSpace(layerName)) return;
            try
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(layerName)) return;
                LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[layerName], OpenMode.ForWrite);
                if (db.Clayer != ltr.ObjectId)
                    ltr.IsOff = isOff;
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.LayerOff", ex); }
        }

        private static ObjectId EnsureMinimalDynDimStyle(Database db, Transaction tr, double unitsPerM)
        {
            const string styleName = "_AI_DYN_MIN_DIM";
            DimStyleTable dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
            if (dst.Has(styleName)) return dst[styleName];

            DimStyleTableRecord dstr = new DimStyleTableRecord();
            dstr.Name = styleName;
            dstr.Dimtxt = 0.11 * unitsPerM;
            dstr.Dimasz = 0.035 * unitsPerM;
            dstr.Dimexo = 0.03 * unitsPerM;
            dstr.Dimexe = 0.04 * unitsPerM;
            dstr.Dimgap = 0.03 * unitsPerM;
            dstr.Dimdli = 0.25 * unitsPerM;
            dstr.Dimdec = 2;
            dstr.Dimzin = 0;
            dstr.Dimtih = false;
            dstr.Dimtoh = false;
            dstr.Dimclrd = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 8);
            dstr.Dimclre = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 8);
            dstr.Dimclrt = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 252);
            dst.UpgradeOpen();
            ObjectId id = dst.Add(dstr);
            tr.AddNewlyCreatedDBObject(dstr, true);
            return id;
        }

        internal static void ComputeWallEdgeUnitNormalM(DynRoomRecord rm, int edgeIdx, out double ux, out double uy, out double nx, out double ny, out double segLenM, out bool isHorizAxis, out bool isVertAxis)
        {
            ux = 1.0; uy = 0.0; nx = 0.0; ny = 1.0; segLenM = 0.0; isHorizAxis = true; isVertAxis = false;
            if (rm == null || rm.Vertices.Count < 3) return;
            int n = rm.Vertices.Count;
            int idx = ((edgeIdx % n) + n) % n;
            DynVertex2d a = rm.Vertices[idx];
            DynVertex2d b = rm.Vertices[(idx + 1) % n];
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            segLenM = Math.Sqrt(dx * dx + dy * dy);
            if (segLenM < 1e-6) return;

            // Lock strictly orthogonal when edge is within ~10 degrees of X or Y
            if (Math.Abs(dy) <= segLenM * 0.175)
            {
                isHorizAxis = true;
                isVertAxis = false;
                ux = dx >= 0.0 ? 1.0 : -1.0;
                uy = 0.0;
                nx = 0.0;
                ny = 1.0;
                return;
            }
            if (Math.Abs(dx) <= segLenM * 0.175)
            {
                isHorizAxis = false;
                isVertAxis = true;
                ux = 0.0;
                uy = dy >= 0.0 ? 1.0 : -1.0;
                nx = 1.0;
                ny = 0.0;
                return;
            }
            isHorizAxis = false;
            isVertAxis = false;
            ux = dx / segLenM;
            uy = dy / segLenM;
            nx = -uy;
            ny = ux;
        }

        internal static bool FindClosestWallEdgeM(
            DynArchState state,
            Point2d ptM,
            out int bestRoomIdx,
            out int bestEdgeIdx,
            out double bestDistM,
            out double alongRatio)
        {
            bestRoomIdx = -1;
            bestEdgeIdx = -1;
            bestDistM = double.MaxValue;
            alongRatio = 0.5;
            if (state == null || state.Rooms.Count == 0) return false;

            for (int ri = 0; ri < state.Rooms.Count; ri++)
            {
                DynRoomRecord rm = state.Rooms[ri];
                if (rm == null || rm.Vertices.Count < 3) continue;
                int n = rm.Vertices.Count;
                for (int ei = 0; ei < n; ei++)
                {
                    DynVertex2d a = rm.Vertices[ei];
                    DynVertex2d b = rm.Vertices[(ei + 1) % n];
                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double len2 = dx * dx + dy * dy;
                    if (len2 < 1e-4) continue;
                    double t = ((ptM.X - a.X) * dx + (ptM.Y - a.Y) * dy) / len2;
                    double clamped = Math.Max(0.0, Math.Min(1.0, t));
                    double px = a.X + clamped * dx;
                    double py = a.Y + clamped * dy;
                    double d = Math.Sqrt((ptM.X - px) * (ptM.X - px) + (ptM.Y - py) * (ptM.Y - py));
                    if (d < bestDistM)
                    {
                        bestDistM = d;
                        bestRoomIdx = ri;
                        bestEdgeIdx = ei;
                        alongRatio = clamped;
                    }
                }
            }
            return bestRoomIdx >= 0 && bestEdgeIdx >= 0;
        }

        internal static List<int[]> FindSharedWallEdgesM(DynArchState state, int primaryRoomIdx, int primaryEdgeIdx)
        {
            List<int[]> result = new List<int[]>();
            if (state == null || primaryRoomIdx < 0 || primaryRoomIdx >= state.Rooms.Count) return result;
            result.Add(new int[] { primaryRoomIdx, primaryEdgeIdx });

            DynRoomRecord pRoom = state.Rooms[primaryRoomIdx];
            if (pRoom == null || pRoom.Vertices.Count < 3) return result;
            int pn = pRoom.Vertices.Count;
            int pe = ((primaryEdgeIdx % pn) + pn) % pn;
            DynVertex2d pa = pRoom.Vertices[pe];
            DynVertex2d pb = pRoom.Vertices[(pe + 1) % pn];
            double pThick = pRoom.WallThicknessM > 0.05 ? pRoom.WallThicknessM : state.DefaultExtWallThicknessM;
            double ux, uy, nx, ny, pLen;
            bool pHoriz, pVert;
            ComputeWallEdgeUnitNormalM(pRoom, pe, out ux, out uy, out nx, out ny, out pLen, out pHoriz, out pVert);
            if (!pHoriz && !pVert) return result;

            double pCoord = pHoriz ? ((pa.Y + pb.Y) * 0.5) : ((pa.X + pb.X) * 0.5);
            double pMin = pHoriz ? Math.Min(pa.X, pb.X) : Math.Min(pa.Y, pb.Y);
            double pMax = pHoriz ? Math.Max(pa.X, pb.X) : Math.Max(pa.Y, pb.Y);
            double coordTol = Math.Max(0.06, pThick * 0.45);

            for (int ri = 0; ri < state.Rooms.Count; ri++)
            {
                if (ri == primaryRoomIdx) continue;
                DynRoomRecord r = state.Rooms[ri];
                if (r == null || r.Vertices.Count < 3) continue;
                int rn = r.Vertices.Count;
                for (int ei = 0; ei < rn; ei++)
                {
                    DynVertex2d a = r.Vertices[ei];
                    DynVertex2d b = r.Vertices[(ei + 1) % rn];
                    double rux, ruy, rnx, rny, rLen;
                    bool rHoriz, rVert;
                    ComputeWallEdgeUnitNormalM(r, ei, out rux, out ruy, out rnx, out rny, out rLen, out rHoriz, out rVert);
                    if (pHoriz != rHoriz || pVert != rVert) continue;

                    double rCoord = rHoriz ? ((a.Y + b.Y) * 0.5) : ((a.X + b.X) * 0.5);
                    if (Math.Abs(rCoord - pCoord) > coordTol) continue;

                    double rMin = rHoriz ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
                    double rMax = rHoriz ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
                    double ov = Math.Min(pMax, rMax) - Math.Max(pMin, rMin);
                    if (ov >= 0.20)
                    {
                        result.Add(new int[] { ri, ei });
                    }
                }
            }
            return result;
        }

        internal static bool FindWallMagneticSnapCoordinateM(
            DynArchState state,
            HashSet<int> excludedRoomIndices,
            bool isHorizWall,
            double candidateCoordM,
            double spanMinM,
            double spanMaxM,
            double snapTolM,
            out double snappedCoordM,
            out string matchedRoomName)
        {
            snappedCoordM = candidateCoordM;
            matchedRoomName = "";
            if (state == null || state.Rooms.Count == 0) return false;
            double bestDiff = snapTolM;
            bool found = false;

            for (int ri = 0; ri < state.Rooms.Count; ri++)
            {
                if (excludedRoomIndices != null && excludedRoomIndices.Contains(ri)) continue;
                DynRoomRecord rm = state.Rooms[ri];
                if (rm == null || rm.Vertices.Count < 3) continue;
                int n = rm.Vertices.Count;
                for (int ei = 0; ei < n; ei++)
                {
                    DynVertex2d a = rm.Vertices[ei];
                    DynVertex2d b = rm.Vertices[(ei + 1) % n];
                    double ux, uy, nx, ny, segLen;
                    bool eh, ev;
                    ComputeWallEdgeUnitNormalM(rm, ei, out ux, out uy, out nx, out ny, out segLen, out eh, out ev);
                    if (eh != isHorizWall) continue;
                    double targetCoord = isHorizWall ? ((a.Y + b.Y) * 0.5) : ((a.X + b.X) * 0.5);
                    double diff = Math.Abs(targetCoord - candidateCoordM);
                    if (diff <= bestDiff)
                    {
                        double eMin = isHorizWall ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
                        double eMax = isHorizWall ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
                        if (Math.Min(spanMaxM, eMax) >= Math.Max(spanMinM, eMin) - 0.50)
                        {
                            bestDiff = diff;
                            snappedCoordM = targetCoord;
                            matchedRoomName = rm.Name ?? rm.RoomId;
                            found = true;
                        }
                    }
                }
            }
            return found;
        }

        private static void TranslateHostedOpeningsForEdgeM(
            DynArchState state,
            string roomId,
            double origX0,
            double origY0,
            double origX1,
            double origY1,
            double dxM,
            double dyM)
        {
            if (state == null || state.Openings.Count == 0) return;
            double segDx = origX1 - origX0;
            double segDy = origY1 - origY0;
            double len2 = segDx * segDx + segDy * segDy;
            if (len2 < 1e-5) return;

            for (int oi = 0; oi < state.Openings.Count; oi++)
            {
                DynOpeningRecord op = state.Openings[oi];
                if (op == null) continue;
                double t = ((op.X - origX0) * segDx + (op.Y - origY0) * segDy) / len2;
                if (t < -0.05 || t > 1.05) continue;
                double cx = origX0 + t * segDx;
                double cy = origY0 + t * segDy;
                double d = Math.Sqrt((op.X - cx) * (op.X - cx) + (op.Y - cy) * (op.Y - cy));
                if (d <= 0.35 || string.Equals(op.RoomId, roomId, StringComparison.OrdinalIgnoreCase) && d <= 0.45)
                {
                    op.X += dxM;
                    op.Y += dyM;
                }
            }
        }

        private static double ComputeSignedAreaM(List<DynVertex2d> verts)
        {
            if (verts == null || verts.Count < 3) return 0.0;
            double a = 0.0;
            for (int i = 0; i < verts.Count; i++)
            {
                DynVertex2d p0 = verts[i];
                DynVertex2d p1 = verts[(i + 1) % verts.Count];
                a += (p0.X * p1.Y - p1.X * p0.Y);
            }
            return 0.5 * a;
        }

        internal static bool MoveWholeRoomWithMagneticSnapM(
            Database db,
            DynArchState state,
            int rIdx,
            double dxM,
            double dyM,
            double unitsPerM,
            double snapTolM = 0.04)
        {
            if (state == null || rIdx < 0 || rIdx >= state.Rooms.Count) return false;
            if (Math.Sqrt(dxM * dxM + dyM * dyM) < 0.008) return false;
            DynRoomRecord rm = state.Rooms[rIdx];
            if (rm == null || rm.Vertices.Count < 3) return false;

            HashSet<int> excl = new HashSet<int> { rIdx };
            double snapAdjX = 0.0, snapAdjY = 0.0;
            if (snapTolM > 1e-4)
            {
                bool snappedX = false, snappedY = false;
                for (int ei = 0; ei < rm.Vertices.Count; ei++)
                {
                    DynVertex2d a = rm.Vertices[ei];
                    DynVertex2d b = rm.Vertices[(ei + 1) % rm.Vertices.Count];
                    double ux, uy, nx, ny, segLen;
                    bool isH, isV;
                    ComputeWallEdgeUnitNormalM(rm, ei, out ux, out uy, out nx, out ny, out segLen, out isH, out isV);
                    if (isH && !snappedY)
                    {
                        double candY = ((a.Y + b.Y) * 0.5) + dyM;
                        double sy;
                        string sName;
                        if (FindWallMagneticSnapCoordinateM(state, excl, true, candY, Math.Min(a.X, b.X) + dxM, Math.Max(a.X, b.X) + dxM, snapTolM, out sy, out sName))
                        {
                            snapAdjY = sy - candY;
                            snappedY = true;
                        }
                    }
                    else if (isV && !snappedX)
                    {
                        double candX = ((a.X + b.X) * 0.5) + dxM;
                        double sx;
                        string sName;
                        if (FindWallMagneticSnapCoordinateM(state, excl, false, candX, Math.Min(a.Y, b.Y) + dyM, Math.Max(a.Y, b.Y) + dyM, snapTolM, out sx, out sName))
                        {
                            snapAdjX = sx - candX;
                            snappedX = true;
                        }
                    }
                }
            }

            double finalDx = dxM + snapAdjX;
            double finalDy = dyM + snapAdjY;
            for (int oi = 0; oi < state.Openings.Count; oi++)
            {
                if (string.Equals(state.Openings[oi].RoomId, rm.RoomId, StringComparison.OrdinalIgnoreCase))
                {
                    state.Openings[oi].X += finalDx;
                    state.Openings[oi].Y += finalDy;
                }
            }
            for (int vi = 0; vi < rm.Vertices.Count; vi++)
            {
                rm.Vertices[vi].X += finalDx;
                rm.Vertices[vi].Y += finalDy;
            }
            UpdateRoomControlPolyVertices(db, rm, unitsPerM);
            return true;
        }

        private static bool RotateRoomAroundOriginM(
            Database db,
            DynArchState state,
            int rIdx,
            double origCx,
            double origCy,
            double dstCx,
            double dstCy,
            double dThetaRad,
            double unitsPerM)
        {
            if (state == null || rIdx < 0 || rIdx >= state.Rooms.Count) return false;
            DynRoomRecord rm = state.Rooms[rIdx];
            if (rm == null || rm.Vertices.Count < 3) return false;
            double ca = Math.Cos(dThetaRad);
            double sa = Math.Sin(dThetaRad);
            for (int vi = 0; vi < rm.Vertices.Count; vi++)
            {
                double dx = rm.Vertices[vi].X - origCx;
                double dy = rm.Vertices[vi].Y - origCy;
                rm.Vertices[vi].X = dx * ca - dy * sa + dstCx;
                rm.Vertices[vi].Y = dx * sa + dy * ca + dstCy;
            }
            for (int oi = 0; oi < state.Openings.Count; oi++)
            {
                DynOpeningRecord op = state.Openings[oi];
                if (string.Equals(op.RoomId, rm.RoomId, StringComparison.OrdinalIgnoreCase))
                {
                    double dx = op.X - origCx;
                    double dy = op.Y - origCy;
                    op.X = dx * ca - dy * sa + dstCx;
                    op.Y = dx * sa + dy * ca + dstCy;
                    op.AngleRad = NormalizeAngleRad(op.AngleRad + dThetaRad);
                }
            }
            UpdateRoomControlPolyVertices(db, rm, unitsPerM);
            return true;
        }

        private static bool IsEdgeInMoveBatch(List<int[]> batch, int ri, int ei)
        {
            if (batch == null) return false;
            for (int i = 0; i < batch.Count; i++)
            {
                if (batch[i][0] == ri && batch[i][1] == ei) return true;
            }
            return false;
        }

        internal static bool ShiftWallEdgesOrthogonalM(
            Database db,
            DynArchState state,
            List<int[]> edgesToMove,
            double dxM,
            double dyM,
            double unitsPerM)
        {
            if (state == null || edgesToMove == null || edgesToMove.Count == 0) return false;
            List<double[]> segSnapshots = new List<double[]>();
            List<string> segRoomIds = new List<string>();
            HashSet<int> touchedRooms = new HashSet<int>();
            int activeRoomNewEdgeIdx = -1;
            string activeRoomIdTrack = state.ActiveDimRoomId;

            double deltaMag = Math.Sqrt(dxM * dxM + dyM * dyM);
            if (deltaMag < 1e-6) return false;

            // Group moves by room so collinear neighbor checks remain consistent
            Dictionary<int, List<int>> edgesByRoom = new Dictionary<int, List<int>>();
            for (int k = 0; k < edgesToMove.Count; k++)
            {
                int ri = edgesToMove[k][0];
                int ei = edgesToMove[k][1];
                if (ri < 0 || ri >= state.Rooms.Count) continue;
                List<int> list;
                if (!edgesByRoom.TryGetValue(ri, out list))
                {
                    list = new List<int>();
                    edgesByRoom[ri] = list;
                }
                if (!list.Contains(ei)) list.Add(ei);
            }

            foreach (KeyValuePair<int, List<int>> kv in edgesByRoom)
            {
                int ri = kv.Key;
                DynRoomRecord rm = state.Rooms[ri];
                if (rm == null || rm.Vertices.Count < 3) continue;
                EnsureRoomEdgeThicknessCount(rm);
                int n = rm.Vertices.Count;

                // Snapshot vertices so an inverted/collapsed drag (< 0.35m) safely rolls back
                List<DynVertex2d> backupVerts = new List<DynVertex2d>(n);
                for (int bi = 0; bi < n; bi++)
                    backupVerts.Add(new DynVertex2d { X = rm.Vertices[bi].X, Y = rm.Vertices[bi].Y, Bulge = rm.Vertices[bi].Bulge });
                List<double> backupThicks = new List<double>(rm.EdgeThicknessesM);
                double origSign = Math.Sign(ComputeSignedAreaM(backupVerts));

                // Single-edge collinear auto-extrusion (makes Add Point -> Drag form crisp U/L steps!)
                if (kv.Value.Count == 1)
                {
                    int ei = ((kv.Value[0] % n) + n) % n;
                    int v0 = ei;
                    int v1 = (ei + 1) % n;
                    int vPrev = (v0 - 1 + n) % n;
                    int vNext = (v1 + 1) % n;
                    int prevEdge = vPrev;
                    int nextEdge = v1;

                    DynVertex2d oldV0 = rm.Vertices[v0];
                    DynVertex2d oldV1 = rm.Vertices[v1];
                    segSnapshots.Add(new double[] { oldV0.X, oldV0.Y, oldV1.X, oldV1.Y });
                    segRoomIds.Add(rm.RoomId);

                    double edx = oldV1.X - oldV0.X, edy = oldV1.Y - oldV0.Y;
                    double elen = Math.Sqrt(edx * edx + edy * edy);
                    double ux = elen > 1e-5 ? edx / elen : 1.0, uy = elen > 1e-5 ? edy / elen : 0.0;
                    double perpDot = Math.Abs((dxM / deltaMag) * ux + (dyM / deltaMag) * uy);

                    bool extrudePrev = false;
                    bool extrudeNext = false;
                    if (perpDot < 0.25 && elen >= 0.05)
                    {
                        DynVertex2d pv = rm.Vertices[vPrev];
                        double pdx = oldV0.X - pv.X, pdy = oldV0.Y - pv.Y;
                        double plen = Math.Sqrt(pdx * pdx + pdy * pdy);
                        if (plen >= 0.05 && Math.Abs((pdx / plen) * uy - (pdy / plen) * ux) < 0.12 &&
                            !IsEdgeInMoveBatch(edgesToMove, ri, prevEdge))
                            extrudePrev = true;

                        DynVertex2d nv = rm.Vertices[vNext];
                        double ndx = nv.X - oldV1.X, ndy = nv.Y - oldV1.Y;
                        double nlen = Math.Sqrt(ndx * ndx + ndy * ndy);
                        if (nlen >= 0.05 && Math.Abs((ndx / nlen) * uy - (ndy / nlen) * ux) < 0.12 &&
                            !IsEdgeInMoveBatch(edgesToMove, ri, nextEdge))
                            extrudeNext = true;
                    }

                    if (extrudePrev || extrudeNext)
                    {
                        double edgeThick = rm.EdgeThicknessesM[ei];
                        double prevThick = rm.EdgeThicknessesM[prevEdge];
                        double nextThick = rm.EdgeThicknessesM[nextEdge];
                        List<DynVertex2d> newVerts = new List<DynVertex2d>();
                        List<double> newThicks = new List<double>();
                        int trackedIdx = ei;

                        for (int i = 0; i < n; i++)
                        {
                            if (i == v0)
                            {
                                if (extrudePrev)
                                {
                                    newVerts.Add(new DynVertex2d { X = oldV0.X, Y = oldV0.Y, Bulge = 0.0 });
                                    newThicks.Add(edgeThick);
                                }
                                trackedIdx = newVerts.Count;
                                newVerts.Add(new DynVertex2d { X = oldV0.X + dxM, Y = oldV0.Y + dyM, Bulge = oldV0.Bulge });
                                newThicks.Add(edgeThick);
                            }
                            else if (i == v1)
                            {
                                newVerts.Add(new DynVertex2d { X = oldV1.X + dxM, Y = oldV1.Y + dyM, Bulge = 0.0 });
                                newThicks.Add(extrudeNext ? edgeThick : nextThick);
                                if (extrudeNext)
                                {
                                    newVerts.Add(new DynVertex2d { X = oldV1.X, Y = oldV1.Y, Bulge = oldV1.Bulge });
                                    newThicks.Add(nextThick);
                                }
                            }
                            else
                            {
                                newVerts.Add(rm.Vertices[i]);
                                newThicks.Add(rm.EdgeThicknessesM[i]);
                            }
                        }

                        rm.Vertices = newVerts;
                        rm.EdgeThicknessesM = newThicks;
                        double areaPost = ComputeSignedAreaM(rm.Vertices);
                        double bx0, by0, bx1, by1;
                        ComputeRoomBoundsM(rm, out bx0, out by0, out bx1, out by1);
                        if (Math.Abs(areaPost) < 0.12 || (origSign != 0.0 && Math.Sign(areaPost) != origSign) || (bx1 - bx0) < 0.35 || (by1 - by0) < 0.35)
                        {
                            rm.Vertices = backupVerts;
                            rm.EdgeThicknessesM = backupThicks;
                            continue;
                        }
                        if (string.Equals(rm.RoomId, activeRoomIdTrack, StringComparison.OrdinalIgnoreCase))
                            activeRoomNewEdgeIdx = trackedIdx;
                        touchedRooms.Add(ri);
                        continue;
                    }
                }

                // Standard rigid edge(s) shift (adjacent edges are already perpendicular)
                HashSet<int> movedVerts = new HashSet<int>();
                for (int k = 0; k < kv.Value.Count; k++)
                {
                    int ei = ((kv.Value[k] % n) + n) % n;
                    int v0 = ei;
                    int v1 = (v0 + 1) % n;
                    segSnapshots.Add(new double[] { rm.Vertices[v0].X, rm.Vertices[v0].Y, rm.Vertices[v1].X, rm.Vertices[v1].Y });
                    segRoomIds.Add(rm.RoomId);

                    if (!movedVerts.Contains(v0))
                    {
                        movedVerts.Add(v0);
                        rm.Vertices[v0].X += dxM;
                        rm.Vertices[v0].Y += dyM;
                    }
                    if (!movedVerts.Contains(v1))
                    {
                        movedVerts.Add(v1);
                        rm.Vertices[v1].X += dxM;
                        rm.Vertices[v1].Y += dyM;
                    }
                }
                double stdArea = ComputeSignedAreaM(rm.Vertices);
                double sbx0, sby0, sbx1, sby1;
                ComputeRoomBoundsM(rm, out sbx0, out sby0, out sbx1, out sby1);
                if (Math.Abs(stdArea) < 0.12 || (origSign != 0.0 && Math.Sign(stdArea) != origSign) || (sbx1 - sbx0) < 0.35 || (sby1 - sby0) < 0.35)
                {
                    rm.Vertices = backupVerts;
                    rm.EdgeThicknessesM = backupThicks;
                    continue;
                }
                touchedRooms.Add(ri);
            }

            // Translate openings hosted on moved walls BEFORE SnapOpeningToRooms runs
            for (int s = 0; s < segSnapshots.Count; s++)
            {
                double[] snap = segSnapshots[s];
                TranslateHostedOpeningsForEdgeM(state, segRoomIds[s], snap[0], snap[1], snap[2], snap[3], dxM, dyM);
            }

            foreach (int ri in touchedRooms)
            {
                UpdateRoomControlPolyVertices(db, state.Rooms[ri], unitsPerM);
            }
            if (activeRoomNewEdgeIdx >= 0) state.ActiveDimEdgeIdx = activeRoomNewEdgeIdx;
            return touchedRooms.Count > 0;
        }

        internal static bool InsertWallPointM(
            Database db,
            DynArchState state,
            int roomIdx,
            int edgeIdx,
            double fraction,
            double unitsPerM)
        {
            if (state == null || roomIdx < 0 || roomIdx >= state.Rooms.Count) return false;
            DynRoomRecord rm = state.Rooms[roomIdx];
            if (rm == null || rm.Vertices.Count < 3) return false;
            EnsureRoomEdgeThicknessCount(rm);
            int n = rm.Vertices.Count;
            int idx = ((edgeIdx % n) + n) % n;
            DynVertex2d a = rm.Vertices[idx];
            DynVertex2d b = rm.Vertices[(idx + 1) % n];

            double frac = Math.Max(0.08, Math.Min(0.92, fraction));
            double px = a.X + (b.X - a.X) * frac;
            double py = a.Y + (b.Y - a.Y) * frac;
            a.Bulge = 0.0;
            rm.Vertices.Insert(idx + 1, new DynVertex2d { X = px, Y = py, Bulge = 0.0 });
            rm.EdgeThicknessesM.Insert(idx + 1, rm.EdgeThicknessesM[idx]);

            UpdateRoomControlPolyVertices(db, rm, unitsPerM);
            state.ActiveDimRoomId = rm.RoomId;
            state.ActiveDimEdgeIdx = idx;
            return true;
        }

        internal static bool RemoveWallPointM(
            Database db,
            DynArchState state,
            int roomIdx,
            int vertexIdx,
            double unitsPerM)
        {
            if (state == null || roomIdx < 0 || roomIdx >= state.Rooms.Count) return false;
            DynRoomRecord rm = state.Rooms[roomIdx];
            if (rm == null || rm.Vertices.Count <= 3) return false;
            EnsureRoomEdgeThicknessCount(rm);
            int n = rm.Vertices.Count;
            int vIdx = ((vertexIdx % n) + n) % n;
            rm.Vertices.RemoveAt(vIdx);
            rm.EdgeThicknessesM.RemoveAt(vIdx);

            UpdateRoomControlPolyVertices(db, rm, unitsPerM);
            state.ActiveDimRoomId = rm.RoomId;
            state.ActiveDimEdgeIdx = Math.Max(0, Math.Min(rm.Vertices.Count - 1, vIdx - 1));
            return true;
        }

        internal static bool SplitWallSegmentForLStepM(
            Database db,
            DynArchState state,
            int roomIdx,
            int edgeIdx,
            double splitFraction,
            bool moveSecondHalf,
            double stepDxM,
            double stepDyM,
            double unitsPerM)
        {
            if (state == null || roomIdx < 0 || roomIdx >= state.Rooms.Count) return false;
            DynRoomRecord rm = state.Rooms[roomIdx];
            if (rm == null || rm.Vertices.Count < 3) return false;
            int n = rm.Vertices.Count;
            int idx = ((edgeIdx % n) + n) % n;
            DynVertex2d a = rm.Vertices[idx];
            DynVertex2d b = rm.Vertices[(idx + 1) % n];

            double frac = Math.Max(0.12, Math.Min(0.88, splitFraction));
            double sx = a.X + (b.X - a.X) * frac;
            double sy = a.Y + (b.Y - a.Y) * frac;
            a.Bulge = 0.0;

            if (moveSecondHalf)
            {
                DynVertex2d pSplit = new DynVertex2d { X = sx, Y = sy, Bulge = 0.0 };
                DynVertex2d pStep = new DynVertex2d { X = sx + stepDxM, Y = sy + stepDyM, Bulge = 0.0 };
                b.X += stepDxM;
                b.Y += stepDyM;
                rm.Vertices.InsertRange(idx + 1, new DynVertex2d[] { pSplit, pStep });
            }
            else
            {
                DynVertex2d pStep = new DynVertex2d { X = sx + stepDxM, Y = sy + stepDyM, Bulge = 0.0 };
                DynVertex2d pSplit = new DynVertex2d { X = sx, Y = sy, Bulge = 0.0 };
                a.X += stepDxM;
                a.Y += stepDyM;
                rm.Vertices.InsertRange(idx + 1, new DynVertex2d[] { pStep, pSplit });
            }

            UpdateRoomControlPolyVertices(db, rm, unitsPerM);
            state.ActiveDimRoomId = rm.RoomId;
            state.ActiveDimEdgeIdx = idx + 1;
            return true;
        }

        internal static double GetDynWallUnitsPerM(Database db)
        {
            return GetDynUnitsPerM(db);
        }

        internal static bool TryParseDynWallPayload(Entity ent, out double ox0, out double oy0, out double ox1, out double oy1)
        {
            ox0 = 0.0; oy0 = 0.0; ox1 = 0.0; oy1 = 0.0;
            if (ent == null) return false;
            string payload = ReadDynXData(ent, DynWallRegApp);
            if (string.IsNullOrEmpty(payload) || !payload.StartsWith("v1|", StringComparison.Ordinal))
                return false;
            string[] parts = payload.Split('|');
            if (parts.Length < 5) return false;
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ox0)) return false;
            if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out oy0)) return false;
            if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out ox1)) return false;
            if (!double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out oy1)) return false;
            return true;
        }

        private static bool FindClosestPerpendicularWallEdgeM(
            DynArchState state,
            Point2d ptM,
            bool moveIsHorizontal,
            double maxDistM,
            out int bestRoomIdx,
            out int bestEdgeIdx)
        {
            bestRoomIdx = -1;
            bestEdgeIdx = -1;
            double bestDist = maxDistM;
            for (int ri = 0; ri < state.Rooms.Count; ri++)
            {
                DynRoomRecord rm = state.Rooms[ri];
                if (rm == null || rm.Vertices.Count < 3) continue;
                int n = rm.Vertices.Count;
                for (int ei = 0; ei < n; ei++)
                {
                    double ux, uy, nx, ny, segLen;
                    bool isH, isV;
                    ComputeWallEdgeUnitNormalM(rm, ei, out ux, out uy, out nx, out ny, out segLen, out isH, out isV);
                    if (moveIsHorizontal && !isV) continue;
                    if (!moveIsHorizontal && !isH) continue;
                    DynVertex2d a = rm.Vertices[ei];
                    DynVertex2d b = rm.Vertices[(ei + 1) % n];
                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double len2 = dx * dx + dy * dy;
                    if (len2 < 1e-4) continue;
                    double t = Math.Max(0.0, Math.Min(1.0, ((ptM.X - a.X) * dx + (ptM.Y - a.Y) * dy) / len2));
                    double px = a.X + t * dx;
                    double py = a.Y + t * dy;
                    double d = Math.Sqrt((ptM.X - px) * (ptM.X - px) + (ptM.Y - py) * (ptM.Y - py));
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestRoomIdx = ri;
                        bestEdgeIdx = ei;
                    }
                }
            }
            return bestRoomIdx >= 0 && bestEdgeIdx >= 0;
        }

        private static bool TryApplyDirectWallLineEditsFromDwg(
            Database db,
            Transaction tr,
            BlockTableRecord ms,
            DynArchState state,
            double unitsPerM)
        {
            if (db == null || tr == null || ms == null || state == null || state.Rooms.Count == 0)
                return false;

            bool anyApplied = false;
            HashSet<int> roomsMovedViaLabel = new HashSet<int>();

            // 0A. Detect whole-room rigid ROTATE (+ translation) performed via native AutoCAD ROTATE on A-WALLS
            Dictionary<int, List<double[]>> rotSamplesByRoom = new Dictionary<int, List<double[]>>();
            double maxRotMatchDist = Math.Max(0.35, state.DefaultExtWallThicknessM * 1.5);
            foreach (ObjectId oid in ms)
            {
                if (oid.IsErased) continue;
                Line ln = tr.GetObject(oid, OpenMode.ForRead, false) as Line;
                if (ln == null || ln.IsErased) continue;
                if (!string.Equals(ln.Layer ?? "", DynWallLayer, StringComparison.OrdinalIgnoreCase)) continue;
                double ox0, oy0, ox1, oy1;
                if (!TryParseDynWallPayload(ln, out ox0, out oy0, out ox1, out oy1)) continue;
                double cx0 = ln.StartPoint.X / unitsPerM, cy0 = ln.StartPoint.Y / unitsPerM;
                double cx1 = ln.EndPoint.X / unitsPerM, cy1 = ln.EndPoint.Y / unitsPerM;
                double oLen = Math.Sqrt((ox1 - ox0) * (ox1 - ox0) + (oy1 - oy0) * (oy1 - oy0));
                double cLen = Math.Sqrt((cx1 - cx0) * (cx1 - cx0) + (cy1 - cy0) * (cy1 - cy0));
                if (oLen < 0.20 || Math.Abs(cLen - oLen) > 0.08) continue;
                double dAng = NormalizeAngleRad(Math.Atan2(cy1 - cy0, cx1 - cx0) - Math.Atan2(oy1 - oy0, ox1 - ox0));
                if (Math.Abs(dAng) < 0.03) continue;

                int rIdx, eIdx;
                double distM, ratio;
                double omx = (ox0 + ox1) * 0.5, omy = (oy0 + oy1) * 0.5;
                if (!FindClosestWallEdgeM(state, new Point2d(omx, omy), out rIdx, out eIdx, out distM, out ratio) || distM > maxRotMatchDist)
                    continue;
                List<double[]> list;
                if (!rotSamplesByRoom.TryGetValue(rIdx, out list))
                {
                    list = new List<double[]>();
                    rotSamplesByRoom[rIdx] = list;
                }
                list.Add(new double[] { omx, omy, (cx0 + cx1) * 0.5, (cy0 + cy1) * 0.5, dAng });
            }
            foreach (KeyValuePair<int, List<double[]>> kvRot in rotSamplesByRoom)
            {
                List<double[]> samples = kvRot.Value;
                if (samples.Count < 2) continue;
                double refAng = samples[0][4];
                bool angleConsistent = true;
                double sumOx = 0.0, sumOy = 0.0, sumCx = 0.0, sumCy = 0.0, sumAng = 0.0;
                for (int si = 0; si < samples.Count; si++)
                {
                    double diff = Math.Abs(NormalizeAngleRad(samples[si][4] - refAng));
                    if (diff > 0.06) { angleConsistent = false; break; }
                    sumOx += samples[si][0];
                    sumOy += samples[si][1];
                    sumCx += samples[si][2];
                    sumCy += samples[si][3];
                    sumAng += samples[si][4];
                }
                if (!angleConsistent) continue;
                int nCnt = samples.Count;
                if (RotateRoomAroundOriginM(db, state, kvRot.Key, sumOx / nCnt, sumOy / nCnt, sumCx / nCnt, sumCy / nCnt, sumAng / nCnt, unitsPerM))
                {
                    roomsMovedViaLabel.Add(kvRot.Key);
                    anyApplied = true;
                }
            }

            // 0B. Check if user dragged any room's center label (MText) to MOVE the entire room!
            foreach (ObjectId oid in ms)
            {
                if (oid.IsErased) continue;
                MText mt = tr.GetObject(oid, OpenMode.ForRead, false) as MText;
                if (mt == null || mt.IsErased) continue;
                string lblData = ReadDynXData(mt, DynRoomRegApp);
                if (string.IsNullOrEmpty(lblData) || !lblData.StartsWith("LBL|", StringComparison.Ordinal))
                    continue;
                string[] parts = lblData.Split('|');
                if (parts.Length < 4) continue;
                double oxM, oyM;
                if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out oxM)) continue;
                if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out oyM)) continue;
                double dxM = (mt.Location.X / unitsPerM) - oxM;
                double dyM = (mt.Location.Y / unitsPerM) - oyM;
                if (Math.Sqrt(dxM * dxM + dyM * dyM) < 0.02) continue;

                for (int ri = 0; ri < state.Rooms.Count; ri++)
                {
                    if (roomsMovedViaLabel.Contains(ri)) continue;
                    if (string.Equals(state.Rooms[ri].RoomId, parts[1], StringComparison.OrdinalIgnoreCase))
                    {
                        if (MoveWholeRoomWithMagneticSnapM(db, state, ri, dxM, dyM, unitsPerM, 0.04))
                        {
                            roomsMovedViaLabel.Add(ri);
                            anyApplied = true;
                        }
                        break;
                    }
                }
            }

            // Collect all moved A-WALLS line deltas deduplicated per (roomIdx, edgeIdx)
            double maxMatchDist = Math.Max(0.35, state.DefaultExtWallThicknessM * 1.5);
            Dictionary<int, Dictionary<int, List<double[]>>> wallMovesByRoom = new Dictionary<int, Dictionary<int, List<double[]>>>();
            List<int[]> endpointEdits = new List<int[]>();
            List<double[]> endpointDeltas = new List<double[]>();

            foreach (ObjectId oid in ms)
            {
                if (oid.IsErased) continue;
                Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (!string.Equals(ent.Layer ?? "", DynWallLayer, StringComparison.OrdinalIgnoreCase)) continue;
                Line ln = ent as Line;
                if (ln == null) continue;
                double ox0, oy0, ox1, oy1;
                if (!TryParseDynWallPayload(ln, out ox0, out oy0, out ox1, out oy1)) continue;

                double cx0 = ln.StartPoint.X / unitsPerM, cy0 = ln.StartPoint.Y / unitsPerM;
                double cx1 = ln.EndPoint.X / unitsPerM, cy1 = ln.EndPoint.Y / unitsPerM;
                double dsx = cx0 - ox0, dsy = cy0 - oy0;
                double dex = cx1 - ox1, dey = cy1 - oy1;
                double ds = Math.Sqrt(dsx * dsx + dsy * dsy);
                double de = Math.Sqrt(dex * dex + dey * dey);

                // Case A: Single-endpoint stretch (corner/endpoint grip dragged along wall axis)
                if ((ds < 0.012 && de >= 0.012) || (de < 0.012 && ds >= 0.012))
                {
                    bool endMoved = de >= ds;
                    double edx = endMoved ? dex : dsx;
                    double edy = endMoved ? dey : dsy;
                    bool moveHoriz = Math.Abs(edx) >= Math.Abs(edy);
                    double shiftDx = moveHoriz ? edx : 0.0;
                    double shiftDy = moveHoriz ? 0.0 : edy;
                    if (Math.Sqrt(shiftDx * shiftDx + shiftDy * shiftDy) >= 0.012)
                    {
                        Point2d cornerOrig = endMoved ? new Point2d(ox1, oy1) : new Point2d(ox0, oy0);
                        int prIdx, peIdx;
                        if (FindClosestPerpendicularWallEdgeM(state, cornerOrig, moveHoriz, maxMatchDist, out prIdx, out peIdx) &&
                            !roomsMovedViaLabel.Contains(prIdx))
                        {
                            endpointEdits.Add(new int[] { prIdx, peIdx });
                            endpointDeltas.Add(new double[] { shiftDx, shiftDy, moveHoriz ? 1.0 : 0.0 });
                        }
                    }
                    continue;
                }

                // Case B: Full wall parallel shift OR part of whole-room MOVE
                double omx = (ox0 + ox1) * 0.5, omy = (oy0 + oy1) * 0.5;
                double cmx = (cx0 + cx1) * 0.5, cmy = (cy0 + cy1) * 0.5;
                double rawDx = cmx - omx, rawDy = cmy - omy;
                if (Math.Sqrt(rawDx * rawDx + rawDy * rawDy) < 0.008) continue;

                int rIdx, eIdx;
                double distM, ratio;
                if (!FindClosestWallEdgeM(state, new Point2d(omx, omy), out rIdx, out eIdx, out distM, out ratio))
                    continue;
                if (distM > maxMatchDist || roomsMovedViaLabel.Contains(rIdx)) continue;

                Dictionary<int, List<double[]>> perEdge;
                if (!wallMovesByRoom.TryGetValue(rIdx, out perEdge))
                {
                    perEdge = new Dictionary<int, List<double[]>>();
                    wallMovesByRoom[rIdx] = perEdge;
                }
                List<double[]> samples;
                if (!perEdge.TryGetValue(eIdx, out samples))
                {
                    samples = new List<double[]>();
                    perEdge[eIdx] = samples;
                }
                samples.Add(new double[] { rawDx, rawDy });
            }

            HashSet<string> appliedRoomEdges = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<int, Dictionary<int, List<double[]>>> kvRoom in wallMovesByRoom)
            {
                int rIdx = kvRoom.Key;
                DynRoomRecord rm = state.Rooms[rIdx];
                Dictionary<int, List<double[]>> edgeMap = kvRoom.Value;

                // Detect WHOLE-ROOM MOVE when >= 2 non-parallel edges moved by same (dx, dy)
                if (edgeMap.Count >= 2)
                {
                    bool hasHorizMoved = false, hasVertMoved = false;
                    double sumDx = 0.0, sumDy = 0.0;
                    int cnt = 0;
                    List<double[]> avgList = new List<double[]>();
                    foreach (KeyValuePair<int, List<double[]>> kvE in edgeMap)
                    {
                        double ux, uy, nx, ny, segLen;
                        bool isH, isV;
                        ComputeWallEdgeUnitNormalM(rm, kvE.Key, out ux, out uy, out nx, out ny, out segLen, out isH, out isV);
                        if (isH) hasHorizMoved = true;
                        if (isV) hasVertMoved = true;
                        double ax = 0.0, ay = 0.0;
                        for (int si = 0; si < kvE.Value.Count; si++) { ax += kvE.Value[si][0]; ay += kvE.Value[si][1]; }
                        ax /= kvE.Value.Count; ay /= kvE.Value.Count;
                        sumDx += ax; sumDy += ay; cnt++;
                        avgList.Add(new double[] { ax, ay });
                    }
                    double meanDx = sumDx / Math.Max(1, cnt);
                    double meanDy = sumDy / Math.Max(1, cnt);
                    bool uniformMove = true;
                    for (int ai = 0; ai < avgList.Count; ai++)
                    {
                        double dd = Math.Sqrt((avgList[ai][0] - meanDx) * (avgList[ai][0] - meanDx) + (avgList[ai][1] - meanDy) * (avgList[ai][1] - meanDy));
                        if (dd > 0.20) { uniformMove = false; break; }
                    }
                    if (uniformMove && (hasHorizMoved && hasVertMoved || edgeMap.Count >= Math.Max(3, rm.Vertices.Count - 1)))
                    {
                        if (MoveWholeRoomWithMagneticSnapM(db, state, rIdx, meanDx, meanDy, unitsPerM, 0.04))
                        {
                            state.ActiveDimRoomId = rm.RoomId;
                            state.ActiveDimEdgeIdx = -1;
                            anyApplied = true;
                        }
                        continue;
                    }
                }

                // Otherwise apply deduplicated single-wall parallel moves (never twice for inner+outer!)
                foreach (KeyValuePair<int, List<double[]>> kvE in edgeMap)
                {
                    int eIdx = kvE.Key;
                    string reKey = rIdx + ":" + eIdx;
                    if (appliedRoomEdges.Contains(reKey)) continue;

                    double rawDx = 0.0, rawDy = 0.0;
                    for (int si = 0; si < kvE.Value.Count; si++) { rawDx += kvE.Value[si][0]; rawDy += kvE.Value[si][1]; }
                    rawDx /= kvE.Value.Count;
                    rawDy /= kvE.Value.Count;

                    double ux, uy, nx, ny, segLen;
                    bool isHoriz, isVert;
                    ComputeWallEdgeUnitNormalM(rm, eIdx, out ux, out uy, out nx, out ny, out segLen, out isHoriz, out isVert);

                    double dxM = 0.0, dyM = 0.0;
                    if (isHoriz) dyM = rawDy;
                    else if (isVert) dxM = rawDx;
                    else
                    {
                        double proj = rawDx * nx + rawDy * ny;
                        dxM = nx * proj;
                        dyM = ny * proj;
                    }
                    if (Math.Sqrt(dxM * dxM + dyM * dyM) < 0.008) continue;

                    List<int[]> wallEdges = FindSharedWallEdgesM(state, rIdx, eIdx);
                    HashSet<int> wallExcl = new HashSet<int>();
                    for (int k = 0; k < wallEdges.Count; k++)
                    {
                        wallExcl.Add(wallEdges[k][0]);
                        appliedRoomEdges.Add(wallEdges[k][0] + ":" + wallEdges[k][1]);
                    }

                    DynVertex2d wpa = rm.Vertices[eIdx];
                    DynVertex2d wpb = rm.Vertices[(eIdx + 1) % rm.Vertices.Count];
                    if (isHoriz)
                    {
                        double newY = ((wpa.Y + wpb.Y) * 0.5) + dyM;
                        double snappedY;
                        string snapRm;
                        if (FindWallMagneticSnapCoordinateM(state, wallExcl, true, newY, Math.Min(wpa.X, wpb.X), Math.Max(wpa.X, wpb.X), 0.15, out snappedY, out snapRm))
                            dyM += (snappedY - newY);
                    }
                    else if (isVert)
                    {
                        double newX = ((wpa.X + wpb.X) * 0.5) + dxM;
                        double snappedX;
                        string snapRm;
                        if (FindWallMagneticSnapCoordinateM(state, wallExcl, false, newX, Math.Min(wpa.Y, wpb.Y), Math.Max(wpa.Y, wpb.Y), 0.15, out snappedX, out snapRm))
                            dxM += (snappedX - newX);
                    }

                    if (ShiftWallEdgesOrthogonalM(db, state, wallEdges, dxM, dyM, unitsPerM))
                    {
                        state.ActiveDimRoomId = rm.RoomId;
                        state.ActiveDimEdgeIdx = eIdx;
                        anyApplied = true;
                    }
                }
            }

            // Apply single-endpoint stretches cleanly (deduplicated per shared corner wall)
            for (int ei = 0; ei < endpointEdits.Count; ei++)
            {
                int prIdx = endpointEdits[ei][0];
                int peIdx = endpointEdits[ei][1];
                string reKey = prIdx + ":" + peIdx;
                if (appliedRoomEdges.Contains(reKey)) continue;

                double shiftDx = endpointDeltas[ei][0];
                double shiftDy = endpointDeltas[ei][1];
                bool moveHoriz = endpointDeltas[ei][2] > 0.5;
                List<int[]> edgesToMove = FindSharedWallEdgesM(state, prIdx, peIdx);
                HashSet<int> excl = new HashSet<int>();
                for (int k = 0; k < edgesToMove.Count; k++)
                {
                    excl.Add(edgesToMove[k][0]);
                    appliedRoomEdges.Add(edgesToMove[k][0] + ":" + edgesToMove[k][1]);
                }

                DynRoomRecord prm = state.Rooms[prIdx];
                DynVertex2d pa = prm.Vertices[peIdx];
                DynVertex2d pb = prm.Vertices[(peIdx + 1) % prm.Vertices.Count];
                if (moveHoriz)
                {
                    double candX = ((pa.X + pb.X) * 0.5) + shiftDx;
                    double snappedX;
                    string snapRm;
                    if (FindWallMagneticSnapCoordinateM(state, excl, false, candX, Math.Min(pa.Y, pb.Y), Math.Max(pa.Y, pb.Y), 0.15, out snappedX, out snapRm))
                        shiftDx += (snappedX - candX);
                }
                else
                {
                    double candY = ((pa.Y + pb.Y) * 0.5) + shiftDy;
                    double snappedY;
                    string snapRm;
                    if (FindWallMagneticSnapCoordinateM(state, excl, true, candY, Math.Min(pa.X, pb.X), Math.Max(pa.X, pb.X), 0.15, out snappedY, out snapRm))
                        shiftDy += (snappedY - candY);
                }
                if (ShiftWallEdgesOrthogonalM(db, state, edgesToMove, shiftDx, shiftDy, unitsPerM))
                {
                    state.ActiveDimRoomId = prm.RoomId;
                    state.ActiveDimEdgeIdx = peIdx;
                    anyApplied = true;
                }
            }

            return anyApplied;
        }

        private static void EmitSingleMinimalEdgeDim(
            BlockTableRecord ms,
            Transaction tr,
            DynArchState state,
            DynRoomRecord targetRm,
            int edgeIdx,
            Point2d cenM,
            ObjectId minDimStyle,
            string dimLayer,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            int n = targetRm.Vertices.Count;
            int ei = ((edgeIdx % n) + n) % n;
            DynVertex2d a = targetRm.Vertices[ei];
            DynVertex2d b = targetRm.Vertices[(ei + 1) % n];

            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double chordLen = Math.Sqrt(dx * dx + dy * dy);
            if (chordLen < 0.12) return;

            double ux = dx / chordLen, uy = dy / chordLen;
            double nx = -uy, ny = ux;
            double midX = (a.X + b.X) * 0.5, midY = (a.Y + b.Y) * 0.5;
            if ((midX - cenM.X) * nx + (midY - cenM.Y) * ny < 0.0)
            {
                nx = -nx;
                ny = -ny;
            }
            double effT = GetRoomEdgeThicknessM(state, targetRm, ei);
            double dimOffM = effT * 0.5 + 0.28;

            Point3d dp = new Point3d((midX + nx * dimOffM) * unitsPerM, (midY + ny * dimOffM) * unitsPerM, 0.0);
            AlignedDimension dim = new AlignedDimension(
                new Point3d(a.X * unitsPerM, a.Y * unitsPerM, 0.0),
                new Point3d(b.X * unitsPerM, b.Y * unitsPerM, 0.0),
                dp,
                chordLen.ToString("0.00", CultureInfo.InvariantCulture) + " m",
                minDimStyle);
            dim.Layer = dimLayer;
            dim.ColorIndex = 8;
            try
            {
                dim.Dimtxt = 0.11 * unitsPerM;
                dim.Dimasz = 0.035 * unitsPerM;
                dim.Dimexo = 0.03 * unitsPerM;
                dim.Dimexe = 0.04 * unitsPerM;
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.ActiveDimStyle", ex); }
            ms.AppendEntity(dim);
            tr.AddNewlyCreatedDBObject(dim, true);
            state.GeneratedDimHandles.Add(dim.Handle.ToString());
            createdIds.Add(dim.ObjectId);
        }

        private static void EmitActiveWallMinimalDim(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            DynArchState state,
            List<Polyline> livePolys,
            List<DynRoomRecord> liveRooms,
            string dimLayer,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            if (state == null || string.IsNullOrEmpty(state.ActiveDimRoomId) || state.ActiveDimEdgeIdx < 0)
                return;

            DynRoomRecord targetRm = null;
            for (int ri = 0; ri < liveRooms.Count; ri++)
            {
                if (string.Equals(liveRooms[ri].RoomId, state.ActiveDimRoomId, StringComparison.OrdinalIgnoreCase))
                {
                    targetRm = liveRooms[ri];
                    break;
                }
            }
            if (targetRm == null || targetRm.Vertices.Count < 3) return;
            int n = targetRm.Vertices.Count;
            int ei = ((state.ActiveDimEdgeIdx % n) + n) % n;

            List<Point2d> vertsM = new List<Point2d>();
            for (int vi = 0; vi < n; vi++) vertsM.Add(new Point2d(targetRm.Vertices[vi].X, targetRm.Vertices[vi].Y));
            Point2d cenM = ComputePolygonCentroidM(vertsM);
            ObjectId minDimStyle = EnsureMinimalDynDimStyle(db, tr, unitsPerM);

            // Emit clean minimal dims on the CONNECTED edges in the movement direction (prev & next)
            int prevEi = (ei - 1 + n) % n;
            int nextEi = (ei + 1) % n;
            EmitSingleMinimalEdgeDim(ms, tr, state, targetRm, prevEi, cenM, minDimStyle, dimLayer, unitsPerM, createdIds);
            if (nextEi != prevEi)
                EmitSingleMinimalEdgeDim(ms, tr, state, targetRm, nextEi, cenM, minDimStyle, dimLayer, unitsPerM, createdIds);
        }

        private static Polyline CreateRoomControlPolyline(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            string layerName,
            DynRoomRecord rm,
            double unitsPerM)
        {
            Polyline pl = new Polyline();
            pl.Layer = layerName;
            pl.ColorIndex = 30;
            for (int i = 0; i < rm.Vertices.Count; i++)
            {
                DynVertex2d v = rm.Vertices[i];
                pl.AddVertexAt(i, new Point2d(v.X * unitsPerM, v.Y * unitsPerM), v.Bulge, 0.0, 0.0);
            }
            pl.Closed = true;
            ms.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            AttachDynXData(db, tr, pl, DynRoomRegApp, rm.RoomId);
            rm.ControlPolyHandle = pl.Handle.ToString();
            return pl;
        }

        private static void SplitExplodedWallLinesAtRoomVertices(
            List<Curve> wallCurves,
            DynArchState state,
            List<DynRoomRecord> liveRooms,
            double unitsPerM)
        {
            if (wallCurves == null || wallCurves.Count == 0 || liveRooms == null || liveRooms.Count == 0)
                return;

            List<Curve> updated = new List<Curve>(wallCurves.Count);
            double tolMult = Math.Max(0.28, (state != null ? state.DefaultExtWallThicknessM : 0.20) * 1.10) * unitsPerM;
            double minSegU = 0.14 * unitsPerM;

            for (int wi = 0; wi < wallCurves.Count; wi++)
            {
                Curve cv = wallCurves[wi];
                Line ln = cv as Line;
                if (ln == null)
                {
                    updated.Add(cv);
                    continue;
                }
                Point3d s = ln.StartPoint;
                Point3d e = ln.EndPoint;
                double dx = e.X - s.X;
                double dy = e.Y - s.Y;
                double len2 = dx * dx + dy * dy;
                double len = Math.Sqrt(len2);
                if (len < minSegU * 2.0)
                {
                    updated.Add(cv);
                    continue;
                }

                List<double> splits = new List<double>();
                for (int ri = 0; ri < liveRooms.Count; ri++)
                {
                    DynRoomRecord rm = liveRooms[ri];
                    if (rm == null || rm.Vertices.Count < 3) continue;
                    int vn = rm.Vertices.Count;
                    for (int vi = 0; vi < vn; vi++)
                    {
                        DynVertex2d v = rm.Vertices[vi];
                        double vx = v.X * unitsPerM;
                        double vy = v.Y * unitsPerM;
                        double t = ((vx - s.X) * dx + (vy - s.Y) * dy) / len2;
                        if (t * len < minSegU || (1.0 - t) * len < minSegU) continue;
                        double px = s.X + t * dx;
                        double py = s.Y + t * dy;
                        double dist = Math.Sqrt((vx - px) * (vx - px) + (vy - py) * (vy - py));
                        if (dist > tolMult) continue;

                        bool dup = false;
                        for (int si = 0; si < splits.Count; si++)
                        {
                            if (Math.Abs(splits[si] - t) * len < 0.08 * unitsPerM) { dup = true; break; }
                        }
                        if (!dup) splits.Add(t);
                    }
                }

                if (splits.Count == 0)
                {
                    updated.Add(cv);
                    continue;
                }

                splits.Sort();
                double prevT = 0.0;
                Point3d prevPt = s;
                for (int si = 0; si < splits.Count; si++)
                {
                    double t = splits[si];
                    Point3d cutPt = new Point3d(s.X + t * dx, s.Y + t * dy, s.Z);
                    if (prevPt.DistanceTo(cutPt) >= 0.05 * unitsPerM)
                        updated.Add(new Line(prevPt, cutPt));
                    prevPt = cutPt;
                    prevT = t;
                }
                if (prevPt.DistanceTo(e) >= 0.05 * unitsPerM && prevT < 1.0)
                    updated.Add(new Line(prevPt, e));

                ln.Dispose();
            }

            wallCurves.Clear();
            wallCurves.AddRange(updated);
        }

        // ==================== Master Rebuild & Sync ====================

        internal static void TryRefreshArchPlanStateForMep(Document doc)
        {
            if (doc == null || doc.Database == null) return;
            DynArchState state = GetOrLoadDynArchState(doc.Database);
            if (!state.Active || state.Rooms.Count == 0) return;
            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            RebuildFusedDynamicArchitecture(doc, state, created, erased, true);
        }

        private static double MinDistToPolygonEdge2D(List<Point2d> poly, Point2d pt)
        {
            if (poly == null || poly.Count < 3) return double.MaxValue;
            double bestSq = double.MaxValue;
            for (int i = 0; i < poly.Count; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % poly.Count];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;
                double t = 0.0;
                if (lenSq > 1e-12)
                {
                    t = ((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / lenSq;
                    if (t < 0.0) t = 0.0;
                    else if (t > 1.0) t = 1.0;
                }
                double px = a.X + t * dx;
                double py = a.Y + t * dy;
                double sq = (pt.X - px) * (pt.X - px) + (pt.Y - py) * (pt.Y - py);
                if (sq < bestSq) bestSq = sq;
            }
            return Math.Sqrt(bestSq);
        }

        private static bool IsSwitchPointBlockedByDynArch(
            Point2d pt,
            List<Point2d> targetPoly,
            List<DynOpeningRecord> allOpenings,
            double edgeClearMarginM)
        {
            if (targetPoly != null && targetPoly.Count >= 3)
            {
                if (!IsPointInPolygon2D(targetPoly, pt.X, pt.Y))
                    return true;
                if (MinDistToPolygonEdge2D(targetPoly, pt) < edgeClearMarginM)
                    return true;
            }

            if (allOpenings == null) return false;
            for (int i = 0; i < allOpenings.Count; i++)
            {
                DynOpeningRecord op = allOpenings[i];
                double ux = Math.Cos(op.AngleRad);
                double uy = Math.Sin(op.AngleRad);
                double vx = -uy;
                double vy = ux;
                double dx = pt.X - op.X;
                double dy = pt.Y - op.Y;
                double along = dx * ux + dy * uy;
                double perp = dx * vx + dy * vy;
                double halfW = op.WidthM * 0.5;
                double halfT = Math.Max(0.08, op.WallThicknessM * 0.5);

                // Never land inside any window opening or doorway frame/thickness band
                if (Math.Abs(along) <= halfW + 0.14 && Math.Abs(perp) <= halfT + 0.24)
                    return true;

                if (!string.Equals(op.Kind, "window", StringComparison.OrdinalIgnoreCase))
                {
                    double swingDir = op.FlipSwing ? -1.0 : 1.0;
                    double swDist = perp * swingDir;
                    double jambW = Math.Min(0.055, op.WidthM * 0.09);
                    double leafLen = Math.Max(0.30, op.WidthM - 2.0 * jambW);
                    double hingeSign = op.FlipHinge ? 1.0 : -1.0;

                    if (swDist > -0.04 && swDist <= leafLen + 0.28)
                    {
                        // Zone 1: Behind open door leaf on hinge side or corner wall next to hinge
                        double hingeSideDist = along * hingeSign;
                        if (hingeSideDist >= -0.14 && hingeSideDist <= halfW + 0.55)
                            return true;

                        // Zone 2: Inside swept 90-degree door swing arc between hinge and latch
                        double hingeX = op.X + ux * hingeSign * (halfW - jambW) + (vx * swingDir) * halfT;
                        double hingeY = op.Y + uy * hingeSign * (halfW - jambW) + (vy * swingDir) * halfT;
                        double distHinge = Math.Sqrt((pt.X - hingeX) * (pt.X - hingeX) + (pt.Y - hingeY) * (pt.Y - hingeY));
                        if (swDist >= 0.0 && Math.Abs(along) <= halfW + 0.14 && distHinge <= leafLen + 0.12)
                            return true;
                    }
                }
            }
            return false;
        }

        internal static Point2d FindBestSwitchOnRoomSide(
            DynOpeningRecord doorOp,
            DynArchState state,
            List<Point2d> sidePoly,
            double faceNx,
            double faceNy,
            out Point2d dirInRoom)
        {
            dirInRoom = new Point2d(faceNx, faceNy);
            double ux = Math.Cos(doorOp.AngleRad);
            double uy = Math.Sin(doorOp.AngleRad);
            double vx = -uy;
            double vy = ux;
            double halfW = doorOp.WidthM * 0.5;
            double halfT = Math.Max(0.08, doorOp.WallThicknessM * 0.5);
            double hingeSign = doorOp.FlipHinge ? 1.0 : -1.0;
            double latchSign = -hingeSign;
            bool isClearInterior = string.Equals(state.SnapMode, "clear_interior", StringComparison.OrdinalIgnoreCase);
            double clearMargin = (isClearInterior ? 0.0 : halfT) + 0.035;
            double wallInset = (isClearInterior ? 0.055 : (halfT + 0.055));

            double swingDir = doorOp.FlipSwing ? -1.0 : 1.0;
            double leafVx = vx * swingDir;
            double leafVy = vy * swingDir;
            bool doorSwingsIntoSide = (leafVx * faceNx + leafVy * faceNy) > 0.0;

            double[] sameWallExtras = new double[] { 0.18, 0.25, 0.34, 0.15, 0.45, 0.60 };
            for (int i = 0; i < sameWallExtras.Length; i++)
            {
                double alongDist = halfW + sameWallExtras[i];
                Point2d cand = new Point2d(
                    doorOp.X + ux * latchSign * alongDist + faceNx * wallInset,
                    doorOp.Y + uy * latchSign * alongDist + faceNy * wallInset);
                if (!IsSwitchPointBlockedByDynArch(cand, sidePoly, state.Openings, clearMargin))
                {
                    dirInRoom = new Point2d(faceNx, faceNy);
                    return cand;
                }
            }

            // Priority 2: Latch-side perpendicular corner wall inside target side (when door latch is right at corner)
            if (sidePoly != null && sidePoly.Count >= 3)
            {
                double[] intoRoomSteps = new double[] { wallInset + 0.18, wallInset + 0.30, wallInset + 0.48, wallInset + 0.68, halfW + 0.25, doorOp.WidthM + 0.18 };
                double cornerBackMax = halfW + 0.55;
                for (double backStep = 0.0; backStep <= 0.42; backStep += 0.07)
                {
                    double wallAlong = cornerBackMax - backStep;
                    double cWallX = doorOp.X + ux * latchSign * wallAlong;
                    double cWallY = doorOp.Y + uy * latchSign * wallAlong;
                    for (int si = 0; si < intoRoomSteps.Length; si++)
                    {
                        Point2d cand = new Point2d(
                            cWallX + faceNx * intoRoomSteps[si],
                            cWallY + faceNy * intoRoomSteps[si]);
                        if (!IsSwitchPointBlockedByDynArch(cand, sidePoly, state.Openings, clearMargin) &&
                            MinDistToPolygonEdge2D(sidePoly, cand) <= clearMargin + 0.22)
                        {
                            dirInRoom = new Point2d(-ux * latchSign, -uy * latchSign);
                            return cand;
                        }
                    }
                }
            }

            // Priority 3: Hinge side ONLY when door does NOT swing into this side (no door leaf behind switch!)
            if (!doorSwingsIntoSide)
            {
                for (int i = 0; i < sameWallExtras.Length; i++)
                {
                    double alongDist = halfW + sameWallExtras[i];
                    Point2d cand = new Point2d(
                        doorOp.X + ux * hingeSign * alongDist + faceNx * wallInset,
                        doorOp.Y + uy * hingeSign * alongDist + faceNy * wallInset);
                    if (!IsSwitchPointBlockedByDynArch(cand, sidePoly, state.Openings, clearMargin))
                    {
                        dirInRoom = new Point2d(faceNx, faceNy);
                        return cand;
                    }
                }
            }

            // Priority 4: Fallback anywhere along unobstructed perimeter inside sidePoly closest to doorway
            if (sidePoly != null && sidePoly.Count >= 3)
            {
                Point2d bestPt = new Point2d(doorOp.X + faceNx * wallInset, doorOp.Y + faceNy * wallInset);
                double bestD2 = double.MaxValue;
                for (int ei = 0; ei < sidePoly.Count; ei++)
                {
                    Point2d a = sidePoly[ei];
                    Point2d b = sidePoly[(ei + 1) % sidePoly.Count];
                    double ex = b.X - a.X;
                    double ey = b.Y - a.Y;
                    double eLen = Math.Sqrt(ex * ex + ey * ey);
                    if (eLen < 0.25) continue;
                    double eUx = ex / eLen;
                    double eUy = ey / eLen;
                    double eNx = -eUy;
                    double eNy = eUx;
                    Point2d midTest = new Point2d((a.X + b.X) * 0.5 + eNx * 0.05, (a.Y + b.Y) * 0.5 + eNy * 0.05);
                    if (!IsPointInPolygon2D(sidePoly, midTest.X, midTest.Y))
                    {
                        eNx = -eNx;
                        eNy = -eNy;
                    }
                    int steps = Math.Max(2, (int)Math.Ceiling(eLen / 0.25));
                    for (int k = 1; k < steps; k++)
                    {
                        double t = (double)k / steps;
                        Point2d cand = new Point2d(a.X + ex * t + eNx * wallInset, a.Y + ey * t + eNy * wallInset);
                        if (!IsSwitchPointBlockedByDynArch(cand, sidePoly, state.Openings, clearMargin))
                        {
                            double d2 = (cand.X - doorOp.X) * (cand.X - doorOp.X) + (cand.Y - doorOp.Y) * (cand.Y - doorOp.Y);
                            if (d2 < bestD2)
                            {
                                bestD2 = d2;
                                bestPt = cand;
                                dirInRoom = new Point2d(eNx, eNy);
                            }
                        }
                    }
                }
                if (bestD2 < double.MaxValue)
                    return bestPt;
            }

            dirInRoom = new Point2d(faceNx, faceNy);
            return new Point2d(
                doorOp.X + ux * latchSign * (halfW + 0.18) + faceNx * wallInset,
                doorOp.Y + uy * latchSign * (halfW + 0.18) + faceNy * wallInset);
        }

        private static ArchDoorOpening BuildSyncedArchDoorSpec(
            DynOpeningRecord op,
            DynArchState state,
            List<ArchRoomSpec> archRooms)
        {
            bool isHoriz = Math.Abs(Math.Sin(op.AngleRad)) < 0.707;
            double halfW = op.WidthM * 0.5;
            double halfT = Math.Max(0.08, op.WallThicknessM * 0.5);
            double ux = Math.Cos(op.AngleRad);
            double uy = Math.Sin(op.AngleRad);
            double vx = -uy;
            double vy = ux;

            ArchRoomSpec hostSpec = null;
            for (int sri = 0; sri < archRooms.Count; sri++)
            {
                if (string.Equals(archRooms[sri].Id, op.RoomId, StringComparison.OrdinalIgnoreCase))
                {
                    hostSpec = archRooms[sri];
                    break;
                }
            }

            // Determine true inward normal into hostSpec via interior polygon probing (robust even for L/U-shaped rooms)
            double inNx = vx;
            double inNy = vy;
            if (hostSpec != null && hostSpec.PolygonVertsM != null && hostSpec.PolygonVertsM.Count >= 3)
            {
                double probeD = halfT + 0.14;
                bool posIn = IsPointInPolygon2D(hostSpec.PolygonVertsM, op.X + vx * probeD, op.Y + vy * probeD);
                bool negIn = IsPointInPolygon2D(hostSpec.PolygonVertsM, op.X - vx * probeD, op.Y - vy * probeD);
                if (negIn && !posIn)
                {
                    inNx = -vx;
                    inNy = -vy;
                }
                else if (posIn == negIn)
                {
                    double toInX = (hostSpec.LabelXm ?? hostSpec.Cx) - op.X;
                    double toInY = (hostSpec.LabelYm ?? hostSpec.Cy) - op.Y;
                    if (toInX * inNx + toInY * inNy < 0.0) { inNx = -inNx; inNy = -inNy; }
                }
            }
            else if (hostSpec != null)
            {
                double toInX = (hostSpec.LabelXm ?? hostSpec.Cx) - op.X;
                double toInY = (hostSpec.LabelYm ?? hostSpec.Cy) - op.Y;
                if (toInX * inNx + toInY * inNy < 0.0) { inNx = -inNx; inNy = -inNy; }
            }

            double swingDir = op.FlipSwing ? -1.0 : 1.0;
            double leafVx = vx * swingDir;
            double leafVy = vy * swingDir;
            bool swingIntoB = (leafVx * inNx + leafVy * inNy) > 0.0;

            double jambW = Math.Min(0.055, op.WidthM * 0.09);
            double hingeSign = op.FlipHinge ? 1.0 : -1.0;
            double latchSign = -hingeSign;

            ArchDoorOpening dSpec = new ArchDoorOpening();
            dSpec.RoomB = op.RoomId;
            dSpec.IsHorizontalWall = isHoriz;
            dSpec.WallCenterCoord = isHoriz ? op.Y : op.X;
            dSpec.StartCoord = (isHoriz ? op.X : op.Y) - halfW;
            dSpec.EndCoord = (isHoriz ? op.X : op.Y) + halfW;
            dSpec.SwingIntoB = swingIntoB;
            dSpec.HingeM = new Point2d(op.X + ux * hingeSign * (halfW - jambW), op.Y + uy * hingeSign * (halfW - jambW));
            dSpec.LatchM = new Point2d(op.X + ux * latchSign * (halfW - jambW), op.Y + uy * latchSign * (halfW - jambW));

            if (Math.Abs(inNy) >= Math.Abs(inNx))
                dSpec.WallSideInB = inNy >= 0.0 ? "S" : "N";
            else
                dSpec.WallSideInB = inNx >= 0.0 ? "W" : "E";

            dSpec.RoomA = "EXTERIOR";
            ArchRoomSpec roomASpec = null;
            double outProbeX = op.X - inNx * (op.WallThicknessM + 0.35);
            double outProbeY = op.Y - inNy * (op.WallThicknessM + 0.35);
            for (int sri = 0; sri < archRooms.Count; sri++)
            {
                ArchRoomSpec candRm = archRooms[sri];
                if (string.Equals(candRm.Id, op.RoomId, StringComparison.OrdinalIgnoreCase)) continue;
                if (candRm.PolygonVertsM != null && IsPointInPolygon2D(candRm.PolygonVertsM, outProbeX, outProbeY))
                {
                    dSpec.RoomA = candRm.Id;
                    roomASpec = candRm;
                    break;
                }
            }

            string hostCat = hostSpec != null ? (hostSpec.Category ?? "") : "";
            bool isBathHost = (hostCat == "bathroom" || hostCat == "guest_wc" || hostCat == "ensuite");
            Point2d swDir;
            if (isBathHost && roomASpec != null)
            {
                dSpec.SwitchSuggestM = FindBestSwitchOnRoomSide(op, state, roomASpec.PolygonVertsM, -inNx, -inNy, out swDir);
                dSpec.SwitchDirInRoomM = swDir;
                dSpec.SwitchIsExteriorToB = true;
            }
            else
            {
                dSpec.SwitchSuggestM = FindBestSwitchOnRoomSide(op, state, hostSpec != null ? hostSpec.PolygonVertsM : null, inNx, inNy, out swDir);
                dSpec.SwitchDirInRoomM = swDir;
                dSpec.SwitchIsExteriorToB = false;
            }
            return dSpec;
        }

        internal static void SynchronizeDynamicArchitecture(Document doc)
        {
            if (doc == null || doc.Database == null) return;
            Database db = doc.Database;
            DynArchState state = GetOrLoadDynArchState(db);
            if (!state.Active || state.Rooms.Count == 0) return;
            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            RebuildFusedDynamicArchitecture(doc, state, created, erased, true);
        }

        private static void RebuildFusedDynamicArchitecture(
            Document doc,
            DynArchState state,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            bool readPositionsFromDwg)
        {
            if (doc == null || doc.Database == null || state == null) return;
            Database db = doc.Database;
            double unitsPerM = GetDynUnitsPerM(db);

#if !PANEL_MFG_STANDALONE
            DynamicArchCommands.BeginInternalSync();
#endif
            try
            {
            try { doc.Editor.SetImpliedSelection(new ObjectId[0]); }
            catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.ClrImpliedSel", ex); }
            using (DocumentLock docLock = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                string lCtrl = EnsureLayerSafe(db, tr, DynRoomCtrlLayer, 30, "DASHED");
                string lWalls = EnsureLayerSafe(db, tr, DynWallLayer, 7, "Continuous");
                string lHatch = EnsureLayerSafe(db, tr, DynWallHatchLayer, 252, "Continuous");
                string lDoors = EnsureLayerSafe(db, tr, DynDoorWinLayer, 4, "Continuous");
                string lRooms = EnsureLayerSafe(db, tr, DynRoomRefLayer, 8, "DASHED");
                string lText = EnsureLayerSafe(db, tr, DynTextLayer, 2, "Continuous");
                string lDim = EnsureLayerSafe(db, tr, DynDimLayer, 8, "Continuous");
                string lCols = EnsureLayerSafe(db, tr, DynColLayer, 1, "Continuous");
                ObjectId uStyle = EnsureUnicodeTextStyle(db, tr);

                // Keep internal control & reference polylines hidden by default so walls show strictly 2 clean lines
                SetLayerOffState(db, tr, lCtrl, !state.ShowControlPolylines);
                SetLayerOffState(db, tr, lRooms, !state.ShowControlPolylines);

                // Apply any manual AutoCAD MOVE/STRETCH performed directly on A-WALLS boundary lines
                if (readPositionsFromDwg)
                {
                    TryApplyDirectWallLineEditsFromDwg(db, tr, ms, state, unitsPerM);
                }

                // 1. Discover live/copied/erased room control polylines
                Dictionary<string, DynRoomRecord> roomByHandle = new Dictionary<string, DynRoomRecord>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < state.Rooms.Count; i++)
                {
                    if (!string.IsNullOrEmpty(state.Rooms[i].ControlPolyHandle))
                        roomByHandle[state.Rooms[i].ControlPolyHandle] = state.Rooms[i];
                }

                Dictionary<string, DynOpeningRecord> opByHandle = new Dictionary<string, DynOpeningRecord>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < state.Openings.Count; i++)
                {
                    if (!string.IsNullOrEmpty(state.Openings[i].BlockRefHandle))
                        opByHandle[state.Openings[i].BlockRefHandle] = state.Openings[i];
                }

                HashSet<string> liveRoomHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                HashSet<string> liveOpHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (ObjectId oid in ms)
                {
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    string hStr = ent.Handle.ToString();

                    if (ent is Polyline)
                    {
                        string xRoom = ReadDynXData(ent, DynRoomRegApp);
                        if (xRoom != null)
                        {
                            liveRoomHandles.Add(hStr);
                            if (!roomByHandle.ContainsKey(hStr))
                            {
                                // Copied or mirrored Lego room detected! Register automatically
                                DynRoomRecord src = null;
                                for (int ri = 0; ri < state.Rooms.Count; ri++)
                                {
                                    if (string.Equals(state.Rooms[ri].RoomId, xRoom, StringComparison.OrdinalIgnoreCase))
                                    {
                                        src = state.Rooms[ri];
                                        break;
                                    }
                                }
                                DynRoomRecord cloned = new DynRoomRecord();
                                cloned.RoomId = "R" + (state.Rooms.Count + 1) + "_" + hStr;
                                cloned.Name = (src != null ? src.Name : "Room") + " (" + (state.Rooms.Count + 1) + ")";
                                cloned.Category = src != null ? src.Category : "room";
                                cloned.WallThicknessM = src != null ? src.WallThicknessM : 0.0;
                                cloned.ControlPolyHandle = hStr;
                                ent.UpgradeOpen();
                                AttachDynXData(db, tr, ent, DynRoomRegApp, cloned.RoomId);
                                state.Rooms.Add(cloned);
                                roomByHandle[hStr] = cloned;
                            }
                        }
                    }
                    else if (ent is BlockReference)
                    {
                        string xOp = ReadDynXData(ent, DynOpeningRegApp);
                        if (xOp != null)
                        {
                            liveOpHandles.Add(hStr);
                            if (!opByHandle.ContainsKey(hStr))
                            {
                                // Copied door or window block detected! Register automatically
                                BlockReference brCopy = (BlockReference)ent;
                                string[] parts = xOp.Split('|');
                                string origId = parts.Length > 0 ? parts[0] : "";
                                string origKind = parts.Length > 1 ? parts[1] : "door";
                                DynOpeningRecord srcOp = null;
                                for (int oi = 0; oi < state.Openings.Count; oi++)
                                {
                                    if (string.Equals(state.Openings[oi].OpeningId, origId, StringComparison.OrdinalIgnoreCase))
                                    {
                                        srcOp = state.Openings[oi];
                                        break;
                                    }
                                }
                                DynOpeningRecord newOp = new DynOpeningRecord();
                                newOp.OpeningId = (origKind == "window" ? "W" : "D") + (state.Openings.Count + 1) + "_" + hStr;
                                newOp.Kind = srcOp != null ? srcOp.Kind : origKind;
                                newOp.BlockRefHandle = hStr;
                                newOp.WidthM = srcOp != null ? srcOp.WidthM : (newOp.Kind == "window" ? 1.50 : 0.90);
                                newOp.WallThicknessM = srcOp != null ? srcOp.WallThicknessM : state.DefaultExtWallThicknessM;
                                newOp.FlipSwing = srcOp != null && srcOp.FlipSwing;
                                newOp.FlipHinge = srcOp != null && srcOp.FlipHinge;
                                newOp.SillHeightM = srcOp != null ? srcOp.SillHeightM : 1.00;
                                newOp.X = brCopy.Position.X / unitsPerM;
                                newOp.Y = brCopy.Position.Y / unitsPerM;
                                newOp.AngleRad = brCopy.Rotation;
                                ent.UpgradeOpen();
                                AttachDynXData(db, tr, ent, DynOpeningRegApp, newOp.OpeningId + "|" + newOp.Kind);
                                state.Openings.Add(newOp);
                                opByHandle[hStr] = newOp;
                            }
                        }
                    }
                }

                // Prune erased rooms and openings
                for (int i = state.Rooms.Count - 1; i >= 0; i--)
                {
                    DynRoomRecord rm = state.Rooms[i];
                    if (!string.IsNullOrEmpty(rm.ControlPolyHandle) && !liveRoomHandles.Contains(rm.ControlPolyHandle))
                    {
                        if (!string.IsNullOrEmpty(rm.RefPolyHandle))
                        {
                            List<string> tmp = new List<string> { rm.RefPolyHandle };
                            EraseDynHandles(db, tr, tmp, erasedIds);
                        }
                        if (!string.IsNullOrEmpty(rm.LabelHandle))
                        {
                            List<string> tmp = new List<string> { rm.LabelHandle };
                            EraseDynHandles(db, tr, tmp, erasedIds);
                        }
                        state.Rooms.RemoveAt(i);
                    }
                }
                for (int i = state.Openings.Count - 1; i >= 0; i--)
                {
                    DynOpeningRecord op = state.Openings[i];
                    if (!string.IsNullOrEmpty(op.BlockRefHandle) && !liveOpHandles.Contains(op.BlockRefHandle))
                        state.Openings.RemoveAt(i);
                }

                // 2. Sync live room vertices and build ACIS Regions for each room
                List<Polyline> livePolys = new List<Polyline>();
                List<DynRoomRecord> liveRooms = new List<DynRoomRecord>();
                Region masterWallReg = null;
                List<Region> interiorRegions = new List<Region>();

                try
                {
                    for (int i = 0; i < state.Rooms.Count; i++)
                    {
                        DynRoomRecord rm = state.Rooms[i];
                        ObjectId pid = ResolveHandle(db, rm.ControlPolyHandle);
                        Polyline pl = null;
                        if (!pid.IsNull && !pid.IsErased)
                            pl = tr.GetObject(pid, OpenMode.ForWrite, false) as Polyline;

                        if (pl == null && rm.Vertices.Count >= 3)
                        {
                            pl = CreateRoomControlPolyline(db, ms, tr, lCtrl, rm, unitsPerM);
                            createdIds.Add(pl.ObjectId);
                        }
                        if (pl == null || pl.NumberOfVertices < 3) continue;

                        if (!pl.Closed) pl.Closed = true;
                        pl.Layer = lCtrl;
                        rm.Vertices.Clear();
                        for (int vi = 0; vi < pl.NumberOfVertices; vi++)
                        {
                            Point2d pt = pl.GetPoint2dAt(vi);
                            rm.Vertices.Add(new DynVertex2d
                            {
                                X = pt.X / unitsPerM,
                                Y = pt.Y / unitsPerM,
                                Bulge = pl.GetBulgeAt(vi)
                            });
                        }
                        rm.AreaSqm = Math.Abs(pl.Area) / (unitsPerM * unitsPerM);
                        livePolys.Add(pl);
                        liveRooms.Add(rm);

                        double effT = rm.WallThicknessM > 0.05 ? rm.WallThicknessM : state.DefaultExtWallThicknessM;
                        Region intReg;
                        Region wallBand = BuildRoomWallRegionForRoom(state, rm, pl, effT * unitsPerM, state.SnapMode, unitsPerM, out intReg);
                        if (intReg != null) interiorRegions.Add(intReg);
                        if (wallBand != null)
                        {
                            if (masterWallReg == null) masterWallReg = wallBand;
                            else
                            {
                                try { masterWallReg.BooleanOperation(BooleanOperationType.BoolUnite, wallBand); }
                                catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.FuseWalls", ex); }
                                wallBand.Dispose();
                            }
                        }
                    }

                    // Fuse structural columns into masterWallReg
                    for (int ci = 0; ci < state.Columns.Count; ci++)
                    {
                        DynColumnRecord col = state.Columns[ci];
                        ObjectId cid = ResolveHandle(db, col.Handle);
                        if (!cid.IsNull && !cid.IsErased)
                        {
                            Polyline cpl = tr.GetObject(cid, OpenMode.ForRead, false) as Polyline;
                            if (cpl != null && cpl.NumberOfVertices >= 4)
                            {
                                Extents3d cex = cpl.GeometricExtents;
                                col.X = ((cex.MinPoint.X + cex.MaxPoint.X) * 0.5) / unitsPerM;
                                col.Y = ((cex.MinPoint.Y + cex.MaxPoint.Y) * 0.5) / unitsPerM;
                            }
                        }
                        else
                        {
                            Polyline cpl = new Polyline();
                            cpl.Layer = lCols;
                            cpl.ColorIndex = 1;
                            double hw = col.WidthM * 0.5 * unitsPerM;
                            double hd = col.DepthM * 0.5 * unitsPerM;
                            double ca = Math.Cos(col.AngleRad);
                            double sa = Math.Sin(col.AngleRad);
                            double[,] pts = new double[4, 2] { { -hw, -hd }, { hw, -hd }, { hw, hd }, { -hw, hd } };
                            for (int p = 0; p < 4; p++)
                            {
                                cpl.AddVertexAt(p, new Point2d(col.X * unitsPerM + pts[p, 0] * ca - pts[p, 1] * sa, col.Y * unitsPerM + pts[p, 0] * sa + pts[p, 1] * ca), 0.0, 0.0, 0.0);
                            }
                            cpl.Closed = true;
                            ms.AppendEntity(cpl);
                            tr.AddNewlyCreatedDBObject(cpl, true);
                            AttachDynXData(db, tr, cpl, DynColRegApp, col.ColumnId);
                            col.Handle = cpl.Handle.ToString();
                            createdIds.Add(cpl.ObjectId);
                        }

                        Region colReg = BuildRectRegion(col.X * unitsPerM, col.Y * unitsPerM, col.WidthM * unitsPerM, col.DepthM * unitsPerM, col.AngleRad);
                        if (colReg != null)
                        {
                            if (masterWallReg == null) masterWallReg = colReg;
                            else
                            {
                                try { masterWallReg.BooleanOperation(BooleanOperationType.BoolUnite, colReg); }
                                catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.FuseCol", ex); }
                                colReg.Dispose();
                            }
                        }
                    }

                    // Guarantee room interiors never retain overlapping wall bands when rooms adjoin or overlap
                    if (masterWallReg != null)
                    {
                        for (int ii = 0; ii < interiorRegions.Count; ii++)
                        {
                            try { masterWallReg.BooleanOperation(BooleanOperationType.BoolSubtract, interiorRegions[ii]); }
                            catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.SubClearInt", ex); }
                        }
                    }

                    // 3. Snap doors & windows dynamically onto closest room edge, refresh block geometry, and punch wall cutouts
                    for (int oi = 0; oi < state.Openings.Count; oi++)
                    {
                        DynOpeningRecord op = state.Openings[oi];
                        ObjectId brId = ResolveHandle(db, op.BlockRefHandle);
                        BlockReference existingBr = (!brId.IsNull && !brId.IsErased) ? (tr.GetObject(brId, OpenMode.ForWrite, false) as BlockReference) : null;
                        if (readPositionsFromDwg && existingBr != null)
                        {
                            op.X = existingBr.Position.X / unitsPerM;
                            op.Y = existingBr.Position.Y / unitsPerM;
                            double sx = Math.Abs(existingBr.ScaleFactors.X);
                            if (sx > 0.20 && sx < 5.00 && Math.Abs(sx - 1.0) > 0.025)
                                op.WidthM = Math.Max(0.40, Math.Min(6.00, Math.Round(op.WidthM * sx, 2)));
                        }

                        SnapOpeningToRooms(state, op, livePolys, liveRooms, unitsPerM);
                        ObjectId blkDefId = (op.Kind == "window")
                            ? EnsureDynamicWindowBlockDef(db, tr, op, unitsPerM)
                            : EnsureDynamicDoorBlockDef(db, tr, op, unitsPerM);

                        Point3d pos3 = new Point3d(op.X * unitsPerM, op.Y * unitsPerM, 0.0);
                        string opPayload = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}|{1}|{2:0.000}",
                            op.OpeningId,
                            op.Kind,
                            op.WidthM);
                        if (existingBr != null)
                        {
                            if (existingBr.BlockTableRecord != blkDefId)
                                existingBr.BlockTableRecord = blkDefId;
                            existingBr.Layer = lDoors;
                            existingBr.Position = pos3;
                            existingBr.Rotation = op.AngleRad;
                            existingBr.ScaleFactors = new Scale3d(1.0, 1.0, 1.0);
                            AttachDynXData(db, tr, existingBr, DynOpeningRegApp, opPayload);
                        }
                        else
                        {
                            BlockReference newBr = new BlockReference(pos3, blkDefId);
                            newBr.Layer = lDoors;
                            newBr.ColorIndex = 256;
                            newBr.Rotation = op.AngleRad;
                            ms.AppendEntity(newBr);
                            tr.AddNewlyCreatedDBObject(newBr, true);
                            AttachDynXData(db, tr, newBr, DynOpeningRegApp, opPayload);
                            op.BlockRefHandle = newBr.Handle.ToString();
                            createdIds.Add(newBr.ObjectId);
                        }

                        if (masterWallReg != null)
                        {
                            double cutDepthU = (op.WallThicknessM + 0.14) * unitsPerM;
                            Region cutReg = BuildRectRegion(pos3.X, pos3.Y, op.WidthM * unitsPerM, cutDepthU, op.AngleRad);
                            if (cutReg != null)
                            {
                                try { masterWallReg.BooleanOperation(BooleanOperationType.BoolSubtract, cutReg); }
                                catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.CutOpening", ex); }
                                cutReg.Dispose();
                            }
                        }
                    }

                    // 4. Erase previous generated walls, hatches, and dimensions (including stray tagged ghosts), then emit clean 2-line fused boundaries
                    EraseDynHandles(db, tr, state.GeneratedWallHandles, erasedIds);
                    EraseDynHandles(db, tr, state.GeneratedHatchHandles, erasedIds);
                    EraseDynHandles(db, tr, state.GeneratedDimHandles, erasedIds);
                    SweepEntitiesByRegApp(ms, tr, DynWallRegApp, lWalls, erasedIds);

                    if (masterWallReg != null)
                    {
                        List<Curve> wallCurves = new List<Curve>();
                        ExplodeRegionToBoundaryCurves(masterWallReg, wallCurves, 0);
                        SplitExplodedWallLinesAtRoomVertices(wallCurves, state, liveRooms, unitsPerM);
                        for (int wi = 0; wi < wallCurves.Count; wi++)
                        {
                            Curve cv = wallCurves[wi];
                            cv.Layer = lWalls;
                            cv.ColorIndex = 256;
                            ms.AppendEntity(cv);
                            tr.AddNewlyCreatedDBObject(cv, true);
                            if (cv is Line)
                            {
                                Line wln = (Line)cv;
                                string wPayload = string.Format(
                                    CultureInfo.InvariantCulture,
                                    "v1|{0:F4}|{1:F4}|{2:F4}|{3:F4}",
                                    wln.StartPoint.X / unitsPerM,
                                    wln.StartPoint.Y / unitsPerM,
                                    wln.EndPoint.X / unitsPerM,
                                    wln.EndPoint.Y / unitsPerM);
                                AttachDynXData(db, tr, cv, DynWallRegApp, wPayload);
                            }
                            else
                            {
                                AttachDynXData(db, tr, cv, DynWallRegApp, "v1|curve");
                            }
                            state.GeneratedWallHandles.Add(cv.Handle.ToString());
                            createdIds.Add(cv.ObjectId);
                        }
                    }

                    // 5. Update reference A-ROOMS boundary + room area labels + sync s_archPlanByDb
                    ArchPlanState archSync = new ArchPlanState();
                    archSync.WallThicknessM = state.DefaultExtWallThicknessM;
                    archSync.UnitsPerM = unitsPerM;
                    archSync.BuildingType = "residential";
                    double minBx = double.MaxValue, minBy = double.MaxValue, maxBx = double.MinValue, maxBy = double.MinValue;

                    for (int ri = 0; ri < liveRooms.Count; ri++)
                    {
                        DynRoomRecord rm = liveRooms[ri];
                        Polyline ctrlPl = livePolys[ri];
                        List<Point2d> tessM = TessellatePolylineM(ctrlPl, unitsPerM);
                        double rx0 = double.MaxValue, ry0 = double.MaxValue, rx1 = double.MinValue, ry1 = double.MinValue;
                        for (int pi = 0; pi < tessM.Count; pi++)
                        {
                            if (tessM[pi].X < rx0) rx0 = tessM[pi].X;
                            if (tessM[pi].Y < ry0) ry0 = tessM[pi].Y;
                            if (tessM[pi].X > rx1) rx1 = tessM[pi].X;
                            if (tessM[pi].Y > ry1) ry1 = tessM[pi].Y;
                        }
                        if (rx0 < minBx) minBx = rx0; if (ry0 < minBy) minBy = ry0;
                        if (rx1 > maxBx) maxBx = rx1; if (ry1 > maxBy) maxBy = ry1;
                        double visX, visY;
                        ComputeInteriorVisualCenter(tessM, rx0, ry0, rx1, ry1, out visX, out visY);
                        Point2d cenM = new Point2d(visX, visY);

                        double rwM = Math.Max(0.5, rx1 - rx0);
                        double rdM = Math.Max(0.5, ry1 - ry0);
                        double textH = Math.Max(0.09 * unitsPerM, Math.Min(0.16 * unitsPerM, Math.Min(rwM, rdM) * 0.065 * unitsPerM));

                        // Keep stale WxD size tags synced or replace with L-Shape/U-Shape when non-rectangular
                        if (!string.IsNullOrEmpty(rm.Name))
                        {
                            bool isNonRectShape = rm.Vertices.Count > 4;
                            if (!isNonRectShape)
                            {
                                for (int vi = 0; vi < rm.Vertices.Count; vi++)
                                {
                                    if (Math.Abs(rm.Vertices[vi].Bulge) > 0.01) { isNonRectShape = true; break; }
                                }
                            }
                            string dimTagPattern = @"\s*[\(（]\s*\d+(?:\.\d+)?\s*[xX×\*]\s*\d+(?:\.\d+)?\s*(?:م|m)?\s*[\)）]";
                            if (System.Text.RegularExpressions.Regex.IsMatch(rm.Name, dimTagPattern))
                            {
                                string replTag = isNonRectShape
                                    ? " (L/تشكيل حر)"
                                    : string.Format(CultureInfo.InvariantCulture, " ({0:0.##}×{1:0.##})", rwM, rdM);
                                rm.Name = System.Text.RegularExpressions.Regex.Replace(rm.Name, dimTagPattern, replTag).Trim();
                                rm.Category = NormalizeArchCategory(rm.Category, rm.Name);
                            }
                        }

                        string lblTxt = rm.Name + "\\P" + rm.AreaSqm.ToString("0.00", CultureInfo.InvariantCulture) + " m²";
                        Point2d vMid = tessM.Count > 1 ? tessM[tessM.Count / 2] : new Point2d(0.0, 0.0);
                        Point2d vLast = tessM.Count > 0 ? tessM[tessM.Count - 1] : new Point2d(0.0, 0.0);
                        string curRoomSig = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}|{1:F3}|{2}|{3:F3},{4:F3},{5:F3},{6:F3}|{7:F3},{8:F3}|{9:F3},{10:F3},{11:F3},{12:F3}",
                            rm.Name ?? "", rm.AreaSqm, tessM.Count, rx0, ry0, rx1, ry1, visX, visY,
                            tessM.Count > 0 ? tessM[0].X : 0.0, vMid.X, vMid.Y, vLast.Y);

                        // Sync A-ROOMS reference polyline for lighting/DIALux/MEP
                        ObjectId refId = ResolveHandle(db, rm.RefPolyHandle);
                        Polyline refPl = (!refId.IsNull && !refId.IsErased) ? (tr.GetObject(refId, OpenMode.ForWrite, false) as Polyline) : null;
                        ObjectId lblId = ResolveHandle(db, rm.LabelHandle);
                        MText mt = (!lblId.IsNull && !lblId.IsErased) ? (tr.GetObject(lblId, OpenMode.ForWrite, false) as MText) : null;
                        bool skipImmutableRewrite = (refPl != null && mt != null && string.Equals(rm.LastGeometrySig, curRoomSig, StringComparison.Ordinal));

                        if (!skipImmutableRewrite)
                        {
                            if (refPl != null && tessM.Count >= 3)
                            {
                                int oldRefCount = refPl.NumberOfVertices;
                                for (int ti = 0; ti < tessM.Count; ti++)
                                    refPl.AddVertexAt(oldRefCount + ti, new Point2d(tessM[ti].X * unitsPerM, tessM[ti].Y * unitsPerM), 0.0, 0.0, 0.0);
                                for (int ti = oldRefCount - 1; ti >= 0; ti--)
                                    refPl.RemoveVertexAt(ti);
                                refPl.Closed = true;
                                refPl.Layer = lRooms;
                            }
                            else
                            {
                                refPl = new Polyline();
                                refPl.Layer = lRooms;
                                refPl.ColorIndex = 256;
                                for (int ti = 0; ti < tessM.Count; ti++)
                                    refPl.AddVertexAt(ti, new Point2d(tessM[ti].X * unitsPerM, tessM[ti].Y * unitsPerM), 0.0, 0.0, 0.0);
                                refPl.Closed = true;
                                ms.AppendEntity(refPl);
                                tr.AddNewlyCreatedDBObject(refPl, true);
                                AttachDynXData(db, tr, refPl, "AIENG_ARCH_ROOM", rm.RoomId + "|" + rm.Category + "|" + rm.Name);
                                rm.RefPolyHandle = refPl.Handle.ToString();
                                createdIds.Add(refPl.ObjectId);
                            }

                            if (mt != null)
                            {
                                mt.Layer = lText;
                                mt.TextHeight = textH;
                                mt.Rotation = 0.0;
                                mt.Location = new Point3d(cenM.X * unitsPerM, cenM.Y * unitsPerM, 0.0);
                                mt.Contents = lblTxt;
                                AttachDynXData(db, tr, mt, DynRoomRegApp, string.Format(CultureInfo.InvariantCulture, "LBL|{0}|{1:F4}|{2:F4}", rm.RoomId, cenM.X, cenM.Y));
                            }
                            else
                            {
                                mt = new MText();
                                mt.SetDatabaseDefaults(db);
                                mt.Layer = lText;
                                mt.ColorIndex = 256;
                                mt.TextStyleId = uStyle;
                                mt.TextHeight = textH;
                                mt.Width = 0.0;
                                mt.Attachment = AttachmentPoint.MiddleCenter;
                                mt.Location = new Point3d(cenM.X * unitsPerM, cenM.Y * unitsPerM, 0.0);
                                mt.Contents = lblTxt;
                                ms.AppendEntity(mt);
                                tr.AddNewlyCreatedDBObject(mt, true);
                                AttachDynXData(db, tr, mt, DynRoomRegApp, string.Format(CultureInfo.InvariantCulture, "LBL|{0}|{1:F4}|{2:F4}", rm.RoomId, cenM.X, cenM.Y));
                                rm.LabelHandle = mt.Handle.ToString();
                                createdIds.Add(mt.ObjectId);
                            }
                            rm.LastGeometrySig = curRoomSig;
                        }

                        ArchRoomSpec spec = new ArchRoomSpec();
                        spec.Id = rm.RoomId;
                        spec.Name = rm.Name;
                        spec.Category = rm.Category;
                        spec.X0 = rx0; spec.Y0 = ry0; spec.X1 = rx1; spec.Y1 = ry1;
                        spec.PolygonVertsM = tessM;
                        spec.CustomAreaM2 = rm.AreaSqm;
                        spec.LabelXm = cenM.X;
                        spec.LabelYm = cenM.Y;
                        spec.Handle = rm.RefPolyHandle;
                        archSync.Rooms.Add(spec);
                    }

                    if (liveRooms.Count > 0 && minBx < maxBx && minBy < maxBy)
                    {
                        archSync.OriginXm = minBx;
                        archSync.OriginYm = minBy;
                        archSync.TotalWidthM = maxBx - minBx;
                        archSync.TotalDepthM = maxBy - minBy;
                    }

                    // 6. Clean minimalist dimension ONLY on the active wall being worked on (or full plan only if explicitly requested)
                    if (state.AutoDimensions && liveRooms.Count > 0)
                    {
                        EmitDynamicChainDimensions(db, ms, tr, state, livePolys, liveRooms, lDim, unitsPerM, createdIds);
                    }
                    else if (!string.IsNullOrEmpty(state.ActiveDimRoomId) && state.ActiveDimEdgeIdx >= 0 && liveRooms.Count > 0)
                    {
                        EmitActiveWallMinimalDim(db, ms, tr, state, livePolys, liveRooms, lDim, unitsPerM, createdIds);
                    }

                    // Sync openings into ArchPlanState
                    for (int oi = 0; oi < state.Openings.Count; oi++)
                    {
                        DynOpeningRecord op = state.Openings[oi];
                        bool isHoriz = Math.Abs(Math.Sin(op.AngleRad)) < 0.707;
                        double halfW = op.WidthM * 0.5;
                        if (op.Kind == "window")
                        {
                            ArchWindowOpening wSpec = new ArchWindowOpening();
                            wSpec.RoomId = op.RoomId;
                            wSpec.IsHorizontalWall = isHoriz;
                            wSpec.WallCenterCoord = isHoriz ? op.Y : op.X;
                            wSpec.StartCoord = (isHoriz ? op.X : op.Y) - halfW;
                            wSpec.EndCoord = (isHoriz ? op.X : op.Y) + halfW;
                            archSync.Windows.Add(wSpec);
                        }
                        else
                        {
                            ArchDoorOpening dSpec = BuildSyncedArchDoorSpec(op, state, archSync.Rooms);
                            archSync.Doors.Add(dSpec);
                        }
                    }

                    lock (s_lastCoordLock)
                    {
                        EnsureDocDestroyedHook();
                        s_archPlanByDb[db.UnmanagedObject] = archSync;
                    }
                    SaveDynArchStateToDwgNod(db, tr, state);
                }
                finally
                {
                    if (masterWallReg != null) masterWallReg.Dispose();
                    for (int ii = 0; ii < interiorRegions.Count; ii++)
                    {
                        if (interiorRegions[ii] != null) interiorRegions[ii].Dispose();
                    }
                }

                tr.Commit();
                try { db.TransactionManager.QueueForGraphicsFlush(); }
                catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.FlushGfx", ex); }
            }

            TryRefreshLiveArchBoqIfActive(doc, createdIds, erasedIds);

            doc.Editor.Regen();
            doc.Editor.UpdateScreen();
#if !PANEL_MFG_STANDALONE
            DynamicArchCommands.EnsureDynamicArchReactor(doc);
            DynamicArchCommands.EnsureMultiFunctionalGripsEnabled();
#endif
            }
            finally
            {
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.EndInternalSync();
#endif
            }
        }

        private static void EmitDynamicChainDimensions(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            DynArchState state,
            List<Polyline> livePolys,
            List<DynRoomRecord> liveRooms,
            string dimLayer,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            HashSet<string> emittedSegKeys = new HashSet<string>(StringComparer.Ordinal);
            for (int ri = 0; ri < livePolys.Count; ri++)
            {
                Polyline pl = livePolys[ri];
                DynRoomRecord rm = liveRooms[ri];
                int n = pl.NumberOfVertices;
                int segCount = pl.Closed ? n : (n - 1);

                // Determine polygon centroid to offset dimensions cleanly outward
                List<Point2d> vertsM = new List<Point2d>();
                for (int k = 0; k < n; k++)
                {
                    Point2d vp = pl.GetPoint2dAt(k);
                    vertsM.Add(new Point2d(vp.X / unitsPerM, vp.Y / unitsPerM));
                }
                Point2d cenM = ComputePolygonCentroidM(vertsM);

                for (int si = 0; si < segCount; si++)
                {
                    Point2d p0 = pl.GetPoint2dAt(si);
                    Point2d p1 = pl.GetPoint2dAt((si + 1) % n);
                    double bulge = pl.GetBulgeAt(si);
                    double x0 = p0.X / unitsPerM, y0 = p0.Y / unitsPerM;
                    double x1 = p1.X / unitsPerM, y1 = p1.Y / unitsPerM;
                    double dx = x1 - x0, dy = y1 - y0;
                    double chordLen = Math.Sqrt(dx * dx + dy * dy);
                    if (chordLen < 0.25) continue;

                    // Deduplicate coincident shared edges between adjacent rooms
                    string kA = string.Format(CultureInfo.InvariantCulture, "{0:F2},{1:F2}|{2:F2},{3:F2}|{4:F2}", x0, y0, x1, y1, bulge);
                    string kB = string.Format(CultureInfo.InvariantCulture, "{0:F2},{1:F2}|{2:F2},{3:F2}|{4:F2}", x1, y1, x0, y0, -bulge);
                    if (emittedSegKeys.Contains(kA) || emittedSegKeys.Contains(kB)) continue;
                    emittedSegKeys.Add(kA);

                    double ux = dx / chordLen, uy = dy / chordLen;
                    double nx = -uy, ny = ux;
                    double midX = (x0 + x1) * 0.5, midY = (y0 + y1) * 0.5;
                    if ((midX - cenM.X) * nx + (midY - cenM.Y) * ny < 0.0)
                    {
                        nx = -nx;
                        ny = -ny;
                    }

                    double effT = rm.WallThicknessM > 0.05 ? rm.WallThicknessM : state.DefaultExtWallThicknessM;
                    double dimOffM = effT * 0.5 + 0.30;
                    ObjectId minDimStyle = EnsureMinimalDynDimStyle(db, tr, unitsPerM);

                    if (Math.Abs(bulge) > 1e-4)
                    {
                        // Curved wall segment: show chord dimension + arc length annotation
                        double dStart = pl.GetDistanceAtParameter((double)si);
                        double dEnd = pl.GetDistanceAtParameter((double)(si + 1));
                        double arcLenM = Math.Abs(dEnd - dStart) / unitsPerM;
                        Point3d dimPt = new Point3d((midX + nx * (dimOffM + 0.16)) * unitsPerM, (midY + ny * (dimOffM + 0.16)) * unitsPerM, 0.0);
                        AlignedDimension arcDim = new AlignedDimension(
                            new Point3d(p0.X, p0.Y, 0.0),
                            new Point3d(p1.X, p1.Y, 0.0),
                            dimPt,
                            "R-Arc " + arcLenM.ToString("0.00", CultureInfo.InvariantCulture) + " m",
                            minDimStyle);
                        arcDim.Layer = dimLayer;
                        arcDim.ColorIndex = 8;
                        try { arcDim.Dimtxt = 0.11 * unitsPerM; arcDim.Dimasz = 0.035 * unitsPerM; arcDim.Dimexo = 0.03 * unitsPerM; arcDim.Dimexe = 0.04 * unitsPerM; }
                        catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.ArcDimStyle", ex); }
                        ms.AppendEntity(arcDim);
                        tr.AddNewlyCreatedDBObject(arcDim, true);
                        state.GeneratedDimHandles.Add(arcDim.Handle.ToString());
                        createdIds.Add(arcDim.ObjectId);
                        continue;
                    }

                    // Collect openings on this straight segment
                    List<double[]> spans = new List<double[]>();
                    for (int oi = 0; oi < state.Openings.Count; oi++)
                    {
                        DynOpeningRecord op = state.Openings[oi];
                        double vx = op.X - x0, vy = op.Y - y0;
                        double proj = vx * ux + vy * uy;
                        double perp = Math.Abs(vx * (-uy) + vy * ux);
                        if (perp <= 0.15 && proj >= -0.05 && proj <= chordLen + 0.05)
                        {
                            double sA = Math.Max(0.0, proj - op.WidthM * 0.5);
                            double sB = Math.Min(chordLen, proj + op.WidthM * 0.5);
                            if (sB - sA > 0.20)
                                spans.Add(new double[] { sA, sB });
                        }
                    }

                    if (spans.Count == 0)
                    {
                        Point3d dp = new Point3d((midX + nx * dimOffM) * unitsPerM, (midY + ny * dimOffM) * unitsPerM, 0.0);
                        AlignedDimension dim = new AlignedDimension(
                            new Point3d(p0.X, p0.Y, 0.0),
                            new Point3d(p1.X, p1.Y, 0.0),
                            dp,
                            chordLen.ToString("0.00", CultureInfo.InvariantCulture),
                            minDimStyle);
                        dim.Layer = dimLayer;
                        dim.ColorIndex = 8;
                        try { dim.Dimtxt = 0.11 * unitsPerM; dim.Dimasz = 0.035 * unitsPerM; dim.Dimexo = 0.03 * unitsPerM; dim.Dimexe = 0.04 * unitsPerM; }
                        catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.DimStyle", ex); }
                        ms.AppendEntity(dim);
                        tr.AddNewlyCreatedDBObject(dim, true);
                        state.GeneratedDimHandles.Add(dim.Handle.ToString());
                        createdIds.Add(dim.ObjectId);
                    }
                    else
                    {
                        spans.Sort(delegate(double[] a, double[] b) { return a[0].CompareTo(b[0]); });
                        List<double> stations = new List<double>();
                        stations.Add(0.0);
                        double cursor = 0.0;
                        for (int sp = 0; sp < spans.Count; sp++)
                        {
                            if (spans[sp][0] > cursor + 0.08)
                            {
                                stations.Add(spans[sp][0]);
                                cursor = spans[sp][0];
                            }
                            if (spans[sp][1] > cursor + 0.08)
                            {
                                stations.Add(spans[sp][1]);
                                cursor = spans[sp][1];
                            }
                        }
                        if (chordLen > cursor + 0.08) stations.Add(chordLen);

                        for (int st = 0; st < stations.Count - 1; st++)
                        {
                            double aS = stations[st];
                            double bS = stations[st + 1];
                            double subLen = bS - aS;
                            if (subLen < 0.08) continue;
                            double ax = (x0 + ux * aS) * unitsPerM, ay = (y0 + uy * aS) * unitsPerM;
                            double bx = (x0 + ux * bS) * unitsPerM, by = (y0 + uy * bS) * unitsPerM;
                            double smx = (ax + bx) * 0.5 + nx * dimOffM * unitsPerM;
                            double smy = (ay + by) * 0.5 + ny * dimOffM * unitsPerM;
                            AlignedDimension subDim = new AlignedDimension(
                                new Point3d(ax, ay, 0.0),
                                new Point3d(bx, by, 0.0),
                                new Point3d(smx, smy, 0.0),
                                subLen.ToString("0.00", CultureInfo.InvariantCulture),
                                minDimStyle);
                            subDim.Layer = dimLayer;
                            subDim.ColorIndex = 8;
                            try { subDim.Dimtxt = 0.10 * unitsPerM; subDim.Dimasz = 0.03 * unitsPerM; subDim.Dimexo = 0.03 * unitsPerM; subDim.Dimexe = 0.04 * unitsPerM; }
                            catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.SubDimStyle", ex); }
                            ms.AppendEntity(subDim);
                            tr.AddNewlyCreatedDBObject(subDim, true);
                            state.GeneratedDimHandles.Add(subDim.Handle.ToString());
                            createdIds.Add(subDim.ObjectId);
                        }
                    }
                }
            }
        }

        // ==================== In-Place Plan Converter ====================

        private static double InferWallThicknessFromLines(List<double[]> hLines, List<double[]> vLines, double fallbackM)
        {
            Dictionary<int, int> hist = new Dictionary<int, int>();
            Action<List<double[]>> scanPairs = delegate(List<double[]> lines)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    for (int j = i + 1; j < lines.Count; j++)
                    {
                        double gap = Math.Abs(lines[i][0] - lines[j][0]);
                        if (gap < 0.08 || gap > 0.45) continue;
                        double ov = Math.Min(lines[i][2], lines[j][2]) - Math.Max(lines[i][1], lines[j][1]);
                        if (ov < 0.50) continue;
                        int cm = (int)Math.Round(gap * 100.0);
                        int cur = hist.ContainsKey(cm) ? hist[cm] : 0;
                        hist[cm] = cur + 1;
                    }
                }
            };
            scanPairs(hLines);
            scanPairs(vLines);

            int bestCm = -1;
            int bestVotes = 0;
            foreach (KeyValuePair<int, int> kv in hist)
            {
                if (kv.Value > bestVotes)
                {
                    bestVotes = kv.Value;
                    bestCm = kv.Key;
                }
            }
            if (bestCm >= 8 && bestCm <= 45) return Math.Round(bestCm / 100.0, 2);
            return fallbackM;
        }

        private static List<double> ClusterParallelWallCenterlines(List<double[]> lines, double wallThickM)
        {
            List<double> coords = new List<double>();
            for (int i = 0; i < lines.Count; i++) coords.Add(lines[i][0]);
            coords.Sort();
            List<double> clusters = new List<double>();
            double tol = Math.Max(0.12, wallThickM + 0.06);
            int idx = 0;
            while (idx < coords.Count)
            {
                double sum = coords[idx];
                int cnt = 1;
                double anchor = coords[idx];
                int j = idx + 1;
                while (j < coords.Count && Math.Abs(coords[j] - anchor) <= tol)
                {
                    sum += coords[j];
                    cnt++;
                    j++;
                }
                clusters.Add(sum / cnt);
                idx = j;
            }
            return clusters;
        }

        private static Dictionary<string, object> ConvertPlanToDynamicInPlace(Document doc, Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null) return Err("No active AutoCAD document.");
            Database db = doc.Database;
            double unitsPerM = GetDynUnitsPerM(db);
            double wallThickOverride = GetDouble(args, "wall_thickness_m", 0.0);
            string snapMode = (GetStr(args, "snap_mode") ?? "centerline").Trim().ToLowerInvariant();
            if (snapMode != "clear_interior") snapMode = "centerline";
            bool keepBackup = GetBool(args, "keep_backup", true);

            DynArchState state = new DynArchState();
            state.Active = true;
            state.SnapMode = snapMode;
            state.DefaultExtWallThicknessM = wallThickOverride > 0.05 ? wallThickOverride : 0.20;
            state.DefaultIntWallThicknessM = wallThickOverride > 0.05 ? wallThickOverride : 0.15;
            state.AutoDimensions = GetBool(args, "draw_dimensions", false);
            state.ShowControlPolylines = GetBool(args, "show_control", false);

            List<ObjectId> createdIds = new List<ObjectId>();
            List<ObjectId> erasedIds = new List<ObjectId>();
            List<ObjectId> rawBackupOids = new List<ObjectId>();

#if !PANEL_MFG_STANDALONE
            DynamicArchCommands.BeginInternalSync();
#endif
            try
            {
            using (DocumentLock docLock = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                Dictionary<string, bool> layerHidden = BuildLayerHiddenMap(db, tr);
                bool scInf;
                string scWarn;
                double infU = ResolveLightingUnitsPerMeter(db, ms, tr, layerHidden, out scInf, out scWarn);
                if (infU > 1e-6) unitsPerM = infU;

                // Source 1: Check if an AI ArchPlanState already exists in memory
                ArchPlanState existingArch = null;
                lock (s_lastCoordLock)
                {
                    s_archPlanByDb.TryGetValue(db.UnmanagedObject, out existingArch);
                }

                if (existingArch != null && existingArch.Rooms.Count > 0)
                {
                    double tW = wallThickOverride > 0.05 ? wallThickOverride : (existingArch.WallThicknessM > 0.05 ? existingArch.WallThicknessM : 0.20);
                    double halfT = tW * 0.5;
                    state.DefaultExtWallThicknessM = tW;
                    state.DefaultIntWallThicknessM = tW;

                    for (int i = 0; i < existingArch.Rooms.Count; i++)
                    {
                        ArchRoomSpec r = existingArch.Rooms[i];
                        if (!r.IsPrimaryPart) continue;
                        DynRoomRecord dr = new DynRoomRecord();
                        dr.RoomId = string.IsNullOrEmpty(r.Id) ? ("R" + (state.Rooms.Count + 1)) : r.Id;
                        dr.Name = string.IsNullOrEmpty(r.Name) ? dr.RoomId : r.Name;
                        dr.Category = string.IsNullOrEmpty(r.Category) ? "room" : r.Category;
                        dr.WallThicknessM = tW;

                        double pad = (snapMode == "centerline") ? halfT : 0.0;
                        if (r.PolygonVertsM != null && r.PolygonVertsM.Count >= 3 && snapMode == "clear_interior")
                        {
                            for (int vi = 0; vi < r.PolygonVertsM.Count; vi++)
                                dr.Vertices.Add(new DynVertex2d { X = r.PolygonVertsM[vi].X, Y = r.PolygonVertsM[vi].Y, Bulge = 0.0 });
                        }
                        else
                        {
                            dr.Vertices.Add(new DynVertex2d { X = r.X0 - pad, Y = r.Y0 - pad, Bulge = 0.0 });
                            dr.Vertices.Add(new DynVertex2d { X = r.X1 + pad, Y = r.Y0 - pad, Bulge = 0.0 });
                            dr.Vertices.Add(new DynVertex2d { X = r.X1 + pad, Y = r.Y1 + pad, Bulge = 0.0 });
                            dr.Vertices.Add(new DynVertex2d { X = r.X0 - pad, Y = r.Y1 + pad, Bulge = 0.0 });
                        }
                        state.Rooms.Add(dr);
                    }

                    for (int di = 0; di < existingArch.Doors.Count; di++)
                    {
                        ArchDoorOpening d = existingArch.Doors[di];
                        DynOpeningRecord op = new DynOpeningRecord();
                        op.OpeningId = "D" + (state.Openings.Count + 1);
                        op.Kind = "door";
                        op.WidthM = Math.Max(0.65, d.WidthM);
                        op.WallThicknessM = tW;
                        op.X = d.IsHorizontalWall ? ((d.StartCoord + d.EndCoord) * 0.5) : d.WallCenterCoord;
                        op.Y = d.IsHorizontalWall ? d.WallCenterCoord : ((d.StartCoord + d.EndCoord) * 0.5);
                        op.AngleRad = d.IsHorizontalWall ? 0.0 : (Math.PI * 0.5);
                        op.FlipSwing = !d.SwingIntoB;
                        state.Openings.Add(op);
                    }

                    for (int wi = 0; wi < existingArch.Windows.Count; wi++)
                    {
                        ArchWindowOpening w = existingArch.Windows[wi];
                        DynOpeningRecord op = new DynOpeningRecord();
                        op.OpeningId = "W" + (state.Openings.Count + 1);
                        op.Kind = "window";
                        op.WidthM = Math.Max(0.60, w.WidthM);
                        op.WallThicknessM = tW;
                        op.X = w.IsHorizontalWall ? ((w.StartCoord + w.EndCoord) * 0.5) : w.WallCenterCoord;
                        op.Y = w.IsHorizontalWall ? w.WallCenterCoord : ((w.StartCoord + w.EndCoord) * 0.5);
                        op.AngleRad = w.IsHorizontalWall ? 0.0 : (Math.PI * 0.5);
                        state.Openings.Add(op);
                    }

                    // Backup existing A-WALLS / A-ROOMS / A-DOORS-WINDOWS / A-DIM / A-TEXT
                    HashSet<string> oldArchLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "A-WALLS", "A-ROOMS", "A-DOORS-WINDOWS", "A-DIM", "A-TEXT", "A-GARDEN"
                    };
                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        if (oldArchLayers.Contains(ent.Layer ?? "")) rawBackupOids.Add(oid);
                    }
                }
                else
                {
                    // Source 2: Arbitrary existing CAD floorplan (closed polylines OR double-line walls + arcs + labels)
                    List<double[]> hLines = new List<double[]>();
                    List<double[]> vLines = new List<double[]>();
                    List<Polyline> foundClosedPolys = new List<Polyline>();
                    List<KeyValuePair<Point2d, string>> labels = new List<KeyValuePair<Point2d, string>>();
                    List<DynOpeningRecord> detectedOpenings = new List<DynOpeningRecord>();

                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        string lName = ent.Layer ?? "";
                        if (string.Equals(lName, DynBackupLayer, StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsAiAnnotationLayer(lName)) continue;

                        if (ent is Line)
                        {
                            Line ln = (Line)ent;
                            double x0 = ln.StartPoint.X / unitsPerM, y0 = ln.StartPoint.Y / unitsPerM;
                            double x1 = ln.EndPoint.X / unitsPerM, y1 = ln.EndPoint.Y / unitsPerM;
                            double dx = x1 - x0, dy = y1 - y0;
                            double len = Math.Sqrt(dx * dx + dy * dy);
                            if (len >= 0.25)
                            {
                                if (Math.Abs(dy) <= Math.Max(0.05, len * 0.08))
                                    hLines.Add(new double[] { (y0 + y1) * 0.5, Math.Min(x0, x1), Math.Max(x0, x1) });
                                else if (Math.Abs(dx) <= Math.Max(0.05, len * 0.08))
                                    vLines.Add(new double[] { (x0 + x1) * 0.5, Math.Min(y0, y1), Math.Max(y0, y1) });
                            }
                            if (len >= 0.01)
                            {
                                rawBackupOids.Add(oid);
                            }
                        }
                        else if (ent is Polyline)
                        {
                            Polyline pl = (Polyline)ent;
                            if (pl.Closed && pl.NumberOfVertices >= 3)
                            {
                                double areaM2 = Math.Abs(pl.Area) / (unitsPerM * unitsPerM);
                                if (areaM2 >= 1.2 && areaM2 <= 2500.0)
                                {
                                    foundClosedPolys.Add(pl);
                                    rawBackupOids.Add(oid);
                                }
                            }
                            else if (pl.NumberOfVertices >= 2)
                            {
                                for (int vi = 0; vi < pl.NumberOfVertices - 1; vi++)
                                {
                                    Point2d a = pl.GetPoint2dAt(vi);
                                    Point2d b = pl.GetPoint2dAt(vi + 1);
                                    double x0 = a.X / unitsPerM, y0 = a.Y / unitsPerM;
                                    double x1 = b.X / unitsPerM, y1 = b.Y / unitsPerM;
                                    double dx = x1 - x0, dy = y1 - y0;
                                    double len = Math.Sqrt(dx * dx + dy * dy);
                                    if (len >= 0.25)
                                    {
                                        if (Math.Abs(dy) <= Math.Max(0.05, len * 0.08))
                                            hLines.Add(new double[] { (y0 + y1) * 0.5, Math.Min(x0, x1), Math.Max(x0, x1) });
                                        else if (Math.Abs(dx) <= Math.Max(0.05, len * 0.08))
                                            vLines.Add(new double[] { (x0 + x1) * 0.5, Math.Min(y0, y1), Math.Max(y0, y1) });
                                    }
                                }
                                rawBackupOids.Add(oid);
                            }
                        }
                        else if (ent is Arc)
                        {
                            Arc arc = (Arc)ent;
                            double rM = arc.Radius / unitsPerM;
                            double sweep = arc.EndAngle - arc.StartAngle;
                            if (sweep < 0) sweep += 2.0 * Math.PI;
                            if (rM >= 0.55 && rM <= 1.45 && sweep >= 1.0 && sweep <= 2.1)
                            {
                                // Typical architectural door swing arc
                                Point3d midPt = arc.GetPointAtParameter((arc.StartParam + arc.EndParam) * 0.5);
                                DynOpeningRecord dop = new DynOpeningRecord();
                                dop.OpeningId = "D" + (detectedOpenings.Count + 1);
                                dop.Kind = "door";
                                dop.WidthM = Math.Round(rM, 2);
                                dop.X = (arc.Center.X + midPt.X) * 0.5 / unitsPerM;
                                dop.Y = (arc.Center.Y + midPt.Y) * 0.5 / unitsPerM;
                                detectedOpenings.Add(dop);
                                rawBackupOids.Add(oid);
                            }
                        }
                        else if (ent is BlockReference)
                        {
                            BlockReference br = (BlockReference)ent;
                            string bName = (br.Name ?? "").ToLowerInvariant();
                            bool isDoor = bName.Contains("door") || bName.Contains("باب") || bName.StartsWith("dr");
                            bool isWin = bName.Contains("win") || bName.Contains("شباك") || bName.StartsWith("wn");
                            if (isDoor || isWin)
                            {
                                DynOpeningRecord bop = new DynOpeningRecord();
                                bop.OpeningId = (isWin ? "W" : "D") + (detectedOpenings.Count + 1);
                                bop.Kind = isWin ? "window" : "door";
                                double wEst = 0.90;
                                try
                                {
                                    Extents3d ex = br.GeometricExtents;
                                    double span = Math.Max(ex.MaxPoint.X - ex.MinPoint.X, ex.MaxPoint.Y - ex.MinPoint.Y) / unitsPerM;
                                    if (span >= 0.50 && span <= 3.50) wEst = Math.Round(span, 2);
                                }
                                catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.BrSpan", ex); }
                                bop.WidthM = wEst;
                                bop.X = br.Position.X / unitsPerM;
                                bop.Y = br.Position.Y / unitsPerM;
                                bop.AngleRad = br.Rotation;
                                detectedOpenings.Add(bop);
                                rawBackupOids.Add(oid);
                            }
                        }
                        else if (ent is DBText)
                        {
                            DBText dt = (DBText)ent;
                            string t = (dt.TextString ?? "").Trim();
                            if (!string.IsNullOrEmpty(t))
                            {
                                labels.Add(new KeyValuePair<Point2d, string>(new Point2d(dt.Position.X / unitsPerM, dt.Position.Y / unitsPerM), t));
                                rawBackupOids.Add(oid);
                            }
                        }
                        else if (ent is MText)
                        {
                            MText mt = (MText)ent;
                            string t = (mt.Text ?? "").Trim();
                            if (!string.IsNullOrEmpty(t))
                            {
                                labels.Add(new KeyValuePair<Point2d, string>(new Point2d(mt.Location.X / unitsPerM, mt.Location.Y / unitsPerM), t));
                                rawBackupOids.Add(oid);
                            }
                        }
                        else if (ent is Solid || ent is Hatch || ent is Circle || ent is Spline || ent is Ellipse || ent is Dimension)
                        {
                            rawBackupOids.Add(oid);
                        }
                    }

                    double inferredThick = wallThickOverride > 0.05
                        ? wallThickOverride
                        : InferWallThicknessFromLines(hLines, vLines, 0.20);
                    state.DefaultExtWallThicknessM = inferredThick;
                    state.DefaultIntWallThicknessM = inferredThick;

                    HashSet<int> usedLabels = new HashSet<int>();
                    if (foundClosedPolys.Count >= 1)
                    {
                        for (int pi = 0; pi < foundClosedPolys.Count; pi++)
                        {
                            Polyline pl = foundClosedPolys[pi];
                            List<DynVertex2d> verts = new List<DynVertex2d>();
                            double rx0 = double.MaxValue, ry0 = double.MaxValue, rx1 = double.MinValue, ry1 = double.MinValue;
                            for (int vi = 0; vi < pl.NumberOfVertices; vi++)
                            {
                                Point2d vp = pl.GetPoint2dAt(vi);
                                double vx = vp.X / unitsPerM, vy = vp.Y / unitsPerM;
                                if (vx < rx0) rx0 = vx; if (vy < ry0) ry0 = vy;
                                if (vx > rx1) rx1 = vx; if (vy > ry1) ry1 = vy;
                                verts.Add(new DynVertex2d { X = vx, Y = vy, Bulge = pl.GetBulgeAt(vi) });
                            }
                            string rName = "Room " + (state.Rooms.Count + 1);
                            for (int li = 0; li < labels.Count; li++)
                            {
                                if (usedLabels.Contains(li)) continue;
                                Point2d lp = labels[li].Key;
                                if (lp.X >= rx0 && lp.X <= rx1 && lp.Y >= ry0 && lp.Y <= ry1)
                                {
                                    rName = labels[li].Value.Split('\n')[0].Trim();
                                    usedLabels.Add(li);
                                    break;
                                }
                            }
                            state.Rooms.Add(new DynRoomRecord
                            {
                                RoomId = "R" + (state.Rooms.Count + 1),
                                Name = rName,
                                Category = NormalizeArchCategory(null, rName),
                                WallThicknessM = inferredThick,
                                Vertices = verts
                            });
                        }
                    }
                    else
                    {
                        // Reconstruct room cells directly from orthogonal double-line centerlines
                        List<double> xs = ClusterParallelWallCenterlines(vLines, inferredThick);
                        List<double> ys = ClusterParallelWallCenterlines(hLines, inferredThick);
                        double tolWall = Math.Max(0.18, inferredThick + 0.10);

                        Func<double, double, double, bool> hasH = delegate(double yVal, double xa, double xb)
                        {
                            double cover = 0.0;
                            for (int i = 0; i < hLines.Count; i++)
                            {
                                if (Math.Abs(hLines[i][0] - yVal) > tolWall) continue;
                                double ov = Math.Min(xb, hLines[i][2]) - Math.Max(xa, hLines[i][1]);
                                if (ov > 0.0) cover += ov;
                            }
                            return cover >= (xb - xa) * 0.40;
                        };
                        Func<double, double, double, bool> hasV = delegate(double xVal, double ya, double yb)
                        {
                            double cover = 0.0;
                            for (int i = 0; i < vLines.Count; i++)
                            {
                                if (Math.Abs(vLines[i][0] - xVal) > tolWall) continue;
                                double ov = Math.Min(yb, vLines[i][2]) - Math.Max(ya, vLines[i][1]);
                                if (ov > 0.0) cover += ov;
                            }
                            return cover >= (yb - ya) * 0.40;
                        };

                        for (int xi = 0; xi < xs.Count - 1; xi++)
                        {
                            for (int yi = 0; yi < ys.Count - 1; yi++)
                            {
                                double xa = xs[xi], xb = xs[xi + 1];
                                double ya = ys[yi], yb = ys[yi + 1];
                                if (xb - xa < 0.85 || yb - ya < 0.85) continue;
                                int sides = 0;
                                if (hasH(ya, xa, xb)) sides++;
                                if (hasH(yb, xa, xb)) sides++;
                                if (hasV(xa, ya, yb)) sides++;
                                if (hasV(xb, ya, yb)) sides++;
                                if (sides < 3) continue;

                                string rName = "Room " + (state.Rooms.Count + 1);
                                for (int li = 0; li < labels.Count; li++)
                                {
                                    if (usedLabels.Contains(li)) continue;
                                    Point2d lp = labels[li].Key;
                                    if (lp.X >= xa && lp.X <= xb && lp.Y >= ya && lp.Y <= yb)
                                    {
                                        rName = labels[li].Value.Split('\n')[0].Trim();
                                        usedLabels.Add(li);
                                        break;
                                    }
                                }
                                state.Rooms.Add(new DynRoomRecord
                                {
                                    RoomId = "R" + (state.Rooms.Count + 1),
                                    Name = rName,
                                    Category = NormalizeArchCategory(null, rName),
                                    WallThicknessM = inferredThick,
                                    Vertices = new List<DynVertex2d>
                                    {
                                        new DynVertex2d { X = xa, Y = ya, Bulge = 0.0 },
                                        new DynVertex2d { X = xb, Y = ya, Bulge = 0.0 },
                                        new DynVertex2d { X = xb, Y = yb, Bulge = 0.0 },
                                        new DynVertex2d { X = xa, Y = yb, Bulge = 0.0 }
                                    }
                                });
                            }
                        }
                    }

                    for (int di = 0; di < detectedOpenings.Count; di++)
                    {
                        detectedOpenings[di].WallThicknessM = inferredThick;
                        state.Openings.Add(detectedOpenings[di]);
                    }
                }

                if (state.Rooms.Count == 0)
                {
                    tr.Commit();
                    return Err("لم يتم العثور على غرف أو حوائط مغلقة واضحة لتحويلها إلى غرف ديناميكية. يمكنك رسم غرف جديدة عبر dynamic_architecture(action: 'add_room') أو تصميم المخطط أولاً.");
                }

                // Safely move original static entities to locked & frozen A-ORIG-BACKUP
                if (rawBackupOids.Count > 0)
                {
                    string bkpLayer = EnsureLayerSafe(db, tr, DynBackupLayer, 9, "Continuous");
                    for (int bi = 0; bi < rawBackupOids.Count; bi++)
                    {
                        Entity be = tr.GetObject(rawBackupOids[bi], OpenMode.ForWrite, false) as Entity;
                        if (be == null || be.IsErased) continue;
                        if (keepBackup)
                        {
                            be.Layer = bkpLayer;
                            state.BackupEntityHandles.Add(be.Handle.ToString());
                        }
                        else
                        {
                            be.Erase(true);
                            erasedIds.Add(rawBackupOids[bi]);
                        }
                    }
                    if (keepBackup)
                    {
                        LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                        if (lt.Has(bkpLayer))
                        {
                            LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[bkpLayer], OpenMode.ForWrite);
                            if (db.Clayer != ltr.ObjectId)
                            {
                                ltr.IsOff = true;
                                ltr.IsFrozen = true;
                                ltr.IsLocked = true;
                            }
                        }
                    }
                }

                SaveDynArchStateToDwgNod(db, tr, state);
                tr.Commit();
            }
            }
            finally
            {
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.EndInternalSync();
#endif
            }

            RebuildFusedDynamicArchitecture(doc, state, createdIds, erasedIds, false);
#if !PANEL_MFG_STANDALONE
            DynamicArchCommands.EnsureDynamicArchReactor(doc);
            DynamicArchCommands.EnsureMultiFunctionalGripsEnabled();
            DynamicArchCommands.ShowQuickBarIfInteractive(doc);
#endif

            if (createdIds.Count > 0 || erasedIds.Count > 0)
            {
                CadUndoEntry undo = new CadUndoEntry();
                undo.ToolName = "dynamic_architecture";
                undo.Summary = "Convert Plan to Dynamic Lego Rooms (" + state.Rooms.Count + " rooms, " + state.Openings.Count + " openings)";
                undo.CreatedIds.AddRange(createdIds);
                undo.ErasedIds.AddRange(erasedIds);
                PushUndoEntry(doc, undo);
            }

            return BuildDynArchStatusResult(state, "converted_in_place", createdIds.Count, erasedIds.Count);
        }

        // ==================== Parametric Modeling Actions ====================

        private static DynRoomRecord FindDynRoom(DynArchState state, string query)
        {
            if (state == null || state.Rooms.Count == 0) return null;
            if (string.IsNullOrWhiteSpace(query)) return state.Rooms[0];
            string q = query.Trim();
            for (int i = 0; i < state.Rooms.Count; i++)
            {
                if (string.Equals(state.Rooms[i].RoomId, q, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(state.Rooms[i].Name, q, StringComparison.OrdinalIgnoreCase))
                    return state.Rooms[i];
            }
            for (int i = 0; i < state.Rooms.Count; i++)
            {
                if (state.Rooms[i].Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    return state.Rooms[i];
            }
            return null;
        }

        private static DynOpeningRecord FindDynOpening(DynArchState state, string openingIdOrTag, string kindFilter)
        {
            if (state == null || state.Openings.Count == 0) return null;
            if (!string.IsNullOrWhiteSpace(openingIdOrTag))
            {
                string q = openingIdOrTag.Trim();
                for (int i = 0; i < state.Openings.Count; i++)
                {
                    if (string.Equals(state.Openings[i].OpeningId, q, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(state.Openings[i].Tag, q, StringComparison.OrdinalIgnoreCase))
                        return state.Openings[i];
                }
            }
            for (int i = state.Openings.Count - 1; i >= 0; i--)
            {
                if (string.IsNullOrEmpty(kindFilter) || string.Equals(state.Openings[i].Kind, kindFilter, StringComparison.OrdinalIgnoreCase))
                    return state.Openings[i];
            }
            return null;
        }

        private static void ComputeRoomBoundsM(DynRoomRecord rm, out double x0, out double y0, out double x1, out double y1)
        {
            x0 = double.MaxValue; y0 = double.MaxValue; x1 = double.MinValue; y1 = double.MinValue;
            for (int i = 0; i < rm.Vertices.Count; i++)
            {
                if (rm.Vertices[i].X < x0) x0 = rm.Vertices[i].X;
                if (rm.Vertices[i].Y < y0) y0 = rm.Vertices[i].Y;
                if (rm.Vertices[i].X > x1) x1 = rm.Vertices[i].X;
                if (rm.Vertices[i].Y > y1) y1 = rm.Vertices[i].Y;
            }
            if (x0 > x1) { x0 = 0; x1 = 4; y0 = 0; y1 = 4; }
        }

        private static int ResolveRoomEdgeIndex(DynRoomRecord rm, string sideStr, int explicitEdge)
        {
            if (rm == null || rm.Vertices.Count < 3) return 0;
            if (explicitEdge >= 0 && explicitEdge < rm.Vertices.Count) return explicitEdge;
            string side = (sideStr ?? "south").Trim().ToLowerInvariant();
            double bestScore = double.MinValue;
            int bestIdx = 0;
            int n = rm.Vertices.Count;
            for (int i = 0; i < n; i++)
            {
                DynVertex2d a = rm.Vertices[i];
                DynVertex2d b = rm.Vertices[(i + 1) % n];
                double mx = (a.X + b.X) * 0.5;
                double my = (a.Y + b.Y) * 0.5;
                double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                if (len < 0.15) continue;
                double sc = 0.0;
                if (side == "south" || side == "s" || side == "bottom" || side == "جنوب") sc = -my;
                else if (side == "north" || side == "n" || side == "top" || side == "شمال") sc = my;
                else if (side == "west" || side == "w" || side == "left" || side == "غرب") sc = -mx;
                else sc = mx;
                if (sc > bestScore) { bestScore = sc; bestIdx = i; }
            }
            return bestIdx;
        }

        private static void UpdateRoomControlPolyVertices(Database db, DynRoomRecord rm, double unitsPerM)
        {
            ObjectId pid = ResolveHandle(db, rm.ControlPolyHandle);
            if (pid.IsNull || pid.IsErased) return;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Polyline pl = tr.GetObject(pid, OpenMode.ForWrite, false) as Polyline;
                if (pl != null && rm.Vertices.Count >= 3)
                {
                    int oldCount = pl.NumberOfVertices;
                    for (int i = 0; i < rm.Vertices.Count; i++)
                    {
                        pl.AddVertexAt(oldCount + i, new Point2d(rm.Vertices[i].X * unitsPerM, rm.Vertices[i].Y * unitsPerM), rm.Vertices[i].Bulge, 0.0, 0.0);
                    }
                    for (int i = oldCount - 1; i >= 0; i--)
                    {
                        pl.RemoveVertexAt(i);
                    }
                    pl.Closed = true;
                }
                tr.Commit();
            }
        }

        private static Dictionary<string, object> BuildDynArchStatusResult(DynArchState state, string stage, int createdCount, int erasedCount)
        {
            List<object> roomOut = new List<object>();
            double totalArea = 0.0;
            for (int i = 0; i < state.Rooms.Count; i++)
            {
                DynRoomRecord rm = state.Rooms[i];
                totalArea += rm.AreaSqm;
                double x0, y0, x1, y1;
                ComputeRoomBoundsM(rm, out x0, out y0, out x1, out y1);
                roomOut.Add(new Dictionary<string, object>
                {
                    { "room_id", rm.RoomId },
                    { "name", rm.Name },
                    { "category", rm.Category },
                    { "handle", !string.IsNullOrEmpty(rm.RefPolyHandle) ? rm.RefPolyHandle : (!string.IsNullOrEmpty(rm.ControlPolyHandle) ? rm.ControlPolyHandle : rm.RoomId) },
                    { "control_handle", rm.ControlPolyHandle },
                    { "ref_handle", rm.RefPolyHandle },
                    { "label_handle", rm.LabelHandle },
                    { "area_m2", Math.Round(rm.AreaSqm, 2) },
                    { "wall_thickness_m", rm.WallThicknessM > 0.05 ? rm.WallThicknessM : state.DefaultExtWallThicknessM },
                    { "vertex_count", rm.Vertices.Count },
                    { "bounds_m", new double[] { Math.Round(x0, 2), Math.Round(y0, 2), Math.Round(x1, 2), Math.Round(y1, 2) } }
                });
            }
            return Ok(new Dictionary<string, object>
            {
                { "stage", stage },
                { "dynamic_active", state.Active },
                { "snap_mode", state.SnapMode },
                { "default_wall_thickness_m", state.DefaultExtWallThicknessM },
                { "rooms_count", state.Rooms.Count },
                { "openings_count", state.Openings.Count },
                { "columns_count", state.Columns.Count },
                { "total_area_m2", Math.Round(totalArea, 2) },
                { "created_count", createdCount },
                { "erased_count", erasedCount },
                { "rooms", roomOut }
            });
        }

        private static Dictionary<string, object> ExecuteDynamicArchitecture(Document doc, Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null) return Err("No active AutoCAD document.");
            Database db = doc.Database;
            string action = (GetStr(args, "action") ?? "status").Trim().ToLowerInvariant();
            double unitsPerM = GetDynUnitsPerM(db);

            if (action == "convert_in_place" || action == "convert")
                return ConvertPlanToDynamicInPlace(doc, args);

            DynArchState state = GetOrLoadDynArchState(db);

            if (action == "status")
                return BuildDynArchStatusResult(state, "status", 0, 0);

            List<ObjectId> createdIds = new List<ObjectId>();
            List<ObjectId> erasedIds = new List<ObjectId>();

            if (action == "sync_dynamic" || action == "sync")
            {
                if (state.Rooms.Count == 0) return Err("لا توجد غرف ديناميكية في الرسم. نفّذ convert_in_place أو add_room أولاً.");
                state.Active = true;
                RebuildFusedDynamicArchitecture(doc, state, createdIds, erasedIds, true);
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.EnsureDynamicArchReactor(doc);
#endif
                return BuildDynArchStatusResult(state, "synced", createdIds.Count, erasedIds.Count);
            }

            if (action == "bake_and_freeze" || action == "bake")
            {
                state.ActiveDimRoomId = "";
                state.ActiveDimEdgeIdx = -1;
                if (state.Rooms.Count > 0)
                {
                    RebuildFusedDynamicArchitecture(doc, state, createdIds, erasedIds, false);
                }
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.BeginInternalSync();
#endif
                try
                {
                    using (DocumentLock docLock = doc.LockDocument())
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        List<string> ctrlHandles = new List<string>();
                        for (int i = 0; i < state.Rooms.Count; i++)
                        {
                            if (!string.IsNullOrEmpty(state.Rooms[i].ControlPolyHandle))
                                ctrlHandles.Add(state.Rooms[i].ControlPolyHandle);
                            state.Rooms[i].ControlPolyHandle = "";
                        }
                        EraseDynHandles(db, tr, ctrlHandles, erasedIds);
                        state.Active = false;
                        SaveDynArchStateToDwgNod(db, tr, state);
                        tr.Commit();
                    }
                }
                finally
                {
#if !PANEL_MFG_STANDALONE
                    DynamicArchCommands.EndInternalSync();
#endif
                }
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.DisableDynamicArchReactor(doc);
#endif
                doc.Editor.Regen();
                doc.Editor.UpdateScreen();
                return BuildDynArchStatusResult(state, "baked_and_frozen", createdIds.Count, erasedIds.Count);
            }

            if (action == "restore_original" || action == "restore")
            {
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.BeginInternalSync();
#endif
                try
                {
                    using (DocumentLock docLock = doc.LockDocument())
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        EraseDynHandles(db, tr, state.GeneratedWallHandles, erasedIds);
                        EraseDynHandles(db, tr, state.GeneratedDimHandles, erasedIds);
                        EraseDynHandles(db, tr, state.GeneratedHatchHandles, erasedIds);
                        for (int i = 0; i < state.Rooms.Count; i++)
                        {
                            List<string> rHandles = new List<string> { state.Rooms[i].ControlPolyHandle, state.Rooms[i].RefPolyHandle, state.Rooms[i].LabelHandle };
                            EraseDynHandles(db, tr, rHandles, erasedIds);
                        }
                        for (int i = 0; i < state.Openings.Count; i++)
                        {
                            List<string> oHandles = new List<string> { state.Openings[i].BlockRefHandle };
                            EraseDynHandles(db, tr, oHandles, erasedIds);
                        }
                        LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                        if (lt.Has(DynBackupLayer))
                        {
                            LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[DynBackupLayer], OpenMode.ForWrite);
                            ltr.IsLocked = false;
                            ltr.IsFrozen = false;
                        }
                        for (int bi = 0; bi < state.BackupEntityHandles.Count; bi++)
                        {
                            ObjectId boid = ResolveHandle(db, state.BackupEntityHandles[bi]);
                            if (boid.IsNull || boid.IsErased) continue;
                            Entity bent = tr.GetObject(boid, OpenMode.ForWrite, false) as Entity;
                            if (bent != null && !bent.IsErased) bent.Layer = "0";
                        }
                        state.Active = false;
                        state.Rooms.Clear();
                        state.Openings.Clear();
                        state.Columns.Clear();
                        SaveDynArchStateToDwgNod(db, tr, state);
                        tr.Commit();
                    }
                }
                finally
                {
#if !PANEL_MFG_STANDALONE
                    DynamicArchCommands.EndInternalSync();
#endif
                }
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.DisableDynamicArchReactor(doc);
#endif
                doc.Editor.Regen();
                return BuildDynArchStatusResult(state, "restored_original", 0, erasedIds.Count);
            }

#if !PANEL_MFG_STANDALONE
            DynamicArchCommands.BeginInternalSync();
#endif
            try
            {
            using (DocumentLock docLock = doc.LockDocument())
            {
                if (action == "add_room")
                {
                    if (GetBool(args, "replace_existing", false))
                    {
                        using (Transaction trClr = db.TransactionManager.StartTransaction())
                        {
                            BlockTable btClr = (BlockTable)trClr.GetObject(db.BlockTableId, OpenMode.ForRead);
                            BlockTableRecord msClr = (BlockTableRecord)trClr.GetObject(btClr[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                            EraseDynHandles(db, trClr, state.GeneratedWallHandles, erasedIds);
                            EraseDynHandles(db, trClr, state.GeneratedHatchHandles, erasedIds);
                            EraseDynHandles(db, trClr, state.GeneratedDimHandles, erasedIds);
                            for (int oi = 0; oi < state.Openings.Count; oi++)
                                EraseDynHandles(db, trClr, new List<string> { state.Openings[oi].BlockRefHandle }, erasedIds);
                            for (int ri = 0; ri < state.Rooms.Count; ri++)
                                EraseDynHandles(db, trClr, new List<string> { state.Rooms[ri].ControlPolyHandle, state.Rooms[ri].RefPolyHandle, state.Rooms[ri].LabelHandle }, erasedIds);
                            for (int ci = 0; ci < state.Columns.Count; ci++)
                                EraseDynHandles(db, trClr, new List<string> { state.Columns[ci].Handle, state.Columns[ci].HatchHandle }, erasedIds);
                            trClr.Commit();
                        }
                        state.Rooms.Clear();
                        state.Openings.Clear();
                        state.Columns.Clear();
                        state.GeneratedWallHandles.Clear();
                        state.GeneratedHatchHandles.Clear();
                        state.GeneratedDimHandles.Clear();
                    }

                    state.Active = true;
                    if (args.ContainsKey("draw_dimensions"))
                        state.AutoDimensions = GetBool(args, "draw_dimensions", true);
                    else if (state.Rooms.Count == 0 && (args.ContainsKey("has_door") || args.ContainsKey("has_window")))
                        state.AutoDimensions = true;

                    string rName = GetStr(args, "name") ?? ("غرفة " + (state.Rooms.Count + 1));
                    string rCat = NormalizeArchCategory(GetStr(args, "category"), rName);
                    double wM = Math.Max(0.80, GetDouble(args, "width_m", 4.0));
                    double dM = Math.Max(0.80, GetDouble(args, "depth_m", 4.0));
                    double tW = Math.Max(0.08, Math.Min(0.60, GetDouble(args, "wall_thickness_m", state.DefaultExtWallThicknessM)));
                    if (state.Rooms.Count == 0)
                        state.DefaultExtWallThicknessM = tW;
                    double xM = GetDouble(args, "x_m", 0.0);
                    double yM = GetDouble(args, "y_m", 0.0);
                    List<object> originArr = AsList(args.ContainsKey("origin_m") ? args["origin_m"] : null);
                    if (originArr.Count >= 2 && !args.ContainsKey("x_m") && !args.ContainsKey("y_m"))
                    {
                        xM = Convert.ToDouble(originArr[0], CultureInfo.InvariantCulture);
                        yM = Convert.ToDouble(originArr[1], CultureInfo.InvariantCulture);
                    }

                    string snapTo = GetStr(args, "snap_to_room");
                    if (!string.IsNullOrWhiteSpace(snapTo))
                    {
                        DynRoomRecord anchor = FindDynRoom(state, snapTo);
                        if (anchor != null)
                        {
                            double ax0, ay0, ax1, ay1;
                            ComputeRoomBoundsM(anchor, out ax0, out ay0, out ax1, out ay1);
                            double gap = (state.SnapMode == "clear_interior") ? tW : 0.0;
                            string sSide = (GetStr(args, "snap_side") ?? "east").Trim().ToLowerInvariant();
                            if (sSide == "east" || sSide == "right" || sSide == "يمين" || sSide == "شرق")
                            {
                                xM = ax1 + gap;
                                yM = ay0;
                            }
                            else if (sSide == "west" || sSide == "left" || sSide == "يسار" || sSide == "غرب")
                            {
                                xM = ax0 - gap - wM;
                                yM = ay0;
                            }
                            else if (sSide == "north" || sSide == "top" || sSide == "أعلى" || sSide == "شمال")
                            {
                                xM = ax0;
                                yM = ay1 + gap;
                            }
                            else
                            {
                                xM = ax0;
                                yM = ay0 - gap - dM;
                            }
                        }
                    }

                    DynRoomRecord newRoom = new DynRoomRecord();
                    newRoom.RoomId = "R" + (state.Rooms.Count + 1);
                    newRoom.Name = rName;
                    newRoom.Category = rCat;
                    newRoom.WallThicknessM = tW;

                    List<object> rawVerts = AsList(args.ContainsKey("vertices_m") ? args["vertices_m"] : null);
                    if (rawVerts.Count >= 3)
                    {
                        for (int vi = 0; vi < rawVerts.Count; vi++)
                        {
                            List<object> ptArr = AsList(rawVerts[vi]);
                            if (ptArr.Count >= 2)
                            {
                                newRoom.Vertices.Add(new DynVertex2d
                                {
                                    X = Convert.ToDouble(ptArr[0], CultureInfo.InvariantCulture),
                                    Y = Convert.ToDouble(ptArr[1], CultureInfo.InvariantCulture),
                                    Bulge = ptArr.Count >= 3 ? Convert.ToDouble(ptArr[2], CultureInfo.InvariantCulture) : 0.0
                                });
                            }
                        }
                    }
                    if (newRoom.Vertices.Count < 3)
                    {
                        string shp = (GetStr(args, "shape") ?? "rectangle").Trim().ToLowerInvariant();
                        double nW = GetDouble(args, "notch_width_m", 0.0);
                        double nD = GetDouble(args, "notch_depth_m", 0.0);
                        string nCorner = (GetStr(args, "notch_corner") ?? "ne").Trim().ToLowerInvariant();
                        if ((shp == "l_shape" || shp == "l") && nW >= 0.35 && nD >= 0.35 && wM > nW + 0.8 && dM > nD + 0.8)
                        {
                            if (nCorner == "nw")
                            {
                                newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM + dM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + nW, Y = yM + dM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + nW, Y = yM + dM - nD });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM + dM - nD });
                            }
                            else if (nCorner == "se")
                            {
                                newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM - nW, Y = yM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM - nW, Y = yM + nD });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM + nD });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM + dM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM + dM });
                            }
                            else if (nCorner == "sw")
                            {
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + nW, Y = yM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM + dM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM + dM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM + nD });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + nW, Y = yM + nD });
                            }
                            else // ne
                            {
                                newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM + dM - nD });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM - nW, Y = yM + dM - nD });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM + wM - nW, Y = yM + dM });
                                newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM + dM });
                            }
                        }
                        else
                        {
                            newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM, Bulge = 0.0 });
                            newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM, Bulge = 0.0 });
                            newRoom.Vertices.Add(new DynVertex2d { X = xM + wM, Y = yM + dM, Bulge = 0.0 });
                            newRoom.Vertices.Add(new DynVertex2d { X = xM, Y = yM + dM, Bulge = 0.0 });
                        }
                    }
                    state.Rooms.Add(newRoom);

                    if (GetBool(args, "has_door", false))
                    {
                        int dEdge = ResolveRoomEdgeIndex(newRoom, GetStr(args, "door_side") ?? "south", -1);
                        DynVertex2d dva = newRoom.Vertices[dEdge];
                        DynVertex2d dvb = newRoom.Vertices[(dEdge + 1) % newRoom.Vertices.Count];
                        double dSegLen = Math.Max(0.4, Math.Sqrt((dvb.X - dva.X) * (dvb.X - dva.X) + (dvb.Y - dva.Y) * (dvb.Y - dva.Y)));
                        double dw = Math.Max(0.60, Math.Min(2.40, GetDouble(args, "door_width_m", 1.00)));
                        double dOff = GetDouble(args, "door_offset_m", -1.0);
                        double dRatio = dOff >= 0.0 ? Math.Max(0.10, Math.Min(0.90, (dOff + dw * 0.5) / dSegLen)) : GetDouble(args, "door_station_ratio", 0.28);
                        DynOpeningRecord dOp = new DynOpeningRecord();
                        dOp.OpeningId = "D" + (state.Openings.Count + 1);
                        dOp.Kind = "door";
                        dOp.WidthM = dw;
                        double dThk = GetDouble(args, "door_thickness_m", -1.0);
                        if (dThk > 0.05) { dOp.WallThicknessM = dThk; dOp.CustomThickness = true; }
                        else { dOp.WallThicknessM = tW; }
                        dOp.FlipHinge = GetBool(args, "door_hinge_end", false);
                        dOp.FlipSwing = GetBool(args, "door_swing_out", false);
                        dOp.RoomId = newRoom.RoomId;
                        dOp.SegmentIndex = dEdge;
                        dOp.StationRatio = dRatio;
                        dOp.X = dva.X + (dvb.X - dva.X) * dRatio;
                        dOp.Y = dva.Y + (dvb.Y - dva.Y) * dRatio;
                        state.Openings.Add(dOp);
                    }

                    if (GetBool(args, "has_window", false))
                    {
                        int wEdge = ResolveRoomEdgeIndex(newRoom, GetStr(args, "window_side") ?? "north", -1);
                        DynVertex2d wva = newRoom.Vertices[wEdge];
                        DynVertex2d wvb = newRoom.Vertices[(wEdge + 1) % newRoom.Vertices.Count];
                        double wSegLen = Math.Max(0.4, Math.Sqrt((wvb.X - wva.X) * (wvb.X - wva.X) + (wvb.Y - wva.Y) * (wvb.Y - wva.Y)));
                        double ww = Math.Max(0.50, Math.Min(4.50, GetDouble(args, "window_width_m", 1.50)));
                        double wOff = GetDouble(args, "window_offset_m", -1.0);
                        double wRatio = wOff >= 0.0 ? Math.Max(0.10, Math.Min(0.90, (wOff + ww * 0.5) / wSegLen)) : GetDouble(args, "window_station_ratio", 0.50);
                        DynOpeningRecord wOp = new DynOpeningRecord();
                        wOp.OpeningId = "W" + (state.Openings.Count + 1);
                        wOp.Kind = "window";
                        wOp.WidthM = ww;
                        double wThk = GetDouble(args, "window_thickness_m", -1.0);
                        if (wThk > 0.05) { wOp.WallThicknessM = wThk; wOp.CustomThickness = true; }
                        else { wOp.WallThicknessM = tW; }
                        wOp.RoomId = newRoom.RoomId;
                        wOp.SegmentIndex = wEdge;
                        wOp.StationRatio = wRatio;
                        wOp.X = wva.X + (wvb.X - wva.X) * wRatio;
                        wOp.Y = wva.Y + (wvb.Y - wva.Y) * wRatio;
                        state.Openings.Add(wOp);
                    }
                }
                else if (action == "add_notch_u")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                    if (rm == null || rm.Vertices.Count < 3) return Err("الغرفة المطلوبة غير موجودة.");
                    int edgeIdx = ResolveRoomEdgeIndex(rm, GetStr(args, "side"), GetInt(args, "edge_index", -1));
                    int n = rm.Vertices.Count;
                    DynVertex2d a = rm.Vertices[edgeIdx];
                    DynVertex2d b = rm.Vertices[(edgeIdx + 1) % n];
                    double dx = b.X - a.X, dy = b.Y - a.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    double notchW = Math.Max(0.40, Math.Min(len - 0.30, GetDouble(args, "width_m", Math.Min(1.50, len * 0.40))));
                    double notchD = Math.Max(0.20, GetDouble(args, "depth_m", 0.80));
                    bool inward = GetBool(args, "inward", true);
                    double offsetM = GetDouble(args, "offset_m", (len - notchW) * 0.5);
                    offsetM = Math.Max(0.15, Math.Min(len - notchW - 0.15, offsetM));

                    double ux = dx / Math.Max(1e-6, len), uy = dy / Math.Max(1e-6, len);
                    List<Point2d> pts2 = new List<Point2d>();
                    for (int vi = 0; vi < n; vi++) pts2.Add(new Point2d(rm.Vertices[vi].X, rm.Vertices[vi].Y));
                    Point2d cen = ComputePolygonCentroidM(pts2);
                    double mx = (a.X + b.X) * 0.5, my = (a.Y + b.Y) * 0.5;
                    double nx = -uy, ny = ux;
                    double signToIn = ((cen.X - mx) * nx + (cen.Y - my) * ny) >= 0.0 ? 1.0 : -1.0;
                    double dirMult = inward ? signToIn : -signToIn;
                    double sx = nx * dirMult * notchD;
                    double sy = ny * dirMult * notchD;

                    DynVertex2d p1 = new DynVertex2d { X = a.X + ux * offsetM, Y = a.Y + uy * offsetM, Bulge = 0.0 };
                    DynVertex2d p2 = new DynVertex2d { X = p1.X + sx, Y = p1.Y + sy, Bulge = 0.0 };
                    DynVertex2d p3 = new DynVertex2d { X = a.X + ux * (offsetM + notchW) + sx, Y = a.Y + uy * (offsetM + notchW) + sy, Bulge = 0.0 };
                    DynVertex2d p4 = new DynVertex2d { X = a.X + ux * (offsetM + notchW), Y = a.Y + uy * (offsetM + notchW), Bulge = 0.0 };
                    a.Bulge = 0.0;
                    rm.Vertices.InsertRange(edgeIdx + 1, new DynVertex2d[] { p1, p2, p3, p4 });
                    UpdateRoomControlPolyVertices(db, rm, unitsPerM);
                }
                else if (action == "set_edge_curve")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                    if (rm == null || rm.Vertices.Count < 3) return Err("الغرفة المطلوبة غير موجودة.");
                    int edgeIdx = ResolveRoomEdgeIndex(rm, GetStr(args, "side"), GetInt(args, "edge_index", -1));
                    int n = rm.Vertices.Count;
                    DynVertex2d a = rm.Vertices[edgeIdx];
                    DynVertex2d b = rm.Vertices[(edgeIdx + 1) % n];
                    double dx = b.X - a.X, dy = b.Y - a.Y;
                    double chord = Math.Sqrt(dx * dx + dy * dy);
                    double? explicitBulge = GetNullableDouble(args, "bulge");
                    if (explicitBulge.HasValue)
                    {
                        a.Bulge = explicitBulge.Value;
                    }
                    else
                    {
                        double sagitta = GetDouble(args, "sagitta_m", 0.60);
                        bool outward = GetBool(args, "outward", true);
                        double bulgeVal = (2.0 * Math.Abs(sagitta)) / Math.Max(0.10, chord);
                        List<Point2d> pts2 = new List<Point2d>();
                        for (int vi = 0; vi < n; vi++) pts2.Add(new Point2d(rm.Vertices[vi].X, rm.Vertices[vi].Y));
                        Point2d cen = ComputePolygonCentroidM(pts2);
                        double mx = (a.X + b.X) * 0.5, my = (a.Y + b.Y) * 0.5;
                        // Positive bulge bows to the right of vector A->B: (dy, -dx)
                        double rightDot = dy * (mx - cen.X) + (-dx) * (my - cen.Y);
                        double sign = (rightDot >= 0.0) ? (outward ? 1.0 : -1.0) : (outward ? -1.0 : 1.0);
                        a.Bulge = Math.Max(-1.5, Math.Min(1.5, sign * bulgeVal));
                    }
                    UpdateRoomControlPolyVertices(db, rm, unitsPerM);
                }
                else if (action == "add_vertex")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                    if (rm == null || rm.Vertices.Count < 3) return Err("الغرفة المطلوبة غير موجودة.");
                    int rIdx = state.Rooms.IndexOf(rm);
                    int edgeIdx = ResolveRoomEdgeIndex(rm, GetStr(args, "side"), GetInt(args, "edge_index", -1));
                    double splitFrac = GetDouble(args, "split_ratio", 0.50);
                    InsertWallPointM(db, state, rIdx, edgeIdx, splitFrac, unitsPerM);
                }
                else if (action == "remove_vertex")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                    if (rm == null || rm.Vertices.Count <= 3) return Err("لا يمكن حذف نقطة من شكل ثلاثي أساسي.");
                    int rIdx = state.Rooms.IndexOf(rm);
                    int vIdx = GetInt(args, "vertex_index", 0);
                    RemoveWallPointM(db, state, rIdx, vIdx, unitsPerM);
                }
                else if (action == "modify_opening_at")
                {
                    double pxM = GetDouble(args, "x", 0.0);
                    double pyM = GetDouble(args, "y", 0.0);
                    string targetId = GetStr(args, "opening_id") ?? "";
                    DynOpeningRecord targetOp = null;
                    double bestD = 2.0;
                    for (int oi = 0; oi < state.Openings.Count; oi++)
                    {
                        DynOpeningRecord cand = state.Openings[oi];
                        if (!string.IsNullOrEmpty(targetId) && string.Equals(cand.OpeningId, targetId, StringComparison.OrdinalIgnoreCase))
                        {
                            targetOp = cand;
                            break;
                        }
                        double d = Math.Sqrt((cand.X - pxM) * (cand.X - pxM) + (cand.Y - pyM) * (cand.Y - pyM));
                        if (d < bestD) { bestD = d; targetOp = cand; }
                    }
                    if (targetOp == null) return Err("لم يتم العثور على باب أو شباك عند هذه النقطة.");
                    if (GetBool(args, "delete", false))
                    {
                        if (!string.IsNullOrEmpty(targetOp.BlockRefHandle))
                        {
                            using (Transaction trDel = db.TransactionManager.StartTransaction())
                            {
                                EraseDynHandles(db, trDel, new List<string> { targetOp.BlockRefHandle }, erasedIds);
                                trDel.Commit();
                            }
                        }
                        state.Openings.Remove(targetOp);
                    }
                    else
                    {
                        if (args.ContainsKey("width_m")) targetOp.WidthM = Math.Max(0.40, Math.Min(6.00, GetDouble(args, "width_m", targetOp.WidthM)));
                        if (args.ContainsKey("wall_thickness_m") || args.ContainsKey("thickness_m") || args.ContainsKey("frame_thickness_m"))
                        {
                            double opT = GetDouble(args, "thickness_m", GetDouble(args, "wall_thickness_m", GetDouble(args, "frame_thickness_m", targetOp.WallThicknessM)));
                            targetOp.WallThicknessM = Math.Max(0.06, Math.Min(0.60, opT));
                            targetOp.CustomThickness = true;
                        }
                        if (GetBool(args, "toggle_flip_swing", false)) targetOp.FlipSwing = !targetOp.FlipSwing;
                        if (GetBool(args, "toggle_flip_hinge", false)) targetOp.FlipHinge = !targetOp.FlipHinge;
                    }
                }
                else if (action == "set_wall_thickness")
                {
                    double newT = Math.Max(0.08, Math.Min(0.60, GetDouble(args, "wall_thickness_m", 0.20)));
                    string targetRoom = GetStr(args, "room_name");
                    int targetEdge = GetInt(args, "edge_index", -1);
                    if (!string.IsNullOrWhiteSpace(targetRoom))
                    {
                        DynRoomRecord rm = FindDynRoom(state, targetRoom);
                        if (rm == null) return Err("الغرفة المطلوبة غير موجودة.");
                        int rIdx = state.Rooms.IndexOf(rm);
                        if (targetEdge >= 0 && rm.Vertices.Count >= 3)
                        {
                            bool applyShared = GetBool(args, "apply_shared", true);
                            List<int[]> edges = applyShared
                                ? FindSharedWallEdgesM(state, rIdx, targetEdge)
                                : new List<int[]> { new int[] { rIdx, targetEdge } };
                            for (int ei = 0; ei < edges.Count; ei++)
                            {
                                DynRoomRecord er = state.Rooms[edges[ei][0]];
                                EnsureRoomEdgeThicknessCount(er);
                                int eIdx = ((edges[ei][1] % er.Vertices.Count) + er.Vertices.Count) % er.Vertices.Count;
                                er.EdgeThicknessesM[eIdx] = newT;
                            }
                            state.ActiveDimRoomId = rm.RoomId;
                            state.ActiveDimEdgeIdx = targetEdge;
                        }
                        else
                        {
                            rm.WallThicknessM = newT;
                            rm.EdgeThicknessesM.Clear();
                        }
                    }
                    else
                    {
                        state.DefaultExtWallThicknessM = newT;
                        state.DefaultIntWallThicknessM = newT;
                        for (int i = 0; i < state.Rooms.Count; i++)
                        {
                            state.Rooms[i].WallThicknessM = newT;
                            state.Rooms[i].EdgeThicknessesM.Clear();
                        }
                    }
                }
                else if (action == "add_door" || action == "modify_door" || action == "add_window" || action == "modify_window")
                {
                    bool isWin = action.Contains("window");
                    bool isMod = action.StartsWith("modify");
                    DynOpeningRecord op = isMod ? FindDynOpening(state, GetStr(args, "opening_id"), isWin ? "window" : "door") : null;
                    if (!isMod || op == null)
                    {
                        op = new DynOpeningRecord();
                        op.OpeningId = (isWin ? "W" : "D") + (state.Openings.Count + 1);
                        op.Kind = isWin ? "window" : "door";
                        op.WidthM = isWin ? 1.50 : 0.90;
                        op.WallThicknessM = state.DefaultExtWallThicknessM;
                        state.Openings.Add(op);
                    }

                    if (args.ContainsKey("width_m")) op.WidthM = Math.Max(0.45, Math.Min(4.50, GetDouble(args, "width_m", op.WidthM)));
                    if (args.ContainsKey("wall_thickness_m") || args.ContainsKey("thickness_m") || args.ContainsKey("frame_thickness_m"))
                    {
                        double opT = GetDouble(args, "thickness_m", GetDouble(args, "wall_thickness_m", GetDouble(args, "frame_thickness_m", op.WallThicknessM)));
                        op.WallThicknessM = Math.Max(0.06, Math.Min(0.60, opT));
                        op.CustomThickness = true;
                    }
                    if (args.ContainsKey("flip_swing")) op.FlipSwing = GetBool(args, "flip_swing", op.FlipSwing);
                    if (args.ContainsKey("flip_hinge")) op.FlipHinge = GetBool(args, "flip_hinge", op.FlipHinge);

                    double? argX = GetNullableDouble(args, "x");
                    double? argY = GetNullableDouble(args, "y");
                    if (argX.HasValue && argY.HasValue)
                    {
                        op.X = argX.Value;
                        op.Y = argY.Value;
                    }
                    else if (!isMod || args.ContainsKey("room_name") || args.ContainsKey("side") || args.ContainsKey("offset_m") || args.ContainsKey("station_ratio"))
                    {
                        DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                        if (rm != null && rm.Vertices.Count >= 3)
                        {
                            int edgeIdx = ResolveRoomEdgeIndex(rm, GetStr(args, "side"), GetInt(args, "edge_index", -1));
                            DynVertex2d va = rm.Vertices[edgeIdx];
                            DynVertex2d vb = rm.Vertices[(edgeIdx + 1) % rm.Vertices.Count];
                            double ratio = GetDouble(args, "station_ratio", 0.50);
                            double? offM = GetNullableDouble(args, "offset_m");
                            if (offM.HasValue)
                            {
                                double segL = Math.Max(0.20, Math.Sqrt((vb.X - va.X) * (vb.X - va.X) + (vb.Y - va.Y) * (vb.Y - va.Y)));
                                ratio = Math.Max(0.05, Math.Min(0.95, offM.Value / segL));
                            }
                            op.X = va.X + (vb.X - va.X) * ratio;
                            op.Y = va.Y + (vb.Y - va.Y) * ratio;
                            op.RoomId = rm.RoomId;
                            op.SegmentIndex = edgeIdx;
                            op.StationRatio = ratio;
                        }
                    }
                }
                else if (action == "add_column")
                {
                    DynColumnRecord col = new DynColumnRecord();
                    col.ColumnId = "C" + (state.Columns.Count + 1);
                    col.X = GetDouble(args, "x", 0.0);
                    col.Y = GetDouble(args, "y", 0.0);
                    col.WidthM = Math.Max(0.15, GetDouble(args, "width_m", 0.30));
                    col.DepthM = Math.Max(0.15, GetDouble(args, "depth_m", 0.50));
                    col.AngleRad = GetDouble(args, "angle_deg", 0.0) * Math.PI / 180.0;
                    state.Columns.Add(col);
                }
                else if (action == "clone_or_mirror_rooms")
                {
                    List<string> targetNames = GetStringList(args, "room_names");
                    if (targetNames.Count == 0 && !string.IsNullOrWhiteSpace(GetStr(args, "room_name")))
                        targetNames.Add(GetStr(args, "room_name"));
                    List<DynRoomRecord> srcRooms = new List<DynRoomRecord>();
                    if (targetNames.Count > 0)
                    {
                        for (int ti = 0; ti < targetNames.Count; ti++)
                        {
                            DynRoomRecord fr = FindDynRoom(state, targetNames[ti]);
                            if (fr != null && !srcRooms.Contains(fr)) srcRooms.Add(fr);
                        }
                    }
                    else
                    {
                        srcRooms.AddRange(state.Rooms);
                    }
                    if (srcRooms.Count == 0) return Err("لا توجد غرف لنسخها أو عكسها.");

                    double gx0 = double.MaxValue, gy0 = double.MaxValue, gx1 = double.MinValue, gy1 = double.MinValue;
                    for (int si = 0; si < srcRooms.Count; si++)
                    {
                        double x0, y0, x1, y1;
                        ComputeRoomBoundsM(srcRooms[si], out x0, out y0, out x1, out y1);
                        if (x0 < gx0) gx0 = x0; if (y0 < gy0) gy0 = y0;
                        if (x1 > gx1) gx1 = x1; if (y1 > gy1) gy1 = y1;
                    }
                    bool mirrorX = GetBool(args, "mirror_x", false);
                    bool mirrorY = GetBool(args, "mirror_y", false);
                    double dxOff = GetDouble(args, "offset_x_m", mirrorX ? (gx1 - gx0) : (gx1 - gx0));
                    double dyOff = GetDouble(args, "offset_y_m", 0.0);

                    for (int si = 0; si < srcRooms.Count; si++)
                    {
                        DynRoomRecord src = srcRooms[si];
                        DynRoomRecord copy = new DynRoomRecord();
                        copy.RoomId = "R" + (state.Rooms.Count + 1);
                        copy.Name = src.Name + " (نسخة)";
                        copy.Category = src.Category;
                        copy.WallThicknessM = src.WallThicknessM;
                        for (int vi = 0; vi < src.Vertices.Count; vi++)
                        {
                            double vx = src.Vertices[vi].X;
                            double vy = src.Vertices[vi].Y;
                            double vb = src.Vertices[vi].Bulge;
                            if (mirrorX) { vx = gx1 + (gx1 - vx); vb = -vb; }
                            else vx += dxOff;
                            if (mirrorY) { vy = gy1 + (gy1 - vy); vb = -vb; }
                            else vy += dyOff;
                            copy.Vertices.Add(new DynVertex2d { X = vx, Y = vy, Bulge = vb });
                        }
                        if (mirrorX ^ mirrorY) copy.Vertices.Reverse();
                        state.Rooms.Add(copy);
                    }
                }
                else if (action == "move_wall")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                    if (rm == null || rm.Vertices.Count < 3) return Err("الغرفة المطلوبة غير موجودة.");
                    int rIdx = state.Rooms.IndexOf(rm);
                    int edgeIdx = ResolveRoomEdgeIndex(rm, GetStr(args, "side"), GetInt(args, "edge_index", -1));
                    double ux, uy, nx, ny, segLen;
                    bool isHoriz, isVert;
                    ComputeWallEdgeUnitNormalM(rm, edgeIdx, out ux, out uy, out nx, out ny, out segLen, out isHoriz, out isVert);

                    double dxM = GetDouble(args, "dx_m", 0.0);
                    double dyM = GetDouble(args, "dy_m", 0.0);
                    double deltaM = GetDouble(args, "delta_m", 0.0);
                    if (Math.Abs(dxM) < 1e-6 && Math.Abs(dyM) < 1e-6 && Math.Abs(deltaM) > 1e-6)
                    {
                        dxM = nx * deltaM;
                        dyM = ny * deltaM;
                    }
                    // Strictly orthogonal lock when wall is horizontal (Y only) or vertical (X only)
                    if (isHoriz) dxM = 0.0;
                    else if (isVert) dyM = 0.0;

                    bool includeShared = GetBool(args, "move_shared", true);
                    List<int[]> edges = includeShared
                        ? FindSharedWallEdgesM(state, rIdx, edgeIdx)
                        : new List<int[]> { new int[] { rIdx, edgeIdx } };
                    ShiftWallEdgesOrthogonalM(db, state, edges, dxM, dyM, unitsPerM);
                    state.ActiveDimRoomId = rm.RoomId;
                    state.ActiveDimEdgeIdx = edgeIdx;
                }
                else if (action == "split_wall")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                    if (rm == null || rm.Vertices.Count < 3) return Err("الغرفة المطلوبة غير موجودة.");
                    int rIdx = state.Rooms.IndexOf(rm);
                    int edgeIdx = ResolveRoomEdgeIndex(rm, GetStr(args, "side"), GetInt(args, "edge_index", -1));
                    double ux, uy, nx, ny, segLen;
                    bool isHoriz, isVert;
                    ComputeWallEdgeUnitNormalM(rm, edgeIdx, out ux, out uy, out nx, out ny, out segLen, out isHoriz, out isVert);

                    double splitFrac = GetDouble(args, "split_ratio", 0.5);
                    bool moveSecond = GetBool(args, "move_second_half", true);
                    double stepDx = GetDouble(args, "dx_m", 0.0);
                    double stepDy = GetDouble(args, "dy_m", 0.0);
                    double stepDepth = GetDouble(args, "depth_m", 1.00);
                    if (Math.Abs(stepDx) < 1e-6 && Math.Abs(stepDy) < 1e-6)
                    {
                        stepDx = nx * stepDepth;
                        stepDy = ny * stepDepth;
                    }
                    if (isHoriz) stepDx = 0.0;
                    else if (isVert) stepDy = 0.0;

                    SplitWallSegmentForLStepM(db, state, rIdx, edgeIdx, splitFrac, moveSecond, stepDx, stepDy, unitsPerM);
                }
                else if (action == "move_room")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                    if (rm == null || rm.Vertices.Count < 3) return Err("الغرفة المطلوبة غير موجودة.");
                    double dxM = GetDouble(args, "dx_m", 0.0);
                    double dyM = GetDouble(args, "dy_m", 0.0);
                    for (int vi = 0; vi < rm.Vertices.Count; vi++)
                    {
                        rm.Vertices[vi].X += dxM;
                        rm.Vertices[vi].Y += dyM;
                    }
                    for (int oi = 0; oi < state.Openings.Count; oi++)
                    {
                        if (string.Equals(state.Openings[oi].RoomId, rm.RoomId, StringComparison.OrdinalIgnoreCase))
                        {
                            state.Openings[oi].X += dxM;
                            state.Openings[oi].Y += dyM;
                        }
                    }
                    UpdateRoomControlPolyVertices(db, rm, unitsPerM);
                }
                else if (action == "rotate_room")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name"));
                    if (rm == null || rm.Vertices.Count < 3) return Err("الغرفة المطلوبة غير موجودة.");
                    int rIdx = state.Rooms.IndexOf(rm);
                    double angDeg = GetDouble(args, "angle_deg", 90.0);
                    double rx0, ry0, rx1, ry1;
                    ComputeRoomBoundsM(rm, out rx0, out ry0, out rx1, out ry1);
                    double cx = (rx0 + rx1) * 0.5;
                    double cy = (ry0 + ry1) * 0.5;
                    RotateRoomAroundOriginM(db, state, rIdx, cx, cy, cx, cy, angDeg * Math.PI / 180.0, unitsPerM);
                }
                else if (action == "rename_room")
                {
                    DynRoomRecord rm = FindDynRoom(state, GetStr(args, "room_name") ?? GetStr(args, "room_id"));
                    if (rm == null) return Err("الغرفة المطلوبة غير موجودة.");
                    string newName = (GetStr(args, "new_name") ?? GetStr(args, "name") ?? "").Trim();
                    if (string.IsNullOrEmpty(newName)) return Err("الاسم الجديد للغرفة مطلوب.");
                    rm.Name = newName;
                    rm.Category = NormalizeArchCategory(GetStr(args, "category"), newName);
                    rm.LastGeometrySig = "";
                }
                else if (action == "clear_active_dim")
                {
                    state.ActiveDimRoomId = "";
                    state.ActiveDimEdgeIdx = -1;
                }
                else
                {
                    return Err("Unknown dynamic_architecture action '" + action + "'. Use convert_in_place, add_room, move_wall, split_wall, move_room, add_notch_u, set_edge_curve, set_wall_thickness, add_door, modify_door, add_window, modify_window, add_column, clone_or_mirror_rooms, sync_dynamic, clear_active_dim, bake_and_freeze, restore_original, or status.");
                }
            }
            }
            finally
            {
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.EndInternalSync();
#endif
            }

            if (state.Rooms.Count > 0)
            {
                RebuildFusedDynamicArchitecture(doc, state, createdIds, erasedIds, false);
#if !PANEL_MFG_STANDALONE
                DynamicArchCommands.EnsureDynamicArchReactor(doc);
                DynamicArchCommands.EnsureMultiFunctionalGripsEnabled();
                if (action == "add_room" || action == "convert_in_place")
                    DynamicArchCommands.ShowQuickBarIfInteractive(doc);
                if (action == "add_room" || GetBool(args, "select_room", false))
                {
                    try
                    {
                        Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("GRIPS", 2);
                        Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("PICKFIRST", 1);
                        List<ObjectId> selIds = new List<ObjectId>();
                        using (Transaction trSel = db.TransactionManager.StartTransaction())
                        {
                            for (int wi = 0; wi < state.GeneratedWallHandles.Count; wi++)
                            {
                                ObjectId wid = ResolveHandle(db, state.GeneratedWallHandles[wi]);
                                if (!wid.IsNull && !wid.IsErased) selIds.Add(wid);
                            }
                            for (int oi = 0; oi < state.Openings.Count; oi++)
                            {
                                ObjectId oid = ResolveHandle(db, state.Openings[oi].BlockRefHandle);
                                if (!oid.IsNull && !oid.IsErased) selIds.Add(oid);
                            }
                            trSel.Commit();
                        }
                        if (selIds.Count > 0)
                            doc.Editor.SetImpliedSelection(selIds.ToArray());
                        if (GetBool(args, "zoom", false) && state.Rooms.Count > 0)
                        {
                            double zx0 = double.MaxValue, zy0 = double.MaxValue, zx1 = double.MinValue, zy1 = double.MinValue;
                            for (int ri = 0; ri < state.Rooms.Count; ri++)
                            {
                                double rx0, ry0, rx1, ry1;
                                ComputeRoomBoundsM(state.Rooms[ri], out rx0, out ry0, out rx1, out ry1);
                                if (rx0 < zx0) zx0 = rx0; if (ry0 < zy0) zy0 = ry0;
                                if (rx1 > zx1) zx1 = rx1; if (ry1 > zy1) zy1 = ry1;
                            }
                            if (zx0 < zx1 && zy0 < zy1)
                            {
                                double pad = Math.Max(0.4, state.DefaultExtWallThicknessM * 2.0);
                                Extents3d zExt = new Extents3d(
                                    new Point3d((zx0 - pad) * unitsPerM, (zy0 - pad) * unitsPerM, 0.0),
                                    new Point3d((zx1 + pad) * unitsPerM, (zy1 + pad) * unitsPerM, 0.0));
                                ZoomToExtents3d(doc, zExt, 1.35);
                            }
                        }
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DynArch.PreSelectArrows", ex); }
                }
#endif
            }

            if (createdIds.Count > 0 || erasedIds.Count > 0)
            {
                CadUndoEntry undo = new CadUndoEntry();
                undo.ToolName = "dynamic_architecture";
                undo.Summary = "Dynamic Architecture (" + action + ", " + state.Rooms.Count + " rooms, " + state.Openings.Count + " openings)";
                undo.CreatedIds.AddRange(createdIds);
                undo.ErasedIds.AddRange(erasedIds);
                PushUndoEntry(doc, undo);
            }

            return BuildDynArchStatusResult(state, action, createdIds.Count, erasedIds.Count);
        }
    }
}
