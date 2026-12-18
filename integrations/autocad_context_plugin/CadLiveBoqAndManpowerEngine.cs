using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AIEngineer.AutoCAD
{
    internal static partial class CadToolExecutor
    {
        private const string ArchBoqTableLayer = "_AI_ARCH_BOQ_TABLE";
        private const string ManpowerTableLayer = "_AI_MANPOWER_TABLE";
        private const string GypsumZoneLayer = "_AI_GYPSUM_ZONES";
        private const string GypsumZoneRegApp = "AIENG_GYPSUM_ZONE";
        private const string BoqManpowerDictName = "AIENG_BOQ_MANPOWER_V1";

        private static readonly Dictionary<IntPtr, BoqManpowerProjectConfig> s_boqManpowerConfigByDb =
            new Dictionary<IntPtr, BoqManpowerProjectConfig>();
        private static bool s_liveBoqSyncGuard = false;

        internal sealed class RoomFinishOverride
        {
            public string RoomKey = "";
            public string FloorFinish = "porcelain"; // marble | porcelain | ceramic | hdf | epoxy
            public string WallFinish = "paint";      // paint | ceramic
            public string CeilingFinish = "plaster"; // plaster | gypsum_flat | gypsum_dropped | gypsum_moisture
            public double CeilingHeightM = 0.0;      // 0 => project default
            public double GypsumCoveM = 0.0;
        }

        internal sealed class GypsumZoneRecord
        {
            public string ZoneId = "";
            public string Name = "منطقة جيبس بورد";
            public string RoomName = "";
            public string GypsumKind = "dropped"; // flat | dropped | moisture_resistant | cove_soffit
            public double DropCm = 15.0;
            public double AreaSqm = 0.0;
            public double PerimeterM = 0.0;
            public double CoveLightM = 0.0;
            public List<Point2d> VerticesM = new List<Point2d>();
            public string PolyHandle = "";
        }

        internal sealed class ProductivityNormItem
        {
            public string Key = "";
            public string TitleAr = "";
            public string Trade = "معماري وتشطيبات"; // كهرباء | معماري وتشطيبات | مخصص
            public string Unit = "م²";
            public double CrewOutputPerDay = 10.0;
            public double SkilledWorkersPerCrew = 1.0;
            public double HelpersPerCrew = 1.0;
            public double EngineerHoursPerCrewDay = 0.5;
            public double WastePercent = 5.0;
            public double UnitPrice = 0.0;
            public bool IsUserCustomized = false;
        }

        internal sealed class CustomBoqRuleItem
        {
            public string RuleId = "";
            public string TitleAr = "";
            public string Trade = "مخصص";
            public string Unit = "م²";
            public string FormulaExpr = "";
            public double ManualQuantity = 0.0;
            public double CrewOutputPerDay = 12.0;
            public double SkilledWorkersPerCrew = 1.0;
            public double HelpersPerCrew = 1.0;
            public double EngineerHoursPerCrewDay = 0.5;
            public double WastePercent = 0.0;
            public double UnitPrice = 0.0;
        }

        internal sealed class BoqManpowerProjectConfig
        {
            public double DefaultCeilingHeightM = 3.00;
            public double DefaultDoorHeightM = 2.15;
            public double DefaultWindowHeightM = 1.20;
            public double DefaultWetWallTileHeightM = 2.40;
            public double HoursPerWorkday = 8.0;
            public double TargetDurationDays = 0.0;
            public bool AutoUpdateArchBoq = false;
            public bool AutoUpdateManpower = false;
            public Dictionary<string, RoomFinishOverride> RoomFinishes =
                new Dictionary<string, RoomFinishOverride>(StringComparer.OrdinalIgnoreCase);
            public List<GypsumZoneRecord> GypsumZones = new List<GypsumZoneRecord>();
            public Dictionary<string, ProductivityNormItem> Norms = CreateDefaultProductivityNorms();
            public List<CustomBoqRuleItem> CustomRules = new List<CustomBoqRuleItem>();
        }

        internal sealed class ArchRoomBoqRow
        {
            public string RoomId = "";
            public string RoomName = "";
            public string Category = "room";
            public double FloorAreaM2;
            public double PerimeterM;
            public double CeilingHeightM;
            public double GrossWallM2;
            public double OpeningsDeductedM2;
            public double NetWallFinishM2;
            public double MasonryNetM2;
            public double WallCeramicM2;
            public double SkirtingNetM;
            public double PlasterCeilingM2;
            public double GypsumBoardM2;
            public double GypsumCoveM;
            public string FloorFinishType = "porcelain";
            public string WallFinishType = "paint";
            public string CeilingFinishType = "plaster";
            public int DoorCount;
            public int WindowCount;
        }

        internal sealed class ArchBoqResult
        {
            public List<ArchRoomBoqRow> Rooms = new List<ArchRoomBoqRow>();
            public double TotalFloorM2;
            public double TotalCeilingM2;
            public double TotalGrossWallsM2;
            public double TotalOpeningsDeductedM2;
            public double TotalNetWallPlasterPaintM2;
            public double TotalNetMasonryM2;
            public double TotalWallCeramicM2;
            public double TotalSkirtingM;
            public double TotalMarbleFloorM2;
            public double TotalPorcelainFloorM2;
            public double TotalCeramicFloorM2;
            public double TotalHdfFloorM2;
            public double TotalOtherFloorM2;
            public double TotalPlainCeilingM2;
            public double TotalGypsumBoardM2;
            public double TotalGypsumCoveM;
            public double WetRoomsFloorM2;
            public double WetRoomsWallM2;
            public int TotalDoorsCount;
            public int TotalWindowsCount;
            public double TotalWindowsAreaM2;
        }

        internal sealed class ManpowerLineRow
        {
            public string ItemKey = "";
            public string TitleAr = "";
            public string Trade = "";
            public string Unit = "";
            public double NetQuantity;
            public double EffectiveMaterialQty;
            public double CrewOutputPerDay;
            public double CrewDays;
            public double SkilledHours;
            public double HelperHours;
            public double EngineerHours;
            public double TotalManHours;
            public int SuggestedSkilledWorkers;
            public int SuggestedHelpers;
            public double SuggestedEngineers;
            public double EstimatedCost;
            public string Notes = "";
        }

        internal sealed class ManpowerScheduleResult
        {
            public List<ManpowerLineRow> Lines = new List<ManpowerLineRow>();
            public double HoursPerWorkday = 8.0;
            public double TargetDurationDays = 0.0;
            public double TotalCrewDays;
            public double TotalSkilledHours;
            public double TotalHelperHours;
            public double TotalEngineerHours;
            public double GrandTotalManHours;
            public double ElecSkilledHours;
            public double ElecHelperHours;
            public double ElecEngineerHours;
            public double ArchSkilledHours;
            public double ArchHelperHours;
            public double ArchEngineerHours;
            public double TotalEstimatedCost;
            public int PeakSkilledWorkersNeeded;
            public int PeakHelpersNeeded;
            public double PeakEngineersNeeded;
        }

        internal static void EvictBoqManpowerCacheForDb(IntPtr dbKey)
        {
            if (dbKey == IntPtr.Zero) return;
            lock (s_lastCoordLock)
            {
                s_boqManpowerConfigByDb.Remove(dbKey);
            }
        }

        internal static Dictionary<string, ProductivityNormItem> CreateDefaultProductivityNorms()
        {
            Dictionary<string, ProductivityNormItem> norms =
                new Dictionary<string, ProductivityNormItem>(StringComparer.OrdinalIgnoreCase);

            Action<string, string, string, string, double, double, double, double, double> add =
                delegate(string k, string title, string trade, string unit, double outDay, double sk, double hl, double engH, double waste)
                {
                    norms[k] = new ProductivityNormItem
                    {
                        Key = k,
                        TitleAr = title,
                        Trade = trade,
                        Unit = unit,
                        CrewOutputPerDay = outDay,
                        SkilledWorkersPerCrew = sk,
                        HelpersPerCrew = hl,
                        EngineerHoursPerCrewDay = engH,
                        WastePercent = waste,
                        UnitPrice = 0.0,
                        IsUserCustomized = false
                    };
                };

            // Electrical Shop Drawing productivity norms
            add("elec_conduit_m", "تمديد مواسير كهرباء صلبة (PVC/EMT/RGS)", "كهرباء", "م.ط", 35.0, 1.0, 1.0, 0.5, 5.0);
            add("elec_flexible_m", "تمديد مواسير فليكسبل ووصلات الكشافات", "كهرباء", "م.ط", 45.0, 1.0, 1.0, 0.25, 5.0);
            add("elec_tray_m", "تركيب حوامل كابلات (Cable Tray/Ladder)", "كهرباء", "م.ط", 18.0, 2.0, 2.0, 0.8, 3.0);
            add("elec_wire_m", "سحب أسلاك كهرباء داخل المواسير", "كهرباء", "م.ط", 180.0, 1.0, 1.0, 0.5, 5.0);
            add("elec_cable_m", "مد وتثبيت كابلات قوى رئيسية", "كهرباء", "م.ط", 60.0, 2.0, 3.0, 1.0, 3.0);
            add("elec_box_ea", "تثبيت علب كهرباء وبواطات وعلب ترييح", "كهرباء", "حبة", 22.0, 1.0, 1.0, 0.25, 2.0);
            add("elec_socket_ea", "تركيب وتشطيب أفياش وبرايز قوى", "كهرباء", "حبة", 25.0, 1.0, 0.5, 0.25, 0.0);
            add("elec_switch_ea", "تركيب وتشطيب مفاتيح إنارة", "كهرباء", "حبة", 28.0, 1.0, 0.5, 0.25, 0.0);
            add("elec_luminaire_ea", "تركيب وتوصيل وحدات وكشافات الإنارة", "كهرباء", "حبة", 16.0, 1.0, 1.0, 0.5, 0.0);
            add("elec_support_hanger_ea", "تركيب سبورتات وتيشات وفيشر ويونسترات", "كهرباء", "سبورت", 14.0, 1.0, 1.0, 0.35, 0.0);
            add("elec_tray_fitting_ea", "تركيب تفريعات وتخفيضات ونوازل التراي (T/Cross/Reducer/Drop)", "كهرباء", "قطعة", 8.0, 1.0, 1.0, 0.4, 0.0);

            // Architectural & Finishes productivity norms
            add("arch_masonry_m2", "أعمال مباني طوب صافية (بعد خصم الفتحات)", "معماري وتشطيبات", "م²", 14.0, 1.0, 1.0, 0.5, 5.0);
            add("arch_plaster_m2", "أعمال بياض محارة داخلية صافية", "معماري وتشطيبات", "م²", 28.0, 1.0, 1.0, 0.5, 5.0);
            add("arch_paint_m2", "أعمال معجون ودهانات حوائط صافية", "معماري وتشطيبات", "م²", 45.0, 1.0, 0.5, 0.25, 8.0);
            add("arch_wall_ceramic_m2", "تركيب سيراميك حوائط (حمام/مطبخ)", "معماري وتشطيبات", "م²", 14.0, 1.0, 1.0, 0.5, 7.0);
            add("arch_floor_marble_m2", "تركيب وجلي أرضيات رخام", "معماري وتشطيبات", "م²", 12.0, 1.0, 1.5, 0.75, 8.0);
            add("arch_floor_porcelain_m2", "تركيب أرضيات بورسلين", "معماري وتشطيبات", "م²", 18.0, 1.0, 1.0, 0.5, 7.0);
            add("arch_floor_ceramic_m2", "تركيب أرضيات سيراميك", "معماري وتشطيبات", "م²", 22.0, 1.0, 1.0, 0.5, 7.0);
            add("arch_floor_hdf_m2", "تركيب أرضيات باركيه / HDF", "معماري وتشطيبات", "م²", 30.0, 1.0, 1.0, 0.25, 5.0);
            add("arch_skirting_m", "تركيب وزرات أرضيات صافية (بعد خصم الأبواب)", "معماري وتشطيبات", "م.ط", 35.0, 1.0, 0.5, 0.2, 5.0);
            add("arch_ceiling_paint_m2", "محارة ودهان أسقف عادية", "معماري وتشطيبات", "م²", 32.0, 1.0, 1.0, 0.4, 5.0);
            add("arch_gypsum_m2", "توريد وتركيب أسقف جيبس بورد (Gypsum Board)", "معماري وتشطيبات", "م²", 16.0, 1.0, 1.0, 0.5, 8.0);
            add("arch_gypsum_cove_m", "توريد وتركيب بيت نور / كرانيش جيبس بورد", "معماري وتشطيبات", "م.ط", 14.0, 1.0, 1.0, 0.5, 5.0);
            add("arch_doors_ea", "توريد وتركيب أبواب شاملة الحلق", "معماري وتشطيبات", "حبة", 4.0, 1.0, 1.0, 0.25, 0.0);
            add("arch_windows_m2", "توريد وتركيب شبابيك بزجاج مزدوج", "معماري وتشطيبات", "م²", 6.0, 1.0, 1.0, 0.25, 0.0);

            return norms;
        }

        // ==================== NOD + Disk Persistence ====================

        internal static BoqManpowerProjectConfig GetOrLoadBoqManpowerConfig(Document doc, Database db)
        {
            EnsureDocDestroyedHook();
            if (db == null) return new BoqManpowerProjectConfig();
            IntPtr key = db.UnmanagedObject;
            lock (s_lastCoordLock)
            {
                BoqManpowerProjectConfig cached;
                if (s_boqManpowerConfigByDb.TryGetValue(key, out cached) && cached != null)
                    return cached;
            }

            BoqManpowerProjectConfig cfg = new BoqManpowerProjectConfig();
            bool loadedFromNod = false;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DBDictionary nod = tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                    if (nod != null && nod.Contains(BoqManpowerDictName))
                    {
                        Xrecord xrec = tr.GetObject(nod.GetAt(BoqManpowerDictName), OpenMode.ForRead) as Xrecord;
                        if (xrec != null && xrec.Data != null)
                        {
                            using (ResultBuffer rb = xrec.Data)
                            {
                                StringBuilder sb = new StringBuilder();
                                foreach (TypedValue tv in rb)
                                    if (tv.Value != null) sb.Append(tv.Value.ToString());
                                string json = sb.ToString().Trim();
                                if (!string.IsNullOrEmpty(json))
                                {
                                    Dictionary<string, object> parsed = SimpleJson.DeserializeObject(json) as Dictionary<string, object>;
                                    if (parsed != null)
                                    {
                                        cfg = DictToBoqManpowerConfig(parsed);
                                        loadedFromNod = true;
                                    }
                                }
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("BoqManpower.LoadNod", ex);
            }

            if (!loadedFromNod)
            {
                try
                {
                    string prim, mir, idx, dPath;
                    ResolveProjectDbPaths(doc, db, out prim, out mir, out idx, out dPath);
                    string diskPath = (!string.IsNullOrEmpty(prim) && File.Exists(prim))
                        ? prim
                        : ((!string.IsNullOrEmpty(mir) && File.Exists(mir)) ? mir : null);
                    if (!string.IsNullOrEmpty(diskPath))
                    {
                        Dictionary<string, object> root = SimpleJson.DeserializeObject(File.ReadAllText(diskPath, Encoding.UTF8)) as Dictionary<string, object>;
                        if (root != null && root.ContainsKey("boq_manpower_config"))
                        {
                            Dictionary<string, object> sub = root["boq_manpower_config"] as Dictionary<string, object>;
                            if (sub != null) cfg = DictToBoqManpowerConfig(sub);
                        }
                    }
                }
                catch (Exception ex)
                {
                    CadDiagnosticLog.Warn("BoqManpower.LoadDisk", ex);
                }
            }

            lock (s_lastCoordLock)
            {
                s_boqManpowerConfigByDb[key] = cfg;
            }
            return cfg;
        }

        internal static void SaveBoqManpowerConfig(Document doc, Database db, Transaction tr, BoqManpowerProjectConfig cfg)
        {
            if (db == null || cfg == null) return;
            lock (s_lastCoordLock)
            {
                EnsureDocDestroyedHook();
                s_boqManpowerConfigByDb[db.UnmanagedObject] = cfg;
            }
            if (tr != null)
            {
                try
                {
                    string json = SimpleJson.Serialize(BoqManpowerConfigToDict(cfg));
                    DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
                    Xrecord xrec;
                    if (nod.Contains(BoqManpowerDictName))
                        xrec = (Xrecord)tr.GetObject(nod.GetAt(BoqManpowerDictName), OpenMode.ForWrite);
                    else
                    {
                        xrec = new Xrecord();
                        nod.SetAt(BoqManpowerDictName, xrec);
                        tr.AddNewlyCreatedDBObject(xrec, true);
                    }
                    List<TypedValue> tvs = new List<TypedValue>();
                    const int chunk = 200;
                    for (int i = 0; i < json.Length; i += chunk)
                    {
                        int len = Math.Min(chunk, json.Length - i);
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
                    CadDiagnosticLog.Warn("BoqManpower.SaveNod", ex);
                }
            }

            lock (s_lastCoordLock)
            {
                SaveProjectDatabaseToDiskLocked(doc, db);
            }
        }

        internal static Dictionary<string, object> BoqManpowerConfigToDict(BoqManpowerProjectConfig cfg)
        {
            if (cfg == null) cfg = new BoqManpowerProjectConfig();
            Dictionary<string, object> finishesDict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, RoomFinishOverride> kv in cfg.RoomFinishes)
            {
                if (kv.Value == null) continue;
                finishesDict[kv.Key] = new Dictionary<string, object>
                {
                    { "room_key", kv.Value.RoomKey },
                    { "floor_finish", kv.Value.FloorFinish },
                    { "wall_finish", kv.Value.WallFinish },
                    { "ceiling_finish", kv.Value.CeilingFinish },
                    { "ceiling_height_m", Math.Round(kv.Value.CeilingHeightM, 3) },
                    { "gypsum_cove_m", Math.Round(kv.Value.GypsumCoveM, 3) }
                };
            }

            List<object> gypOut = new List<object>();
            for (int i = 0; i < cfg.GypsumZones.Count; i++)
            {
                GypsumZoneRecord g = cfg.GypsumZones[i];
                if (g == null) continue;
                List<object> pts = new List<object>();
                for (int vi = 0; vi < g.VerticesM.Count; vi++)
                    pts.Add(new double[] { Math.Round(g.VerticesM[vi].X, 4), Math.Round(g.VerticesM[vi].Y, 4) });
                gypOut.Add(new Dictionary<string, object>
                {
                    { "zone_id", g.ZoneId },
                    { "name", g.Name },
                    { "room_name", g.RoomName },
                    { "gypsum_kind", g.GypsumKind },
                    { "drop_cm", Math.Round(g.DropCm, 2) },
                    { "area_sqm", Math.Round(g.AreaSqm, 3) },
                    { "perimeter_m", Math.Round(g.PerimeterM, 3) },
                    { "cove_light_m", Math.Round(g.CoveLightM, 3) },
                    { "poly_handle", g.PolyHandle },
                    { "vertices_m", pts }
                });
            }

            Dictionary<string, object> normsDict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, ProductivityNormItem> kv in cfg.Norms)
            {
                ProductivityNormItem n = kv.Value;
                if (n == null) continue;
                normsDict[kv.Key] = new Dictionary<string, object>
                {
                    { "key", n.Key },
                    { "title_ar", n.TitleAr },
                    { "trade", n.Trade },
                    { "unit", n.Unit },
                    { "crew_output_per_day", Math.Round(n.CrewOutputPerDay, 3) },
                    { "skilled_workers_per_crew", Math.Round(n.SkilledWorkersPerCrew, 2) },
                    { "helpers_per_crew", Math.Round(n.HelpersPerCrew, 2) },
                    { "engineer_hours_per_crew_day", Math.Round(n.EngineerHoursPerCrewDay, 2) },
                    { "waste_percent", Math.Round(n.WastePercent, 2) },
                    { "unit_price", Math.Round(n.UnitPrice, 2) },
                    { "is_user_customized", n.IsUserCustomized }
                };
            }

            List<object> rulesOut = new List<object>();
            for (int i = 0; i < cfg.CustomRules.Count; i++)
            {
                CustomBoqRuleItem r = cfg.CustomRules[i];
                if (r == null) continue;
                rulesOut.Add(new Dictionary<string, object>
                {
                    { "rule_id", r.RuleId },
                    { "title_ar", r.TitleAr },
                    { "trade", r.Trade },
                    { "unit", r.Unit },
                    { "formula_expr", r.FormulaExpr },
                    { "manual_quantity", Math.Round(r.ManualQuantity, 3) },
                    { "crew_output_per_day", Math.Round(r.CrewOutputPerDay, 3) },
                    { "skilled_workers_per_crew", Math.Round(r.SkilledWorkersPerCrew, 2) },
                    { "helpers_per_crew", Math.Round(r.HelpersPerCrew, 2) },
                    { "engineer_hours_per_crew_day", Math.Round(r.EngineerHoursPerCrewDay, 2) },
                    { "waste_percent", Math.Round(r.WastePercent, 2) },
                    { "unit_price", Math.Round(r.UnitPrice, 2) }
                });
            }

            return new Dictionary<string, object>
            {
                { "default_ceiling_height_m", Math.Round(cfg.DefaultCeilingHeightM, 3) },
                { "default_door_height_m", Math.Round(cfg.DefaultDoorHeightM, 3) },
                { "default_window_height_m", Math.Round(cfg.DefaultWindowHeightM, 3) },
                { "default_wet_wall_tile_height_m", Math.Round(cfg.DefaultWetWallTileHeightM, 3) },
                { "hours_per_workday", Math.Round(cfg.HoursPerWorkday, 2) },
                { "target_duration_days", Math.Round(cfg.TargetDurationDays, 2) },
                { "auto_update_arch_boq", cfg.AutoUpdateArchBoq },
                { "auto_update_manpower", cfg.AutoUpdateManpower },
                { "room_finishes", finishesDict },
                { "gypsum_zones", gypOut },
                { "norms", normsDict },
                { "custom_rules", rulesOut }
            };
        }

        internal static BoqManpowerProjectConfig DictToBoqManpowerConfig(Dictionary<string, object> d)
        {
            BoqManpowerProjectConfig cfg = new BoqManpowerProjectConfig();
            if (d == null) return cfg;
            cfg.DefaultCeilingHeightM = Math.Max(2.0, Math.Min(15.0, GetDouble(d, "default_ceiling_height_m", 3.00)));
            cfg.DefaultDoorHeightM = Math.Max(1.6, Math.Min(4.0, GetDouble(d, "default_door_height_m", 2.15)));
            cfg.DefaultWindowHeightM = Math.Max(0.4, Math.Min(4.0, GetDouble(d, "default_window_height_m", 1.20)));
            cfg.DefaultWetWallTileHeightM = Math.Max(1.2, Math.Min(6.0, GetDouble(d, "default_wet_wall_tile_height_m", 2.40)));
            cfg.HoursPerWorkday = Math.Max(4.0, Math.Min(16.0, GetDouble(d, "hours_per_workday", 8.0)));
            cfg.TargetDurationDays = Math.Max(0.0, GetDouble(d, "target_duration_days", 0.0));
            cfg.AutoUpdateArchBoq = GetBool(d, "auto_update_arch_boq", false);
            cfg.AutoUpdateManpower = GetBool(d, "auto_update_manpower", false);

            Dictionary<string, object> rf = d.ContainsKey("room_finishes") ? d["room_finishes"] as Dictionary<string, object> : null;
            if (rf != null)
            {
                foreach (KeyValuePair<string, object> kv in rf)
                {
                    Dictionary<string, object> v = kv.Value as Dictionary<string, object>;
                    if (v == null) continue;
                    cfg.RoomFinishes[kv.Key] = new RoomFinishOverride
                    {
                        RoomKey = GetStr(v, "room_key") ?? kv.Key,
                        FloorFinish = GetStr(v, "floor_finish") ?? "porcelain",
                        WallFinish = GetStr(v, "wall_finish") ?? "paint",
                        CeilingFinish = GetStr(v, "ceiling_finish") ?? "plaster",
                        CeilingHeightM = Math.Max(0.0, GetDouble(v, "ceiling_height_m", 0.0)),
                        GypsumCoveM = Math.Max(0.0, GetDouble(v, "gypsum_cove_m", 0.0))
                    };
                }
            }

            foreach (object go in AsListObj(d.ContainsKey("gypsum_zones") ? d["gypsum_zones"] : null))
            {
                Dictionary<string, object> gd = go as Dictionary<string, object>;
                if (gd == null) continue;
                GypsumZoneRecord g = new GypsumZoneRecord();
                g.ZoneId = GetStr(gd, "zone_id") ?? ("G" + (cfg.GypsumZones.Count + 1));
                g.Name = GetStr(gd, "name") ?? g.ZoneId;
                g.RoomName = GetStr(gd, "room_name") ?? "";
                g.GypsumKind = GetStr(gd, "gypsum_kind") ?? "dropped";
                g.DropCm = GetDouble(gd, "drop_cm", 15.0);
                g.AreaSqm = GetDouble(gd, "area_sqm", 0.0);
                g.PerimeterM = GetDouble(gd, "perimeter_m", 0.0);
                g.CoveLightM = GetDouble(gd, "cove_light_m", 0.0);
                g.PolyHandle = GetStr(gd, "poly_handle") ?? "";
                foreach (object vo in AsListObj(gd.ContainsKey("vertices_m") ? gd["vertices_m"] : null))
                {
                    List<object> xy = AsListObj(vo);
                    if (xy.Count >= 2)
                        g.VerticesM.Add(new Point2d(
                            Convert.ToDouble(xy[0], CultureInfo.InvariantCulture),
                            Convert.ToDouble(xy[1], CultureInfo.InvariantCulture)));
                }
                cfg.GypsumZones.Add(g);
            }

            Dictionary<string, object> nMap = d.ContainsKey("norms") ? d["norms"] as Dictionary<string, object> : null;
            if (nMap != null)
            {
                foreach (KeyValuePair<string, object> kv in nMap)
                {
                    Dictionary<string, object> nd = kv.Value as Dictionary<string, object>;
                    if (nd == null) continue;
                    string k = GetStr(nd, "key") ?? kv.Key;
                    cfg.Norms[k] = new ProductivityNormItem
                    {
                        Key = k,
                        TitleAr = GetStr(nd, "title_ar") ?? k,
                        Trade = GetStr(nd, "trade") ?? "معماري وتشطيبات",
                        Unit = GetStr(nd, "unit") ?? "م²",
                        CrewOutputPerDay = Math.Max(0.1, GetDouble(nd, "crew_output_per_day", 10.0)),
                        SkilledWorkersPerCrew = Math.Max(0.0, GetDouble(nd, "skilled_workers_per_crew", 1.0)),
                        HelpersPerCrew = Math.Max(0.0, GetDouble(nd, "helpers_per_crew", 1.0)),
                        EngineerHoursPerCrewDay = Math.Max(0.0, GetDouble(nd, "engineer_hours_per_crew_day", 0.5)),
                        WastePercent = Math.Max(0.0, GetDouble(nd, "waste_percent", 5.0)),
                        UnitPrice = Math.Max(0.0, GetDouble(nd, "unit_price", 0.0)),
                        IsUserCustomized = GetBool(nd, "is_user_customized", false)
                    };
                }
            }

            foreach (object ro in AsListObj(d.ContainsKey("custom_rules") ? d["custom_rules"] : null))
            {
                Dictionary<string, object> rd = ro as Dictionary<string, object>;
                if (rd == null) continue;
                cfg.CustomRules.Add(new CustomBoqRuleItem
                {
                    RuleId = GetStr(rd, "rule_id") ?? ("RULE_" + (cfg.CustomRules.Count + 1)),
                    TitleAr = GetStr(rd, "title_ar") ?? "بند مخصص",
                    Trade = GetStr(rd, "trade") ?? "مخصص",
                    Unit = GetStr(rd, "unit") ?? "م²",
                    FormulaExpr = GetStr(rd, "formula_expr") ?? "",
                    ManualQuantity = Math.Max(0.0, GetDouble(rd, "manual_quantity", 0.0)),
                    CrewOutputPerDay = Math.Max(0.1, GetDouble(rd, "crew_output_per_day", 12.0)),
                    SkilledWorkersPerCrew = Math.Max(0.0, GetDouble(rd, "skilled_workers_per_crew", 1.0)),
                    HelpersPerCrew = Math.Max(0.0, GetDouble(rd, "helpers_per_crew", 1.0)),
                    EngineerHoursPerCrewDay = Math.Max(0.0, GetDouble(rd, "engineer_hours_per_crew_day", 0.5)),
                    WastePercent = Math.Max(0.0, GetDouble(rd, "waste_percent", 0.0)),
                    UnitPrice = Math.Max(0.0, GetDouble(rd, "unit_price", 0.0))
                });
            }
            return cfg;
        }

        // ==================== Geometry Helpers (Curved Bulge + Shared Wall Deduplication) ====================

        internal static List<Point2d> TessellateDynVerticesM(List<DynVertex2d> verts, out bool hasCurves)
        {
            hasCurves = false;
            List<Point2d> pts = new List<Point2d>();
            if (verts == null || verts.Count < 2) return pts;
            int n = verts.Count;
            for (int i = 0; i < n; i++)
            {
                DynVertex2d a = verts[i];
                DynVertex2d b = verts[(i + 1) % n];
                pts.Add(new Point2d(a.X, a.Y));

                double bulge = a.Bulge;
                if (Math.Abs(bulge) < 1e-4) continue;
                hasCurves = true;

                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double chord = Math.Sqrt(dx * dx + dy * dy);
                if (chord < 1e-5) continue;

                // AutoCAD Polyline bulge convention: bulge = tan(theta/4), +theta = CCW sweep
                double theta = 4.0 * Math.Atan(bulge);
                double cotHalf = (1.0 - bulge * bulge) / (2.0 * bulge);
                double cx = (a.X + b.X) * 0.5 + 0.5 * cotHalf * (-dy);
                double cy = (a.Y + b.Y) * 0.5 + 0.5 * cotHalf * dx;
                double radius = Math.Sqrt((a.X - cx) * (a.X - cx) + (a.Y - cy) * (a.Y - cy));
                double startAng = Math.Atan2(a.Y - cy, a.X - cx);
                int steps = Math.Max(8, Math.Min(24, (int)Math.Ceiling(Math.Abs(theta) / 0.18)));
                for (int k = 1; k < steps; k++)
                {
                    double frac = (double)k / steps;
                    double ang = startAng + theta * frac;
                    pts.Add(new Point2d(cx + radius * Math.Cos(ang), cy + radius * Math.Sin(ang)));
                }
            }
            return pts;
        }

        private static bool IsWetSpace(string category, string roomName)
        {
            string s = ((category ?? "") + " " + (roomName ?? "")).ToLowerInvariant();
            return s.Contains("bath") || s.Contains("toilet") || s.Contains("wc") || s.Contains("wet") ||
                   s.Contains("kitchen") || s.Contains("laundry") ||
                   s.Contains("حمام") || s.Contains("مطبخ") || s.Contains("تواليت") || s.Contains("دورة مياه") || s.Contains("مغسلة");
        }

        private static bool IsMarbleDefaultSpace(string category, string roomName)
        {
            string s = ((category ?? "") + " " + (roomName ?? "")).ToLowerInvariant();
            return s.Contains("living") || s.Contains("reception") || s.Contains("salon") || s.Contains("hall") ||
                   s.Contains("corridor") || s.Contains("lobby") || s.Contains("dining") ||
                   s.Contains("صالة") || s.Contains("ريسبشن") || s.Contains("استقبال") || s.Contains("ممر") || s.Contains("طرق") || s.Contains("معيشة");
        }

        private static string InferArchCategoryFromName(string roomName)
        {
            string s = (roomName ?? "").ToLowerInvariant();
            if (s.Contains("حمام") || s.Contains("bath") || s.Contains("wc") || s.Contains("تواليت")) return "bathroom";
            if (s.Contains("مطبخ") || s.Contains("kitchen")) return "kitchen";
            if (s.Contains("صالة") || s.Contains("ريسبشن") || s.Contains("reception") || s.Contains("living")) return "living";
            if (s.Contains("ممر") || s.Contains("corridor") || s.Contains("hall")) return "corridor";
            if (s.Contains("مكتب") || s.Contains("office")) return "office";
            if (s.Contains("نوم") || s.Contains("bed")) return "bedroom";
            return "room";
        }

        private sealed class ArchRoomEdgeInfo
        {
            public int RoomIndex;
            public Point2d A;
            public Point2d B;
            public double LengthM;
            public double Ux;
            public double Uy;
            public double SharedFraction; // [0..1]
        }

        private static double ComputeSegmentsCollinearOverlapRatio(
            ArchRoomEdgeInfo a,
            ArchRoomEdgeInfo b,
            double maxPerpTol)
        {
            if (a.LengthM < 0.05 || b.LengthM < 0.05) return 0.0;
            double cross = Math.Abs(a.Ux * b.Uy - a.Uy * b.Ux);
            if (cross > 0.12) return 0.0; // not parallel

            double nx = -a.Uy, ny = a.Ux;
            double perp1 = Math.Abs((b.A.X - a.A.X) * nx + (b.A.Y - a.A.Y) * ny);
            double perp2 = Math.Abs((b.B.X - a.A.X) * nx + (b.B.Y - a.A.Y) * ny);
            if (perp1 > maxPerpTol || perp2 > maxPerpTol) return 0.0;

            double t0 = (b.A.X - a.A.X) * a.Ux + (b.A.Y - a.A.Y) * a.Uy;
            double t1 = (b.B.X - a.A.X) * a.Ux + (b.B.Y - a.A.Y) * a.Uy;
            double minB = Math.Min(t0, t1);
            double maxB = Math.Max(t0, t1);
            double ov = Math.Min(a.LengthM, maxB) - Math.Max(0.0, minB);
            if (ov <= 0.15) return 0.0;
            return Math.Max(0.0, Math.Min(1.0, ov / a.LengthM));
        }

        // ==================== Live Architectural & Finishing BOQ Calculator ====================

        internal static ArchBoqResult ComputeArchitecturalFinishesTakeoff(
            DynArchState dynState,
            List<RoomPolygonInfo> fallbackStaticRooms,
            BoqManpowerProjectConfig cfg)
        {
            ArchBoqResult result = new ArchBoqResult();
            if (cfg == null) cfg = new BoqManpowerProjectConfig();

            List<string> rIds = new List<string>();
            List<string> rNames = new List<string>();
            List<string> rCats = new List<string>();
            List<double> rAreas = new List<double>();
            List<double> rPerims = new List<double>();
            List<double> rWallThicks = new List<double>();
            List<List<Point2d>> rPolys = new List<List<Point2d>>();

            if (dynState != null && dynState.Rooms != null && dynState.Rooms.Count > 0)
            {
                for (int i = 0; i < dynState.Rooms.Count; i++)
                {
                    DynRoomRecord dr = dynState.Rooms[i];
                    if (dr == null || dr.Vertices == null || dr.Vertices.Count < 3) continue;
                    bool hasCurves;
                    List<Point2d> tess = TessellateDynVerticesM(dr.Vertices, out hasCurves);
                    if (tess.Count < 3) continue;

                    double a, p, cx, cy, minX, minY, maxX, maxY, axisRad;
                    bool isRect, isCirc;
                    ComputePolygonMetrics(tess, hasCurves, out a, out p, out cx, out cy, out minX, out minY, out maxX, out maxY, out isRect, out isCirc, out axisRad);
                    rIds.Add(!string.IsNullOrWhiteSpace(dr.RoomId) ? dr.RoomId : ("R" + (i + 1)));
                    rNames.Add(!string.IsNullOrWhiteSpace(dr.Name) ? dr.Name : ("غرفة " + (i + 1)));
                    rCats.Add(!string.IsNullOrWhiteSpace(dr.Category) ? dr.Category : InferArchCategoryFromName(dr.Name));
                    rAreas.Add(a);
                    rPerims.Add(p);
                    rWallThicks.Add(dr.WallThicknessM > 0.05 ? dr.WallThicknessM : dynState.DefaultExtWallThicknessM);
                    rPolys.Add(tess);
                }
            }
            else if (fallbackStaticRooms != null && fallbackStaticRooms.Count > 0)
            {
                for (int i = 0; i < fallbackStaticRooms.Count; i++)
                {
                    RoomPolygonInfo sr = fallbackStaticRooms[i];
                    if (sr == null || sr.VerticesM == null || sr.VerticesM.Count < 3) continue;
                    rIds.Add(!string.IsNullOrWhiteSpace(sr.Id) ? sr.Id : ("R" + (i + 1)));
                    rNames.Add(!string.IsNullOrWhiteSpace(sr.Name) ? sr.Name : ("غرفة " + (i + 1)));
                    rCats.Add(InferArchCategoryFromName(sr.Name));
                    rAreas.Add(Math.Max(0.1, sr.AreaM2));
                    rPerims.Add(Math.Max(0.4, sr.PerimeterM));
                    rWallThicks.Add(0.20);
                    rPolys.Add(sr.VerticesM);
                }
            }

            int roomCount = rPolys.Count;
            if (roomCount == 0) return result;

            // Build per-room edge table and detect shared walls so Masonry isn't double-counted
            List<List<ArchRoomEdgeInfo>> roomEdges = new List<List<ArchRoomEdgeInfo>>(roomCount);
            for (int ri = 0; ri < roomCount; ri++)
            {
                List<Point2d> poly = rPolys[ri];
                List<ArchRoomEdgeInfo> edges = new List<ArchRoomEdgeInfo>();
                for (int vi = 0; vi < poly.Count; vi++)
                {
                    Point2d p0 = poly[vi];
                    Point2d p1 = poly[(vi + 1) % poly.Count];
                    double dx = p1.X - p0.X;
                    double dy = p1.Y - p0.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < 1e-4) continue;
                    edges.Add(new ArchRoomEdgeInfo
                    {
                        RoomIndex = ri,
                        A = p0,
                        B = p1,
                        LengthM = len,
                        Ux = dx / len,
                        Uy = dy / len,
                        SharedFraction = 0.0
                    });
                }
                roomEdges.Add(edges);
            }

            for (int i = 0; i < roomCount; i++)
            {
                for (int j = i + 1; j < roomCount; j++)
                {
                    double tol = Math.Max(0.26, Math.Max(rWallThicks[i], rWallThicks[j]) + 0.08);
                    for (int ei = 0; ei < roomEdges[i].Count; ei++)
                    {
                        for (int ej = 0; ej < roomEdges[j].Count; ej++)
                        {
                            double ovA = ComputeSegmentsCollinearOverlapRatio(roomEdges[i][ei], roomEdges[j][ej], tol);
                            if (ovA > 0.0)
                            {
                                double ovB = ComputeSegmentsCollinearOverlapRatio(roomEdges[j][ej], roomEdges[i][ei], tol);
                                roomEdges[i][ei].SharedFraction = Math.Min(1.0, roomEdges[i][ei].SharedFraction + ovA);
                                roomEdges[j][ej].SharedFraction = Math.Min(1.0, roomEdges[j][ej].SharedFraction + ovB);
                            }
                        }
                    }
                }
            }

            // Initialize room rows with resolved finish presets/overrides
            double[] roomH = new double[roomCount];
            double[] openDeductFaceM2 = new double[roomCount];
            double[] doorDeductWidthM = new double[roomCount];
            int[] doorCntRoom = new int[roomCount];
            int[] winCntRoom = new int[roomCount];
            double[] roomGypsumZoneAreaM2 = new double[roomCount];
            double[] roomGypsumZoneCoveM = new double[roomCount];

            for (int ri = 0; ri < roomCount; ri++)
            {
                RoomFinishOverride ov = FindRoomFinishOverride(cfg, rIds[ri], rNames[ri], rCats[ri]);
                double ceilH = (ov != null && ov.CeilingHeightM > 0.5) ? ov.CeilingHeightM : cfg.DefaultCeilingHeightM;
                roomH[ri] = ceilH;

                bool wet = IsWetSpace(rCats[ri], rNames[ri]);
                bool marbleDef = IsMarbleDefaultSpace(rCats[ri], rNames[ri]);
                string floorFin = ov != null && !string.IsNullOrWhiteSpace(ov.FloorFinish)
                    ? ov.FloorFinish.Trim().ToLowerInvariant()
                    : (wet ? "ceramic" : (marbleDef ? "marble" : "porcelain"));
                string wallFin = ov != null && !string.IsNullOrWhiteSpace(ov.WallFinish)
                    ? ov.WallFinish.Trim().ToLowerInvariant()
                    : (wet ? "ceramic" : "paint");
                string ceilFin = ov != null && !string.IsNullOrWhiteSpace(ov.CeilingFinish)
                    ? ov.CeilingFinish.Trim().ToLowerInvariant()
                    : "plaster";

                double masonryLenM = 0.0;
                for (int ei = 0; ei < roomEdges[ri].Count; ei++)
                {
                    ArchRoomEdgeInfo edge = roomEdges[ri][ei];
                    masonryLenM += edge.LengthM * (1.0 - 0.5 * edge.SharedFraction);
                }

                ArchRoomBoqRow row = new ArchRoomBoqRow();
                row.RoomId = rIds[ri];
                row.RoomName = rNames[ri];
                row.Category = rCats[ri];
                row.FloorAreaM2 = Math.Round(rAreas[ri], 3);
                row.PerimeterM = Math.Round(rPerims[ri], 3);
                row.CeilingHeightM = Math.Round(ceilH, 2);
                row.GrossWallM2 = Math.Round(rPerims[ri] * ceilH, 3);
                row.MasonryNetM2 = Math.Round(masonryLenM * ceilH, 3);
                row.FloorFinishType = floorFin;
                row.WallFinishType = wallFin;
                row.CeilingFinishType = ceilFin;
                row.GypsumCoveM = ov != null ? Math.Max(0.0, ov.GypsumCoveM) : 0.0;
                result.Rooms.Add(row);
            }

            // Deduct Doors & Windows from abutting room wall faces + once from shared masonry
            double totalUniqueOpeningsM2 = 0.0;
            if (dynState != null && dynState.Openings != null)
            {
                for (int oi = 0; oi < dynState.Openings.Count; oi++)
                {
                    DynOpeningRecord op = dynState.Openings[oi];
                    if (op == null) continue;
                    bool isWin = string.Equals(op.Kind, "window", StringComparison.OrdinalIgnoreCase);
                    double opH = isWin ? cfg.DefaultWindowHeightM : cfg.DefaultDoorHeightM;
                    double opArea = Math.Max(0.1, op.WidthM) * opH;

                    if (isWin)
                    {
                        result.TotalWindowsCount++;
                        result.TotalWindowsAreaM2 += opArea;
                    }
                    else
                    {
                        result.TotalDoorsCount++;
                    }

                    List<int> hitRooms = new List<int>();
                    for (int ri = 0; ri < roomCount; ri++)
                    {
                        double maxTol = Math.Max(0.32, rWallThicks[ri] + 0.12);
                        bool touches = false;
                        for (int ei = 0; ei < roomEdges[ri].Count; ei++)
                        {
                            ArchRoomEdgeInfo e = roomEdges[ri][ei];
                            if (PointToSegmentDistance2D(op.X, op.Y, e.A.X, e.A.Y, e.B.X, e.B.Y) <= maxTol)
                            {
                                touches = true;
                                break;
                            }
                        }
                        if (!touches && !string.IsNullOrWhiteSpace(op.RoomId) &&
                            string.Equals(rIds[ri], op.RoomId, StringComparison.OrdinalIgnoreCase))
                        {
                            touches = true;
                        }
                        if (touches) hitRooms.Add(ri);
                    }

                    if (hitRooms.Count == 0 && roomCount > 0)
                    {
                        // Attach to nearest room boundary fallback
                        int bestR = 0;
                        double bestD = double.MaxValue;
                        for (int ri = 0; ri < roomCount; ri++)
                        {
                            double d = DistanceToPolygonBoundary(rPolys[ri], op.X, op.Y);
                            if (d < bestD) { bestD = d; bestR = ri; }
                        }
                        if (bestD <= 1.2) hitRooms.Add(bestR);
                    }

                    if (hitRooms.Count > 0)
                    {
                        double effOpArea = Math.Min(opArea, op.WidthM * roomH[hitRooms[0]]);
                        totalUniqueOpeningsM2 += effOpArea;
                        for (int hi = 0; hi < hitRooms.Count; hi++)
                        {
                            int rIdx = hitRooms[hi];
                            double clampedArea = Math.Min(opArea, op.WidthM * roomH[rIdx]);
                            openDeductFaceM2[rIdx] += clampedArea;
                            if (isWin) winCntRoom[rIdx]++;
                            else
                            {
                                doorCntRoom[rIdx]++;
                                doorDeductWidthM[rIdx] += op.WidthM;
                            }
                        }
                        // Deduct opening once proportionally from the primary room's shared masonry tally
                        result.Rooms[hitRooms[0]].MasonryNetM2 = Math.Max(0.0,
                            result.Rooms[hitRooms[0]].MasonryNetM2 - effOpArea);
                    }
                }
            }

            // Map custom Gypsum Board zones to rooms (by room name or centroid containment)
            double unassignedGypsumM2 = 0.0;
            double unassignedGypsumCoveM = 0.0;
            if (cfg.GypsumZones != null)
            {
                for (int gi = 0; gi < cfg.GypsumZones.Count; gi++)
                {
                    GypsumZoneRecord gz = cfg.GypsumZones[gi];
                    if (gz == null) continue;
                    double area = gz.AreaSqm;
                    double perim = gz.PerimeterM;
                    if (gz.VerticesM != null && gz.VerticesM.Count >= 3)
                    {
                        double a, p, cx, cy, minX, minY, maxX, maxY, ax;
                        bool ir, ic;
                        ComputePolygonMetrics(gz.VerticesM, false, out a, out p, out cx, out cy, out minX, out minY, out maxX, out maxY, out ir, out ic, out ax);
                        area = a;
                        perim = p;
                        gz.AreaSqm = Math.Round(a, 3);
                        gz.PerimeterM = Math.Round(p, 3);
                    }
                    double coveM = gz.CoveLightM > 1e-3 ? gz.CoveLightM :
                        ((string.Equals(gz.GypsumKind, "dropped", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(gz.GypsumKind, "cove_soffit", StringComparison.OrdinalIgnoreCase)) ? perim : 0.0);

                    int matchedRoom = -1;
                    if (!string.IsNullOrWhiteSpace(gz.RoomName))
                    {
                        for (int ri = 0; ri < roomCount; ri++)
                        {
                            if (string.Equals(rNames[ri], gz.RoomName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(rIds[ri], gz.RoomName.Trim(), StringComparison.OrdinalIgnoreCase))
                            {
                                matchedRoom = ri;
                                break;
                            }
                        }
                    }
                    if (matchedRoom < 0 && gz.VerticesM != null && gz.VerticesM.Count >= 3)
                    {
                        Point2d cen = ComputePolygonCentroidM(gz.VerticesM);
                        for (int ri = 0; ri < roomCount; ri++)
                        {
                            if (IsPointInPolygon2D(rPolys[ri], cen.X, cen.Y))
                            {
                                matchedRoom = ri;
                                break;
                            }
                        }
                    }

                    if (matchedRoom >= 0)
                    {
                        roomGypsumZoneAreaM2[matchedRoom] += area;
                        roomGypsumZoneCoveM[matchedRoom] += coveM;
                    }
                    else
                    {
                        unassignedGypsumM2 += area;
                        unassignedGypsumCoveM += coveM;
                    }
                }
            }

            // Finalize per-room net quantities & project rollups
            for (int ri = 0; ri < roomCount; ri++)
            {
                ArchRoomBoqRow row = result.Rooms[ri];
                row.DoorCount = doorCntRoom[ri];
                row.WindowCount = winCntRoom[ri];
                row.OpeningsDeductedM2 = Math.Round(openDeductFaceM2[ri], 3);

                double netWalls = Math.Max(0.0, row.GrossWallM2 - openDeductFaceM2[ri]);
                if (string.Equals(row.WallFinishType, "ceramic", StringComparison.OrdinalIgnoreCase))
                {
                    double tileRatio = Math.Min(1.0, cfg.DefaultWetWallTileHeightM / Math.Max(0.5, row.CeilingHeightM));
                    double wetCeram = netWalls * tileRatio;
                    double upperPlaster = Math.Max(0.0, netWalls - wetCeram);
                    row.WallCeramicM2 = Math.Round(wetCeram, 3);
                    row.NetWallFinishM2 = Math.Round(upperPlaster, 3);
                    row.SkirtingNetM = 0.0;
                    result.WetRoomsFloorM2 += row.FloorAreaM2;
                    result.WetRoomsWallM2 += wetCeram;
                }
                else
                {
                    row.WallCeramicM2 = 0.0;
                    row.NetWallFinishM2 = Math.Round(netWalls, 3);
                    row.SkirtingNetM = Math.Round(Math.Max(0.0, row.PerimeterM - doorDeductWidthM[ri]), 3);
                }

                bool fullGypsum = row.CeilingFinishType.StartsWith("gypsum", StringComparison.OrdinalIgnoreCase);
                double gypArea = fullGypsum ? row.FloorAreaM2 : Math.Min(row.FloorAreaM2, roomGypsumZoneAreaM2[ri]);
                double plainCeil = Math.Max(0.0, row.FloorAreaM2 - gypArea);
                double gypZoneExtra = fullGypsum ? roomGypsumZoneAreaM2[ri] : 0.0; // soffits added over full-room flat gypsum if both set
                row.GypsumBoardM2 = Math.Round(gypArea + gypZoneExtra, 3);
                row.PlasterCeilingM2 = Math.Round(plainCeil, 3);
                row.GypsumCoveM = Math.Round(row.GypsumCoveM + roomGypsumZoneCoveM[ri], 3);

                result.TotalFloorM2 += row.FloorAreaM2;
                result.TotalCeilingM2 += row.FloorAreaM2;
                result.TotalGrossWallsM2 += row.GrossWallM2;
                result.TotalOpeningsDeductedM2 += row.OpeningsDeductedM2;
                result.TotalNetWallPlasterPaintM2 += row.NetWallFinishM2;
                result.TotalNetMasonryM2 += row.MasonryNetM2;
                result.TotalWallCeramicM2 += row.WallCeramicM2;
                result.TotalSkirtingM += row.SkirtingNetM;
                result.TotalPlainCeilingM2 += row.PlasterCeilingM2;
                result.TotalGypsumBoardM2 += row.GypsumBoardM2;
                result.TotalGypsumCoveM += row.GypsumCoveM;

                if (row.FloorFinishType == "marble") result.TotalMarbleFloorM2 += row.FloorAreaM2;
                else if (row.FloorFinishType == "ceramic") result.TotalCeramicFloorM2 += row.FloorAreaM2;
                else if (row.FloorFinishType == "hdf" || row.FloorFinishType == "parquet") result.TotalHdfFloorM2 += row.FloorAreaM2;
                else if (row.FloorFinishType == "porcelain") result.TotalPorcelainFloorM2 += row.FloorAreaM2;
                else result.TotalOtherFloorM2 += row.FloorAreaM2;
            }

            result.TotalGypsumBoardM2 += unassignedGypsumM2;
            result.TotalGypsumCoveM += unassignedGypsumCoveM;

            // Round rollups cleanly
            result.TotalFloorM2 = Math.Round(result.TotalFloorM2, 3);
            result.TotalCeilingM2 = Math.Round(result.TotalCeilingM2, 3);
            result.TotalGrossWallsM2 = Math.Round(result.TotalGrossWallsM2, 3);
            result.TotalOpeningsDeductedM2 = Math.Round(totalUniqueOpeningsM2 > 0 ? totalUniqueOpeningsM2 : result.TotalOpeningsDeductedM2, 3);
            result.TotalNetWallPlasterPaintM2 = Math.Round(result.TotalNetWallPlasterPaintM2, 3);
            result.TotalNetMasonryM2 = Math.Round(result.TotalNetMasonryM2, 3);
            result.TotalWallCeramicM2 = Math.Round(result.TotalWallCeramicM2, 3);
            result.TotalSkirtingM = Math.Round(result.TotalSkirtingM, 3);
            result.TotalMarbleFloorM2 = Math.Round(result.TotalMarbleFloorM2, 3);
            result.TotalPorcelainFloorM2 = Math.Round(result.TotalPorcelainFloorM2, 3);
            result.TotalCeramicFloorM2 = Math.Round(result.TotalCeramicFloorM2, 3);
            result.TotalHdfFloorM2 = Math.Round(result.TotalHdfFloorM2, 3);
            result.TotalOtherFloorM2 = Math.Round(result.TotalOtherFloorM2, 3);
            result.TotalPlainCeilingM2 = Math.Round(result.TotalPlainCeilingM2, 3);
            result.TotalGypsumBoardM2 = Math.Round(result.TotalGypsumBoardM2, 3);
            result.TotalGypsumCoveM = Math.Round(result.TotalGypsumCoveM, 3);
            result.WetRoomsFloorM2 = Math.Round(result.WetRoomsFloorM2, 3);
            result.WetRoomsWallM2 = Math.Round(result.WetRoomsWallM2, 3);
            result.TotalWindowsAreaM2 = Math.Round(result.TotalWindowsAreaM2, 3);
            return result;
        }

        private static RoomFinishOverride FindRoomFinishOverride(
            BoqManpowerProjectConfig cfg,
            string roomId,
            string roomName,
            string category)
        {
            if (cfg == null || cfg.RoomFinishes == null || cfg.RoomFinishes.Count == 0) return null;
            RoomFinishOverride hit;
            if (!string.IsNullOrWhiteSpace(roomId) && cfg.RoomFinishes.TryGetValue(roomId, out hit)) return hit;
            if (!string.IsNullOrWhiteSpace(roomName) && cfg.RoomFinishes.TryGetValue(roomName, out hit)) return hit;
            if (!string.IsNullOrWhiteSpace(category) && cfg.RoomFinishes.TryGetValue(category, out hit)) return hit;
            return null;
        }

        // ==================== Safe Zero-Eval Arithmetic Formula Parser ====================

        internal static double EvaluateSafeMathFormula(
            string expr,
            Dictionary<string, double> vars)
        {
            if (string.IsNullOrWhiteSpace(expr)) return 0.0;
            SafeFormulaParser parser = new SafeFormulaParser(expr, vars);
            return parser.ParseExpression();
        }

        private sealed class SafeFormulaParser
        {
            private readonly string _src;
            private readonly Dictionary<string, double> _vars;
            private int _pos;

            public SafeFormulaParser(string src, Dictionary<string, double> vars)
            {
                _src = src ?? "";
                _vars = vars ?? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                _pos = 0;
            }

            private void SkipWs()
            {
                while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos])) _pos++;
            }

            public double ParseExpression()
            {
                double v = ParseAddSub();
                SkipWs();
                if (_pos < _src.Length)
                    throw new FormatException("Unexpected character '" + _src[_pos] + "' at position " + _pos);
                return v;
            }

            private double ParseAddSub()
            {
                double left = ParseMulDiv();
                while (true)
                {
                    SkipWs();
                    if (_pos >= _src.Length) break;
                    char c = _src[_pos];
                    if (c == '+') { _pos++; left += ParseMulDiv(); }
                    else if (c == '-') { _pos++; left -= ParseMulDiv(); }
                    else break;
                }
                return left;
            }

            private double ParseMulDiv()
            {
                double left = ParseUnary();
                while (true)
                {
                    SkipWs();
                    if (_pos >= _src.Length) break;
                    char c = _src[_pos];
                    if (c == '*') { _pos++; left *= ParseUnary(); }
                    else if (c == '/')
                    {
                        _pos++;
                        double rhs = ParseUnary();
                        if (Math.Abs(rhs) < 1e-12) throw new DivideByZeroException("Division by zero in custom BOQ formula.");
                        left /= rhs;
                    }
                    else break;
                }
                return left;
            }

            private double ParseUnary()
            {
                SkipWs();
                if (_pos < _src.Length && _src[_pos] == '+') { _pos++; return ParseUnary(); }
                if (_pos < _src.Length && _src[_pos] == '-') { _pos++; return -ParseUnary(); }
                return ParsePrimary();
            }

            private double ParsePrimary()
            {
                SkipWs();
                if (_pos >= _src.Length) throw new FormatException("Unexpected end of formula.");
                char c = _src[_pos];
                if (c == '(')
                {
                    _pos++;
                    double inner = ParseAddSub();
                    SkipWs();
                    if (_pos >= _src.Length || _src[_pos] != ')')
                        throw new FormatException("Missing closing parenthesis in formula.");
                    _pos++;
                    return inner;
                }
                if (char.IsDigit(c) || c == '.')
                {
                    int start = _pos;
                    while (_pos < _src.Length && (char.IsDigit(_src[_pos]) || _src[_pos] == '.')) _pos++;
                    string numTxt = _src.Substring(start, _pos - start);
                    double val;
                    if (!double.TryParse(numTxt, NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                        throw new FormatException("Invalid number '" + numTxt + "' in formula.");
                    return val;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int start = _pos;
                    while (_pos < _src.Length && (char.IsLetterOrDigit(_src[_pos]) || _src[_pos] == '_')) _pos++;
                    string ident = _src.Substring(start, _pos - start);
                    SkipWs();
                    if (_pos < _src.Length && _src[_pos] == '(')
                    {
                        _pos++;
                        List<double> args = new List<double>();
                        SkipWs();
                        if (_pos < _src.Length && _src[_pos] != ')')
                        {
                            while (true)
                            {
                                args.Add(ParseAddSub());
                                SkipWs();
                                if (_pos < _src.Length && _src[_pos] == ',') { _pos++; continue; }
                                break;
                            }
                        }
                        if (_pos >= _src.Length || _src[_pos] != ')')
                            throw new FormatException("Missing ')' for function " + ident);
                        _pos++;
                        string fn = ident.ToLowerInvariant();
                        if (fn == "ceil" && args.Count == 1) return Math.Ceiling(args[0]);
                        if (fn == "floor" && args.Count == 1) return Math.Floor(args[0]);
                        if (fn == "round" && args.Count == 1) return Math.Round(args[0]);
                        if (fn == "abs" && args.Count == 1) return Math.Abs(args[0]);
                        if (fn == "min" && args.Count == 2) return Math.Min(args[0], args[1]);
                        if (fn == "max" && args.Count == 2) return Math.Max(args[0], args[1]);
                        throw new FormatException("Unsupported formula function '" + ident + "'");
                    }
                    double v;
                    if (_vars.TryGetValue(ident, out v)) return v;
                    throw new KeyNotFoundException("Unknown BOQ metric variable '" + ident + "'");
                }
                throw new FormatException("Unexpected token '" + c + "' at position " + _pos);
            }
        }

        // ==================== Live Metrics + Manpower & Man-Hours Engine ====================

        internal static Dictionary<string, double> BuildLiveMetricsVariables(
            ShopDynamicNetworkState shopState,
            ArchBoqResult arch,
            Database db)
        {
            Dictionary<string, double> vars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            double condM = 0.0, flexM = 0.0, trayM = 0.0, wireM = 0.0, cableM = 0.0;
            double boxesCnt = 0.0, pullCnt = 0.0, elbCnt = 0.0, coupCnt = 0.0;
            double sockCnt = 0.0, swCnt = 0.0, fixCnt = 0.0;
            double hangerStations = 0.0, threadedRodM = 0.0, fischerCnt = 0.0, unistrutM = 0.0, trayFittingsCnt = 0.0;
            HashSet<string> bankIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (shopState != null)
            {
                if (shopState.Routes != null)
                {
                    for (int i = 0; i < shopState.Routes.Count; i++)
                    {
                        ShopRouteRecord r = shopState.Routes[i];
                        RecomputeRouteTotals(r);
                        bool isDirect = string.Equals(r.Config.CarrierKind, "direct_cable", StringComparison.OrdinalIgnoreCase);
                        bool isTray = string.Equals(r.Config.CarrierKind, "tray", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(r.Config.CarrierKind, "ladder", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(r.Config.CarrierKind, "trunking", StringComparison.OrdinalIgnoreCase);
                        bool isFlexOnly = string.Equals(r.Config.CarrierKind, "conduit", StringComparison.OrdinalIgnoreCase) &&
                                          string.Equals(r.Config.ConduitType, "Flexible", StringComparison.OrdinalIgnoreCase);

                        if (!isDirect)
                        {
                            if (isTray) trayM += r.TotalHorizontalM + r.VerticalTrayRunM;
                            else if (!isFlexOnly) condM += r.TotalHorizontalM;
                        }
                        flexM += r.FlexibleConduitM;
                        elbCnt += r.TotalElbows;
                        coupCnt += r.TotalCouplings;
                        hangerStations += r.HangerStationsCount;
                        threadedRodM += r.ThreadedRodTotalM;
                        fischerCnt += r.FischerAnchorsCount;
                        unistrutM += r.UnistrutChannelTotalM;
                        if (!string.IsNullOrEmpty(r.BankId)) bankIds.Add(r.BankId);

                        if (r.Boxes != null)
                        {
                            for (int bi = 0; bi < r.Boxes.Count; bi++)
                            {
                                string bk = (r.Boxes[bi].BoxKind ?? "").ToLowerInvariant();
                                boxesCnt++;
                                if (bk == "pull_box") pullCnt++;
                                else if (bk == "socket_box") sockCnt++;
                                else if (bk == "switch_box") swCnt++;
                                else if (bk == "lamp_box") fixCnt++;
                            }
                        }

                        if (string.Equals(r.Config.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase))
                        {
                            cableM += r.TotalConductorRunM;
                        }
                        else if (!string.Equals(r.Config.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase) &&
                                 r.Config.Wires != null)
                        {
                            for (int wi = 0; wi < r.Config.Wires.Count; wi++)
                            {
                                wireM += r.TotalConductorRunM * Math.Max(0, r.Config.Wires[wi].Count);
                            }
                        }
                    }
                }

                if (shopState.TrayFittings != null)
                    trayFittingsCnt = shopState.TrayFittings.Count;

                if (shopState.Devices != null)
                {
                    for (int i = 0; i < shopState.Devices.Count; i++)
                    {
                        ShopDeviceRecord dev = shopState.Devices[i];
                        if (dev == null) continue;
                        int cnt = Math.Max(1, dev.Count);
                        string dk = (dev.DeviceKind ?? "").ToLowerInvariant();
                        if (dk == "luminaire") fixCnt += cnt;
                        else if (dk.StartsWith("switch")) { swCnt += cnt; boxesCnt += cnt; }
                        else if (dk.StartsWith("socket")) { sockCnt += cnt; boxesCnt += cnt; }
                        else if (dk == "pull_box") { pullCnt += cnt; boxesCnt += cnt; }
                        else if (dk == "back_box") boxesCnt += cnt;

                        if (dev.FlexibleDropM > 1e-3 || dk == "flex_whip")
                            flexM += (dev.FlexibleDropM > 1e-3 ? dev.FlexibleDropM : 1.0) * cnt;
                    }
                }
            }

            // Include non-shop drawing fixtures/switches/sockets on standard layers
            if (db != null)
            {
                Dictionary<string, double> extraQ = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, string> extraU = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, string> extraC = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ShopDynamicNetworkState emptyDevOnly = new ShopDynamicNetworkState();
                CollectLiveDrawingDevicesForShopBoq(db, emptyDevOnly, extraQ, extraU, extraC);
                foreach (KeyValuePair<string, double> kv in extraQ)
                {
                    string cat = extraC.ContainsKey(kv.Key) ? extraC[kv.Key] : "";
                    if (cat == "وحدات الإنارة") fixCnt += kv.Value;
                    else if (kv.Key.Contains("مفتاح")) swCnt += kv.Value;
                    else sockCnt += kv.Value;
                }
            }

            if (arch == null) arch = new ArchBoqResult();

            vars["hanger_stations_ea"] = Math.Round(hangerStations, 1);
            vars["threaded_rods_total_m"] = Math.Round(threadedRodM, 2);
            vars["fischer_anchors_total_ea"] = Math.Round(fischerCnt, 1);
            vars["unistrut_total_m"] = Math.Round(unistrutM, 2);
            vars["tray_fittings_total_ea"] = Math.Round(trayFittingsCnt, 1);
            vars["parallel_banks_count"] = bankIds.Count;
            vars["conduit_total_m"] = Math.Round(condM, 3);
            vars["flexible_total_m"] = Math.Round(flexM, 3);
            vars["tray_total_m"] = Math.Round(trayM, 3);
            vars["wire_total_m"] = Math.Round(wireM, 3);
            vars["cable_total_m"] = Math.Round(cableM, 3);
            vars["boxes_total_ea"] = Math.Round(boxesCnt, 1);
            vars["pull_boxes_ea"] = Math.Round(pullCnt, 1);
            vars["elbows_total_ea"] = Math.Round(elbCnt, 1);
            vars["couplings_total_ea"] = Math.Round(coupCnt, 1);
            vars["sockets_total_ea"] = Math.Round(sockCnt, 1);
            vars["switches_total_ea"] = Math.Round(swCnt, 1);
            vars["fixtures_total_ea"] = Math.Round(fixCnt, 1);

            vars["rooms_count"] = arch.Rooms.Count;
            vars["doors_count"] = arch.TotalDoorsCount;
            vars["windows_count"] = arch.TotalWindowsCount;
            vars["windows_area_m2"] = arch.TotalWindowsAreaM2;
            vars["total_floor_m2"] = arch.TotalFloorM2;
            vars["total_ceiling_m2"] = arch.TotalCeilingM2;
            vars["total_gross_walls_m2"] = arch.TotalGrossWallsM2;
            vars["total_openings_m2"] = arch.TotalOpeningsDeductedM2;
            vars["total_net_walls_m2"] = arch.TotalNetWallPlasterPaintM2;
            vars["total_masonry_m2"] = arch.TotalNetMasonryM2;
            vars["total_wall_ceramic_m2"] = arch.TotalWallCeramicM2;
            vars["total_skirting_m"] = arch.TotalSkirtingM;
            vars["total_marble_m2"] = arch.TotalMarbleFloorM2;
            vars["total_porcelain_m2"] = arch.TotalPorcelainFloorM2;
            vars["total_ceramic_floor_m2"] = arch.TotalCeramicFloorM2;
            vars["total_ceramic_wall_m2"] = arch.TotalWallCeramicM2;
            vars["total_hdf_m2"] = arch.TotalHdfFloorM2;
            vars["total_plain_ceiling_m2"] = arch.TotalPlainCeilingM2;
            vars["total_gypsum_m2"] = arch.TotalGypsumBoardM2;
            vars["total_gypsum_cove_m"] = arch.TotalGypsumCoveM;
            vars["wet_rooms_floor_m2"] = arch.WetRoomsFloorM2;
            vars["wet_rooms_wall_m2"] = arch.WetRoomsWallM2;
            return vars;
        }

        internal static ManpowerScheduleResult ComputeManpowerSchedule(
            BoqManpowerProjectConfig cfg,
            Dictionary<string, double> metrics)
        {
            ManpowerScheduleResult res = new ManpowerScheduleResult();
            if (cfg == null) cfg = new BoqManpowerProjectConfig();
            if (metrics == null) metrics = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            res.HoursPerWorkday = Math.Max(4.0, cfg.HoursPerWorkday);
            res.TargetDurationDays = Math.Max(0.0, cfg.TargetDurationDays);

            List<KeyValuePair<string, string>> standardQtyMap = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("elec_conduit_m", "conduit_total_m"),
                new KeyValuePair<string, string>("elec_flexible_m", "flexible_total_m"),
                new KeyValuePair<string, string>("elec_tray_m", "tray_total_m"),
                new KeyValuePair<string, string>("elec_wire_m", "wire_total_m"),
                new KeyValuePair<string, string>("elec_cable_m", "cable_total_m"),
                new KeyValuePair<string, string>("elec_box_ea", "boxes_total_ea"),
                new KeyValuePair<string, string>("elec_socket_ea", "sockets_total_ea"),
                new KeyValuePair<string, string>("elec_switch_ea", "switches_total_ea"),
                new KeyValuePair<string, string>("elec_luminaire_ea", "fixtures_total_ea"),
                new KeyValuePair<string, string>("elec_support_hanger_ea", "hanger_stations_ea"),
                new KeyValuePair<string, string>("elec_tray_fitting_ea", "tray_fittings_total_ea"),

                new KeyValuePair<string, string>("arch_masonry_m2", "total_masonry_m2"),
                new KeyValuePair<string, string>("arch_plaster_m2", "total_net_walls_m2"),
                new KeyValuePair<string, string>("arch_paint_m2", "total_net_walls_m2"),
                new KeyValuePair<string, string>("arch_wall_ceramic_m2", "total_wall_ceramic_m2"),
                new KeyValuePair<string, string>("arch_floor_marble_m2", "total_marble_m2"),
                new KeyValuePair<string, string>("arch_floor_porcelain_m2", "total_porcelain_m2"),
                new KeyValuePair<string, string>("arch_floor_ceramic_m2", "total_ceramic_floor_m2"),
                new KeyValuePair<string, string>("arch_floor_hdf_m2", "total_hdf_m2"),
                new KeyValuePair<string, string>("arch_skirting_m", "total_skirting_m"),
                new KeyValuePair<string, string>("arch_ceiling_paint_m2", "total_plain_ceiling_m2"),
                new KeyValuePair<string, string>("arch_gypsum_m2", "total_gypsum_m2"),
                new KeyValuePair<string, string>("arch_gypsum_cove_m", "total_gypsum_cove_m"),
                new KeyValuePair<string, string>("arch_doors_ea", "doors_count"),
                new KeyValuePair<string, string>("arch_windows_m2", "windows_area_m2")
            };

            for (int i = 0; i < standardQtyMap.Count; i++)
            {
                string normKey = standardQtyMap[i].Key;
                string metricKey = standardQtyMap[i].Value;
                double qty;
                if (!metrics.TryGetValue(metricKey, out qty) || qty <= 1e-4) continue;
                ProductivityNormItem norm;
                if (!cfg.Norms.TryGetValue(normKey, out norm) || norm == null) continue;
                AddManpowerRow(res, norm, qty, cfg, "");
            }

            if (cfg.CustomRules != null)
            {
                for (int ri = 0; ri < cfg.CustomRules.Count; ri++)
                {
                    CustomBoqRuleItem cr = cfg.CustomRules[ri];
                    if (cr == null) continue;
                    double qty = cr.ManualQuantity;
                    string note = "";
                    if (!string.IsNullOrWhiteSpace(cr.FormulaExpr))
                    {
                        try
                        {
                            qty = Math.Max(0.0, EvaluateSafeMathFormula(cr.FormulaExpr, metrics));
                            note = "معادلة: " + cr.FormulaExpr;
                        }
                        catch (Exception ex)
                        {
                            CadDiagnosticLog.Warn("BoqManpower.CustomRuleEval", ex);
                            note = "خطأ بالمعادلة: " + ex.Message;
                            qty = cr.ManualQuantity;
                        }
                    }
                    if (qty <= 1e-4 && string.IsNullOrEmpty(note)) continue;

                    ProductivityNormItem pNorm = new ProductivityNormItem
                    {
                        Key = cr.RuleId,
                        TitleAr = cr.TitleAr,
                        Trade = cr.Trade,
                        Unit = cr.Unit,
                        CrewOutputPerDay = cr.CrewOutputPerDay,
                        SkilledWorkersPerCrew = cr.SkilledWorkersPerCrew,
                        HelpersPerCrew = cr.HelpersPerCrew,
                        EngineerHoursPerCrewDay = cr.EngineerHoursPerCrewDay,
                        WastePercent = cr.WastePercent,
                        UnitPrice = cr.UnitPrice,
                        IsUserCustomized = true
                    };
                    AddManpowerRow(res, pNorm, qty, cfg, note);
                }
            }

            res.TotalCrewDays = Math.Round(res.TotalCrewDays, 2);
            res.TotalSkilledHours = Math.Round(res.TotalSkilledHours, 1);
            res.TotalHelperHours = Math.Round(res.TotalHelperHours, 1);
            res.TotalEngineerHours = Math.Round(res.TotalEngineerHours, 1);
            res.GrandTotalManHours = Math.Round(res.GrandTotalManHours, 1);
            res.ElecSkilledHours = Math.Round(res.ElecSkilledHours, 1);
            res.ElecHelperHours = Math.Round(res.ElecHelperHours, 1);
            res.ElecEngineerHours = Math.Round(res.ElecEngineerHours, 1);
            res.ArchSkilledHours = Math.Round(res.ArchSkilledHours, 1);
            res.ArchHelperHours = Math.Round(res.ArchHelperHours, 1);
            res.ArchEngineerHours = Math.Round(res.ArchEngineerHours, 1);
            res.TotalEstimatedCost = Math.Round(res.TotalEstimatedCost, 2);

            if (res.TargetDurationDays > 0.1)
            {
                double availHoursPerPerson = res.TargetDurationDays * res.HoursPerWorkday;
                res.PeakSkilledWorkersNeeded = (int)Math.Ceiling(res.TotalSkilledHours / Math.Max(1.0, availHoursPerPerson));
                res.PeakHelpersNeeded = (int)Math.Ceiling(res.TotalHelperHours / Math.Max(1.0, availHoursPerPerson));
                res.PeakEngineersNeeded = Math.Round(res.TotalEngineerHours / Math.Max(1.0, availHoursPerPerson), 1);
            }
            else
            {
                // Estimate sensible single-shift site team sizing
                double defaultDays = Math.Max(5.0, Math.Ceiling(res.TotalCrewDays * 0.35));
                double availH = defaultDays * res.HoursPerWorkday;
                res.PeakSkilledWorkersNeeded = (int)Math.Ceiling(res.TotalSkilledHours / Math.Max(1.0, availH));
                res.PeakHelpersNeeded = (int)Math.Ceiling(res.TotalHelperHours / Math.Max(1.0, availH));
                res.PeakEngineersNeeded = Math.Round(res.TotalEngineerHours / Math.Max(1.0, availH), 1);
            }
            return res;
        }

        private static void AddManpowerRow(
            ManpowerScheduleResult res,
            ProductivityNormItem norm,
            double netQty,
            BoqManpowerProjectConfig cfg,
            string note)
        {
            double effQty = netQty * (1.0 + Math.Max(0.0, norm.WastePercent) / 100.0);
            double crewOut = Math.Max(0.1, norm.CrewOutputPerDay);
            double crewDays = netQty / crewOut;
            double hrsDay = Math.Max(4.0, cfg.HoursPerWorkday);
            double skH = crewDays * norm.SkilledWorkersPerCrew * hrsDay;
            double hlH = crewDays * norm.HelpersPerCrew * hrsDay;
            double engH = crewDays * norm.EngineerHoursPerCrewDay;
            double totH = skH + hlH + engH;
            double cost = effQty * Math.Max(0.0, norm.UnitPrice);

            double targetDays = cfg.TargetDurationDays > 0.1 ? cfg.TargetDurationDays : Math.Max(1.0, Math.Ceiling(crewDays));
            int sugSk = (int)Math.Max(norm.SkilledWorkersPerCrew > 0 ? 1 : 0, Math.Ceiling(skH / Math.Max(1.0, targetDays * hrsDay)));
            int sugHl = (int)Math.Max(norm.HelpersPerCrew > 0 ? 1 : 0, Math.Ceiling(hlH / Math.Max(1.0, targetDays * hrsDay)));
            double sugEng = Math.Round(engH / Math.Max(1.0, targetDays * hrsDay), 2);

            res.Lines.Add(new ManpowerLineRow
            {
                ItemKey = norm.Key,
                TitleAr = norm.TitleAr,
                Trade = norm.Trade,
                Unit = norm.Unit,
                NetQuantity = Math.Round(netQty, 2),
                EffectiveMaterialQty = Math.Round(effQty, 2),
                CrewOutputPerDay = Math.Round(crewOut, 2),
                CrewDays = Math.Round(crewDays, 2),
                SkilledHours = Math.Round(skH, 1),
                HelperHours = Math.Round(hlH, 1),
                EngineerHours = Math.Round(engH, 1),
                TotalManHours = Math.Round(totH, 1),
                SuggestedSkilledWorkers = sugSk,
                SuggestedHelpers = sugHl,
                SuggestedEngineers = sugEng,
                EstimatedCost = Math.Round(cost, 2),
                Notes = note ?? ""
            });

            res.TotalCrewDays += crewDays;
            res.TotalSkilledHours += skH;
            res.TotalHelperHours += hlH;
            res.TotalEngineerHours += engH;
            res.GrandTotalManHours += totH;
            res.TotalEstimatedCost += cost;

            if (string.Equals(norm.Trade, "كهرباء", StringComparison.OrdinalIgnoreCase))
            {
                res.ElecSkilledHours += skH;
                res.ElecHelperHours += hlH;
                res.ElecEngineerHours += engH;
            }
            else
            {
                res.ArchSkilledHours += skH;
                res.ArchHelperHours += hlH;
                res.ArchEngineerHours += engH;
            }
        }

        // ==================== Sheets, Drawing Renderers & Live Sync ====================

        internal static List<ExcelSheetData> BuildArchBoqSheets(ArchBoqResult arch)
        {
            if (arch == null) arch = new ArchBoqResult();

            ExcelSheetData roomSheet = new ExcelSheetData();
            roomSheet.Title = "الحصر المعماري والتشطيبات حسب الغرفة (خصم الفتحات تلقائياً)";
            roomSheet.SheetName = "Arch Rooms";
            roomSheet.Headers = new List<string>
            {
                "الغرفة", "النشاط", "الأرضية", "المساحة (م²)", "المحيط (م)",
                "حوائط صافية (م²)", "سيراميك حوائط (م²)", "وزرات صافية (م.ط)",
                "جيبس بورد (م²)", "بيت نور (م.ط)", "أبواب", "شبابيك"
            };
            for (int i = 0; i < arch.Rooms.Count; i++)
            {
                ArchRoomBoqRow r = arch.Rooms[i];
                roomSheet.Rows.Add(new List<string>
                {
                    r.RoomName,
                    r.Category,
                    r.FloorFinishType,
                    r.FloorAreaM2.ToString("0.00", CultureInfo.InvariantCulture),
                    r.PerimeterM.ToString("0.00", CultureInfo.InvariantCulture),
                    r.NetWallFinishM2.ToString("0.00", CultureInfo.InvariantCulture),
                    r.WallCeramicM2.ToString("0.00", CultureInfo.InvariantCulture),
                    r.SkirtingNetM.ToString("0.00", CultureInfo.InvariantCulture),
                    r.GypsumBoardM2.ToString("0.00", CultureInfo.InvariantCulture),
                    r.GypsumCoveM.ToString("0.00", CultureInfo.InvariantCulture),
                    r.DoorCount.ToString(CultureInfo.InvariantCulture),
                    r.WindowCount.ToString(CultureInfo.InvariantCulture)
                });
            }

            ExcelSheetData sumSheet = new ExcelSheetData();
            sumSheet.Title = "ملخص الحصر المعماري الصافي والتشطيبات (Arch Finishes BOQ)";
            sumSheet.SheetName = "Arch Summary";
            sumSheet.Headers = new List<string> { "البند", "الوحدة", "الكمية الصافية", "ملاحظة الخصم / التشطيب" };
            Action<string, string, double, string> addSum = delegate(string t, string u, double q, string note)
            {
                if (q <= 1e-4) return;
                sumSheet.Rows.Add(new List<string> { t, u, q.ToString("0.00", CultureInfo.InvariantCulture), note });
            };
            addSum("إجمالي مسطحات المباني الطوب", "م²", arch.TotalNetMasonryM2, "حوائط مشتركة مرة واحدة - الفتحات");
            addSum("محارة ودهانات حوائط داخلية صافية", "م²", arch.TotalNetWallPlasterPaintM2, "إجمالي الحوائط " + arch.TotalGrossWallsM2.ToString("0.0", CultureInfo.InvariantCulture) + "م² - الفتحات");
            addSum("سيراميك حوائط (حمامات / مطابخ)", "م²", arch.TotalWallCeramicM2, "مخصوم منه الفتحات");
            addSum("أرضيات رخام", "م²", arch.TotalMarbleFloorM2, "استقبال / صالات / ممرات");
            addSum("أرضيات بورسلين", "م²", arch.TotalPorcelainFloorM2, "غرف نوم / مكاتب");
            addSum("أرضيات سيراميك", "م²", arch.TotalCeramicFloorM2, "حمامات / مطابخ");
            addSum("أرضيات باركيه / HDF", "م²", arch.TotalHdfFloorM2, "حسب تحديد الغرف");
            addSum("وزرات أرضيات صافية", "م.ط", arch.TotalSkirtingM, "محيط الغرف - عرض الأبواب");
            addSum("أسقف محارة ودهانات عادية", "م²", arch.TotalPlainCeilingM2, "خارج مناطق الجيبس بورد");
            addSum("أسقف جيبس بورد (Gypsum Board)", "م²", arch.TotalGypsumBoardM2, "مناطق الجيبس بورد المحددة");
            addSum("بيت نور / كرانيش جيبس بورد", "م.ط", arch.TotalGypsumCoveM, "محيط الساقط / الكوف لايت");
            if (arch.TotalDoorsCount > 0)
                sumSheet.Rows.Add(new List<string> { "إجمالي عدد الأبواب", "حبة", arch.TotalDoorsCount.ToString(CultureInfo.InvariantCulture), "مخصومة من الحوائط والوزرات" });
            if (arch.TotalWindowsCount > 0)
                sumSheet.Rows.Add(new List<string> { "إجمالي الشبابيك (" + arch.TotalWindowsAreaM2.ToString("0.00", CultureInfo.InvariantCulture) + " م²)", "حبة", arch.TotalWindowsCount.ToString(CultureInfo.InvariantCulture), "مخصومة من الحوائط والمباني" });

            return new List<ExcelSheetData> { roomSheet, sumSheet };
        }

        internal static ExcelSheetData BuildManpowerSheet(ManpowerScheduleResult mp)
        {
            if (mp == null) mp = new ManpowerScheduleResult();
            ExcelSheetData sheet = new ExcelSheetData();
            sheet.Title = string.Format(CultureInfo.InvariantCulture,
                "تقدير العمالة وساعات العمل والمهندسين (إجمالي {0:0.0} ساعة عمل | يومية {1:0.##} ساعة)",
                mp.GrandTotalManHours, mp.HoursPerWorkday);
            sheet.SheetName = "Manpower & Hours";
            sheet.Headers = new List<string>
            {
                "التخصص", "البند", "الكمية الصافية", "الوحدة",
                "معدل الطاقم/يوم", "أيام طاقم", "فني/عامل (ساعة)",
                "مساعد (ساعة)", "مهندس (ساعة)", "التشكيل المقترح", "ملاحظات"
            };

            for (int i = 0; i < mp.Lines.Count; i++)
            {
                ManpowerLineRow r = mp.Lines[i];
                string crewStr = string.Format(CultureInfo.InvariantCulture, "{0} فني + {1} مساعد",
                    r.SuggestedSkilledWorkers, r.SuggestedHelpers);
                sheet.Rows.Add(new List<string>
                {
                    r.Trade,
                    r.TitleAr,
                    r.NetQuantity.ToString("0.00", CultureInfo.InvariantCulture),
                    r.Unit,
                    r.CrewOutputPerDay.ToString("0.##", CultureInfo.InvariantCulture),
                    r.CrewDays.ToString("0.00", CultureInfo.InvariantCulture),
                    r.SkilledHours.ToString("0.0", CultureInfo.InvariantCulture),
                    r.HelperHours.ToString("0.0", CultureInfo.InvariantCulture),
                    r.EngineerHours.ToString("0.0", CultureInfo.InvariantCulture),
                    crewStr,
                    r.Notes
                });
            }

            sheet.FooterRow = new List<string>
            {
                "الإجمالي",
                mp.Lines.Count.ToString(CultureInfo.InvariantCulture) + " بند",
                "-",
                "-",
                "-",
                mp.TotalCrewDays.ToString("0.0", CultureInfo.InvariantCulture),
                mp.TotalSkilledHours.ToString("0.0", CultureInfo.InvariantCulture),
                mp.TotalHelperHours.ToString("0.0", CultureInfo.InvariantCulture),
                mp.TotalEngineerHours.ToString("0.0", CultureInfo.InvariantCulture),
                string.Format(CultureInfo.InvariantCulture, "{0} فني+{1} مساعد+{2:0.0} م",
                    mp.PeakSkilledWorkersNeeded, mp.PeakHelpersNeeded, mp.PeakEngineersNeeded),
                "ساعات إجمالية: " + mp.GrandTotalManHours.ToString("0.0", CultureInfo.InvariantCulture)
            };
            return sheet;
        }

        private static ArchBoqResult ComputeLiveArchBoqFromDocument(Document doc, BoqManpowerProjectConfig cfg)
        {
            if (doc == null || doc.Database == null)
                return ComputeArchitecturalFinishesTakeoff(null, null, cfg);

            Database db = doc.Database;
            DynArchState dynState = GetOrLoadDynArchState(db);
            List<RoomPolygonInfo> staticRooms = null;

            if (dynState == null || dynState.Rooms == null || dynState.Rooms.Count == 0)
            {
                try
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                        Dictionary<string, bool> hidden = BuildLayerHiddenMap(db, tr);
                        staticRooms = ExtractClosedRoomsFromModelSpace(doc, db, ms, tr, hidden, 0.0, new Dictionary<string, object>());
                        tr.Commit();
                    }
                }
                catch (Exception ex)
                {
                    CadDiagnosticLog.Warn("BoqManpower.StaticRooms", ex);
                }
            }

            return ComputeArchitecturalFinishesTakeoff(dynState, staticRooms, cfg);
        }

        internal static void DrawGypsumZoneInDwg(
            Document doc,
            GypsumZoneRecord zone,
            List<ObjectId> createdIds)
        {
            if (doc == null || doc.Database == null || zone == null || zone.VerticesM == null || zone.VerticesM.Count < 3)
                return;
            Database db = doc.Database;
            double unitsPerM = GetDynUnitsPerM(db);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                string lyr = EnsureLayerSafe(db, tr, GypsumZoneLayer, 6, "DASHED");

                Polyline pl = new Polyline();
                for (int i = 0; i < zone.VerticesM.Count; i++)
                    pl.AddVertexAt(i, new Point2d(zone.VerticesM[i].X * unitsPerM, zone.VerticesM[i].Y * unitsPerM), 0.0, 0.0, 0.0);
                pl.Closed = true;
                pl.Layer = lyr;
                pl.ColorIndex = 6;
                ms.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);
                zone.PolyHandle = pl.Handle.ToString();
                if (createdIds != null) createdIds.Add(pl.ObjectId);
                AttachShopXData(db, tr, pl, GypsumZoneRegApp, zone.ZoneId);

                Point2d cen = ComputePolygonCentroidM(zone.VerticesM);
                MText mt = new MText();
                mt.SetDatabaseDefaults(db);
                mt.Layer = lyr;
                mt.ColorIndex = 6;
                mt.TextHeight = 0.16 * unitsPerM;
                mt.Attachment = AttachmentPoint.MiddleCenter;
                mt.Location = new Point3d(cen.X * unitsPerM, cen.Y * unitsPerM, 0.0);
                mt.Contents = string.Format(CultureInfo.InvariantCulture, "{0}\nجيبس بورد: {1:0.00} م² | بيت نور: {2:0.00} م",
                    zone.Name, zone.AreaSqm, zone.CoveLightM);
                ms.AppendEntity(mt);
                tr.AddNewlyCreatedDBObject(mt, true);
                if (createdIds != null) createdIds.Add(mt.ObjectId);
                tr.Commit();
            }
        }

        internal static Dictionary<string, object> UpsertArchBoqTable(
            Document doc,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            bool exportExcel)
        {
            Database db = doc.Database;
            BoqManpowerProjectConfig cfg = GetOrLoadBoqManpowerConfig(doc, db);
            ArchBoqResult arch = ComputeLiveArchBoqFromDocument(doc, cfg);
            List<ExcelSheetData> sheets = BuildArchBoqSheets(arch);

            Extents3d? tableExt = null;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                Extents3d? mainExt = ComputeShopMainDrawingExtents(ms, tr);

                if (sheets[1].Rows.Count > 0)
                {
                    tableExt = RenderStyledScheduleTable(
                        doc, db, ms, tr, sheets[1], ArchBoqTableLayer,
                        true, "outside_right", null, null, mainExt, createdIds, erasedIds);
                }
                if (sheets[0].Rows.Count > 0)
                {
                    RenderStyledScheduleTable(
                        doc, db, ms, tr, sheets[0], ArchBoqTableLayer,
                        false, "outside_right", null, null, mainExt, createdIds, erasedIds);
                }
                db.UpdateExt(false);
                tr.Commit();
            }

            string xlsxPath = "";
            if (exportExcel)
                xlsxPath = ExportUnifiedBoqAndManpowerExcel(doc, cfg, arch, null);

            return new Dictionary<string, object>
            {
                { "rooms_count", arch.Rooms.Count },
                { "total_floor_m2", arch.TotalFloorM2 },
                { "total_masonry_m2", arch.TotalNetMasonryM2 },
                { "total_net_walls_m2", arch.TotalNetWallPlasterPaintM2 },
                { "total_wall_ceramic_m2", arch.TotalWallCeramicM2 },
                { "total_skirting_m", arch.TotalSkirtingM },
                { "total_gypsum_m2", arch.TotalGypsumBoardM2 },
                { "total_gypsum_cove_m", arch.TotalGypsumCoveM },
                { "doors_count", arch.TotalDoorsCount },
                { "windows_count", arch.TotalWindowsCount },
                { "table_layer", ArchBoqTableLayer },
                { "table_drawn", tableExt.HasValue },
                { "excel_path", xlsxPath }
            };
        }

        internal static Dictionary<string, object> UpsertManpowerTable(
            Document doc,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            bool exportExcel)
        {
            Database db = doc.Database;
            BoqManpowerProjectConfig cfg = GetOrLoadBoqManpowerConfig(doc, db);
            ShopDynamicNetworkState shopState = GetOrLoadShopState(db);
            ArchBoqResult arch = ComputeLiveArchBoqFromDocument(doc, cfg);
            Dictionary<string, double> metrics = BuildLiveMetricsVariables(shopState, arch, db);
            ManpowerScheduleResult mp = ComputeManpowerSchedule(cfg, metrics);
            ExcelSheetData sheet = BuildManpowerSheet(mp);

            Extents3d? tableExt = null;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                Extents3d? mainExt = ComputeShopMainDrawingExtents(ms, tr);

                tableExt = RenderStyledScheduleTable(
                    doc, db, ms, tr, sheet, ManpowerTableLayer,
                    true, "outside_right", null, null, mainExt, createdIds, erasedIds);
                db.UpdateExt(false);
                tr.Commit();
            }

            string xlsxPath = "";
            if (exportExcel)
                xlsxPath = ExportUnifiedBoqAndManpowerExcel(doc, cfg, arch, mp);

            return new Dictionary<string, object>
            {
                { "lines_count", mp.Lines.Count },
                { "total_crew_days", mp.TotalCrewDays },
                { "total_skilled_hours", mp.TotalSkilledHours },
                { "total_helper_hours", mp.TotalHelperHours },
                { "total_engineer_hours", mp.TotalEngineerHours },
                { "grand_total_man_hours", mp.GrandTotalManHours },
                { "elec_skilled_hours", mp.ElecSkilledHours },
                { "arch_skilled_hours", mp.ArchSkilledHours },
                { "peak_skilled_workers", mp.PeakSkilledWorkersNeeded },
                { "peak_helpers", mp.PeakHelpersNeeded },
                { "peak_engineers", mp.PeakEngineersNeeded },
                { "total_estimated_cost", mp.TotalEstimatedCost },
                { "table_layer", ManpowerTableLayer },
                { "table_drawn", tableExt.HasValue },
                { "excel_path", xlsxPath }
            };
        }

        internal static string ExportUnifiedBoqAndManpowerExcel(
            Document doc,
            BoqManpowerProjectConfig cfg,
            ArchBoqResult arch,
            ManpowerScheduleResult mp)
        {
            Database db = doc.Database;
            if (cfg == null) cfg = GetOrLoadBoqManpowerConfig(doc, db);
            ShopDynamicNetworkState shop = GetOrLoadShopState(db);
            if (arch == null) arch = ComputeLiveArchBoqFromDocument(doc, cfg);
            Dictionary<string, double> metrics = BuildLiveMetricsVariables(shop, arch, db);
            if (mp == null) mp = ComputeManpowerSchedule(cfg, metrics);

            List<ExcelSheetData> allSheets = new List<ExcelSheetData>();
            List<ExcelSheetData> shopSheets = BuildShopBoqSheets(shop, db);
            allSheets.AddRange(shopSheets);
            List<ExcelSheetData> archSheets = BuildArchBoqSheets(arch);
            allSheets.AddRange(archSheets);
            allSheets.Add(BuildManpowerSheet(mp));

            string dir = Path.GetDirectoryName(!string.IsNullOrWhiteSpace(doc.Name) && File.Exists(doc.Name)
                ? doc.Name
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            string fileName = "Project_Live_BOQ_Manpower_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".xlsx";
            return ExcelTableInterop.WriteWorkbook(Path.Combine(dir, fileName), allSheets);
        }

        internal static void TryRefreshLiveArchBoqIfActive(
            Document doc,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds)
        {
            if (s_liveBoqSyncGuard || doc == null || doc.Database == null) return;
            try
            {
                s_liveBoqSyncGuard = true;
                BoqManpowerProjectConfig cfg = GetOrLoadBoqManpowerConfig(doc, doc.Database);
                if (cfg.AutoUpdateArchBoq)
                {
                    UpsertArchBoqTable(doc, createdIds, erasedIds, false);
                }
                if (cfg.AutoUpdateManpower)
                {
                    UpsertManpowerTable(doc, createdIds, erasedIds, false);
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("BoqManpower.RefreshLiveArch", ex);
            }
            finally
            {
                s_liveBoqSyncGuard = false;
            }
        }

        internal static void TryRefreshLiveManpowerIfActive(
            Document doc,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds)
        {
            if (s_liveBoqSyncGuard || doc == null || doc.Database == null) return;
            try
            {
                s_liveBoqSyncGuard = true;
                BoqManpowerProjectConfig cfg = GetOrLoadBoqManpowerConfig(doc, doc.Database);
                if (cfg.AutoUpdateManpower)
                {
                    UpsertManpowerTable(doc, createdIds, erasedIds, false);
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("BoqManpower.RefreshLiveManpower", ex);
            }
            finally
            {
                s_liveBoqSyncGuard = false;
            }
        }

        // ==================== Tool Entrypoint (`project_boq_and_manpower`) ====================

        private static Dictionary<string, object> ExecuteProjectBoqAndManpower(
            Document doc,
            Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("No active AutoCAD document.");

            Database db = doc.Database;
            string action = (GetStr(args, "action") ?? "full_boq_and_manpower").Trim().ToLowerInvariant();
            BoqManpowerProjectConfig cfg = GetOrLoadBoqManpowerConfig(doc, db);

            if (args.ContainsKey("ceiling_height_m"))
                cfg.DefaultCeilingHeightM = Math.Max(2.0, GetDouble(args, "ceiling_height_m", cfg.DefaultCeilingHeightM));
            if (args.ContainsKey("door_height_m"))
                cfg.DefaultDoorHeightM = Math.Max(1.6, GetDouble(args, "door_height_m", cfg.DefaultDoorHeightM));
            if (args.ContainsKey("window_height_m"))
                cfg.DefaultWindowHeightM = Math.Max(0.4, GetDouble(args, "window_height_m", cfg.DefaultWindowHeightM));
            if (args.ContainsKey("wet_wall_tile_height_m"))
                cfg.DefaultWetWallTileHeightM = Math.Max(1.2, GetDouble(args, "wet_wall_tile_height_m", cfg.DefaultWetWallTileHeightM));
            if (args.ContainsKey("hours_per_day"))
                cfg.HoursPerWorkday = Math.Max(4.0, Math.Min(16.0, GetDouble(args, "hours_per_day", cfg.HoursPerWorkday)));
            if (args.ContainsKey("target_duration_days"))
                cfg.TargetDurationDays = Math.Max(0.0, GetDouble(args, "target_duration_days", cfg.TargetDurationDays));
            if (args.ContainsKey("auto_update"))
            {
                bool autoFlag = GetBool(args, "auto_update", false);
                cfg.AutoUpdateArchBoq = autoFlag;
                cfg.AutoUpdateManpower = autoFlag;
            }
            if (args.ContainsKey("auto_update_arch_boq"))
                cfg.AutoUpdateArchBoq = GetBool(args, "auto_update_arch_boq", cfg.AutoUpdateArchBoq);
            if (args.ContainsKey("auto_update_manpower"))
                cfg.AutoUpdateManpower = GetBool(args, "auto_update_manpower", cfg.AutoUpdateManpower);

            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            bool exportXlsx = GetBool(args, "export_excel", false);

            if (action == "set_room_finish")
            {
                string rKey = GetStr(args, "room_name") ?? GetStr(args, "room_key") ?? "";
                if (string.IsNullOrWhiteSpace(rKey))
                    return Err("set_room_finish requires room_name (or category name such as 'bedroom'/'living').");
                RoomFinishOverride ov;
                if (!cfg.RoomFinishes.TryGetValue(rKey, out ov) || ov == null)
                {
                    ov = new RoomFinishOverride { RoomKey = rKey };
                    cfg.RoomFinishes[rKey] = ov;
                }
                if (args.ContainsKey("floor_finish")) ov.FloorFinish = (GetStr(args, "floor_finish") ?? "porcelain").ToLowerInvariant();
                if (args.ContainsKey("wall_finish")) ov.WallFinish = (GetStr(args, "wall_finish") ?? "paint").ToLowerInvariant();
                if (args.ContainsKey("ceiling_finish")) ov.CeilingFinish = (GetStr(args, "ceiling_finish") ?? "plaster").ToLowerInvariant();
                if (args.ContainsKey("ceiling_height_m")) ov.CeilingHeightM = Math.Max(0.0, GetDouble(args, "ceiling_height_m", 0.0));
                if (args.ContainsKey("gypsum_cove_m")) ov.GypsumCoveM = Math.Max(0.0, GetDouble(args, "gypsum_cove_m", 0.0));

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveBoqManpowerConfig(doc, db, tr, cfg);
                    tr.Commit();
                }
                Dictionary<string, object> res = UpsertArchBoqTable(doc, created, erased, exportXlsx);
                res["ok"] = true;
                res["updated_room_key"] = rKey;
                return res;
            }

            if (action == "add_gypsum_zone")
            {
                GypsumZoneRecord gz = new GypsumZoneRecord();
                gz.ZoneId = GetStr(args, "zone_id") ?? ("G" + (cfg.GypsumZones.Count + 1));
                gz.Name = GetStr(args, "name") ?? ("جيبس بورد " + gz.ZoneId);
                gz.RoomName = GetStr(args, "room_name") ?? "";
                gz.GypsumKind = (GetStr(args, "gypsum_kind") ?? "dropped").ToLowerInvariant();
                gz.DropCm = GetDouble(args, "drop_cm", 15.0);
                gz.CoveLightM = Math.Max(0.0, GetDouble(args, "cove_light_m", 0.0));

                foreach (object vo in AsListObj(args.ContainsKey("vertices_m") ? args["vertices_m"] : null))
                {
                    List<object> xy = AsListObj(vo);
                    if (xy.Count >= 2)
                        gz.VerticesM.Add(new Point2d(
                            Convert.ToDouble(xy[0], CultureInfo.InvariantCulture),
                            Convert.ToDouble(xy[1], CultureInfo.InvariantCulture)));
                }
                if (gz.VerticesM.Count < 3 && args.ContainsKey("width_m") && args.ContainsKey("depth_m"))
                {
                    double x0 = GetDouble(args, "x_m", 0.0);
                    double y0 = GetDouble(args, "y_m", 0.0);
                    double w = Math.Max(0.2, GetDouble(args, "width_m", 2.0));
                    double d = Math.Max(0.2, GetDouble(args, "depth_m", 2.0));
                    gz.VerticesM.Add(new Point2d(x0, y0));
                    gz.VerticesM.Add(new Point2d(x0 + w, y0));
                    gz.VerticesM.Add(new Point2d(x0 + w, y0 + d));
                    gz.VerticesM.Add(new Point2d(x0, y0 + d));
                }
                if (gz.VerticesM.Count >= 3)
                {
                    double a, p, cx, cy, minX, minY, maxX, maxY, ax;
                    bool ir, ic;
                    ComputePolygonMetrics(gz.VerticesM, false, out a, out p, out cx, out cy, out minX, out minY, out maxX, out maxY, out ir, out ic, out ax);
                    gz.AreaSqm = Math.Round(a, 3);
                    gz.PerimeterM = Math.Round(p, 3);
                    if (gz.CoveLightM <= 1e-4 && (gz.GypsumKind == "dropped" || gz.GypsumKind == "cove_soffit"))
                        gz.CoveLightM = gz.PerimeterM;
                    DrawGypsumZoneInDwg(doc, gz, created);
                }
                else
                {
                    gz.AreaSqm = Math.Max(0.0, GetDouble(args, "area_sqm", 0.0));
                    gz.PerimeterM = Math.Max(0.0, GetDouble(args, "perimeter_m", 0.0));
                }

                cfg.GypsumZones.Add(gz);
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveBoqManpowerConfig(doc, db, tr, cfg);
                    tr.Commit();
                }

                Dictionary<string, object> res = UpsertArchBoqTable(doc, created, erased, exportXlsx);
                if (created.Count > 0 || erased.Count > 0)
                {
                    PushUndoEntry(doc, new CadUndoEntry
                    {
                        ToolName = "project_boq_and_manpower",
                        Summary = "Add Gypsum Zone " + gz.Name,
                        CreatedIds = created,
                        ErasedIds = erased
                    });
                }
                res["ok"] = true;
                res["zone_id"] = gz.ZoneId;
                res["zone_area_sqm"] = gz.AreaSqm;
                res["zone_cove_m"] = gz.CoveLightM;
                return res;
            }

            if (action == "remove_gypsum_zone")
            {
                string zId = (GetStr(args, "zone_id") ?? GetStr(args, "name") ?? "").Trim();
                int removed = 0;
                List<string> handlesToErase = new List<string>();
                for (int i = cfg.GypsumZones.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(cfg.GypsumZones[i].ZoneId, zId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(cfg.GypsumZones[i].Name, zId, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(cfg.GypsumZones[i].PolyHandle))
                            handlesToErase.Add(cfg.GypsumZones[i].PolyHandle);
                        cfg.GypsumZones.RemoveAt(i);
                        removed++;
                    }
                }
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    EraseHandlesSafe(db, tr, handlesToErase, erased);
                    SaveBoqManpowerConfig(doc, db, tr, cfg);
                    tr.Commit();
                }
                Dictionary<string, object> res = UpsertArchBoqTable(doc, created, erased, exportXlsx);
                res["ok"] = removed > 0;
                res["removed_count"] = removed;
                return res;
            }

            if (action == "set_productivity_norm")
            {
                string nKey = GetStr(args, "norm_key") ?? GetStr(args, "key") ?? "";
                if (string.IsNullOrWhiteSpace(nKey))
                    return Err("set_productivity_norm requires norm_key.");
                ProductivityNormItem item;
                if (!cfg.Norms.TryGetValue(nKey, out item) || item == null)
                {
                    item = new ProductivityNormItem { Key = nKey };
                    cfg.Norms[nKey] = item;
                }
                if (args.ContainsKey("title_ar")) item.TitleAr = GetStr(args, "title_ar") ?? item.TitleAr;
                if (args.ContainsKey("trade")) item.Trade = GetStr(args, "trade") ?? item.Trade;
                if (args.ContainsKey("unit")) item.Unit = GetStr(args, "unit") ?? item.Unit;
                if (args.ContainsKey("crew_output_per_day")) item.CrewOutputPerDay = Math.Max(0.1, GetDouble(args, "crew_output_per_day", item.CrewOutputPerDay));
                if (args.ContainsKey("skilled_workers_per_crew")) item.SkilledWorkersPerCrew = Math.Max(0.0, GetDouble(args, "skilled_workers_per_crew", item.SkilledWorkersPerCrew));
                if (args.ContainsKey("helpers_per_crew")) item.HelpersPerCrew = Math.Max(0.0, GetDouble(args, "helpers_per_crew", item.HelpersPerCrew));
                if (args.ContainsKey("engineer_hours_per_crew_day")) item.EngineerHoursPerCrewDay = Math.Max(0.0, GetDouble(args, "engineer_hours_per_crew_day", item.EngineerHoursPerCrewDay));
                if (args.ContainsKey("waste_percent")) item.WastePercent = Math.Max(0.0, GetDouble(args, "waste_percent", item.WastePercent));
                if (args.ContainsKey("unit_price")) item.UnitPrice = Math.Max(0.0, GetDouble(args, "unit_price", item.UnitPrice));
                item.IsUserCustomized = true;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveBoqManpowerConfig(doc, db, tr, cfg);
                    tr.Commit();
                }
                Dictionary<string, object> res = UpsertManpowerTable(doc, created, erased, exportXlsx);
                res["ok"] = true;
                res["saved_norm_key"] = nKey;
                return res;
            }

            if (action == "set_custom_rule")
            {
                string ruleId = GetStr(args, "rule_id") ?? ("RULE_" + (cfg.CustomRules.Count + 1));
                CustomBoqRuleItem existing = null;
                for (int i = 0; i < cfg.CustomRules.Count; i++)
                {
                    if (string.Equals(cfg.CustomRules[i].RuleId, ruleId, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = cfg.CustomRules[i];
                        break;
                    }
                }
                if (existing == null)
                {
                    existing = new CustomBoqRuleItem { RuleId = ruleId };
                    cfg.CustomRules.Add(existing);
                }
                if (args.ContainsKey("title_ar")) existing.TitleAr = GetStr(args, "title_ar") ?? existing.TitleAr;
                if (string.IsNullOrWhiteSpace(existing.TitleAr)) existing.TitleAr = ruleId;
                if (args.ContainsKey("trade")) existing.Trade = GetStr(args, "trade") ?? existing.Trade;
                if (args.ContainsKey("unit")) existing.Unit = GetStr(args, "unit") ?? existing.Unit;
                if (args.ContainsKey("formula_expr")) existing.FormulaExpr = GetStr(args, "formula_expr") ?? "";
                if (args.ContainsKey("manual_quantity")) existing.ManualQuantity = Math.Max(0.0, GetDouble(args, "manual_quantity", 0.0));
                if (args.ContainsKey("crew_output_per_day")) existing.CrewOutputPerDay = Math.Max(0.1, GetDouble(args, "crew_output_per_day", existing.CrewOutputPerDay));
                if (args.ContainsKey("skilled_workers_per_crew")) existing.SkilledWorkersPerCrew = Math.Max(0.0, GetDouble(args, "skilled_workers_per_crew", existing.SkilledWorkersPerCrew));
                if (args.ContainsKey("helpers_per_crew")) existing.HelpersPerCrew = Math.Max(0.0, GetDouble(args, "helpers_per_crew", existing.HelpersPerCrew));
                if (args.ContainsKey("engineer_hours_per_crew_day")) existing.EngineerHoursPerCrewDay = Math.Max(0.0, GetDouble(args, "engineer_hours_per_crew_day", existing.EngineerHoursPerCrewDay));
                if (args.ContainsKey("waste_percent")) existing.WastePercent = Math.Max(0.0, GetDouble(args, "waste_percent", existing.WastePercent));
                if (args.ContainsKey("unit_price")) existing.UnitPrice = Math.Max(0.0, GetDouble(args, "unit_price", existing.UnitPrice));

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveBoqManpowerConfig(doc, db, tr, cfg);
                    tr.Commit();
                }
                Dictionary<string, object> res = UpsertManpowerTable(doc, created, erased, exportXlsx);
                res["ok"] = true;
                res["saved_rule_id"] = existing.RuleId;
                return res;
            }

            if (action == "delete_custom_rule")
            {
                string ruleId = GetStr(args, "rule_id") ?? "";
                int rem = 0;
                for (int i = cfg.CustomRules.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(cfg.CustomRules[i].RuleId, ruleId, StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.CustomRules.RemoveAt(i);
                        rem++;
                    }
                }
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveBoqManpowerConfig(doc, db, tr, cfg);
                    tr.Commit();
                }
                Dictionary<string, object> res = UpsertManpowerTable(doc, created, erased, exportXlsx);
                res["ok"] = rem > 0;
                res["removed_count"] = rem;
                return res;
            }

            if (action == "list_norms_and_rules")
            {
                ArchBoqResult archNow = ComputeLiveArchBoqFromDocument(doc, cfg);
                ShopDynamicNetworkState shopNow = GetOrLoadShopState(db);
                Dictionary<string, double> vars = BuildLiveMetricsVariables(shopNow, archNow, db);
                Dictionary<string, object> dict = BoqManpowerConfigToDict(cfg);
                dict["live_variables"] = vars;
                dict["ok"] = true;
                return dict;
            }

            if (action == "arch_boq")
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveBoqManpowerConfig(doc, db, tr, cfg);
                    tr.Commit();
                }
                Dictionary<string, object> archRes = UpsertArchBoqTable(doc, created, erased, exportXlsx);
                if (created.Count > 0 || erased.Count > 0)
                {
                    PushUndoEntry(doc, new CadUndoEntry
                    {
                        ToolName = "project_boq_and_manpower",
                        Summary = "Live Architectural & Finishes BOQ",
                        CreatedIds = created,
                        ErasedIds = erased
                    });
                }
                archRes["ok"] = true;
                return archRes;
            }

            if (action == "manpower_schedule")
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveBoqManpowerConfig(doc, db, tr, cfg);
                    tr.Commit();
                }
                Dictionary<string, object> mpRes = UpsertManpowerTable(doc, created, erased, exportXlsx);
                if (created.Count > 0 || erased.Count > 0)
                {
                    PushUndoEntry(doc, new CadUndoEntry
                    {
                        ToolName = "project_boq_and_manpower",
                        Summary = "Live Manpower & Man-Hours Schedule",
                        CreatedIds = created,
                        ErasedIds = erased
                    });
                }
                mpRes["ok"] = true;
                return mpRes;
            }

            if (action == "export_excel")
            {
                string path = ExportUnifiedBoqAndManpowerExcel(doc, cfg, null, null);
                return new Dictionary<string, object>
                {
                    { "ok", !string.IsNullOrEmpty(path) },
                    { "excel_path", path }
                };
            }

            // Default: full_boq_and_manpower (Shop BOQ + Arch Finishes BOQ + Manpower Schedule + optional Excel)
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                SaveBoqManpowerConfig(doc, db, tr, cfg);
                tr.Commit();
            }
            Dictionary<string, object> shopOut = UpsertShopBoqTable(doc, created, erased, false);
            Dictionary<string, object> archOut = UpsertArchBoqTable(doc, created, erased, false);
            Dictionary<string, object> mpOut = UpsertManpowerTable(doc, created, erased, exportXlsx);

            if (created.Count > 0 || erased.Count > 0)
            {
                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "project_boq_and_manpower",
                    Summary = "Unified Shop + Arch BOQ + Manpower Schedule",
                    CreatedIds = created,
                    ErasedIds = erased
                });
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "shop_boq", shopOut },
                { "arch_boq", archOut },
                { "manpower", mpOut },
                { "excel_path", mpOut.ContainsKey("excel_path") ? mpOut["excel_path"] : "" },
                { "auto_update_arch_boq", cfg.AutoUpdateArchBoq },
                { "auto_update_manpower", cfg.AutoUpdateManpower }
            };
        }
    }
}
