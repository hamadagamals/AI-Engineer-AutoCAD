using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace AIEngineer.AutoCAD
{
    internal static partial class CadToolExecutor
    {
        private const string ShopRouteLayer = "_AI_SHOP_CONDUIT";
        private const string ShopTrayLayer = "_AI_SHOP_TRAY";
        private const string ShopFittingLayer = "_AI_SHOP_FITTINGS";
        private const string ShopBoxLayer = "_AI_SHOP_BOXES";
        private const string ShopDevLayer = "_AI_SHOP_DEVICES";
        private const string ShopTagLayer = "_AI_SHOP_TAGS";
        private const string ShopBoqLayer = "_AI_BOQ_TABLE";
        private const string ShopRouteBoqLayer = "_AI_SHOP_ROUTE_BOQ";

        private const string ShopRouteRegApp = "AIENG_SHOP_ROUTE";
        private const string ShopBoxRegApp = "AIENG_SHOP_BOX";
        private const string ShopDevRegApp = "AIENG_SHOP_DEV";
        private const string ShopFittingRegApp = "AIENG_SHOP_FITTING";
        private const string ShopTagRegApp = "AIENG_SHOP_TAG";
        private const string ShopDictName = "AIENG_SHOP_BOQ_V1";

        private static readonly string[] s_shopConduitTypes = new string[] { "PVC", "UPVC", "EMT", "IMC", "RGS", "Flexible" };
        private static readonly double[] s_shopConduitDiametersMm = new double[] { 16, 20, 25, 32, 40, 50, 63, 75, 100 };
        private static readonly string[] s_shopTrayTypes = new string[] { "Perforated Tray", "Cable Ladder", "Trunking" };
        private static readonly double[] s_shopTrayWidthsMm = new double[] { 50, 100, 150, 200, 300, 400, 500, 600 };
        private static readonly double[] s_shopTrayHeightsMm = new double[] { 50, 75, 100 };
        private static readonly string[] s_shopCableTypes = new string[] { "Cu/XLPE/PVC", "Cu/XLPE/SWA/PVC", "Cu/PVC", "LSZH Fire-Rated" };
        private static readonly string[] s_shopCableCores = new string[] { "2C", "3C", "4C", "3.5C", "4C+E", "5C" };
        private static readonly double[] s_shopCableSizesMm2 = new double[] { 1.5, 2.5, 4, 6, 10, 16, 25, 35, 50, 70, 95, 120, 150, 185, 240, 300 };
        private static readonly double[] s_shopWireSizesMm2 = new double[] { 1.5, 2.5, 4, 6, 10, 16 };

        internal sealed class ShopWireSpec
        {
            public string Role = "Power";       // Power, Neutral, Return, Earth
            public string LabelAr = "باور (L)";
            public string ColorName = "أحمر";
            public int Count = 1;
            public double SizeMm2 = 2.5;
            public string Insulation = "Cu/PVC";

            public ShopWireSpec Clone()
            {
                ShopWireSpec c = new ShopWireSpec();
                c.Role = Role;
                c.LabelAr = LabelAr;
                c.ColorName = ColorName;
                c.Count = Count;
                c.SizeMm2 = SizeMm2;
                c.Insulation = Insulation;
                return c;
            }
        }

        internal sealed class ShopRouteConfig
        {
            public string RouteId = "";
            public string PanelName = "DB-1";
            public string CircuitName = "L1";
            public string WorkMode = "conduit"; // conduit | wires | cable
            public string CarrierKind = "conduit"; // conduit | tray | ladder | trunking | direct_cable
            public string ConduitType = "EMT";
            public double ConduitDiameterMm = 20.0;
            public double FlexibleDropLengthM = 0.0;
            public double FlexibleDiameterMm = 20.0;
            public double AutoPullBoxMaxRunM = 25.0;
            public double AutoPullBoxMaxBendDeg = 270.0;
            public double TrayWidthMm = 150.0;
            public double TrayHeightMm = 50.0;
            public double StandardStickLengthM = 3.0;
            public double ClampSpacingM = 1.2;
            public double ElbowRadiusM = 0.18;
            public double ConduitLineWidthMm = 0.0; // 0 = auto by diameter; >0 = custom visual stroke width in mm
            public string ElbowStyle = "arc";       // arc | chamfer | sharp
            public double TrayBendFactor = 1.0;     // elbow radius/throat multiplier relative to TrayWidthMm (e.g. 0.5x, 1.0x, 1.5x, 2.0x)
            public bool CustomElbowRadius = false;  // true = always honor ElbowRadiusM even for Cable Tray
            public double SnapAngleStepDeg = 90.0;  // interactive draw angle lock: 90, 45, 30, 15, or 0 (free)
            public string ConductorMode = "wires"; // wires | cable | empty
            public List<ShopWireSpec> Wires = new List<ShopWireSpec>();
            public string CableType = "Cu/XLPE/PVC";
            public string CableCores = "4C";
            public string CablePhaseSpec = "3L+N+E";
            public double CableSizeMm2 = 16.0;
            public double CableEarthSizeMm2 = 0.0;
            public int CableRunsCount = 1;
            public string InstallationType = "surface"; // surface | buried
            public double TrenchDepthM = 0.80;
            public double TrenchWidthM = 0.40;
            public double SandBottomThicknessM = 0.10;
            public double SandTopThicknessM = 0.10;
            public bool IncludeWarningTape = true;
            public double CeilingHeightM = 3.20;
            public double PanelMountHeightM = 1.50;
            public double SwitchHeightM = 1.20;
            public double SocketHeightM = 0.40;
            public double FixtureHeightM = 2.85;
            public double BoxHeightM = 3.00;
            public double SlackPerTerminationM = 0.35;
            public bool ReuseCutOffcuts = true;
            public string CrossingMode = "smaller_group_cuts"; // smaller_group_cuts | larger_group_cuts | active_cuts_existing | existing_cuts_active | jumper_arc | none
            public double CrossingGapM = 0.09;
            public bool OrthoLock = true;
            public int CustomColorIndex = 0; // 0 = auto distinct contrasting color
            public double SlabHeightM = 3.60;
            public double MountElevationM = 3.00;
            public string ThreadedRodSize = "M10"; // M8 | M10
            public bool IncludeSupportHardwareInBoq = true;
            public bool AutoUpdateBoqOnDraw = false; // Lightweight default: defer heavy multi-thousand-entity BOQ table rebuilds until user clicks BOQ update

            public static ShopRouteConfig CreateDefault()
            {
                ShopRouteConfig cfg = new ShopRouteConfig();
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "باور (L)", ColorName = "أحمر", Count = 1, SizeMm2 = 2.5, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = 2.5, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Earth", LabelAr = "إيرث (PE)", ColorName = "أخضر/أصفر", Count = 1, SizeMm2 = 2.5, Insulation = "Cu/PVC" });
                return cfg;
            }

            public ShopRouteConfig Clone()
            {
                ShopRouteConfig c = (ShopRouteConfig)MemberwiseClone();
                c.Wires = new List<ShopWireSpec>();
                for (int i = 0; i < Wires.Count; i++)
                    c.Wires.Add(Wires[i].Clone());
                return c;
            }

            public string FormatCarrierSummary()
            {
                string buriedNote = string.Equals(InstallationType, "buried", StringComparison.OrdinalIgnoreCase)
                    ? string.Format(CultureInfo.InvariantCulture, " | مدفون {0:0}سم", Math.Round(TrenchDepthM * 100.0))
                    : "";
                if (string.Equals(CarrierKind, "tray", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(CarrierKind, "ladder", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(CarrierKind, "trunking", StringComparison.OrdinalIgnoreCase))
                {
                    string kindName = CarrierKind == "ladder"
                        ? "Cable Ladder"
                        : (CarrierKind == "trunking" ? "Trunking" : "Cable Tray");
                    return string.Format(CultureInfo.InvariantCulture, "{0} {1:0}x{2:0}mm ({3:0.##}m){4}",
                        kindName, TrayWidthMm, TrayHeightMm, StandardStickLengthM, buriedNote);
                }
                if (string.Equals(CarrierKind, "direct_cable", StringComparison.OrdinalIgnoreCase))
                    return "Direct Cable" + buriedNote;
                return string.Format(CultureInfo.InvariantCulture, "{0} {1:0}mm ({2:0.##}m){3}",
                    ConduitType, ConduitDiameterMm, StandardStickLengthM, buriedNote);
            }

            public string FormatConductorSummary()
            {
                if (string.Equals(ConductorMode, "empty", StringComparison.OrdinalIgnoreCase))
                    return "مواسير فقط (بدون أسلاك بعد)";
                if (string.Equals(ConductorMode, "cable", StringComparison.OrdinalIgnoreCase))
                {
                    int mainCores = ParseCableCoreCount(CableCores);
                    int runs = Math.Max(1, CableRunsCount);
                    string phaseNote = string.IsNullOrWhiteSpace(CablePhaseSpec) ? "" : (" (" + CablePhaseSpec.Trim() + ")");
                    string body;
                    if (CableEarthSizeMm2 > 0.1)
                    {
                        bool earthInsideCoreCount = string.Equals(CableCores, "4C+E", StringComparison.OrdinalIgnoreCase) ||
                                                    (mainCores >= 5 && CablePhaseSpec != null && CablePhaseSpec.Contains("E"));
                        int phaseNeutralCores = earthInsideCoreCount ? Math.Max(1, mainCores - 1) : mainCores;
                        body = string.Format(CultureInfo.InvariantCulture, "{0}x{1:0.##}mm² + 1x{2:0.##}mm²",
                            phaseNeutralCores, CableSizeMm2, CableEarthSizeMm2);
                    }
                    else
                    {
                        body = string.Format(CultureInfo.InvariantCulture, "{0}x{1:0.##}mm²", mainCores, CableSizeMm2);
                    }
                    string runPrefix = runs > 1 ? (runs.ToString(CultureInfo.InvariantCulture) + "x(" + body + ")") : body;
                    return string.Format(CultureInfo.InvariantCulture, "{0}{1} {2}", runPrefix, phaseNote, CableType);
                }
                if (Wires == null || Wires.Count == 0) return "No Wires";

                // Standard IEC/Egyptian grouped notation: e.g. 3x2.5mm² (L+N+E) or 4x10mm² (3L+N) + 1x6mm² (E)
                SortedDictionary<double, List<ShopWireSpec>> bySize = new SortedDictionary<double, List<ShopWireSpec>>();
                for (int i = 0; i < Wires.Count; i++)
                {
                    ShopWireSpec w = Wires[i];
                    if (w == null || w.Count <= 0) continue;
                    double keySz = Math.Round(Math.Max(0.5, w.SizeMm2), 2);
                    List<ShopWireSpec> bucket;
                    if (!bySize.TryGetValue(keySz, out bucket))
                    {
                        bucket = new List<ShopWireSpec>();
                        bySize[keySz] = bucket;
                    }
                    bucket.Add(w);
                }
                if (bySize.Count == 0) return "No Wires";

                List<double> sizesDesc = new List<double>(bySize.Keys);
                sizesDesc.Sort();
                sizesDesc.Reverse();

                List<string> groups = new List<string>();
                for (int si = 0; si < sizesDesc.Count; si++)
                {
                    double sz = sizesDesc[si];
                    List<ShopWireSpec> list = bySize[sz];
                    int totalCnt = 0;
                    int lCnt = 0, rCnt = 0, nCnt = 0, eCnt = 0;
                    for (int wi = 0; wi < list.Count; wi++)
                    {
                        ShopWireSpec w = list[wi];
                        totalCnt += w.Count;
                        string role = (w.Role ?? "").Trim();
                        if (string.Equals(role, "Power", StringComparison.OrdinalIgnoreCase)) lCnt += w.Count;
                        else if (string.Equals(role, "Return", StringComparison.OrdinalIgnoreCase)) rCnt += w.Count;
                        else if (string.Equals(role, "Neutral", StringComparison.OrdinalIgnoreCase)) nCnt += w.Count;
                        else eCnt += w.Count;
                    }
                    List<string> roleCodes = new List<string>();
                    if (lCnt > 0) roleCodes.Add(lCnt == 1 ? "L" : (lCnt.ToString(CultureInfo.InvariantCulture) + "L"));
                    if (rCnt > 0) roleCodes.Add(rCnt == 1 ? "R" : (rCnt.ToString(CultureInfo.InvariantCulture) + "R"));
                    if (nCnt > 0) roleCodes.Add(nCnt == 1 ? "N" : (nCnt.ToString(CultureInfo.InvariantCulture) + "N"));
                    if (eCnt > 0) roleCodes.Add(eCnt == 1 ? "E" : (eCnt.ToString(CultureInfo.InvariantCulture) + "E"));
                    groups.Add(string.Format(CultureInfo.InvariantCulture, "{0}x{1:0.##}mm² ({2})",
                        totalCnt, sz, string.Join("+", roleCodes.ToArray())));
                }
                return string.Join(" + ", groups.ToArray());
            }
        }

        internal sealed class ShopBoxNodeRecord
        {
            public string BoxId = "";
            public string BoxKind = "junction_box"; // junction_box, pull_box, switch_box, lamp_box, socket_box, panel_exit
            public string BoxLabelAr = "علبة كهرباء";
            public double X;
            public double Y;
            public double AngleRad;
            public double WidthUnits;
            public double HeightUnits;
            public double VerticalDropM;
            public string BlockHandle = "";
            public int SplitSpanIndex = -1;
            public double StationAlongRouteUnits;
        }

        internal sealed class ShopSpanSummary
        {
            public int SpanIndex;
            public string SpanHandle = "";
            public string StartNodeKind = "panel";
            public string EndNodeKind = "end";
            public double LengthM;
            public int WholeSticks;
            public double CutPieceM;
            public int Couplings;
            public int Elbows90;
            public int Elbows45;
            public int BendsOther;
            public int BoxAdapters;
            public int Clamps;
            public double RiserDropM;
            public double ConductorRunM;
            public string ConductorOverrideSummary = "";
            public int RenderedVertCount = 0;
            public string RenderedStartPt = "";
            public string RenderedEndPt = "";
            public string RenderedGeomSig = "";
        }

        internal sealed class ShopRouteRecord
        {
            public string RouteId = "";
            public string CreatedUtc = "";
            public ShopRouteConfig Config = ShopRouteConfig.CreateDefault();
            public List<Point2d> Vertices = new List<Point2d>();
            public List<double> SegmentBulges = new List<double>();
            public List<ShopBoxNodeRecord> Boxes = new List<ShopBoxNodeRecord>();
            public List<ShopSpanSummary> Spans = new List<ShopSpanSummary>();
            public List<string> SpanHandles = new List<string>();
            public List<string> FittingHandles = new List<string>();
            public List<string> TagHandles = new List<string>();
            public double TotalHorizontalM;
            public double TotalVerticalDropM;
            public double TotalConductorRunM;
            public double FlexibleConduitM;
            public int FlexibleAdapters;
            public int TotalSticksRaw;
            public int TotalSticksWithOffcutReuse;
            public double WastePercentWithReuse;
            public double OffcutRemainingM;
            public int TotalCouplings;
            public int TotalElbows;
            public int TotalBoxAdapters;
            public int TotalClamps;
            public double TotalBendAngleDeg;
            public bool PullBoxRecommended;
            public string PullBoxRecommendationNote = "";
            public double ConduitFillPercent;
            public double ConduitFillMaxPercent = 40.0;
            public bool ConduitFillCompliant = true;
            public string ConduitFillNote = "";
            public string BankId = "";
            public int BankLaneIndex = 0;
            public int BankTotalLanes = 1;
            public double BankSpacingM = 0.08;
            public List<double[]> VisualBreakIntervalsM = new List<double[]>();
            public List<string> CrossingArcHandles = new List<string>();
            public int CrossingsResolvedCount;
            public int HangerStationsCount;
            public int ThreadedRodPiecesCount;
            public double ThreadedRodTotalM;
            public int FischerAnchorsCount;
            public double UnistrutChannelTotalM;
            public int NutsAndWashersSetsCount;
            public double VerticalTrayRunM;
            public bool IsBuried;
            public double TrenchLengthM;
            public double ExcavationM3;
            public double LowerSandM3;
            public double UpperSandM3;
            public double TotalSandM3;
            public double BackfillM3;
            public double WarningTapeM;
            public string BlockHandle = "";
            public double RenderedOriginX;
            public double RenderedOriginY;
            public double RenderedRotationRad;
            public double VisualTrimStartU;
        }

        internal sealed class ShopTrayFittingRecord
        {
            public string FittingId = "";
            public string FittingKind = "tee_equal"; // tee_equal, tee_reducing, cross_equal, cross_reducing, elbow_90, elbow_45, reducer, vertical_drop_90, vertical_rise_90
            public string CarrierKind = "tray";      // tray, ladder, trunking
            public double MainWidthMm = 300.0;
            public double BranchWidthMm = 150.0;
            public double HeightMm = 50.0;
            public double ElevationDeltaM = 0.0;
            public double BranchAngleDeg = 90.0;
            public double BranchDirRad = double.NaN;
            public double BendFactor = 1.0;
            public double X;
            public double Y;
            public double AngleRad;
            public string LabelAr = "";
            public List<string> EntityHandles = new List<string>();
        }

        internal sealed class ShopDeviceRecord
        {
            public string DeviceId = "";
            public string DeviceKind = "socket_16a"; // socket_16a, socket_double, socket_ac_20a, switch_1g, switch_2g, switch_2way, luminaire, pull_box, back_box, flex_whip
            public string LabelAr = "بريزة 16A + علبة حائط";
            public string LegendTag = "";
            public string SpecSummary = "";
            public string PanelName = "DB-1";
            public string CircuitName = "";
            public double X;
            public double Y;
            public double FlexibleDropM;
            public string BlockHandle = "";
            public int Count = 1;
        }

        internal sealed class ShopDynamicNetworkState
        {
            public List<ShopRouteRecord> Routes = new List<ShopRouteRecord>();
            public List<ShopDeviceRecord> Devices = new List<ShopDeviceRecord>();
            public List<ShopTrayFittingRecord> TrayFittings = new List<ShopTrayFittingRecord>();
        }

        private static readonly Dictionary<IntPtr, ShopDynamicNetworkState> s_shopStateByDb = new Dictionary<IntPtr, ShopDynamicNetworkState>();

        internal static ShopDynamicNetworkState GetOrLoadShopState(Database db)
        {
            EnsureDocDestroyedHook();
            if (db == null) return new ShopDynamicNetworkState();
            IntPtr key = db.UnmanagedObject;
            lock (s_lastCoordLock)
            {
                ShopDynamicNetworkState existing;
                if (s_shopStateByDb.TryGetValue(key, out existing) && existing != null)
                    return existing;
            }
            ShopDynamicNetworkState loaded = LoadShopStateFromDwgNod(db);
            lock (s_lastCoordLock)
            {
                s_shopStateByDb[key] = loaded;
            }
            return loaded;
        }

        internal static void InvalidateShopStateCache(Database db)
        {
            if (db == null) return;
            IntPtr key = db.UnmanagedObject;
            lock (s_lastCoordLock)
            {
                s_shopStateByDb.Remove(key);
                s_mainExtCacheByDb.Remove(key);
                s_shopUnitsPerMCacheByDb.Remove(key);
            }
        }

        internal static string GetShopSessionSummaryForAi(Database db)
        {
            try
            {
#if !PANEL_MFG_STANDALONE
                ShopRouteConfig cfg = ShopDrawingCommands.GetSharedShopConfigSnapshot();
#else
                ShopRouteConfig cfg = ShopRouteConfig.CreateDefault();
#endif
                StringBuilder sb = new StringBuilder();
                sb.Append("ShopDefaults={carrier=").Append(cfg.FormatCarrierSummary())
                  .Append(", install=").Append(cfg.InstallationType ?? "surface");
                if (string.Equals(cfg.InstallationType, "buried", StringComparison.OrdinalIgnoreCase))
                    sb.Append(string.Format(CultureInfo.InvariantCulture, "({0:0.##}x{1:0.##}m,sand={2:0.##}/{3:0.##}m)", cfg.TrenchDepthM, cfg.TrenchWidthM, cfg.SandBottomThicknessM, cfg.SandTopThicknessM));
                sb.Append(", stick=").Append(cfg.StandardStickLengthM.ToString("0.##", CultureInfo.InvariantCulture)).Append("m")
                  .Append(", cond=").Append(cfg.FormatConductorSummary())
                  .Append("}");

                if (db != null)
                {
                    ShopDynamicNetworkState st = GetOrLoadShopState(db);
                    if (st != null && st.Routes != null && st.Routes.Count > 0)
                    {
                        sb.Append(" | ShopRoutes=").Append(st.Routes.Count);
                        int shown = Math.Min(6, st.Routes.Count);
                        sb.Append(" [");
                        for (int i = 0; i < shown; i++)
                        {
                            ShopRouteRecord r = st.Routes[i];
                            if (i > 0) sb.Append("; ");
                            sb.Append(r.RouteId).Append("(")
                              .Append(r.Config.PanelName).Append("/").Append(r.Config.CircuitName)
                              .Append(", ").Append(r.Config.FormatCarrierSummary())
                              .Append(", ").Append(r.Config.FormatConductorSummary())
                              .Append(", L=").Append(r.TotalHorizontalM.ToString("0.##", CultureInfo.InvariantCulture)).Append("m)");
                        }
                        if (st.Routes.Count > shown) sb.Append(" ...");
                        sb.Append("]");
                    }
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        private static ShopDynamicNetworkState LoadShopStateFromDwgNod(Database db)
        {
            ShopDynamicNetworkState state = new ShopDynamicNetworkState();
            if (db == null) return state;
            try
            {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DBDictionary nod = tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                    if (nod != null && nod.Contains(ShopDictName))
                    {
                        Xrecord xrec = tr.GetObject(nod.GetAt(ShopDictName), OpenMode.ForRead) as Xrecord;
                        if (xrec != null && xrec.Data != null)
                        {
                            StringBuilder sb = new StringBuilder();
                            foreach (TypedValue tv in xrec.Data)
                            {
                                if (tv.Value != null) sb.Append(tv.Value.ToString());
                            }
                            string json = sb.ToString().Trim();
                            if (!string.IsNullOrEmpty(json))
                            {
                                Dictionary<string, object> parsed = SimpleJson.DeserializeObject(json) as Dictionary<string, object>;
                                if (parsed != null)
                                    state = DeserializeShopState(parsed);
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("ShopDrawing.LoadShopState", ex);
            }
            return state;
        }

        private static void SaveShopStateToDwgNod(Database db, Transaction tr, ShopDynamicNetworkState state)
        {
            if (db == null || tr == null || state == null) return;
            lock (s_lastCoordLock)
            {
                s_shopStateByDb[db.UnmanagedObject] = state;
            }
            try
            {
                string json = SimpleJson.Serialize(SerializeShopState(state));
                DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
                Xrecord xrec;
                if (nod.Contains(ShopDictName))
                {
                    xrec = (Xrecord)tr.GetObject(nod.GetAt(ShopDictName), OpenMode.ForWrite);
                }
                else
                {
                    xrec = new Xrecord();
                    nod.SetAt(ShopDictName, xrec);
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
                CadDiagnosticLog.Warn("ShopDrawing.SaveShopState", ex);
            }
        }

        private static Dictionary<string, object> SerializeShopState(ShopDynamicNetworkState state)
        {
            List<object> routesOut = new List<object>();
            for (int i = 0; i < state.Routes.Count; i++)
                routesOut.Add(ShopRouteToDict(state.Routes[i]));
            List<object> devicesOut = new List<object>();
            for (int i = 0; i < state.Devices.Count; i++)
            {
                ShopDeviceRecord dev = state.Devices[i];
                if (dev == null) continue;
                devicesOut.Add(new Dictionary<string, object>
                {
                    { "device_id", dev.DeviceId },
                    { "device_kind", dev.DeviceKind },
                    { "label_ar", dev.LabelAr },
                    { "legend_tag", dev.LegendTag },
                    { "spec_summary", dev.SpecSummary },
                    { "panel_name", dev.PanelName },
                    { "circuit_name", dev.CircuitName },
                    { "x", Math.Round(dev.X, 4) },
                    { "y", Math.Round(dev.Y, 4) },
                    { "flexible_drop_m", Math.Round(dev.FlexibleDropM, 3) },
                    { "block_handle", dev.BlockHandle },
                    { "count", Math.Max(1, dev.Count) }
                });
            }
            List<object> trayFittingsOut = new List<object>();
            for (int i = 0; i < state.TrayFittings.Count; i++)
            {
                ShopTrayFittingRecord tf = state.TrayFittings[i];
                if (tf == null) continue;
                trayFittingsOut.Add(new Dictionary<string, object>
                {
                    { "fitting_id", tf.FittingId },
                    { "fitting_kind", tf.FittingKind },
                    { "carrier_kind", tf.CarrierKind },
                    { "main_width_mm", tf.MainWidthMm },
                    { "branch_width_mm", tf.BranchWidthMm },
                    { "height_mm", tf.HeightMm },
                    { "elevation_delta_m", Math.Round(tf.ElevationDeltaM, 3) },
                    { "branch_angle_deg", Math.Round(tf.BranchAngleDeg, 2) },
                    { "branch_dir_rad", (double.IsNaN(tf.BranchDirRad) || double.IsInfinity(tf.BranchDirRad)) ? (object)null : Math.Round(tf.BranchDirRad, 5) },
                    { "bend_factor", Math.Round(tf.BendFactor, 3) },
                    { "x", Math.Round(tf.X, 4) },
                    { "y", Math.Round(tf.Y, 4) },
                    { "angle_rad", Math.Round(tf.AngleRad, 5) },
                    { "label_ar", tf.LabelAr },
                    { "entity_handles", tf.EntityHandles.ToArray() }
                });
            }
            return new Dictionary<string, object>
            {
                { "routes", routesOut },
                { "devices", devicesOut },
                { "tray_fittings", trayFittingsOut }
            };
        }

        private static ShopDynamicNetworkState DeserializeShopState(Dictionary<string, object> root)
        {
            ShopDynamicNetworkState state = new ShopDynamicNetworkState();
            List<object> arr = AsListObj(root != null && root.ContainsKey("routes") ? root["routes"] : null);
            for (int i = 0; i < arr.Count; i++)
            {
                Dictionary<string, object> rd = arr[i] as Dictionary<string, object>;
                if (rd != null) state.Routes.Add(DictToShopRoute(rd));
            }
            List<object> dArr = AsListObj(root != null && root.ContainsKey("devices") ? root["devices"] : null);
            for (int i = 0; i < dArr.Count; i++)
            {
                Dictionary<string, object> dd = dArr[i] as Dictionary<string, object>;
                if (dd == null) continue;
                ShopDeviceRecord dev = new ShopDeviceRecord();
                dev.DeviceId = GetStr(dd, "device_id") ?? Guid.NewGuid().ToString("N").Substring(0, 6);
                dev.DeviceKind = GetStr(dd, "device_kind") ?? "socket_16a";
                dev.LabelAr = GetStr(dd, "label_ar") ?? DefaultDeviceLabelAr(dev.DeviceKind);
                dev.LegendTag = GetStr(dd, "legend_tag") ?? "";
                dev.SpecSummary = GetStr(dd, "spec_summary") ?? "";
                dev.PanelName = GetStr(dd, "panel_name") ?? "DB-1";
                dev.CircuitName = GetStr(dd, "circuit_name") ?? "";
                dev.X = GetDouble(dd, "x", 0.0);
                dev.Y = GetDouble(dd, "y", 0.0);
                dev.FlexibleDropM = Math.Max(0.0, GetDouble(dd, "flexible_drop_m", 0.0));
                dev.BlockHandle = GetStr(dd, "block_handle") ?? "";
                dev.Count = Math.Max(1, GetInt(dd, "count", 1));
                state.Devices.Add(dev);
            }
            List<object> tfArr = AsListObj(root != null && root.ContainsKey("tray_fittings") ? root["tray_fittings"] : null);
            for (int i = 0; i < tfArr.Count; i++)
            {
                Dictionary<string, object> fd = tfArr[i] as Dictionary<string, object>;
                if (fd == null) continue;
                ShopTrayFittingRecord tf = new ShopTrayFittingRecord();
                tf.FittingId = GetStr(fd, "fitting_id") ?? Guid.NewGuid().ToString("N").Substring(0, 6);
                tf.FittingKind = GetStr(fd, "fitting_kind") ?? "tee_equal";
                tf.CarrierKind = GetStr(fd, "carrier_kind") ?? "tray";
                tf.MainWidthMm = GetDouble(fd, "main_width_mm", 300.0);
                tf.BranchWidthMm = GetDouble(fd, "branch_width_mm", 150.0);
                tf.HeightMm = GetDouble(fd, "height_mm", 50.0);
                tf.ElevationDeltaM = GetDouble(fd, "elevation_delta_m", 0.0);
                tf.BranchAngleDeg = GetDouble(fd, "branch_angle_deg", 90.0);
                tf.BranchDirRad = fd.ContainsKey("branch_dir_rad") && fd["branch_dir_rad"] != null
                    ? GetDouble(fd, "branch_dir_rad", double.NaN)
                    : double.NaN;
                tf.BendFactor = Math.Max(0.25, GetDouble(fd, "bend_factor", 1.0));
                tf.X = GetDouble(fd, "x", 0.0);
                tf.Y = GetDouble(fd, "y", 0.0);
                tf.AngleRad = GetDouble(fd, "angle_rad", 0.0);
                tf.LabelAr = GetStr(fd, "label_ar") ?? FormatTrayFittingLabelAr(tf);
                foreach (object h in AsListObj(fd.ContainsKey("entity_handles") ? fd["entity_handles"] : null))
                    if (h != null) tf.EntityHandles.Add(h.ToString());
                state.TrayFittings.Add(tf);
            }
            return state;
        }

        private static List<object> AsListObj(object o)
        {
            List<object> res = new List<object>();
            if (o == null || o is string) return res;
            System.Collections.IEnumerable en = o as System.Collections.IEnumerable;
            if (en != null)
                foreach (object item in en) res.Add(item);
            return res;
        }

        private static Dictionary<string, object> ShopConfigToDict(ShopRouteConfig cfg)
        {
            List<object> wiresList = new List<object>();
            for (int i = 0; i < cfg.Wires.Count; i++)
            {
                ShopWireSpec w = cfg.Wires[i];
                wiresList.Add(new Dictionary<string, object>
                {
                    { "role", w.Role },
                    { "label_ar", w.LabelAr },
                    { "color", w.ColorName },
                    { "count", w.Count },
                    { "size_mm2", w.SizeMm2 },
                    { "insulation", w.Insulation }
                });
            }
            return new Dictionary<string, object>
            {
                { "route_id", cfg.RouteId },
                { "panel_name", cfg.PanelName },
                { "circuit_name", cfg.CircuitName },
                { "work_mode", cfg.WorkMode },
                { "carrier_kind", cfg.CarrierKind },
                { "conduit_type", cfg.ConduitType },
                { "conduit_diameter_mm", cfg.ConduitDiameterMm },
                { "flexible_drop_m", cfg.FlexibleDropLengthM },
                { "flexible_diameter_mm", cfg.FlexibleDiameterMm },
                { "auto_pull_box_max_run_m", cfg.AutoPullBoxMaxRunM },
                { "auto_pull_box_max_bend_deg", cfg.AutoPullBoxMaxBendDeg },
                { "tray_width_mm", cfg.TrayWidthMm },
                { "tray_height_mm", cfg.TrayHeightMm },
                { "standard_stick_m", cfg.StandardStickLengthM },
                { "clamp_spacing_m", cfg.ClampSpacingM },
                { "elbow_radius_m", cfg.ElbowRadiusM },
                { "conduit_line_width_mm", cfg.ConduitLineWidthMm },
                { "elbow_style", cfg.ElbowStyle },
                { "tray_bend_factor", cfg.TrayBendFactor },
                { "custom_elbow_radius", cfg.CustomElbowRadius },
                { "snap_angle_step_deg", cfg.SnapAngleStepDeg },
                { "conductor_mode", cfg.ConductorMode },
                { "wires", wiresList },
                { "cable_type", cfg.CableType },
                { "cable_cores", cfg.CableCores },
                { "cable_phase_spec", cfg.CablePhaseSpec },
                { "cable_size_mm2", cfg.CableSizeMm2 },
                { "cable_earth_size_mm2", cfg.CableEarthSizeMm2 },
                { "cable_runs_count", cfg.CableRunsCount },
                { "installation_type", cfg.InstallationType },
                { "trench_depth_m", cfg.TrenchDepthM },
                { "trench_width_m", cfg.TrenchWidthM },
                { "sand_bottom_m", cfg.SandBottomThicknessM },
                { "sand_top_m", cfg.SandTopThicknessM },
                { "include_warning_tape", cfg.IncludeWarningTape },
                { "ceiling_height_m", cfg.CeilingHeightM },
                { "panel_height_m", cfg.PanelMountHeightM },
                { "switch_height_m", cfg.SwitchHeightM },
                { "socket_height_m", cfg.SocketHeightM },
                { "fixture_height_m", cfg.FixtureHeightM },
                { "box_height_m", cfg.BoxHeightM },
                { "slack_m", cfg.SlackPerTerminationM },
                { "reuse_offcuts", cfg.ReuseCutOffcuts },
                { "crossing_mode", cfg.CrossingMode },
                { "crossing_gap_m", cfg.CrossingGapM },
                { "custom_color_index", cfg.CustomColorIndex },
                { "slab_height_m", cfg.SlabHeightM },
                { "mount_elevation_m", cfg.MountElevationM },
                { "threaded_rod_size", cfg.ThreadedRodSize },
                { "include_support_hardware", cfg.IncludeSupportHardwareInBoq },
                { "auto_update_boq", cfg.AutoUpdateBoqOnDraw }
            };
        }

        private static ShopRouteConfig GetActiveShopDefaultsForDb(Database db)
        {
#if !PANEL_MFG_STANDALONE
            ShopRouteConfig cfg = ShopDrawingCommands.GetSharedShopConfigSnapshot();
#else
            ShopRouteConfig cfg = ShopRouteConfig.CreateDefault();
#endif
            return cfg != null ? cfg : ShopRouteConfig.CreateDefault();
        }

        private static ShopRouteConfig DictToShopConfig(Dictionary<string, object> d, ShopRouteConfig baseDefaults = null)
        {
            ShopRouteConfig cfg = baseDefaults != null ? baseDefaults.Clone() : ShopRouteConfig.CreateDefault();
            if (d == null) return cfg;
            cfg.RouteId = GetStr(d, "route_id") ?? "";
            cfg.PanelName = GetStr(d, "panel_name") ?? cfg.PanelName;
            cfg.CircuitName = GetStr(d, "circuit_name") ?? cfg.CircuitName;
            cfg.WorkMode = GetStr(d, "work_mode") ?? cfg.WorkMode;
            cfg.CarrierKind = GetStr(d, "carrier_kind") ?? cfg.CarrierKind;
            cfg.ConduitType = GetStr(d, "conduit_type") ?? cfg.ConduitType;
            cfg.ConduitDiameterMm = Math.Max(10.0, GetDouble(d, "conduit_diameter_mm", cfg.ConduitDiameterMm));
            cfg.FlexibleDropLengthM = Math.Max(0.0, GetDouble(d, "flexible_drop_m", cfg.FlexibleDropLengthM));
            cfg.FlexibleDiameterMm = Math.Max(10.0, GetDouble(d, "flexible_diameter_mm", cfg.FlexibleDiameterMm));
            cfg.AutoPullBoxMaxRunM = Math.Max(5.0, GetDouble(d, "auto_pull_box_max_run_m", cfg.AutoPullBoxMaxRunM));
            cfg.AutoPullBoxMaxBendDeg = Math.Max(90.0, GetDouble(d, "auto_pull_box_max_bend_deg", cfg.AutoPullBoxMaxBendDeg));
            cfg.TrayWidthMm = Math.Max(25.0, GetDouble(d, "tray_width_mm", cfg.TrayWidthMm));
            cfg.TrayHeightMm = Math.Max(25.0, GetDouble(d, "tray_height_mm", cfg.TrayHeightMm));
            cfg.StandardStickLengthM = Math.Max(0.5, GetDouble(d, "standard_stick_m", cfg.StandardStickLengthM));
            cfg.ClampSpacingM = Math.Max(0.3, GetDouble(d, "clamp_spacing_m", cfg.ClampSpacingM));
            bool hasExplicitR = d.ContainsKey("elbow_radius_m") && d["elbow_radius_m"] != null;
            cfg.ElbowRadiusM = Math.Max(0.01, GetDouble(d, "elbow_radius_m", cfg.ElbowRadiusM));
            cfg.ConduitLineWidthMm = Math.Max(0.0, Math.Min(500.0, GetDouble(d, "conduit_line_width_mm", cfg.ConduitLineWidthMm)));
            cfg.ElbowStyle = GetStr(d, "elbow_style") ?? cfg.ElbowStyle;
            cfg.TrayBendFactor = Math.Max(0.25, Math.Min(4.0, GetDouble(d, "tray_bend_factor", cfg.TrayBendFactor)));
            cfg.CustomElbowRadius = GetBool(d, "custom_elbow_radius", hasExplicitR ? true : cfg.CustomElbowRadius);
            cfg.SnapAngleStepDeg = Math.Max(0.0, Math.Min(90.0, GetDouble(d, "snap_angle_step_deg", cfg.SnapAngleStepDeg)));
            cfg.ConductorMode = GetStr(d, "conductor_mode") ?? cfg.ConductorMode;
            cfg.CableType = GetStr(d, "cable_type") ?? cfg.CableType;
            cfg.CableCores = GetStr(d, "cable_cores") ?? cfg.CableCores;
            cfg.CablePhaseSpec = GetStr(d, "cable_phase_spec") ?? cfg.CablePhaseSpec;
            cfg.CableSizeMm2 = Math.Max(1.0, GetDouble(d, "cable_size_mm2", cfg.CableSizeMm2));
            cfg.CableEarthSizeMm2 = Math.Max(0.0, GetDouble(d, "cable_earth_size_mm2", cfg.CableEarthSizeMm2));
            cfg.CableRunsCount = Math.Max(1, Math.Min(12, GetInt(d, "cable_runs_count", GetInt(d, "runs_count", cfg.CableRunsCount))));
            string inst = GetStr(d, "installation_type") ?? cfg.InstallationType;
            cfg.InstallationType = string.Equals(inst, "buried", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(inst, "underground", StringComparison.OrdinalIgnoreCase)
                ? "buried" : "surface";
            cfg.TrenchDepthM = Math.Max(0.10, GetDouble(d, "trench_depth_m", cfg.TrenchDepthM));
            cfg.TrenchWidthM = Math.Max(0.15, GetDouble(d, "trench_width_m", cfg.TrenchWidthM));
            cfg.SandBottomThicknessM = Math.Max(0.0, GetDouble(d, "sand_bottom_m", cfg.SandBottomThicknessM));
            cfg.SandTopThicknessM = Math.Max(0.0, GetDouble(d, "sand_top_m", cfg.SandTopThicknessM));
            cfg.IncludeWarningTape = GetBool(d, "include_warning_tape", cfg.IncludeWarningTape);
            string cableSpecStr = GetStr(d, "cable_spec");
            if (!string.IsNullOrWhiteSpace(cableSpecStr))
                ApplyCableSpecString(cfg, cableSpecStr);
            cfg.CeilingHeightM = Math.Max(1.5, GetDouble(d, "ceiling_height_m", cfg.CeilingHeightM));
            cfg.PanelMountHeightM = Math.Max(0.0, GetDouble(d, "panel_height_m", cfg.PanelMountHeightM));
            cfg.SwitchHeightM = Math.Max(0.0, GetDouble(d, "switch_height_m", cfg.SwitchHeightM));
            cfg.SocketHeightM = Math.Max(0.0, GetDouble(d, "socket_height_m", cfg.SocketHeightM));
            cfg.FixtureHeightM = Math.Max(0.5, GetDouble(d, "fixture_height_m", cfg.FixtureHeightM));
            cfg.BoxHeightM = Math.Max(0.5, GetDouble(d, "box_height_m", cfg.BoxHeightM));
            cfg.SlackPerTerminationM = Math.Max(0.0, GetDouble(d, "slack_m", cfg.SlackPerTerminationM));
            cfg.ReuseCutOffcuts = GetBool(d, "reuse_offcuts", cfg.ReuseCutOffcuts);
            cfg.CrossingMode = GetStr(d, "crossing_mode") ?? cfg.CrossingMode;
            cfg.CrossingGapM = Math.Max(0.04, Math.Min(0.60, GetDouble(d, "crossing_gap_m", cfg.CrossingGapM)));
            cfg.OrthoLock = GetBool(d, "ortho_lock", cfg.OrthoLock);
            cfg.CustomColorIndex = Math.Max(0, Math.Min(255, GetInt(d, "custom_color_index", cfg.CustomColorIndex)));
            cfg.SlabHeightM = Math.Max(2.2, GetDouble(d, "slab_height_m", cfg.SlabHeightM));
            cfg.MountElevationM = Math.Max(0.5, GetDouble(d, "mount_elevation_m", cfg.MountElevationM));
            cfg.ThreadedRodSize = GetStr(d, "threaded_rod_size") ?? cfg.ThreadedRodSize;
            cfg.IncludeSupportHardwareInBoq = GetBool(d, "include_support_hardware", cfg.IncludeSupportHardwareInBoq);
            cfg.AutoUpdateBoqOnDraw = GetBool(d, "auto_update_boq", cfg.AutoUpdateBoqOnDraw);

            if (string.Equals(cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase))
            {
                cfg.Wires.Clear();
            }

            if (d.ContainsKey("wires"))
            {
                List<object> wl = AsListObj(d["wires"]);
                if (wl.Count > 0)
                {
                    cfg.Wires.Clear();
                    for (int i = 0; i < wl.Count; i++)
                    {
                        Dictionary<string, object> wd = wl[i] as Dictionary<string, object>;
                        if (wd == null) continue;
                        ShopWireSpec ws = new ShopWireSpec();
                        ws.Role = GetStr(wd, "role") ?? "Power";
                        ws.LabelAr = GetStr(wd, "label_ar") ?? DefaultWireLabelAr(ws.Role);
                        ws.ColorName = GetStr(wd, "color") ?? DefaultWireColorAr(ws.Role);
                        ws.Count = Math.Max(0, GetInt(wd, "count", 1));
                        ws.SizeMm2 = Math.Max(1.0, GetDouble(wd, "size_mm2", 2.5));
                        ws.Insulation = GetStr(wd, "insulation") ?? "Cu/PVC";
                        cfg.Wires.Add(ws);
                    }
                }
            }
            return cfg;
        }

        private static Dictionary<string, object> ShopRouteToDict(ShopRouteRecord r)
        {
            List<object> pts = new List<object>();
            for (int i = 0; i < r.Vertices.Count; i++)
                pts.Add(new object[] { Math.Round(r.Vertices[i].X, 4), Math.Round(r.Vertices[i].Y, 4) });

            List<object> boxes = new List<object>();
            for (int i = 0; i < r.Boxes.Count; i++)
            {
                ShopBoxNodeRecord b = r.Boxes[i];
                boxes.Add(new Dictionary<string, object>
                {
                    { "box_id", b.BoxId },
                    { "box_kind", b.BoxKind },
                    { "box_label_ar", b.BoxLabelAr },
                    { "x", Math.Round(b.X, 4) },
                    { "y", Math.Round(b.Y, 4) },
                    { "angle_rad", Math.Round(b.AngleRad, 5) },
                    { "width_units", Math.Round(b.WidthUnits, 4) },
                    { "height_units", Math.Round(b.HeightUnits, 4) },
                    { "vertical_drop_m", Math.Round(b.VerticalDropM, 3) },
                    { "block_handle", b.BlockHandle },
                    { "split_span_index", b.SplitSpanIndex },
                    { "station_units", Math.Round(b.StationAlongRouteUnits, 4) }
                });
            }

            List<object> spans = new List<object>();
            for (int i = 0; i < r.Spans.Count; i++)
            {
                ShopSpanSummary s = r.Spans[i];
                spans.Add(new Dictionary<string, object>
                {
                    { "span_index", s.SpanIndex },
                    { "span_handle", s.SpanHandle },
                    { "start_kind", s.StartNodeKind },
                    { "end_kind", s.EndNodeKind },
                    { "length_m", Math.Round(s.LengthM, 3) },
                    { "whole_sticks", s.WholeSticks },
                    { "cut_piece_m", Math.Round(s.CutPieceM, 3) },
                    { "couplings", s.Couplings },
                    { "elbows_90", s.Elbows90 },
                    { "elbows_45", s.Elbows45 },
                    { "bends_other", s.BendsOther },
                    { "box_adapters", s.BoxAdapters },
                    { "clamps", s.Clamps },
                    { "riser_drop_m", Math.Round(s.RiserDropM, 3) },
                    { "conductor_run_m", Math.Round(s.ConductorRunM, 3) },
                    { "conductor_override", s.ConductorOverrideSummary },
                    { "rendered_vert_count", s.RenderedVertCount },
                    { "rendered_start_pt", s.RenderedStartPt },
                    { "rendered_end_pt", s.RenderedEndPt },
                    { "rendered_geom_sig", s.RenderedGeomSig }
                });
            }

            List<object> vBreaksOut = new List<object>();
            if (r.VisualBreakIntervalsM != null)
            {
                for (int i = 0; i < r.VisualBreakIntervalsM.Count; i++)
                {
                    double[] iv = r.VisualBreakIntervalsM[i];
                    if (iv != null && iv.Length >= 2)
                        vBreaksOut.Add(new double[] { Math.Round(iv[0], 3), Math.Round(iv[1], 3) });
                }
            }
            return new Dictionary<string, object>
            {
                { "route_id", r.RouteId },
                { "created_utc", r.CreatedUtc },
                { "config", ShopConfigToDict(r.Config) },
                { "conductors", r.Config.FormatConductorSummary() },
                { "vertices", pts },
                { "segment_bulges", r.SegmentBulges != null ? r.SegmentBulges.ToArray() : new double[0] },
                { "boxes", boxes },
                { "spans", spans },
                { "span_handles", r.SpanHandles.ToArray() },
                { "fitting_handles", r.FittingHandles.ToArray() },
                { "tag_handles", r.TagHandles.ToArray() },
                { "total_horizontal_m", Math.Round(r.TotalHorizontalM, 3) },
                { "total_vertical_drop_m", Math.Round(r.TotalVerticalDropM, 3) },
                { "total_conductor_run_m", Math.Round(r.TotalConductorRunM, 3) },
                { "flexible_conduit_m", Math.Round(r.FlexibleConduitM, 3) },
                { "flexible_adapters", r.FlexibleAdapters },
                { "total_sticks_raw", r.TotalSticksRaw },
                { "total_sticks_with_reuse", r.TotalSticksWithOffcutReuse },
                { "waste_percent_with_reuse", Math.Round(r.WastePercentWithReuse, 1) },
                { "offcut_remaining_m", Math.Round(r.OffcutRemainingM, 3) },
                { "total_couplings", r.TotalCouplings },
                { "total_elbows", r.TotalElbows },
                { "total_box_adapters", r.TotalBoxAdapters },
                { "total_clamps", r.TotalClamps },
                { "total_bend_angle_deg", Math.Round(r.TotalBendAngleDeg, 1) },
                { "pull_box_recommended", r.PullBoxRecommended },
                { "pull_box_recommendation_note", r.PullBoxRecommendationNote },
                { "conduit_fill_percent", Math.Round(r.ConduitFillPercent, 1) },
                { "conduit_fill_max_percent", Math.Round(r.ConduitFillMaxPercent, 1) },
                { "conduit_fill_compliant", r.ConduitFillCompliant },
                { "conduit_fill_note", r.ConduitFillNote },
                { "bank_id", r.BankId },
                { "bank_lane_index", r.BankLaneIndex },
                { "bank_total_lanes", r.BankTotalLanes },
                { "bank_spacing_m", Math.Round(r.BankSpacingM, 3) },
                { "visual_break_intervals_m", vBreaksOut },
                { "visual_breaks_count", vBreaksOut.Count },
                { "crossing_arc_handles", r.CrossingArcHandles.ToArray() },
                { "crossings_resolved_count", r.CrossingsResolvedCount },
                { "crossings_resolved", r.CrossingsResolvedCount },
                { "hanger_stations_count", r.HangerStationsCount },
                { "threaded_rod_pieces_count", r.ThreadedRodPiecesCount },
                { "threaded_rod_total_m", Math.Round(r.ThreadedRodTotalM, 2) },
                { "fischer_anchors_count", r.FischerAnchorsCount },
                { "unistrut_channel_total_m", Math.Round(r.UnistrutChannelTotalM, 2) },
                { "nuts_and_washers_sets_count", r.NutsAndWashersSetsCount },
                { "vertical_tray_run_m", Math.Round(r.VerticalTrayRunM, 2) },
                { "is_buried", r.IsBuried },
                { "trench_length_m", Math.Round(r.TrenchLengthM, 2) },
                { "excavation_m3", Math.Round(r.ExcavationM3, 3) },
                { "lower_sand_m3", Math.Round(r.LowerSandM3, 3) },
                { "upper_sand_m3", Math.Round(r.UpperSandM3, 3) },
                { "total_sand_m3", Math.Round(r.TotalSandM3, 3) },
                { "backfill_m3", Math.Round(r.BackfillM3, 3) },
                { "warning_tape_m", Math.Round(r.WarningTapeM, 2) },
                { "block_handle", r.BlockHandle },
                { "rendered_origin_x", Math.Round(r.RenderedOriginX, 4) },
                { "rendered_origin_y", Math.Round(r.RenderedOriginY, 4) },
                { "rendered_rotation_rad", Math.Round(r.RenderedRotationRad, 5) },
                { "visual_trim_start_u", Math.Round(r.VisualTrimStartU, 4) }
            };
        }

        private static ShopRouteRecord DictToShopRoute(Dictionary<string, object> d)
        {
            ShopRouteRecord r = new ShopRouteRecord();
            r.RouteId = GetStr(d, "route_id") ?? Guid.NewGuid().ToString("N").Substring(0, 8);
            r.CreatedUtc = GetStr(d, "created_utc") ?? "";
            r.Config = DictToShopConfig(d.ContainsKey("config") ? d["config"] as Dictionary<string, object> : null);
            List<object> pts = AsListObj(d.ContainsKey("vertices") ? d["vertices"] : null);
            for (int i = 0; i < pts.Count; i++)
            {
                List<object> xy = AsListObj(pts[i]);
                if (xy.Count >= 2)
                    r.Vertices.Add(new Point2d(Convert.ToDouble(xy[0], CultureInfo.InvariantCulture), Convert.ToDouble(xy[1], CultureInfo.InvariantCulture)));
            }
            foreach (object bg in AsListObj(d.ContainsKey("segment_bulges") ? d["segment_bulges"] : null))
            {
                if (bg != null) r.SegmentBulges.Add(Convert.ToDouble(bg, CultureInfo.InvariantCulture));
            }
            List<object> bList = AsListObj(d.ContainsKey("boxes") ? d["boxes"] : null);
            for (int i = 0; i < bList.Count; i++)
            {
                Dictionary<string, object> bd = bList[i] as Dictionary<string, object>;
                if (bd == null) continue;
                ShopBoxNodeRecord b = new ShopBoxNodeRecord();
                b.BoxId = GetStr(bd, "box_id") ?? "";
                b.BoxKind = GetStr(bd, "box_kind") ?? "junction_box";
                b.BoxLabelAr = GetStr(bd, "box_label_ar") ?? DefaultBoxLabelAr(b.BoxKind);
                b.X = GetDouble(bd, "x", 0.0);
                b.Y = GetDouble(bd, "y", 0.0);
                b.AngleRad = GetDouble(bd, "angle_rad", 0.0);
                b.WidthUnits = GetDouble(bd, "width_units", 0.0);
                b.HeightUnits = GetDouble(bd, "height_units", 0.0);
                b.VerticalDropM = GetDouble(bd, "vertical_drop_m", 0.0);
                b.BlockHandle = GetStr(bd, "block_handle") ?? "";
                b.SplitSpanIndex = GetInt(bd, "split_span_index", -1);
                b.StationAlongRouteUnits = GetDouble(bd, "station_units", 0.0);
                r.Boxes.Add(b);
            }
            List<object> sList = AsListObj(d.ContainsKey("spans") ? d["spans"] : null);
            for (int i = 0; i < sList.Count; i++)
            {
                Dictionary<string, object> sd = sList[i] as Dictionary<string, object>;
                if (sd == null) continue;
                ShopSpanSummary s = new ShopSpanSummary();
                s.SpanIndex = GetInt(sd, "span_index", i);
                s.SpanHandle = GetStr(sd, "span_handle") ?? "";
                s.StartNodeKind = GetStr(sd, "start_kind") ?? "panel";
                s.EndNodeKind = GetStr(sd, "end_kind") ?? "end";
                s.LengthM = GetDouble(sd, "length_m", 0.0);
                s.WholeSticks = GetInt(sd, "whole_sticks", 0);
                s.CutPieceM = GetDouble(sd, "cut_piece_m", 0.0);
                s.Couplings = GetInt(sd, "couplings", 0);
                s.Elbows90 = GetInt(sd, "elbows_90", 0);
                s.Elbows45 = GetInt(sd, "elbows_45", 0);
                s.BendsOther = GetInt(sd, "bends_other", 0);
                s.BoxAdapters = GetInt(sd, "box_adapters", 0);
                s.Clamps = GetInt(sd, "clamps", 0);
                s.RiserDropM = GetDouble(sd, "riser_drop_m", 0.0);
                s.ConductorRunM = GetDouble(sd, "conductor_run_m", 0.0);
                s.ConductorOverrideSummary = GetStr(sd, "conductor_override") ?? "";
                s.RenderedVertCount = GetInt(sd, "rendered_vert_count", 0);
                s.RenderedStartPt = GetStr(sd, "rendered_start_pt") ?? "";
                s.RenderedEndPt = GetStr(sd, "rendered_end_pt") ?? "";
                s.RenderedGeomSig = GetStr(sd, "rendered_geom_sig") ?? "";
                r.Spans.Add(s);
            }
            foreach (object h in AsListObj(d.ContainsKey("span_handles") ? d["span_handles"] : null))
                if (h != null) r.SpanHandles.Add(h.ToString());
            foreach (object h in AsListObj(d.ContainsKey("fitting_handles") ? d["fitting_handles"] : null))
                if (h != null) r.FittingHandles.Add(h.ToString());
            foreach (object h in AsListObj(d.ContainsKey("tag_handles") ? d["tag_handles"] : null))
                if (h != null) r.TagHandles.Add(h.ToString());

            r.TotalHorizontalM = GetDouble(d, "total_horizontal_m", 0.0);
            r.TotalVerticalDropM = GetDouble(d, "total_vertical_drop_m", 0.0);
            r.TotalConductorRunM = GetDouble(d, "total_conductor_run_m", 0.0);
            r.FlexibleConduitM = GetDouble(d, "flexible_conduit_m", 0.0);
            r.FlexibleAdapters = GetInt(d, "flexible_adapters", 0);
            r.TotalSticksRaw = GetInt(d, "total_sticks_raw", 0);
            r.TotalSticksWithOffcutReuse = GetInt(d, "total_sticks_with_reuse", 0);
            r.WastePercentWithReuse = GetDouble(d, "waste_percent_with_reuse", 0.0);
            r.OffcutRemainingM = GetDouble(d, "offcut_remaining_m", 0.0);
            r.TotalCouplings = GetInt(d, "total_couplings", 0);
            r.TotalElbows = GetInt(d, "total_elbows", 0);
            r.TotalBoxAdapters = GetInt(d, "total_box_adapters", 0);
            r.TotalClamps = GetInt(d, "total_clamps", 0);
            r.TotalBendAngleDeg = GetDouble(d, "total_bend_angle_deg", 0.0);
            r.PullBoxRecommended = GetBool(d, "pull_box_recommended", false);
            r.PullBoxRecommendationNote = GetStr(d, "pull_box_recommendation_note") ?? "";
            r.ConduitFillPercent = GetDouble(d, "conduit_fill_percent", 0.0);
            r.ConduitFillMaxPercent = GetDouble(d, "conduit_fill_max_percent", 40.0);
            r.ConduitFillCompliant = GetBool(d, "conduit_fill_compliant", true);
            r.ConduitFillNote = GetStr(d, "conduit_fill_note") ?? "";
            r.BankId = GetStr(d, "bank_id") ?? "";
            r.BankLaneIndex = GetInt(d, "bank_lane_index", 0);
            r.BankTotalLanes = Math.Max(1, GetInt(d, "bank_total_lanes", 1));
            r.BankSpacingM = Math.Max(0.03, GetDouble(d, "bank_spacing_m", 0.08));
            foreach (object ivObj in AsListObj(d.ContainsKey("visual_break_intervals_m") ? d["visual_break_intervals_m"] : null))
            {
                List<object> pair = AsListObj(ivObj);
                if (pair.Count >= 2)
                {
                    r.VisualBreakIntervalsM.Add(new double[]
                    {
                        Convert.ToDouble(pair[0], CultureInfo.InvariantCulture),
                        Convert.ToDouble(pair[1], CultureInfo.InvariantCulture)
                    });
                }
            }
            foreach (object h in AsListObj(d.ContainsKey("crossing_arc_handles") ? d["crossing_arc_handles"] : null))
                if (h != null) r.CrossingArcHandles.Add(h.ToString());
            r.CrossingsResolvedCount = GetInt(d, "crossings_resolved_count", 0);
            r.HangerStationsCount = GetInt(d, "hanger_stations_count", 0);
            r.ThreadedRodPiecesCount = GetInt(d, "threaded_rod_pieces_count", 0);
            r.ThreadedRodTotalM = GetDouble(d, "threaded_rod_total_m", 0.0);
            r.FischerAnchorsCount = GetInt(d, "fischer_anchors_count", 0);
            r.UnistrutChannelTotalM = GetDouble(d, "unistrut_channel_total_m", 0.0);
            r.NutsAndWashersSetsCount = GetInt(d, "nuts_and_washers_sets_count", 0);
            r.VerticalTrayRunM = GetDouble(d, "vertical_tray_run_m", 0.0);
            r.IsBuried = GetBool(d, "is_buried", string.Equals(r.Config.InstallationType, "buried", StringComparison.OrdinalIgnoreCase));
            r.TrenchLengthM = GetDouble(d, "trench_length_m", 0.0);
            r.ExcavationM3 = GetDouble(d, "excavation_m3", 0.0);
            r.LowerSandM3 = GetDouble(d, "lower_sand_m3", 0.0);
            r.UpperSandM3 = GetDouble(d, "upper_sand_m3", 0.0);
            r.TotalSandM3 = GetDouble(d, "total_sand_m3", 0.0);
            r.BackfillM3 = GetDouble(d, "backfill_m3", 0.0);
            r.WarningTapeM = GetDouble(d, "warning_tape_m", 0.0);
            r.BlockHandle = GetStr(d, "block_handle") ?? "";
            r.RenderedOriginX = GetDouble(d, "rendered_origin_x", 0.0);
            r.RenderedOriginY = GetDouble(d, "rendered_origin_y", 0.0);
            r.RenderedRotationRad = GetDouble(d, "rendered_rotation_rad", 0.0);
            r.VisualTrimStartU = Math.Max(0.0, GetDouble(d, "visual_trim_start_u", 0.0));
            return r;
        }

        internal static string DefaultWireLabelAr(string role)
        {
            string r = (role ?? "").Trim().ToLowerInvariant();
            if (r == "power") return "باور (L)";
            if (r == "neutral") return "نيوترال (N)";
            if (r == "return") return "راجع لمبة (R)";
            if (r == "earth") return "إيرث (PE)";
            return role ?? "سلك";
        }

        internal static string DefaultWireColorAr(string role)
        {
            string r = (role ?? "").Trim().ToLowerInvariant();
            if (r == "power") return "أحمر";
            if (r == "neutral") return "أسود/أزرق";
            if (r == "return") return "برتقالي";
            if (r == "earth") return "أخضر/أصفر";
            return "قياسي";
        }

        internal static string DefaultBoxLabelAr(string boxKind)
        {
            string k = (boxKind ?? "").Trim().ToLowerInvariant();
            if (k == "pull_box") return "علبة ترييح (Pull Box)";
            if (k == "switch_box") return "علبة مفتاح (Switch)";
            if (k == "lamp_box") return "بوكس لمبة (Lamp Box)";
            if (k == "socket_box") return "علبة فيش/بريزة (Socket Box)";
            if (k == "ac_box") return "بوكس تكييف (AC Box)";
            if (k == "panel_exit") return "مخرج لوحة (Panel)";
            return "علبة تجميع (Junction Box)";
        }

        internal static string DefaultDeviceLabelAr(string devKind)
        {
            string k = (devKind ?? "").Trim().ToLowerInvariant();
            if (k == "socket_16a") return "بريزة قوى مفردة 16A + علبة 7x7";
            if (k == "socket_double") return "بريزة قوى مزدوجة 2x16A + علبة";
            if (k == "socket_ac_20a") return "مخرج تكييف 20A/DP + علبة حائط";
            if (k == "switch_1g") return "مفتاح إنارة 1 خط + علبة";
            if (k == "switch_2g") return "مفتاح إنارة 2 خط + علبة";
            if (k == "switch_2way") return "مفتاح ديفاتيري 2-Way + علبة";
            if (k == "luminaire") return "وحدة إنارة (كشاف)";
            if (k == "pull_box") return "علبة ترييح (Pull Box)";
            if (k == "back_box") return "علبة كهرباء غاطسة (Back Box)";
            if (k == "flex_whip") return "وصلة ماسورة فليكسبل + كونيكتور";
            return "نقطة كهرباء (" + k + ")";
        }

        private static string DeviceCategoryAr(string devKind)
        {
            string k = (devKind ?? "").Trim().ToLowerInvariant();
            if (k == "luminaire") return "وحدات الإنارة";
            if (k == "pull_box" || k == "back_box") return "علب وبواطات وترييح";
            if (k == "flex_whip") return "مواسير فليكسبل";
            return "أفياش وبرايز ومفاتيح";
        }

        internal static double ComputeVerticalDropForNodeM(ShopRouteConfig cfg, string boxKind)
        {
            if (cfg == null) return 0.0;
            if (string.Equals(cfg.InstallationType, "buried", StringComparison.OrdinalIgnoreCase))
            {
                string bk = (boxKind ?? "").Trim().ToLowerInvariant();
                if (bk == "panel_exit" || bk == "lamp_box" || bk == "pole_base")
                    return Math.Max(0.30, cfg.TrenchDepthM + cfg.SlackPerTerminationM);
                return cfg.SlackPerTerminationM;
            }
            string k = (boxKind ?? "").Trim().ToLowerInvariant();
            double slab = Math.Max(cfg.CeilingHeightM, cfg.BoxHeightM);
            if (k == "panel_exit") return Math.Max(0.2, Math.Abs(slab - cfg.PanelMountHeightM)) + cfg.SlackPerTerminationM;
            if (k == "switch_box") return Math.Max(0.2, Math.Abs(slab - cfg.SwitchHeightM)) + cfg.SlackPerTerminationM;
            if (k == "socket_box") return Math.Max(0.2, Math.Abs(slab - cfg.SocketHeightM)) + cfg.SlackPerTerminationM;
            if (k == "ac_box") return Math.Max(0.2, Math.Abs(slab - 2.15)) + cfg.SlackPerTerminationM;
            if (k == "lamp_box") return Math.Max(0.15, Math.Abs(cfg.CeilingHeightM - cfg.FixtureHeightM)) + cfg.SlackPerTerminationM;
            if (k == "pull_box" || k == "junction_box") return cfg.SlackPerTerminationM;
            return cfg.SlackPerTerminationM;
        }

        internal static void ApplyWirePreset(ShopRouteConfig cfg, string presetKey, double defaultSizeMm2)
        {
            if (cfg == null) return;
            cfg.ConductorMode = "wires";
            cfg.Wires.Clear();
            double sz = Math.Max(1.5, defaultSizeMm2);
            string k = (presetKey ?? "").Trim().ToLowerInvariant();
            if (k == "lighting_full" || k == "p+r+n+e")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "باور (L)", ColorName = "أحمر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Return", LabelAr = "راجع لمبة (R)", ColorName = "برتقالي", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Earth", LabelAr = "إيرث (PE)", ColorName = "أخضر/أصفر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else if (k == "switch_leg" || k == "p+r+e")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "باور (L)", ColorName = "أحمر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Return", LabelAr = "راجع لمبة (R)", ColorName = "برتقالي", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Earth", LabelAr = "إيرث (PE)", ColorName = "أخضر/أصفر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else if (k == "lamp_feed" || k == "r+n+e")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Return", LabelAr = "راجع لمبة (R)", ColorName = "برتقالي", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Earth", LabelAr = "إيرث (PE)", ColorName = "أخضر/أصفر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else if (k == "two_way" || k == "p+2r+n+e")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "باور (L)", ColorName = "أحمر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Return", LabelAr = "راجع مزدوج (2R)", ColorName = "برتقالي", Count = 2, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Earth", LabelAr = "إيرث (PE)", ColorName = "أخضر/أصفر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else if (k == "2l+n")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "2 فاز (2L)", ColorName = "أحمر/أصفر", Count = 2, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else if (k == "2l+n+e")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "2 فاز (2L)", ColorName = "أحمر/أصفر", Count = 2, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Earth", LabelAr = "إيرث (PE)", ColorName = "أخضر/أصفر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else if (k == "3l")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "3 فاز (3L)", ColorName = "أحمر/أصفر/أزرق", Count = 3, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else if (k == "3l+n")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "3 فاز (3L)", ColorName = "أحمر/أصفر/أزرق", Count = 3, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else if (k == "3l+n+e")
            {
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "3 فاز (3L)", ColorName = "أحمر/أصفر/أزرق", Count = 3, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Earth", LabelAr = "إيرث (PE)", ColorName = "أخضر/أصفر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
            else
            {
                // Default P+N+E (3xSize (L+N+E))
                cfg.Wires.Add(new ShopWireSpec { Role = "Power", LabelAr = "باور (L)", ColorName = "أحمر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Neutral", LabelAr = "نيوترال (N)", ColorName = "أسود", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
                cfg.Wires.Add(new ShopWireSpec { Role = "Earth", LabelAr = "إيرث (PE)", ColorName = "أخضر/أصفر", Count = 1, SizeMm2 = sz, Insulation = "Cu/PVC" });
            }
        }

        // Discovers existing panels and circuit names cleanly from the open DWG
        internal static Dictionary<string, List<string>> DiscoverPanelsAndCircuitsFromDrawing(Database db)
        {
            Dictionary<string, List<string>> panels = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (db == null) return panels;

            ShopDynamicNetworkState shopState = GetOrLoadShopState(db);
            for (int i = 0; i < shopState.Routes.Count; i++)
            {
                AddPanelCircuitEntry(panels, shopState.Routes[i].Config.PanelName, shopState.Routes[i].Config.CircuitName);
            }

            try
            {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    int scanned = 0;
                    Autodesk.AutoCAD.Runtime.RXClass blockRefClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
                    foreach (ObjectId id in ms)
                    {
                        if (++scanned > 40000) break;
                        if (id.IsErased || !id.ObjectClass.IsDerivedFrom(blockRefClass)) continue;
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;

                        List<string> texts = new List<string>();
                        if (ent is DBText) texts.Add(((DBText)ent).TextString ?? "");
                        else if (ent is MText) texts.Add(((MText)ent).Text ?? "");
                        else if (ent is BlockReference)
                        {
                            BlockReference br = (BlockReference)ent;
                            if (br.AttributeCollection != null)
                            {
                                foreach (ObjectId aid in br.AttributeCollection)
                                {
                                    AttributeReference ar = tr.GetObject(aid, OpenMode.ForRead) as AttributeReference;
                                    if (ar != null && !string.IsNullOrWhiteSpace(ar.TextString))
                                        texts.Add(ar.TextString);
                                }
                            }
                        }

                        for (int t = 0; t < texts.Count; t++)
                        {
                            string s = (texts[t] ?? "").Trim();
                            if (string.IsNullOrWhiteSpace(s)) continue;

                            // Circuit notation like DB-L1/R3 or LCP-2/14
                            Match mc = Regex.Match(s, @"\b([A-Za-z]{1,6}[-_]?\d*[A-Za-z0-9\-]*)\s*/\s*([RrYyBbLlPp]?\d+[A-Za-z0-9]*)\b");
                            if (mc.Success)
                            {
                                string pName = mc.Groups[1].Value.Trim().ToUpperInvariant();
                                string cName = mc.Groups[2].Value.Trim().ToUpperInvariant();
                                if (IsPlausiblePanelName(pName))
                                    AddPanelCircuitEntry(panels, pName, cName);
                            }

                            Match mp = Regex.Match(s, @"\b(EMDB|SMDB|MDB|MSB|EDB|DB[-_]?\w+|LP[-_]?\w+|PP[-_]?\w+|LCP[-_]?\w+|LDB[-_]?\w+|FP[-_]?\w+)\b", RegexOptions.IgnoreCase);
                            if (mp.Success)
                            {
                                string pName = Regex.Replace(mp.Groups[1].Value.Trim().ToUpperInvariant(), @"\s+", "-");
                                AddPanelCircuitEntry(panels, pName, null);
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("ShopDrawing.DiscoverPanels", ex);
            }

            if (panels.Count == 0)
            {
                AddPanelCircuitEntry(panels, "DB-1", "L1");
                AddPanelCircuitEntry(panels, "DB-L1", "L1");
                AddPanelCircuitEntry(panels, "DB-P1", "P1");
            }
            return panels;
        }

        private static bool IsPlausiblePanelName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 20) return false;
            return Regex.IsMatch(name, @"^(EMDB|SMDB|MDB|MSB|EDB|DB|LP|PP|LCP|LDB|FP|PANEL)", RegexOptions.IgnoreCase);
        }

        private static void AddPanelCircuitEntry(Dictionary<string, List<string>> map, string panel, string circuit)
        {
            if (string.IsNullOrWhiteSpace(panel)) return;
            string p = panel.Trim().ToUpperInvariant();
            List<string> list;
            if (!map.TryGetValue(p, out list))
            {
                list = new List<string>();
                map[p] = list;
            }
            if (!string.IsNullOrWhiteSpace(circuit))
            {
                string c = circuit.Trim().ToUpperInvariant();
                if (!list.Contains(c)) list.Add(c);
            }
        }

        // Builds a tangent-filleted Polyline from raw clicked vertices so corners form realistic elbows
        internal static Polyline BuildFilletedRoutePolyline(
            List<Point2d> vertices,
            double bendRadiusUnits,
            string layerName,
            int colorIndex,
            out int elbow90Count,
            out int elbow45Count,
            out int bendOtherCount,
            out List<Point2d> elbowCenters,
            out List<double> elbowAnglesDeg)
        {
            return BuildFilletedRoutePolyline(
                vertices, bendRadiusUnits, layerName, colorIndex, null, "arc",
                out elbow90Count, out elbow45Count, out bendOtherCount, out elbowCenters, out elbowAnglesDeg);
        }

        internal static Polyline BuildFilletedRoutePolyline(
            List<Point2d> vertices,
            double bendRadiusUnits,
            string layerName,
            int colorIndex,
            HashSet<int> skipFilletVertexIndices,
            out int elbow90Count,
            out int elbow45Count,
            out int bendOtherCount,
            out List<Point2d> elbowCenters,
            out List<double> elbowAnglesDeg)
        {
            return BuildFilletedRoutePolyline(
                vertices, bendRadiusUnits, layerName, colorIndex, skipFilletVertexIndices, "arc",
                out elbow90Count, out elbow45Count, out bendOtherCount, out elbowCenters, out elbowAnglesDeg);
        }

        internal static Polyline BuildFilletedRoutePolyline(
            List<Point2d> vertices,
            double bendRadiusUnits,
            string layerName,
            int colorIndex,
            HashSet<int> skipFilletVertexIndices,
            string elbowStyle,
            out int elbow90Count,
            out int elbow45Count,
            out int bendOtherCount,
            out List<Point2d> elbowCenters,
            out List<double> elbowAnglesDeg)
        {
            return BuildFilletedRoutePolyline(
                vertices, null, bendRadiusUnits, layerName, colorIndex, skipFilletVertexIndices, elbowStyle,
                out elbow90Count, out elbow45Count, out bendOtherCount, out elbowCenters, out elbowAnglesDeg);
        }

        internal static string ComputePolylineGeomSig(Polyline pl)
        {
            if (pl == null || pl.NumberOfVertices < 2) return "";
            StringBuilder sb = new StringBuilder();
            int n = pl.NumberOfVertices;
            sb.Append(n).Append('|');
            for (int i = 0; i < n; i++)
            {
                Point2d p = pl.GetPoint2dAt(i);
                double b = pl.GetBulgeAt(i);
                sb.Append(p.X.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
                  .Append(p.Y.ToString("0.###", CultureInfo.InvariantCulture));
                if (Math.Abs(b) > 1e-4)
                    sb.Append(':').Append(b.ToString("0.###", CultureInfo.InvariantCulture));
                sb.Append(';');
            }
            return sb.ToString();
        }

        internal static Polyline BuildFilletedRoutePolyline(
            List<Point2d> vertices,
            List<double> segmentBulges,
            double bendRadiusUnits,
            string layerName,
            int colorIndex,
            HashSet<int> skipFilletVertexIndices,
            string elbowStyle,
            out int elbow90Count,
            out int elbow45Count,
            out int bendOtherCount,
            out List<Point2d> elbowCenters,
            out List<double> elbowAnglesDeg)
        {
            elbow90Count = 0;
            elbow45Count = 0;
            bendOtherCount = 0;
            elbowCenters = new List<Point2d>();
            elbowAnglesDeg = new List<double>();

            Polyline pl = new Polyline();
            if (vertices == null || vertices.Count < 2) return pl;

            List<Point2d> clean = new List<Point2d>();
            List<double> cleanBulges = new List<double>();
            for (int i = 0; i < vertices.Count; i++)
            {
                double segB = (segmentBulges != null && i < segmentBulges.Count) ? segmentBulges[i] : 0.0;
                if (clean.Count == 0 || clean[clean.Count - 1].GetDistanceTo(vertices[i]) > 1e-4)
                {
                    clean.Add(vertices[i]);
                    cleanBulges.Add(segB);
                }
            }
            if (clean.Count < 2) return pl;

            string style = (elbowStyle ?? "arc").Trim().ToLowerInvariant();
            bool isSharp = style == "sharp" || style == "none";
            bool isChamfer = style == "chamfer" || style == "miter" || style == "miter_45" || style == "chamfer_45";
            double requestedR = Math.Max(1e-4, bendRadiusUnits);
            int vIdx = 0;
            pl.AddVertexAt(vIdx++, clean[0], cleanBulges[0], 0.0, 0.0);

            for (int i = 1; i < clean.Count - 1; i++)
            {
                Point2d prev = clean[i - 1];
                Point2d curr = clean[i];
                Point2d next = clean[i + 1];
                double inBulge = cleanBulges[i - 1];
                double outBulge = cleanBulges[i];

                Vector2d vIn = curr - prev;
                Vector2d vOut = next - curr;
                double lenIn = vIn.Length;
                double lenOut = vOut.Length;
                if (lenIn < 1e-4 || lenOut < 1e-4)
                    continue;

                Vector2d uIn = vIn / lenIn;
                Vector2d uOut = vOut / lenOut;
                double dot = Math.Max(-1.0, Math.Min(1.0, uIn.X * uOut.X + uIn.Y * uOut.Y));
                double turnRad = Math.Acos(dot);
                double turnDeg = turnRad * (180.0 / Math.PI);

                if (Math.Abs(inBulge) > 1e-4 || Math.Abs(outBulge) > 1e-4 ||
                    turnDeg < 4.0 || turnDeg > 178.0 || isSharp || (skipFilletVertexIndices != null && skipFilletVertexIndices.Contains(i)))
                {
                    pl.AddVertexAt(vIdx++, curr, outBulge, 0.0, 0.0);
                    if (Math.Abs(inBulge) <= 1e-4 && Math.Abs(outBulge) <= 1e-4 && turnDeg >= 4.0 && turnDeg <= 178.0)
                    {
                        elbowCenters.Add(curr);
                        elbowAnglesDeg.Add(turnDeg);
                        if (Math.Abs(turnDeg - 90.0) <= 12.0) elbow90Count++;
                        else if (Math.Abs(turnDeg - 45.0) <= 12.0) elbow45Count++;
                        else bendOtherCount++;
                    }
                    continue;
                }

                double tanHalf = Math.Tan(turnRad * 0.5);
                double maxAllowedTrim = Math.Min(lenIn, lenOut) * 0.42;
                double trimDist = requestedR * tanHalf;
                if (trimDist > maxAllowedTrim)
                    trimDist = maxAllowedTrim;
                if (trimDist < 1e-4)
                {
                    pl.AddVertexAt(vIdx++, curr, 0.0, 0.0, 0.0);
                    continue;
                }

                Point2d t1 = curr - uIn * trimDist;
                Point2d t2 = curr + uOut * trimDist;

                double cross = uIn.X * uOut.Y - uIn.Y * uOut.X;
                double bulge = isChamfer ? 0.0 : (Math.Tan(turnRad * 0.25) * (cross >= 0.0 ? 1.0 : -1.0));

                pl.AddVertexAt(vIdx++, t1, bulge, 0.0, 0.0);
                pl.AddVertexAt(vIdx++, t2, 0.0, 0.0, 0.0);

                elbowCenters.Add(curr);
                elbowAnglesDeg.Add(isChamfer ? (turnDeg * 0.5) : turnDeg);
                if (isChamfer)
                {
                    elbow45Count += 2;
                }
                else
                {
                    if (Math.Abs(turnDeg - 90.0) <= 12.0) elbow90Count++;
                    else if (Math.Abs(turnDeg - 45.0) <= 12.0) elbow45Count++;
                    else bendOtherCount++;
                }
            }

            pl.AddVertexAt(vIdx++, clean[clean.Count - 1], 0.0, 0.0, 0.0);
            if (!string.IsNullOrEmpty(layerName) &&
                !string.Equals(layerName, "0", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(layerName, "_AI_SHOP_PREVIEW", StringComparison.OrdinalIgnoreCase))
            {
                try { pl.Layer = layerName; }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.BuildPlLayer:" + layerName, ex); }
            }
            pl.ColorIndex = ClampColor(colorIndex);
            return pl;
        }

        // Splits polyline length into whole sticks (e.g. 3.0m) + cut piece + couplings + clamps + risers
        internal static void EvaluateSpanGeometryAndMaterials(
            Curve spanCurve,
            ShopRouteConfig cfg,
            double unitsPerM,
            string startNodeKind,
            string endNodeKind,
            int elbow90,
            int elbow45,
            int bendsOther,
            out ShopSpanSummary summary,
            out List<Point2d> couplingPositions,
            out List<double> couplingAnglesRad,
            out List<Point2d> clampPositions,
            out List<double> clampAnglesRad)
        {
            summary = new ShopSpanSummary();
            summary.StartNodeKind = startNodeKind;
            summary.EndNodeKind = endNodeKind;
            summary.Elbows90 = elbow90;
            summary.Elbows45 = elbow45;
            summary.BendsOther = bendsOther;
            couplingPositions = new List<Point2d>();
            couplingAnglesRad = new List<double>();
            clampPositions = new List<Point2d>();
            clampAnglesRad = new List<double>();

            if (spanCurve == null || cfg == null || unitsPerM <= 1e-6) return;

            double totalUnits = 0.0;
            try
            {
                totalUnits = spanCurve.GetDistanceAtParameter(spanCurve.EndParam);
            }
            catch
            {
                totalUnits = spanCurve.StartPoint.DistanceTo(spanCurve.EndPoint);
            }

            double lenM = Math.Max(0.0, totalUnits / unitsPerM);
            summary.LengthM = lenM;

            double stickM = Math.Max(0.5, cfg.StandardStickLengthM);
            bool isDirectCable = string.Equals(cfg.CarrierKind, "direct_cable", StringComparison.OrdinalIgnoreCase);

            if (!isDirectCable && lenM > 1e-4)
            {
                int whole = (int)Math.Floor((lenM + 1e-4) / stickM);
                double rem = lenM - (whole * stickM);
                if (rem < 0.015) rem = 0.0; // within 1.5 cm tolerance, treat as exact whole stick

                summary.WholeSticks = whole;
                summary.CutPieceM = Math.Round(rem, 3);

                // Every junction between sticks in the SAME span uses 1 coupling (e.g. 3m + 1.5m = 1 coupling; 3m + 3m + 0.5m = 2 couplings)
                int totalPieces = whole + (rem > 0.015 ? 1 : 0);
                summary.Couplings = Math.Max(0, totalPieces - 1);

                // Mark exact geometric coupling positions at every k * stickM along the polyline
                for (int k = 1; k <= summary.Couplings; k++)
                {
                    double distU = k * stickM * unitsPerM;
                    if (distU > 1e-4 && distU < totalUnits - 1e-4)
                    {
                        try
                        {
                            Point3d pt = spanCurve.GetPointAtDist(distU);
                            Vector3d der = spanCurve.GetFirstDerivative(pt);
                            couplingPositions.Add(new Point2d(pt.X, pt.Y));
                            couplingAnglesRad.Add(Math.Atan2(der.Y, der.X));
                        }
                        catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.CouplingStation", ex); }
                    }
                }
            }

            // Entry/exit adapters at panel/boxes
            int adapters = 0;
            if (!isDirectCable)
            {
                if (IsNodeRequiringAdapter(startNodeKind)) adapters++;
                if (IsNodeRequiringAdapter(endNodeKind)) adapters++;
            }
            summary.BoxAdapters = adapters;

            // Clamps / Hangers along span (skipped automatically for buried trenches and direct-buried cables)
            bool skipClamps = isDirectCable || string.Equals(cfg.InstallationType, "buried", StringComparison.OrdinalIgnoreCase);
            double spacingM = Math.Max(0.35, cfg.ClampSpacingM);
            if (!skipClamps && lenM > 0.25)
            {
                int cCount = Math.Max(1, (int)Math.Floor(lenM / spacingM));
                summary.Clamps = cCount;
                for (int k = 1; k <= cCount; k++)
                {
                    double distU = (lenM * ((double)k / (cCount + 1))) * unitsPerM;
                    if (distU > 1e-4 && distU < totalUnits - 1e-4)
                    {
                        try
                        {
                            Point3d pt = spanCurve.GetPointAtDist(distU);
                            Vector3d der = spanCurve.GetFirstDerivative(pt);
                            clampPositions.Add(new Point2d(pt.X, pt.Y));
                            clampAnglesRad.Add(Math.Atan2(der.Y, der.X));
                        }
                        catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ClampStation", ex); }
                    }
                }
            }

            // Vertical riser / drop calculation (only end drops + panel exit so shared junction doesn't double-count)
            double riserM = 0.0;
            if (startNodeKind == "panel_exit") riserM += ComputeVerticalDropForNodeM(cfg, "panel_exit");
            if (endNodeKind != "end") riserM += ComputeVerticalDropForNodeM(cfg, endNodeKind);
            else riserM += cfg.SlackPerTerminationM;

            summary.RiserDropM = Math.Round(riserM, 3);
            summary.ConductorRunM = Math.Round(lenM + riserM, 3);
        }

        private static bool IsNodeRequiringAdapter(string nodeKind)
        {
            string k = (nodeKind ?? "").Trim().ToLowerInvariant();
            return k == "panel_exit" || k == "junction_box" || k == "pull_box" || k == "switch_box" || k == "lamp_box" || k == "socket_box" || k == "ac_box";
        }

        private static readonly int[] s_shopDistinctColors = new int[] { 30, 4, 3, 6, 2, 5, 1, 40, 140, 210 };

        internal static double GetEffectiveRouteBendM(ShopRouteConfig cfg, bool isTray)
        {
            if (cfg == null) return isTray ? 0.25 : 0.18;
            if (cfg.CustomElbowRadius && cfg.ElbowRadiusM > 0.005)
                return cfg.ElbowRadiusM;
            if (isTray)
                return Math.Max(0.08, (Math.Max(50.0, cfg.TrayWidthMm) / 1000.0) * Math.Max(0.25, cfg.TrayBendFactor));
            return Math.Max(0.02, cfg.ElbowRadiusM);
        }

        internal static double GetConduitVisualWidthUnits(ShopRouteConfig cfg, double unitsPerM)
        {
            if (cfg != null && cfg.ConduitLineWidthMm > 0.5)
                return (cfg.ConduitLineWidthMm / 1000.0) * Math.Max(1e-6, unitsPerM);
            double dia = cfg != null ? cfg.ConduitDiameterMm : 20.0;
            double wM = dia <= 16.5 ? 0.018 : (dia <= 21.0 ? 0.025 : (dia <= 26.0 ? 0.032 : (dia <= 35.0 ? 0.042 : 0.052)));
            return wM * Math.Max(1e-6, unitsPerM);
        }

        internal static LineWeight GetConduitLineWeight(double diaMm)
        {
            if (diaMm <= 16.5) return LineWeight.LineWeight030;
            if (diaMm <= 21.0) return LineWeight.LineWeight035;
            if (diaMm <= 26.0) return LineWeight.LineWeight040;
            if (diaMm <= 35.0) return LineWeight.LineWeight050;
            return LineWeight.LineWeight060;
        }

        internal static int ResolveRouteColorIndex(ShopDynamicNetworkState state, ShopRouteRecord route, bool isTray, double unitsPerM)
        {
            if (route != null && route.Config != null && route.Config.CustomColorIndex > 0)
                return ClampColor(route.Config.CustomColorIndex);
            if (isTray) return 5;
            if (state == null || state.Routes == null || state.Routes.Count == 0)
                return s_shopDistinctColors[0];

            HashSet<int> usedNearby = new HashSet<int>();
            double minRx = double.MaxValue, minRy = double.MaxValue, maxRx = double.MinValue, maxRy = double.MinValue;
            if (route != null && route.Vertices != null)
            {
                for (int vi = 0; vi < route.Vertices.Count; vi++)
                {
                    Point2d p = route.Vertices[vi];
                    if (p.X < minRx) minRx = p.X;
                    if (p.Y < minRy) minRy = p.Y;
                    if (p.X > maxRx) maxRx = p.X;
                    if (p.Y > maxRy) maxRy = p.Y;
                }
            }
            double pad = 3.0 * Math.Max(1e-6, unitsPerM);
            int lastColor = -1;

            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord ex = state.Routes[i];
                if (ex == null || (route != null && string.Equals(ex.RouteId, route.RouteId, StringComparison.OrdinalIgnoreCase)))
                    continue;
                int exColor = ex.Config != null ? ex.Config.CustomColorIndex : 0;
                if (exColor <= 0) exColor = 30;
                lastColor = exColor;
                if (route == null || route.Vertices == null || route.Vertices.Count == 0 || ex.Vertices == null || ex.Vertices.Count == 0)
                {
                    usedNearby.Add(exColor);
                    continue;
                }
                double minOx = double.MaxValue, minOy = double.MaxValue, maxOx = double.MinValue, maxOy = double.MinValue;
                for (int vi = 0; vi < ex.Vertices.Count; vi++)
                {
                    Point2d p = ex.Vertices[vi];
                    if (p.X < minOx) minOx = p.X;
                    if (p.Y < minOy) minOy = p.Y;
                    if (p.X > maxOx) maxOx = p.X;
                    if (p.Y > maxOy) maxOy = p.Y;
                }
                if (!(maxRx + pad < minOx || minRx - pad > maxOx || maxRy + pad < minOy || minRy - pad > maxOy))
                    usedNearby.Add(exColor);
            }

            int startIdx = state.Routes.Count % s_shopDistinctColors.Length;
            for (int off = 0; off < s_shopDistinctColors.Length; off++)
            {
                int cand = s_shopDistinctColors[(startIdx + off) % s_shopDistinctColors.Length];
                if (!usedNearby.Contains(cand) && cand != lastColor)
                    return cand;
            }
            for (int off = 0; off < s_shopDistinctColors.Length; off++)
            {
                int cand = s_shopDistinctColors[(startIdx + off) % s_shopDistinctColors.Length];
                if (cand != lastColor)
                    return cand;
            }
            return s_shopDistinctColors[startIdx];
        }

        private static double GetInsulatedWireOuterDiaMm(double crossSectionMm2)
        {
            if (crossSectionMm2 <= 1.55) return 3.0;
            if (crossSectionMm2 <= 2.55) return 3.6;
            if (crossSectionMm2 <= 4.1) return 4.3;
            if (crossSectionMm2 <= 6.1) return 5.0;
            if (crossSectionMm2 <= 10.5) return 6.4;
            if (crossSectionMm2 <= 16.5) return 7.6;
            if (crossSectionMm2 <= 25.5) return 9.6;
            if (crossSectionMm2 <= 35.5) return 10.9;
            if (crossSectionMm2 <= 50.5) return 12.8;
            return Math.Max(14.0, Math.Sqrt(crossSectionMm2) * 2.1);
        }

        private static int ParseCableCoreCount(string cores)
        {
            string c = (cores ?? "").Trim().ToUpperInvariant();
            if (c.StartsWith("2")) return 2;
            if (c.StartsWith("3.5")) return 4;
            if (c.StartsWith("3")) return 3;
            if (c == "4C+E" || c.StartsWith("5")) return 5;
            if (c.StartsWith("4")) return 4;
            return 3;
        }

        internal static bool ApplyCableSpecString(ShopRouteConfig cfg, string rawSpec)
        {
            if (cfg == null || string.IsNullOrWhiteSpace(rawSpec)) return false;
            string s = rawSpec.Trim();
            cfg.ConductorMode = "cable";
            cfg.WorkMode = "cable";
            cfg.CableRunsCount = 1;
            cfg.CableEarthSizeMm2 = 0.0;

            string norm = s.Replace("×", "x").Replace("X", "x").Replace("*", "x");
            // Pattern: e.g. "3x4x6+6" or "3x(4x6+6)" or "3 runs 4x6+6" -> runs=3, cores=4, size=6, earth=6
            Match multiRun = Regex.Match(norm, @"(\d+)\s*x\s*\(?\s*(\d+(?:\.\d+)?)\s*x\s*(\d+(?:\.\d+)?)\s*(?:mm2|mm²)?(?:\s*\+\s*(?:1\s*x\s*)?(\d+(?:\.\d+)?))?\s*\)?", RegexOptions.IgnoreCase);
            if (multiRun.Success)
            {
                int runs;
                double coresVal, mainSz, earthSz = 0.0;
                if (int.TryParse(multiRun.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out runs) &&
                    double.TryParse(multiRun.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out coresVal) &&
                    double.TryParse(multiRun.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out mainSz))
                {
                    if (multiRun.Groups[4].Success)
                        double.TryParse(multiRun.Groups[4].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out earthSz);
                    cfg.CableRunsCount = Math.Max(1, Math.Min(12, runs));
                    int cInt = Math.Max(1, (int)Math.Round(coresVal));
                    cfg.CableCores = cInt >= 5 ? "5C" : (cInt == 4 ? "4C" : (cInt == 2 ? "2C" : "3C"));
                    cfg.CableSizeMm2 = Math.Max(1.0, mainSz);
                    cfg.CableEarthSizeMm2 = Math.Max(0.0, earthSz);
                    cfg.CablePhaseSpec = cInt >= 4
                        ? (earthSz > 0.1 ? "3L+N+E" : "3L+N")
                        : (cInt == 3 ? (earthSz > 0.1 ? "3L+E" : "L+N+E") : "L+N");
                    return true;
                }
            }

            // Standard cable: e.g. "4x6+6", "4x6 + 1x6", "3x25+16", "4x10"
            Match stdCab = Regex.Match(norm, @"(\d+(?:\.\d+)?)\s*x\s*(\d+(?:\.\d+)?)\s*(?:mm2|mm²)?(?:\s*\+\s*(?:1\s*x\s*)?(\d+(?:\.\d+)?))?", RegexOptions.IgnoreCase);
            if (stdCab.Success)
            {
                double coresVal, mainSz, earthSz = 0.0;
                if (double.TryParse(stdCab.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out coresVal) &&
                    double.TryParse(stdCab.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out mainSz))
                {
                    if (stdCab.Groups[3].Success)
                        double.TryParse(stdCab.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out earthSz);
                    int cInt = Math.Max(1, (int)Math.Round(coresVal));
                    cfg.CableCores = Math.Abs(coresVal - 3.5) < 0.15 ? "3.5C"
                        : (cInt >= 5 ? "5C" : (cInt == 4 ? "4C" : (cInt == 2 ? "2C" : "3C")));
                    cfg.CableSizeMm2 = Math.Max(1.0, mainSz);
                    cfg.CableEarthSizeMm2 = Math.Max(0.0, earthSz);
                    cfg.CablePhaseSpec = cInt >= 4
                        ? (earthSz > 0.1 ? "3L+N+E" : "3L+N")
                        : (cInt == 3 ? (earthSz > 0.1 ? "3L+E" : "L+N+E") : "L+N");
                    return true;
                }
            }
            return false;
        }

        // NEC Chapter 9 / IEC Conduit Fill Ratio check (1 wire <=53%, 2 wires <=31%, 3+ wires <=40%)
        internal static void ComputeConduitFillCheck(
            ShopRouteConfig cfg,
            out double fillPct,
            out double maxAllowedPct,
            out bool compliant,
            out double recommendedDiaMm,
            out string note)
        {
            fillPct = 0.0;
            maxAllowedPct = 40.0;
            compliant = true;
            recommendedDiaMm = cfg != null ? cfg.ConduitDiameterMm : 20.0;
            note = "";
            if (cfg == null) return;

            string ck = (cfg.CarrierKind ?? "conduit").Trim().ToLowerInvariant();
            if (ck != "conduit")
            {
                note = "الحامل مفتوح (" + cfg.FormatCarrierSummary() + ")";
                return;
            }
            string cm = (cfg.ConductorMode ?? "wires").Trim().ToLowerInvariant();
            if (cm == "empty")
            {
                note = "ماسورة فارغة (مرحلة المواسير فقط)";
                return;
            }

            double wireAreaMm2 = 0.0;
            int totalConductors = 0;

            if (cm == "cable")
            {
                int cores = ParseCableCoreCount(cfg.CableCores);
                int effCores = cfg.CableEarthSizeMm2 > 0.1 && !string.Equals(cfg.CableCores, "4C+E", StringComparison.OrdinalIgnoreCase)
                    ? cores + 1
                    : cores;
                double singleD = GetInsulatedWireOuterDiaMm(cfg.CableSizeMm2);
                double cableOd = singleD * Math.Sqrt(Math.Max(2, effCores)) * 1.24 + 3.2;
                double rCab = cableOd * 0.5;
                int runs = Math.Max(1, cfg.CableRunsCount);
                wireAreaMm2 = runs * Math.PI * rCab * rCab;
                totalConductors = runs;
            }
            else
            {
                if (cfg.Wires != null)
                {
                    for (int i = 0; i < cfg.Wires.Count; i++)
                    {
                        ShopWireSpec w = cfg.Wires[i];
                        if (w == null || w.Count <= 0) continue;
                        double d = GetInsulatedWireOuterDiaMm(w.SizeMm2);
                        double rW = d * 0.5;
                        wireAreaMm2 += w.Count * Math.PI * rW * rW;
                        totalConductors += w.Count;
                    }
                }
            }

            if (totalConductors <= 0 || wireAreaMm2 <= 1e-6)
            {
                note = "لا توجد موصلات معرفة بالماسورة";
                return;
            }

            maxAllowedPct = totalConductors == 1 ? 53.0 : (totalConductors == 2 ? 31.0 : 40.0);
            double innerDia = Math.Max(8.0, cfg.ConduitDiameterMm * 0.84);
            double conduitAreaMm2 = Math.PI * Math.Pow(innerDia * 0.5, 2.0);
            fillPct = Math.Round((wireAreaMm2 / Math.Max(1.0, conduitAreaMm2)) * 100.0, 1);
            compliant = fillPct <= maxAllowedPct + 1e-6;

            if (!compliant)
            {
                for (int i = 0; i < s_shopConduitDiametersMm.Length; i++)
                {
                    double candDia = s_shopConduitDiametersMm[i];
                    if (candDia <= cfg.ConduitDiameterMm) continue;
                    double candInner = candDia * 0.84;
                    double candArea = Math.PI * Math.Pow(candInner * 0.5, 2.0);
                    if ((wireAreaMm2 / candArea) * 100.0 <= maxAllowedPct)
                    {
                        recommendedDiaMm = candDia;
                        break;
                    }
                }
                if (recommendedDiaMm <= cfg.ConduitDiameterMm)
                    recommendedDiaMm = s_shopConduitDiametersMm[s_shopConduitDiametersMm.Length - 1];
                note = string.Format(CultureInfo.InvariantCulture,
                    "تحذير امتلاء {0:0.0}% > {1:0}% — يُنصح بماسورة {2:0}mm",
                    fillPct, maxAllowedPct, recommendedDiaMm);
            }
            else
            {
                note = string.Format(CultureInfo.InvariantCulture,
                    "نسبة الامتلاء {0:0.0}% (مسموح حتى {1:0}%)",
                    fillPct, maxAllowedPct);
            }
        }

        // First-Fit Decreasing 1D Bin Packing on cut pieces so the engineer sees minimum sticks to buy vs net cut waste
        internal static void RecomputeRouteTotals(ShopRouteRecord r)
        {
            if (r == null) return;
            double horiz = 0.0;
            double vert = 0.0;
            double condRun = 0.0;
            int rawSticks = 0;
            int couplings = 0;
            int elbows = 0;
            int adapters = 0;
            int clamps = 0;
            int wholeFromSpans = 0;
            double totalBendDeg = 0.0;
            double runBetweenPullsM = 0.0;
            double bendBetweenPullsDeg = 0.0;
            double maxRunNoPullM = 0.0;
            double maxBendNoPullDeg = 0.0;
            List<double> cuts = new List<double>();

            for (int i = 0; i < r.Spans.Count; i++)
            {
                ShopSpanSummary s = r.Spans[i];
                horiz += s.LengthM;
                vert += s.RiserDropM;
                condRun += s.ConductorRunM;
                wholeFromSpans += s.WholeSticks;
                rawSticks += s.WholeSticks + (s.CutPieceM > 0.015 ? 1 : 0);
                if (s.CutPieceM > 0.015) cuts.Add(s.CutPieceM);
                couplings += s.Couplings;
                elbows += s.Elbows90 + s.Elbows45 + s.BendsOther;
                adapters += s.BoxAdapters;
                clamps += s.Clamps;

                double spanBend = s.Elbows90 * 90.0 + s.Elbows45 * 45.0 + s.BendsOther * 30.0;
                totalBendDeg += spanBend;
                runBetweenPullsM += s.LengthM;
                bendBetweenPullsDeg += spanBend;
                if (runBetweenPullsM > maxRunNoPullM) maxRunNoPullM = runBetweenPullsM;
                if (bendBetweenPullsDeg > maxBendNoPullDeg) maxBendNoPullDeg = bendBetweenPullsDeg;
                if (string.Equals(s.EndNodeKind, "pull_box", StringComparison.OrdinalIgnoreCase))
                {
                    runBetweenPullsM = 0.0;
                    bendBetweenPullsDeg = 0.0;
                }
            }

            double stickM = Math.Max(0.5, r.Config.StandardStickLengthM);
            cuts.Sort();
            cuts.Reverse();
            List<double> binRemaining = new List<double>();
            for (int i = 0; i < cuts.Count; i++)
            {
                double need = cuts[i];
                bool placed = false;
                for (int b = 0; b < binRemaining.Count; b++)
                {
                    if (binRemaining[b] + 1e-4 >= need)
                    {
                        binRemaining[b] -= need;
                        placed = true;
                        break;
                    }
                }
                if (!placed)
                    binRemaining.Add(Math.Max(0.0, stickM - need));
            }

            int totalWithReuse = wholeFromSpans + binRemaining.Count;
            double offcutRem = 0.0;
            for (int b = 0; b < binRemaining.Count; b++) offcutRem += binRemaining[b];
            double purchasedM = totalWithReuse * stickM;
            double wastePct = purchasedM > 1e-6 ? Math.Max(0.0, (offcutRem / purchasedM) * 100.0) : 0.0;

            r.TotalHorizontalM = Math.Round(horiz, 3);
            r.TotalVerticalDropM = Math.Round(vert, 3);
            int cabRuns = string.Equals(r.Config.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase)
                ? Math.Max(1, r.Config.CableRunsCount)
                : 1;
            r.TotalConductorRunM = Math.Round(condRun * cabRuns, 3);
            r.IsBuried = string.Equals(r.Config.InstallationType, "buried", StringComparison.OrdinalIgnoreCase);
            if (r.IsBuried && r.TotalHorizontalM > 0.05)
            {
                double tLen = r.TotalHorizontalM;
                double tWid = Math.Max(0.15, r.Config.TrenchWidthM);
                double tDep = Math.Max(0.10, r.Config.TrenchDepthM);
                double botSand = Math.Max(0.0, r.Config.SandBottomThicknessM);
                double topSand = Math.Max(0.0, r.Config.SandTopThicknessM);
                r.TrenchLengthM = Math.Round(tLen, 3);
                r.LowerSandM3 = Math.Round(tLen * tWid * botSand, 3);
                r.UpperSandM3 = Math.Round(tLen * tWid * topSand, 3);
                r.TotalSandM3 = Math.Round(r.LowerSandM3 + r.UpperSandM3, 3);
                r.ExcavationM3 = Math.Round(tLen * tWid * tDep, 3);
                r.BackfillM3 = Math.Round(Math.Max(0.0, r.ExcavationM3 - r.TotalSandM3), 3);
                r.WarningTapeM = r.Config.IncludeWarningTape ? Math.Round(tLen, 3) : 0.0;
            }
            else
            {
                r.TrenchLengthM = 0.0;
                r.LowerSandM3 = 0.0;
                r.UpperSandM3 = 0.0;
                r.TotalSandM3 = 0.0;
                r.ExcavationM3 = 0.0;
                r.BackfillM3 = 0.0;
                r.WarningTapeM = 0.0;
            }
            r.TotalSticksRaw = rawSticks;
            r.TotalSticksWithOffcutReuse = r.Config.ReuseCutOffcuts ? totalWithReuse : rawSticks;
            r.OffcutRemainingM = Math.Round(offcutRem, 3);
            r.WastePercentWithReuse = Math.Round(wastePct, 1);
            r.TotalCouplings = couplings;
            r.TotalElbows = elbows;
            r.TotalBoxAdapters = adapters;
            r.TotalClamps = clamps;
            r.TotalBendAngleDeg = Math.Round(totalBendDeg, 1);

            bool isFlexCarrier = string.Equals(r.Config.CarrierKind, "conduit", StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(r.Config.ConduitType, "Flexible", StringComparison.OrdinalIgnoreCase);
            int whipNodes = 0;
            if (r.Boxes != null)
            {
                for (int bi = 0; bi < r.Boxes.Count; bi++)
                {
                    if (string.Equals(r.Boxes[bi].BoxKind, "lamp_box", StringComparison.OrdinalIgnoreCase))
                        whipNodes++;
                }
            }
            if (isFlexCarrier)
            {
                r.FlexibleConduitM = Math.Round(r.TotalHorizontalM + r.TotalVerticalDropM, 3);
                r.FlexibleAdapters = Math.Max(2, adapters);
            }
            else if (r.Config.FlexibleDropLengthM > 1e-3)
            {
                int countWhips = whipNodes > 0 ? whipNodes : 1;
                r.FlexibleConduitM = Math.Round(r.Config.FlexibleDropLengthM * countWhips, 3);
                r.FlexibleAdapters = countWhips * 2;
            }
            else
            {
                r.FlexibleConduitM = 0.0;
                r.FlexibleAdapters = 0;
            }

            double maxRunLim = Math.Max(5.0, r.Config.AutoPullBoxMaxRunM);
            double maxBendLim = Math.Max(90.0, r.Config.AutoPullBoxMaxBendDeg);
            r.PullBoxRecommended = string.Equals(r.Config.CarrierKind, "conduit", StringComparison.OrdinalIgnoreCase) &&
                                   (maxRunNoPullM > maxRunLim || maxBendNoPullDeg > maxBendLim);
            if (r.PullBoxRecommended)
            {
                r.PullBoxRecommendationNote = string.Format(CultureInfo.InvariantCulture,
                    "يُنصح بإضافة علبة ترييح (أقصى طول متصل {0:0.0}م / مجموع زوايا {1:0}°)",
                    maxRunNoPullM, maxBendNoPullDeg);
            }
            else
            {
                r.PullBoxRecommendationNote = "";
            }

            double fillPct, fillMax, recDia;
            bool fillOk;
            string fillNote;
            ComputeConduitFillCheck(r.Config, out fillPct, out fillMax, out fillOk, out recDia, out fillNote);
            r.ConduitFillPercent = fillPct;
            r.ConduitFillMaxPercent = fillMax;
            r.ConduitFillCompliant = fillOk;
            r.ConduitFillNote = fillNote;
            ComputeRouteSupportHardware(r);
        }

        private static void AttachShopXData(Database db, Transaction tr, Entity ent, string appName, string payload)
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
                list.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, "{}"));
            using (ResultBuffer rb = new ResultBuffer(list.ToArray()))
            {
                ent.XData = rb;
            }
        }

        private static string ReadShopXData(Entity ent, string appName)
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

        private static void EraseHandlesSafe(Database db, Transaction tr, IEnumerable<string> handles, List<ObjectId> erasedIds)
        {
            if (db == null || tr == null || handles == null) return;
            foreach (string hs in handles)
            {
                if (string.IsNullOrWhiteSpace(hs)) continue;
                long hVal;
                if (!long.TryParse(hs, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hVal)) continue;
                ObjectId oid;
                if (!db.TryGetObjectId(new Handle(hVal), out oid) || oid.IsNull || oid.IsErased) continue;
                Entity e = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                if (e != null && !e.IsErased)
                {
                    e.UpgradeOpen();
                    e.Erase(true);
                    if (erasedIds != null) erasedIds.Add(oid);
                }
            }
        }

        internal static Entity BuildShopBoxSymbolEntityGroup(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            ShopBoxNodeRecord box,
            double unitsPerM,
            string routeId,
            List<ObjectId> createdIds)
        {
            double sizeM = (box.BoxKind == "pull_box" || box.BoxKind == "ac_box") ? 0.20 : 0.14;
            double halfW = (box.BoxKind == "switch_box" ? 0.062 : Math.Max(0.055, sizeM * 0.5)) * unitsPerM;
            double halfH = (box.BoxKind == "switch_box" ? 0.038 : Math.Max(0.045, sizeM * 0.42)) * unitsPerM;
            box.WidthUnits = halfW * 2.0;
            box.HeightUnits = halfH * 2.0;

            string safeLayer = EnsureLayerSafe(db, tr, ShopBoxLayer, 30, "Continuous");
            string safeBlockName = box.BoxKind == "switch_box"
                ? "AIENG_SHOP_SWITCH_BOX_W"
                : ("AIENG_SHOP_" + (box.BoxKind ?? "BOX").ToUpperInvariant());
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            ObjectId btrId;
            if (!bt.Has(safeBlockName))
            {
                bt.UpgradeOpen();
                BlockTableRecord btr = new BlockTableRecord();
                btr.Name = safeBlockName;
                btrId = bt.Add(btr);
                tr.AddNewlyCreatedDBObject(btr, true);

                Polyline rect = new Polyline();
                rect.AddVertexAt(0, new Point2d(-halfW, -halfH), 0.0, 0.0, 0.0);
                rect.AddVertexAt(1, new Point2d(halfW, -halfH), 0.0, 0.0, 0.0);
                rect.AddVertexAt(2, new Point2d(halfW, halfH), 0.0, 0.0, 0.0);
                rect.AddVertexAt(3, new Point2d(-halfW, halfH), 0.0, 0.0, 0.0);
                rect.Closed = true;
                rect.Layer = "0";
                btr.AppendEntity(rect);
                tr.AddNewlyCreatedDBObject(rect, true);

                if (box.BoxKind == "pull_box")
                {
                    Line d1 = new Line(new Point3d(-halfW, -halfH, 0.0), new Point3d(halfW, halfH, 0.0));
                    Line d2 = new Line(new Point3d(-halfW, halfH, 0.0), new Point3d(halfW, -halfH, 0.0));
                    d1.Layer = "0";
                    d2.Layer = "0";
                    btr.AppendEntity(d1); tr.AddNewlyCreatedDBObject(d1, true);
                    btr.AppendEntity(d2); tr.AddNewlyCreatedDBObject(d2, true);
                }
                else if (box.BoxKind == "lamp_box")
                {
                    Circle c = new Circle(Point3d.Origin, Vector3d.ZAxis, halfH * 0.72);
                    c.Layer = "0";
                    btr.AppendEntity(c); tr.AddNewlyCreatedDBObject(c, true);
                }
                else if (box.BoxKind == "switch_box")
                {
                    // Flush wall bezel bar along +halfH (inner wall face into room) + compact center "S"
                    Line bezel = new Line(new Point3d(-halfW * 1.15, halfH, 0.0), new Point3d(halfW * 1.15, halfH, 0.0));
                    bezel.Layer = "0";
                    btr.AppendEntity(bezel); tr.AddNewlyCreatedDBObject(bezel, true);
                    Line diag = new Line(new Point3d(-halfW * 0.65, -halfH * 0.55, 0.0), new Point3d(halfW * 0.65, halfH * 0.55, 0.0));
                    diag.Layer = "0";
                    btr.AppendEntity(diag); tr.AddNewlyCreatedDBObject(diag, true);
                }
                else if (box.BoxKind == "ac_box")
                {
                    DBText tx = new DBText();
                    tx.TextString = "AC";
                    tx.Height = halfH * 0.85;
                    tx.Position = new Point3d(-halfW * 0.65, -halfH * 0.42, 0.0);
                    tx.Layer = "0";
                    btr.AppendEntity(tx); tr.AddNewlyCreatedDBObject(tx, true);
                }
                else
                {
                    Circle c = new Circle(Point3d.Origin, Vector3d.ZAxis, halfH * 0.35);
                    c.Layer = "0";
                    btr.AppendEntity(c); tr.AddNewlyCreatedDBObject(c, true);
                }
            }
            else
            {
                btrId = bt[safeBlockName];
            }

            BlockReference br = new BlockReference(new Point3d(box.X, box.Y, 0.0), btrId);
            br.Rotation = box.AngleRad;
            br.Layer = safeLayer;
            br.ColorIndex = box.BoxKind == "pull_box" ? (short)40 : (box.BoxKind == "ac_box" ? (short)1 : (box.BoxKind == "switch_box" ? (short)6 : (short)3));
            ms.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            if (createdIds != null) createdIds.Add(br.ObjectId);
            box.BlockHandle = br.Handle.ToString();

            Dictionary<string, object> meta = new Dictionary<string, object>
            {
                { "route_id", routeId },
                { "box_id", box.BoxId },
                { "box_kind", box.BoxKind },
                { "width_units", Math.Round(box.WidthUnits, 4) }
            };
            AttachShopXData(db, tr, br, ShopBoxRegApp, SimpleJson.Serialize(meta));
            return br;
        }

        private static void DrawShopFittingsForSpan(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            List<Point2d> couplingPts,
            List<double> couplingAngles,
            List<Point2d> adapterPts,
            List<double> adapterAngles,
            List<Point2d> clampPts,
            List<double> clampAngles,
            double unitsPerM,
            string routeId,
            List<string> fittingHandles,
            List<ObjectId> createdIds)
        {
            string fitLayer = EnsureLayerSafe(db, tr, ShopFittingLayer, 1, "Continuous");
            double halfSpan = Math.Max(0.032, 0.042) * unitsPerM;
            double barHalf = Math.Max(0.018, 0.028) * unitsPerM;

            // Couplings (جلب 3م): crisp double-sleeve perpendicular bars on conduit
            for (int i = 0; i < couplingPts.Count; i++)
            {
                Point2d p = couplingPts[i];
                double a = i < couplingAngles.Count ? couplingAngles[i] : 0.0;
                double ca = Math.Cos(a);
                double sa = Math.Sin(a);
                double nx = -sa;
                double ny = ca;
                for (int side = -1; side <= 1; side += 2)
                {
                    Point2d c = new Point2d(p.X + ca * barHalf * 0.45 * side, p.Y + sa * barHalf * 0.45 * side);
                    Line ln = new Line(
                        new Point3d(c.X - nx * halfSpan, c.Y - ny * halfSpan, 0.0),
                        new Point3d(c.X + nx * halfSpan, c.Y + ny * halfSpan, 0.0));
                    ln.Layer = fitLayer;
                    ln.ColorIndex = 1; // Red coupling sleeve mark
                    ms.AppendEntity(ln);
                    tr.AddNewlyCreatedDBObject(ln, true);
                    AttachShopXData(db, tr, ln, ShopFittingRegApp, routeId + ":coupling");
                    fittingHandles.Add(ln.Handle.ToString());
                    if (createdIds != null) createdIds.Add(ln.ObjectId);
                }
            }

            // Box entry/exit adapters
            for (int i = 0; i < adapterPts.Count; i++)
            {
                Point2d p = adapterPts[i];
                Circle circ = new Circle(new Point3d(p.X, p.Y, 0.0), Vector3d.ZAxis, halfSpan * 0.55);
                circ.Layer = fitLayer;
                circ.ColorIndex = 4; // Cyan box adapter
                ms.AppendEntity(circ);
                tr.AddNewlyCreatedDBObject(circ, true);
                AttachShopXData(db, tr, circ, ShopFittingRegApp, routeId + ":adapter");
                fittingHandles.Add(circ.Handle.ToString());
                if (createdIds != null) createdIds.Add(circ.ObjectId);
            }

            // Clamps / Hangers
            for (int i = 0; i < clampPts.Count; i++)
            {
                Point2d p = clampPts[i];
                double a = i < clampAngles.Count ? clampAngles[i] : 0.0;
                double nx = -Math.Sin(a);
                double ny = Math.Cos(a);
                Line ln = new Line(
                    new Point3d(p.X - nx * halfSpan * 0.72, p.Y - ny * halfSpan * 0.72, 0.0),
                    new Point3d(p.X + nx * halfSpan * 0.72, p.Y + ny * halfSpan * 0.72, 0.0));
                ln.Layer = fitLayer;
                ln.ColorIndex = 2; // Yellow support clamp tick
                ms.AppendEntity(ln);
                tr.AddNewlyCreatedDBObject(ln, true);
                AttachShopXData(db, tr, ln, ShopFittingRegApp, routeId + ":clamp");
                fittingHandles.Add(ln.Handle.ToString());
                if (createdIds != null) createdIds.Add(ln.ObjectId);
            }
        }

        private sealed class CachedUnitsEntry
        {
            public long NonAiVersion;
            public double UnitsPerM;
        }
        private static readonly Dictionary<IntPtr, CachedUnitsEntry> s_shopUnitsPerMCacheByDb =
            new Dictionary<IntPtr, CachedUnitsEntry>();

        internal static double GetShopUnitsPerMeters(Database db)
        {
            if (db == null) return 1.0;
            long nonAiVer = GetShopNonAiDbVersion(db);
            lock (s_lastCoordLock)
            {
                ArchPlanState arch;
                if (s_archPlanByDb.TryGetValue(db.UnmanagedObject, out arch) && arch != null && arch.UnitsPerM > 1e-6)
                    return arch.UnitsPerM;
                CachedUnitsEntry uc;
                if (s_shopUnitsPerMCacheByDb.TryGetValue(db.UnmanagedObject, out uc) && uc != null && uc.NonAiVersion == nonAiVer && uc.UnitsPerM > 1e-6)
                    return uc.UnitsPerM;
            }
            double unitsPerM = 1.0;
            try
            {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    Dictionary<string, bool> hidden = BuildLayerHiddenMap(db, tr);
                    bool scInf;
                    string scWarn;
                    unitsPerM = ResolveLightingUnitsPerMeter(db, ms, tr, hidden, out scInf, out scWarn);
                    if (!scInf && db.Insunits == UnitsValue.Millimeters)
                    {
                        Extents3d? dwgEx = ComputeShopMainDrawingExtents(ms, tr);
                        if (dwgEx.HasValue && IsFiniteBounds(dwgEx.Value))
                        {
                            double sp = Math.Max(dwgEx.Value.MaxPoint.X - dwgEx.Value.MinPoint.X, dwgEx.Value.MaxPoint.Y - dwgEx.Value.MinPoint.Y);
                            if (sp >= 1.5 && sp <= 150.0)
                                unitsPerM = 1.0;
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("ShopDrawing.Units", ex);
                try { unitsPerM = Convert.ToDouble(GetUnitsInfo(db)["units_per_m"], CultureInfo.InvariantCulture); }
                catch (Exception ex2) { CadDiagnosticLog.Warn("ShopDrawing.UnitsFallback", ex2); unitsPerM = 1.0; }
            }
            double validUpm = unitsPerM > 1e-6 ? unitsPerM : 1.0;
            lock (s_lastCoordLock)
            {
                s_shopUnitsPerMCacheByDb[db.UnmanagedObject] = new CachedUnitsEntry { NonAiVersion = nonAiVer, UnitsPerM = validUpm };
            }
            return validUpm;
        }

        internal static bool ResolveNearestWallAlignment(
            Database db,
            Point2d nearPt,
            double unitsPerM,
            double maxSearchM,
            out Point2d wallRecessCenter,
            out Point2d wallInnerFacePt,
            out double boxRotationRad,
            out Point2d roomInNormal)
        {
            wallRecessCenter = nearPt;
            wallInnerFacePt = nearPt;
            boxRotationRad = 0.0;
            roomInNormal = new Point2d(0.0, 1.0);
            if (db == null) return false;

            double maxSearchU = Math.Max(0.15, maxSearchM) * Math.Max(1e-6, unitsPerM);
            double bestDist = maxSearchU;
            Point2d bestA = nearPt, bestB = nearPt, bestProj = nearPt;
            double bestNx = 0.0, bestNy = 1.0, bestTx = 1.0, bestTy = 0.0;
            bool foundPrimary = false;
            List<Point2d[]> wallSegs = new List<Point2d[]>();

            try
            {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        string lyr = (ent.Layer ?? "").ToUpperInvariant();
                        if (lyr != "A-WALLS" && lyr != "A-WALL" && !lyr.StartsWith("A-WALL") && !lyr.StartsWith("I-WALL") && lyr != "WALL" && lyr != "WALLS")
                            continue;
                        if (ent is Line)
                        {
                            Line ln = (Line)ent;
                            Point2d a = new Point2d(ln.StartPoint.X, ln.StartPoint.Y);
                            Point2d b = new Point2d(ln.EndPoint.X, ln.EndPoint.Y);
                            if (a.GetDistanceTo(b) >= 0.12 * unitsPerM)
                                wallSegs.Add(new Point2d[] { a, b });
                        }
                        else if (ent is Polyline)
                        {
                            Polyline pl = (Polyline)ent;
                            int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                            for (int i = 0; i < segCount; i++)
                            {
                                Point2d a = pl.GetPoint2dAt(i);
                                Point2d b = pl.GetPoint2dAt((i + 1) % pl.NumberOfVertices);
                                if (a.GetDistanceTo(b) >= 0.12 * unitsPerM)
                                    wallSegs.Add(new Point2d[] { a, b });
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.WallScan", ex); return false; }

            for (int i = 0; i < wallSegs.Count; i++)
            {
                Point2d a = wallSegs[i][0];
                Point2d b = wallSegs[i][1];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double l2 = dx * dx + dy * dy;
                if (l2 < 1e-8) continue;
                double t = Math.Max(0.0, Math.Min(1.0, ((nearPt.X - a.X) * dx + (nearPt.Y - a.Y) * dy) / l2));
                Point2d proj = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = proj.GetDistanceTo(nearPt);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestA = a;
                    bestB = b;
                    bestProj = proj;
                    double len = Math.Sqrt(l2);
                    bestTx = dx / len;
                    bestTy = dy / len;
                    double vx = nearPt.X - proj.X;
                    double vy = nearPt.Y - proj.Y;
                    double pNx = -bestTy, pNy = bestTx;
                    if (vx * pNx + vy * pNy < 0.0) { pNx = -pNx; pNy = -pNy; }
                    bestNx = pNx;
                    bestNy = pNy;
                    foundPrimary = true;
                }
            }
            if (!foundPrimary) return false;

            // Check paired opposing double-wall face to know wall thickness & which direction is wall interior
            double minWallU = 0.08 * unitsPerM;
            double maxWallU = 0.38 * unitsPerM;
            double pairedDistU = 0.0;
            bool hasPairSameSide = false;
            bool hasPairOppSide = false;

            for (int i = 0; i < wallSegs.Count; i++)
            {
                Point2d a = wallSegs[i][0];
                Point2d b = wallSegs[i][1];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-5) continue;
                double tx = dx / len, ty = dy / len;
                if (Math.Abs(tx * bestTx + ty * bestTy) < 0.96) continue;

                double t = ((bestProj.X - a.X) * tx + (bestProj.Y - a.Y) * ty) / len;
                if (t < -0.15 || t > 1.15) continue;
                double signedSep = (a.X - bestProj.X) * bestNx + (a.Y - bestProj.Y) * bestNy;
                double absSep = Math.Abs(signedSep);
                if (absSep < minWallU || absSep > maxWallU) continue;
                if (signedSep < 0.0)
                {
                    hasPairOppSide = true;
                    pairedDistU = absSep;
                    break;
                }
                else
                {
                    hasPairSameSide = true;
                    if (pairedDistU < 1e-4) pairedDistU = absSep;
                }
            }

            if (hasPairSameSide && !hasPairOppSide)
            {
                // nearPt is inside the wall cavity or closer to outer face: push inward to wall center
                wallInnerFacePt = bestProj;
                double halfWall = pairedDistU > 1e-4 ? pairedDistU * 0.5 : (0.06 * unitsPerM);
                wallRecessCenter = new Point2d(bestProj.X + bestNx * Math.Min(0.055 * unitsPerM, halfWall),
                                               bestProj.Y + bestNy * Math.Min(0.055 * unitsPerM, halfWall));
                roomInNormal = new Point2d(bestNx, bestNy);
            }
            else
            {
                // nearPt is inside the room; bestProj is the inner wall face; push box into the wall!
                wallInnerFacePt = bestProj;
                double recessDepth = pairedDistU > 1e-4
                    ? Math.Min(0.055 * unitsPerM, pairedDistU * 0.48)
                    : 0.048 * unitsPerM;
                wallRecessCenter = new Point2d(bestProj.X - bestNx * recessDepth,
                                               bestProj.Y - bestNy * recessDepth);
                roomInNormal = new Point2d(bestNx, bestNy);
            }
            // Block local +Y points along roomInNormal
            boxRotationRad = Math.Atan2(roomInNormal.Y, roomInNormal.X) - Math.PI * 0.5;
            return true;
        }

        internal static bool TryFindNearestLuminaireVisualCenter(
            Database db,
            Point2d nearPt,
            double maxTolUnits,
            out Point2d centerPt)
        {
            centerPt = nearPt;
            if (db == null) return false;
            double bestD2 = maxTolUnits * maxTolUnits;
            bool found = false;
            try
            {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        string lyr = (ent.Layer ?? "").ToUpperInvariant();
                        bool isFix = (lyr == "E-LTG-FIXT");
                        if (!isFix && ent is BlockReference)
                        {
                            string bn = (((BlockReference)ent).Name ?? "").ToUpperInvariant();
                            if (bn.Contains("LAMP") || bn.Contains("LIGHT") || bn.Contains("SPOT") || bn.Contains("DOWNLIGHT") || bn.Contains("LED_"))
                                isFix = true;
                        }
                        if (!isFix) continue;

                        Point2d cand;
                        if (ent is Circle)
                        {
                            Point3d c = ((Circle)ent).Center;
                            cand = new Point2d(c.X, c.Y);
                        }
                        else if (ent is BlockReference)
                        {
                            BlockReference br = (BlockReference)ent;
                            cand = new Point2d(br.Position.X, br.Position.Y);
                            try
                            {
                                Extents3d ex = br.GeometricExtents;
                                if (IsFiniteBounds(ex))
                                    cand = new Point2d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5, (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5);
                            }
                            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.LampCenterExt", ex); }
                        }
                        else continue;

                        double dx = cand.X - nearPt.X;
                        double dy = cand.Y - nearPt.Y;
                        double d2 = dx * dx + dy * dy;
                        if (d2 < bestD2)
                        {
                            bestD2 = d2;
                            centerPt = cand;
                            found = true;
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.LampScan", ex); }
            return found;
        }

        private static void AlignFloatingSwitchSymbolsToWall(
            Database db,
            Point2d wallInnerFacePt,
            Point2d roomInNormal,
            double unitsPerM)
        {
            if (db == null) return;
            try
            {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    double maxFindU = 0.45 * unitsPerM;
                    foreach (ObjectId oid in ms)
                    {
                        BlockReference br = tr.GetObject(oid, OpenMode.ForRead, false) as BlockReference;
                        if (br == null || br.IsErased) continue;
                        if (!string.Equals(br.Layer, "E-LTG-SW", StringComparison.OrdinalIgnoreCase)) continue;
                        double dist = Math.Sqrt(Math.Pow(br.Position.X - wallInnerFacePt.X, 2.0) + Math.Pow(br.Position.Y - wallInnerFacePt.Y, 2.0));
                        if (dist <= maxFindU && dist > 0.075 * unitsPerM)
                        {
                            Point3d targetPos = new Point3d(
                                wallInnerFacePt.X + roomInNormal.X * (0.045 * unitsPerM),
                                wallInnerFacePt.Y + roomInNormal.Y * (0.045 * unitsPerM),
                                br.Position.Z);
                            br.UpgradeOpen();
                            br.Position = targetPos;
                            double wallFaceRot = Math.Atan2(roomInNormal.Y, roomInNormal.X) - Math.PI * 0.25;
                            br.Rotation = wallFaceRot;
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.AlignSwSym", ex); }
        }

        internal static ShopRouteRecord CommitShopRouteFromUI(
            Document doc,
            ShopRouteConfig cfg,
            List<Point2d> verts,
            List<ShopBoxNodeRecord> boxes)
        {
            return CommitShopRouteFromUI(doc, cfg, verts, boxes, null);
        }

        internal static ShopRouteRecord CommitShopRouteFromUI(
            Document doc,
            ShopRouteConfig cfg,
            List<Point2d> verts,
            List<ShopBoxNodeRecord> boxes,
            List<double> segmentBulges)
        {
            ShopRouteRecord route = new ShopRouteRecord();
            route.RouteId = Guid.NewGuid().ToString("N").Substring(0, 8);
            route.CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            route.Config = cfg.Clone();
            route.Vertices = new List<Point2d>(verts ?? new List<Point2d>());
            route.SegmentBulges = segmentBulges != null ? new List<double>(segmentBulges) : new List<double>();
            route.Boxes = new List<ShopBoxNodeRecord>(boxes ?? new List<ShopBoxNodeRecord>());

            if (doc != null && doc.Database != null)
            {
                double unitsPerM = GetShopUnitsPerMeters(doc.Database);
                for (int bi = 0; bi < route.Boxes.Count; bi++)
                {
                    ShopBoxNodeRecord b = route.Boxes[bi];
                    if (string.Equals(b.BoxKind, "switch_box", StringComparison.OrdinalIgnoreCase))
                    {
                        Point2d wRecess, wFace, wNorm;
                        double wAngle;
                        if (ResolveNearestWallAlignment(doc.Database, new Point2d(b.X, b.Y), unitsPerM, 0.70,
                                out wRecess, out wFace, out wAngle, out wNorm))
                        {
                            Point2d oldPt = new Point2d(b.X, b.Y);
                            b.X = wRecess.X;
                            b.Y = wRecess.Y;
                            b.AngleRad = wAngle;
                            for (int vi = 0; vi < route.Vertices.Count; vi++)
                            {
                                if (route.Vertices[vi].GetDistanceTo(oldPt) <= 0.15 * unitsPerM)
                                    route.Vertices[vi] = wRecess;
                            }
                            AlignFloatingSwitchSymbolsToWall(doc.Database, wFace, wNorm, unitsPerM);
                        }
                    }
                    else if (string.Equals(b.BoxKind, "lamp_box", StringComparison.OrdinalIgnoreCase))
                    {
                        b.AngleRad = 0.0;
                    }
                }
            }

            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            MaterializeShopRouteInDwg(doc, route, true, cfg.AutoUpdateBoqOnDraw, created, erased);
            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Interactive Shop Route " + route.Config.PanelName + "/" + route.Config.CircuitName,
                CreatedIds = created,
                ErasedIds = erased
            });
            return route;
        }

        internal static ShopRouteRecord MaterializeShopRouteInDwg(
            Document doc,
            ShopRouteRecord route,
            bool placeAutoTag,
            bool updateBoqTable,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds)
        {
            return MaterializeShopRouteInDwg(doc, route, placeAutoTag, updateBoqTable, createdIds, erasedIds, true);
        }

        // Core routine that renders/rebuilds a ShopRouteRecord cleanly onto the DWG and saves it to NOD
        internal static ShopRouteRecord MaterializeShopRouteInDwg(
            Document doc,
            ShopRouteRecord route,
            bool placeAutoTag,
            bool updateBoqTable,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            bool resolveCrossings)
        {
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                EraseHandlesSafe(db, tr, new string[] { route.BlockHandle }, erasedIds);
                EraseHandlesSafe(db, tr, route.SpanHandles, erasedIds);
                EraseHandlesSafe(db, tr, route.FittingHandles, erasedIds);
                EraseHandlesSafe(db, tr, route.TagHandles, erasedIds);
                EraseHandlesSafe(db, tr, route.CrossingArcHandles, erasedIds);
                for (int i = 0; i < route.Boxes.Count; i++)
                    EraseHandlesSafe(db, tr, new string[] { route.Boxes[i].BlockHandle }, erasedIds);

                route.BlockHandle = "";
                route.SpanHandles.Clear();
                route.FittingHandles.Clear();
                route.TagHandles.Clear();
                route.CrossingArcHandles.Clear();
                route.Spans.Clear();

                bool isTray = string.Equals(route.Config.CarrierKind, "tray", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(route.Config.CarrierKind, "ladder", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(route.Config.CarrierKind, "trunking", StringComparison.OrdinalIgnoreCase);

                ShopDynamicNetworkState preState = GetOrLoadShopState(db);
                string carrierLayer = EnsureLayerSafe(db, tr, isTray ? ShopTrayLayer : ShopRouteLayer, (short)(isTray ? 5 : 30), "Continuous");
                int carrierColor = ResolveRouteColorIndex(preState, route, isTray, unitsPerM);
                if (!isTray && route.Config.CustomColorIndex <= 0)
                    route.Config.CustomColorIndex = carrierColor;
                double defaultBendM = GetEffectiveRouteBendM(route.Config, isTray);
                double bendUnits = defaultBendM * unitsPerM;

                // Do not fillet sharp corner vertices where a box sits so pipes terminate cleanly straight into the box walls
                HashSet<int> skipFilletVerts = BuildCornerBoxSkipSet(route, unitsPerM);

                // Ensure master filleted polyline temporarily to partition seamlessly across inserted boxes
                int tmpE90, tmpE45, tmpEOth;
                List<Point2d> eCenters;
                List<double> eAngles;
                Polyline masterPl = BuildFilletedRoutePolyline(
                    route.Vertices, route.SegmentBulges, bendUnits, carrierLayer, carrierColor, skipFilletVerts, route.Config.ElbowStyle,
                    out tmpE90, out tmpE45, out tmpEOth, out eCenters, out eAngles);

                double totalMasterDist = 0.0;
                try { totalMasterDist = masterPl.GetDistanceAtParameter(masterPl.EndParam); }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.MasterDist", ex); totalMasterDist = 0.0; }

                // Compute station along master polyline for every placed box & sort
                for (int i = 0; i < route.Boxes.Count; i++)
                {
                    ShopBoxNodeRecord b = route.Boxes[i];
                    if (totalMasterDist > 1e-4)
                    {
                        try
                        {
                            Point3d proj = masterPl.GetClosestPointTo(new Point3d(b.X, b.Y, 0.0), false);
                            double dist = masterPl.GetDistAtPoint(proj);
                            b.StationAlongRouteUnits = dist;
                            if (!string.Equals(b.BoxKind, "switch_box", StringComparison.OrdinalIgnoreCase))
                            {
                                b.X = proj.X;
                                b.Y = proj.Y;
                            }
                            if (string.Equals(b.BoxKind, "lamp_box", StringComparison.OrdinalIgnoreCase))
                            {
                                b.AngleRad = 0.0;
                            }
                            else if (!string.Equals(b.BoxKind, "switch_box", StringComparison.OrdinalIgnoreCase))
                            {
                                Vector3d der = masterPl.GetFirstDerivative(proj);
                                b.AngleRad = Math.Atan2(der.Y, der.X);
                            }
                        }
                        catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.BoxStation", ex); b.StationAlongRouteUnits = 0.0; }
                    }
                    BuildShopBoxSymbolEntityGroup(db, ms, tr, b, unitsPerM, route.RouteId, createdIds);
                }

                route.Boxes.Sort(delegate(ShopBoxNodeRecord a, ShopBoxNodeRecord b)
                {
                    return a.StationAlongRouteUnits.CompareTo(b.StationAlongRouteUnits);
                });

                // Build split parameter intervals around each box [0 .. station-halfW], [station+halfW .. next-halfW], ...
                List<double> spanStarts = new List<double>();
                List<double> spanEnds = new List<double>();
                List<string> spanStartKinds = new List<string>();
                List<string> spanEndKinds = new List<string>();

                double curStart = 0.0;
                string curStartKind = "panel_exit";
                for (int i = 0; i < route.Boxes.Count; i++)
                {
                    ShopBoxNodeRecord b = route.Boxes[i];
                    double halfBoxGap = Math.Max(0.06 * unitsPerM, b.WidthUnits * 0.5);
                    double beforeBox = Math.Max(curStart, b.StationAlongRouteUnits - halfBoxGap);
                    if (beforeBox - curStart > 1e-3 * unitsPerM)
                    {
                        spanStarts.Add(curStart);
                        spanEnds.Add(beforeBox);
                        spanStartKinds.Add(curStartKind);
                        spanEndKinds.Add(b.BoxKind);
                    }
                    curStart = Math.Min(totalMasterDist, b.StationAlongRouteUnits + halfBoxGap);
                    curStartKind = b.BoxKind;
                }
                if (totalMasterDist - curStart > 1e-3 * unitsPerM)
                {
                    spanStarts.Add(curStart);
                    spanEnds.Add(totalMasterDist);
                    spanStartKinds.Add(curStartKind);
                    spanEndKinds.Add("end");
                }

                List<Polyline> trayVisualPls = isTray ? new List<Polyline>() : null;
                List<Point2d> trayAllCoupPts = isTray ? new List<Point2d>() : null;
                List<double> trayAllCoupAngs = isTray ? new List<double>() : null;
                List<Point2d> trayAllClampPts = isTray ? new List<Point2d>() : null;
                List<double> trayAllClampAngs = isTray ? new List<double>() : null;

                for (int si = 0; si < spanStarts.Count; si++)
                {
                    double d0 = spanStarts[si];
                    double d1 = spanEnds[si];
                    Polyline segPl = ExtractSubPolylineByDistance(masterPl, d0, d1);
                    if (segPl == null || segPl.NumberOfVertices < 2) continue;

                    int spE90 = 0, spE45 = 0, spOth = 0;
                    for (int ei = 0; ei < eCenters.Count; ei++)
                    {
                        try
                        {
                            Point3d ep = masterPl.GetClosestPointTo(new Point3d(eCenters[ei].X, eCenters[ei].Y, 0.0), false);
                            double edist = masterPl.GetDistAtPoint(ep);
                            if (edist >= d0 - 1e-3 && edist <= d1 + 1e-3)
                            {
                                double ang = eAngles[ei];
                                if (Math.Abs(ang - 90.0) <= 12.0) spE90++;
                                else if (Math.Abs(ang - 45.0) <= 12.0) spE45++;
                                else spOth++;
                            }
                        }
                        catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ElbowCount", ex); }
                    }

                    ShopSpanSummary sSum;
                    List<Point2d> coupPts; List<double> coupAng;
                    List<Point2d> clampPts; List<double> clampAng;
                    EvaluateSpanGeometryAndMaterials(
                        segPl, route.Config, unitsPerM,
                        spanStartKinds[si], spanEndKinds[si],
                        spE90, spE45, spOth,
                        out sSum, out coupPts, out coupAng, out clampPts, out clampAng);
                    sSum.SpanIndex = si;

                    List<Point2d> adpPts = new List<Point2d>();
                    List<double> adpAng = new List<double>();
                    if (!string.Equals(route.Config.CarrierKind, "direct_cable", StringComparison.OrdinalIgnoreCase))
                    {
                        if (IsNodeRequiringAdapter(spanStartKinds[si]))
                        {
                            Point3d sp = segPl.StartPoint;
                            adpPts.Add(new Point2d(sp.X, sp.Y));
                            adpAng.Add(0.0);
                        }
                        if (IsNodeRequiringAdapter(spanEndKinds[si]))
                        {
                            Point3d ep = segPl.EndPoint;
                            adpPts.Add(new Point2d(ep.X, ep.Y));
                            adpAng.Add(0.0);
                        }
                    }

                    try
                    {
                        sSum.RenderedVertCount = segPl.NumberOfVertices;
                        sSum.RenderedStartPt = segPl.StartPoint.X.ToString("0.###", CultureInfo.InvariantCulture) + ":" + segPl.StartPoint.Y.ToString("0.###", CultureInfo.InvariantCulture);
                        sSum.RenderedEndPt = segPl.EndPoint.X.ToString("0.###", CultureInfo.InvariantCulture) + ":" + segPl.EndPoint.Y.ToString("0.###", CultureInfo.InvariantCulture);
                        sSum.RenderedGeomSig = ComputePolylineGeomSig(segPl);
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.SpanMeta", ex); }

                    if (isTray)
                    {
                        double visD0 = (si == 0 && route.VisualTrimStartU > 1e-3)
                            ? Math.Min(d1 - 0.02 * unitsPerM, d0 + route.VisualTrimStartU)
                            : d0;
                        if (visD0 > d0 + 1e-4 && d1 - visD0 > 0.02 * unitsPerM)
                        {
                            Polyline trimmedPl = ExtractSubPolylineByDistance(masterPl, visD0, d1);
                            segPl.Dispose();
                            segPl = trimmedPl;
                        }
                        if (segPl != null && segPl.NumberOfVertices >= 2)
                            trayVisualPls.Add(segPl);
                        else if (segPl != null)
                            segPl.Dispose();

                        if (coupPts != null)
                        {
                            for (int ci = 0; ci < coupPts.Count; ci++)
                            {
                                trayAllCoupPts.Add(coupPts[ci]);
                                trayAllCoupAngs.Add(ci < coupAng.Count ? coupAng[ci] : 0.0);
                            }
                        }
                        if (clampPts != null)
                        {
                            for (int hi = 0; hi < clampPts.Count; hi++)
                            {
                                trayAllClampPts.Add(clampPts[hi]);
                                trayAllClampAngs.Add(hi < clampAng.Count ? clampAng[hi] : 0.0);
                            }
                        }
                        route.Spans.Add(sSum);
                    }
                    else
                    {
                        // Render either intact span OR visually broken crossing sub-segments while preserving full BOQ length!
                        string firstVisualHandle = RenderSpanWithVisualBreaks(
                            db, ms, tr, masterPl, segPl, route, si, d0, d1,
                            false, carrierLayer, carrierColor, unitsPerM, createdIds);
                        sSum.SpanHandle = firstVisualHandle;
                        route.Spans.Add(sSum);

                        DrawShopFittingsForSpan(db, ms, tr, coupPts, coupAng, adpPts, adpAng, clampPts, clampAng, unitsPerM, route.RouteId, route.FittingHandles, createdIds);
                    }
                }

                if (isTray)
                {
                    string trayBlockHandle = BuildOrUpdateTrayBlockInDwg(
                        db, bt, ms, tr, route, trayVisualPls,
                        trayAllCoupPts, trayAllCoupAngs,
                        trayAllClampPts, trayAllClampAngs,
                        carrierLayer, carrierColor, unitsPerM, createdIds);
                    for (int ti = 0; ti < trayVisualPls.Count; ti++)
                        trayVisualPls[ti].Dispose();
                    if (!string.IsNullOrEmpty(trayBlockHandle))
                    {
                        for (int spi = 0; spi < route.Spans.Count; spi++)
                            route.Spans[spi].SpanHandle = trayBlockHandle;
                    }
                }

                masterPl.Dispose();
                RecomputeRouteTotals(route);

                if (placeAutoTag && route.Vertices.Count >= 2)
                {
                    CreateSmartTagForRoute(doc, db, ms, tr, route, unitsPerM, createdIds);
                }

                ShopDynamicNetworkState state = GetOrLoadShopState(db);
                int idx = -1;
                for (int i = 0; i < state.Routes.Count; i++)
                {
                    if (string.Equals(state.Routes[i].RouteId, route.RouteId, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
                if (idx >= 0) state.Routes[idx] = route;
                else state.Routes.Add(route);

                SaveShopStateToDwgNod(db, tr, state);
                tr.Commit();
            }

            if (resolveCrossings)
            {
                ResolveRouteCrossingsAndTrayJunctions(doc, route, createdIds, erasedIds);
            }

            if (updateBoqTable)
            {
                UpsertShopBoqTable(doc, createdIds, erasedIds, false);
            }

            return route;
        }

        internal static HashSet<int> BuildCornerBoxSkipSet(ShopRouteRecord route, double unitsPerM)
        {
            HashSet<int> skipFilletVerts = new HashSet<int>();
            if (route == null || route.Vertices == null || route.Boxes == null) return skipFilletVerts;
            for (int vi = 1; vi < route.Vertices.Count - 1; vi++)
            {
                Point2d vp = route.Vertices[vi];
                for (int bi = 0; bi < route.Boxes.Count; bi++)
                {
                    ShopBoxNodeRecord bx = route.Boxes[bi];
                    if (Math.Sqrt((bx.X - vp.X) * (bx.X - vp.X) + (bx.Y - vp.Y) * (bx.Y - vp.Y)) <= 0.16 * unitsPerM)
                    {
                        skipFilletVerts.Add(vi);
                        break;
                    }
                }
            }
            return skipFilletVerts;
        }

        private static Polyline ExtractSubPolylineByDistance(Polyline src, double d0, double d1)
        {
            Polyline sub = new Polyline();
            if (src == null || d1 - d0 <= 1e-6) return sub;
            try
            {
                double p0 = src.GetParameterAtDistance(d0);
                double p1 = src.GetParameterAtDistance(d1);
                Point3d pt0 = src.GetPointAtParameter(p0);
                Point3d pt1 = src.GetPointAtParameter(p1);
                int sSeg = Math.Max(0, (int)Math.Floor(p0));
                int eSeg = Math.Min(src.NumberOfVertices - 2, (int)Math.Floor(p1));
                int vIdx = 0;

                if (sSeg == eSeg)
                {
                    double fullSpan = 1.0;
                    double frac = Math.Max(0.0, Math.Min(1.0, (p1 - p0) / fullSpan));
                    double bulge = ScaleBulge(src.GetBulgeAt(sSeg), frac);
                    sub.AddVertexAt(vIdx++, new Point2d(pt0.X, pt0.Y), bulge, 0.0, 0.0);
                    sub.AddVertexAt(vIdx++, new Point2d(pt1.X, pt1.Y), 0.0, 0.0, 0.0);
                    return sub;
                }

                double firstFrac = Math.Max(0.0, Math.Min(1.0, (sSeg + 1) - p0));
                sub.AddVertexAt(vIdx++, new Point2d(pt0.X, pt0.Y), ScaleBulge(src.GetBulgeAt(sSeg), firstFrac), 0.0, 0.0);
                for (int k = sSeg + 1; k <= eSeg - 1; k++)
                {
                    sub.AddVertexAt(vIdx++, src.GetPoint2dAt(k), src.GetBulgeAt(k), 0.0, 0.0);
                }
                double lastFrac = Math.Max(0.0, Math.Min(1.0, p1 - eSeg));
                if (eSeg < src.NumberOfVertices)
                    sub.AddVertexAt(vIdx++, src.GetPoint2dAt(eSeg), ScaleBulge(src.GetBulgeAt(eSeg), lastFrac), 0.0, 0.0);
                sub.AddVertexAt(vIdx++, new Point2d(pt1.X, pt1.Y), 0.0, 0.0, 0.0);
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("ShopDrawing.ExtractSubPolyline", ex);
                Point3d a = src.GetPointAtDist(Math.Max(0.0, d0));
                Point3d b = src.GetPointAtDist(Math.Max(0.0, d1));
                sub = new Polyline();
                sub.AddVertexAt(0, new Point2d(a.X, a.Y), 0.0, 0.0, 0.0);
                sub.AddVertexAt(1, new Point2d(b.X, b.Y), 0.0, 0.0, 0.0);
            }
            return sub;
        }

        private static double ScaleBulge(double origBulge, double fraction)
        {
            if (Math.Abs(origBulge) < 1e-7) return 0.0;
            double totalAngle = 4.0 * Math.Atan(origBulge);
            return Math.Tan((totalAngle * fraction) * 0.25);
        }

        private static void DrawTraySideRails(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            Polyline centerPl,
            double widthUnits,
            string layer,
            string routeId,
            List<string> handleBag,
            List<ObjectId> createdIds)
        {
            DrawTraySideRails(db, ms, tr, centerPl, widthUnits, layer, 5, "tray", 1.0, routeId, handleBag, createdIds);
        }

        // Lightweight realistic Cable Tray / Ladder / Trunking vector renderer (outer rails + inner folded lip + capped rungs/ribs)
        private static void DrawTraySideRails(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            Polyline centerPl,
            double widthUnits,
            string layer,
            int carrierColor,
            string carrierKind,
            double unitsPerM,
            string routeId,
            List<string> handleBag,
            List<ObjectId> createdIds)
        {
            double halfW = widthUnits * 0.5;
            if (halfW <= 1e-4) return;
            int mainClr = ClampColor(carrierColor > 0 ? carrierColor : 5);
            int lipClr = mainClr == 5 ? 141 : mainClr;
            double flangeU = Math.Min(halfW * 0.22, Math.Max(0.008 * Math.Max(1e-6, unitsPerM), halfW * 0.12));

            // Outer side rails + inner C-channel lip
            double[] offsets = new double[] { -halfW, halfW, -(halfW - flangeU), (halfW - flangeU) };
            for (int oi = 0; oi < offsets.Length; oi++)
            {
                double off = offsets[oi];
                bool isOuter = oi < 2;
                try
                {
                    DBObjectCollection col = centerPl.GetOffsetCurves(off);
                    if (col == null) continue;
                    foreach (DBObject obj in col)
                    {
                        Entity ent = obj as Entity;
                        if (ent == null) continue;
                        ent.Layer = layer;
                        ent.ColorIndex = isOuter ? mainClr : lipClr;
                        try
                        {
                            ent.LineWeight = isOuter ? LineWeight.LineWeight035 : LineWeight.LineWeight015;
                        }
                        catch (Exception lwEx) { CadDiagnosticLog.Warn("ShopDrawing.TrayLw", lwEx); }
                        ms.AppendEntity(ent);
                        tr.AddNewlyCreatedDBObject(ent, true);
                        AttachShopXData(db, tr, ent, ShopRouteRegApp, routeId + (isOuter ? ":rail" : ":lip"));
                        handleBag.Add(ent.Handle.ToString());
                        if (createdIds != null) createdIds.Add(ent.ObjectId);
                    }
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.TrayOffset", ex); }
            }

            // Lightweight perpendicular rungs (Cable Ladder) or cross-stiffeners (Perforated Tray)
            string ck = (carrierKind ?? "tray").Trim().ToLowerInvariant();
            if (ck == "trunking") return;
            try
            {
                double totalLenU = centerPl.GetDistanceAtParameter(centerPl.EndParam);
                double safeUpm = Math.Max(1e-6, unitsPerM);
                double baseStepU = ck == "ladder"
                    ? Math.Max(0.28 * safeUpm, widthUnits * 1.25)
                    : Math.Max(0.45 * safeUpm, widthUnits * 1.80);
                double stepU = Math.Max(baseStepU, totalLenU / 40.0);
                double rungHalfU = ck == "ladder" ? Math.Max(1e-4, halfW - flangeU * 0.45) : Math.Max(1e-4, halfW * 0.68);
                int rungClr = ck == "ladder" ? mainClr : 9;
                if (totalLenU > stepU * 0.8)
                {
                    for (double d = stepU * 0.55; d <= totalLenU - stepU * 0.35; d += stepU)
                    {
                        Point3d pt = centerPl.GetPointAtDist(d);
                        Vector3d dv = centerPl.GetFirstDerivative(pt);
                        double vl = Math.Sqrt(dv.X * dv.X + dv.Y * dv.Y);
                        if (vl < 1e-6) continue;
                        double nx = -dv.Y / vl;
                        double ny = dv.X / vl;
                        Line rung = new Line(
                            new Point3d(pt.X - nx * rungHalfU, pt.Y - ny * rungHalfU, 0.0),
                            new Point3d(pt.X + nx * rungHalfU, pt.Y + ny * rungHalfU, 0.0));
                        rung.Layer = layer;
                        rung.ColorIndex = rungClr;
                        ms.AppendEntity(rung);
                        tr.AddNewlyCreatedDBObject(rung, true);
                        AttachShopXData(db, tr, rung, ShopRouteRegApp, routeId + ":rung");
                        handleBag.Add(rung.Handle.ToString());
                        if (createdIds != null) createdIds.Add(rung.ObjectId);
                    }
                }
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.TrayRungs", ex); }
        }

        // Renders an entire Cable Tray / Ladder / Trunking route as ONE selectable BlockReference
        private static string BuildOrUpdateTrayBlockInDwg(
            Database db,
            BlockTable bt,
            BlockTableRecord ms,
            Transaction tr,
            ShopRouteRecord route,
            List<Polyline> centerPls,
            List<Point2d> coupPts,
            List<double> coupAngs,
            List<Point2d> clampPts,
            List<double> clampAngs,
            string carrierLayer,
            int carrierColor,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            if (db == null || bt == null || ms == null || tr == null || route == null || route.Vertices.Count < 2)
                return "";

            double safeUpm = Math.Max(1e-6, unitsPerM);
            double widthU = Math.Max(0.05, route.Config.TrayWidthMm / 1000.0) * safeUpm;
            double halfW = widthU * 0.5;
            double flangeU = Math.Min(halfW * 0.22, Math.Max(0.008 * safeUpm, halfW * 0.12));
            int mainClr = ClampColor(carrierColor > 0 ? carrierColor : 5);
            int lipClr = mainClr == 5 ? 141 : mainClr;
            string ck = (route.Config.CarrierKind ?? "tray").Trim().ToLowerInvariant();

            double originX = route.Vertices[0].X;
            double originY = route.Vertices[0].Y;
            Matrix3d toLocal = Matrix3d.Displacement(new Vector3d(-originX, -originY, 0.0));

            string safeId = Regex.Replace(route.RouteId ?? "TRAY", @"[^A-Za-z0-9_]", "_");
            string blockName = "AIENG_SHOP_TRAY_" + safeId;
            ObjectId btrId;
            BlockTableRecord btr;
            if (bt.Has(blockName))
            {
                btrId = bt[blockName];
                btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForWrite);
                foreach (ObjectId oldId in btr)
                {
                    if (oldId.IsErased) continue;
                    Entity oldEnt = tr.GetObject(oldId, OpenMode.ForWrite, false) as Entity;
                    if (oldEnt != null && !oldEnt.IsErased)
                        oldEnt.Erase(true);
                }
            }
            else
            {
                bt.UpgradeOpen();
                btr = new BlockTableRecord();
                btr.Name = blockName;
                btrId = bt.Add(btr);
                tr.AddNewlyCreatedDBObject(btr, true);
            }

            double[] offsets = new double[] { -halfW, halfW, -(halfW - flangeU), (halfW - flangeU) };
            for (int pi = 0; pi < centerPls.Count; pi++)
            {
                Polyline cpl = centerPls[pi];
                if (cpl == null || cpl.NumberOfVertices < 2) continue;

                // 1. Clean outer C-rails & inner folded flange lips (no centerline pipe)
                for (int oi = 0; oi < offsets.Length; oi++)
                {
                    bool isOuter = oi < 2;
                    try
                    {
                        DBObjectCollection col = cpl.GetOffsetCurves(offsets[oi]);
                        if (col == null) continue;
                        foreach (DBObject obj in col)
                        {
                            Entity ent = obj as Entity;
                            if (ent == null) continue;
                            ent.TransformBy(toLocal);
                            ent.Layer = "0";
                            ent.ColorIndex = isOuter ? mainClr : lipClr;
                            try { ent.LineWeight = isOuter ? LineWeight.LineWeight035 : LineWeight.LineWeight015; }
                            catch (Exception lwEx) { CadDiagnosticLog.Warn("ShopDrawing.TrayBlockLw", lwEx); }
                            btr.AppendEntity(ent);
                            tr.AddNewlyCreatedDBObject(ent, true);
                        }
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.TrayBlockOffset", ex); }
                }

                // 2. Closed end-cap crossbars at open ends of each span
                try
                {
                    double lenU = cpl.GetDistanceAtParameter(cpl.EndParam);
                    foreach (double endD in new double[] { 0.0, lenU })
                    {
                        Point3d ep = cpl.GetPointAtDist(Math.Max(0.0, Math.Min(lenU, endD)));
                        Vector3d dv = cpl.GetFirstDerivative(ep);
                        double vl = Math.Sqrt(dv.X * dv.X + dv.Y * dv.Y);
                        if (vl > 1e-6)
                        {
                            double nx = -dv.Y / vl;
                            double ny = dv.X / vl;
                            Line cap = new Line(
                                new Point3d(ep.X - nx * halfW - originX, ep.Y - ny * halfW - originY, 0.0),
                                new Point3d(ep.X + nx * halfW - originX, ep.Y + ny * halfW - originY, 0.0));
                            cap.Layer = "0";
                            cap.ColorIndex = mainClr;
                            cap.LineWeight = LineWeight.LineWeight025;
                            btr.AppendEntity(cap);
                            tr.AddNewlyCreatedDBObject(cap, true);
                        }
                    }

                    // 3. Clean interior profile texture: Ladder rungs vs Perforated Tray staggered slots vs Trunking clean
                    if (ck == "ladder")
                    {
                        double stepU = Math.Max(Math.Max(0.28 * safeUpm, widthU * 1.15), lenU / 45.0);
                        double rungHalfU = Math.Max(1e-4, halfW - flangeU * 0.35);
                        if (lenU > stepU * 0.8)
                        {
                            for (double d = stepU * 0.55; d <= lenU - stepU * 0.35; d += stepU)
                            {
                                Point3d pt = cpl.GetPointAtDist(d);
                                Vector3d dv = cpl.GetFirstDerivative(pt);
                                double vl = Math.Sqrt(dv.X * dv.X + dv.Y * dv.Y);
                                if (vl < 1e-6) continue;
                                double nx = -dv.Y / vl;
                                double ny = dv.X / vl;
                                Line rung = new Line(
                                    new Point3d(pt.X - nx * rungHalfU - originX, pt.Y - ny * rungHalfU - originY, 0.0),
                                    new Point3d(pt.X + nx * rungHalfU - originX, pt.Y + ny * rungHalfU - originY, 0.0));
                                rung.Layer = "0";
                                rung.ColorIndex = mainClr;
                                rung.LineWeight = LineWeight.LineWeight020;
                                btr.AppendEntity(rung);
                                tr.AddNewlyCreatedDBObject(rung, true);
                            }
                        }
                    }
                    else if (ck == "tray")
                    {
                        double stepU = Math.Max(Math.Max(0.32 * safeUpm, widthU * 1.10), lenU / 50.0);
                        double innerMaxU = Math.Max(1e-4, halfW - flangeU * 1.25);
                        double slotSpan = innerMaxU * 0.42;
                        int parity = 0;
                        if (lenU > stepU * 0.8)
                        {
                            for (double d = stepU * 0.50; d <= lenU - stepU * 0.35; d += stepU)
                            {
                                Point3d pt = cpl.GetPointAtDist(d);
                                Vector3d dv = cpl.GetFirstDerivative(pt);
                                double vl = Math.Sqrt(dv.X * dv.X + dv.Y * dv.Y);
                                if (vl < 1e-6) continue;
                                double tx = dv.X / vl;
                                double ty = dv.Y / vl;
                                double nx = -ty;
                                double ny = tx;
                                // Staggered perforated oblong slot ticks inside tray bed
                                double[] latSign = (parity % 2 == 0) ? new double[] { -0.45, 0.45 } : new double[] { 0.0 };
                                parity++;
                                for (int li = 0; li < latSign.Length; li++)
                                {
                                    double cx = pt.X + nx * (innerMaxU * latSign[li]) - originX;
                                    double cy = pt.Y + ny * (innerMaxU * latSign[li]) - originY;
                                    Line slot = new Line(
                                        new Point3d(cx - tx * slotSpan * 0.45, cy - ty * slotSpan * 0.45, 0.0),
                                        new Point3d(cx + tx * slotSpan * 0.45, cy + ty * slotSpan * 0.45, 0.0));
                                    slot.Layer = "0";
                                    slot.ColorIndex = 9;
                                    btr.AppendEntity(slot);
                                    tr.AddNewlyCreatedDBObject(slot, true);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.TrayBlockInterior", ex); }
            }

            // 4. Crisp 3m splice-plate joint marks OUTSIDE rails (never cutting across the tray)
            double outEarU = Math.Max(0.025 * safeUpm, halfW * 0.22);
            if (coupPts != null)
            {
                for (int ci = 0; ci < coupPts.Count; ci++)
                {
                    Point2d p = coupPts[ci];
                    double a = ci < coupAngs.Count ? coupAngs[ci] : 0.0;
                    double nx = -Math.Sin(a);
                    double ny = Math.Cos(a);
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Line ear = new Line(
                            new Point3d(p.X + nx * halfW * side - originX, p.Y + ny * halfW * side - originY, 0.0),
                            new Point3d(p.X + nx * (halfW + outEarU) * side - originX, p.Y + ny * (halfW + outEarU) * side - originY, 0.0));
                        ear.Layer = "0";
                        ear.ColorIndex = 1;
                        btr.AppendEntity(ear);
                        tr.AddNewlyCreatedDBObject(ear, true);
                    }
                    if (ck == "trunking")
                    {
                        double seamHalf = Math.Max(1e-4, halfW - flangeU * 0.25);
                        Line seam = new Line(
                            new Point3d(p.X - nx * seamHalf - originX, p.Y - ny * seamHalf - originY, 0.0),
                            new Point3d(p.X + nx * seamHalf - originX, p.Y + ny * seamHalf - originY, 0.0));
                        seam.Layer = "0";
                        seam.ColorIndex = lipClr;
                        btr.AppendEntity(seam);
                        tr.AddNewlyCreatedDBObject(seam, true);
                    }
                }
            }

            // 5. Subtle Unistrut hanger wing brackets OUTSIDE rails (never slicing interior!)
            if (clampPts != null)
            {
                double hangerOut = Math.Max(0.030 * safeUpm, halfW * 0.28);
                for (int hi = 0; hi < clampPts.Count; hi++)
                {
                    Point2d p = clampPts[hi];
                    double a = hi < clampAngs.Count ? clampAngs[hi] : 0.0;
                    double nx = -Math.Sin(a);
                    double ny = Math.Cos(a);
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Line brk = new Line(
                            new Point3d(p.X + nx * halfW * side - originX, p.Y + ny * halfW * side - originY, 0.0),
                            new Point3d(p.X + nx * (halfW + hangerOut) * side - originX, p.Y + ny * (halfW + hangerOut) * side - originY, 0.0));
                        brk.Layer = "0";
                        brk.ColorIndex = 2;
                        btr.AppendEntity(brk);
                        tr.AddNewlyCreatedDBObject(brk, true);
                    }
                }
            }

            BlockReference br = new BlockReference(new Point3d(originX, originY, 0.0), btrId);
            br.Rotation = 0.0;
            br.Layer = carrierLayer;
            br.ColorIndex = mainClr;
            ms.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            if (createdIds != null) createdIds.Add(br.ObjectId);

            string hStr = br.Handle.ToString();
            route.BlockHandle = hStr;
            route.RenderedOriginX = originX;
            route.RenderedOriginY = originY;
            route.RenderedRotationRad = 0.0;
            route.SpanHandles.Add(hStr);

            AttachShopXData(db, tr, br, ShopRouteRegApp, SimpleJson.Serialize(new Dictionary<string, object>
            {
                { "route_id", route.RouteId },
                { "is_tray_block", true },
                { "panel", route.Config.PanelName },
                { "circuit", route.Config.CircuitName },
                { "tray_width_mm", route.Config.TrayWidthMm }
            }));
            return hStr;
        }

        private static void CreateSmartTagForRoute(
            Document doc,
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            ShopRouteRecord route,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            Point2d midPt = route.Vertices[0];
            if (route.Vertices.Count >= 2)
            {
                int midSeg = Math.Max(0, (route.Vertices.Count - 1) / 2);
                Point2d a = route.Vertices[midSeg];
                Point2d b = route.Vertices[Math.Min(route.Vertices.Count - 1, midSeg + 1)];
                midPt = new Point2d((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
            }

            // Pick a clean open label spot around midPt avoiding existing geometry/text
            double textH = Math.Max(0.10, 0.13) * unitsPerM;
            double offsetDist = Math.Max(0.9, 1.35) * unitsPerM;
            Point2d bestLabelPt = FindClearTagPoint(ms, tr, midPt, offsetDist, textH * 14.0, textH * 5.0);

            string tagText = string.Format(
                CultureInfo.InvariantCulture,
                "{0} / {1}\n{2}\n{3} | L={4:0.##}m (+V={5:0.##}m)",
                route.Config.PanelName,
                route.Config.CircuitName,
                route.Config.FormatConductorSummary(),
                route.Config.FormatCarrierSummary(),
                route.TotalHorizontalM,
                route.TotalVerticalDropM);

            string tagLayer = EnsureLayerSafe(db, tr, ShopTagLayer, 7, "Continuous");
            Dictionary<string, object> item = new Dictionary<string, object>
            {
                { "text", tagText },
                { "target", new double[] { midPt.X, midPt.Y } },
                { "label_pos", new double[] { bestLabelPt.X, bestLabelPt.Y } },
                { "height", textH },
                { "arrow_size", textH * 1.15 },
                { "color_index", 7 }
            };
            string warn;
            List<Entity> ents = CreateLeaderEntities(db, tr, item, tagLayer, 7, out warn);
            for (int i = 0; i < ents.Count; i++)
            {
                Entity e = ents[i];
                ms.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
                AttachShopXData(db, tr, e, ShopTagRegApp, route.RouteId);
                route.TagHandles.Add(e.Handle.ToString());
                if (createdIds != null) createdIds.Add(e.ObjectId);
            }
        }

        private static Point2d FindClearTagPoint(
            BlockTableRecord ms,
            Transaction tr,
            Point2d anchor,
            double radius,
            double boxW,
            double boxH)
        {
            List<Extents3d> existingExt = new List<Extents3d>();
            double searchR = radius * 3.5;
            int scanned = 0;
            foreach (ObjectId id in ms)
            {
                if (++scanned > 4000) break;
                Entity e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e == null || e.IsErased) continue;
                try
                {
                    Extents3d ex = e.GeometricExtents;
                    if (ex.MaxPoint.X < anchor.X - searchR || ex.MinPoint.X > anchor.X + searchR ||
                        ex.MaxPoint.Y < anchor.Y - searchR || ex.MinPoint.Y > anchor.Y + searchR)
                        continue;
                    if (e is DBText || e is MText || e is BlockReference || e is Table)
                        existingExt.Add(ex);
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.TagExtent", ex); }
            }

            double[] anglesDeg = new double[] { 45, 135, -45, -135, 65, 115, 25, 155 };
            double[] mults = new double[] { 1.0, 1.5, 2.2 };
            for (int m = 0; m < mults.Length; m++)
            {
                double r = radius * mults[m];
                for (int a = 0; a < anglesDeg.Length; a++)
                {
                    double rad = anglesDeg[a] * (Math.PI / 180.0);
                    double cx = anchor.X + r * Math.Cos(rad);
                    double cy = anchor.Y + r * Math.Sin(rad);
                    bool hits = false;
                    for (int k = 0; k < existingExt.Count; k++)
                    {
                        Extents3d b = existingExt[k];
                        if (!(cx + boxW * 0.5 < b.MinPoint.X || cx - boxW * 0.5 > b.MaxPoint.X ||
                              cy + boxH * 0.5 < b.MinPoint.Y || cy - boxH * 0.5 > b.MaxPoint.Y))
                        {
                            hits = true;
                            break;
                        }
                    }
                    if (!hits) return new Point2d(cx, cy);
                }
            }
            return new Point2d(anchor.X + radius * 0.85, anchor.Y + radius * 0.85);
        }

        // Inserts and aligns a box onto an existing route in the state and splits its spans automatically
        internal static bool TryInsertBoxOnExistingRoute(
            Document doc,
            Point2d clickPt,
            string boxKind,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            out string statusMsg)
        {
            statusMsg = "";
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);

            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            if (state.Routes.Count == 0)
            {
                statusMsg = "لا توجد مسارات شوب دروينج مسجلة بعد في اللوحة.";
                return false;
            }

            ShopRouteRecord bestRoute = null;
            double bestDist = double.MaxValue;
            Point2d bestProj = clickPt;
            double bestAngle = 0.0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                for (int ri = 0; ri < state.Routes.Count; ri++)
                {
                    ShopRouteRecord r = state.Routes[ri];
                    bool rIsTray = IsCarrierTrayOrLadder(r.Config.CarrierKind);
                    double bendU = GetEffectiveRouteBendM(r.Config, rIsTray) * unitsPerM;
                    int e90, e45, eO; List<Point2d> ec; List<double> ea;
                    using (Polyline tempPl = BuildFilletedRoutePolyline(r.Vertices, r.SegmentBulges, bendU, "0", 30, null, r.Config.ElbowStyle, out e90, out e45, out eO, out ec, out ea))
                    {
                        if (tempPl.NumberOfVertices < 2) continue;
                        Point3d p3 = tempPl.GetClosestPointTo(new Point3d(clickPt.X, clickPt.Y, 0.0), false);
                        double d = p3.DistanceTo(new Point3d(clickPt.X, clickPt.Y, 0.0));
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestRoute = r;
                            bestProj = new Point2d(p3.X, p3.Y);
                            try
                            {
                                Vector3d dv = tempPl.GetFirstDerivative(p3);
                                bestAngle = Math.Atan2(dv.Y, dv.X);
                            }
                            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ClosestAng", ex); bestAngle = 0.0; }
                        }
                    }
                }
                tr.Commit();
            }

            double maxSnapUnits = Math.Max(2.5 * unitsPerM, unitsPerM * 1.5);
            if (bestRoute == null || bestDist > maxSnapUnits)
            {
                statusMsg = "اضغط بالقرب من مسار ماسورة أو تراي شوب دروينج لتركيب العلبة عليه.";
                return false;
            }

            ShopBoxNodeRecord node = new ShopBoxNodeRecord();
            node.BoxId = Guid.NewGuid().ToString("N").Substring(0, 6);
            node.BoxKind = string.IsNullOrWhiteSpace(boxKind) ? "junction_box" : boxKind.Trim().ToLowerInvariant();
            node.BoxLabelAr = DefaultBoxLabelAr(node.BoxKind);
            node.X = bestProj.X;
            node.Y = bestProj.Y;
            node.AngleRad = node.BoxKind == "lamp_box" ? 0.0 : bestAngle;

            if (node.BoxKind == "switch_box")
            {
                Point2d wRecess, wFace, wNorm;
                double wAngle;
                if (ResolveNearestWallAlignment(db, clickPt, unitsPerM, 0.70, out wRecess, out wFace, out wAngle, out wNorm))
                {
                    node.X = wRecess.X;
                    node.Y = wRecess.Y;
                    node.AngleRad = wAngle;
                    AlignFloatingSwitchSymbolsToWall(db, wFace, wNorm, unitsPerM);
                }
            }
            else if (node.BoxKind == "lamp_box")
            {
                Point2d lampCen;
                if (TryFindNearestLuminaireVisualCenter(db, clickPt, 0.30 * unitsPerM, out lampCen))
                {
                    node.X = lampCen.X;
                    node.Y = lampCen.Y;
                }
            }
            node.VerticalDropM = ComputeVerticalDropForNodeM(bestRoute.Config, node.BoxKind);
            bestRoute.Boxes.Add(node);

            MaterializeShopRouteInDwg(doc, bestRoute, true, true, createdIds, erasedIds);
            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم تركيب {0} على {1}/{2} وقص الماسورة وإضافة أدابتور الدخول/الخروج وتحديث الحصر.",
                node.BoxLabelAr, bestRoute.Config.PanelName, bestRoute.Config.CircuitName);
            return true;
        }

        internal static bool TryInsertOrPlaceStandaloneShopBox(
            Document doc,
            Point2d clickPt,
            string boxKind,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            out string statusMsg)
        {
            statusMsg = "";
            if (doc == null || doc.Database == null)
            {
                statusMsg = "لا توجد لوحة أوتوكاد نشطة.";
                return false;
            }
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            string normKind = string.IsNullOrWhiteSpace(boxKind) ? "junction_box" : boxKind.Trim().ToLowerInvariant();
            ShopDynamicNetworkState state = GetOrLoadShopState(db);

            Point2d targetPt = clickPt;
            double targetAngle = 0.0;
            bool snappedToLampCenter = false;

            if (normKind == "lamp_box")
            {
                Point2d lampCen;
                if (TryFindNearestLuminaireVisualCenter(db, clickPt, 0.35 * unitsPerM, out lampCen))
                {
                    targetPt = lampCen;
                    snappedToLampCenter = true;
                }
            }
            else if (normKind == "switch_box" || normKind == "socket_box" || normKind == "ac_box")
            {
                Point2d wRecess, wFace, wNorm;
                double wAngle;
                if (ResolveNearestWallAlignment(db, clickPt, unitsPerM, 0.70, out wRecess, out wFace, out wAngle, out wNorm))
                {
                    if (normKind == "switch_box")
                    {
                        targetPt = wRecess;
                        targetAngle = wAngle;
                        AlignFloatingSwitchSymbolsToWall(db, wFace, wNorm, unitsPerM);
                    }
                    else
                    {
                        targetPt = new Point2d(wFace.X + wNorm.X * (0.04 * unitsPerM), wFace.Y + wNorm.Y * (0.04 * unitsPerM));
                        targetAngle = wAngle;
                    }
                }
            }

            // Attach onto an existing route only if within 0.50m (or <= 0.14m when lamp center is locked so lamps never pull sideways!)
            bool nearRoute = false;
            if (state.Routes.Count > 0)
            {
                double maxNearU = (snappedToLampCenter || normKind == "switch_box" ? 0.14 : 0.50) * unitsPerM;
                for (int ri = 0; ri < state.Routes.Count; ri++)
                {
                    ShopRouteRecord r = state.Routes[ri];
                    if (r.Vertices == null || r.Vertices.Count < 2) continue;
                    bool rIsTray = IsCarrierTrayOrLadder(r.Config.CarrierKind);
                    double bendU = GetEffectiveRouteBendM(r.Config, rIsTray) * unitsPerM;
                    int e90, e45, eO; List<Point2d> ec; List<double> ea;
                    using (Polyline tempPl = BuildFilletedRoutePolyline(r.Vertices, r.SegmentBulges, bendU, "0", 30, null, r.Config.ElbowStyle, out e90, out e45, out eO, out ec, out ea))
                    {
                        if (tempPl.NumberOfVertices < 2) continue;
                        Point3d p3 = tempPl.GetClosestPointTo(new Point3d(targetPt.X, targetPt.Y, 0.0), false);
                        if (p3.DistanceTo(new Point3d(targetPt.X, targetPt.Y, 0.0)) <= maxNearU)
                        {
                            nearRoute = true;
                            break;
                        }
                    }
                }
            }

            if (nearRoute && TryInsertBoxOnExistingRoute(doc, targetPt, normKind, createdIds, erasedIds, out statusMsg))
                return true;

            ShopBoxNodeRecord standalone = new ShopBoxNodeRecord();
            standalone.BoxId = Guid.NewGuid().ToString("N").Substring(0, 6);
            standalone.BoxKind = normKind;
            standalone.BoxLabelAr = DefaultBoxLabelAr(normKind);
            standalone.X = targetPt.X;
            standalone.Y = targetPt.Y;
            standalone.AngleRad = targetAngle;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                Entity boxEnt = BuildShopBoxSymbolEntityGroup(db, ms, tr, standalone, unitsPerM, "STANDALONE", createdIds);

                ShopDeviceRecord dev = new ShopDeviceRecord();
                dev.DeviceKind = normKind;
                dev.LabelAr = standalone.BoxLabelAr;
                dev.X = targetPt.X;
                dev.Y = targetPt.Y;
                dev.BlockHandle = boxEnt != null ? boxEnt.Handle.ToString() : "";
                dev.Count = 1;
                state.Devices.Add(dev);
                SaveShopStateToDwgNod(db, tr, state);
                tr.Commit();
            }

            UpsertShopBoqTable(doc, createdIds, erasedIds, false);
            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم وضع {0} عند النقطة المحددة وإضافتها لجدول الحصر.", standalone.BoxLabelAr);
            return true;
        }

        private static List<Point2d> ExtractEditableSpineFromSpanPolyline(Polyline spl, double unitsPerM)
        {
            List<double> dummyBulges;
            return ExtractEditableSpineFromSpanPolyline(spl, unitsPerM, out dummyBulges);
        }

        private static List<Point2d> ExtractEditableSpineFromSpanPolyline(Polyline spl, double unitsPerM, out List<double> outBulges)
        {
            List<Point2d> res = new List<Point2d>();
            outBulges = new List<double>();
            if (spl == null || spl.NumberOfVertices < 2) return res;
            int n = spl.NumberOfVertices;
            double maxFilletChord = 0.65 * Math.Max(1e-6, unitsPerM);

            res.Add(spl.GetPoint2dAt(0));
            outBulges.Add(spl.GetBulgeAt(0));
            for (int i = 1; i < n - 1; i++)
            {
                double b = spl.GetBulgeAt(i);
                if (Math.Abs(b) > 0.04 && i - 1 >= 0 && i + 2 < n && Math.Abs(spl.GetBulgeAt(i - 1)) <= 1e-4 && Math.Abs(spl.GetBulgeAt(i + 1)) <= 1e-4)
                {
                    Point2d pPrev = spl.GetPoint2dAt(i - 1);
                    Point2d t1 = spl.GetPoint2dAt(i);
                    Point2d t2 = spl.GetPoint2dAt(i + 1);
                    Point2d pNext = spl.GetPoint2dAt(i + 2);
                    if (t1.GetDistanceTo(t2) <= maxFilletChord)
                    {
                        double dx1 = t1.X - pPrev.X, dy1 = t1.Y - pPrev.Y;
                        double dx2 = pNext.X - t2.X, dy2 = pNext.Y - t2.Y;
                        double det = dx1 * dy2 - dy1 * dx2;
                        if (Math.Abs(det) > 1e-6)
                        {
                            double t = ((t2.X - t1.X) * dy2 - (t2.Y - t1.Y) * dx2) / det;
                            Point2d corner = new Point2d(t1.X + t * dx1, t1.Y + t * dy1);
                            if (corner.GetDistanceTo(t1) <= maxFilletChord && corner.GetDistanceTo(t2) <= maxFilletChord)
                            {
                                res.Add(corner);
                                outBulges.Add(0.0);
                                i++; // skip t2
                                continue;
                            }
                        }
                    }
                }
                Point2d pt = spl.GetPoint2dAt(i);
                if (res.Count == 0 || res[res.Count - 1].GetDistanceTo(pt) > 1e-3 * unitsPerM)
                {
                    res.Add(pt);
                    outBulges.Add(b);
                }
            }
            Point2d endPt = spl.GetPoint2dAt(n - 1);
            if (res.Count == 0 || res[res.Count - 1].GetDistanceTo(endPt) > 1e-3 * unitsPerM)
            {
                res.Add(endPt);
                outBulges.Add(0.0);
            }
            return res;
        }

        // Dynamic synchronization after MOVE / ROTATE / STRETCH / FILLET / ERASE on tagged boxes, routes, or devices
        internal static int SynchronizeDynamicShopNetwork(Document doc, List<ObjectId> createdIds, List<ObjectId> erasedIds)
        {
            return SynchronizeDynamicShopNetwork(doc, createdIds, erasedIds, true);
        }

        internal static int SynchronizeDynamicShopNetwork(Document doc, List<ObjectId> createdIds, List<ObjectId> erasedIds, bool updateBoqTable)
        {
            if (doc == null || doc.Database == null) return 0;
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            if (state.Routes.Count == 0 && state.Devices.Count == 0) return 0;

            List<ShopRouteRecord> dirtyRoutes = new List<ShopRouteRecord>();
            List<ShopRouteRecord> deletedRoutes = new List<ShopRouteRecord>();
            bool stateMutated = false;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                for (int ri = state.Routes.Count - 1; ri >= 0; ri--)
                {
                    ShopRouteRecord r = state.Routes[ri];
                    bool routeDirty = false;

                    // Sync moved / rotated single-Block Cable Tray back into route.Vertices
                    if (IsCarrierTrayOrLadder(r.Config.CarrierKind) && !string.IsNullOrEmpty(r.BlockHandle))
                    {
                        long thv;
                        ObjectId toid;
                        if (long.TryParse(r.BlockHandle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out thv) &&
                            db.TryGetObjectId(new Handle(thv), out toid) && !toid.IsNull && !toid.IsErased)
                        {
                            BlockReference trayBr = tr.GetObject(toid, OpenMode.ForRead, false) as BlockReference;
                            if (trayBr != null && !trayBr.IsErased)
                            {
                                double dRot = trayBr.Rotation - r.RenderedRotationRad;
                                while (dRot > Math.PI) dRot -= 2.0 * Math.PI;
                                while (dRot < -Math.PI) dRot += 2.0 * Math.PI;
                                if (Math.Abs(trayBr.Position.X - r.RenderedOriginX) > 1e-3 ||
                                    Math.Abs(trayBr.Position.Y - r.RenderedOriginY) > 1e-3 ||
                                    Math.Abs(dRot) > 1e-4)
                                {
                                    double cosR = Math.Cos(dRot);
                                    double sinR = Math.Sin(dRot);
                                    for (int vi = 0; vi < r.Vertices.Count; vi++)
                                    {
                                        double lx = r.Vertices[vi].X - r.RenderedOriginX;
                                        double ly = r.Vertices[vi].Y - r.RenderedOriginY;
                                        r.Vertices[vi] = new Point2d(
                                            trayBr.Position.X + lx * cosR - ly * sinR,
                                            trayBr.Position.Y + lx * sinR + ly * cosR);
                                    }
                                    for (int bi = 0; bi < r.Boxes.Count; bi++)
                                    {
                                        double lx = r.Boxes[bi].X - r.RenderedOriginX;
                                        double ly = r.Boxes[bi].Y - r.RenderedOriginY;
                                        r.Boxes[bi].X = trayBr.Position.X + lx * cosR - ly * sinR;
                                        r.Boxes[bi].Y = trayBr.Position.Y + lx * sinR + ly * cosR;
                                        r.Boxes[bi].AngleRad += dRot;
                                    }
                                    routeDirty = true;
                                }
                            }
                        }
                    }

                    // Detect if all conduit spans were erased by user
                    if (r.SpanHandles != null && r.SpanHandles.Count > 0)
                    {
                        int aliveSpans = 0;
                        for (int si = 0; si < r.SpanHandles.Count; si++)
                        {
                            long shv;
                            if (!long.TryParse(r.SpanHandles[si], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out shv)) continue;
                            ObjectId soid;
                            if (!db.TryGetObjectId(new Handle(shv), out soid) || soid.IsNull || soid.IsErased) continue;
                            Entity se = tr.GetObject(soid, OpenMode.ForRead, false) as Entity;
                            if (se != null && !se.IsErased) aliveSpans++;
                        }
                        if (aliveSpans == 0)
                        {
                            deletedRoutes.Add(r);
                            state.Routes.RemoveAt(ri);
                            stateMutated = true;
                            continue;
                        }
                    }

                    for (int bi = r.Boxes.Count - 1; bi >= 0; bi--)
                    {
                        ShopBoxNodeRecord b = r.Boxes[bi];
                        long hv;
                        if (!long.TryParse(b.BlockHandle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hv)) continue;
                        ObjectId oid;
                        if (!db.TryGetObjectId(new Handle(hv), out oid) || oid.IsNull || oid.IsErased)
                        {
                            r.Boxes.RemoveAt(bi);
                            routeDirty = true;
                            continue;
                        }
                        BlockReference br = tr.GetObject(oid, OpenMode.ForRead, false) as BlockReference;
                        if (br == null || br.IsErased)
                        {
                            r.Boxes.RemoveAt(bi);
                            routeDirty = true;
                            continue;
                        }
                        if (Math.Abs(br.Position.X - b.X) > 1e-3 || Math.Abs(br.Position.Y - b.Y) > 1e-3)
                        {
                            b.X = br.Position.X;
                            b.Y = br.Position.Y;
                            routeDirty = true;
                        }
                    }

                    // Sync manual AutoCAD Stretch / Add-Vertex grip edits on ANY conduit span (1 or many spans) back into route.Vertices
                    if (!routeDirty && r.Spans != null && r.Spans.Count >= 1)
                    {
                        bool anySpanChanged = false;
                        for (int spi = 0; spi < r.Spans.Count; spi++)
                        {
                            ShopSpanSummary spSum = r.Spans[spi];
                            long shv;
                            ObjectId spOid;
                            if (spSum.RenderedVertCount < 2 || string.IsNullOrEmpty(spSum.SpanHandle)) continue;
                            if (!long.TryParse(spSum.SpanHandle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out shv)) continue;
                            if (!db.TryGetObjectId(new Handle(shv), out spOid) || spOid.IsNull || spOid.IsErased) continue;
                            Polyline spl = tr.GetObject(spOid, OpenMode.ForRead, false) as Polyline;
                            if (spl == null || spl.IsErased || spl.NumberOfVertices < 2) continue;
                            string curStart = spl.StartPoint.X.ToString("0.###", CultureInfo.InvariantCulture) + ":" + spl.StartPoint.Y.ToString("0.###", CultureInfo.InvariantCulture);
                            string curEnd = spl.EndPoint.X.ToString("0.###", CultureInfo.InvariantCulture) + ":" + spl.EndPoint.Y.ToString("0.###", CultureInfo.InvariantCulture);
                            string curSig = ComputePolylineGeomSig(spl);
                            if (spl.NumberOfVertices != spSum.RenderedVertCount ||
                                (!string.IsNullOrEmpty(spSum.RenderedGeomSig) && curSig != spSum.RenderedGeomSig) ||
                                (!string.IsNullOrEmpty(spSum.RenderedStartPt) && curStart != spSum.RenderedStartPt) ||
                                (!string.IsNullOrEmpty(spSum.RenderedEndPt) && curEnd != spSum.RenderedEndPt))
                            {
                                anySpanChanged = true;
                                break;
                            }
                        }

                        if (anySpanChanged)
                        {
                            if (r.Spans.Count == 1)
                            {
                                long shv; ObjectId spOid;
                                if (long.TryParse(r.Spans[0].SpanHandle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out shv) &&
                                    db.TryGetObjectId(new Handle(shv), out spOid) && !spOid.IsNull && !spOid.IsErased)
                                {
                                    Polyline spl = tr.GetObject(spOid, OpenMode.ForRead, false) as Polyline;
                                    List<double> editedBulges = null;
                                    List<Point2d> edited = spl != null ? ExtractEditableSpineFromSpanPolyline(spl, unitsPerM, out editedBulges) : null;
                                    if (edited != null && edited.Count >= 2)
                                    {
                                        r.Vertices = edited;
                                        r.SegmentBulges = editedBulges ?? new List<double>();
                                        routeDirty = true;
                                    }
                                }
                            }
                            else
                            {
                                List<Point2d> rebuilt = new List<Point2d>();
                                List<double> rebuiltBulges = new List<double>();
                                for (int spi = 0; spi < r.Spans.Count; spi++)
                                {
                                    long shv; ObjectId spOid;
                                    if (long.TryParse(r.Spans[spi].SpanHandle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out shv) &&
                                        db.TryGetObjectId(new Handle(shv), out spOid) && !spOid.IsNull && !spOid.IsErased)
                                    {
                                        Polyline spl = tr.GetObject(spOid, OpenMode.ForRead, false) as Polyline;
                                        List<double> segBulges = null;
                                        List<Point2d> segVerts = spl != null ? ExtractEditableSpineFromSpanPolyline(spl, unitsPerM, out segBulges) : null;
                                        if (segVerts != null)
                                        {
                                            for (int vi = 0; vi < segVerts.Count; vi++)
                                            {
                                                double vb = (segBulges != null && vi < segBulges.Count) ? segBulges[vi] : 0.0;
                                                if (rebuilt.Count == 0 || rebuilt[rebuilt.Count - 1].GetDistanceTo(segVerts[vi]) > 0.05 * unitsPerM)
                                                {
                                                    rebuilt.Add(segVerts[vi]);
                                                    rebuiltBulges.Add(vb);
                                                }
                                            }
                                        }
                                    }
                                    if (spi < r.Boxes.Count)
                                    {
                                        Point2d bxPt = new Point2d(r.Boxes[spi].X, r.Boxes[spi].Y);
                                        if (rebuilt.Count == 0 || rebuilt[rebuilt.Count - 1].GetDistanceTo(bxPt) > 0.02 * unitsPerM)
                                        {
                                            rebuilt.Add(bxPt);
                                            rebuiltBulges.Add(0.0);
                                        }
                                    }
                                }
                                if (rebuilt.Count >= 2)
                                {
                                    r.Vertices = rebuilt;
                                    r.SegmentBulges = rebuiltBulges;
                                    routeDirty = true;
                                }
                            }
                        }
                    }

                    if (routeDirty)
                    {
                        r.VisualBreakIntervalsM.Clear();
                        dirtyRoutes.Add(r);
                        stateMutated = true;
                    }
                }

                for (int di = state.Devices.Count - 1; di >= 0; di--)
                {
                    ShopDeviceRecord dev = state.Devices[di];
                    long dhv;
                    if (!long.TryParse(dev.BlockHandle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out dhv)) continue;
                    ObjectId doid;
                    if (!db.TryGetObjectId(new Handle(dhv), out doid) || doid.IsNull || doid.IsErased)
                    {
                        state.Devices.RemoveAt(di);
                        stateMutated = true;
                        continue;
                    }
                    BlockReference dbr = tr.GetObject(doid, OpenMode.ForRead, false) as BlockReference;
                    if (dbr == null || dbr.IsErased)
                    {
                        state.Devices.RemoveAt(di);
                        stateMutated = true;
                        continue;
                    }
                    dev.X = dbr.Position.X;
                    dev.Y = dbr.Position.Y;
                }

                for (int dri = 0; dri < deletedRoutes.Count; dri++)
                {
                    ShopRouteRecord dr = deletedRoutes[dri];
                    EraseHandlesSafe(db, tr, new string[] { dr.BlockHandle }, erasedIds);
                    EraseHandlesSafe(db, tr, dr.FittingHandles, erasedIds);
                    EraseHandlesSafe(db, tr, dr.TagHandles, erasedIds);
                    for (int bi = 0; bi < dr.Boxes.Count; bi++)
                        EraseHandlesSafe(db, tr, new string[] { dr.Boxes[bi].BlockHandle }, erasedIds);
                }

                // Clean up manually erased Tray Fittings OR orphaned T/L fittings touching a deleted tray route
                if (state.TrayFittings != null)
                {
                    for (int fi = state.TrayFittings.Count - 1; fi >= 0; fi--)
                    {
                        ShopTrayFittingRecord tf = state.TrayFittings[fi];
                        if (tf == null) { state.TrayFittings.RemoveAt(fi); stateMutated = true; continue; }
                        bool anyAlive = false;
                        for (int hi = 0; hi < tf.EntityHandles.Count; hi++)
                        {
                            long fhv;
                            ObjectId foid;
                            if (!long.TryParse(tf.EntityHandles[hi], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out fhv)) continue;
                            if (!db.TryGetObjectId(new Handle(fhv), out foid) || foid.IsNull || foid.IsErased) continue;
                            Entity fe = tr.GetObject(foid, OpenMode.ForRead, false) as Entity;
                            if (fe != null && !fe.IsErased) { anyAlive = true; break; }
                        }
                        bool removeOrphan = tf.EntityHandles.Count > 0 && !anyAlive;
                        if (!removeOrphan && deletedRoutes.Count > 0)
                        {
                            Point2d fPt = new Point2d(tf.X, tf.Y);
                            bool touchedDeleted = false;
                            for (int dri = 0; dri < deletedRoutes.Count; dri++)
                            {
                                if (IsCarrierTrayOrLadder(deletedRoutes[dri].Config.CarrierKind) &&
                                    PointDistanceToPolylineVertices(fPt, deletedRoutes[dri].Vertices) <= 0.45 * unitsPerM)
                                {
                                    touchedDeleted = true;
                                    break;
                                }
                            }
                            if (touchedDeleted)
                            {
                                int aliveNear = 0;
                                for (int ri = 0; ri < state.Routes.Count; ri++)
                                {
                                    if (IsCarrierTrayOrLadder(state.Routes[ri].Config.CarrierKind) &&
                                        PointDistanceToPolylineVertices(fPt, state.Routes[ri].Vertices) <= 0.45 * unitsPerM)
                                        aliveNear++;
                                }
                                string fk = (tf.FittingKind ?? "").ToLowerInvariant();
                                int minNeeded = (fk.StartsWith("vertical") || fk == "reducer") ? 1 : 2;
                                if (aliveNear < minNeeded)
                                    removeOrphan = true;
                            }
                        }
                        if (removeOrphan)
                        {
                            EraseHandlesSafe(db, tr, tf.EntityHandles, erasedIds);
                            state.TrayFittings.RemoveAt(fi);
                            stateMutated = true;
                        }
                    }
                }

                if (deletedRoutes.Count > 0 || stateMutated)
                {
                    SaveShopStateToDwgNod(db, tr, state);
                }
                tr.Commit();
            }

            for (int i = 0; i < dirtyRoutes.Count; i++)
            {
                MaterializeShopRouteInDwg(doc, dirtyRoutes[i], true, false, createdIds, erasedIds, false);
            }
            if (dirtyRoutes.Count > 0 || deletedRoutes.Count > 0)
            {
                RecomputeAllShopCrossingsGlobally(doc, createdIds, erasedIds);
            }
            if (updateBoqTable && (dirtyRoutes.Count > 0 || deletedRoutes.Count > 0 || stateMutated))
            {
                UpsertShopBoqTable(doc, createdIds, erasedIds, false);
            }
            return dirtyRoutes.Count + deletedRoutes.Count;
        }

        private sealed class CachedMainExtentsEntry
        {
            public long NonAiVersion;
            public bool HasExt;
            public Extents3d Ext;
        }

        private static readonly Dictionary<IntPtr, CachedMainExtentsEntry> s_mainExtCacheByDb =
            new Dictionary<IntPtr, CachedMainExtentsEntry>();

        // Builds cumulative per-route + purchase-summary BOQ sheets and renders in AutoCAD (cached per DB mutation version)
        private static Extents3d? ComputeShopMainDrawingExtents(BlockTableRecord ms, Transaction tr)
        {
            Database db = ms != null ? ms.Database : null;
            long nonAiVer = db != null ? GetShopNonAiDbVersion(db) : 0L;
            if (db != null && db.UnmanagedObject != IntPtr.Zero)
            {
                lock (s_lastCoordLock)
                {
                    CachedMainExtentsEntry cached;
                    if (s_mainExtCacheByDb.TryGetValue(db.UnmanagedObject, out cached) && cached != null && cached.NonAiVersion == nonAiVer)
                        return cached.HasExt ? (Extents3d?)cached.Ext : null;
                }
            }

            Extents3d? mainExt = null;
            int scanned = 0;
            foreach (ObjectId id in ms)
            {
                if (++scanned > 40000) break;
                if (id.IsErased) continue;
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (IsAiAnnotationLayer(ent.Layer)) continue;
                try
                {
                    Extents3d ex = ent.GeometricExtents;
                    if (!IsFiniteBounds(ex)) continue;
                    if (!mainExt.HasValue) mainExt = ex;
                    else
                    {
                        Extents3d m = mainExt.Value;
                        m.AddExtents(ex);
                        mainExt = m;
                    }
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.TagExtent", ex); }
            }

            if (db != null && db.UnmanagedObject != IntPtr.Zero)
            {
                lock (s_lastCoordLock)
                {
                    s_mainExtCacheByDb[db.UnmanagedObject] = new CachedMainExtentsEntry
                    {
                        NonAiVersion = nonAiVer,
                        HasExt = mainExt.HasValue,
                        Ext = mainExt.HasValue ? mainExt.Value : new Extents3d()
                    };
                }
            }
            return mainExt;
        }

        internal static Dictionary<string, object> UpsertShopBoqTable(
            Document doc,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            bool exportExcel)
        {
            Database db = doc.Database;
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            List<ExcelSheetData> sheets = BuildShopBoqSheets(state, db);

            Extents3d? tableExt = null;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                Extents3d? mainExt = ComputeShopMainDrawingExtents(ms, tr);

                // Stack Sheet 1 (Per-Route) then Sheet 2 (Purchase Summary) on ShopBoqLayer cleanly
                tableExt = RenderStyledScheduleTable(
                    doc, db, ms, tr, sheets[0], ShopBoqLayer,
                    true, "outside_right", null, null, mainExt, createdIds, erasedIds);

                RenderStyledScheduleTable(
                    doc, db, ms, tr, sheets[1], ShopBoqLayer,
                    false, "outside_right", null, null, mainExt, createdIds, erasedIds);

                db.UpdateExt(false);
                tr.Commit();
            }

            lock (s_lastCoordLock)
            {
                s_lastBoqTableByDb[db.UnmanagedObject] = sheets[1];
                s_lastGeneratedTableKindByDb[db.UnmanagedObject] = "boq";
            }

            string xlsxPath = "";
            if (exportExcel)
            {
                string dir = Path.GetDirectoryName(!string.IsNullOrWhiteSpace(doc.Name) && File.Exists(doc.Name) ? doc.Name : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
                string safeName = "ShopDrawing_BOQ_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".xlsx";
                xlsxPath = ExcelTableInterop.WriteWorkbook(Path.Combine(dir, safeName), sheets);
            }

            TryRefreshLiveManpowerIfActive(doc, createdIds, erasedIds);

            return new Dictionary<string, object>
            {
                { "routes_count", state.Routes.Count },
                { "devices_count", state.Devices.Count },
                { "summary_rows", sheets[1].Rows.Count },
                { "table_layer", ShopBoqLayer },
                { "excel_path", xlsxPath },
                { "table_drawn", tableExt.HasValue }
            };
        }

        internal static List<ExcelSheetData> BuildShopBoqSheets(ShopDynamicNetworkState state)
        {
            return BuildShopBoqSheets(state, null);
        }

        internal static List<ExcelSheetData> BuildShopBoqSheets(ShopDynamicNetworkState state, Database db)
        {
            if (state == null) state = new ShopDynamicNetworkState();
            ExcelSheetData routesSheet = new ExcelSheetData();
            routesSheet.Title = "حصر مسارات الشوب دروينج الكهربائي (تفصيل اللينيات)";
            routesSheet.SheetName = "Routes Detail";
            routesSheet.Headers = new List<string>
            {
                "اللوحة / اللينيا",
                "المسار والمقاس",
                "الأسلاك / الكابل",
                "طول أفقي (م)",
                "صاعد/نازل (م)",
                "فليكسبل (م)",
                "طول سلك/كابل (م)",
                "امتلاء الماسورة %",
                "أعواد قياسية",
                "جلب",
                "أكواع",
                "أدابتور علب",
                "شدادات",
                "العلب"
            };

            Dictionary<string, double> qtyByMaterialKey = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> unitByMaterialKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> catByMaterialKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (int ri = 0; ri < state.Routes.Count; ri++)
            {
                ShopRouteRecord r = state.Routes[ri];
                RecomputeRouteTotals(r);

                string fillLabel = string.Equals(r.Config.CarrierKind, "conduit", StringComparison.OrdinalIgnoreCase) &&
                                   !string.Equals(r.Config.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase)
                    ? string.Format(CultureInfo.InvariantCulture, "{0:0.0}% ({1})",
                        r.ConduitFillPercent, r.ConduitFillCompliant ? "OK" : "OVER")
                    : "-";

                routesSheet.Rows.Add(new List<string>
                {
                    r.Config.PanelName + " / " + r.Config.CircuitName,
                    r.Config.FormatCarrierSummary(),
                    r.Config.FormatConductorSummary(),
                    r.TotalHorizontalM.ToString("0.00", CultureInfo.InvariantCulture),
                    r.TotalVerticalDropM.ToString("0.00", CultureInfo.InvariantCulture),
                    r.FlexibleConduitM.ToString("0.00", CultureInfo.InvariantCulture),
                    string.Equals(r.Config.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase)
                        ? "0.00"
                        : r.TotalConductorRunM.ToString("0.00", CultureInfo.InvariantCulture),
                    fillLabel,
                    r.TotalSticksWithOffcutReuse.ToString(CultureInfo.InvariantCulture) + " (خام " + r.TotalSticksRaw + ")",
                    r.TotalCouplings.ToString(CultureInfo.InvariantCulture),
                    r.TotalElbows.ToString(CultureInfo.InvariantCulture),
                    r.TotalBoxAdapters.ToString(CultureInfo.InvariantCulture),
                    r.TotalClamps.ToString(CultureInfo.InvariantCulture),
                    r.Boxes.Count.ToString(CultureInfo.InvariantCulture)
                });

                string carrierDesc = r.Config.FormatCarrierSummary();
                bool isDirect = string.Equals(r.Config.CarrierKind, "direct_cable", StringComparison.OrdinalIgnoreCase);
                bool isFlexRoute = string.Equals(r.Config.CarrierKind, "conduit", StringComparison.OrdinalIgnoreCase) &&
                                   string.Equals(r.Config.ConduitType, "Flexible", StringComparison.OrdinalIgnoreCase);
                if (!isDirect)
                {
                    if (isFlexRoute)
                    {
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            string.Format(CultureInfo.InvariantCulture, "ماسورة فليكسبل {0:0}mm", r.Config.ConduitDiameterMm),
                            r.TotalHorizontalM + r.TotalVerticalDropM, "م.ط", "مواسير فليكسبل");
                    }
                    else
                    {
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            "أعواد/أطوال: " + carrierDesc, r.TotalSticksWithOffcutReuse, "عود", "مواسير صلبة وحوامل");
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            "الطول الصافي المنفذ: " + carrierDesc, r.TotalHorizontalM, "م.ط", "مواسير صلبة وحوامل");
                    }

                    if (!isFlexRoute && r.FlexibleConduitM > 1e-3)
                    {
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            string.Format(CultureInfo.InvariantCulture, "ماسورة فليكسبل {0:0}mm (توصيل كشافات/معدات)", r.Config.FlexibleDiameterMm),
                            r.FlexibleConduitM, "م.ط", "مواسير فليكسبل");
                    }
                    if (r.FlexibleAdapters > 0)
                    {
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            string.Format(CultureInfo.InvariantCulture, "كونيكتور/أدابتور فليكسبل {0:0}mm", r.Config.FlexibleDiameterMm),
                            r.FlexibleAdapters, "حبة", "إكسسوارات");
                    }
                    if (r.TotalCouplings > 0)
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            "جلبة وصل (Coupling): " + carrierDesc, r.TotalCouplings, "حبة", "إكسسوارات");
                    if (r.TotalElbows > 0)
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            "كوع دوران (Elbow): " + carrierDesc, r.TotalElbows, "حبة", "إكسسوارات");
                    if (r.TotalBoxAdapters > 0)
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            "كونيكتور/أدابتور علب: " + carrierDesc, r.TotalBoxAdapters, "حبة", "إكسسوارات");
                    if (r.TotalClamps > 0)
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            "شداد/قفيز تثبيت (Clamp/Hanger): " + carrierDesc, r.TotalClamps, "حبة", "تثبيت");
                }

                if (r.ThreadedRodPiecesCount > 0 && r.ThreadedRodTotalM > 1e-3)
                {
                    string rodSz = string.IsNullOrWhiteSpace(r.Config.ThreadedRodSize) ? "M10" : r.Config.ThreadedRodSize.Trim().ToUpperInvariant();
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "تيش مقلوظ " + rodSz + " (أطوال تعليق " + r.ThreadedRodPiecesCount + " قطعة)",
                        r.ThreadedRodTotalM, "م.ط", "خردوات وتثبيت (تيشات وفيشر ويونسترات)");
                }
                if (r.FischerAnchorsCount > 0)
                {
                    string anchorLbl = r.ThreadedRodPiecesCount > 0
                        ? ("فيشر / أنكور معدني سقف " + (string.IsNullOrWhiteSpace(r.Config.ThreadedRodSize) ? "M10" : r.Config.ThreadedRodSize.Trim().ToUpperInvariant()))
                        : "فيشر ومسمار تثبيت 8mm للشدادات";
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        anchorLbl, r.FischerAnchorsCount, "حبة", "خردوات وتثبيت (تيشات وفيشر ويونسترات)");
                }
                if (r.UnistrutChannelTotalM > 1e-3)
                {
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "كمرة حاملة يونسترات C-Channel 41x41mm",
                        r.UnistrutChannelTotalM, "م.ط", "خردوات وتثبيت (تيشات وفيشر ويونسترات)");
                }
                if (r.NutsAndWashersSetsCount > 0)
                {
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "صامولة + وردة تثبيت تيش (" + (string.IsNullOrWhiteSpace(r.Config.ThreadedRodSize) ? "M10" : r.Config.ThreadedRodSize.Trim().ToUpperInvariant()) + ")",
                        r.NutsAndWashersSetsCount, "حبة", "خردوات وتثبيت (تيشات وفيشر ويونسترات)");
                }
                if (r.VerticalTrayRunM > 1e-3)
                {
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "صاعد/نازل رأسي للحامل: " + carrierDesc,
                        r.VerticalTrayRunM, "م.ط", "مواسير صلبة وحوامل");
                }

                for (int bi = 0; bi < r.Boxes.Count; bi++)
                {
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        r.Boxes[bi].BoxLabelAr, 1, "حبة", "علب وبواطات وترييح");
                }

                if (string.Equals(r.Config.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase))
                {
                    // Conduit-first stage: wires will be assigned in pass 2 without recomputing conduit sticks
                }
                else if (string.Equals(r.Config.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase))
                {
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "كابل: " + r.Config.FormatConductorSummary(), r.TotalConductorRunM, "م.ط", "كابلات");
                }
                else
                {
                    for (int wi = 0; wi < r.Config.Wires.Count; wi++)
                    {
                        ShopWireSpec w = r.Config.Wires[wi];
                        if (w.Count <= 0) continue;
                        string key = string.Format(CultureInfo.InvariantCulture, "سلك {0} ({1}) {2:0.##}mm2 {3}",
                            w.LabelAr, w.ColorName, w.SizeMm2, w.Insulation);
                        AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                            key, r.TotalConductorRunM * w.Count, "م.ط", "أسلاك");
                    }
                }
            }

            // Underground / Buried trench takeoff (deduplicated per shared BankId so parallel conduits share 1 trench)
            HashSet<string> talliedTrenchGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int ri = 0; ri < state.Routes.Count; ri++)
            {
                ShopRouteRecord r = state.Routes[ri];
                if (r == null || !r.IsBuried || r.TrenchLengthM <= 0.05) continue;
                string grp = !string.IsNullOrEmpty(r.BankId) ? ("BANK:" + r.BankId) : ("ROUTE:" + r.RouteId);
                if (!talliedTrenchGroups.Add(grp)) continue;

                string depthCm = Math.Round(r.Config.TrenchDepthM * 100.0).ToString("0", CultureInfo.InvariantCulture);
                string widthCm = Math.Round(r.Config.TrenchWidthM * 100.0).ToString("0", CultureInfo.InvariantCulture);
                string botCm = Math.Round(r.Config.SandBottomThicknessM * 100.0).ToString("0", CultureInfo.InvariantCulture);
                string topCm = Math.Round(r.Config.SandTopThicknessM * 100.0).ToString("0", CultureInfo.InvariantCulture);

                AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                    "طول مسار الحفر المدفون (عرض " + widthCm + "سم × عمق " + depthCm + "سم)",
                    r.TrenchLengthM, "م.ط", "أعمال حفر ودفن تحت الأرض");
                AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                    "حفر خندق كابلات/مواسير مدفونة (عمق " + depthCm + "سم × عرض " + widthCm + "سم)",
                    r.ExcavationM3, "م³", "أعمال حفر ودفن تحت الأرض");
                if (r.LowerSandM3 > 1e-4)
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "رملة ناعمة فرشة أسفل المواسير (سمك " + botCm + "سم)",
                        r.LowerSandM3, "م³", "أعمال حفر ودفن تحت الأرض");
                if (r.UpperSandM3 > 1e-4)
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "رملة ناعمة غطاء أعلى المواسير (سمك " + topCm + "سم)",
                        r.UpperSandM3, "م³", "أعمال حفر ودفن تحت الأرض");
                if (r.TotalSandM3 > 1e-4)
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "إجمالي الرمل الناعم المطلوب (فرشة + غطاء)",
                        r.TotalSandM3, "م³", "أعمال حفر ودفن تحت الأرض");
                if (r.BackfillM3 > 1e-4)
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "ردم ودمك ناتج الحفر فوق الرمل",
                        r.BackfillM3, "م³", "أعمال حفر ودفن تحت الأرض");
                if (r.WarningTapeM > 1e-4)
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        "شريط تحذير كابلات مدفونة (Warning Tape)",
                        r.WarningTapeM, "م.ط", "أعمال حفر ودفن تحت الأرض");
            }

            CollectLiveDrawingDevicesForShopBoq(db, state, qtyByMaterialKey, unitByMaterialKey, catByMaterialKey);

            if (state.TrayFittings != null)
            {
                for (int fi = 0; fi < state.TrayFittings.Count; fi++)
                {
                    ShopTrayFittingRecord tf = state.TrayFittings[fi];
                    if (tf == null) continue;
                    string lbl = !string.IsNullOrWhiteSpace(tf.LabelAr) ? tf.LabelAr : FormatTrayFittingLabelAr(tf);
                    AccumulateMat(qtyByMaterialKey, unitByMaterialKey, catByMaterialKey,
                        lbl, 1, "حبة", "إكسسوارات التراي واللادر");
                }
            }

            ExcelSheetData summarySheet = new ExcelSheetData();
            summarySheet.Title = "ملخص الحصر التراكمي للشراء (Shop Drawing Material BOQ)";
            summarySheet.SheetName = "Material Summary";
            summarySheet.Headers = new List<string> { "البند / المواصفة", "الفئة", "الكمية الإجمالية", "الوحدة" };

            List<string> keys = new List<string>(qtyByMaterialKey.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < keys.Count; i++)
            {
                string k = keys[i];
                double val = qtyByMaterialKey[k];
                string unit = unitByMaterialKey[k];
                string formatted = (unit == "م.ط" || unit == "م³")
                    ? val.ToString("0.00", CultureInfo.InvariantCulture)
                    : Math.Ceiling(val).ToString("0", CultureInfo.InvariantCulture);
                summarySheet.Rows.Add(new List<string> { k, catByMaterialKey[k], formatted, unit });
            }

            return new List<ExcelSheetData> { routesSheet, summarySheet };
        }

        private static void CollectLiveDrawingDevicesForShopBoq(
            Database db,
            ShopDynamicNetworkState state,
            Dictionary<string, double> qty,
            Dictionary<string, string> unitMap,
            Dictionary<string, string> catMap)
        {
            if (state != null && state.Devices != null)
            {
                for (int i = 0; i < state.Devices.Count; i++)
                {
                    ShopDeviceRecord dev = state.Devices[i];
                    if (dev == null) continue;
                    int cnt = Math.Max(1, dev.Count);
                    string cat = DeviceCategoryAr(dev.DeviceKind);
                    string lbl = string.IsNullOrWhiteSpace(dev.LabelAr) ? DefaultDeviceLabelAr(dev.DeviceKind) : dev.LabelAr.Trim();
                    if (!string.IsNullOrWhiteSpace(dev.LegendTag))
                        lbl = lbl + " [" + dev.LegendTag.Trim() + "]";
                    if (!string.Equals(dev.DeviceKind, "flex_whip", StringComparison.OrdinalIgnoreCase))
                    {
                        AccumulateMat(qty, unitMap, catMap, lbl, cnt, "حبة", cat);
                        if (string.Equals(dev.DeviceKind, "socket_16a", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(dev.DeviceKind, "socket_double", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(dev.DeviceKind, "socket_ac_20a", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(dev.DeviceKind, "switch_1g", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(dev.DeviceKind, "switch_2g", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(dev.DeviceKind, "switch_2way", StringComparison.OrdinalIgnoreCase))
                        {
                            AccumulateMat(qty, unitMap, catMap, "علبة حائط غاطسة 7x7 (Back Box)", cnt, "حبة", "علب وبواطات وترييح");
                        }
                    }
                    if (dev.FlexibleDropM > 1e-3 || string.Equals(dev.DeviceKind, "flex_whip", StringComparison.OrdinalIgnoreCase))
                    {
                        double flLen = dev.FlexibleDropM > 1e-3 ? dev.FlexibleDropM : 1.0;
                        AccumulateMat(qty, unitMap, catMap, "ماسورة فليكسبل 20mm (وصلات نقطية)", flLen * cnt, "م.ط", "مواسير فليكسبل");
                        AccumulateMat(qty, unitMap, catMap, "كونيكتور/أدابتور فليكسبل 20mm", 2.0 * cnt, "حبة", "إكسسوارات");
                    }
                }
            }

            if (db == null) return;

            try
            {
                Dictionary<string, ProjectLegendSpecItem> legCat = null;
                lock (s_lastCoordLock)
                {
                    s_legendCatalogByDb.TryGetValue(db.UnmanagedObject, out legCat);
                }

            using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    int scanned = 0;
                    Autodesk.AutoCAD.Runtime.RXClass blockRefClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
                    foreach (ObjectId id in ms)
                    {
                        if (++scanned > 40000) break;
                        if (id.IsErased || !id.ObjectClass.IsDerivedFrom(blockRefClass)) continue;
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        if (IsAiAnnotationLayer(ent.Layer) || IsLegendOrHighlightLayer(ent.Layer)) continue;
                        if (string.Equals(ent.Layer, ShopBoxLayer, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(ent.Layer, ShopDevLayer, StringComparison.OrdinalIgnoreCase))
                            continue;

                        BlockReference br = ent as BlockReference;
                        if (br == null) continue;

                        bool isShopTagged = false;
                        using (ResultBuffer rbB = br.GetXDataForApplication(ShopBoxRegApp))
                        {
                            if (rbB != null) isShopTagged = true;
                        }
                        if (!isShopTagged)
                        {
                            using (ResultBuffer rbD = br.GetXDataForApplication(ShopDevRegApp))
                            {
                                if (rbD != null) isShopTagged = true;
                            }
                        }
                        if (isShopTagged) continue;

                        ObjectId defId = GetBlockDefinitionId(br);
                        BlockTableRecord defRec = !defId.IsNull ? (tr.GetObject(defId, OpenMode.ForRead) as BlockTableRecord) : null;
                        string bName = defRec != null ? (defRec.Name ?? "") : (br.Name ?? "");
                        if (string.IsNullOrWhiteSpace(bName) || IsSystemBlockName(bName) || IsAnonymousBlockName(bName)) continue;

                        string lyr = (br.Layer ?? "").ToUpperInvariant();
                        string upName = bName.ToUpperInvariant();
                        ProjectLegendSpecItem leg = null;
                        if (legCat != null) legCat.TryGetValue(bName, out leg);

                        string lCat = leg != null ? (leg.Category ?? "").Trim().ToLowerInvariant() : "";
                        string disp = leg != null && !string.IsNullOrWhiteSpace(leg.Description)
                            ? ((!string.IsNullOrWhiteSpace(leg.LegendTag) ? "[" + leg.LegendTag + "] " : "") + leg.Description.Trim())
                            : bName;
                        if (disp.Length > 68) disp = disp.Substring(0, 65) + "...";

                        if (lyr == "E-LTG-FIXT" || lCat == "lighting")
                        {
                            AccumulateMat(qty, unitMap, catMap, "كشاف إنارة: " + disp, 1, "حبة", "وحدات الإنارة");
                        }
                        else if (lyr == "E-LTG-SW" || upName.Contains("SWITCH") || lCat == "switches")
                        {
                            AccumulateMat(qty, unitMap, catMap, "مفتاح إنارة: " + disp, 1, "حبة", "أفياش وبرايز ومفاتيح");
                        }
                        else if (lyr == "E-PWR-SOCK" || upName.Contains("SOCK") || upName.Contains("OUTLET") || upName.Contains("RECEPT") || lCat == "power" || lCat == "sockets")
                        {
                            AccumulateMat(qty, unitMap, catMap, "بريزة/فيش قوى: " + disp, 1, "حبة", "أفياش وبرايز ومفاتيح");
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("ShopDrawing.CollectLiveDevices", ex);
            }
        }

        private static void AccumulateMat(
            Dictionary<string, double> qty,
            Dictionary<string, string> unitMap,
            Dictionary<string, string> catMap,
            string key,
            double addVal,
            string unit,
            string cat)
        {
            double cur = 0.0;
            qty.TryGetValue(key, out cur);
            qty[key] = cur + addVal;
            unitMap[key] = unit;
            catMap[key] = cat;
        }

        private static ShopRouteRecord FindBestShopRouteTarget(
            Database db,
            ShopDynamicNetworkState state,
            string routeId,
            Point2d? nearPt,
            string panelName,
            string circuitName)
        {
            if (state == null || state.Routes.Count == 0) return null;
            if (!string.IsNullOrWhiteSpace(routeId))
            {
                for (int i = 0; i < state.Routes.Count; i++)
                {
                    if (string.Equals(state.Routes[i].RouteId, routeId.Trim(), StringComparison.OrdinalIgnoreCase))
                        return state.Routes[i];
                }
            }
            if (nearPt.HasValue && db != null)
            {
                double unitsPerM = GetShopUnitsPerMeters(db);
                ShopRouteRecord best = null;
                double bestDist = double.MaxValue;
            using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    for (int ri = 0; ri < state.Routes.Count; ri++)
                    {
                        ShopRouteRecord r = state.Routes[ri];
                        bool rIsTray = IsCarrierTrayOrLadder(r.Config.CarrierKind);
                        double bendU = GetEffectiveRouteBendM(r.Config, rIsTray) * unitsPerM;
                        int e90, e45, eO; List<Point2d> ec; List<double> ea;
                        using (Polyline tempPl = BuildFilletedRoutePolyline(r.Vertices, r.SegmentBulges, bendU, "0", 30, null, r.Config.ElbowStyle, out e90, out e45, out eO, out ec, out ea))
                        {
                            if (tempPl.NumberOfVertices < 2) continue;
                            Point3d p3 = tempPl.GetClosestPointTo(new Point3d(nearPt.Value.X, nearPt.Value.Y, 0.0), false);
                            double d = p3.DistanceTo(new Point3d(nearPt.Value.X, nearPt.Value.Y, 0.0));
                            if (d < bestDist)
                            {
                                bestDist = d;
                                best = r;
                            }
                        }
                    }
                    tr.Commit();
                }
                if (best != null && bestDist <= Math.Max(3.0 * unitsPerM, 1.5))
                    return best;
            }
            if (!string.IsNullOrWhiteSpace(circuitName))
            {
                for (int i = 0; i < state.Routes.Count; i++)
                {
                    ShopRouteRecord r = state.Routes[i];
                    bool panelOk = string.IsNullOrWhiteSpace(panelName) ||
                                   string.Equals(r.Config.PanelName, panelName.Trim(), StringComparison.OrdinalIgnoreCase);
                    if (panelOk && string.Equals(r.Config.CircuitName, circuitName.Trim(), StringComparison.OrdinalIgnoreCase))
                        return r;
                }
            }
            return null;
        }

        // 2nd-Pass Wire Assignment into an existing conduit route + NEC/IEC conduit fill verification
        internal static bool TryAssignConductorsToExistingRoute(
            Document doc,
            string routeId,
            Point2d? nearPt,
            ShopRouteConfig conductorUpdates,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            out ShopRouteRecord updatedRoute,
            out string statusMsg)
        {
            updatedRoute = null;
            statusMsg = "";
            if (doc == null || doc.Database == null)
            {
                statusMsg = "لا توجد لوحة أوتوكاد مفتوحة.";
                return false;
            }
            Database db = doc.Database;
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            string pFilter = conductorUpdates != null ? conductorUpdates.PanelName : null;
            string cFilter = conductorUpdates != null ? conductorUpdates.CircuitName : null;
            ShopRouteRecord target = FindBestShopRouteTarget(db, state, routeId, nearPt, pFilter, cFilter);
            if (target == null)
            {
                statusMsg = "لم يتم العثور على مسار ماسورة مطابق لإضافة الأسلاك إليه.";
                return false;
            }

            if (conductorUpdates != null)
            {
                if (!string.IsNullOrWhiteSpace(conductorUpdates.PanelName))
                    target.Config.PanelName = conductorUpdates.PanelName;
                if (!string.IsNullOrWhiteSpace(conductorUpdates.CircuitName))
                    target.Config.CircuitName = conductorUpdates.CircuitName;
                target.Config.ConductorMode = string.IsNullOrWhiteSpace(conductorUpdates.ConductorMode)
                    ? "wires"
                    : conductorUpdates.ConductorMode;
                target.Config.WorkMode = string.Equals(target.Config.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase)
                    ? "cable"
                    : "wires";
                target.Config.CableType = conductorUpdates.CableType;
                target.Config.CableCores = conductorUpdates.CableCores;
                target.Config.CablePhaseSpec = conductorUpdates.CablePhaseSpec;
                target.Config.CableSizeMm2 = conductorUpdates.CableSizeMm2;
                target.Config.CableEarthSizeMm2 = conductorUpdates.CableEarthSizeMm2;
                target.Config.Wires.Clear();
                if (conductorUpdates.Wires != null)
                {
                    for (int i = 0; i < conductorUpdates.Wires.Count; i++)
                        target.Config.Wires.Add(conductorUpdates.Wires[i].Clone());
                }
            }

            MaterializeShopRouteInDwg(doc, target, true, true, createdIds, erasedIds);
            updatedRoute = target;
            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم إدخال الموصلات ({0}) في مسار {1}/{2} ({3}) وتحديث الحصر الديناميكي. {4}",
                target.Config.FormatConductorSummary(),
                target.Config.PanelName,
                target.Config.CircuitName,
                target.Config.FormatCarrierSummary(),
                target.ConduitFillNote);
            return true;
        }

        internal static bool TryFindClosestRouteAndSegment(
            Database db,
            Point2d clickPt,
            double maxDistM,
            out ShopRouteRecord bestRoute,
            out int insertAtVertexIdx,
            out Point2d projectedPt)
        {
            bestRoute = null;
            insertAtVertexIdx = 1;
            projectedPt = clickPt;
            if (db == null) return false;

            double unitsPerM = GetShopUnitsPerMeters(db);
            double bestDist = Math.Max(0.20, maxDistM) * unitsPerM;
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            for (int ri = 0; ri < state.Routes.Count; ri++)
            {
                ShopRouteRecord r = state.Routes[ri];
                if (r.Vertices == null || r.Vertices.Count < 2) continue;
                for (int si = 0; si < r.Vertices.Count - 1; si++)
                {
                    Point2d a = r.Vertices[si];
                    Point2d b = r.Vertices[si + 1];
                    double dx = b.X - a.X, dy = b.Y - a.Y;
                    double l2 = dx * dx + dy * dy;
                    if (l2 < 1e-8) continue;
                    double t = Math.Max(0.0, Math.Min(1.0, ((clickPt.X - a.X) * dx + (clickPt.Y - a.Y) * dy) / l2));
                    Point2d p = new Point2d(a.X + t * dx, a.Y + t * dy);
                    double d = p.GetDistanceTo(clickPt);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestRoute = r;
                        insertAtVertexIdx = si + 1;
                        projectedPt = p;
                    }
                }
            }
            return bestRoute != null;
        }

        internal static bool TryApplyInsertedVertexToRoute(
            Document doc,
            ShopRouteRecord route,
            int insertAtIdx,
            Point2d newPt,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds)
        {
            if (doc == null || route == null || route.Vertices == null || route.Vertices.Count < 2) return false;
            int idx = Math.Max(1, Math.Min(route.Vertices.Count - 1, insertAtIdx));
            route.Vertices.Insert(idx, newPt);
            route.VisualBreakIntervalsM.Clear();
            MaterializeShopRouteInDwg(doc, route, true, true, createdIds, erasedIds);
            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Insert Vertex & Reshape Route " + route.Config.PanelName + "/" + route.Config.CircuitName,
                CreatedIds = createdIds,
                ErasedIds = erasedIds
            });
            return true;
        }

        internal static bool TryFindClosestCornerVertexIndex(
            ShopRouteRecord route,
            Point2d clickPt,
            double unitsPerM,
            out int vertexIdx)
        {
            vertexIdx = -1;
            if (route == null || route.Vertices == null || route.Vertices.Count < 2) return false;
            double bestD = 1.2 * Math.Max(1e-6, unitsPerM);
            for (int i = 0; i < route.Vertices.Count; i++)
            {
                double d = route.Vertices[i].GetDistanceTo(clickPt);
                if (d < bestD)
                {
                    bestD = d;
                    vertexIdx = i;
                }
            }
            return vertexIdx >= 0;
        }

        internal static bool TryReplaceVertexOnRoute(
            Document doc,
            ShopRouteRecord route,
            int vertIdx,
            Point2d newPt,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds)
        {
            if (doc == null || route == null || route.Vertices == null || vertIdx < 0 || vertIdx >= route.Vertices.Count) return false;
            route.Vertices[vertIdx] = newPt;
            route.VisualBreakIntervalsM.Clear();
            MaterializeShopRouteInDwg(doc, route, true, true, createdIds, erasedIds);
            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Move Vertex & Reshape Route " + route.Config.PanelName + "/" + route.Config.CircuitName,
                CreatedIds = createdIds,
                ErasedIds = erasedIds
            });
            return true;
        }

        internal static bool TryRemoveNearestCornerVertex(
            Document doc,
            Point2d clickPt,
            out string statusMsg)
        {
            statusMsg = "";
            if (doc == null || doc.Database == null) return false;
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);

            ShopRouteRecord bestRoute = null;
            int bestVertIdx = -1;
            double bestDist = 1.0 * unitsPerM;

            for (int ri = 0; ri < state.Routes.Count; ri++)
            {
                ShopRouteRecord r = state.Routes[ri];
                if (r.Vertices == null || r.Vertices.Count <= 2) continue;
                for (int vi = 1; vi < r.Vertices.Count - 1; vi++)
                {
                    double d = r.Vertices[vi].GetDistanceTo(clickPt);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestRoute = r;
                        bestVertIdx = vi;
                    }
                }
            }

            if (bestRoute == null || bestVertIdx < 1)
            {
                statusMsg = "لم يتم العثور على نقطة كسر وسطية قريبة للحذف (المسار يجب أن يضم أكثر من نقطتين).";
                return false;
            }

            bestRoute.Vertices.RemoveAt(bestVertIdx);
            List<ObjectId> c = new List<ObjectId>();
            List<ObjectId> er = new List<ObjectId>();
            MaterializeShopRouteInDwg(doc, bestRoute, true, true, c, er);
            statusMsg = "تم حذف نقطة الكسر وإعادة تنسيق مسار " + bestRoute.Config.PanelName + "/" + bestRoute.Config.CircuitName + " وتحديث الحصر.";
            return true;
        }

        internal static bool TryTapBranchFromExistingRoute(
            Document doc,
            Point2d clickPt,
            out ShopRouteRecord parentRoute,
            out Point2d branchStartPt,
            out string statusMsg)
        {
            parentRoute = null;
            branchStartPt = clickPt;
            statusMsg = "";
            if (doc == null || doc.Database == null) return false;
            Database db = doc.Database;
            int segIdx;
            if (!TryFindClosestRouteAndSegment(db, clickPt, 1.5, out parentRoute, out segIdx, out branchStartPt))
            {
                statusMsg = "اضغط على مسار ماسورة موجود لبدء التفريع منه.";
                return false;
            }

            double unitsPerM = GetShopUnitsPerMeters(db);
            bool hasNearBox = false;
            for (int bi = 0; bi < parentRoute.Boxes.Count; bi++)
            {
                ShopBoxNodeRecord bx = parentRoute.Boxes[bi];
                if (Math.Sqrt((bx.X - branchStartPt.X) * (bx.X - branchStartPt.X) + (bx.Y - branchStartPt.Y) * (bx.Y - branchStartPt.Y)) <= 0.18 * unitsPerM)
                {
                    branchStartPt = new Point2d(bx.X, bx.Y);
                    hasNearBox = true;
                    break;
                }
            }

            if (!hasNearBox)
            {
                List<ObjectId> c = new List<ObjectId>();
                List<ObjectId> er = new List<ObjectId>();
                string dummyMsg;
                TryInsertBoxOnExistingRoute(doc, branchStartPt, "junction_box", c, er, out dummyMsg);
                for (int bi = 0; bi < parentRoute.Boxes.Count; bi++)
                {
                    ShopBoxNodeRecord bx = parentRoute.Boxes[bi];
                    if (Math.Sqrt((bx.X - branchStartPt.X) * (bx.X - branchStartPt.X) + (bx.Y - branchStartPt.Y) * (bx.Y - branchStartPt.Y)) <= 0.25 * unitsPerM)
                    {
                        branchStartPt = new Point2d(bx.X, bx.Y);
                        break;
                    }
                }
            }

            statusMsg = "تم تجهيز نقطة تفريع (Tee Junction Box) على " + parentRoute.Config.PanelName + "/" + parentRoute.Config.CircuitName;
            return true;
        }

        internal static bool TryAddFlexibleWhip(
            Document doc,
            string routeId,
            Point2d? nearPt,
            double dropLengthM,
            double flexDiaMm,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            out string statusMsg)
        {
            statusMsg = "";
            if (doc == null || doc.Database == null)
            {
                statusMsg = "لا توجد لوحة أوتوكاد مفتوحة.";
                return false;
            }
            Database db = doc.Database;
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            double lenM = Math.Max(0.3, Math.Min(10.0, dropLengthM));
            double diaMm = Math.Max(16.0, Math.Min(50.0, flexDiaMm));

            ShopRouteRecord route = FindBestShopRouteTarget(db, state, routeId, nearPt, null, null);
            if (route != null)
            {
                route.Config.FlexibleDropLengthM = lenM;
                route.Config.FlexibleDiameterMm = diaMm;
                MaterializeShopRouteInDwg(doc, route, true, true, createdIds, erasedIds);
                statusMsg = string.Format(CultureInfo.InvariantCulture,
                    "تمت إضافة فليكسبل {0:0}mm بطول {1:0.##}م على مسار {2}/{3} (الإجمالي بالمسار {4:0.##}م) وتحديث الحصر.",
                    diaMm, lenM, route.Config.PanelName, route.Config.CircuitName, route.FlexibleConduitM);
                return true;
            }

            // Standalone flexible whip point device
            Point2d pt = nearPt.HasValue ? nearPt.Value : Point2d.Origin;
            ShopDeviceRecord dev = new ShopDeviceRecord();
            dev.DeviceKind = "flex_whip";
            dev.LabelAr = string.Format(CultureInfo.InvariantCulture, "وصلة فليكسبل {0:0}mm", diaMm);
            dev.X = pt.X;
            dev.Y = pt.Y;
            dev.FlexibleDropM = lenM;
            dev.Count = 1;
            PlaceShopDeviceOnPlan(doc, dev, createdIds, erasedIds);
            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تمت إضافة وصلة فليكسبل {0:0}mm بطول {1:0.##}م وتحديث الحصر الحي.",
                diaMm, lenM);
            return true;
        }

        internal static bool TryDeleteShopRoute(
            Document doc,
            string routeId,
            Point2d? nearPt,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds,
            out string statusMsg)
        {
            statusMsg = "";
            if (doc == null || doc.Database == null)
            {
                statusMsg = "لا توجد لوحة أوتوكاد مفتوحة.";
                return false;
            }
            Database db = doc.Database;
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            ShopRouteRecord target = FindBestShopRouteTarget(db, state, routeId, nearPt, null, null);
            if (target == null)
            {
                statusMsg = "لم يتم العثور على المسار المطلوب حذفه.";
                return false;
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EraseHandlesSafe(db, tr, target.SpanHandles, erasedIds);
                EraseHandlesSafe(db, tr, target.FittingHandles, erasedIds);
                EraseHandlesSafe(db, tr, target.TagHandles, erasedIds);
                EraseHandlesSafe(db, tr, target.CrossingArcHandles, erasedIds);
                for (int bi = 0; bi < target.Boxes.Count; bi++)
                    EraseHandlesSafe(db, tr, new string[] { target.Boxes[bi].BlockHandle }, erasedIds);

                state.Routes.Remove(target);
                SaveShopStateToDwgNod(db, tr, state);
                tr.Commit();
            }

            UpsertShopBoqTable(doc, createdIds, erasedIds, false);
            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم حذف مسار {0}/{1} وطرح كمياته تلقائياً من جدول الحصر الحي.",
                target.Config.PanelName, target.Config.CircuitName);
            return true;
        }

        internal static ShopDeviceRecord PlaceShopDeviceOnPlan(
            Document doc,
            ShopDeviceRecord dev,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds)
        {
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            if (dev == null) dev = new ShopDeviceRecord();
            if (string.IsNullOrWhiteSpace(dev.DeviceId))
                dev.DeviceId = Guid.NewGuid().ToString("N").Substring(0, 6);
            dev.DeviceKind = string.IsNullOrWhiteSpace(dev.DeviceKind) ? "socket_16a" : dev.DeviceKind.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(dev.LabelAr))
                dev.LabelAr = DefaultDeviceLabelAr(dev.DeviceKind);
            dev.Count = Math.Max(1, dev.Count);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                // Auto-enrich luminaire label/tag from Legend catalog if LegendTag provided
                if (string.Equals(dev.DeviceKind, "luminaire", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(dev.LegendTag) &&
                    string.IsNullOrWhiteSpace(dev.SpecSummary))
                {
                    try
                    {
                        ProjectLegendSpecItem legItem;
                        string legMatchedBy;
                        if (TryResolveLegendLuminaire(doc, db, tr, bt, unitsPerM, null, dev.LegendTag, false, out legItem, out legMatchedBy) &&
                            legItem != null && !string.IsNullOrWhiteSpace(legItem.Description))
                        {
                            dev.SpecSummary = legItem.Description;
                            dev.LabelAr = "كشاف إنارة: " + legItem.Description;
                        }
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.LegendLookupDevice", ex); }
                }

                Entity sym = BuildShopDeviceSymbolEntity(db, ms, tr, dev, unitsPerM, createdIds);
                if (sym != null)
                    dev.BlockHandle = sym.Handle.ToString();

                ShopDynamicNetworkState state = GetOrLoadShopState(db);
                state.Devices.Add(dev);
                SaveShopStateToDwgNod(db, tr, state);
                tr.Commit();
            }

            UpsertShopBoqTable(doc, createdIds, erasedIds, false);
            return dev;
        }

        private static Entity BuildShopDeviceSymbolEntity(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            ShopDeviceRecord dev,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            string safeLayer = EnsureLayerSafe(db, tr, ShopDevLayer, 4, "Continuous");
            string safeKind = Regex.Replace((dev.DeviceKind ?? "DEV").ToUpperInvariant(), @"[^A-Z0-9_]", "_");
            string safeBlockName = "AIENG_SHOP_DEV_" + safeKind;
            double r = (dev.DeviceKind == "luminaire" ? 0.20 : (dev.DeviceKind == "pull_box" ? 0.14 : 0.11)) * unitsPerM;

            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            ObjectId btrId;
            if (!bt.Has(safeBlockName))
            {
                bt.UpgradeOpen();
                BlockTableRecord btr = new BlockTableRecord();
                btr.Name = safeBlockName;
                btrId = bt.Add(btr);
                tr.AddNewlyCreatedDBObject(btr, true);

                if (dev.DeviceKind == "luminaire")
                {
                    Polyline rect = new Polyline();
                    rect.AddVertexAt(0, new Point2d(-r, -r * 0.65), 0.0, 0.0, 0.0);
                    rect.AddVertexAt(1, new Point2d(r, -r * 0.65), 0.0, 0.0, 0.0);
                    rect.AddVertexAt(2, new Point2d(r, r * 0.65), 0.0, 0.0, 0.0);
                    rect.AddVertexAt(3, new Point2d(-r, r * 0.65), 0.0, 0.0, 0.0);
                    rect.Closed = true;
                    rect.Layer = "0";
                    btr.AppendEntity(rect); tr.AddNewlyCreatedDBObject(rect, true);
                    Line diag = new Line(new Point3d(-r, -r * 0.65, 0.0), new Point3d(r, r * 0.65, 0.0));
                    diag.Layer = "0";
                    btr.AppendEntity(diag); tr.AddNewlyCreatedDBObject(diag, true);
                }
                else
                {
                    Circle c = new Circle(Point3d.Origin, Vector3d.ZAxis, r);
                    c.Layer = "0";
                    btr.AppendEntity(c); tr.AddNewlyCreatedDBObject(c, true);
                }

                string code = dev.DeviceKind == "socket_16a" ? "16A"
                    : (dev.DeviceKind == "socket_double" ? "2x16"
                    : (dev.DeviceKind == "socket_ac_20a" ? "AC"
                    : (dev.DeviceKind == "switch_1g" ? "S1"
                    : (dev.DeviceKind == "switch_2g" ? "S2"
                    : (dev.DeviceKind == "switch_2way" ? "2W"
                    : (dev.DeviceKind == "pull_box" ? "PB"
                    : (dev.DeviceKind == "flex_whip" ? "FX" : "L")))))));
                DBText txt = new DBText();
                txt.TextString = code;
                txt.Height = r * 0.72;
                txt.Position = new Point3d(-r * 0.52, -r * 0.32, 0.0);
                txt.Layer = "0";
                btr.AppendEntity(txt); tr.AddNewlyCreatedDBObject(txt, true);
            }
            else
            {
                btrId = bt[safeBlockName];
            }

            BlockReference br = new BlockReference(new Point3d(dev.X, dev.Y, 0.0), btrId);
            br.Layer = safeLayer;
            br.ColorIndex = dev.DeviceKind.StartsWith("switch") ? (short)6
                : (dev.DeviceKind == "luminaire" ? (short)2
                : (dev.DeviceKind == "flex_whip" ? (short)3 : (short)4));
            ms.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            if (createdIds != null) createdIds.Add(br.ObjectId);

            AttachShopXData(db, tr, br, ShopDevRegApp, SimpleJson.Serialize(new Dictionary<string, object>
            {
                { "device_id", dev.DeviceId },
                { "device_kind", dev.DeviceKind },
                { "panel", dev.PanelName },
                { "circuit", dev.CircuitName }
            }));
            return br;
        }

        private static void PopulateAutoShopRouteFromSelectionOrRoom(
            Document doc,
            Dictionary<string, object> args,
            ShopRouteConfig cfg,
            List<Point2d> verts,
            List<ShopBoxNodeRecord> boxes,
            double unitsPerM)
        {
            List<double> dummyBulges;
            PopulateAutoShopRouteFromSelectionOrRoom(doc, args, cfg, verts, boxes, unitsPerM, out dummyBulges);
        }

        private static void PopulateAutoShopRouteFromSelectionOrRoom(
            Document doc,
            Dictionary<string, object> args,
            ShopRouteConfig cfg,
            List<Point2d> verts,
            List<ShopBoxNodeRecord> boxes,
            double unitsPerM,
            out List<double> outCurveBulges)
        {
            outCurveBulges = new List<double>();
            if (doc == null || doc.Database == null) return;
            Database db = doc.Database;
            List<Point2d> panelPts = new List<Point2d>();
            List<Point2d> switchPts = new List<Point2d>();
            List<Point2d> lumPts = new List<Point2d>();
            List<ObjectId> selectedIds = new List<ObjectId>();
            string targetRoom = (GetStr(args, "room_name") ?? "").Trim();

            try
            {
                if (args != null && args.ContainsKey("handles") && args["handles"] != null)
                {
                    foreach (object ho in AsListObj(args["handles"]))
                    {
                        if (ho == null) continue;
                        ObjectId hOid = ResolveHandle(db, ho.ToString());
                        if (!hOid.IsNull && !hOid.IsErased && !selectedIds.Contains(hOid))
                            selectedIds.Add(hOid);
                    }
                }
                if (selectedIds.Count == 0)
                {
                    PromptSelectionResult selRes = doc.Editor.SelectImplied();
                    if (selRes != null && selRes.Status == PromptStatus.OK && selRes.Value != null && selRes.Value.Count > 0)
                    {
                        foreach (SelectedObject so in selRes.Value)
                        {
                            if (so != null && !so.ObjectId.IsNull && !so.ObjectId.IsErased && !selectedIds.Contains(so.ObjectId))
                                selectedIds.Add(so.ObjectId);
                        }
                    }
                }

                if (selectedIds.Count > 0)
                {
                    ShopDynamicNetworkState st = GetOrLoadShopState(db);
                    HashSet<string> trackedSpans = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (st != null && st.Routes != null)
                    {
                        for (int ri = 0; ri < st.Routes.Count; ri++)
                        {
                            if (st.Routes[ri].SpanHandles == null) continue;
                            for (int si = 0; si < st.Routes[ri].SpanHandles.Count; si++)
                                trackedSpans.Add(st.Routes[ri].SpanHandles[si]);
                        }
                    }

                    List<Point2d> directCurveVerts = new List<Point2d>();
                    List<double> directCurveBulges = new List<double>();
                    List<Point2d[]> lineSegs = new List<Point2d[]>();
                    List<double> lineSegBulges = new List<double>();

                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        foreach (ObjectId oid in selectedIds)
                        {
                            Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                            if (ent == null || ent.IsErased) continue;
                            string lyr = (ent.Layer ?? "").ToUpperInvariant();
                            Point2d? ptOpt = null;
                            if (ent is BlockReference)
                            {
                                Point3d p = ((BlockReference)ent).Position;
                                ptOpt = new Point2d(p.X, p.Y);
                            }
                            else if (ent is Circle)
                            {
                                Point3d p = ((Circle)ent).Center;
                                ptOpt = new Point2d(p.X, p.Y);
                            }
                            else if ((ent is Polyline || ent is Line || ent is Arc || ent is Spline) &&
                                     !trackedSpans.Contains(ent.Handle.ToString()))
                            {
                                if (ent is Polyline)
                                {
                                    Polyline pl = (Polyline)ent;
                                    if (pl.NumberOfVertices >= 2)
                                    {
                                        List<double> bgs = null;
                                        List<Point2d> pPts = ExtractEditableSpineFromSpanPolyline(pl, unitsPerM, out bgs);
                                        if (pPts != null && pPts.Count >= 2 && directCurveVerts.Count == 0)
                                        {
                                            directCurveVerts.AddRange(pPts);
                                            if (bgs != null) directCurveBulges.AddRange(bgs);
                                        }
                                    }
                                }
                                else if (ent is Line)
                                {
                                    Line ln = (Line)ent;
                                    Point2d p1 = new Point2d(ln.StartPoint.X, ln.StartPoint.Y);
                                    Point2d p2 = new Point2d(ln.EndPoint.X, ln.EndPoint.Y);
                                    if (p1.GetDistanceTo(p2) > 0.02 * unitsPerM)
                                    {
                                        lineSegs.Add(new Point2d[] { p1, p2 });
                                        lineSegBulges.Add(0.0);
                                    }
                                }
                                else if (ent is Arc)
                                {
                                    Arc arc = (Arc)ent;
                                    Point2d p1 = new Point2d(arc.StartPoint.X, arc.StartPoint.Y);
                                    Point2d p2 = new Point2d(arc.EndPoint.X, arc.EndPoint.Y);
                                    double b = Math.Tan(arc.TotalAngle * 0.25) * (arc.Normal.Z < 0 ? -1.0 : 1.0);
                                    lineSegs.Add(new Point2d[] { p1, p2 });
                                    lineSegBulges.Add(b);
                                }
                                else if (ent is Spline)
                                {
                                    Curve cv = (Curve)ent;
                                    double tl = 0.0;
                                    try { tl = cv.GetDistanceAtParameter(cv.EndParam); } catch { tl = 0.0; }
                                    if (tl > 0.02 * unitsPerM && directCurveVerts.Count == 0)
                                    {
                                        int segs = Math.Max(6, Math.Min(36, (int)Math.Ceiling(tl / Math.Max(0.5 * unitsPerM, 1e-3))));
                                        for (int si = 0; si <= segs; si++)
                                        {
                                            Point3d sp = cv.GetPointAtDist(Math.Min(tl, (tl * si) / segs));
                                            directCurveVerts.Add(new Point2d(sp.X, sp.Y));
                                            directCurveBulges.Add(0.0);
                                        }
                                    }
                                }
                                continue;
                            }
                            if (!ptOpt.HasValue) continue;
                            if (lyr == "E-PANEL") panelPts.Add(ptOpt.Value);
                            else if (lyr == "E-LTG-SW" || lyr == "E-LTG-SW-BOX") switchPts.Add(ptOpt.Value);
                            else if (lyr == "E-PWR-SOCK") lumPts.Add(ptOpt.Value);
                            else if (lyr == "E-LTG-FIXT" || lyr.Contains("LTG") || lyr.Contains("FIXT")) lumPts.Add(ptOpt.Value);
                            else if (ent is BlockReference) lumPts.Add(ptOpt.Value);
                        }
                        tr.Commit();
                    }

                    // If engineer directly selected a CAD Polyline / Line / Arc / Spline (with no separate fixture selection overriding it), route along that curve!
                    if (directCurveVerts.Count < 2 && lineSegs.Count > 0)
                    {
                        double joinTol = 0.05 * unitsPerM;
                        bool[] used = new bool[lineSegs.Count];
                        used[0] = true;
                        directCurveVerts.Add(lineSegs[0][0]);
                        directCurveVerts.Add(lineSegs[0][1]);
                        directCurveBulges.Add(lineSegBulges[0]);
                        directCurveBulges.Add(0.0);
                        bool grew = true;
                        while (grew)
                        {
                            grew = false;
                            Point2d tail = directCurveVerts[directCurveVerts.Count - 1];
                            Point2d head = directCurveVerts[0];
                            for (int j = 0; j < lineSegs.Count; j++)
                            {
                                if (used[j]) continue;
                                Point2d a = lineSegs[j][0], b = lineSegs[j][1];
                                double jb = lineSegBulges[j];
                                if (a.GetDistanceTo(tail) <= joinTol)
                                {
                                    directCurveBulges[directCurveBulges.Count - 1] = jb;
                                    directCurveVerts.Add(b);
                                    directCurveBulges.Add(0.0);
                                    used[j] = true; grew = true; break;
                                }
                                if (b.GetDistanceTo(tail) <= joinTol)
                                {
                                    directCurveBulges[directCurveBulges.Count - 1] = -jb;
                                    directCurveVerts.Add(a);
                                    directCurveBulges.Add(0.0);
                                    used[j] = true; grew = true; break;
                                }
                                if (b.GetDistanceTo(head) <= joinTol)
                                {
                                    directCurveVerts.Insert(0, a);
                                    directCurveBulges.Insert(0, jb);
                                    used[j] = true; grew = true; break;
                                }
                                if (a.GetDistanceTo(head) <= joinTol)
                                {
                                    directCurveVerts.Insert(0, b);
                                    directCurveBulges.Insert(0, -jb);
                                    used[j] = true; grew = true; break;
                                }
                            }
                        }
                    }

                    if (directCurveVerts.Count >= 2 && verts.Count == 0 && lumPts.Count == 0 && switchPts.Count == 0)
                    {
                        verts.AddRange(directCurveVerts);
                        outCurveBulges.AddRange(directCurveBulges);
                        return;
                    }
                }
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ReadSelection", ex); }

            bool includePanel = GetBool(args, "include_panel", true);
            bool includeSwitch = GetBool(args, "include_switch", true);
            if (panelPts.Count == 0 && includePanel)
            {
                try
                {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                        foreach (ObjectId oid in ms)
                        {
                            BlockReference br = tr.GetObject(oid, OpenMode.ForRead, false) as BlockReference;
                            if (br != null && !br.IsErased && string.Equals(br.Layer, "E-PANEL", StringComparison.OrdinalIgnoreCase))
                            {
                                panelPts.Add(new Point2d(br.Position.X, br.Position.Y));
                                break;
                            }
                        }
                        tr.Commit();
                    }
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.FindPanel", ex); }
            }

            if ((lumPts.Count > 0 || !string.IsNullOrEmpty(targetRoom)) && switchPts.Count == 0 && includeSwitch)
            {
                try
                {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                        List<Point2d> allSw = new List<Point2d>();
                        List<Point2d> roomLums = new List<Point2d>();
                        foreach (ObjectId oid in ms)
                        {
                            BlockReference br = tr.GetObject(oid, OpenMode.ForRead, false) as BlockReference;
                            if (br == null || br.IsErased) continue;
                            if (string.Equals(br.Layer, "E-LTG-SW", StringComparison.OrdinalIgnoreCase))
                                allSw.Add(new Point2d(br.Position.X, br.Position.Y));
                            else if (lumPts.Count == 0 && !string.IsNullOrEmpty(targetRoom) && string.Equals(br.Layer, "E-LTG-FIXT", StringComparison.OrdinalIgnoreCase))
                                roomLums.Add(new Point2d(br.Position.X, br.Position.Y));
                        }

                        if (lumPts.Count == 0 && roomLums.Count > 0)
                        {
                            ArchPlanState arch = null;
                            lock (s_lastCoordLock) { s_archPlanByDb.TryGetValue(db.UnmanagedObject, out arch); }
                            if (arch != null)
                            {
                                for (int ri = 0; ri < arch.Rooms.Count; ri++)
                                {
                                    ArchRoomSpec rm = arch.Rooms[ri];
                                    if (!string.IsNullOrEmpty(rm.Name) && rm.Name.IndexOf(targetRoom, StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        for (int li = 0; li < roomLums.Count; li++)
                                        {
                                            double lx = roomLums[li].X / unitsPerM;
                                            double ly = roomLums[li].Y / unitsPerM;
                                            if (rm.PolygonVertsM != null && rm.PolygonVertsM.Count >= 3
                                                ? IsPointInPolygon2D(rm.PolygonVertsM, lx, ly)
                                                : (lx >= rm.X0 && lx <= rm.X1 && ly >= rm.Y0 && ly <= rm.Y1))
                                                lumPts.Add(roomLums[li]);
                                        }
                                        break;
                                    }
                                }
                            }
                        }

                        if (lumPts.Count > 0 && allSw.Count > 0)
                        {
                            Point2d refLum = lumPts[0];
                            Point2d bestSw = allSw[0];
                            double bestD2 = double.MaxValue;
                            for (int si = 0; si < allSw.Count; si++)
                            {
                                double d2 = (allSw[si].X - refLum.X) * (allSw[si].X - refLum.X) + (allSw[si].Y - refLum.Y) * (allSw[si].Y - refLum.Y);
                                if (d2 < bestD2) { bestD2 = d2; bestSw = allSw[si]; }
                            }
                            switchPts.Add(bestSw);
                        }
                        tr.Commit();
                    }
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.FindRoomNodes", ex); }
            }

            List<Point2d> orderedAnchors = new List<Point2d>();
            if (panelPts.Count > 0) orderedAnchors.Add(panelPts[0]);
            for (int si = 0; si < switchPts.Count; si++)
            {
                Point2d sp = switchPts[si];
                orderedAnchors.Add(sp);
                boxes.Add(new ShopBoxNodeRecord
                {
                    BoxId = Guid.NewGuid().ToString("N").Substring(0, 6),
                    BoxKind = "switch_box",
                    BoxLabelAr = DefaultBoxLabelAr("switch_box"),
                    X = sp.X,
                    Y = sp.Y,
                    VerticalDropM = ComputeVerticalDropForNodeM(cfg, "switch_box")
                });
            }

            List<Point2d> remaining = new List<Point2d>(lumPts);
            Point2d curAnchor = orderedAnchors.Count > 0 ? orderedAnchors[orderedAnchors.Count - 1] : (remaining.Count > 0 ? remaining[0] : new Point2d(0, 0));
            while (remaining.Count > 0)
            {
                int bestIdx = 0;
                double bestD2 = double.MaxValue;
                for (int i = 0; i < remaining.Count; i++)
                {
                    double d2 = (remaining[i].X - curAnchor.X) * (remaining[i].X - curAnchor.X) + (remaining[i].Y - curAnchor.Y) * (remaining[i].Y - curAnchor.Y);
                    if (d2 < bestD2) { bestD2 = d2; bestIdx = i; }
                }
                Point2d chosen = remaining[bestIdx];
                remaining.RemoveAt(bestIdx);
                orderedAnchors.Add(chosen);
                curAnchor = chosen;
                boxes.Add(new ShopBoxNodeRecord
                {
                    BoxId = Guid.NewGuid().ToString("N").Substring(0, 6),
                    BoxKind = "lamp_box",
                    BoxLabelAr = DefaultBoxLabelAr("lamp_box"),
                    X = chosen.X,
                    Y = chosen.Y,
                    VerticalDropM = ComputeVerticalDropForNodeM(cfg, "lamp_box")
                });
            }

            double orthoTol = 0.14 * unitsPerM;
            for (int i = 0; i < orderedAnchors.Count; i++)
            {
                Point2d p = orderedAnchors[i];
                if (verts.Count == 0)
                {
                    verts.Add(p);
                }
                else
                {
                    Point2d prev = verts[verts.Count - 1];
                    if (Math.Abs(p.X - prev.X) > orthoTol && Math.Abs(p.Y - prev.Y) > orthoTol)
                        verts.Add(new Point2d(p.X, prev.Y));
                    if (verts[verts.Count - 1].GetDistanceTo(p) > 1e-4)
                        verts.Add(p);
                }
            }
        }

        internal static double PointDistanceToPolylineVertices(Point2d pt, List<Point2d> verts)
        {
            if (verts == null || verts.Count == 0) return double.MaxValue;
            if (verts.Count == 1) return pt.GetDistanceTo(verts[0]);
            double best = double.MaxValue;
            for (int i = 0; i < verts.Count - 1; i++)
            {
                Point2d a = verts[i];
                Point2d b = verts[i + 1];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;
                double t = lenSq > 1e-12 ? ((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / lenSq : 0.0;
                t = Math.Max(0.0, Math.Min(1.0, t));
                double d = pt.GetDistanceTo(new Point2d(a.X + t * dx, a.Y + t * dy));
                if (d < best) best = d;
            }
            return best;
        }

        internal static string ExtractShopRouteIdFromXDataPayload(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            if (s.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    Dictionary<string, object> d = SimpleJson.DeserializeObject(s);
                    string rid = GetStr(d, "route_id");
                    if (!string.IsNullOrWhiteSpace(rid)) return rid.Trim();
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ParseXDataRoute", ex); }
            }
            int colon = s.IndexOf(':');
            return colon > 0 ? s.Substring(0, colon).Trim() : s;
        }

        internal static bool IsTrayShopBlockEntity(Entity ent, out string routeId)
        {
            routeId = "";
            BlockReference br = ent as BlockReference;
            if (br == null || br.IsErased) return false;
            string raw = ReadShopXData(br, ShopRouteRegApp);
            if (string.IsNullOrWhiteSpace(raw)) return false;
            if (raw.IndexOf("\"is_tray_block\"", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                routeId = ExtractShopRouteIdFromXDataPayload(raw);
                return !string.IsNullOrWhiteSpace(routeId);
            }
            return false;
        }

        internal static bool ApplyShopTrayGripEdit(
            Document doc,
            string routeId,
            List<Point2d> newVertices,
            double? newTrayWidthMm)
        {
            if (doc == null || doc.Database == null || string.IsNullOrWhiteSpace(routeId)) return false;
            Database db = doc.Database;
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            ShopRouteRecord target = null;
            for (int i = 0; i < state.Routes.Count; i++)
            {
                if (string.Equals(state.Routes[i].RouteId, routeId, StringComparison.OrdinalIgnoreCase))
                {
                    target = state.Routes[i];
                    break;
                }
            }
            if (target == null) return false;

            bool changed = false;
            if (newVertices != null && newVertices.Count >= 2)
            {
                target.Vertices = new List<Point2d>(newVertices);
                changed = true;
            }
            if (newTrayWidthMm.HasValue)
            {
                double clamped = Math.Max(50.0, Math.Min(600.0, newTrayWidthMm.Value));
                if (Math.Abs(clamped - target.Config.TrayWidthMm) >= 1.0)
                {
                    target.Config.TrayWidthMm = clamped;
                    changed = true;
                }
            }
            if (!changed) return false;

            target.VisualBreakIntervalsM.Clear();
            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            using (doc.LockDocument())
            {
                MaterializeShopRouteInDwg(doc, target, true, true, created, erased, true);
                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "electrical_shop_drawing",
                    Summary = "Tray Grip Edit (" + target.Config.PanelName + "/" + target.Config.CircuitName + ")",
                    CreatedIds = created,
                    ErasedIds = erased
                });
            }
            return true;
        }

        private static Dictionary<string, object> ExecuteRouteBoqAndSelectAction(
            Document doc,
            Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد مفتوحة.");

            Database db = doc.Database;
            Editor ed = doc.Editor;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            if (state.Routes.Count == 0)
                return Err("لا توجد مسارات شوب دروينج مسجلة في اللوحة حالياً.");

            string reqRouteId = GetStr(args, "route_id");
            string reqPanel = GetStr(args, "panel_name");
            string reqCircuit = GetStr(args, "circuit_name");
            Point2d? nearPt = (args.ContainsKey("x") && args.ContainsKey("y"))
                ? (Point2d?)new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0))
                : null;

            List<ShopRouteRecord> matchedRoutes = new List<ShopRouteRecord>();
            HashSet<string> matchedRouteIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<ShopRouteRecord> addRoute = delegate(ShopRouteRecord r)
            {
                if (r != null && !string.IsNullOrWhiteSpace(r.RouteId) && matchedRouteIds.Add(r.RouteId))
                    matchedRoutes.Add(r);
            };

            // 1. Read current AutoCAD implied selection (without erasing or redrawing unrelated layers)
            List<Point2d> selectedNonShopPts = new List<Point2d>();
            List<string> selectedHandleSet = new List<string>();
            if (ed != null)
            {
                try
                {
                    PromptSelectionResult selRes = ed.SelectImplied();
                    if (selRes != null && selRes.Status == PromptStatus.OK && selRes.Value != null)
                    {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                        {
                            foreach (SelectedObject so in selRes.Value)
                            {
                                if (so == null || so.ObjectId.IsNull || so.ObjectId.IsErased) continue;
                                Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead, false) as Entity;
                                if (ent == null || ent.IsErased) continue;
                                string hStr = ent.Handle.ToString();
                                selectedHandleSet.Add(hStr);

                                string[] appNames = new string[] { ShopRouteRegApp, ShopBoxRegApp, ShopTagRegApp, ShopFittingRegApp, ShopDevRegApp };
                                bool matchedByXData = false;
                                for (int ai = 0; ai < appNames.Length; ai++)
                                {
                                    string raw = ReadShopXData(ent, appNames[ai]);
                                    if (string.IsNullOrWhiteSpace(raw)) continue;
                                    string rid = ExtractShopRouteIdFromXDataPayload(raw);
                                    for (int ri = 0; ri < state.Routes.Count; ri++)
                                    {
                                        if (string.Equals(state.Routes[ri].RouteId, rid, StringComparison.OrdinalIgnoreCase))
                                        {
                                            addRoute(state.Routes[ri]);
                                            matchedByXData = true;
                                        }
                                    }
                                    // Check TrayFitting xdata -> locate touching tray route(s)
                                    if (appNames[ai] == ShopFittingRegApp)
                                    {
                                        for (int fi = 0; fi < state.TrayFittings.Count; fi++)
                                        {
                                            ShopTrayFittingRecord tf = state.TrayFittings[fi];
                                            if (tf != null && string.Equals(tf.FittingId, raw, StringComparison.OrdinalIgnoreCase))
                                            {
                                                Point2d fPt = new Point2d(tf.X, tf.Y);
                                                for (int ri = 0; ri < state.Routes.Count; ri++)
                                                {
                                                    if (PointDistanceToPolylineVertices(fPt, state.Routes[ri].Vertices) <= 0.40 * unitsPerM)
                                                        addRoute(state.Routes[ri]);
                                                }
                                                matchedByXData = true;
                                            }
                                        }
                                    }
                                }
                                if (matchedByXData) continue;

                                // Handle lookup fallback
                                bool matchedHandle = false;
                                for (int ri = 0; ri < state.Routes.Count; ri++)
                                {
                                    ShopRouteRecord r = state.Routes[ri];
                                    if (string.Equals(r.BlockHandle, hStr, StringComparison.OrdinalIgnoreCase) ||
                                        r.SpanHandles.Contains(hStr) || r.FittingHandles.Contains(hStr) ||
                                        r.TagHandles.Contains(hStr) || r.CrossingArcHandles.Contains(hStr))
                                    {
                                        addRoute(r);
                                        matchedHandle = true;
                                    }
                                    for (int bi = 0; bi < r.Boxes.Count; bi++)
                                    {
                                        if (string.Equals(r.Boxes[bi].BlockHandle, hStr, StringComparison.OrdinalIgnoreCase))
                                        {
                                            addRoute(r);
                                            matchedHandle = true;
                                        }
                                    }
                                }
                                if (!matchedHandle)
                                {
                                    if (ent is BlockReference)
                                    {
                                        Point3d p = ((BlockReference)ent).Position;
                                        selectedNonShopPts.Add(new Point2d(p.X, p.Y));
                                    }
                                    else if (ent is Polyline && ((Polyline)ent).NumberOfVertices >= 2)
                                    {
                                        Polyline pl = (Polyline)ent;
                                        Point3d mid = pl.GetPointAtDist(pl.Length * 0.5);
                                        selectedNonShopPts.Add(new Point2d(mid.X, mid.Y));
                                    }
                                }
                            }
                            tr.Commit();
                        }
                    }
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ReadImpliedSel", ex); }
            }

            // 2. If selection only picked nearby lamps/switches/lines, match routes touching those points
            if (matchedRoutes.Count == 0 && selectedNonShopPts.Count > 0)
            {
                for (int pi = 0; pi < selectedNonShopPts.Count; pi++)
                {
                    ShopRouteRecord nearRoute = FindBestShopRouteTarget(db, state, null, selectedNonShopPts[pi], null, null);
                    if (nearRoute != null && PointDistanceToPolylineVertices(selectedNonShopPts[pi], nearRoute.Vertices) <= 0.65 * unitsPerM)
                        addRoute(nearRoute);
                }
            }

            // 3. Explicit args match (route_id, panel/circuit, or x/y)
            if (matchedRoutes.Count == 0 && !string.IsNullOrWhiteSpace(reqRouteId))
            {
                addRoute(FindBestShopRouteTarget(db, state, reqRouteId, nearPt, reqPanel, reqCircuit));
            }
            if (matchedRoutes.Count == 0 && !string.IsNullOrWhiteSpace(reqCircuit))
            {
                for (int ri = 0; ri < state.Routes.Count; ri++)
                {
                    ShopRouteRecord r = state.Routes[ri];
                    bool panOk = string.IsNullOrWhiteSpace(reqPanel) ||
                                 string.Equals(r.Config.PanelName, reqPanel.Trim(), StringComparison.OrdinalIgnoreCase);
                    if (panOk && string.Equals(r.Config.CircuitName, reqCircuit.Trim(), StringComparison.OrdinalIgnoreCase))
                        addRoute(r);
                }
            }
            if (matchedRoutes.Count == 0 && nearPt.HasValue)
            {
                addRoute(FindBestShopRouteTarget(db, state, null, nearPt, reqPanel, reqCircuit));
            }

            if (matchedRoutes.Count == 0)
            {
                return Err("لم يتم تحديد أي لينية أو بوكس/ماسورة تابعة لها. اختر الماسورة أو أي بوكس/كشاف على اللينية أولاً ثم أعد الحصر.");
            }

            // 4. Gather ALL handles & connected CAD luminaires/switches/devices belonging to matchedRoutes
            HashSet<ObjectId> selectIdSet = new HashSet<ObjectId>();
            List<Point2d> routeAnchors = new List<Point2d>();
            HashSet<string> circuitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int ri = 0; ri < matchedRoutes.Count; ri++)
            {
                ShopRouteRecord r = matchedRoutes[ri];
                RecomputeRouteTotals(r);
                circuitKeys.Add((r.Config.PanelName ?? "") + "/" + (r.Config.CircuitName ?? ""));
                if (r.Vertices != null)
                {
                    for (int vi = 0; vi < r.Vertices.Count; vi++) routeAnchors.Add(r.Vertices[vi]);
                }
                for (int bi = 0; bi < r.Boxes.Count; bi++)
                {
                    routeAnchors.Add(new Point2d(r.Boxes[bi].X, r.Boxes[bi].Y));
                }
            }

            // Include sibling sub-branches sharing same circuit name if one was selected? Only include TrayFittings touching matchedRoutes
            List<ShopTrayFittingRecord> matchedTrayFittings = new List<ShopTrayFittingRecord>();
            for (int fi = 0; fi < state.TrayFittings.Count; fi++)
            {
                ShopTrayFittingRecord tf = state.TrayFittings[fi];
                if (tf == null) continue;
                Point2d fPt = new Point2d(tf.X, tf.Y);
                for (int ri = 0; ri < matchedRoutes.Count; ri++)
                {
                    if (IsCarrierTrayOrLadder(matchedRoutes[ri].Config.CarrierKind) &&
                        PointDistanceToPolylineVertices(fPt, matchedRoutes[ri].Vertices) <= 0.40 * unitsPerM)
                    {
                        matchedTrayFittings.Add(tf);
                        break;
                    }
                }
            }

            List<ShopDeviceRecord> matchedDevices = new List<ShopDeviceRecord>();
            for (int di = 0; di < state.Devices.Count; di++)
            {
                ShopDeviceRecord dev = state.Devices[di];
                if (dev == null) continue;
                string ck = (dev.PanelName ?? "") + "/" + (dev.CircuitName ?? "");
                bool sameCirc = !string.IsNullOrWhiteSpace(dev.CircuitName) && circuitKeys.Contains(ck);
                bool nearRoute = false;
                Point2d dp = new Point2d(dev.X, dev.Y);
                for (int ri = 0; ri < matchedRoutes.Count; ri++)
                {
                    if (PointDistanceToPolylineVertices(dp, matchedRoutes[ri].Vertices) <= 0.38 * unitsPerM)
                    {
                        nearRoute = true;
                        break;
                    }
                }
                if (sameCirc || nearRoute) matchedDevices.Add(dev);
            }

            int connectedLuminaires = 0;
            int connectedSwitches = 0;
            int connectedSockets = 0;
            List<string> selectedHandlesOut = new List<string>();
            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            int boqRowsCountOut = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Action<string> addHandleId = delegate(string hStr)
                {
                    if (string.IsNullOrWhiteSpace(hStr)) return;
                    long hv;
                    ObjectId oid;
                    if (!long.TryParse(hStr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hv)) return;
                    if (!db.TryGetObjectId(new Handle(hv), out oid) || oid.IsNull || oid.IsErased) return;
                    Entity e = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                    if (e != null && !e.IsErased && selectIdSet.Add(oid))
                        selectedHandlesOut.Add(hStr);
                };

                for (int ri = 0; ri < matchedRoutes.Count; ri++)
                {
                    ShopRouteRecord r = matchedRoutes[ri];
                    addHandleId(r.BlockHandle);
                    for (int i = 0; i < r.SpanHandles.Count; i++) addHandleId(r.SpanHandles[i]);
                    for (int i = 0; i < r.FittingHandles.Count; i++) addHandleId(r.FittingHandles[i]);
                    for (int i = 0; i < r.TagHandles.Count; i++) addHandleId(r.TagHandles[i]);
                    for (int i = 0; i < r.CrossingArcHandles.Count; i++) addHandleId(r.CrossingArcHandles[i]);
                    for (int i = 0; i < r.Boxes.Count; i++) addHandleId(r.Boxes[i].BlockHandle);
                }
                for (int fi = 0; fi < matchedTrayFittings.Count; fi++)
                {
                    for (int hi = 0; hi < matchedTrayFittings[fi].EntityHandles.Count; hi++)
                        addHandleId(matchedTrayFittings[fi].EntityHandles[hi]);
                }
                for (int di = 0; di < matchedDevices.Count; di++)
                    addHandleId(matchedDevices[di].BlockHandle);

                // Scan connected E-LTG-FIXT / E-LTG-SW / E-PWR-SOCK blocks near route boxes & vertices
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                double matchRad = 0.35 * unitsPerM;
                int scanned = 0;
                foreach (ObjectId oid in ms)
                {
                    if (++scanned > 45000) break;
                    if (oid.IsErased || selectIdSet.Contains(oid)) continue;
                    BlockReference br = tr.GetObject(oid, OpenMode.ForRead, false) as BlockReference;
                    if (br == null || br.IsErased) continue;
                    string lyr = (br.Layer ?? "").ToUpperInvariant();
                    string bName = (br.Name ?? "").ToUpperInvariant();
                    bool isLum = lyr.Contains("LTG-FIXT") || bName.Contains("LED_") || bName.Contains("DOWNLIGHT") || bName.Contains("PANEL");
                    bool isSw = lyr.Contains("LTG-SW") || bName.Contains("EL_SW");
                    bool isSock = lyr.Contains("PWR-SOCK") || bName.Contains("SOCK");
                    if (!isLum && !isSw && !isSock) continue;

                    Point2d bp = new Point2d(br.Position.X, br.Position.Y);
                    bool nearAny = false;
                    for (int ai = 0; ai < routeAnchors.Count; ai++)
                    {
                        if (bp.GetDistanceTo(routeAnchors[ai]) <= matchRad) { nearAny = true; break; }
                    }
                    if (!nearAny)
                    {
                        for (int ri = 0; ri < matchedRoutes.Count; ri++)
                        {
                            if (PointDistanceToPolylineVertices(bp, matchedRoutes[ri].Vertices) <= matchRad) { nearAny = true; break; }
                        }
                    }
                    if (nearAny && selectIdSet.Add(oid))
                    {
                        selectedHandlesOut.Add(br.Handle.ToString());
                        if (isLum) connectedLuminaires++;
                        else if (isSw) connectedSwitches++;
                        else if (isSock) connectedSockets++;
                    }
                }

                // 5. Build dedicated single-circuit BOQ Sheet & render onto ShopRouteBoqLayer (_AI_SHOP_ROUTE_BOQ)
                List<string> circList = new List<string>(circuitKeys);
                ExcelSheetData circSheet = new ExcelSheetData();
                circSheet.Title = "حصر خاص باللينية: " + string.Join(" + ", circList.ToArray());
                circSheet.SheetName = "Circuit BOQ";
                circSheet.Headers = new List<string> { "م", "الفئة", "البند والتوصيف الفني", "الكمية", "الوحدة" };

                Dictionary<string, double> qtyMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, string> unitMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, string> catMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                for (int ri = 0; ri < matchedRoutes.Count; ri++)
                {
                    ShopRouteRecord r = matchedRoutes[ri];
                    string carrierDesc = r.Config.FormatCarrierSummary();
                    bool isDirect = string.Equals(r.Config.CarrierKind, "direct_cable", StringComparison.OrdinalIgnoreCase);
                    bool isFlexRoute = string.Equals(r.Config.CarrierKind, "conduit", StringComparison.OrdinalIgnoreCase) &&
                                       string.Equals(r.Config.ConduitType, "Flexible", StringComparison.OrdinalIgnoreCase);
                    if (!isDirect)
                    {
                        if (isFlexRoute)
                            AccumulateMat(qtyMap, unitMap, catMap, string.Format(CultureInfo.InvariantCulture, "ماسورة فليكسبل {0:0}mm", r.Config.ConduitDiameterMm), r.TotalHorizontalM + r.TotalVerticalDropM, "م.ط", "مواسير/حوامل");
                        else
                        {
                            AccumulateMat(qtyMap, unitMap, catMap, "أعواد/أطوال: " + carrierDesc, r.TotalSticksWithOffcutReuse, "عود", "مواسير/حوامل");
                            AccumulateMat(qtyMap, unitMap, catMap, "الطول الصافي: " + carrierDesc, r.TotalHorizontalM, "م.ط", "مواسير/حوامل");
                        }
                        if (!isFlexRoute && r.FlexibleConduitM > 1e-3)
                            AccumulateMat(qtyMap, unitMap, catMap, string.Format(CultureInfo.InvariantCulture, "فليكسبل {0:0}mm", r.Config.FlexibleDiameterMm), r.FlexibleConduitM, "م.ط", "مواسير/حوامل");
                        if (r.TotalCouplings > 0)
                            AccumulateMat(qtyMap, unitMap, catMap, "جلبة وصل: " + carrierDesc, r.TotalCouplings, "حبة", "إكسسوارات");
                        if (r.TotalElbows > 0)
                            AccumulateMat(qtyMap, unitMap, catMap, "كوع دوران: " + carrierDesc, r.TotalElbows, "حبة", "إكسسوارات");
                        if (r.TotalBoxAdapters > 0)
                            AccumulateMat(qtyMap, unitMap, catMap, "كونيكتور علب: " + carrierDesc, r.TotalBoxAdapters, "حبة", "إكسسوارات");
                        if (r.TotalClamps > 0)
                            AccumulateMat(qtyMap, unitMap, catMap, "شداد/قفيز تثبيت: " + carrierDesc, r.TotalClamps, "حبة", "تثبيت");
                    }
                    if (!string.Equals(r.Config.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase) && r.TotalConductorRunM > 1e-3)
                    {
                        AccumulateMat(qtyMap, unitMap, catMap,
                            (string.Equals(r.Config.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase) ? "كابل: " : "أسلاك: ") + r.Config.FormatConductorSummary(),
                            r.TotalConductorRunM, "م.ط", "كابلات وأسلاك");
                    }
                    for (int bi = 0; bi < r.Boxes.Count; bi++)
                    {
                        AccumulateMat(qtyMap, unitMap, catMap, r.Boxes[bi].BoxLabelAr, 1.0, "حبة", "علب وبوكسات");
                    }
                }
                for (int fi = 0; fi < matchedTrayFittings.Count; fi++)
                {
                    AccumulateMat(qtyMap, unitMap, catMap, matchedTrayFittings[fi].LabelAr, 1.0, "حبة", "إكسسوارات تراي");
                }
                for (int di = 0; di < matchedDevices.Count; di++)
                {
                    ShopDeviceRecord dv = matchedDevices[di];
                    AccumulateMat(qtyMap, unitMap, catMap, dv.LabelAr, dv.Count, "حبة", "كشافات وأجهزة");
                }
                if (connectedLuminaires > 0)
                    AccumulateMat(qtyMap, unitMap, catMap, "كشافات إنارة متصلة باللينية", connectedLuminaires, "حبة", "كشافات وأجهزة");
                if (connectedSwitches > 0)
                    AccumulateMat(qtyMap, unitMap, catMap, "مفاتيح إنارة متصلة باللينية", connectedSwitches, "حبة", "كشافات وأجهزة");
                if (connectedSockets > 0)
                    AccumulateMat(qtyMap, unitMap, catMap, "برايز/مخارج قوى متصلة باللينية", connectedSockets, "حبة", "كشافات وأجهزة");

                int idxNo = 1;
                foreach (KeyValuePair<string, double> kv in qtyMap)
                {
                    double qVal = Math.Round(kv.Value, 2);
                    if (qVal <= 0.0) continue;
                    string cat = catMap.ContainsKey(kv.Key) ? catMap[kv.Key] : "مواد";
                    string un = unitMap.ContainsKey(kv.Key) ? unitMap[kv.Key] : "حبة";
                    string qTxt = Math.Abs(qVal - Math.Round(qVal)) < 0.005
                        ? ((int)Math.Round(qVal)).ToString(CultureInfo.InvariantCulture)
                        : qVal.ToString("0.00", CultureInfo.InvariantCulture);
                    circSheet.Rows.Add(new List<string>
                    {
                        (idxNo++).ToString(CultureInfo.InvariantCulture),
                        cat,
                        kv.Key,
                        qTxt,
                        un
                    });
                }

                Extents3d? mainExt = ComputeShopMainDrawingExtents(ms, tr);
                RenderStyledScheduleTable(
                    doc, db, ms, tr, circSheet, ShopRouteBoqLayer,
                    true, "outside_right", null, null, mainExt, created, erased);
                boqRowsCountOut = circSheet.Rows.Count;
                db.UpdateExt(false);
                tr.Commit();
            }

            if (ed != null && selectIdSet.Count > 0)
            {
                try
                {
                    ObjectId[] arr = new ObjectId[selectIdSet.Count];
                    selectIdSet.CopyTo(arr);
                    ed.SetImpliedSelection(arr);
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.SetRouteSelection", ex); }
            }

            Dictionary<string, object> result = new Dictionary<string, object>
            {
                { "ok", true },
                { "selected_routes_count", matchedRoutes.Count },
                { "selected_entities_count", selectIdSet.Count },
                { "circuits", new List<string>(circuitKeys) },
                { "connected_luminaires_count", connectedLuminaires },
                { "connected_switches_count", connectedSwitches },
                { "connected_sockets_count", connectedSockets },
                { "tray_fittings_count", matchedTrayFittings.Count },
                { "boq_rows_count", boqRowsCountOut },
                { "table_layer", ShopRouteBoqLayer },
                { "selected_handles", selectedHandlesOut }
            };
            return result;
        }

        internal static bool TrySplitShopRouteAtPoint(
            Document doc,
            string routeId,
            Point2d clickPt,
            out ShopRouteRecord partA,
            out ShopRouteRecord partB,
            out string statusMsg)
        {
            return TrySplitShopRouteAtPoint(doc, routeId, clickPt, true, out partA, out partB, out statusMsg);
        }

        internal static bool TrySplitShopRouteAtPoint(
            Document doc,
            string routeId,
            Point2d clickPt,
            bool updateBoq,
            out ShopRouteRecord partA,
            out ShopRouteRecord partB,
            out string statusMsg)
        {
            partA = null;
            partB = null;
            statusMsg = "";
            if (doc == null || doc.Database == null)
            {
                statusMsg = "لا توجد لوحة أوتوكاد مفتوحة.";
                return false;
            }
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            if (state.Routes.Count == 0)
            {
                statusMsg = "لا توجد مسارات شوب دروينج مسجلة لفصلها.";
                return false;
            }

            ShopRouteRecord target = !string.IsNullOrWhiteSpace(routeId)
                ? FindBestShopRouteTarget(db, state, routeId, clickPt, null, null)
                : FindBestShopRouteTarget(db, state, null, clickPt, null, null);
            if (target == null || target.Vertices == null || target.Vertices.Count < 2)
            {
                statusMsg = "لم يتم العثور على مسار شوب دروينج قريب من نقطة الفصل.";
                return false;
            }

            // Project click point onto actual route vertices (or curved span polyline mapped to spine segments)
            List<Point2d> spine = target.Vertices;
            int bestSeg = 0;
            Point2d splitPt = spine[0];
            double bestDistSq = double.MaxValue;
            double totalSpineLen = 0.0;
            List<double> cumLen = new List<double> { 0.0 };

            for (int si = 0; si < spine.Count - 1; si++)
            {
                Point2d a = spine[si];
                Point2d b = spine[si + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double segLen = Math.Sqrt(dx * dx + dy * dy);
                totalSpineLen += segLen;
                cumLen.Add(totalSpineLen);
                if (segLen < 1e-6) continue;
                double t = Math.Max(0.0, Math.Min(1.0, ((clickPt.X - a.X) * dx + (clickPt.Y - a.Y) * dy) / (segLen * segLen)));
                Point2d cand = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d2 = (cand.X - clickPt.X) * (cand.X - clickPt.X) + (cand.Y - clickPt.Y) * (cand.Y - clickPt.Y);
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestSeg = si;
                    splitPt = cand;
                }
            }

            // Also check curved filleted geometry distance if user clicked directly on a smooth elbow curve
            bool clickedOnFilletCorner = false;
            try
            {
                bool rIsTray = IsCarrierTrayOrLadder(target.Config.CarrierKind);
                double bendU = GetEffectiveRouteBendM(target.Config, rIsTray) * unitsPerM;
                int e90, e45, eO; List<Point2d> ec; List<double> ea;
                using (Polyline curvPl = BuildFilletedRoutePolyline(spine, target.SegmentBulges, bendU, "0", 30, null, target.Config.ElbowStyle, out e90, out e45, out eO, out ec, out ea))
                {
                    if (curvPl.NumberOfVertices >= 2)
                    {
                        Point3d cp = curvPl.GetClosestPointTo(new Point3d(clickPt.X, clickPt.Y, 0.0), false);
                        double curveDist = cp.DistanceTo(new Point3d(clickPt.X, clickPt.Y, 0.0));
                        if (curveDist * curveDist < bestDistSq * 0.85 || (target.SegmentBulges != null && target.SegmentBulges.Count > 0))
                        {
                            Point2d cp2 = new Point2d(cp.X, cp.Y);
                            bool hasBulges = target.SegmentBulges != null && target.SegmentBulges.Count > 0;
                            if (!hasBulges)
                            {
                                for (int ci = 1; ci < spine.Count - 1; ci++)
                                {
                                    if (spine[ci].GetDistanceTo(cp2) <= Math.Max(bendU * 1.4, 0.35 * unitsPerM))
                                    {
                                        splitPt = spine[ci];
                                        bestSeg = ci - 1;
                                        clickedOnFilletCorner = true;
                                        break;
                                    }
                                }
                            }
                            if (!clickedOnFilletCorner)
                            {
                                splitPt = cp2;
                                try
                                {
                                    double prm = curvPl.GetParameterAtPoint(cp);
                                    int cSeg = Math.Max(0, Math.Min(spine.Count - 2, (int)Math.Floor(prm)));
                                    if (hasBulges && cSeg < target.SegmentBulges.Count && Math.Abs(target.SegmentBulges[cSeg]) > 1e-4)
                                        bestSeg = cSeg;
                                }
                                catch { }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.SplitCurveProject", ex); }

            double endTolU = Math.Max(0.05 * unitsPerM, 1e-3);
            double splitStationU = cumLen[bestSeg] + spine[bestSeg].GetDistanceTo(splitPt);
            if (splitStationU <= endTolU || splitStationU >= totalSpineLen - endTolU)
            {
                statusMsg = "نقطة الفصل قريبة جداً من بداية أو نهاية المسار. اضغط داخل منتصف المسار أو على الكيرف.";
                return false;
            }

            List<Point2d> vertsA = new List<Point2d>();
            List<double> bulgesA = new List<double>();
            List<Point2d> vertsB = new List<Point2d>();
            List<double> bulgesB = new List<double>();

            double segOrigLen = spine[bestSeg].GetDistanceTo(spine[bestSeg + 1]);
            double splitOrigBulge = (target.SegmentBulges != null && bestSeg < target.SegmentBulges.Count) ? target.SegmentBulges[bestSeg] : 0.0;
            double frac = Math.Abs(splitOrigBulge) > 1e-4
                ? ComputeArcSweepFraction(spine[bestSeg], spine[bestSeg + 1], splitOrigBulge, splitPt)
                : (segOrigLen > 1e-6 ? Math.Max(0.05, Math.Min(0.95, spine[bestSeg].GetDistanceTo(splitPt) / segOrigLen)) : 0.5);
            double bA = Math.Abs(splitOrigBulge) > 1e-4 ? Math.Tan(Math.Atan(splitOrigBulge) * frac) : 0.0;
            double bB = Math.Abs(splitOrigBulge) > 1e-4 ? Math.Tan(Math.Atan(splitOrigBulge) * (1.0 - frac)) : 0.0;

            for (int i = 0; i <= bestSeg; i++)
            {
                vertsA.Add(spine[i]);
                double sb = (target.SegmentBulges != null && i < target.SegmentBulges.Count) ? target.SegmentBulges[i] : 0.0;
                bulgesA.Add(i == bestSeg ? bA : sb);
            }
            if (vertsA[vertsA.Count - 1].GetDistanceTo(splitPt) > 1e-3)
            {
                vertsA.Add(splitPt);
                bulgesA.Add(0.0);
            }

            vertsB.Add(splitPt);
            bulgesB.Add(bB);
            for (int i = bestSeg + 1; i < spine.Count; i++)
            {
                if (vertsB[vertsB.Count - 1].GetDistanceTo(spine[i]) > 1e-3)
                {
                    vertsB.Add(spine[i]);
                    double sb = (target.SegmentBulges != null && i < target.SegmentBulges.Count) ? target.SegmentBulges[i] : 0.0;
                    bulgesB.Add(sb);
                }
            }

            if (vertsA.Count < 2 || vertsB.Count < 2)
            {
                statusMsg = "تعذر تقسيم المسار عند هذه النقطة.";
                return false;
            }

            List<ShopBoxNodeRecord> boxesA = new List<ShopBoxNodeRecord>();
            List<ShopBoxNodeRecord> boxesB = new List<ShopBoxNodeRecord>();
            if (target.Boxes != null)
            {
                for (int bi = 0; bi < target.Boxes.Count; bi++)
                {
                    ShopBoxNodeRecord bx = target.Boxes[bi];
                    if (bx == null) continue;
                    double stU = bx.StationAlongRouteUnits > 0.0
                        ? bx.StationAlongRouteUnits
                        : ComputeStationAlongVertices(spine, new Point2d(bx.X, bx.Y));
                    if (stU <= splitStationU + 1e-3)
                        boxesA.Add(bx);
                    else
                        boxesB.Add(bx);
                }
            }

            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            using (Transaction trDel = db.TransactionManager.StartTransaction())
            {
                EraseHandlesSafe(db, trDel, target.SpanHandles, erased);
                EraseHandlesSafe(db, trDel, target.FittingHandles, erased);
                EraseHandlesSafe(db, trDel, target.TagHandles, erased);
                EraseHandlesSafe(db, trDel, target.CrossingArcHandles, erased);
                if (!string.IsNullOrEmpty(target.BlockHandle))
                    EraseHandlesSafe(db, trDel, new string[] { target.BlockHandle }, erased);
                trDel.Commit();
            }

            target.Vertices = vertsA;
            target.SegmentBulges = bulgesA;
            target.Boxes = boxesA;
            target.SpanHandles.Clear();
            target.FittingHandles.Clear();
            target.TagHandles.Clear();
            target.CrossingArcHandles.Clear();
            target.VisualBreakIntervalsM.Clear();
            target.BlockHandle = "";

            ShopRouteRecord second = new ShopRouteRecord();
            second.RouteId = Guid.NewGuid().ToString("N").Substring(0, 8);
            second.CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            second.Config = target.Config.Clone();
            second.Config.RouteId = second.RouteId;
            if (!string.IsNullOrWhiteSpace(second.Config.CircuitName) && !second.Config.CircuitName.EndsWith("-B", StringComparison.OrdinalIgnoreCase))
                second.Config.CircuitName = second.Config.CircuitName + "-B";
            second.Vertices = vertsB;
            second.SegmentBulges = bulgesB;
            second.Boxes = boxesB;

            int origIdx = state.Routes.IndexOf(target);
            if (origIdx >= 0 && origIdx + 1 <= state.Routes.Count)
                state.Routes.Insert(origIdx + 1, second);
            else
                state.Routes.Add(second);

            MaterializeShopRouteInDwg(doc, target, true, false, created, erased, true);
            MaterializeShopRouteInDwg(doc, second, true, updateBoq, created, erased, true);

            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Split Route into 2 Independent Parts (" + target.Config.PanelName + "/" + target.Config.CircuitName + ")",
                CreatedIds = created,
                ErasedIds = erased
            });

            partA = target;
            partB = second;
            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم فصل المسار بنجاح إلى جزئين مستقلين: [{0} بطول {1:0.00}م] و [{2} بطول {3:0.00}م] مع تحديث الحصر BOQ.",
                target.Config.CircuitName, target.TotalHorizontalM,
                second.Config.CircuitName, second.TotalHorizontalM);
            return true;
        }

        private static double ComputeStationAlongVertices(List<Point2d> verts, Point2d pt)
        {
            if (verts == null || verts.Count < 2) return 0.0;
            double bestD2 = double.MaxValue;
            double bestStation = 0.0;
            double cum = 0.0;
            for (int i = 0; i < verts.Count - 1; i++)
            {
                Point2d a = verts[i];
                Point2d b = verts[i + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-6)
                {
                    double t = Math.Max(0.0, Math.Min(1.0, ((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / (len * len)));
                    Point2d p = new Point2d(a.X + t * dx, a.Y + t * dy);
                    double d2 = (p.X - pt.X) * (p.X - pt.X) + (p.Y - pt.Y) * (p.Y - pt.Y);
                    if (d2 < bestD2)
                    {
                        bestD2 = d2;
                        bestStation = cum + t * len;
                    }
                }
                cum += len;
            }
            return bestStation;
        }

        internal static int TryRecoverNativeBreakRoutes(Document doc, List<ObjectId> createdIds, List<ObjectId> erasedIds)
        {
            if (doc == null || doc.Database == null) return 0;
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            if (state.Routes.Count == 0) return 0;

            HashSet<string> knownSpanHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int ri = 0; ri < state.Routes.Count; ri++)
            {
                ShopRouteRecord rr = state.Routes[ri];
                if (rr.SpanHandles == null) continue;
                for (int si = 0; si < rr.SpanHandles.Count; si++)
                {
                    if (!string.IsNullOrWhiteSpace(rr.SpanHandles[si]))
                        knownSpanHandles.Add(rr.SpanHandles[si].Trim());
                }
            }

            Autodesk.AutoCAD.Runtime.RXClass polyRx = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Polyline));
            List<KeyValuePair<ObjectId, List<Point2d>>> orphanPolys = new List<KeyValuePair<ObjectId, List<Point2d>>>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                BlockTableRecord ms = tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead) as BlockTableRecord;
                foreach (ObjectId oid in ms)
                {
                    if (oid.IsNull || oid.IsErased || !oid.ObjectClass.IsDerivedFrom(polyRx)) continue;
                    Polyline pl = tr.GetObject(oid, OpenMode.ForRead, false) as Polyline;
                    if (pl == null || pl.IsErased || pl.NumberOfVertices < 2) continue;
                    if (!string.Equals(pl.Layer, ShopRouteLayer, StringComparison.OrdinalIgnoreCase)) continue;
                    string hStr = pl.Handle.ToString();
                    if (knownSpanHandles.Contains(hStr)) continue;

                    List<Point2d> pts = new List<Point2d>();
                    for (int vi = 0; vi < pl.NumberOfVertices; vi++)
                        pts.Add(pl.GetPoint2dAt(vi));
                    orphanPolys.Add(new KeyValuePair<ObjectId, List<Point2d>>(oid, pts));
                }
                tr.Commit();
            }

            if (orphanPolys.Count == 0) return 0;

            double matchTol = Math.Max(0.25 * unitsPerM, 1e-2);
            double endTol = Math.Max(0.15 * unitsPerM, 1e-2);
            List<ShopRouteRecord> snapshot = new List<ShopRouteRecord>(state.Routes);
            int recovered = 0;

            for (int oi = 0; oi < orphanPolys.Count; oi++)
            {
                ObjectId orphanId = orphanPolys[oi].Key;
                List<Point2d> opts = orphanPolys[oi].Value;
                if (opts.Count < 2) continue;
                Point2d oStart = opts[0];
                Point2d oEnd = opts[opts.Count - 1];
                Point2d oMid = opts[opts.Count / 2];

                ShopRouteRecord matchedRoute = null;
                double bestErr = double.MaxValue;
                for (int ri = 0; ri < snapshot.Count; ri++)
                {
                    ShopRouteRecord cand = snapshot[ri];
                    if (cand.Vertices == null || cand.Vertices.Count < 2) continue;
                    double dS = DistanceToPolylineSegments(cand.Vertices, oStart);
                    double dE = DistanceToPolylineSegments(cand.Vertices, oEnd);
                    double dM = DistanceToPolylineSegments(cand.Vertices, oMid);
                    double err = Math.Max(dS, Math.Max(dE, dM));
                    if (err <= matchTol && err < bestErr)
                    {
                        bestErr = err;
                        matchedRoute = cand;
                    }
                }

                if (matchedRoute == null) continue;

                Point2d rStart = matchedRoute.Vertices[0];
                Point2d rEnd = matchedRoute.Vertices[matchedRoute.Vertices.Count - 1];
                Point2d splitPt;
                bool startInterior = oStart.GetDistanceTo(rStart) > endTol && oStart.GetDistanceTo(rEnd) > endTol;
                bool endInterior = oEnd.GetDistanceTo(rStart) > endTol && oEnd.GetDistanceTo(rEnd) > endTol;
                if (startInterior && !endInterior) splitPt = oStart;
                else if (endInterior && !startInterior) splitPt = oEnd;
                else if (startInterior) splitPt = oStart;
                else splitPt = oMid;

                try
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        Entity ent = tr.GetObject(orphanId, OpenMode.ForWrite, false) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                        tr.Commit();
                    }
                }
                catch { }

                ShopRouteRecord partA;
                ShopRouteRecord partB;
                string splitMsg;
                if (TrySplitShopRouteAtPoint(doc, matchedRoute.RouteId, splitPt, out partA, out partB, out splitMsg))
                {
                    recovered++;
                    snapshot = new List<ShopRouteRecord>(GetOrLoadShopState(db).Routes);
                }
            }

            return recovered;
        }

        private static double DistanceToPolylineSegments(List<Point2d> verts, Point2d pt)
        {
            if (verts == null || verts.Count < 2) return double.MaxValue;
            double best = double.MaxValue;
            for (int i = 0; i < verts.Count - 1; i++)
            {
                Point2d a = verts[i];
                Point2d b = verts[i + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double len2 = dx * dx + dy * dy;
                double t = len2 > 1e-12 ? Math.Max(0.0, Math.Min(1.0, ((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / len2)) : 0.0;
                Point2d proj = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = proj.GetDistanceTo(pt);
                if (d < best) best = d;
            }
            return best;
        }

        internal static double ComputeThreePointArcBulge(Point2d pStart, Point2d pMid, Point2d pEnd)
        {
            double ax = pStart.X, ay = pStart.Y;
            double bx = pMid.X, by = pMid.Y;
            double cx = pEnd.X, cy = pEnd.Y;
            double d = 2.0 * (ax * (by - cy) + bx * (cy - ay) + cx * (ay - by));
            if (Math.Abs(d) < 1e-8) return 0.0; // collinear -> straight line

            double a2 = ax * ax + ay * ay;
            double b2 = bx * bx + by * by;
            double c2 = cx * cx + cy * cy;
            double ux = (a2 * (by - cy) + b2 * (cy - ay) + c2 * (ay - by)) / d;
            double uy = (a2 * (cx - bx) + b2 * (ax - cx) + c2 * (bx - ax)) / d;

            double aStart = Math.Atan2(ay - uy, ax - ux);
            double aMid = Math.Atan2(by - uy, bx - ux);
            double aEnd = Math.Atan2(cy - uy, cx - ux);

            // Check orientation: is cross product > 0 (CCW) or < 0 (CW)?
            bool isCcw = ((bx - ax) * (cy - ay) - (by - ay) * (cx - ax)) > 0.0;
            double sweep = isCcw ? (aEnd - aStart) : (aStart - aEnd);
            while (sweep <= 0.0) sweep += 2.0 * Math.PI;
            while (sweep > 2.0 * Math.PI) sweep -= 2.0 * Math.PI;

            double midDelta = isCcw ? (aMid - aStart) : (aStart - aMid);
            while (midDelta < 0.0) midDelta += 2.0 * Math.PI;
            while (midDelta >= 2.0 * Math.PI) midDelta -= 2.0 * Math.PI;
            if (midDelta > sweep)
                sweep = 2.0 * Math.PI - sweep;

            double bulge = Math.Tan(sweep * 0.25);
            return isCcw ? bulge : -bulge;
        }

        private static double ComputeArcSweepFraction(Point2d pA, Point2d pB, double bulge, Point2d pt)
        {
            if (Math.Abs(bulge) < 1e-4) return 0.5;
            double dx = pB.X - pA.X, dy = pB.Y - pA.Y;
            double chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord < 1e-6) return 0.5;
            double halfC = chord * 0.5;
            double nx = -dy / chord, ny = dx / chord;
            double cotHalf = (1.0 - bulge * bulge) / (2.0 * bulge);
            double cx = (pA.X + pB.X) * 0.5 + nx * halfC * cotHalf;
            double cy = (pA.Y + pB.Y) * 0.5 + ny * halfC * cotHalf;

            double a0 = Math.Atan2(pA.Y - cy, pA.X - cx);
            double aP = Math.Atan2(pt.Y - cy, pt.X - cx);
            double totalSweep = 4.0 * Math.Atan(bulge);
            double delta = aP - a0;
            if (totalSweep > 0)
            {
                while (delta < 0) delta += 2.0 * Math.PI;
                while (delta > 2.0 * Math.PI) delta -= 2.0 * Math.PI;
            }
            else
            {
                while (delta > 0) delta -= 2.0 * Math.PI;
                while (delta < -2.0 * Math.PI) delta += 2.0 * Math.PI;
            }
            double frac = delta / totalSweep;
            return Math.Max(0.05, Math.Min(0.95, frac));
        }

        internal static bool TryCreateRouteFromCadCurve(
            Document doc,
            ObjectId curveId,
            Point2d? sideClickPt,
            double? explicitOffsetM,
            ShopRouteConfig cfg,
            bool updateBoq,
            out ShopRouteRecord outRoute,
            out string statusMsg)
        {
            outRoute = null;
            statusMsg = "";
            if (doc == null || doc.Database == null || curveId.IsNull || curveId.IsErased)
            {
                statusMsg = "لم يتم تحديد خط أو منحنى صالح.";
                return false;
            }
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);

            List<Point2d> verts = new List<Point2d>();
            List<double> bulges = new List<double>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Curve srcCurve = tr.GetObject(curveId, OpenMode.ForRead, false) as Curve;
                if (srcCurve == null || srcCurve.IsErased)
                {
                    statusMsg = "العنصر المختار ليس خطاً أو منحنى صالحاً.";
                    return false;
                }

                Curve targetCurve = srcCurve;
                Curve offsetOwned = null;
                try
                {
                    double offsetDistU = 0.0;
                    if (explicitOffsetM.HasValue && Math.Abs(explicitOffsetM.Value) > 1e-4)
                        offsetDistU = Math.Abs(explicitOffsetM.Value) * unitsPerM;
                    else if (sideClickPt.HasValue)
                    {
                        Point3d cp = srcCurve.GetClosestPointTo(new Point3d(sideClickPt.Value.X, sideClickPt.Value.Y, 0.0), false);
                        offsetDistU = cp.DistanceTo(new Point3d(sideClickPt.Value.X, sideClickPt.Value.Y, 0.0));
                    }

                    if (offsetDistU > 0.02 * unitsPerM)
                    {
                        DBObjectCollection candPos = null;
                        DBObjectCollection candNeg = null;
                        try { candPos = srcCurve.GetOffsetCurves(offsetDistU); } catch { }
                        try { candNeg = srcCurve.GetOffsetCurves(-offsetDistU); } catch { }

                        Curve bestOff = null;
                        double bestOffDist = double.MaxValue;
                        foreach (DBObjectCollection col in new DBObjectCollection[] { candPos, candNeg })
                        {
                            if (col == null) continue;
                            foreach (DBObject dbo in col)
                            {
                                Curve cc = dbo as Curve;
                                if (cc == null) { dbo.Dispose(); continue; }
                                if (sideClickPt.HasValue)
                                {
                                    Point3d cp = cc.GetClosestPointTo(new Point3d(sideClickPt.Value.X, sideClickPt.Value.Y, 0.0), false);
                                    double d = cp.DistanceTo(new Point3d(sideClickPt.Value.X, sideClickPt.Value.Y, 0.0));
                                    if (d < bestOffDist)
                                    {
                                        if (bestOff != null) bestOff.Dispose();
                                        bestOffDist = d;
                                        bestOff = cc;
                                        continue;
                                    }
                                }
                                else if (bestOff == null)
                                {
                                    bestOff = cc;
                                    continue;
                                }
                                cc.Dispose();
                            }
                        }
                        if (bestOff != null)
                        {
                            offsetOwned = bestOff;
                            targetCurve = bestOff;
                        }
                    }

                    if (targetCurve is Polyline)
                    {
                        Polyline pl = (Polyline)targetCurve;
                        for (int i = 0; i < pl.NumberOfVertices; i++)
                        {
                            verts.Add(pl.GetPoint2dAt(i));
                            bulges.Add(pl.GetBulgeAt(i));
                        }
                        if (pl.Closed && verts.Count >= 2)
                        {
                            verts.Add(pl.GetPoint2dAt(0));
                            bulges.Add(0.0);
                        }
                    }
                    else if (targetCurve is Arc)
                    {
                        Arc arc = (Arc)targetCurve;
                        double sweep = arc.TotalAngle;
                        double b = Math.Tan(sweep * 0.25) * (arc.Normal.Z < 0 ? -1.0 : 1.0);
                        verts.Add(new Point2d(arc.StartPoint.X, arc.StartPoint.Y));
                        bulges.Add(b);
                        verts.Add(new Point2d(arc.EndPoint.X, arc.EndPoint.Y));
                        bulges.Add(0.0);
                    }
                    else
                    {
                        double totalLen = 0.0;
                        try { totalLen = targetCurve.GetDistanceAtParameter(targetCurve.EndParam); } catch { totalLen = 0.0; }
                        if (totalLen > 1e-4)
                        {
                            int segs = (targetCurve is Line) ? 1 : Math.Max(6, Math.Min(36, (int)Math.Ceiling(totalLen / Math.Max(0.5 * unitsPerM, 1e-3))));
                            for (int si = 0; si <= segs; si++)
                            {
                                double d = (totalLen * si) / segs;
                                Point3d p = targetCurve.GetPointAtDist(Math.Min(totalLen, Math.Max(0.0, d)));
                                verts.Add(new Point2d(p.X, p.Y));
                                bulges.Add(0.0);
                            }
                        }
                    }
                }
                finally
                {
                    if (offsetOwned != null) offsetOwned.Dispose();
                }
                tr.Commit();
            }

            if (verts.Count < 2)
            {
                statusMsg = "تعذر استخراج نقاط المنحنى.";
                return false;
            }

            ShopRouteConfig runCfg = (cfg != null ? cfg : ShopRouteConfig.CreateDefault()).Clone();
            runCfg.AutoUpdateBoqOnDraw = updateBoq;
            outRoute = CommitShopRouteFromUI(doc, runCfg, verts, null, bulges);
            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم تتبع المنحنى وإنشاء مسار {0}/{1} بطول {2:0.00}م ({3} أعواد {4:0.##}م).",
                outRoute.Config.PanelName, outRoute.Config.CircuitName, outRoute.TotalHorizontalM,
                outRoute.TotalSticksWithOffcutReuse, outRoute.Config.StandardStickLengthM);
            return true;
        }

        private static Dictionary<string, object> ExecuteConfigureOrUpdateShopRoutesAction(
            Document doc,
            Dictionary<string, object> args,
            bool updateExistingRoutes)
        {
            if (doc == null || doc.Database == null)
                return Err("لا يوجد مستند أوتوكاد نشط.");
            Database db = doc.Database;
            ShopDynamicNetworkState state = GetOrLoadShopState(db);

            Action<ShopRouteConfig> applyArgsToCfg = delegate(ShopRouteConfig cfg)
            {
                if (cfg == null || args == null) return;
                if (args.ContainsKey("panel_name") && args["panel_name"] != null) cfg.PanelName = GetStr(args, "panel_name") ?? cfg.PanelName;
                if (args.ContainsKey("circuit_name") && args["circuit_name"] != null) cfg.CircuitName = GetStr(args, "circuit_name") ?? cfg.CircuitName;
                if (args.ContainsKey("carrier_kind") && args["carrier_kind"] != null) cfg.CarrierKind = GetStr(args, "carrier_kind") ?? cfg.CarrierKind;
                if (args.ContainsKey("conduit_type") && args["conduit_type"] != null) cfg.ConduitType = GetStr(args, "conduit_type") ?? cfg.ConduitType;
                if (args.ContainsKey("conduit_diameter_mm") && args["conduit_diameter_mm"] != null) cfg.ConduitDiameterMm = Math.Max(10.0, GetDouble(args, "conduit_diameter_mm", cfg.ConduitDiameterMm));
                if (args.ContainsKey("tray_width_mm") && args["tray_width_mm"] != null) cfg.TrayWidthMm = Math.Max(25.0, GetDouble(args, "tray_width_mm", cfg.TrayWidthMm));
                if (args.ContainsKey("tray_height_mm") && args["tray_height_mm"] != null) cfg.TrayHeightMm = Math.Max(25.0, GetDouble(args, "tray_height_mm", cfg.TrayHeightMm));
                if (args.ContainsKey("standard_stick_m") && args["standard_stick_m"] != null) cfg.StandardStickLengthM = Math.Max(0.5, GetDouble(args, "standard_stick_m", cfg.StandardStickLengthM));
                if (args.ContainsKey("clamp_spacing_m") && args["clamp_spacing_m"] != null) cfg.ClampSpacingM = Math.Max(0.3, GetDouble(args, "clamp_spacing_m", cfg.ClampSpacingM));
                if (args.ContainsKey("conduit_line_width_mm") && args["conduit_line_width_mm"] != null) cfg.ConduitLineWidthMm = Math.Max(0.0, Math.Min(500.0, GetDouble(args, "conduit_line_width_mm", cfg.ConduitLineWidthMm)));
                if (args.ContainsKey("elbow_radius_m") && args["elbow_radius_m"] != null)
                {
                    cfg.ElbowRadiusM = Math.Max(0.005, GetDouble(args, "elbow_radius_m", cfg.ElbowRadiusM));
                    cfg.CustomElbowRadius = true;
                }
                if (args.ContainsKey("elbow_style") && args["elbow_style"] != null) cfg.ElbowStyle = GetStr(args, "elbow_style") ?? cfg.ElbowStyle;
                if (args.ContainsKey("installation_type") && args["installation_type"] != null)
                {
                    string iv = (GetStr(args, "installation_type") ?? "").Trim().ToLowerInvariant();
                    cfg.InstallationType = (iv == "buried" || iv == "underground") ? "buried" : "surface";
                }
                if (args.ContainsKey("trench_depth_m") && args["trench_depth_m"] != null)
                {
                    cfg.TrenchDepthM = Math.Max(0.10, GetDouble(args, "trench_depth_m", cfg.TrenchDepthM));
                    cfg.InstallationType = "buried";
                }
                if (args.ContainsKey("trench_width_m") && args["trench_width_m"] != null)
                    cfg.TrenchWidthM = Math.Max(0.15, GetDouble(args, "trench_width_m", cfg.TrenchWidthM));
                if (args.ContainsKey("sand_bottom_m") && args["sand_bottom_m"] != null)
                {
                    cfg.SandBottomThicknessM = Math.Max(0.0, GetDouble(args, "sand_bottom_m", cfg.SandBottomThicknessM));
                    cfg.InstallationType = "buried";
                }
                if (args.ContainsKey("sand_top_m") && args["sand_top_m"] != null)
                {
                    cfg.SandTopThicknessM = Math.Max(0.0, GetDouble(args, "sand_top_m", cfg.SandTopThicknessM));
                    cfg.InstallationType = "buried";
                }
                if (args.ContainsKey("include_warning_tape"))
                    cfg.IncludeWarningTape = GetBool(args, "include_warning_tape", cfg.IncludeWarningTape);

                if (args.ContainsKey("conductor_mode") && args["conductor_mode"] != null)
                {
                    cfg.ConductorMode = GetStr(args, "conductor_mode") ?? cfg.ConductorMode;
                    cfg.WorkMode = string.Equals(cfg.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase) ? "cable" : "wires";
                }
                if (args.ContainsKey("cable_spec") && args["cable_spec"] != null)
                    ApplyCableSpecString(cfg, GetStr(args, "cable_spec"));
                if (args.ContainsKey("cable_type") && args["cable_type"] != null) cfg.CableType = GetStr(args, "cable_type") ?? cfg.CableType;
                if (args.ContainsKey("cable_cores") && args["cable_cores"] != null)
                {
                    cfg.CableCores = GetStr(args, "cable_cores") ?? cfg.CableCores;
                    cfg.ConductorMode = "cable"; cfg.WorkMode = "cable";
                }
                if (args.ContainsKey("cable_phase_spec") && args["cable_phase_spec"] != null)
                {
                    cfg.CablePhaseSpec = GetStr(args, "cable_phase_spec") ?? cfg.CablePhaseSpec;
                    if (!args.ContainsKey("wire_preset") && !string.Equals(GetStr(args, "conductor_mode"), "wires", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.ConductorMode = "cable"; cfg.WorkMode = "cable";
                    }
                }
                if (args.ContainsKey("cable_size_mm2") && args["cable_size_mm2"] != null)
                {
                    cfg.CableSizeMm2 = Math.Max(1.0, GetDouble(args, "cable_size_mm2", cfg.CableSizeMm2));
                    cfg.ConductorMode = "cable"; cfg.WorkMode = "cable";
                }
                if (args.ContainsKey("cable_earth_size_mm2") && args["cable_earth_size_mm2"] != null)
                {
                    cfg.CableEarthSizeMm2 = Math.Max(0.0, GetDouble(args, "cable_earth_size_mm2", cfg.CableEarthSizeMm2));
                    if (!args.ContainsKey("wire_preset") && !string.Equals(GetStr(args, "conductor_mode"), "wires", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.ConductorMode = "cable"; cfg.WorkMode = "cable";
                    }
                }
                if (args.ContainsKey("runs_count") && args["runs_count"] != null)
                    cfg.CableRunsCount = Math.Max(1, Math.Min(12, GetInt(args, "runs_count", cfg.CableRunsCount)));
                if (args.ContainsKey("cable_runs_count") && args["cable_runs_count"] != null)
                    cfg.CableRunsCount = Math.Max(1, Math.Min(12, GetInt(args, "cable_runs_count", cfg.CableRunsCount)));
                if (args.ContainsKey("wire_preset") && args["wire_preset"] != null)
                    ApplyWirePreset(cfg, GetStr(args, "wire_preset"), GetDouble(args, "wire_size_mm2", 2.5));
                if (args.ContainsKey("wire_size_mm2") && args["wire_size_mm2"] != null && !args.ContainsKey("wire_preset") && !args.ContainsKey("cable_spec") && cfg.Wires != null)
                {
                    double wSz = Math.Max(1.0, GetDouble(args, "wire_size_mm2", 2.5));
                    for (int wi = 0; wi < cfg.Wires.Count; wi++) cfg.Wires[wi].SizeMm2 = wSz;
                }
                if (args.ContainsKey("reuse_offcuts")) cfg.ReuseCutOffcuts = GetBool(args, "reuse_offcuts", cfg.ReuseCutOffcuts);
            };

            // Also update the active toolbar shared defaults so future interactive mouse draws match immediately
#if !PANEL_MFG_STANDALONE
            ShopDrawingCommands.ApplySharedConfigMutation(applyArgsToCfg);
#endif

            bool applyAll = GetBool(args, "apply_to_all", false);
            bool useSel = GetBool(args, "use_selection", false);
            string reqRouteId = GetStr(args, "route_id");
            string reqCircuit = GetStr(args, "circuit_name");
            string reqPanel = GetStr(args, "panel_name");

            List<ShopRouteRecord> targets = new List<ShopRouteRecord>();
            if ((updateExistingRoutes || applyAll || useSel || !string.IsNullOrWhiteSpace(reqRouteId) || !string.IsNullOrWhiteSpace(reqCircuit)) && state.Routes.Count > 0)
            {
                if (!string.IsNullOrWhiteSpace(reqRouteId) || !string.IsNullOrWhiteSpace(reqCircuit))
                {
                    ShopRouteRecord one = FindBestShopRouteTarget(db, state, reqRouteId, null, reqPanel, reqCircuit);
                    if (one != null) targets.Add(one);
                }
                if (targets.Count == 0 && !applyAll && doc.Editor != null)
                {
                    HashSet<string> selIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        PromptSelectionResult sel = doc.Editor.SelectImplied();
                        if (sel != null && sel.Status == PromptStatus.OK && sel.Value != null)
                        {
                            using (Transaction trSel = db.TransactionManager.StartTransaction())
                            {
                                foreach (SelectedObject so in sel.Value)
                                {
                                    if (so == null || so.ObjectId.IsNull || so.ObjectId.IsErased) continue;
                                    Entity e = trSel.GetObject(so.ObjectId, OpenMode.ForRead, false) as Entity;
                                    if (e == null) continue;
                                    string raw = ReadShopXData(e, ShopRouteRegApp);
                                    if (string.IsNullOrWhiteSpace(raw)) continue;
                                    string rid = ExtractShopRouteIdFromXDataPayload(raw);
                                    if (!string.IsNullOrWhiteSpace(rid)) selIds.Add(rid);
                                }
                                trSel.Commit();
                            }
                        }
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ReadSelectedRoutes", ex); }

                    for (int i = 0; i < state.Routes.Count; i++)
                        if (selIds.Contains(state.Routes[i].RouteId)) targets.Add(state.Routes[i]);
                }
                if (targets.Count == 0 && (applyAll || updateExistingRoutes))
                    targets.AddRange(state.Routes);
            }

            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            if (targets.Count > 0)
            {
                for (int ti = 0; ti < targets.Count; ti++)
                {
                    ShopRouteRecord trRoute = targets[ti];
                    applyArgsToCfg(trRoute.Config);
                    if (trRoute.Boxes != null)
                    {
                        for (int bi = 0; bi < trRoute.Boxes.Count; bi++)
                            trRoute.Boxes[bi].VerticalDropM = ComputeVerticalDropForNodeM(trRoute.Config, trRoute.Boxes[bi].BoxKind);
                    }
                    trRoute.VisualBreakIntervalsM.Clear();
                    MaterializeShopRouteInDwg(doc, trRoute, true, false, created, erased, true);
                }
                RecomputeAllShopCrossingsGlobally(doc, created, erased);
                UpsertShopBoqTable(doc, created, erased, GetBool(args, "export_excel", false));
                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "electrical_shop_drawing",
                    Summary = "Update Shop Route Settings (" + targets.Count + " route(s))",
                    CreatedIds = created,
                    ErasedIds = erased
                });
            }

            double totLen = 0.0, totSandBot = 0.0, totSandTop = 0.0, totSand = 0.0, totExcav = 0.0, totTape = 0.0;
            int totSticks = 0;
            HashSet<string> trenchGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord r = state.Routes[i];
                RecomputeRouteTotals(r);
                totLen += r.TotalHorizontalM;
                totSticks += r.TotalSticksWithOffcutReuse;
                if (r.IsBuried)
                {
                    string grp = !string.IsNullOrEmpty(r.BankId) ? ("BANK:" + r.BankId) : ("ROUTE:" + r.RouteId);
                    if (trenchGroups.Add(grp))
                    {
                        totSandBot += r.LowerSandM3;
                        totSandTop += r.UpperSandM3;
                        totSand += r.TotalSandM3;
                        totExcav += r.ExcavationM3;
                        totTape += r.WarningTapeM;
                    }
                }
            }

#if !PANEL_MFG_STANDALONE
            ShopRouteConfig activeCfg = ShopDrawingCommands.GetSharedShopConfigSnapshot();
#else
            ShopRouteConfig activeCfg = ShopRouteConfig.CreateDefault();
#endif
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "updated_routes_count", targets.Count },
                { "total_routes_count", state.Routes.Count },
                { "carrier_summary", activeCfg.FormatCarrierSummary() },
                { "conductor_summary", activeCfg.FormatConductorSummary() },
                { "standard_stick_m", activeCfg.StandardStickLengthM },
                { "installation_type", activeCfg.InstallationType },
                { "trench_depth_m", activeCfg.TrenchDepthM },
                { "trench_width_m", activeCfg.TrenchWidthM },
                { "sand_bottom_m", activeCfg.SandBottomThicknessM },
                { "sand_top_m", activeCfg.SandTopThicknessM },
                { "total_horizontal_m", Math.Round(totLen, 2) },
                { "total_sticks_with_reuse", totSticks },
                { "excavation_m3", Math.Round(totExcav, 2) },
                { "lower_sand_m3", Math.Round(totSandBot, 2) },
                { "upper_sand_m3", Math.Round(totSandTop, 2) },
                { "total_sand_m3", Math.Round(totSand, 2) },
                { "warning_tape_m", Math.Round(totTape, 2) }
            };
        }

        // Dispatcher entry point exposed to CadToolExecutor & AI Agent
        internal static Dictionary<string, object> ExecuteElectricalShopDrawing(Document doc, Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return new Dictionary<string, object> { { "ok", false }, { "error", "لا يوجد مستند أوتوكاد نشط." } };

            string action = (GetStr(args, "action") ?? "status").Trim().ToLowerInvariant();
            Database db = doc.Database;

            using (DocumentLock docLock = doc.LockDocument())
            {

            if (action == "list_catalog")
            {
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "conduit_types", s_shopConduitTypes },
                    { "conduit_diameters_mm", s_shopConduitDiametersMm },
                    { "tray_types", s_shopTrayTypes },
                    { "tray_widths_mm", s_shopTrayWidthsMm },
                    { "tray_heights_mm", s_shopTrayHeightsMm },
                    { "cable_types", s_shopCableTypes },
                    { "cable_cores", s_shopCableCores },
                    { "cable_sizes_mm2", s_shopCableSizesMm2 },
                    { "wire_sizes_mm2", s_shopWireSizesMm2 },
                    { "wire_presets", new string[] { "P+N+E", "P+R+E", "P+R+N+E", "R+N+E", "P+2R+N+E" } },
                    { "box_kinds", new string[] { "junction_box", "pull_box", "switch_box", "lamp_box", "socket_box", "ac_box" } },
                    { "device_kinds", new string[] { "socket_16a", "socket_double", "socket_ac_20a", "switch_1g", "switch_2g", "switch_2way", "luminaire", "pull_box", "back_box", "flex_whip" } }
                };
            }

            if (action == "discover_panels")
            {
                Dictionary<string, List<string>> map = DiscoverPanelsAndCircuitsFromDrawing(db);
                Dictionary<string, object> outPanels = new Dictionary<string, object>();
                foreach (KeyValuePair<string, List<string>> kv in map)
                    outPanels[kv.Key] = kv.Value.ToArray();
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "panels", outPanels },
                    { "panel_count", outPanels.Count }
                };
            }

            if (action == "route_path" || action == "route_selected")
            {
                ShopRouteConfig baseDef = GetActiveShopDefaultsForDb(db);
                ShopRouteConfig cfg = DictToShopConfig(args.ContainsKey("config") ? args["config"] as Dictionary<string, object> : args, baseDef);
                if (string.IsNullOrWhiteSpace(cfg.RouteId))
                    cfg.RouteId = Guid.NewGuid().ToString("N").Substring(0, 8);
                string wirePreset = GetStr(args, "wire_preset");
                if (!string.Equals(cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase) &&
                    (!string.IsNullOrWhiteSpace(wirePreset) || args.ContainsKey("wire_size_mm2")) && !args.ContainsKey("wires"))
                    ApplyWirePreset(cfg, string.IsNullOrWhiteSpace(wirePreset) ? "P+R+N+E" : wirePreset, GetDouble(args, "wire_size_mm2", 1.5));

                List<Point2d> verts = new List<Point2d>();
                foreach (object pObj in AsListObj(args.ContainsKey("points") ? args["points"] : null))
                {
                    List<object> xy = AsListObj(pObj);
                    if (xy.Count >= 2)
                        verts.Add(new Point2d(Convert.ToDouble(xy[0], CultureInfo.InvariantCulture), Convert.ToDouble(xy[1], CultureInfo.InvariantCulture)));
                }

                List<ShopBoxNodeRecord> autoBoxes = new List<ShopBoxNodeRecord>();
                List<double> curveBulges = null;
                if (verts.Count < 2 || GetBool(args, "use_selection", false) || action == "route_selected")
                {
                    double uPerM = GetShopUnitsPerMeters(db);
                    PopulateAutoShopRouteFromSelectionOrRoom(doc, args, cfg, verts, autoBoxes, uPerM, out curveBulges);
                }
                if (verts.Count < 2)
                    return new Dictionary<string, object> { { "ok", false }, { "error", "route_path requires at least 2 [x,y] points, a selected Line/Polyline/Arc, or selected fixtures/switches/panel in AutoCAD." } };

                ShopRouteRecord route = new ShopRouteRecord();
                route.RouteId = cfg.RouteId;
                route.CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                route.Config = cfg;
                route.Vertices = verts;
                if (curveBulges != null && curveBulges.Count > 0)
                    route.SegmentBulges = curveBulges;

                foreach (object bObj in AsListObj(args.ContainsKey("boxes") ? args["boxes"] : null))
                {
                    Dictionary<string, object> bd = bObj as Dictionary<string, object>;
                    if (bd == null) continue;
                    ShopBoxNodeRecord bn = new ShopBoxNodeRecord();
                    bn.BoxId = GetStr(bd, "box_id") ?? Guid.NewGuid().ToString("N").Substring(0, 6);
                    bn.BoxKind = GetStr(bd, "box_kind") ?? "junction_box";
                    bn.BoxLabelAr = DefaultBoxLabelAr(bn.BoxKind);
                    bn.X = GetDouble(bd, "x", 0.0);
                    bn.Y = GetDouble(bd, "y", 0.0);
                    bn.VerticalDropM = ComputeVerticalDropForNodeM(cfg, bn.BoxKind);
                    route.Boxes.Add(bn);
                }
                if (route.Boxes.Count == 0 && autoBoxes.Count > 0)
                    route.Boxes.AddRange(autoBoxes);

                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                bool autoTag = GetBool(args, "auto_tag", true);
                bool updateBoq = GetBool(args, "update_boq", true);
                MaterializeShopRouteInDwg(doc, route, autoTag, updateBoq, created, erased);
                try { doc.Editor.UpdateScreen(); } catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.Regen", ex); }

                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "electrical_shop_drawing",
                    Summary = "Shop Drawing Route " + route.Config.PanelName + "/" + route.Config.CircuitName,
                    CreatedIds = created,
                    ErasedIds = erased
                });

                Dictionary<string, object> res = ShopRouteToDict(route);
                res["ok"] = true;
                return res;
            }

            if (action == "assign_wires_to_route")
            {
                ShopRouteConfig cfg = DictToShopConfig(args.ContainsKey("config") ? args["config"] as Dictionary<string, object> : args);
                if (string.Equals(cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase))
                    cfg.ConductorMode = "wires";
                string wirePreset = GetStr(args, "wire_preset");
                if (!string.IsNullOrWhiteSpace(wirePreset) && !args.ContainsKey("wires"))
                    ApplyWirePreset(cfg, wirePreset, GetDouble(args, "wire_size_mm2", 2.5));

                Point2d? nearPt = null;
                if (args.ContainsKey("x") && args.ContainsKey("y"))
                    nearPt = new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0));

                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                ShopRouteRecord updated;
                string msg;
                bool ok = TryAssignConductorsToExistingRoute(doc, GetStr(args, "route_id"), nearPt, cfg, created, erased, out updated, out msg);
                if (ok)
                {
                    PushUndoEntry(doc, new CadUndoEntry
                    {
                        ToolName = "electrical_shop_drawing",
                        Summary = "Assign Conductors to Route " + updated.RouteId,
                        CreatedIds = created,
                        ErasedIds = erased
                    });
                }
                Dictionary<string, object> res = ok && updated != null
                    ? ShopRouteToDict(updated)
                    : new Dictionary<string, object>();
                res["ok"] = ok;
                res["message"] = msg;
                return res;
            }

            if (action == "add_flexible_whip")
            {
                Point2d? nearPt = null;
                if (args.ContainsKey("x") && args.ContainsKey("y"))
                    nearPt = new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0));
                double dropLen = GetDouble(args, "flexible_drop_m", GetDouble(args, "drop_length_m", 1.2));
                double flexDia = GetDouble(args, "flexible_diameter_mm", 20.0);
                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                string msg;
                bool ok = TryAddFlexibleWhip(doc, GetStr(args, "route_id"), nearPt, dropLen, flexDia, created, erased, out msg);
                if (ok)
                {
                    PushUndoEntry(doc, new CadUndoEntry
                    {
                        ToolName = "electrical_shop_drawing",
                        Summary = "Add Flexible Whip",
                        CreatedIds = created,
                        ErasedIds = erased
                    });
                }
                return new Dictionary<string, object> { { "ok", ok }, { "message", msg } };
            }

            if (action == "place_device")
            {
                ShopDeviceRecord dev = new ShopDeviceRecord();
                dev.DeviceKind = GetStr(args, "device_kind") ?? GetStr(args, "box_kind") ?? "socket_16a";
                dev.LabelAr = GetStr(args, "label_ar") ?? DefaultDeviceLabelAr(dev.DeviceKind);
                dev.LegendTag = GetStr(args, "legend_tag") ?? "";
                dev.SpecSummary = GetStr(args, "spec_summary") ?? "";
                dev.PanelName = GetStr(args, "panel_name") ?? "DB-1";
                dev.CircuitName = GetStr(args, "circuit_name") ?? "";
                dev.X = GetDouble(args, "x", 0.0);
                dev.Y = GetDouble(args, "y", 0.0);
                dev.FlexibleDropM = Math.Max(0.0, GetDouble(args, "flexible_drop_m", 0.0));
                dev.Count = Math.Max(1, GetInt(args, "count", 1));

                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                PlaceShopDeviceOnPlan(doc, dev, created, erased);
                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "electrical_shop_drawing",
                    Summary = "Place Shop Device (" + dev.DeviceKind + ")",
                    CreatedIds = created,
                    ErasedIds = erased
                });
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "device_id", dev.DeviceId },
                    { "device_kind", dev.DeviceKind },
                    { "label_ar", dev.LabelAr },
                    { "count", dev.Count }
                };
            }

            if (action == "delete_route")
            {
                Point2d? nearPt = null;
                if (args.ContainsKey("x") && args.ContainsKey("y"))
                    nearPt = new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0));
                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                string msg;
                bool ok = TryDeleteShopRoute(doc, GetStr(args, "route_id"), nearPt, created, erased, out msg);
                return new Dictionary<string, object> { { "ok", ok }, { "message", msg } };
            }

            if (action == "check_conduit_fill")
            {
                ShopDynamicNetworkState fillState = GetOrLoadShopState(db);
                List<object> checks = new List<object>();
                for (int i = 0; i < fillState.Routes.Count; i++)
                {
                    ShopRouteRecord r = fillState.Routes[i];
                    RecomputeRouteTotals(r);
                    checks.Add(new Dictionary<string, object>
                    {
                        { "route_id", r.RouteId },
                        { "panel_circuit", r.Config.PanelName + "/" + r.Config.CircuitName },
                        { "carrier", r.Config.FormatCarrierSummary() },
                        { "conductors", r.Config.FormatConductorSummary() },
                        { "fill_percent", r.ConduitFillPercent },
                        { "max_percent", r.ConduitFillMaxPercent },
                        { "compliant", r.ConduitFillCompliant },
                        { "pull_box_recommended", r.PullBoxRecommended },
                        { "note", r.ConduitFillNote }
                    });
                }
                return new Dictionary<string, object> { { "ok", true }, { "routes", checks } };
            }

            if (action == "place_box")
            {
                double x = GetDouble(args, "x", 0.0);
                double y = GetDouble(args, "y", 0.0);
                string boxKind = GetStr(args, "box_kind") ?? "junction_box";
                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                string msg;
                bool ok = TryInsertOrPlaceStandaloneShopBox(doc, new Point2d(x, y), boxKind, created, erased, out msg);
                if (ok)
                {
                    PushUndoEntry(doc, new CadUndoEntry
                    {
                        ToolName = "electrical_shop_drawing",
                        Summary = "Insert Shop Box (" + boxKind + ")",
                        CreatedIds = created,
                        ErasedIds = erased
                    });
                }
                return new Dictionary<string, object> { { "ok", ok }, { "message", msg } };
            }

            if (action == "sync_dynamic")
            {
                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                int updated = SynchronizeDynamicShopNetwork(doc, created, erased);
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "synced_routes", updated },
                    { "created_count", created.Count },
                    { "erased_count", erased.Count }
                };
            }

            if (action == "update_route_style")
            {
                Point2d? nearPt = null;
                if (args.ContainsKey("x") && args.ContainsKey("y"))
                    nearPt = new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0));
                ShopDynamicNetworkState styleSt = GetOrLoadShopState(db);
                ShopRouteRecord target = FindBestShopRouteTarget(db, styleSt, GetStr(args, "route_id"), nearPt, GetStr(args, "panel_name"), GetStr(args, "circuit_name"));
                if (target == null)
                    return Err("لم يتم العثور على المسار المطلوب تحديث شكله أو سمكه.");

                if (args.ContainsKey("conduit_line_width_mm") && args["conduit_line_width_mm"] != null)
                    target.Config.ConduitLineWidthMm = Math.Max(0.0, Math.Min(500.0, GetDouble(args, "conduit_line_width_mm", target.Config.ConduitLineWidthMm)));
                if (args.ContainsKey("elbow_radius_m") && args["elbow_radius_m"] != null)
                {
                    target.Config.ElbowRadiusM = Math.Max(0.005, GetDouble(args, "elbow_radius_m", target.Config.ElbowRadiusM));
                    target.Config.CustomElbowRadius = GetBool(args, "custom_elbow_radius", true);
                }
                else if (args.ContainsKey("custom_elbow_radius"))
                {
                    target.Config.CustomElbowRadius = GetBool(args, "custom_elbow_radius", target.Config.CustomElbowRadius);
                }
                if (args.ContainsKey("elbow_style") && args["elbow_style"] != null)
                    target.Config.ElbowStyle = GetStr(args, "elbow_style") ?? target.Config.ElbowStyle;
                if (args.ContainsKey("tray_bend_factor") && args["tray_bend_factor"] != null)
                {
                    target.Config.TrayBendFactor = Math.Max(0.25, Math.Min(4.0, GetDouble(args, "tray_bend_factor", target.Config.TrayBendFactor)));
                    if (!args.ContainsKey("custom_elbow_radius") && !args.ContainsKey("elbow_radius_m"))
                        target.Config.CustomElbowRadius = false;
                }
                if (args.ContainsKey("custom_color_index") && args["custom_color_index"] != null)
                    target.Config.CustomColorIndex = Math.Max(0, Math.Min(255, GetInt(args, "custom_color_index", target.Config.CustomColorIndex)));

                target.VisualBreakIntervalsM.Clear();
                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                MaterializeShopRouteInDwg(doc, target, true, true, created, erased, true);
                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "electrical_shop_drawing",
                    Summary = "Update Shop Route Style (" + target.Config.PanelName + "/" + target.Config.CircuitName + ")",
                    CreatedIds = created,
                    ErasedIds = erased
                });
                Dictionary<string, object> res = ShopRouteToDict(target);
                res["ok"] = true;
                return res;
            }

            if (action == "update_boq" || action == "export_excel")
            {
                List<ObjectId> created = new List<ObjectId>();
                List<ObjectId> erased = new List<ObjectId>();
                bool exportXlsx = (action == "export_excel") || GetBool(args, "export_excel", false);
                Dictionary<string, object> boqRes = UpsertShopBoqTable(doc, created, erased, exportXlsx);
                boqRes["ok"] = true;
                return boqRes;
            }

            if (action == "route_boq_and_select")
                return ExecuteRouteBoqAndSelectAction(doc, args);

            if (action == "resolve_crossings")
                return ExecuteResolveCrossingsAction(doc, args);

            if (action == "route_parallel_bank")
                return ExecuteRouteParallelBank(doc, args);

            if (action == "branch_from_bank")
                return ExecuteBranchFromBank(doc, args);

            if (action == "add_tray_branch")
                return ExecuteAddTrayBranch(doc, args);

            if (action == "add_tray_vertical_drop")
                return ExecuteAddTrayVerticalDrop(doc, args);

            if (action == "offset_fillet_lamps")
                return ExecuteOffsetAndFilletToLampsAction(doc, args);

            if (action == "convert_cad_lines")
                return ExecuteConvertCadLinesAction(doc, args);

            if (action == "trace_curve")
                return ExecuteTraceCurveAction(doc, args);

            if (action == "fillet_join")
                return ExecuteFilletJoinAction(doc, args);

            if (action == "renumber_from_panel")
            {
                string msg;
                int ren = RenumberPanelCircuitsFromPanelOrder(doc, out msg);
                return new Dictionary<string, object> { { "ok", true }, { "renumbered_routes", ren }, { "message", msg } };
            }

            if (action == "split_route")
            {
                if (!args.ContainsKey("x") || !args.ContainsKey("y"))
                    return Err("أدخل إحداثيات نقطة الفصل (x, y) أو استخدم زر قطع المسار من الشريط.");
                ShopRouteRecord pA, pB; string sMsg;
                bool ok = TrySplitShopRouteAtPoint(doc, GetStr(args, "route_id"),
                    new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0)), out pA, out pB, out sMsg);
                return new Dictionary<string, object>
                {
                    { "ok", ok },
                    { "message", sMsg },
                    { "part_a_route_id", pA != null ? pA.RouteId : "" },
                    { "part_b_route_id", pB != null ? pB.RouteId : "" }
                };
            }

            if (action == "configure_defaults" || action == "update_route")
            {
                bool applyExisting = (action == "update_route") || GetBool(args, "apply_to_all", false) || GetBool(args, "use_selection", false);
                return ExecuteConfigureOrUpdateShopRoutesAction(doc, args, applyExisting);
            }

            // Default: status
            ShopDynamicNetworkState st = GetOrLoadShopState(db);
            Dictionary<string, object> stOut = SerializeShopState(st);
            stOut["ok"] = true;
            stOut["routes_count"] = st.Routes.Count;
            stOut["devices_count"] = st.Devices.Count;
            stOut["tray_fittings_count"] = st.TrayFittings.Count;
            return stOut;
            }
        }

        private static bool TryExtractShopRouteCalloutForCurveIds(
            Document doc,
            Database db,
            Transaction tr,
            List<ObjectId> curveIds,
            out ParsedCircuitCallout shopCallout)
        {
            shopCallout = null;
            if (db == null || tr == null || curveIds == null || curveIds.Count == 0)
                return false;

            HashSet<string> matchedRouteIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> matchedHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < curveIds.Count; i++)
            {
                ObjectId oid = curveIds[i];
                if (oid.IsNull || oid.IsErased) continue;
                Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                matchedHandles.Add(ent.Handle.ToString());
                string rawXd = ReadShopXData(ent, ShopRouteRegApp);
                if (!string.IsNullOrWhiteSpace(rawXd))
                {
                    string rid = ExtractShopRouteIdFromXDataPayload(rawXd);
                    if (!string.IsNullOrWhiteSpace(rid)) matchedRouteIds.Add(rid);
                }
            }

            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            if (state == null || state.Routes == null || state.Routes.Count == 0)
                return false;

            ShopRouteRecord bestRoute = null;
            for (int ri = 0; ri < state.Routes.Count; ri++)
            {
                ShopRouteRecord r = state.Routes[ri];
                if (r == null) continue;
                if (!string.IsNullOrWhiteSpace(r.RouteId) && matchedRouteIds.Contains(r.RouteId))
                {
                    bestRoute = r;
                    break;
                }
                if (r.SpanHandles != null)
                {
                    for (int si = 0; si < r.SpanHandles.Count; si++)
                    {
                        if (!string.IsNullOrWhiteSpace(r.SpanHandles[si]) && matchedHandles.Contains(r.SpanHandles[si]))
                        {
                            bestRoute = r;
                            break;
                        }
                    }
                }
                if (bestRoute != null) break;
                if (!string.IsNullOrWhiteSpace(r.BlockHandle) && matchedHandles.Contains(r.BlockHandle))
                {
                    bestRoute = r;
                    break;
                }
            }
            if (bestRoute == null || bestRoute.Config == null)
                return false;

            ShopRouteConfig cfg = bestRoute.Config;
            ParsedCircuitCallout c = new ParsedCircuitCallout();
            c.FromShopRoute = true;
            string pName = (cfg.PanelName ?? "").Trim();
            string cName = (cfg.CircuitName ?? "").Trim();
            c.PanelName = pName;
            if (!string.IsNullOrEmpty(pName) && !string.IsNullOrEmpty(cName))
            {
                if (cName.StartsWith(pName, StringComparison.OrdinalIgnoreCase))
                    c.CircuitName = cName;
                else
                    c.CircuitName = pName + "/" + cName;
            }
            else
            {
                c.CircuitName = !string.IsNullOrEmpty(cName) ? cName : pName;
            }

            c.ConduitSpec = cfg.FormatCarrierSummary();
            c.CableSpec = cfg.FormatConductorSummary();
            c.RawText = c.CircuitName + " | " + c.CableSpec + " | " + c.ConduitSpec;
            if (string.Equals(cfg.InstallationType, "buried", StringComparison.OrdinalIgnoreCase))
                c.InstallNote = string.Format(CultureInfo.InvariantCulture, "buried {0:0}cm", Math.Round(cfg.TrenchDepthM * 100.0));

            string condMode = (cfg.ConductorMode ?? "").Trim().ToLowerInvariant();
            if (condMode == "cable" && cfg.CableSizeMm2 > 0.0)
            {
                int mainCores = ParseCableCoreCount(cfg.CableCores);
                string phaseSpec = (cfg.CablePhaseSpec ?? "").Trim().ToUpperInvariant();
                bool earthInside = string.Equals(cfg.CableCores, "4C+E", StringComparison.OrdinalIgnoreCase) ||
                                   (mainCores >= 5 && phaseSpec.Contains("E"));
                int phaseNeutralCores = (cfg.CableEarthSizeMm2 > 0.1 && earthInside)
                    ? Math.Max(1, mainCores - 1)
                    : mainCores;

                c.CablePhaseSizeMm2 = cfg.CableSizeMm2;
                c.CableEarthSizeMm2 = cfg.CableEarthSizeMm2 > 0.0 ? cfg.CableEarthSizeMm2 : 0.0;
                c.CableCoresCount = Math.Max(1, phaseNeutralCores);
                c.CableRunsCount = Math.Max(1, cfg.CableRunsCount);
                c.TotalConductorsCount = c.CableCoresCount + (c.CableEarthSizeMm2 > 0.0 ? 1 : 0);
                c.CableType = (cfg.CableType ?? "Cu/XLPE/PVC").Trim();
                c.CableMaterial = c.CableType.IndexOf("AL", StringComparison.OrdinalIgnoreCase) >= 0 ? "Al" : "Cu";
                c.CableInsulation = (c.CableType.IndexOf("PVC", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                     c.CableType.IndexOf("XLPE", StringComparison.OrdinalIgnoreCase) < 0)
                    ? "PVC"
                    : "XLPE";
                if (phaseSpec.Contains("3L") || phaseSpec.Contains("3P") || c.CableCoresCount >= 4)
                {
                    c.Phases = 3;
                    c.VoltageV = 380.0;
                }
                else
                {
                    c.Phases = 1;
                    c.VoltageV = 220.0;
                }
            }
            else if (condMode == "wires" && cfg.Wires != null && cfg.Wires.Count > 0)
            {
                double maxPhaseSz = 0.0, earthSz = 0.0;
                int phaseWireCount = 0, totalWireCount = 0;
                string firstIns = "";
                for (int wi = 0; wi < cfg.Wires.Count; wi++)
                {
                    ShopWireSpec w = cfg.Wires[wi];
                    if (w == null || w.Count <= 0) continue;
                    totalWireCount += w.Count;
                    if (string.IsNullOrEmpty(firstIns) && !string.IsNullOrEmpty(w.Insulation)) firstIns = w.Insulation;
                    if (string.Equals(w.Role, "Earth", StringComparison.OrdinalIgnoreCase))
                    {
                        if (w.SizeMm2 > earthSz) earthSz = w.SizeMm2;
                    }
                    else
                    {
                        if (w.SizeMm2 > maxPhaseSz) maxPhaseSz = w.SizeMm2;
                        if (string.Equals(w.Role, "Power", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(w.Role, "Return", StringComparison.OrdinalIgnoreCase))
                            phaseWireCount += w.Count;
                    }
                }
                if (maxPhaseSz > 0.0)
                {
                    c.CablePhaseSizeMm2 = maxPhaseSz;
                    c.CableEarthSizeMm2 = earthSz;
                    c.CableCoresCount = Math.Max(1, totalWireCount - (earthSz > 0.0 ? 1 : 0));
                    c.CableRunsCount = 1;
                    c.TotalConductorsCount = totalWireCount;
                    c.CableType = firstIns;
                    c.CableMaterial = firstIns.IndexOf("AL", StringComparison.OrdinalIgnoreCase) >= 0 ? "Al" : "Cu";
                    c.CableInsulation = (firstIns.IndexOf("PVC", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                         firstIns.IndexOf("XLPE", StringComparison.OrdinalIgnoreCase) < 0)
                        ? "PVC"
                        : "XLPE";
                    c.Phases = phaseWireCount >= 3 ? 3 : 1;
                    c.VoltageV = c.Phases == 3 ? 380.0 : 220.0;
                }
            }

            shopCallout = c;
            return true;
        }
    }
}
