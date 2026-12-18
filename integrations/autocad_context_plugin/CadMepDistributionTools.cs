using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AIEngineer.AutoCAD
{
    internal static partial class CadToolExecutor
    {
        private sealed class MepPointPlacement
        {
            public string RoomId = "";
            public string RoomName = "";
            public string BlockName = "";
            public string Kind = ""; // switch, socket, socket_wp, socket_med, ac_20a, heavy_3ph
            public Point2d PosM;
            public double RotRad;
            public double LoadVa;
            public string CircuitTag = "";
            public string Handle = "";
        }

        private sealed class MepSpacePreset
        {
            public string Category;
            public int GeneralSockets;
            public double GeneralSocketVa;
            public bool WetRated;
            public bool IncludeAcOrHeavy;
            public double HeavyVa;
            public int HeavyBreakerA;
            public string HeavyCable;
            public bool IsThreePhase;
            public bool CriticalIpsMedical;
            public bool EmergencyLighting;
        }

        // Extensible building-space MEP preset table: add new room rules (schools, hospitals, labs, etc.) as a single entry below.
        private static readonly MepSpacePreset[] s_mepSpacePresets = new MepSpacePreset[]
        {
            // Hospital / Healthcare (IEC 60364-7-710)
            new MepSpacePreset { Category = "operating_room", GeneralSockets = 6, GeneralSocketVa = 500.0, WetRated = true, IncludeAcOrHeavy = true, HeavyVa = 3500.0, HeavyBreakerA = 25, HeavyCable = "3x4mm2 Cu/XLPE (IPS/UPS)", CriticalIpsMedical = true, EmergencyLighting = true },
            new MepSpacePreset { Category = "icu", GeneralSockets = 6, GeneralSocketVa = 500.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 2500.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE (IPS/UPS)", CriticalIpsMedical = true, EmergencyLighting = true },
            new MepSpacePreset { Category = "radiology", GeneralSockets = 4, GeneralSocketVa = 400.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 15000.0, HeavyBreakerA = 63, HeavyCable = "4x16mm2+16mm2 PE Cu/XLPE (3P+N+E)", IsThreePhase = true, EmergencyLighting = true },
            new MepSpacePreset { Category = "emergency", GeneralSockets = 5, GeneralSocketVa = 350.0, WetRated = true, IncludeAcOrHeavy = true, HeavyVa = 2500.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE", EmergencyLighting = true },
            new MepSpacePreset { Category = "patient_ward", GeneralSockets = 5, GeneralSocketVa = 300.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 2200.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE", EmergencyLighting = true },
            new MepSpacePreset { Category = "clinic", GeneralSockets = 4, GeneralSocketVa = 300.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 1800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "pharmacy", GeneralSockets = 4, GeneralSocketVa = 350.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 2000.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "nurse_station", GeneralSockets = 4, GeneralSocketVa = 300.0, WetRated = false, IncludeAcOrHeavy = false, EmergencyLighting = true },
            // School / Educational
            new MepSpacePreset { Category = "computer_lab", GeneralSockets = 6, GeneralSocketVa = 400.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 2800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE", EmergencyLighting = true },
            new MepSpacePreset { Category = "science_lab", GeneralSockets = 6, GeneralSocketVa = 400.0, WetRated = true, IncludeAcOrHeavy = true, HeavyVa = 2500.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE", EmergencyLighting = true },
            new MepSpacePreset { Category = "classroom", GeneralSockets = 4, GeneralSocketVa = 250.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 2400.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "library", GeneralSockets = 5, GeneralSocketVa = 250.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 2400.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "teachers_room", GeneralSockets = 4, GeneralSocketVa = 250.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 1800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "admin_office", GeneralSockets = 4, GeneralSocketVa = 250.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 1800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "auditorium", GeneralSockets = 5, GeneralSocketVa = 350.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 3200.0, HeavyBreakerA = 25, HeavyCable = "3x4mm2 Cu/XLPE", EmergencyLighting = true },
            new MepSpacePreset { Category = "canteen", GeneralSockets = 4, GeneralSocketVa = 450.0, WetRated = true, IncludeAcOrHeavy = true, HeavyVa = 2800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            // Residential & Circulation
            new MepSpacePreset { Category = "reception", GeneralSockets = 5, GeneralSocketVa = 250.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 2800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "living", GeneralSockets = 5, GeneralSocketVa = 250.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 2800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "kitchen", GeneralSockets = 4, GeneralSocketVa = 500.0, WetRated = true, IncludeAcOrHeavy = true, HeavyVa = 1800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "bedroom", GeneralSockets = 3, GeneralSocketVa = 250.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 1800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "master_bedroom", GeneralSockets = 3, GeneralSocketVa = 250.0, WetRated = false, IncludeAcOrHeavy = true, HeavyVa = 1800.0, HeavyBreakerA = 20, HeavyCable = "3x4mm2 Cu/XLPE" },
            new MepSpacePreset { Category = "bathroom", GeneralSockets = 1, GeneralSocketVa = 250.0, WetRated = true, IncludeAcOrHeavy = false },
            new MepSpacePreset { Category = "guest_wc", GeneralSockets = 1, GeneralSocketVa = 250.0, WetRated = true, IncludeAcOrHeavy = false },
            new MepSpacePreset { Category = "ensuite", GeneralSockets = 1, GeneralSocketVa = 250.0, WetRated = true, IncludeAcOrHeavy = false },
            new MepSpacePreset { Category = "corridor", GeneralSockets = 0, EmergencyLighting = true },
            new MepSpacePreset { Category = "lobby", GeneralSockets = 0, EmergencyLighting = true },
            new MepSpacePreset { Category = "staircase", GeneralSockets = 0, EmergencyLighting = true },
            new MepSpacePreset { Category = "dressing", GeneralSockets = 0 },
            new MepSpacePreset { Category = "storage", GeneralSockets = 0 }
        };

        private static MepSpacePreset ResolveMepSpacePreset(string category)
        {
            string cat = (category ?? "").Trim().ToLowerInvariant();
            for (int i = 0; i < s_mepSpacePresets.Length; i++)
            {
                if (string.Equals(s_mepSpacePresets[i].Category, cat, StringComparison.OrdinalIgnoreCase))
                    return s_mepSpacePresets[i];
            }
            return new MepSpacePreset { Category = cat, GeneralSockets = 3, GeneralSocketVa = 250.0 };
        }

        private static string InferBuildingTypeFromRooms(List<ArchRoomSpec> rooms, string explicitOrState)
        {
            if (explicitOrState == "school" || explicitOrState == "hospital") return explicitOrState;
            for (int i = 0; i < rooms.Count; i++)
            {
                string c = rooms[i].Category;
                if (c == "operating_room" || c == "icu" || c == "patient_ward" || c == "radiology" || c == "pharmacy" || c == "clinic" || c == "emergency" || c == "nurse_station")
                    return "hospital";
                if (c == "classroom" || c == "science_lab" || c == "computer_lab" || c == "library" || c == "teachers_room" || c == "auditorium")
                    return "school";
            }
            return "residential";
        }

        private sealed class MepCircuitRecord
        {
            public string CircuitTag = "";
            public string PanelName = "DB-1";
            public string Discipline = "lighting"; // lighting | power | hvac | critical_ips | emergency
            public string Phase = "R";
            public short ColorIndex = 1;
            public int BreakerAmps = 10;
            public string CableSpec = "2x1.5mm2+1.5mm2 PE Cu/PVC";
            public int PointsCount;
            public double TotalVa;
            public double RouteLengthM;
            public List<string> WireHandles = new List<string>();
            public List<string> BlockHandles = new List<string>();
        }

        private static ObjectId EnsureMepSymbolBlockDef(Database db, Transaction tr, BlockTable bt, string blockName, double scaleU)
        {
            if (bt.Has(blockName)) return bt[blockName];
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = blockName;
            double r = Math.Max(1e-3, 0.14 * scaleU);

            if (blockName.StartsWith("EL_SW", StringComparison.OrdinalIgnoreCase))
            {
                Circle c = new Circle(Point3d.Origin, Vector3d.ZAxis, r);
                c.ColorIndex = 0;
                btr.AppendEntity(c);

                Line stem = new Line(new Point3d(r * 0.707, r * 0.707, 0), new Point3d(r * 2.1, r * 2.1, 0));
                stem.ColorIndex = 0;
                btr.AppendEntity(stem);

                Line flag1 = new Line(new Point3d(r * 2.1, r * 2.1, 0), new Point3d(r * 2.7, r * 1.5, 0));
                flag1.ColorIndex = 0;
                btr.AppendEntity(flag1);

                if (blockName.IndexOf("2G", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Line flag2 = new Line(new Point3d(r * 1.75, r * 1.75, 0), new Point3d(r * 2.35, r * 1.15, 0));
                    flag2.ColorIndex = 0;
                    btr.AppendEntity(flag2);
                }
                else if (blockName.IndexOf("WP", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Circle outer = new Circle(Point3d.Origin, Vector3d.ZAxis, r * 1.45);
                    outer.ColorIndex = 0;
                    btr.AppendEntity(outer);
                }
            }
            else if (blockName.StartsWith("EL_SOCK_AC", StringComparison.OrdinalIgnoreCase))
            {
                double hs = r * 1.25;
                Polyline box = new Polyline();
                box.AddVertexAt(0, new Point2d(-hs, -hs), 0, 0, 0);
                box.AddVertexAt(1, new Point2d(hs, -hs), 0, 0, 0);
                box.AddVertexAt(2, new Point2d(hs, hs), 0, 0, 0);
                box.AddVertexAt(3, new Point2d(-hs, hs), 0, 0, 0);
                box.Closed = true;
                box.ColorIndex = 0;
                btr.AppendEntity(box);

                Circle c = new Circle(Point3d.Origin, Vector3d.ZAxis, r * 0.65);
                c.ColorIndex = 0;
                btr.AppendEntity(c);
            }
            else if (blockName.StartsWith("EL_SOCK", StringComparison.OrdinalIgnoreCase))
            {
                Arc semi = new Arc(Point3d.Origin, r * 1.15, 0.0, Math.PI);
                semi.ColorIndex = 0;
                btr.AppendEntity(semi);

                Line baseLn = new Line(new Point3d(-r * 1.15, 0, 0), new Point3d(r * 1.15, 0, 0));
                baseLn.ColorIndex = 0;
                btr.AppendEntity(baseLn);

                Line p1 = new Line(new Point3d(-r * 0.45, r * 1.05, 0), new Point3d(-r * 0.45, r * 1.75, 0));
                p1.ColorIndex = 0;
                Line p2 = new Line(new Point3d(r * 0.45, r * 1.05, 0), new Point3d(r * 0.45, r * 1.75, 0));
                p2.ColorIndex = 0;
                btr.AppendEntity(p1);
                btr.AppendEntity(p2);

                if (blockName.IndexOf("WP", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Line wp = new Line(new Point3d(-r * 1.3, -r * 0.35, 0), new Point3d(r * 1.3, -r * 0.35, 0));
                    wp.ColorIndex = 0;
                    btr.AppendEntity(wp);
                }
            }
            else if (blockName.StartsWith("EL_DB_PANEL", StringComparison.OrdinalIgnoreCase))
            {
                double hw = 0.35 * scaleU;
                double hd = 0.14 * scaleU;
                Polyline box = new Polyline();
                box.AddVertexAt(0, new Point2d(-hw, -hd), 0, 0, 0);
                box.AddVertexAt(1, new Point2d(hw, -hd), 0, 0, 0);
                box.AddVertexAt(2, new Point2d(hw, hd), 0, 0, 0);
                box.AddVertexAt(3, new Point2d(-hw, hd), 0, 0, 0);
                box.Closed = true;
                box.ColorIndex = 0;
                btr.AppendEntity(box);

                Line diag = new Line(new Point3d(-hw, -hd, 0), new Point3d(hw, hd, 0));
                diag.ColorIndex = 0;
                btr.AppendEntity(diag);
            }

            bt.UpgradeOpen();
            ObjectId defId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);
            return defId;
        }

        private static bool IsCoordinateBlockedByOpening(
            bool isHorizWall,
            double wallCenterM,
            double coordAlongWallM,
            double clearanceM,
            List<ArchDoorOpening> doors,
            List<ArchWindowOpening> windows)
        {
            for (int i = 0; i < doors.Count; i++)
            {
                ArchDoorOpening d = doors[i];
                if (d.IsHorizontalWall == isHorizWall && Math.Abs(d.WallCenterCoord - wallCenterM) < 0.25)
                {
                    if (coordAlongWallM >= d.StartCoord - clearanceM && coordAlongWallM <= d.EndCoord + clearanceM)
                        return true;
                }
            }
            for (int i = 0; i < windows.Count; i++)
            {
                ArchWindowOpening w = windows[i];
                if (w.IsHorizontalWall == isHorizWall && Math.Abs(w.WallCenterCoord - wallCenterM) < 0.25)
                {
                    if (coordAlongWallM >= w.StartCoord - clearanceM && coordAlongWallM <= w.EndCoord + clearanceM)
                        return true;
                }
            }
            return false;
        }

        private static Dictionary<string, object> DesignElectricalFloorplan(Document doc, Dictionary<string, object> args)
        {
            Database db = doc.Database;
            string scope = (GetStr(args, "scope") ?? "all").Trim().ToLowerInvariant();
            bool isSwitchesOnly = (scope == "switches_only" || scope == "switches");
            string panelName = GetStr(args, "panel_name") ?? "DB-1";
            string standard = (GetStr(args, "standard") ?? "ECP").Trim().ToUpperInvariant();
            bool replaceExisting = GetBool(args, "replace_existing", true);
            bool drawSwitches = GetBool(args, "draw_switches", scope != "lighting_only" && scope != "power_only");
            bool drawSockets = GetBool(args, "draw_sockets", !isSwitchesOnly && (scope == "all" || scope == "power_only" || scope == "switches_and_sockets"));
            bool drawPanel = GetBool(args, "draw_panel", isSwitchesOnly || scope == "all" || scope == "power_only" || scope == "lighting_only");
            bool routeCircuits = GetBool(args, "route_circuits", !isSwitchesOnly && scope != "switches_and_sockets");
            bool drawSchedule = GetBool(args, "draw_schedule", !isSwitchesOnly && routeCircuits);
            double symbolScale = Math.Max(0.6, Math.Min(4.0, GetDouble(args, "symbol_scale", 1.0)));
            bool includeBackBoxes = GetBool(args, "include_back_boxes", false);
            bool exportExcel = GetBool(args, "export_excel", false);
            bool zoom = GetBool(args, "zoom", true);

            List<string> reqRoomNames = ExtractStringListArg(args, "room_names");
            string singleRoomFilter = GetStr(args, "room_name");
            if (!string.IsNullOrWhiteSpace(singleRoomFilter)) reqRoomNames.Add(singleRoomFilter.Trim());

            // Ensure live Dynamic Architecture openings, hinge/swing flips, and L-shape room polygons are synced before placing switches/panel
            try { TryRefreshArchPlanStateForMep(doc); }
            catch (System.Exception __swallowedDyn) { CadDiagnosticLog.Warn("CadMepDistributionTools:DynSync", __swallowedDyn); }

            // Step 1: If lighting fixtures are missing and lighting is part of scope, run lighting_design_engine first without tangled loops
            bool defaultAutoLighting = !isSwitchesOnly && (scope == "all" || scope == "lighting_only");
            if (GetBool(args, "auto_place_lighting", defaultAutoLighting))
            {
                bool hasLightingAlready = false;
                using (Transaction chkTr = db.TransactionManager.StartTransaction())
                {
                    BlockTable chkBt = (BlockTable)chkTr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord chkMs = (BlockTableRecord)chkTr.GetObject(chkBt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in chkMs)
                    {
                        Entity ent = chkTr.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent is BlockReference && string.Equals(ent.Layer, "E-LTG-FIXT", StringComparison.OrdinalIgnoreCase))
                        {
                            hasLightingAlready = true;
                            break;
                        }
                    }
                    chkTr.Commit();
                }

                if (!hasLightingAlready || GetBool(args, "recompute_lighting", false))
                {
                    Dictionary<string, object> ltgArgs = new Dictionary<string, object>
                    {
                        { "standard", standard },
                        { "balance_circuits", false }, // clean wiring will be routed by stage D!
                        { "draw_table", false },
                        { "stamp_labels", true },
                        { "replace_existing", replaceExisting },
                        { "zoom", false }
                    };
                    if (reqRoomNames.Count > 0) ltgArgs["room_names"] = reqRoomNames;
                    Dictionary<string, object> ltgRes = LightingDesignEngine(doc, ltgArgs);
                    bool ltgOk = ltgRes != null && ltgRes.ContainsKey("ok") && ltgRes["ok"] is bool && (bool)ltgRes["ok"];
                    if (!ltgOk) return ltgRes;
                }
            }

            ArchPlanState planState = null;
            lock (s_lastCoordLock)
            {
                s_archPlanByDb.TryGetValue(db.UnmanagedObject, out planState);
            }
            string buildingType = NormalizeBuildingType(
                GetStr(args, "building_type") ?? GetStr(args, "type") ?? (planState != null ? planState.BuildingType : "residential"),
                args);

            double unitsPerM = 1.0;
            List<ArchRoomSpec> allRooms = new List<ArchRoomSpec>();
            List<ArchDoorOpening> allDoors = new List<ArchDoorOpening>();
            List<ArchWindowOpening> allWindows = new List<ArchWindowOpening>();
            double tWall = 0.20;

            List<ObjectId> createdIds = new List<ObjectId>();
            List<ObjectId> erasedIds = new List<ObjectId>();
            List<MepPointPlacement> switches = new List<MepPointPlacement>();
            List<MepPointPlacement> sockets = new List<MepPointPlacement>();
            List<MepCircuitRecord> circuits = new List<MepCircuitRecord>();
            Extents3d? mainDrawingExt = null;
            Extents3d? tableExt = null;
            Point2d dbPosM = new Point2d(0, 0);

            bool switchedToModel = false;
            try { if (!db.TileMode) { db.TileMode = true; switchedToModel = true; } } catch (System.Exception __swallowed1) { CadDiagnosticLog.Warn("CadMepDistributionTools:L327", __swallowed1); }

            using (DocumentLock docLock = doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    Dictionary<string, bool> layerHiddenFlags = BuildLayerHiddenMap(db, tr);

                    bool scInf;
                    string scWarn;
                    unitsPerM = ResolveLightingUnitsPerMeter(db, ms, tr, layerHiddenFlags, out scInf, out scWarn);
                    if (planState != null && planState.Rooms.Count > 0 && planState.UnitsPerM > 1e-6)
                        unitsPerM = planState.UnitsPerM;
                    if (unitsPerM <= 1e-9) unitsPerM = 1.0;

                    if (planState != null && planState.Rooms.Count > 0)
                    {
                        allRooms.AddRange(planState.Rooms);
                        allDoors.AddRange(planState.Doors);
                        allWindows.AddRange(planState.Windows);
                        tWall = planState.WallThicknessM;
                    }
                    else
                    {
                        // Recover rooms directly from ModelSpace polylines (A-ROOMS / closed polygons)
                        List<string> availNames;
                        List<RoomPolygonInfo> polyRooms = ExtractClosedRoomsFromModelSpace(doc, db, ms, tr, layerHiddenFlags, unitsPerM, new Dictionary<string, object>(), out availNames);
                        for (int i = 0; i < polyRooms.Count; i++)
                        {
                            RoomPolygonInfo pr = polyRooms[i];
                            allRooms.Add(new ArchRoomSpec
                            {
                                Id = pr.Id,
                                Name = pr.Name,
                                Category = NormalizeArchCategory("", pr.Name),
                                X0 = pr.MinXm,
                                Y0 = pr.MinYm,
                                X1 = pr.MaxXm,
                                Y1 = pr.MaxYm,
                                Handle = pr.Handle
                            });
                        }
                    }

                    if (allRooms.Count == 0)
                    {
                        tr.Commit();
                        return Err("لم يتم العثور على غرف معمارية صالحة (A-ROOMS أو Closed Polylines). شغّل `design_architectural_floorplan` أولاً.");
                    }
                    buildingType = InferBuildingTypeFromRooms(allRooms, buildingType);

                    // Filter target rooms if room_name / room_names provided
                    List<ArchRoomSpec> targetRooms = new List<ArchRoomSpec>();
                    for (int i = 0; i < allRooms.Count; i++)
                    {
                        if (reqRoomNames.Count == 0)
                        {
                            targetRooms.Add(allRooms[i]);
                        }
                        else
                        {
                            RoomPolygonInfo probe = new RoomPolygonInfo { Id = allRooms[i].Id, Name = allRooms[i].Name };
                            if (RoomMatchesNameFilter(probe, reqRoomNames))
                                targetRooms.Add(allRooms[i]);
                        }
                    }
                    if (targetRooms.Count == 0)
                    {
                        tr.Commit();
                        return Err("لم يتم العثور على غرفة مطابقة لـ '" + string.Join(", ", reqRoomNames.ToArray()) + "'.");
                    }

                    // Collect existing lighting fixtures grouped per room
                    Dictionary<string, List<KeyValuePair<string, Point2d>>> fixturesByRoom = new Dictionary<string, List<KeyValuePair<string, Point2d>>>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < allRooms.Count; i++)
                        fixturesByRoom[allRooms[i].Id] = new List<KeyValuePair<string, Point2d>>();

                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        if (!IsAiAnnotationLayer(ent.Layer))
                        {
                            try
                            {
                                Extents3d ex = ent.GeometricExtents;
                                if (IsFiniteBounds(ex))
                                {
                                    if (!mainDrawingExt.HasValue) mainDrawingExt = ex;
                                    else { Extents3d m = mainDrawingExt.Value; m.AddExtents(ex); mainDrawingExt = m; }
                                }
                            }
                            catch (System.Exception __swallowed2) { CadDiagnosticLog.Warn("CadMepDistributionTools:L419", __swallowed2); }
                        }

                        BlockReference br = ent as BlockReference;
                        if (br != null && string.Equals(br.Layer, "E-LTG-FIXT", StringComparison.OrdinalIgnoreCase))
                        {
                            double fx = br.Position.X / unitsPerM;
                            double fy = br.Position.Y / unitsPerM;
                            for (int r = 0; r < allRooms.Count; r++)
                            {
                                ArchRoomSpec rm = allRooms[r];
                                if (fx >= rm.X0 - 0.1 && fx <= rm.X1 + 0.1 && fy >= rm.Y0 - 0.1 && fy <= rm.Y1 + 0.1)
                                {
                                    fixturesByRoom[rm.Id].Add(new KeyValuePair<string, Point2d>(br.Handle.ToString(), new Point2d(fx, fy)));
                                    break;
                                }
                            }
                        }
                    }

                    string lSw = EnsureLayerSafe(db, tr, "E-LTG-SW", 3, "Continuous");
                    string lSwBox = EnsureLayerSafe(db, tr, "E-LTG-SW-BOX", 1, "Continuous");
                    string lLtgWire = EnsureLayerSafe(db, tr, "E-LTG-WIRE", 1, "Continuous");
                    string lSock = EnsureLayerSafe(db, tr, "E-PWR-SOCK", 6, "Continuous");
                    string lPwrWire = EnsureLayerSafe(db, tr, "E-PWR-WIRE", 4, "Continuous");
                    string lPanel = EnsureLayerSafe(db, tr, "E-PANEL", 1, "Continuous");
                    string lMepText = EnsureLayerSafe(db, tr, "_AI_MEP_LABELS", 7, "Continuous");

                    if (replaceExisting && reqRoomNames.Count == 0)
                    {
                        HashSet<string> clrLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { lMepText };
                        if (drawSwitches)
                        {
                            clrLayers.Add(lSw);
                            clrLayers.Add(lSwBox);
                        }
                        if (drawSockets || isSwitchesOnly || scope == "lighting_only" || (args.ContainsKey("draw_sockets") && !drawSockets))
                            clrLayers.Add(lSock);
                        if (drawPanel) clrLayers.Add(lPanel);
                        if (routeCircuits && (scope == "all" || scope == "lighting_only")) clrLayers.Add(lLtgWire);
                        if (routeCircuits && (scope == "all" || scope == "power_only")) clrLayers.Add(lPwrWire);
                        if (!routeCircuits && (isSwitchesOnly || scope == "switches_and_sockets" || args.ContainsKey("route_circuits")))
                        {
                            clrLayers.Add(lLtgWire);
                            clrLayers.Add(lPwrWire);
                        }
                        if (!drawSchedule && (isSwitchesOnly || args.ContainsKey("draw_schedule")))
                            clrLayers.Add("_AI_MEP_SCHEDULE");

                        foreach (ObjectId oid in ms)
                        {
                            Entity oe = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                            if (oe == null || oe.IsErased) continue;
                            if (clrLayers.Contains(oe.Layer ?? ""))
                            {
                                oe.UpgradeOpen();
                                oe.Erase(true);
                                erasedIds.Add(oid);
                            }
                        }
                    }

                    ObjectId uStyle = EnsureUnicodeTextStyle(db, tr);
                    ObjectId sw1Def = EnsureMepSymbolBlockDef(db, tr, bt, "EL_SW_1G", unitsPerM);
                    ObjectId sw2Def = EnsureMepSymbolBlockDef(db, tr, bt, "EL_SW_2G", unitsPerM);
                    ObjectId swWpDef = EnsureMepSymbolBlockDef(db, tr, bt, "EL_SW_WP", unitsPerM);
                    ObjectId sockDef = EnsureMepSymbolBlockDef(db, tr, bt, "EL_SOCK_16A", unitsPerM);
                    ObjectId sockWpDef = EnsureMepSymbolBlockDef(db, tr, bt, "EL_SOCK_WP", unitsPerM);
                    ObjectId sockAcDef = EnsureMepSymbolBlockDef(db, tr, bt, "EL_SOCK_AC", unitsPerM);
                    ObjectId dbDef = EnsureMepSymbolBlockDef(db, tr, bt, "EL_DB_PANEL", unitsPerM);

                    // Stage C: Place DB-1 in lobby/corridor/living near entrance (reuse existing panel if already placed)
                    ArchRoomSpec dbHost = null;
                    for (int i = 0; i < allRooms.Count; i++)
                    {
                        if (allRooms[i].Category == "lobby" || allRooms[i].Category == "corridor" || allRooms[i].Category == "living")
                        {
                            dbHost = allRooms[i];
                            if (allRooms[i].Category == "lobby" || allRooms[i].Category == "living") break;
                        }
                    }
                    if (dbHost == null) dbHost = allRooms[0];
                    dbPosM = new Point2d(dbHost.X0 + Math.Min(0.65, dbHost.WidthM * 0.25), dbHost.Y0 + 0.16);
                    if (dbHost.PolygonVertsM != null && dbHost.PolygonVertsM.Count >= 3 && !IsPointInPolygon2D(dbHost.PolygonVertsM, dbPosM.X, dbPosM.Y))
                    {
                        double lx = dbHost.LabelXm ?? dbHost.Cx;
                        double ly = dbHost.LabelYm ?? dbHost.Cy;
                        if (IsPointInPolygon2D(dbHost.PolygonVertsM, lx, ly))
                            dbPosM = new Point2d(lx, dbHost.PolygonVertsM[0].Y + 0.22);
                        if (!IsPointInPolygon2D(dbHost.PolygonVertsM, dbPosM.X, dbPosM.Y))
                            dbPosM = new Point2d(lx, ly);
                    }
                    bool foundExistingDb = false;
                    foreach (ObjectId pOid in ms)
                    {
                        BlockReference pBr = tr.GetObject(pOid, OpenMode.ForRead) as BlockReference;
                        if (pBr == null || pBr.IsErased) continue;
                        if (string.Equals(pBr.Layer, lPanel, StringComparison.OrdinalIgnoreCase))
                        {
                            dbPosM = new Point2d(pBr.Position.X / unitsPerM, pBr.Position.Y / unitsPerM);
                            foundExistingDb = true;
                            break;
                        }
                    }
                    if (drawPanel && !foundExistingDb)
                    {
                        BlockReference dbBr = new BlockReference(new Point3d(dbPosM.X * unitsPerM, dbPosM.Y * unitsPerM, 0.0), dbDef);
                        dbBr.Layer = lPanel;
                        dbBr.ColorIndex = 1;
                        ms.AppendEntity(dbBr);
                        tr.AddNewlyCreatedDBObject(dbBr, true);
                        createdIds.Add(dbBr.ObjectId);

                        MText dbLbl = new MText();
                        dbLbl.SetDatabaseDefaults(db);
                        dbLbl.Layer = lMepText;
                        dbLbl.ColorIndex = 1;
                        dbLbl.TextStyleId = uStyle;
                        dbLbl.TextHeight = 0.15 * unitsPerM;
                        dbLbl.Attachment = AttachmentPoint.BottomCenter;
                        dbLbl.Location = new Point3d(dbPosM.X * unitsPerM, (dbPosM.Y + 0.18) * unitsPerM, 0.0);
                        dbLbl.Contents = panelName;
                        ms.AppendEntity(dbLbl);
                        tr.AddNewlyCreatedDBObject(dbLbl, true);
                        createdIds.Add(dbLbl.ObjectId);
                    }

                    // Stage A: Place Light Switches at Door Latch Sides
                    Dictionary<string, MepPointPlacement> switchByRoom = new Dictionary<string, MepPointPlacement>(StringComparer.OrdinalIgnoreCase);
                    if (drawSwitches)
                    {
                        for (int r = 0; r < targetRooms.Count; r++)
                        {
                            ArchRoomSpec rm = targetRooms[r];
                            if (rm.Category == "dressing" || rm.Category == "storage") continue;

                            ArchDoorOpening rmDoor = null;
                            for (int d = 0; d < allDoors.Count; d++)
                            {
                                if (allDoors[d].RoomB == rm.Id && !allDoors[d].IsOpenPassage)
                                {
                                    rmDoor = allDoors[d];
                                    break;
                                }
                            }
                            if (rmDoor == null)
                            {
                                for (int d = 0; d < allDoors.Count; d++)
                                {
                                    if (allDoors[d].RoomB == rm.Id || allDoors[d].RoomA == rm.Id)
                                    {
                                        rmDoor = allDoors[d];
                                        break;
                                    }
                                }
                            }

                            Point2d swPt = new Point2d(rm.X0 + 0.25, rm.Y0 + 0.14);
                            if (rm.PolygonVertsM != null && rm.PolygonVertsM.Count >= 3 && !IsPointInPolygon2D(rm.PolygonVertsM, swPt.X, swPt.Y))
                                swPt = new Point2d(rm.LabelXm ?? rm.Cx, rm.LabelYm ?? rm.Cy);
                            double swRot = 0.0;
                            bool isBath = (rm.Category == "bathroom" || rm.Category == "guest_wc" || rm.Category == "ensuite");

                            if (rmDoor != null)
                            {
                                bool rmIsRoomB = string.Equals(rmDoor.RoomB, rm.Id, StringComparison.OrdinalIgnoreCase);
                                bool hasSuggested = rmIsRoomB && (Math.Abs(rmDoor.SwitchSuggestM.X) > 1e-4 || Math.Abs(rmDoor.SwitchSuggestM.Y) > 1e-4);
                                if (hasSuggested)
                                {
                                    swPt = rmDoor.SwitchSuggestM;
                                    if (Math.Abs(rmDoor.SwitchDirInRoomM.X) > 1e-4 || Math.Abs(rmDoor.SwitchDirInRoomM.Y) > 1e-4)
                                        swRot = Math.Atan2(rmDoor.SwitchDirInRoomM.Y, rmDoor.SwitchDirInRoomM.X) - Math.PI * 0.25;
                                }
                                else
                                {
                                    // Compute door-side placement strictly inside rm (whether rm is RoomB without precomputed SwitchSuggestM, or rm is RoomA e.g. corridor)
                                    double cxD = (rmDoor.StartCoord + rmDoor.EndCoord) * 0.5;
                                    double latchAlongCoord = rmDoor.IsHorizontalWall
                                        ? ((Math.Abs(rmDoor.LatchM.X - rmDoor.StartCoord) < Math.Abs(rmDoor.LatchM.X - rmDoor.EndCoord)) ? (rmDoor.StartCoord - 0.18) : (rmDoor.EndCoord + 0.18))
                                        : ((Math.Abs(rmDoor.LatchM.Y - rmDoor.StartCoord) < Math.Abs(rmDoor.LatchM.Y - rmDoor.EndCoord)) ? (rmDoor.StartCoord - 0.18) : (rmDoor.EndCoord + 0.18));
                                    double sideSign = 1.0;
                                    if (rm.PolygonVertsM != null && rm.PolygonVertsM.Count >= 3)
                                    {
                                        Point2d posProbe = rmDoor.IsHorizontalWall
                                            ? new Point2d(cxD, rmDoor.WallCenterCoord + tWall * 0.5 + 0.15)
                                            : new Point2d(rmDoor.WallCenterCoord + tWall * 0.5 + 0.15, cxD);
                                        Point2d negProbe = rmDoor.IsHorizontalWall
                                            ? new Point2d(cxD, rmDoor.WallCenterCoord - (tWall * 0.5 + 0.15))
                                            : new Point2d(rmDoor.WallCenterCoord - (tWall * 0.5 + 0.15), cxD);
                                        if (IsPointInPolygon2D(rm.PolygonVertsM, negProbe.X, negProbe.Y) && !IsPointInPolygon2D(rm.PolygonVertsM, posProbe.X, posProbe.Y))
                                            sideSign = -1.0;
                                    }
                                    else if (rmIsRoomB)
                                    {
                                        sideSign = (rmDoor.WallSideInB == "N" || rmDoor.WallSideInB == "E") ? -1.0 : 1.0;
                                    }
                                    double offsetFromWall = tWall * 0.5 + 0.055;
                                    Point2d candSw = rmDoor.IsHorizontalWall
                                        ? new Point2d(latchAlongCoord, rmDoor.WallCenterCoord + sideSign * offsetFromWall)
                                        : new Point2d(rmDoor.WallCenterCoord + sideSign * offsetFromWall, latchAlongCoord);
                                    if (rm.PolygonVertsM == null || rm.PolygonVertsM.Count < 3 || IsPointInPolygon2D(rm.PolygonVertsM, candSw.X, candSw.Y))
                                    {
                                        if (!IsCoordinateBlockedByOpening(rmDoor.IsHorizontalWall, rmDoor.WallCenterCoord, latchAlongCoord, 0.08, new List<ArchDoorOpening>(), allWindows))
                                            swPt = candSw;
                                    }
                                    Point2d inDir = rmDoor.IsHorizontalWall ? new Point2d(0.0, sideSign) : new Point2d(sideSign, 0.0);
                                    swRot = Math.Atan2(inDir.Y, inDir.X) - Math.PI * 0.25;
                                }

                                // ECP Safety: bathroom/WC switch goes outside on RoomA only if not already placed outside by Synced DynArch
                                if (isBath && !rmDoor.SwitchIsExteriorToB && rmDoor.RoomA != "EXTERIOR")
                                {
                                    double outOffset = (rmDoor.WallSideInB == "S" || rmDoor.WallSideInB == "W") ? -(tWall + 0.18) : (tWall + 0.18);
                                    swPt = rmDoor.IsHorizontalWall
                                        ? new Point2d(swPt.X, swPt.Y + outOffset)
                                        : new Point2d(swPt.X + outOffset, swPt.Y);
                                }
                            }

                            // Avoid stacking two switches on exact same spot (e.g., bathroom exterior switch + corridor switch)
                            for (int si = 0; si < switches.Count; si++)
                            {
                                double ddx = swPt.X - switches[si].PosM.X;
                                double ddy = swPt.Y - switches[si].PosM.Y;
                                if (ddx * ddx + ddy * ddy < 0.06)
                                {
                                    swPt = new Point2d(swPt.X + 0.22 * Math.Cos(swRot + Math.PI * 0.75), swPt.Y + 0.22 * Math.Sin(swRot + Math.PI * 0.75));
                                    break;
                                }
                            }

                            int fixCount = fixturesByRoom.ContainsKey(rm.Id) ? fixturesByRoom[rm.Id].Count : 0;
                            ObjectId symId = isBath ? swWpDef : (fixCount >= 4 ? sw2Def : sw1Def);
                            string symName = isBath ? "EL_SW_WP" : (fixCount >= 4 ? "EL_SW_2G" : "EL_SW_1G");

                            BlockReference swBr = new BlockReference(new Point3d(swPt.X * unitsPerM, swPt.Y * unitsPerM, 0.0), symId);
                            swBr.Layer = lSw;
                            swBr.ColorIndex = 3;
                            swBr.Rotation = swRot;
                            swBr.ScaleFactors = new Scale3d(symbolScale, symbolScale, 1.0);
                            ms.AppendEntity(swBr);
                            tr.AddNewlyCreatedDBObject(swBr, true);
                            createdIds.Add(swBr.ObjectId);

                            if (includeBackBoxes)
                            {
                                double boxAng = swRot + Math.PI * 0.25; // inward normal into room
                                double wallTangentAng = boxAng - Math.PI * 0.5;
                                double halfBw = 0.065 * symbolScale * unitsPerM;
                                double halfBd = 0.042 * symbolScale * unitsPerM;
                                // Recess box inside the wall directly behind switch symbol (touching inner wall face)
                                double recessDistU = (0.055 * unitsPerM) + halfBd * 0.95;
                                double bxC = swPt.X * unitsPerM - Math.Cos(boxAng) * recessDistU;
                                double byC = swPt.Y * unitsPerM - Math.Sin(boxAng) * recessDistU;
                                double uxB = Math.Cos(wallTangentAng);
                                double uyB = Math.Sin(wallTangentAng);
                                double nxB = Math.Cos(boxAng);
                                double nyB = Math.Sin(boxAng);
                                Polyline bxPl = new Polyline();
                                bxPl.Layer = lSwBox;
                                bxPl.ColorIndex = 1;
                                bxPl.AddVertexAt(0, new Point2d(bxC - uxB * halfBw - nxB * halfBd, byC - uyB * halfBw - nyB * halfBd), 0, 0, 0);
                                bxPl.AddVertexAt(1, new Point2d(bxC + uxB * halfBw - nxB * halfBd, byC + uyB * halfBw - nyB * halfBd), 0, 0, 0);
                                bxPl.AddVertexAt(2, new Point2d(bxC + uxB * halfBw + nxB * halfBd, byC + uyB * halfBw + nyB * halfBd), 0, 0, 0);
                                bxPl.AddVertexAt(3, new Point2d(bxC - uxB * halfBw + nxB * halfBd, byC - uyB * halfBw + nyB * halfBd), 0, 0, 0);
                                bxPl.Closed = true;
                                ms.AppendEntity(bxPl);
                                tr.AddNewlyCreatedDBObject(bxPl, true);
                                createdIds.Add(bxPl.ObjectId);
                            }

                            MepPointPlacement mp = new MepPointPlacement
                            {
                                RoomId = rm.Id,
                                RoomName = rm.Name,
                                BlockName = symName,
                                Kind = "switch",
                                PosM = swPt,
                                RotRad = swRot,
                                Handle = swBr.Handle.ToString()
                            };
                            switches.Add(mp);
                            switchByRoom[rm.Id] = mp;
                        }
                    }

                    // Stage B: Place Power Sockets & AC points away from doors/windows
                    Dictionary<string, List<MepPointPlacement>> socketsByRoom = new Dictionary<string, List<MepPointPlacement>>(StringComparer.OrdinalIgnoreCase);
                    if (drawSockets)
                    {
                        for (int r = 0; r < targetRooms.Count; r++)
                        {
                            ArchRoomSpec rm = targetRooms[r];
                            socketsByRoom[rm.Id] = new List<MepPointPlacement>();
                            MepSpacePreset mpSpec = ResolveMepSpacePreset(rm.Category);
                            if (mpSpec.GeneralSockets <= 0 && !mpSpec.IncludeAcOrHeavy)
                                continue;

                            List<Point2d> candPts = new List<Point2d>();
                            List<double> candRots = new List<double>();
                            List<string> candKinds = new List<string>();

                            // Candidate wall points inside room perimeter (inset 0.10m from interior wall face)
                            double inset = 0.10;
                            // North wall (faces -Y => rot PI)
                            TryAddWallSocketCandidate(candPts, candRots, candKinds, true, rm.Y1 + tWall * 0.5, rm.X0 + rm.WidthM * 0.25, rm.Y1 - inset, Math.PI, "socket", allDoors, allWindows);
                            TryAddWallSocketCandidate(candPts, candRots, candKinds, true, rm.Y1 + tWall * 0.5, rm.X0 + rm.WidthM * 0.75, rm.Y1 - inset, Math.PI, "socket", allDoors, allWindows);
                            // South wall (faces +Y => rot 0)
                            TryAddWallSocketCandidate(candPts, candRots, candKinds, true, rm.Y0 - tWall * 0.5, rm.X0 + rm.WidthM * 0.30, rm.Y0 + inset, 0.0, "socket", allDoors, allWindows);
                            TryAddWallSocketCandidate(candPts, candRots, candKinds, true, rm.Y0 - tWall * 0.5, rm.X0 + rm.WidthM * 0.70, rm.Y0 + inset, 0.0, "socket", allDoors, allWindows);
                            // West wall (faces +X => rot -PI/2)
                            TryAddWallSocketCandidate(candPts, candRots, candKinds, false, rm.X0 - tWall * 0.5, rm.Y0 + rm.DepthM * 0.50, rm.X0 + inset, -Math.PI * 0.5, "socket", allDoors, allWindows);
                            // East wall (faces -X => rot +PI/2)
                            TryAddWallSocketCandidate(candPts, candRots, candKinds, false, rm.X1 + tWall * 0.5, rm.Y0 + rm.DepthM * 0.50, rm.X1 - inset, Math.PI * 0.5, "socket", allDoors, allWindows);

                            int maxSockets = mpSpec.GeneralSockets;
                            bool isWet = mpSpec.WetRated;
                            bool isIpsMed = mpSpec.CriticalIpsMedical;
                            for (int ci = 0; ci < candPts.Count && socketsByRoom[rm.Id].Count < maxSockets; ci++)
                            {
                                ObjectId sDef = isWet ? sockWpDef : sockDef;
                                string sName = isIpsMed ? "EL_SOCK_MED_IPS" : (isWet ? "EL_SOCK_WP" : "EL_SOCK_16A");
                                BlockReference skBr = new BlockReference(new Point3d(candPts[ci].X * unitsPerM, candPts[ci].Y * unitsPerM, 0.0), sDef);
                                skBr.Layer = lSock;
                                skBr.ColorIndex = isIpsMed ? (short)1 : (short)6;
                                skBr.Rotation = candRots[ci];
                                ms.AppendEntity(skBr);
                                tr.AddNewlyCreatedDBObject(skBr, true);
                                createdIds.Add(skBr.ObjectId);

                                MepPointPlacement mp = new MepPointPlacement
                                {
                                    RoomId = rm.Id,
                                    RoomName = rm.Name,
                                    BlockName = sName,
                                    Kind = isIpsMed ? "socket_med" : (isWet ? "socket_wp" : "socket"),
                                    PosM = candPts[ci],
                                    RotRad = candRots[ci],
                                    LoadVa = mpSpec.GeneralSocketVa > 0 ? mpSpec.GeneralSocketVa : 250.0,
                                    Handle = skBr.Handle.ToString()
                                };
                                sockets.Add(mp);
                                socketsByRoom[rm.Id].Add(mp);
                            }

                            // Add dedicated AC, Critical Medical IPS, or 3-Phase Heavy Equipment point
                            if (mpSpec.IncludeAcOrHeavy)
                            {
                                Point2d acPt = new Point2d(rm.X1 - 0.35, rm.Y1 - 0.16);
                                BlockReference acBr = new BlockReference(new Point3d(acPt.X * unitsPerM, acPt.Y * unitsPerM, 0.0), sockAcDef);
                                acBr.Layer = lSock;
                                acBr.ColorIndex = mpSpec.IsThreePhase ? (short)5 : (short)1;
                                ms.AppendEntity(acBr);
                                tr.AddNewlyCreatedDBObject(acBr, true);
                                createdIds.Add(acBr.ObjectId);

                                MepPointPlacement acMp = new MepPointPlacement
                                {
                                    RoomId = rm.Id,
                                    RoomName = rm.Name,
                                    BlockName = mpSpec.IsThreePhase ? "EL_SOCK_3PH_63A" : "EL_SOCK_AC",
                                    Kind = mpSpec.IsThreePhase ? "heavy_3ph" : "ac_20a",
                                    PosM = acPt,
                                    LoadVa = mpSpec.HeavyVa > 0 ? mpSpec.HeavyVa : 1800.0,
                                    Handle = acBr.Handle.ToString()
                                };
                                sockets.Add(acMp);
                                socketsByRoom[rm.Id].Add(acMp);
                            }
                        }
                    }

                    // Stage D: Clean Circuit Grouping & Non-Tangled Orthogonal/Arc Routing
                    if (routeCircuits)
                    {
                        string[] phases = new string[] { "R", "Y", "B" };
                        short[] phaseColors = new short[] { 1, 2, 5 };

                        // D1: Lighting Circuits (<= 10 fixtures or <= 1200 VA per 10A circuit)
                        if (scope == "all" || scope == "lighting_only")
                        {
                            int ltgIdx = 1;
                            MepCircuitRecord curLtg = new MepCircuitRecord
                            {
                                CircuitTag = panelName + "/L" + ltgIdx,
                                PanelName = panelName,
                                Discipline = "lighting",
                                Phase = phases[(ltgIdx - 1) % 3],
                                ColorIndex = phaseColors[(ltgIdx - 1) % 3],
                                BreakerAmps = 10,
                                CableSpec = "2x1.5mm2+1.5mm2 PE Cu/PVC"
                            };
                            List<Point2d> curSwitches = new List<Point2d>();

                            for (int r = 0; r < targetRooms.Count; r++)
                            {
                                ArchRoomSpec rm = targetRooms[r];
                                List<KeyValuePair<string, Point2d>> rFix = fixturesByRoom.ContainsKey(rm.Id) ? fixturesByRoom[rm.Id] : new List<KeyValuePair<string, Point2d>>();
                                if (rFix.Count == 0) continue;

                                if (curLtg.PointsCount > 0 && (curLtg.PointsCount + rFix.Count > 10 || curLtg.TotalVa + rFix.Count * 36.0 > 1100.0))
                                {
                                    FinalizeCircuitHomeRun(db, ms, tr, lLtgWire, lMepText, uStyle, unitsPerM, curLtg, curSwitches, dbPosM, ltgIdx, createdIds);
                                    circuits.Add(curLtg);
                                    ltgIdx++;
                                    curLtg = new MepCircuitRecord
                                    {
                                        CircuitTag = panelName + "/L" + ltgIdx,
                                        PanelName = panelName,
                                        Discipline = "lighting",
                                        Phase = phases[(ltgIdx - 1) % 3],
                                        ColorIndex = phaseColors[(ltgIdx - 1) % 3],
                                        BreakerAmps = 10,
                                        CableSpec = "2x1.5mm2+1.5mm2 PE Cu/PVC"
                                    };
                                    curSwitches.Clear();
                                }

                                // Draw clean Switch Leg inside room: Switch -> Fixture 1 -> Fixture 2 ...
                                List<Point2d> legPts = new List<Point2d>();
                                Point2d swAnchor = switchByRoom.ContainsKey(rm.Id) ? switchByRoom[rm.Id].PosM : new Point2d(rm.Cx, rm.Y0 + 0.15);
                                legPts.Add(swAnchor);
                                curSwitches.Add(swAnchor);
                                for (int fi = 0; fi < rFix.Count; fi++)
                                {
                                    legPts.Add(rFix[fi].Value);
                                    curLtg.BlockHandles.Add(rFix[fi].Key);
                                    // Color fixture block to match its assigned lighting phase
                                    ObjectId fId = ResolveHandle(db, rFix[fi].Key);
                                    if (!fId.IsNull)
                                    {
                                        BlockReference fBr = tr.GetObject(fId, OpenMode.ForWrite) as BlockReference;
                                        if (fBr != null) fBr.ColorIndex = curLtg.ColorIndex;
                                    }
                                }
                                double legLen = DrawNeatArcWirePolyline(db, ms, tr, lLtgWire, curLtg.ColorIndex, 0.16, unitsPerM, legPts, curLtg.CircuitTag, panelName, "lighting", curLtg.WireHandles, createdIds);
                                curLtg.RouteLengthM += legLen;
                                curLtg.PointsCount += rFix.Count;
                                curLtg.TotalVa += rFix.Count * 40.0;
                            }
                            if (curLtg.PointsCount > 0)
                            {
                                FinalizeCircuitHomeRun(db, ms, tr, lLtgWire, lMepText, uStyle, unitsPerM, curLtg, curSwitches, dbPosM, ltgIdx, createdIds);
                                circuits.Add(curLtg);
                            }

                            // D1B: Emergency Escape & Essential Lighting Circuit (Schools & Hospitals)
                            if (buildingType == "school" || buildingType == "hospital")
                            {
                                List<Point2d> emAnchors = new List<Point2d>();
                                MepCircuitRecord emCirc = new MepCircuitRecord
                                {
                                    CircuitTag = "EM-DB/EM1",
                                    PanelName = "EM-DB",
                                    Discipline = "emergency",
                                    Phase = "EM/UPS",
                                    ColorIndex = 3,
                                    BreakerAmps = 10,
                                    CableSpec = "2x1.5mm2+1.5mm2 PE Fire-Resistant"
                                };
                                for (int r = 0; r < targetRooms.Count; r++)
                                {
                                    ArchRoomSpec rm = targetRooms[r];
                                    if (!ResolveMepSpacePreset(rm.Category).EmergencyLighting) continue;
                                    Point2d pt = switchByRoom.ContainsKey(rm.Id) ? switchByRoom[rm.Id].PosM : new Point2d(rm.Cx, rm.Cy);
                                    emAnchors.Add(pt);
                                    emCirc.PointsCount++;
                                    emCirc.TotalVa += 40.0;
                                }
                                if (emCirc.PointsCount > 0)
                                {
                                    FinalizeCircuitHomeRun(db, ms, tr, lLtgWire, lMepText, uStyle, unitsPerM, emCirc, emAnchors, dbPosM, ltgIdx + 5, createdIds);
                                    circuits.Add(emCirc);
                                }
                            }
                        }

                        // D2: Power Socket Circuits (<= 6 general sockets per 16A circuit) + Medical IPS + Dedicated AC/3-Phase Heavy Circuits
                        if (scope == "all" || scope == "power_only")
                        {
                            int pwrIdx = 1;
                            int ipsIdx = 1;
                            int acIdx = 1;
                            MepCircuitRecord curPwr = new MepCircuitRecord
                            {
                                CircuitTag = panelName + "/P" + pwrIdx,
                                PanelName = panelName,
                                Discipline = "power",
                                Phase = phases[(pwrIdx) % 3],
                                ColorIndex = 4,
                                BreakerAmps = 16,
                                CableSpec = "3x2.5mm2 Cu/PVC"
                            };
                            List<Point2d> curSockPts = new List<Point2d>();

                            for (int r = 0; r < targetRooms.Count; r++)
                            {
                                ArchRoomSpec rm = targetRooms[r];
                                MepSpacePreset mpSpec = ResolveMepSpacePreset(rm.Category);
                                List<MepPointPlacement> rSocks = socketsByRoom.ContainsKey(rm.Id) ? socketsByRoom[rm.Id] : new List<MepPointPlacement>();
                                List<MepPointPlacement> normalSocks = new List<MepPointPlacement>();
                                List<MepPointPlacement> ipsMedSocks = new List<MepPointPlacement>();
                                for (int si = 0; si < rSocks.Count; si++)
                                {
                                    if (rSocks[si].Kind == "ac_20a" || rSocks[si].Kind == "heavy_3ph")
                                    {
                                        // Dedicated radial AC, Critical Medical IPS, or 3-Phase Heavy Equipment feeder
                                        string heavyPanel = mpSpec.CriticalIpsMedical ? "IPS-DB" : panelName;
                                        string heavyTag = mpSpec.CriticalIpsMedical
                                            ? ("IPS-DB/CRIT" + acIdx)
                                            : (mpSpec.IsThreePhase ? (panelName + "/3PH" + acIdx) : (panelName + "/AC" + acIdx));
                                        MepCircuitRecord acCirc = new MepCircuitRecord
                                        {
                                            CircuitTag = heavyTag,
                                            PanelName = heavyPanel,
                                            Discipline = mpSpec.IsThreePhase ? "medical_3ph" : (mpSpec.CriticalIpsMedical ? "critical_ips" : "power"),
                                            Phase = mpSpec.IsThreePhase ? "R-Y-B" : phases[(acIdx + 1) % 3],
                                            ColorIndex = mpSpec.IsThreePhase ? (short)5 : (short)30,
                                            BreakerAmps = mpSpec.HeavyBreakerA > 0 ? mpSpec.HeavyBreakerA : 20,
                                            CableSpec = string.IsNullOrEmpty(mpSpec.HeavyCable) ? "3x4mm2 Cu/XLPE" : mpSpec.HeavyCable,
                                            PointsCount = 1,
                                            TotalVa = rSocks[si].LoadVa
                                        };
                                        acCirc.BlockHandles.Add(rSocks[si].Handle);
                                        FinalizeCircuitHomeRun(db, ms, tr, lPwrWire, lMepText, uStyle, unitsPerM, acCirc, new List<Point2d> { rSocks[si].PosM }, dbPosM, 10 + acIdx, createdIds);
                                        circuits.Add(acCirc);
                                        acIdx++;
                                    }
                                    else if (rSocks[si].Kind == "socket_med")
                                    {
                                        ipsMedSocks.Add(rSocks[si]);
                                    }
                                    else
                                    {
                                        normalSocks.Add(rSocks[si]);
                                    }
                                }

                                if (ipsMedSocks.Count > 0)
                                {
                                    MepCircuitRecord ipsCirc = new MepCircuitRecord
                                    {
                                        CircuitTag = "IPS-DB/M" + ipsIdx,
                                        PanelName = "IPS-DB",
                                        Discipline = "critical_ips",
                                        Phase = phases[(ipsIdx - 1) % 3],
                                        ColorIndex = 1,
                                        BreakerAmps = 20,
                                        CableSpec = "3x4mm2 Cu/XLPE (IPS/UPS)"
                                    };
                                    List<Point2d> ipsPts = new List<Point2d>();
                                    for (int si = 0; si < ipsMedSocks.Count; si++)
                                    {
                                        ipsPts.Add(ipsMedSocks[si].PosM);
                                        ipsCirc.BlockHandles.Add(ipsMedSocks[si].Handle);
                                        ipsCirc.TotalVa += ipsMedSocks[si].LoadVa;
                                        ipsCirc.PointsCount++;
                                    }
                                    double ipsLen = DrawNeatArcWirePolyline(db, ms, tr, lPwrWire, ipsCirc.ColorIndex, 0.12, unitsPerM, ipsPts, ipsCirc.CircuitTag, "IPS-DB", "critical_ips", ipsCirc.WireHandles, createdIds);
                                    ipsCirc.RouteLengthM += ipsLen;
                                    FinalizeCircuitHomeRun(db, ms, tr, lPwrWire, lMepText, uStyle, unitsPerM, ipsCirc, new List<Point2d> { ipsPts[0] }, dbPosM, 20 + ipsIdx, createdIds);
                                    circuits.Add(ipsCirc);
                                    ipsIdx++;
                                }

                                if (normalSocks.Count == 0) continue;
                                if (curPwr.PointsCount > 0 && curPwr.PointsCount + normalSocks.Count > 6)
                                {
                                    FinalizeCircuitHomeRun(db, ms, tr, lPwrWire, lMepText, uStyle, unitsPerM, curPwr, curSockPts, dbPosM, pwrIdx, createdIds);
                                    circuits.Add(curPwr);
                                    pwrIdx++;
                                    curPwr = new MepCircuitRecord
                                    {
                                        CircuitTag = panelName + "/P" + pwrIdx,
                                        PanelName = panelName,
                                        Discipline = "power",
                                        Phase = phases[(pwrIdx) % 3],
                                        ColorIndex = 4,
                                        BreakerAmps = 16,
                                        CableSpec = "3x2.5mm2 Cu/PVC"
                                    };
                                    curSockPts.Clear();
                                }

                                List<Point2d> roomPts = new List<Point2d>();
                                for (int si = 0; si < normalSocks.Count; si++)
                                {
                                    roomPts.Add(normalSocks[si].PosM);
                                    curPwr.BlockHandles.Add(normalSocks[si].Handle);
                                    curPwr.TotalVa += normalSocks[si].LoadVa;
                                    curPwr.PointsCount++;
                                }
                                double rLen = DrawNeatArcWirePolyline(db, ms, tr, lPwrWire, curPwr.ColorIndex, 0.12, unitsPerM, roomPts, curPwr.CircuitTag, panelName, "power", curPwr.WireHandles, createdIds);
                                curPwr.RouteLengthM += rLen;
                                curSockPts.Add(roomPts[0]);
                            }
                            if (curPwr.PointsCount > 0)
                            {
                                FinalizeCircuitHomeRun(db, ms, tr, lPwrWire, lMepText, uStyle, unitsPerM, curPwr, curSockPts, dbPosM, pwrIdx, createdIds);
                                circuits.Add(curPwr);
                            }
                        }
                    }

                    // Stage E: Draw clean MEP Circuit Summary Table
                    ExcelSheetData mepSheet = new ExcelSheetData
                    {
                        Title = "جدول توزيع الدوائر الكهربائية (" + panelName + " - " + standard + ")",
                        SheetName = "MEP_Circuit_Schedule",
                        Headers = new List<string> { "رقم الدائرة", "النوع", "الفاز", "القاطع (A)", "الكابل", "عدد النقاط", "الحمل (VA)", "طول المسار (m)" }
                    };
                    double totalVaAll = 0.0;
                    int ipsCircuitCount = 0;
                    int emCircuitCount = 0;
                    List<Dictionary<string, object>> circSummary = new List<Dictionary<string, object>>();
                    for (int i = 0; i < circuits.Count; i++)
                    {
                        MepCircuitRecord c = circuits[i];
                        totalVaAll += c.TotalVa;
                        if (c.Discipline == "critical_ips" || c.Discipline == "medical_3ph") ipsCircuitCount++;
                        if (c.Discipline == "emergency") emCircuitCount++;
                        mepSheet.Rows.Add(new List<string>
                        {
                            c.CircuitTag,
                            c.Discipline,
                            c.Phase,
                            c.BreakerAmps.ToString(CultureInfo.InvariantCulture) + "A",
                            c.CableSpec,
                            c.PointsCount.ToString(CultureInfo.InvariantCulture),
                            c.TotalVa.ToString("0", CultureInfo.InvariantCulture),
                            c.RouteLengthM.ToString("0.0", CultureInfo.InvariantCulture)
                        });
                        circSummary.Add(new Dictionary<string, object>
                        {
                            { "circuit", c.CircuitTag },
                            { "discipline", c.Discipline },
                            { "phase", c.Phase },
                            { "breaker_a", c.BreakerAmps },
                            { "cable", c.CableSpec },
                            { "points", c.PointsCount },
                            { "load_va", Math.Round(c.TotalVa, 1) },
                            { "length_m", Math.Round(c.RouteLengthM, 2) }
                        });
                    }
                    mepSheet.FooterRow = new List<string>
                    {
                        "الإجمالي", circuits.Count.ToString(CultureInfo.InvariantCulture) + " دوائر",
                        "", "", "", "",
                        totalVaAll.ToString("0", CultureInfo.InvariantCulture) + " VA",
                        ""
                    };

                    if (drawSchedule && circuits.Count > 0)
                    {
                        tableExt = RenderStyledScheduleTable(
                            doc, db, ms, tr, mepSheet, "_AI_MEP_SCHEDULE",
                            replaceExisting, GetStr(args, "table_position") ?? "outside_right",
                            GetNullableDouble(args, "table_gap"), null, mainDrawingExt,
                            createdIds, erasedIds);
                    }

                    db.UpdateExt(false);
                    tr.Commit();

                    if (exportExcel && circuits.Count > 0)
                    {
                        string xlTarget = GetStr(args, "excel_path") ?? ExcelTableInterop.ResolveDefaultExportPath(doc, "mep_circuit_schedule", ".xlsx");
                        ExcelTableInterop.WriteSpreadsheet(xlTarget, mepSheet);
                    }
                }

                if (createdIds.Count > 0 || erasedIds.Count > 0)
                {
                    CadUndoEntry undo = new CadUndoEntry();
                    undo.ToolName = "design_electrical_floorplan";
                    undo.Summary = "MEP Distribution (" + buildingType + ", " + switches.Count + " switches, " + sockets.Count + " sockets, " + circuits.Count + " circuits)";
                    undo.CreatedIds.AddRange(createdIds);
                    undo.ErasedIds.AddRange(erasedIds);
                    PushUndoEntry(doc, undo);
                }

                if (zoom && mainDrawingExt.HasValue && IsFiniteBounds(mainDrawingExt.Value))
                {
                    Extents3d focusExt = mainDrawingExt.Value;
                    if (tableExt.HasValue && IsFiniteBounds(tableExt.Value)) focusExt.AddExtents(tableExt.Value);
                    ZoomToExtents3d(doc, focusExt, 1.15);
                }
                else
                {
                    doc.Editor.Regen();
                }
                doc.Editor.UpdateScreen();
            }

            int ipsResCount = 0;
            int emResCount = 0;
            for (int ci = 0; ci < circuits.Count; ci++)
            {
                if (circuits[ci].Discipline == "critical_ips" || circuits[ci].Discipline == "medical_3ph") ipsResCount++;
                if (circuits[ci].Discipline == "emergency") emResCount++;
            }

            return Ok(new Dictionary<string, object>
            {
                { "scope", scope },
                { "building_type", buildingType },
                { "panel_name", panelName },
                { "units_per_m", unitsPerM },
                { "rooms_processed", allRooms.Count },
                { "switches_placed", switches.Count },
                { "sockets_placed", sockets.Count },
                { "circuits_routed", circuits.Count },
                { "critical_ips_circuits", ipsResCount },
                { "emergency_circuits", emResCount },
                { "created_count", createdIds.Count },
                { "erased_count", erasedIds.Count },
                { "switched_to_model", switchedToModel },
                { "circuits", circuits.ConvertAll<object>(delegate(MepCircuitRecord c)
                    {
                        return new Dictionary<string, object>
                        {
                            { "circuit", c.CircuitTag },
                            { "discipline", c.Discipline },
                            { "phase", c.Phase },
                            { "breaker_a", c.BreakerAmps },
                            { "cable", c.CableSpec },
                            { "points", c.PointsCount },
                            { "load_va", Math.Round(c.TotalVa, 1) },
                            { "length_m", Math.Round(c.RouteLengthM, 2) }
                        };
                    })
                }
            });
        }

        private static void TryAddWallSocketCandidate(
            List<Point2d> pts,
            List<double> rots,
            List<string> kinds,
            bool isHorizWall,
            double wallCenterM,
            double coordAlongWallM,
            double otherCoordM,
            double rotRad,
            string kind,
            List<ArchDoorOpening> doors,
            List<ArchWindowOpening> windows)
        {
            if (IsCoordinateBlockedByOpening(isHorizWall, wallCenterM, coordAlongWallM, 0.35, doors, windows))
                return;
            Point2d pt = isHorizWall ? new Point2d(coordAlongWallM, otherCoordM) : new Point2d(otherCoordM, coordAlongWallM);
            pts.Add(pt);
            rots.Add(rotRad);
            kinds.Add(kind);
        }

        private static double DrawNeatArcWirePolyline(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            string layer,
            short colorIndex,
            double bulge,
            double unitsPerM,
            List<Point2d> ptsM,
            string circuitTag,
            string panelName,
            string discipline,
            List<string> wireHandles,
            List<ObjectId> createdIds)
        {
            if (ptsM == null || ptsM.Count < 2) return 0.0;
            Polyline pl = new Polyline();
            pl.Layer = layer;
            pl.ColorIndex = colorIndex;
            double lenM = 0.0;
            for (int i = 0; i < ptsM.Count; i++)
            {
                double b = (i < ptsM.Count - 1) ? bulge : 0.0;
                pl.AddVertexAt(i, new Point2d(ptsM[i].X * unitsPerM, ptsM[i].Y * unitsPerM), b, 0.0, 0.0);
                if (i > 0)
                    lenM += Math.Sqrt(Math.Pow(ptsM[i].X - ptsM[i - 1].X, 2) + Math.Pow(ptsM[i].Y - ptsM[i - 1].Y, 2));
            }
            ms.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            createdIds.Add(pl.ObjectId);
            string h = pl.Handle.ToString();
            wireHandles.Add(h);
            StampCircuitXData(db, tr, new string[] { h }, null, null, circuitTag, panelName, discipline);
            return lenM;
        }

        private static void FinalizeCircuitHomeRun(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            string wireLayer,
            string lblLayer,
            ObjectId textStyleId,
            double unitsPerM,
            MepCircuitRecord circ,
            List<Point2d> anchorPtsM,
            Point2d dbPosM,
            int laneIndex,
            List<ObjectId> createdIds)
        {
            if (anchorPtsM == null || anchorPtsM.Count == 0) return;
            // Connect room anchors to DB via an orthogonal lane-separated corridor trunk so wires never stack on top of each other
            double laneOffset = ((laneIndex % 5) - 2) * 0.14;
            Point2d first = anchorPtsM[0];
            List<Point2d> trunk = new List<Point2d>();
            trunk.Add(first);
            for (int i = 1; i < anchorPtsM.Count; i++)
            {
                Point2d prev = anchorPtsM[i - 1];
                Point2d cur = anchorPtsM[i];
                if (Math.Abs(cur.X - prev.X) > 0.12 && Math.Abs(cur.Y - prev.Y) > 0.12)
                    trunk.Add(new Point2d(cur.X, prev.Y));
                trunk.Add(cur);
            }

            Point2d lastAnchor = anchorPtsM[anchorPtsM.Count - 1];
            Point2d midElbow = new Point2d(lastAnchor.X + laneOffset, dbPosM.Y + laneOffset);
            if (Math.Abs(midElbow.X - dbPosM.X) > 0.15 || Math.Abs(midElbow.Y - dbPosM.Y) > 0.15)
                trunk.Add(midElbow);
            trunk.Add(dbPosM);

            double trunkLen = DrawNeatArcWirePolyline(db, ms, tr, wireLayer, circ.ColorIndex, 0.0, unitsPerM, trunk, circ.CircuitTag, circ.PanelName, circ.Discipline, circ.WireHandles, createdIds);
            circ.RouteLengthM += trunkLen;

            // Tag circuit name cleanly near the last hop into DB
            Point2d tagPt = new Point2d((midElbow.X + dbPosM.X) * 0.5, (midElbow.Y + dbPosM.Y) * 0.5 + 0.12);
            MText mt = new MText();
            mt.SetDatabaseDefaults(db);
            mt.Layer = lblLayer;
            mt.ColorIndex = circ.ColorIndex;
            mt.TextStyleId = textStyleId;
            mt.TextHeight = 0.12 * unitsPerM;
            mt.Attachment = AttachmentPoint.BottomCenter;
            mt.Location = new Point3d(tagPt.X * unitsPerM, tagPt.Y * unitsPerM, 0.0);
            mt.Contents = circ.CircuitTag + " (" + circ.BreakerAmps + "A)";
            ms.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
            createdIds.Add(mt.ObjectId);
        }
    }
}
