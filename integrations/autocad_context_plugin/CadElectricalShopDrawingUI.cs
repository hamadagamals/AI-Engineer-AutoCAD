using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using AcadContextMenuExtension = Autodesk.AutoCAD.Windows.ContextMenuExtension;
using AcadMenuItem = Autodesk.AutoCAD.Windows.MenuItem;
using WinFont = System.Drawing.Font;
using WinFlowDirection = System.Windows.Forms.FlowDirection;

#if !PANEL_MFG_STANDALONE
[assembly: CommandClass(typeof(AIEngineer.AutoCAD.ShopDrawingCommands))]
#endif

namespace AIEngineer.AutoCAD
{
#if !PANEL_MFG_STANDALONE
    public sealed class ShopDrawingCommands
    {
        private static readonly object s_reactorLock = new object();
        private static readonly HashSet<IntPtr> s_hookedDbs = new HashSet<IntPtr>();
        private static readonly HashSet<IntPtr> s_dirtyBoxDbs = new HashSet<IntPtr>();
        private static readonly HashSet<IntPtr> s_pendingBoqRebuildDbs = new HashSet<IntPtr>();
        private sealed class CachedSnapCacheEntry
        {
            public long NonAiVersion;
            public List<ShopSnapCandidate> Items;
        }
        private static readonly Dictionary<IntPtr, CachedSnapCacheEntry> s_snapCacheByDb =
            new Dictionary<IntPtr, CachedSnapCacheEntry>();
        private static bool s_syncInProgress = false;

        internal static void MarkShopBoqPending(Database db)
        {
            if (db == null || db.UnmanagedObject == IntPtr.Zero) return;
            lock (s_reactorLock) { s_pendingBoqRebuildDbs.Add(db.UnmanagedObject); }
            RefreshBarSafe();
        }

        internal static void ClearShopBoqPending(Database db)
        {
            if (db == null || db.UnmanagedObject == IntPtr.Zero) return;
            lock (s_reactorLock) { s_pendingBoqRebuildDbs.Remove(db.UnmanagedObject); }
            RefreshBarSafe();
        }

        internal static bool IsShopBoqPending(Database db)
        {
            if (db == null || db.UnmanagedObject == IntPtr.Zero) return false;
            lock (s_reactorLock) { return s_pendingBoqRebuildDbs.Contains(db.UnmanagedObject); }
        }

        private static void RefreshBarSafe()
        {
            ShopQuickBarForm bar = s_shopQuickBar;
            if (bar != null && !bar.IsDisposed)
            {
                try
                {
                    if (bar.InvokeRequired)
                        bar.BeginInvoke((Action)delegate { if (!bar.IsDisposed) bar.RefreshLabels(); });
                    else
                        bar.RefreshLabels();
                }
                catch { }
            }
        }
        private static bool s_isInteractiveShopActive = false;
        private static bool s_contextMenuRegistered = false;
        private static object s_shopContextMenuExt = null;
        private static object s_trayGripOverrule = null;
        private static string s_pendingTrayGripRouteId = "";
        private static List<Point2d> s_pendingTrayGripVertices = null;
        private static double? s_pendingTrayGripWidthMm = null;
        private static IntPtr s_pendingTrayGripDb = IntPtr.Zero;
        private static ShopQuickBarForm s_shopQuickBar = null;
        private static CadToolExecutor.ShopRouteConfig s_sharedShopCfg = CadToolExecutor.ShopRouteConfig.CreateDefault();

        internal static void ApplySharedConfigMutation(Action<CadToolExecutor.ShopRouteConfig> mutator)
        {
            if (mutator == null) return;
            lock (s_reactorLock)
            {
                mutator(s_sharedShopCfg);
            }
            ShopQuickBarForm bar = s_shopQuickBar;
            if (bar != null && !bar.IsDisposed)
            {
                try
                {
                    if (bar.InvokeRequired)
                        bar.BeginInvoke((Action)delegate { if (!bar.IsDisposed) bar.RefreshLabels(); });
                    else
                        bar.RefreshLabels();
                }
                catch { }
            }
        }

        internal static CadToolExecutor.ShopRouteConfig GetSharedShopConfigSnapshot()
        {
            lock (s_reactorLock)
            {
                return s_sharedShopCfg.Clone();
            }
        }

        internal static void EnsureDynamicBoxReactor(Document doc)
        {
            if (doc == null || doc.Database == null) return;
            CadToolExecutor.EnsureDocDestroyedHook();
            if (AcadApp.MainWindow != null && AcadApp.MainWindow.Handle != IntPtr.Zero)
                EnsureTrayGripOverrule();
            IntPtr key = doc.Database.UnmanagedObject;
            lock (s_reactorLock)
            {
                if (s_hookedDbs.Contains(key)) return;
                s_hookedDbs.Add(key);
            }
            doc.Database.ObjectModified += OnDatabaseObjectModified;
            doc.Database.ObjectErased += OnDatabaseObjectErased;
            doc.CommandEnded += OnDocumentCommandEnded;
        }

        private static void EnsureTrayGripOverrule()
        {
            if (s_trayGripOverrule != null) return;
            try
            {
                if (AcadApp.MainWindow == null || AcadApp.MainWindow.Handle == IntPtr.Zero) return;
                EnsureTrayGripOverruleCore();
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.RegTrayOverrule", ex); }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void EnsureTrayGripOverruleCore()
        {
            if (s_trayGripOverrule != null) return;
            ShopTrayGripOverrule ovr = new ShopTrayGripOverrule();
            ovr.SetXDataFilter("AIENG_SHOP_ROUTE");
            Overrule.AddOverrule(RXObject.GetClass(typeof(BlockReference)), ovr, true);
            Overrule.Overruling = true;
            s_trayGripOverrule = ovr;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void RemoveTrayGripOverruleCore(object ovrObj)
        {
            ShopTrayGripOverrule ovr = ovrObj as ShopTrayGripOverrule;
            if (ovr != null)
            {
                ShopTrayGripOverrule.ClearRetained();
                Overrule.RemoveOverrule(RXObject.GetClass(typeof(BlockReference)), ovr);
            }
        }

        internal static void RemoveTrayGripOverrule()
        {
            try
            {
                if (s_trayGripOverrule != null)
                {
                    RemoveTrayGripOverruleCore(s_trayGripOverrule);
                    s_trayGripOverrule = null;
                }
                lock (s_reactorLock)
                {
                    s_pendingTrayGripRouteId = "";
                    s_pendingTrayGripVertices = null;
                    s_pendingTrayGripWidthMm = null;
                    s_pendingTrayGripDb = IntPtr.Zero;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.UnregTrayOverrule", ex); }
        }

        internal static void OnDocumentDestroyed(Document doc)
        {
            if (doc == null) return;
            IntPtr key = IntPtr.Zero;
            try
            {
                if (doc.Database != null)
                {
                    key = doc.Database.UnmanagedObject;
                    doc.Database.ObjectModified -= OnDatabaseObjectModified;
                    doc.Database.ObjectErased -= OnDatabaseObjectErased;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.UnsubscribeDb", ex); }
            try
            {
                doc.CommandEnded -= OnDocumentCommandEnded;
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.UnsubscribeCmd", ex); }
            if (key != IntPtr.Zero)
            {
                lock (s_reactorLock)
                {
                    s_hookedDbs.Remove(key);
                    s_dirtyBoxDbs.Remove(key);
                    s_pendingBoqRebuildDbs.Remove(key);
                    s_snapCacheByDb.Remove(key);
                }
            }
        }

        private static bool HasShopTrackedXData(Entity ent)
        {
            if (ent == null) return false;
            using (ResultBuffer rb = ent.GetXDataForApplication("AIENG_SHOP_BOX"))
            {
                if (rb != null) return true;
            }
            using (ResultBuffer rbRoute = ent.GetXDataForApplication("AIENG_SHOP_ROUTE"))
            {
                if (rbRoute != null) return true;
            }
            using (ResultBuffer rbDev = ent.GetXDataForApplication("AIENG_SHOP_DEV"))
            {
                if (rbDev != null) return true;
            }
            return false;
        }

        private static bool HasShopTrackedXDataFast(Entity ent)
        {
            if (ent == null) return false;
            string lyr = ent.Layer ?? "";
            if (!lyr.StartsWith("_AI_SHOP_", StringComparison.OrdinalIgnoreCase) &&
                !lyr.StartsWith("E-", StringComparison.OrdinalIgnoreCase))
                return false;
            return HasShopTrackedXData(ent);
        }

        private static void OnDatabaseObjectModified(object sender, ObjectEventArgs e)
        {
            if (s_syncInProgress || e == null || e.DBObject == null) return;
            try
            {
                Entity ent = e.DBObject as Entity;
                if (ent == null || ent.IsErased || ent.Database == null) return;
                if (!HasShopTrackedXDataFast(ent)) return;
                lock (s_reactorLock)
                {
                    s_dirtyBoxDbs.Add(ent.Database.UnmanagedObject);
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.ObjModified", ex); }
        }

        private static void OnDatabaseObjectErased(object sender, ObjectErasedEventArgs e)
        {
            if (s_syncInProgress || e == null || e.DBObject == null) return;
            try
            {
                Entity ent = e.DBObject as Entity;
                if (ent == null || ent.Database == null) return;
                if (!HasShopTrackedXDataFast(ent)) return;
                lock (s_reactorLock)
                {
                    s_dirtyBoxDbs.Add(ent.Database.UnmanagedObject);
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.ObjErased", ex); }
        }

        private static void OnDocumentCommandEnded(object sender, CommandEventArgs e)
        {
            if (s_syncInProgress) return;
            Document doc = sender as Document ?? AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            IntPtr key = doc.Database.UnmanagedObject;

            string cmd = (e != null && e.GlobalCommandName != null)
                ? e.GlobalCommandName.Trim().ToUpperInvariant()
                : "";

            // Fast exit for non-mutating view/save/inspection commands & self-managed shop commands (eliminates lag on large drawings)
            if (cmd == "QSAVE" || cmd == "SAVE" || cmd == "SAVEAS" || cmd == "SAVEALL" ||
                cmd == "QUIT" || cmd == "CLOSE" || cmd == "EXIT" ||
                cmd == "ZOOM" || cmd == "PAN" || cmd == "REGEN" || cmd == "REGENALL" || cmd == "REDRAW" ||
                cmd == "PROPERTIES" || cmd == "PROPERTIESCLOSE" || cmd == "QUICKPROPERTIES" ||
                cmd == "DIST" || cmd == "LIST" || cmd == "ID" || cmd == "SELECTIONCYCLING" ||
                cmd == "AIENGSHOP" || cmd == "AIENGSHOPSPLIT" || cmd == "AIENGSHOPEDIT" ||
                cmd == "AIENGSHOPBOQ" || cmd == "AIENGSHOPSTYLE" || cmd == "AIENGSHOPFILLET")
                return;

            if (cmd == "UNDO" || cmd == "U" || cmd == "MREDO" || cmd == "REDO")
            {
                CadToolExecutor.InvalidateShopStateCache(doc.Database);
                lock (s_reactorLock) { s_snapCacheByDb.Remove(key); }
            }

            string pendingRid = "";
            List<Point2d> pendingVerts = null;
            double? pendingWidth = null;
            lock (s_reactorLock)
            {
                if (!string.IsNullOrEmpty(s_pendingTrayGripRouteId) && s_pendingTrayGripDb == key)
                {
                    pendingRid = s_pendingTrayGripRouteId;
                    pendingVerts = s_pendingTrayGripVertices;
                    pendingWidth = s_pendingTrayGripWidthMm;
                    s_pendingTrayGripRouteId = "";
                    s_pendingTrayGripVertices = null;
                    s_pendingTrayGripWidthMm = null;
                    s_pendingTrayGripDb = IntPtr.Zero;
                    s_dirtyBoxDbs.Remove(key);
                }
            }
            if (!string.IsNullOrEmpty(pendingRid))
            {
                try
                {
                    s_syncInProgress = true;
                    if (CadToolExecutor.ApplyShopTrayGripEdit(doc, pendingRid, pendingVerts, pendingWidth))
                        doc.Editor.WriteMessage("\n[AI-Engineer] تم تحديث أبعاد/مسار الكيبل تري وجدول الحصر BOQ تلقائياً.\n");
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.TrayGripCommit", ex); }
                finally { s_syncInProgress = false; }
                return;
            }

            bool isBreakCmd = (cmd == "BREAK" || cmd == "BREAKATPOINT");
            bool shouldSync = false;
            lock (s_reactorLock)
            {
                if (s_dirtyBoxDbs.Contains(key))
                {
                    s_dirtyBoxDbs.Remove(key);
                    shouldSync = true;
                }
            }

            if (isBreakCmd)
            {
                try
                {
                    s_syncInProgress = true;
                    using (doc.LockDocument())
                    {
                        List<ObjectId> c = new List<ObjectId>();
                        List<ObjectId> er = new List<ObjectId>();
                        int splitRecovered = CadToolExecutor.TryRecoverNativeBreakRoutes(doc, c, er);
                        if (splitRecovered > 0)
                        {
                            doc.Editor.WriteMessage("\n[AI-Engineer] تم فصل المسار المقطوع إلى جزئين مستقلين وتحديث الحصر (" + splitRecovered + " مسار).\n");
                            return;
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("ShopDrawing.NativeBreakRecovery", ex);
                }
                finally
                {
                    s_syncInProgress = false;
                }
            }

            if (!shouldSync) return;

            try
            {
                s_syncInProgress = true;
                using (doc.LockDocument())
                {
                    List<ObjectId> c = new List<ObjectId>();
                    List<ObjectId> er = new List<ObjectId>();
                    bool autoBoq = s_sharedShopCfg.AutoUpdateBoqOnDraw;
                    int updated = CadToolExecutor.SynchronizeDynamicShopNetwork(doc, c, er, autoBoq);
                    if (updated > 0)
                    {
                        if (!autoBoq) MarkShopBoqPending(doc.Database);
                        doc.Editor.WriteMessage("\n[AI-Engineer] تم تحديث المسارات والجلب ديناميكياً (" + updated + " مسار)" +
                            (autoBoq ? " وتحديث جدول الحصر BOQ.\n" : " — [الحصر خفيف/معلق: اضغط جدول BOQ عند الانتهاء].\n"));
                    }
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("ShopDrawing.CommandEndedSync", ex);
            }
            finally
            {
                s_syncInProgress = false;
            }
        }

        [CommandMethod("AIENGSHOPTRAY", CommandFlags.Session)]
        public void TrayFittingInteractiveCommand()
        {
            RunInteractiveTrayFittingSession();
        }

        [CommandMethod("AIENGSHOPSTYLE", CommandFlags.Session)]
        public void ApplyStyleToSelectedCommand()
        {
            RunApplyStyleToSelectedSession();
        }

        [CommandMethod("AIENGSHOPSPLIT", CommandFlags.Session)]
        public void SplitRouteAtPointCommand()
        {
            RunSplitRouteAtPointSession();
        }

        private void RunSplitRouteAtPointSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            EnsureShopContextMenu();
            Editor ed = doc.Editor;
            PromptEntityOptions peo = new PromptEntityOptions("\n[شوب دروينج] اختر الماسورة أو التراي عند النقطة المطلوب قطعها وفصلها إلى مسارين مستقلين: ");
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    CadToolExecutor.ShopRouteRecord partA;
                    CadToolExecutor.ShopRouteRecord partB;
                    string msg;
                    bool autoBoq = s_sharedShopCfg.AutoUpdateBoqOnDraw;
                    bool splitOk = CadToolExecutor.TrySplitShopRouteAtPoint(
                        doc,
                        "",
                        new Point2d(per.PickedPoint.X, per.PickedPoint.Y),
                        autoBoq,
                        out partA,
                        out partB,
                        out msg);
                    if (splitOk && !autoBoq) MarkShopBoqPending(doc.Database);
                    ed.WriteMessage("\n[AI-Engineer Shop] " + msg + "\n");
                }
                finally { s_syncInProgress = false; }
            }
        }

        [CommandMethod("AIENGSHOPCURVE", CommandFlags.Session)]
        public void TraceExistingCurveCommand()
        {
            RunTraceExistingCurveSession();
        }

        private void RunTraceExistingCurveSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            EnsureShopContextMenu();
            Editor ed = doc.Editor;

            PromptEntityOptions peo = new PromptEntityOptions("\n[شوب دروينج] اختر الخط أو القوس أو المنحنى (Arc/Polyline/Spline) المطلوب تتبع مساره: ");
            peo.SetRejectMessage("\nاختر خطاً أو قوساً أو بولي لاين أو سبلاين.");
            peo.AddAllowedClass(typeof(Autodesk.AutoCAD.DatabaseServices.Curve), false);
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            PromptPointOptions ppo = new PromptPointOptions("\n[تتبع منحنى] اضغط نقطة في جهة الإزاحة المطلوبة (أو اكتب المسافة بالمتر أو Enter للرسم على المنحنى مباشرة): ");
            ppo.AllowNone = true;
            PromptPointResult ppr = ed.GetPoint(ppo);
            if (ppr.Status == PromptStatus.Cancel) return;

            Point2d? sidePt = ppr.Status == PromptStatus.OK ? (Point2d?)new Point2d(ppr.Value.X, ppr.Value.Y) : null;

            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    CadToolExecutor.ShopRouteRecord route;
                    string msg;
                    bool ok = CadToolExecutor.TryCreateRouteFromCadCurve(
                        doc,
                        per.ObjectId,
                        sidePt,
                        null,
                        s_sharedShopCfg,
                        s_sharedShopCfg.AutoUpdateBoqOnDraw,
                        out route,
                        out msg);
                    if (ok && !s_sharedShopCfg.AutoUpdateBoqOnDraw)
                        MarkShopBoqPending(doc.Database);
                    ed.WriteMessage("\n[AI-Engineer Shop] " + msg + "\n");
                }
                finally { s_syncInProgress = false; }
            }
        }

        private static int RunApplyConfigUpdateToDrawing(Database db, CadToolExecutor.ShopRouteConfig cfg, bool applyAll)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || cfg == null) return 0;
            Dictionary<string, object> args = new Dictionary<string, object>
            {
                { "action", "update_route" },
                { "apply_to_all", applyAll },
                { "use_selection", !applyAll },
                { "standard_stick_m", cfg.StandardStickLengthM },
                { "installation_type", cfg.InstallationType ?? "surface" },
                { "trench_depth_m", cfg.TrenchDepthM },
                { "trench_width_m", cfg.TrenchWidthM },
                { "sand_bottom_m", cfg.SandBottomThicknessM },
                { "sand_top_m", cfg.SandTopThicknessM },
                { "include_warning_tape", cfg.IncludeWarningTape },
                { "conductor_mode", cfg.ConductorMode ?? "wires" },
                { "cable_type", cfg.CableType ?? "Cu/XLPE/PVC" },
                { "cable_cores", cfg.CableCores ?? "4C" },
                { "cable_phase_spec", cfg.CablePhaseSpec ?? "3L+N" },
                { "cable_size_mm2", cfg.CableSizeMm2 },
                { "cable_earth_size_mm2", cfg.CableEarthSizeMm2 },
                { "runs_count", Math.Max(1, cfg.CableRunsCount) }
            };
            if (!string.Equals(cfg.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase) && cfg.Wires != null && cfg.Wires.Count > 0)
            {
                args["wire_size_mm2"] = cfg.Wires[0].SizeMm2;
            }
            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    Dictionary<string, object> res = CadToolExecutor.ExecuteElectricalShopDrawing(doc, args);
                    bool ok = res.ContainsKey("ok") && Convert.ToBoolean(res["ok"], CultureInfo.InvariantCulture);
                    int cnt = res.ContainsKey("updated_routes_count") ? Convert.ToInt32(res["updated_routes_count"], CultureInfo.InvariantCulture) : 0;
                    string msg = ok
                        ? string.Format(CultureInfo.InvariantCulture, "\n[AI-Engineer Shop] تم تحديث {0} مسار وتحديث الحصر BOQ وجدول الرمال/الأكواع.\n", cnt)
                        : ("\n[AI-Engineer Shop] " + (res.ContainsKey("error") ? Convert.ToString(res["error"]) : "لم يتم العثور على مسارات محددة.") + "\n");
                    doc.Editor.WriteMessage(msg);
                    return cnt;
                }
                finally { s_syncInProgress = false; }
            }
        }

        [CommandMethod("AIENGSHOPCLOSE", CommandFlags.Session)]
        public void CloseShopToolsCommand()
        {
            CloseShopBarAndHooksIfOpen();
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc != null)
                doc.Editor.WriteMessage("\n[AI-Engineer Shop] تم إغلاق أدوات الشوب دروينج وفصل المراقبات لتخفيف الأداء.\n");
        }

        [CommandMethod("AIENGSHOP", CommandFlags.Session)]
        public void RunShopDrawingCommand()
        {
            RunInteractiveShopSession(null, null);
        }

        [CommandMethod("AIENGSHOPBAR", CommandFlags.Session)]
        public void ShowShopBarCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            DynamicArchCommands.CloseQuickBarIfOpen();
            EnsureDynamicBoxReactor(doc);
            EnsureShopContextMenu();
            OpenOrRefreshShopQuickBar(doc);
        }

        [CommandMethod("ESHOP", CommandFlags.Session)]
        public void RunShopDrawingAlias()
        {
            RunInteractiveShopSession(null, null);
        }

        [CommandMethod("AIENGSHOPEDIT", CommandFlags.Session)]
        public void EditOrBranchRouteCommand()
        {
            RunEditOrBranchRouteSession();
        }

        [CommandMethod("AIENGSHOPOFFSET", CommandFlags.Session)]
        public void AutoOffsetAndFilletCommand()
        {
            RunOffsetAndFilletToLampsSession();
        }

        [CommandMethod("AIENGSHOPCONVERT", CommandFlags.Session)]
        public void ConvertCadLinesToShopCommand()
        {
            RunConvertCadLinesToShopSession();
        }

        [CommandMethod("AIENGSHOPFILLET", CommandFlags.Session)]
        public void FilletAndMergeRoutesCommand()
        {
            RunFilletJoinRoutesSession();
        }

        [CommandMethod("AIENGSHOPRENUM", CommandFlags.Session)]
        public void RenumberCircuitsCommand()
        {
            RunRenumberFromPanelSession();
        }

        [CommandMethod("AIENGSHOPBOX", CommandFlags.Session)]
        public void PlaceBoxOnRouteCommand()
        {
            string boxKind = PromptBoxKindMenuAtCursor();
            if (!string.IsNullOrEmpty(boxKind))
                RunSpecificBoxPlacementCommand(boxKind);
        }

        [CommandMethod("_AIENGSHOPBOX_LAMP", CommandFlags.Session)]
        public void PlaceLampBoxQuick() { RunSpecificBoxPlacementCommand("lamp_box"); }

        [CommandMethod("_AIENGSHOPBOX_AC", CommandFlags.Session)]
        public void PlaceAcBoxQuick() { RunSpecificBoxPlacementCommand("ac_box"); }

        [CommandMethod("_AIENGSHOPBOX_SOCK", CommandFlags.Session)]
        public void PlaceSocketBoxQuick() { RunSpecificBoxPlacementCommand("socket_box"); }

        [CommandMethod("_AIENGSHOPBOX_SW", CommandFlags.Session)]
        public void PlaceSwitchBoxQuick() { RunSpecificBoxPlacementCommand("switch_box"); }

        [CommandMethod("_AIENGSHOPBOX_JUNC", CommandFlags.Session)]
        public void PlaceJunctionBoxQuick() { RunSpecificBoxPlacementCommand("junction_box"); }

        [CommandMethod("_AIENGSHOPBOX_PULL", CommandFlags.Session)]
        public void PlacePullBoxQuick() { RunSpecificBoxPlacementCommand("pull_box"); }

        private void RunSpecificBoxPlacementCommand(string initialBoxKind)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            EnsureShopContextMenu();
            Editor ed = doc.Editor;
            double unitsPerM = CadToolExecutor.GetShopUnitsPerMeters(doc.Database);
            List<ShopSnapCandidate> snapCache = BuildShopSnapCache(doc.Database, unitsPerM);

            string boxKind = string.IsNullOrWhiteSpace(initialBoxKind) ? "junction_box" : initialBoxKind.Trim().ToLowerInvariant();
            PromptPointOptions ppo = new PromptPointOptions("\n[شوب دروينج] اضغط على المسار أو الجهاز لوضع " +
                CadToolExecutor.DefaultBoxLabelAr(boxKind) + " (أو [Menu] لاختيار نوع آخر): ");
            ppo.Keywords.Add("Menu", "M", "تغيير نوع العلبة (M)");
            ppo.AllowNone = true;

            while (true)
            {
                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) break;
                if (ppr.Status == PromptStatus.Keyword)
                {
                    string pickedKind = PromptBoxKindMenuAtCursor();
                    if (!string.IsNullOrEmpty(pickedKind))
                    {
                        boxKind = pickedKind;
                        ppo.Message = "\n[شوب دروينج] اضغط لوضع " + CadToolExecutor.DefaultBoxLabelAr(boxKind) + ": ";
                    }
                    continue;
                }
                if (ppr.Status == PromptStatus.OK)
                {
                    Point2d snapped;
                    string dummyKind;
                    MatchFromSnapCache(snapCache, new Point2d(ppr.Value.X, ppr.Value.Y), unitsPerM, out snapped, out dummyKind);
                    using (doc.LockDocument())
                    {
                        List<ObjectId> c = new List<ObjectId>();
                        List<ObjectId> er = new List<ObjectId>();
                        string msg;
                        CadToolExecutor.TryInsertOrPlaceStandaloneShopBox(doc, snapped, boxKind, c, er, out msg);
                        ed.WriteMessage("\n[AI-Engineer] " + msg + "\n");
                    }
                    snapCache = BuildShopSnapCache(doc.Database, unitsPerM);
                }
            }
        }

        [CommandMethod("AIENGSHOPCIRCBOQ", CommandFlags.Session)]
        public void CircuitRouteBoqAndSelectCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;
            Dictionary<string, object> args = new Dictionary<string, object>
            {
                { "action", "route_boq_and_select" }
            };
            Dictionary<string, object> res = CadToolExecutor.ExecuteElectricalShopDrawing(doc, args);
            if (res.ContainsKey("ok") && res["ok"] is bool && (bool)res["ok"])
            {
                int selCnt = res.ContainsKey("selected_entities_count") ? Convert.ToInt32(res["selected_entities_count"], CultureInfo.InvariantCulture) : 0;
                int rowsCnt = res.ContainsKey("boq_rows_count") ? Convert.ToInt32(res["boq_rows_count"], CultureInfo.InvariantCulture) : 0;
                ed.WriteMessage(string.Format(
                    CultureInfo.InvariantCulture,
                    "\n[AI-Engineer] تم حصر اللينية المحددة ({0} بند بالجدول) وتحديد جميع مكوناتها ({1} عنصر) على طبقة _AI_SHOP_ROUTE_BOQ.\n",
                    rowsCnt, selCnt));
            }
            else
            {
                string err = res.ContainsKey("error") && res["error"] != null ? res["error"].ToString() : "فشل حصر اللينية المحددة.";
                ed.WriteMessage("\n[AI-Engineer] " + err + "\n");
            }
        }

        [CommandMethod("AIENGSHOPBOQ", CommandFlags.Session)]
        public void UpdateShopBoqCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;
            PromptKeywordOptions pko = new PromptKeywordOptions(
                "\n[شوب دروينج] تحديث جدول الحصر التراكمي [TableOnly/Excel]: ", "TableOnly Excel");
            pko.Keywords.Default = "TableOnly";
            pko.AllowNone = true;
            PromptResult pr = ed.GetKeywords(pko);
            if (pr.Status == PromptStatus.Cancel) return;
            bool exportXlsx = string.Equals(pr.StringResult, "Excel", StringComparison.OrdinalIgnoreCase);

            using (doc.LockDocument())
            {
                List<ObjectId> c = new List<ObjectId>();
                List<ObjectId> er = new List<ObjectId>();
                Dictionary<string, object> res = CadToolExecutor.UpsertShopBoqTable(doc, c, er, exportXlsx);
                ClearShopBoqPending(doc.Database);
                string xlsx = res.ContainsKey("excel_path") && res["excel_path"] != null ? res["excel_path"].ToString() : "";
                ed.WriteMessage("\n[AI-Engineer] تم تحديث جدول الحصر التراكمي في أوتوكاد" +
                    (string.IsNullOrEmpty(xlsx) ? ".\n" : (" وتصدير ملف إكسيل:\n" + xlsx + "\n")));
            }
        }

        [CommandMethod("AIENGSHOPSYNC", CommandFlags.Session)]
        public void SyncShopDynamicCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            using (doc.LockDocument())
            {
                List<ObjectId> c = new List<ObjectId>();
                List<ObjectId> er = new List<ObjectId>();
                int n = CadToolExecutor.SynchronizeDynamicShopNetwork(doc, c, er);
                doc.Editor.WriteMessage("\n[AI-Engineer] تمت مزامنة " + n + " مسار شوب دروينج مع العلب والجداول.\n");
            }
        }

        [CommandMethod("AIENGSHOPWIRE", CommandFlags.Session)]
        public void AssignWiresToExistingRouteCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;

            CadToolExecutor.ShopRouteConfig wireCfg = s_sharedShopCfg.Clone();
            wireCfg.WorkMode = wireCfg.ConductorMode == "cable" ? "cable" : "wires";
            if (string.Equals(wireCfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase))
                wireCfg.ConductorMode = "wires";
            Dictionary<string, List<string>> panels = CadToolExecutor.DiscoverPanelsAndCircuitsFromDrawing(doc.Database);

            // Configure wire/cable composition ONCE upfront before clicking routes (prevents modal popup stalling inside pick loop!)
            PromptCustomWiresDialog(wireCfg);
            s_sharedShopCfg.ConductorMode = wireCfg.ConductorMode;
            s_sharedShopCfg.WorkMode = wireCfg.WorkMode;
            s_sharedShopCfg.CableType = wireCfg.CableType;
            s_sharedShopCfg.CableCores = wireCfg.CableCores;
            s_sharedShopCfg.CablePhaseSpec = wireCfg.CablePhaseSpec;
            s_sharedShopCfg.CableSizeMm2 = wireCfg.CableSizeMm2;
            s_sharedShopCfg.CableEarthSizeMm2 = wireCfg.CableEarthSizeMm2;
            s_sharedShopCfg.Wires.Clear();
            for (int i = 0; i < wireCfg.Wires.Count; i++) s_sharedShopCfg.Wires.Add(wireCfg.Wires[i].Clone());
            if (s_shopQuickBar != null && !s_shopQuickBar.IsDisposed) s_shopQuickBar.RefreshLabels();

            PromptPointOptions ppo = new PromptPointOptions(
                "\n[شوب دروينج - " + wireCfg.FormatConductorSummary() + "] اضغط مباشرة على أي مسار ماسورة للتطبيق الفوري [Conductor/Panel/Finish]: ");
            ppo.Keywords.Add("Conductor");
            ppo.Keywords.Add("Panel");
            ppo.Keywords.Add("Finish");
            ppo.AllowNone = true;

            while (true)
            {
                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) break;
                if (ppr.Status == PromptStatus.Keyword)
                {
                    string kw = (ppr.StringResult ?? "").Trim().ToLowerInvariant();
                    if (kw == "finish") break;
                    if (kw == "panel") ShowPanelMenuAt(Cursor.Position, wireCfg, panels);
                    else PromptCustomWiresDialog(wireCfg);
                    ppo.Message = "\n[شوب دروينج - " + wireCfg.FormatConductorSummary() + "] اضغط على مسار للتطبيق الفوري [Conductor/Panel/Finish]: ";
                    continue;
                }
                if (ppr.Status == PromptStatus.OK)
                {
                    using (doc.LockDocument())
                    {
                        s_syncInProgress = true;
                        try
                        {
                            List<ObjectId> created = new List<ObjectId>();
                            List<ObjectId> erased = new List<ObjectId>();
                            CadToolExecutor.ShopRouteRecord updated;
                            string msg;
                            CadToolExecutor.TryAssignConductorsToExistingRoute(
                                doc, null, new Point2d(ppr.Value.X, ppr.Value.Y), wireCfg, created, erased, out updated, out msg);
                            ed.WriteMessage("\n[AI-Engineer Shop] " + msg + "\n");
                        }
                        finally { s_syncInProgress = false; }
                    }
                }
            }
        }

        [CommandMethod("AIENGSHOPDEV", CommandFlags.Session)]
        public void PlaceShopDeviceCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;

            string devKind = PromptShopDeviceKindMenuAtCursor() ?? "socket_16a";
            double flexLen = (devKind == "flex_whip" || devKind == "luminaire") ? 1.0 : 0.0;

            while (true)
            {
                PromptPointOptions ppo = new PromptPointOptions(
                    "\n[شوب دروينج - وضع نقطة] حدد موقع (" + CadToolExecutor.DefaultDeviceLabelAr(devKind) + ") [Type/Flex/Finish]: ");
                ppo.Keywords.Add("Type");
                ppo.Keywords.Add("Flex");
                ppo.Keywords.Add("Finish");
                ppo.AllowNone = true;

                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) break;
                if (ppr.Status == PromptStatus.Keyword)
                {
                    string kw = (ppr.StringResult ?? "").Trim().ToLowerInvariant();
                    if (kw == "finish") break;
                    if (kw == "flex")
                    {
                        string val = PromptSimpleInput("طول الفليكسبل", "أدخل طول وصلة الفليكسبل بالمتر (0 لإلغائه):", flexLen.ToString("0.##", CultureInfo.InvariantCulture));
                        double parsed;
                        if (!string.IsNullOrWhiteSpace(val) && double.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out parsed))
                            flexLen = Math.Max(0.0, parsed);
                        continue;
                    }
                    string picked = PromptShopDeviceKindMenuAtCursor();
                    if (!string.IsNullOrEmpty(picked)) devKind = picked;
                    continue;
                }
                if (ppr.Status == PromptStatus.OK)
                {
                    using (doc.LockDocument())
                    {
                        s_syncInProgress = true;
                        try
                        {
                            CadToolExecutor.ShopDeviceRecord dev = new CadToolExecutor.ShopDeviceRecord();
                            dev.DeviceKind = devKind;
                            dev.LabelAr = CadToolExecutor.DefaultDeviceLabelAr(devKind);
                            dev.X = ppr.Value.X;
                            dev.Y = ppr.Value.Y;
                            dev.FlexibleDropM = flexLen;
                            List<ObjectId> created = new List<ObjectId>();
                            List<ObjectId> erased = new List<ObjectId>();
                            CadToolExecutor.PlaceShopDeviceOnPlan(doc, dev, created, erased);
                            ed.WriteMessage("\n[AI-Engineer Shop] تمت إضافة (" + dev.LabelAr + ") وتحديث جدول الحصر الديناميكي.\n");
                        }
                        finally { s_syncInProgress = false; }
                    }
                }
            }
        }

        [CommandMethod("AIENGSHOPBANK", CommandFlags.Session)]
        public void RouteParallelBankCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            CadToolExecutor.ShopRouteConfig cfg = CadToolExecutor.ShopRouteConfig.CreateDefault();

            PromptIntegerOptions pCnt = new PromptIntegerOptions("\nعدد المواسير المتوازية (2 - 16): ");
            pCnt.AllowNegative = false;
            pCnt.AllowZero = false;
            pCnt.LowerLimit = 2;
            pCnt.UpperLimit = 16;
            pCnt.DefaultValue = 4;
            PromptIntegerResult rCnt = ed.GetInteger(pCnt);
            if (rCnt.Status != PromptStatus.OK) return;

            PromptDoubleOptions pSp = new PromptDoubleOptions("\nالمسافة بين محاور المواسير بالمتر (مثلاً 0.08): ");
            pSp.AllowNegative = false;
            pSp.AllowZero = false;
            pSp.DefaultValue = 0.08;
            PromptDoubleResult rSp = ed.GetDouble(pSp);
            if (rSp.Status != PromptStatus.OK) return;

            List<object> pts = new List<object>();
            for (int i = 0; i < 64; i++)
            {
                PromptPointOptions pPt = new PromptPointOptions(i == 0
                    ? "\nحدد نقطة البداية لمحور الحزمة المتوازية (أو اختر [Props] لاختيار الماسورة/الكوع): "
                    : "\nحدد النقطة التالية للمحور (أو Enter للإنهاء / [Props]): ");
                pPt.AllowNone = i >= 2;
                pPt.Keywords.Add("Props", "Props", "خصائص الماسورة (Props)");
                if (i > 0)
                {
                    pPt.UseBasePoint = true;
                    List<object> prev = (List<object>)pts[pts.Count - 1];
                    pPt.BasePoint = new Point3d(Convert.ToDouble(prev[0]), Convert.ToDouble(prev[1]), 0.0);
                }

                PromptPointResult pRes = ed.GetPoint(pPt);
                if (pRes.Status == PromptStatus.Keyword)
                {
                    ShowCarrierMenuAt(Cursor.Position, cfg);
                    i--;
                    continue;
                }
                if (pRes.Status == PromptStatus.None && i >= 2) break;
                if (pRes.Status != PromptStatus.OK) return;
                pts.Add(new List<object> { pRes.Value.X, pRes.Value.Y });
            }

            if (pts.Count < 2) return;

            Dictionary<string, object> args = new Dictionary<string, object>
            {
                { "action", "route_parallel_bank" },
                { "conduit_count", rCnt.Value },
                { "spacing_m", rSp.Value },
                { "points", pts },
                { "panel_name", cfg.PanelName },
                { "circuit_name", cfg.CircuitName },
                { "conduit_type", cfg.ConduitType },
                { "conduit_diameter_mm", cfg.ConduitDiameterMm },
                { "conductor_mode", cfg.ConductorMode },
                { "crossing_mode", cfg.CrossingMode },
                { "crossing_gap_m", cfg.CrossingGapM },
                { "slab_height_m", cfg.SlabHeightM },
                { "mount_elevation_m", cfg.MountElevationM },
                { "threaded_rod_size", cfg.ThreadedRodSize },
                { "include_support_hardware", cfg.IncludeSupportHardwareInBoq }
            };

            s_syncInProgress = true;
            try
            {
                using (DocumentLock docLock = doc.LockDocument())
                {
                    Dictionary<string, object> res = CadToolExecutor.ExecuteElectricalShopDrawing(doc, args);
                    if (res != null && res.ContainsKey("ok") && Convert.ToBoolean(res["ok"]))
                    {
                        ed.WriteMessage(string.Format(CultureInfo.InvariantCulture,
                            "\n[AI-Engineer Shop] تم رسم حزمة مواسير متوازية ({0} مسارات / تباعد {1:0.00}م) وتحديث حصر اليونسترات والتيشات والفيشر.\n",
                            rCnt.Value, rSp.Value));
                    }
                    else
                    {
                        ed.WriteMessage("\n[AI-Engineer Shop] تعذر رسم الحزمة المتوازية.\n");
                    }
                }
            }
            finally { s_syncInProgress = false; }
        }

        [CommandMethod("AIENGTRAYFIT", CommandFlags.Session)]
        public void AddTrayFittingCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            PromptKeywordOptions pKw = new PromptKeywordOptions("\nاختر عملية حامل الكابلات (Tray/Ladder): ");
            pKw.Keywords.Add("Branch", "Branch", "تفريع T / Cross (Branch)");
            pKw.Keywords.Add("Drop", "Drop", "صاعد / نازل رأسي (Drop)");
            pKw.Keywords.Add("Crossings", "Crossings", "تحديث تقاطعات المسارات (Crossings)");
            pKw.Keywords.Default = "Branch";
            PromptResult rKw = ed.GetKeywords(pKw);
            if (rKw.Status != PromptStatus.OK) return;

            Dictionary<string, object> args = new Dictionary<string, object>();
            if (string.Equals(rKw.StringResult, "Branch", StringComparison.OrdinalIgnoreCase))
            {
                PromptPointOptions p1 = new PromptPointOptions("\nحدد نقطة البداية على التراي الرئيسي: ");
                PromptPointResult rp1 = ed.GetPoint(p1);
                if (rp1.Status != PromptStatus.OK) return;

                PromptPointOptions p2 = new PromptPointOptions("\nحدد نهاية الفرع الجديد: ");
                p2.UseBasePoint = true;
                p2.BasePoint = rp1.Value;
                PromptPointResult rp2 = ed.GetPoint(p2);
                if (rp2.Status != PromptStatus.OK) return;

                PromptDoubleOptions pW = new PromptDoubleOptions("\nعرض التراي الفرعي بالمللي (مثل 300 للتساوي أو 150 للمسلوب): ");
                pW.AllowNegative = false;
                pW.AllowZero = false;
                pW.DefaultValue = 300.0;
                PromptDoubleResult rW = ed.GetDouble(pW);
                if (rW.Status != PromptStatus.OK) return;

                args["action"] = "add_tray_branch";
                args["branch_width_mm"] = rW.Value;
                args["points"] = new List<object>
                {
                    new List<object> { rp1.Value.X, rp1.Value.Y },
                    new List<object> { rp2.Value.X, rp2.Value.Y }
                };
            }
            else if (string.Equals(rKw.StringResult, "Drop", StringComparison.OrdinalIgnoreCase))
            {
                PromptPointOptions pPt = new PromptPointOptions("\nحدد نقطة النزول/الصعود الرأسي على مسار التراي: ");
                PromptPointResult rPt = ed.GetPoint(pPt);
                if (rPt.Status != PromptStatus.OK) return;

                PromptDoubleOptions pDz = new PromptDoubleOptions("\nفرق المنسوب بالمتر (سالب للنازل مثل -1.5 وموجب للصاعد مثل 1.5): ");
                pDz.AllowNegative = true;
                pDz.AllowZero = false;
                pDz.DefaultValue = -1.5;
                PromptDoubleResult rDz = ed.GetDouble(pDz);
                if (rDz.Status != PromptStatus.OK) return;

                args["action"] = "add_tray_vertical_drop";
                args["x"] = rPt.Value.X;
                args["y"] = rPt.Value.Y;
                args["elevation_delta_m"] = rDz.Value;
                args["transition_back_horizontal"] = true;
            }
            else
            {
                PromptKeywordOptions pCr = new PromptKeywordOptions("\nاختر قاعدة قص التقاطع (مين يقطع مين): ");
                pCr.Keywords.Add("ActiveCuts", "ActiveCuts", "الجديد يقطع القديم (ActiveCuts)");
                pCr.Keywords.Add("ExistingCuts", "ExistingCuts", "القديم يقطع الجديد (ExistingCuts)");
                pCr.Keywords.Add("JumperArc", "JumperArc", "كوبري قوس عبور (JumperArc)");
                pCr.Keywords.Add("None", "None", "بدون قص بصري (None)");
                pCr.Keywords.Default = "ActiveCuts";
                PromptResult rCr = ed.GetKeywords(pCr);
                if (rCr.Status != PromptStatus.OK) return;

                string cmSel = string.Equals(rCr.StringResult, "ExistingCuts", StringComparison.OrdinalIgnoreCase) ? "existing_cuts_active"
                    : (string.Equals(rCr.StringResult, "JumperArc", StringComparison.OrdinalIgnoreCase) ? "jumper_arc"
                    : (string.Equals(rCr.StringResult, "None", StringComparison.OrdinalIgnoreCase) ? "none" : "active_cuts_existing"));

                CadToolExecutor.ShopRouteConfig cfg = CadToolExecutor.ShopRouteConfig.CreateDefault();
                cfg.CrossingMode = cmSel;
                args["action"] = "resolve_crossings";
                args["crossing_mode"] = cfg.CrossingMode;
                args["crossing_gap_m"] = cfg.CrossingGapM;
            }

            s_syncInProgress = true;
            try
            {
                using (DocumentLock docLock = doc.LockDocument())
                {
                    Dictionary<string, object> res = CadToolExecutor.ExecuteElectricalShopDrawing(doc, args);
                    if (res != null && res.ContainsKey("ok") && Convert.ToBoolean(res["ok"]))
                    {
                        string lbl = res.ContainsKey("fitting_label_ar") && res["fitting_label_ar"] != null
                            ? Convert.ToString(res["fitting_label_ar"])
                            : "تم التحديث";
                        ed.WriteMessage("\n[AI-Engineer Shop] " + lbl + " — تم تحديث جدول الحصر الديناميكي.\n");
                    }
                    else
                    {
                        ed.WriteMessage("\n[AI-Engineer Shop] تعذر تنفيذ عملية حامل الكابلات.\n");
                    }
                }
            }
            finally { s_syncInProgress = false; }
        }

        private static void EnsureShopContextMenu()
        {
            if (s_contextMenuRegistered) return;
            s_contextMenuRegistered = true;
            try
            {
                AcadContextMenuExtension rootExt = new AcadContextMenuExtension();
                rootExt.Title = "🔌 شوب دروينج الكهرباء (AI-Engineer)";

                AcadMenuItem miBar = new AcadMenuItem("إظهار الشريط العائم للشوب دروينج");
                miBar.Click += delegate { SendShopCmd("_AIENGSHOPBAR "); };
                AcadMenuItem miRoute = new AcadMenuItem("رسم مسار ماسورة بالماوس");
                miRoute.Click += delegate { SendShopCmd("_AIENGSHOP "); };
                AcadMenuItem miEdit = new AcadMenuItem("+ إضافة نقطة / تعديل أو تفريع مسار");
                miEdit.Click += delegate { SendShopCmd("_AIENGSHOPEDIT "); };
                AcadMenuItem miSplit = new AcadMenuItem("✂ قطع/فصل مسار إلى جزئين");
                miSplit.Click += delegate { SendShopCmd("_AIENGSHOPSPLIT "); };
                AcadMenuItem miCurve = new AcadMenuItem("➰ تتبع منحنى / أوفست كيرف");
                miCurve.Click += delegate { SendShopCmd("_AIENGSHOPCURVE "); };
                AcadMenuItem miOffsetFillet = new AcadMenuItem("🔀 أوفست + فيليت تلقائي للكشافات");
                miOffsetFillet.Click += delegate { SendShopCmd("_AIENGSHOPOFFSET "); };
                AcadMenuItem miConvertCad = new AcadMenuItem("✨ تحويل خطوط/أوفست لشوب دروينج");
                miConvertCad.Click += delegate { SendShopCmd("_AIENGSHOPCONVERT "); };
                AcadMenuItem miFilletJoin = new AcadMenuItem("🔧 فيليت / دمج خط أو لينية مع مسار");
                miFilletJoin.Click += delegate { SendShopCmd("_AIENGSHOPFILLET "); };
                AcadMenuItem miRenum = new AcadMenuItem("🔄 إعادة ترقيم اللينيات من اللوحة");
                miRenum.Click += delegate { SendShopCmd("_AIENGSHOPRENUM "); };
                AcadMenuItem miLamp = new AcadMenuItem("+ إضافة بوكس لمبة (Lamp Box)");
                miLamp.Click += delegate { SendShopCmd("_AIENGSHOPBOX_LAMP "); };
                AcadMenuItem miAc = new AcadMenuItem("+ إضافة بوكس تكييف (AC Box)");
                miAc.Click += delegate { SendShopCmd("_AIENGSHOPBOX_AC "); };
                AcadMenuItem miSock = new AcadMenuItem("+ إضافة علبة فيش/بريزة (Socket Box)");
                miSock.Click += delegate { SendShopCmd("_AIENGSHOPBOX_SOCK "); };
                AcadMenuItem miSw = new AcadMenuItem("+ إضافة علبة مفتاح (Switch Box)");
                miSw.Click += delegate { SendShopCmd("_AIENGSHOPBOX_SW "); };
                AcadMenuItem miPull = new AcadMenuItem("+ إضافة علبة ترييح (Pull Box)");
                miPull.Click += delegate { SendShopCmd("_AIENGSHOPBOX_PULL "); };
                AcadMenuItem miWire = new AcadMenuItem("⚡ سحب أسلاك داخل ماسورة مرسومة");
                miWire.Click += delegate { SendShopCmd("_AIENGSHOPWIRE "); };
                AcadMenuItem miBoq = new AcadMenuItem("📊 تحديث جدول الحصر (BOQ)");
                miBoq.Click += delegate { SendShopCmd("_AIENGSHOPBOQ "); };
                AcadMenuItem miCircBoq = new AcadMenuItem("📋 حصر وتحديد اللينية المختارة");
                miCircBoq.Click += delegate { SendShopCmd("_AIENGSHOPCIRCBOQ "); };

                rootExt.MenuItems.Add(miBar);
                rootExt.MenuItems.Add(miRoute);
                rootExt.MenuItems.Add(miEdit);
                rootExt.MenuItems.Add(miSplit);
                rootExt.MenuItems.Add(miCurve);
                rootExt.MenuItems.Add(miFilletJoin);
                rootExt.MenuItems.Add(miRenum);
                rootExt.MenuItems.Add(miOffsetFillet);
                rootExt.MenuItems.Add(miConvertCad);
                rootExt.MenuItems.Add(new AcadMenuItem("-"));
                rootExt.MenuItems.Add(miLamp);
                rootExt.MenuItems.Add(miAc);
                rootExt.MenuItems.Add(miSock);
                rootExt.MenuItems.Add(miSw);
                rootExt.MenuItems.Add(miPull);
                rootExt.MenuItems.Add(new AcadMenuItem("-"));
                rootExt.MenuItems.Add(miWire);
                rootExt.MenuItems.Add(miBoq);
                rootExt.MenuItems.Add(miCircBoq);
                AcadApp.AddDefaultContextMenuExtension(rootExt);
                s_shopContextMenuExt = rootExt;
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("ShopDrawingUI.ContextMenu", ex);
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void RemoveShopContextMenuCore(object extObj)
        {
            AcadContextMenuExtension ext = extObj as AcadContextMenuExtension;
            if (ext != null)
                AcadApp.RemoveDefaultContextMenuExtension(ext);
        }

        internal static void RemoveShopContextMenu()
        {
            try
            {
                if (s_shopContextMenuExt != null)
                {
                    RemoveShopContextMenuCore(s_shopContextMenuExt);
                    s_shopContextMenuExt = null;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.RemoveContextMenu", ex); }
            s_contextMenuRegistered = false;
        }

        internal static void CloseShopBarAndHooksIfOpen()
        {
            bool hasBar = s_shopQuickBar != null && !s_shopQuickBar.IsDisposed;
            bool hasHooks;
            lock (s_reactorLock) { hasHooks = s_hookedDbs.Count > 0; }
            if (!hasBar && !hasHooks && !s_contextMenuRegistered && s_shopContextMenuExt == null && s_trayGripOverrule == null)
            {
                s_isInteractiveShopActive = false;
                _pendingBoxKindFromBar = null;
                return;
            }
            s_isInteractiveShopActive = false;
            _pendingBoxKindFromBar = null;
            try
            {
                if (s_shopQuickBar != null && !s_shopQuickBar.IsDisposed)
                {
                    ShopQuickBarForm bar = s_shopQuickBar;
                    s_shopQuickBar = null;
                    bar.Close();
                    bar.Dispose();
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.CloseBar", ex); }
            try
            {
                DocumentCollection dm = AcadApp.DocumentManager;
                if (dm != null)
                {
                    foreach (Document d in dm)
                    {
                        if (d != null) OnDocumentDestroyed(d);
                    }
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.DetachAllDocs", ex); }
            lock (s_reactorLock)
            {
                s_hookedDbs.Clear();
                s_dirtyBoxDbs.Clear();
            }
            RemoveShopContextMenu();
            RemoveTrayGripOverrule();
        }

        private static Point2d SnapPointByAngleStep(Point2d prev, Point2d cur, CadToolExecutor.ShopRouteConfig cfg)
        {
            if (cfg == null || !cfg.OrthoLock || cfg.SnapAngleStepDeg < 1.0)
                return cur;
            double dx = cur.X - prev.X;
            double dy = cur.Y - prev.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 1e-6) return cur;
            double stepRad = cfg.SnapAngleStepDeg * (Math.PI / 180.0);
            if (Math.Abs(cfg.SnapAngleStepDeg - 90.0) < 0.5)
                return (Math.Abs(dx) >= Math.Abs(dy)) ? new Point2d(cur.X, prev.Y) : new Point2d(prev.X, cur.Y);
            double ang = Math.Atan2(dy, dx);
            double snapped = Math.Round(ang / stepRad) * stepRad;
            return new Point2d(prev.X + dist * Math.Cos(snapped), prev.Y + dist * Math.Sin(snapped));
        }

        private static void SendShopCmd(string cmdText)
        {
            try
            {
                Document active = AcadApp.DocumentManager.MdiActiveDocument;
                if (active == null) return;
                AcadApp.MainWindow.Focus();
                active.SendStringToExecute(cmdText, true, false, false);
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("ShopDrawingUI.SendCmd", ex);
            }
        }

        private static ShopQuickBarForm OpenOrRefreshShopQuickBar(Document doc)
        {
            if (doc == null || doc.Database == null) return null;
            DynamicArchCommands.CloseQuickBarIfOpen();
            Database db = doc.Database;
            Dictionary<string, List<string>> panels = CadToolExecutor.DiscoverPanelsAndCircuitsFromDrawing(db);
            if (string.IsNullOrEmpty(s_sharedShopCfg.PanelName))
            {
                foreach (KeyValuePair<string, List<string>> kv in panels)
                {
                    s_sharedShopCfg.PanelName = kv.Key;
                    if (kv.Value.Count > 0) s_sharedShopCfg.CircuitName = kv.Value[0];
                    break;
                }
            }

            if (s_shopQuickBar == null || s_shopQuickBar.IsDisposed)
            {
                s_shopQuickBar = new ShopQuickBarForm(s_sharedShopCfg, panels, db);
                s_shopQuickBar.Show(new AcadMainWindowOwner());
                s_shopQuickBar.Location = new Point(390, 145);
            }
            else
            {
                s_shopQuickBar.UpdatePanels(panels);
                s_shopQuickBar.RefreshLabels();
                if (!s_shopQuickBar.Visible) s_shopQuickBar.Show(new AcadMainWindowOwner());
                s_shopQuickBar.BringToFront();
            }
            return s_shopQuickBar;
        }

        private sealed class ShopSnapCandidate
        {
            public Point2d Point;
            public string Kind = ""; // lamp_box | switch_box | ac_box | socket_box | panel | box_port
            public string Tag = "";
            public double RadiusU = 0.13;
        }

        // Single-transaction fast snap index (0 nested DB reads!) + cached per non-AI DB version + RXClass pre-filter
        private static List<ShopSnapCandidate> BuildShopSnapCache(Database db, double unitsPerM)
        {
            List<ShopSnapCandidate> items = new List<ShopSnapCandidate>();
            if (db == null) return items;
            long nonAiVer = CadToolExecutor.GetShopNonAiDbVersion(db);
            lock (s_reactorLock)
            {
                CachedSnapCacheEntry cached;
                if (s_snapCacheByDb.TryGetValue(db.UnmanagedObject, out cached) && cached != null && cached.NonAiVersion == nonAiVer && cached.Items != null)
                    return new List<ShopSnapCandidate>(cached.Items);
            }
            double upm = Math.Max(1e-6, unitsPerM);
            double tightR = 0.13 * upm;
            List<Point2d[]> wallSegs = new List<Point2d[]>();
            List<Point2d> rawSwitches = new List<Point2d>();
            try
            {
                Autodesk.AutoCAD.Runtime.RXClass blockRx = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
                Autodesk.AutoCAD.Runtime.RXClass lineRx = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Line));
                Autodesk.AutoCAD.Runtime.RXClass polyRx = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(AcadPolyline));
                Autodesk.AutoCAD.Runtime.RXClass circRx = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Circle));
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    int scanned = 0;
                    foreach (ObjectId oid in ms)
                    {
                        if (++scanned > 120000 || oid.IsNull || oid.IsErased) continue;
                        Autodesk.AutoCAD.Runtime.RXClass oc = oid.ObjectClass;
                        if (oc == null || (!oc.IsDerivedFrom(blockRx) && !oc.IsDerivedFrom(lineRx) && !oc.IsDerivedFrom(polyRx) && !oc.IsDerivedFrom(circRx)))
                            continue;
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        string lyr = (ent.Layer ?? "").ToUpperInvariant();

                        if (lyr == "A-WALLS" || lyr == "A-WALL" || lyr.StartsWith("A-WALL") || lyr.StartsWith("I-WALL") || lyr == "WALL" || lyr == "WALLS")
                        {
                            if (ent is Line)
                            {
                                Line ln = (Line)ent;
                                Point2d a = new Point2d(ln.StartPoint.X, ln.StartPoint.Y);
                                Point2d b = new Point2d(ln.EndPoint.X, ln.EndPoint.Y);
                                if (a.GetDistanceTo(b) >= 0.12 * upm) wallSegs.Add(new Point2d[] { a, b });
                            }
                            else if (ent is AcadPolyline)
                            {
                                AcadPolyline pl = (AcadPolyline)ent;
                                int sc = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                                for (int i = 0; i < sc; i++)
                                {
                                    Point2d a = pl.GetPoint2dAt(i);
                                    Point2d b = pl.GetPoint2dAt((i + 1) % pl.NumberOfVertices);
                                    if (a.GetDistanceTo(b) >= 0.12 * upm) wallSegs.Add(new Point2d[] { a, b });
                                }
                            }
                            continue;
                        }

                        if (ent is BlockReference)
                        {
                            BlockReference br = (BlockReference)ent;
                            string bName = (br.Name ?? "").ToUpperInvariant();
                            if (lyr == "E-LTG-FIXT" || bName.Contains("LAMP") || bName.Contains("DOWNLIGHT") || bName.Contains("SPOT") || bName.Contains("LED_"))
                            {
                                Point2d pos = new Point2d(br.Position.X, br.Position.Y);
                                try
                                {
                                    Extents3d ex = br.GeometricExtents;
                                    pos = new Point2d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5, (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5);
                                }
                                catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.LampExt", ex); }
                                items.Add(new ShopSnapCandidate { Point = pos, Kind = "lamp_box", Tag = "⊕ سنتر لمبة", RadiusU = tightR });
                            }
                            else if (lyr == "E-LTG-SW" || lyr == "E-LTG-SW-BOX")
                            {
                                rawSwitches.Add(new Point2d(br.Position.X, br.Position.Y));
                            }
                            else if (lyr == "E-PWR-SOCK")
                            {
                                string k = bName.Contains("AC") ? "ac_box" : "socket_box";
                                items.Add(new ShopSnapCandidate
                                {
                                    Point = new Point2d(br.Position.X, br.Position.Y),
                                    Kind = k,
                                    Tag = k == "ac_box" ? "⊕ بوكس تكييف" : "⊕ علبة فيش",
                                    RadiusU = tightR
                                });
                            }
                            else if (lyr == "E-PANEL")
                            {
                                items.Add(new ShopSnapCandidate
                                {
                                    Point = new Point2d(br.Position.X, br.Position.Y),
                                    Kind = "panel",
                                    Tag = "⊕ لوحة كهرباء",
                                    RadiusU = 0.20 * upm
                                });
                            }
                        }
                        else if (ent is Circle && lyr == "E-LTG-FIXT")
                        {
                            Circle c = (Circle)ent;
                            items.Add(new ShopSnapCandidate
                            {
                                Point = new Point2d(c.Center.X, c.Center.Y),
                                Kind = "lamp_box",
                                Tag = "⊕ سنتر لمبة",
                                RadiusU = tightR
                            });
                        }
                    }

                    // Add 4 perimeter edge ports around existing Shop Boxes so conduits enter edges cleanly without center-lock
                    CadToolExecutor.ShopDynamicNetworkState st = CadToolExecutor.GetOrLoadShopState(db);
                    if (st != null && st.Routes != null)
                    {
                        double portR = 0.09 * upm;
                        for (int ri = 0; ri < st.Routes.Count; ri++)
                        {
                            CadToolExecutor.ShopRouteRecord r = st.Routes[ri];
                            if (r.Boxes == null) continue;
                            for (int bi = 0; bi < r.Boxes.Count; bi++)
                            {
                                CadToolExecutor.ShopBoxNodeRecord bx = r.Boxes[bi];
                                double hw = Math.Max(0.06 * upm, bx.WidthUnits * 0.52);
                                double hh = Math.Max(0.05 * upm, bx.HeightUnits * 0.52);
                                Point2d[] ports = new Point2d[]
                                {
                                    new Point2d(bx.X + hw, bx.Y),
                                    new Point2d(bx.X - hw, bx.Y),
                                    new Point2d(bx.X, bx.Y + hh),
                                    new Point2d(bx.X, bx.Y - hh)
                                };
                                for (int pi = 0; pi < ports.Length; pi++)
                                {
                                    items.Add(new ShopSnapCandidate { Point = ports[pi], Kind = "box_port", Tag = "⊕ طرف علبة", RadiusU = portR });
                                }
                            }
                        }
                    }
                    tr.Commit();
                }

                // Resolve switch wall centers in memory (0 extra transactions)
                for (int si = 0; si < rawSwitches.Count; si++)
                {
                    Point2d sp = rawSwitches[si];
                    double bestD = 0.55 * upm;
                    Point2d wallPos = sp;
                    for (int wi = 0; wi < wallSegs.Count; wi++)
                    {
                        Point2d a = wallSegs[wi][0], b = wallSegs[wi][1];
                        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
                        if (l2 < 1e-8) continue;
                        double t = Math.Max(0.0, Math.Min(1.0, ((sp.X - a.X) * dx + (sp.Y - a.Y) * dy) / l2));
                        Point2d pr = new Point2d(a.X + t * dx, a.Y + t * dy);
                        double d = pr.GetDistanceTo(sp);
                        if (d < bestD)
                        {
                            bestD = d;
                            double vx = sp.X - pr.X, vy = sp.Y - pr.Y;
                            double vl = Math.Sqrt(vx * vx + vy * vy);
                            if (vl > 1e-5)
                                wallPos = new Point2d(pr.X - (vx / vl) * (0.045 * upm), pr.Y - (vy / vl) * (0.045 * upm));
                            else
                                wallPos = pr;
                        }
                    }
                    items.Add(new ShopSnapCandidate { Point = wallPos, Kind = "switch_box", Tag = "⊕ مفتاح بالحائط", RadiusU = tightR });
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.SnapCache", ex); }
            if (db != null && db.UnmanagedObject != IntPtr.Zero)
            {
                lock (s_reactorLock)
                {
                    s_snapCacheByDb[db.UnmanagedObject] = new CachedSnapCacheEntry { NonAiVersion = nonAiVer, Items = new List<ShopSnapCandidate>(items) };
                }
            }
            return items;
        }

        private static string MatchFromSnapCache(
            List<ShopSnapCandidate> cache,
            Point2d rawPt,
            double unitsPerM,
            out Point2d snappedPt,
            out string detectedBoxKind)
        {
            snappedPt = rawPt;
            detectedBoxKind = null;
            if (cache == null || cache.Count == 0) return "";
            double bestDist = double.MaxValue;
            string bestTag = "";
            for (int i = 0; i < cache.Count; i++)
            {
                ShopSnapCandidate c = cache[i];
                double d = Math.Sqrt(Math.Pow(c.Point.X - rawPt.X, 2.0) + Math.Pow(c.Point.Y - rawPt.Y, 2.0));
                if (d <= c.RadiusU && d < bestDist)
                {
                    bestDist = d;
                    snappedPt = c.Point;
                    detectedBoxKind = c.Kind;
                    bestTag = c.Tag;
                }
            }
            return bestTag;
        }

        private static void SnapAndDetectDeviceNearPoint(
            Database db,
            Point2d rawPt,
            double unitsPerM,
            out Point2d snappedPt,
            out string detectedBoxKind)
        {
            List<ShopSnapCandidate> cache = BuildShopSnapCache(db, unitsPerM);
            MatchFromSnapCache(cache, rawPt, unitsPerM, out snappedPt, out detectedBoxKind);
        }

        private static string PromptBoxChoiceAtDeviceCursor(string suggestedKind)
        {
            string picked = suggestedKind;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.RightToLeft = RightToLeft.Yes;

            string sugLabel = CadToolExecutor.DefaultBoxLabelAr(suggestedKind);
            ToolStripMenuItem primary = new ToolStripMenuItem("✓ وضع " + sugLabel);
            primary.Font = new WinFont(menu.Font, FontStyle.Bold);
            primary.Click += delegate { picked = suggestedKind; };
            menu.Items.Add(primary);
            menu.Items.Add(new ToolStripSeparator());

            string[,] others = new string[,]
            {
                { "lamp_box", "بوكس لمبة (Lamp Box)" },
                { "ac_box", "بوكس تكييف (AC Box)" },
                { "socket_box", "علبة فيش/بريزة (Socket Box)" },
                { "switch_box", "علبة مفتاح إنارة (Switch Box)" },
                { "junction_box", "علبة تجميع (Junction Box)" },
                { "pull_box", "علبة ترييح (Pull Box)" }
            };
            for (int i = 0; i < others.GetLength(0); i++)
            {
                string k = others[i, 0];
                if (string.Equals(k, suggestedKind, StringComparison.OrdinalIgnoreCase)) continue;
                ToolStripMenuItem it = new ToolStripMenuItem("+ " + others[i, 1]);
                it.Click += delegate { picked = k; };
                menu.Items.Add(it);
            }
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem skip = new ToolStripMenuItem("نقطة مسار فقط (بدون علبة هنا)");
            skip.Click += delegate { picked = ""; };
            menu.Items.Add(skip);

            ShowMenuSync(menu, Cursor.Position);
            return picked;
        }

        private void RunInteractiveShopSession(List<Point2d> initialVerts, CadToolExecutor.ShopRouteConfig overrideCfg)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            EnsureShopContextMenu();
            Editor ed = doc.Editor;
            Database db = doc.Database;

            double unitsPerM = CadToolExecutor.GetShopUnitsPerMeters(db);
            CadToolExecutor.ShopRouteConfig cfg = overrideCfg != null ? overrideCfg : s_sharedShopCfg;
            Dictionary<string, List<string>> panels = CadToolExecutor.DiscoverPanelsAndCircuitsFromDrawing(db);
            if (string.IsNullOrEmpty(cfg.PanelName))
            {
                foreach (KeyValuePair<string, List<string>> kv in panels)
                {
                    cfg.PanelName = kv.Key;
                    if (kv.Value.Count > 0) cfg.CircuitName = kv.Value[0];
                    break;
                }
            }

            List<ShopSnapCandidate> snapCache = BuildShopSnapCache(db, unitsPerM);
            object prevShortcut = null;
            try { prevShortcut = AcadApp.GetSystemVariable("SHORTCUTMENU"); } catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.GetShortcut", ex); }
            try { AcadApp.SetSystemVariable("SHORTCUTMENU", 11); } catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.SetShortcut", ex); }

            ShopQuickBarForm bar = OpenOrRefreshShopQuickBar(doc);
            s_isInteractiveShopActive = true;
            try
            {
                ed.WriteMessage("\n[AI-Engineer Shop] اختر الإعدادات من الشريط العلوي ثم اضغط النقاط بالماوس (اضغط V لرسم كيرف 3 نقاط | O لتغيير الزاوية: حر/45°/30°/90° | F أو Enter للإنهاء).\n");

                List<Point2d> verts = initialVerts != null ? new List<Point2d>(initialVerts) : new List<Point2d>();
                List<double> bulges = new List<double>();
                for (int vi = 0; vi < verts.Count; vi++) bulges.Add(0.0);
                List<CadToolExecutor.ShopBoxNodeRecord> pendingBoxes = new List<CadToolExecutor.ShopBoxNodeRecord>();
                string pendingBoxInsertKind = null;
                Point2d? arcMidPt = null;
                bool sessionDone = false;

                while (!sessionDone)
                {
                    if (!string.IsNullOrEmpty(pendingBoxInsertKind))
                    {
                        ed.WriteMessage("\n[شوب دروينج] اختر موضع " +
                            CadToolExecutor.DefaultBoxLabelAr(pendingBoxInsertKind) + " على المسار...\n");
                    }

                    ShopConduitDrawJig jig = new ShopConduitDrawJig(verts, bulges, arcMidPt, cfg, unitsPerM, pendingBoxInsertKind, snapCache);
                    PromptResult dr = ed.Drag(jig);

                    if (dr.Status == PromptStatus.Cancel)
                    {
                        if (arcMidPt.HasValue)
                        {
                            arcMidPt = null;
                            ed.WriteMessage("\n[قوس/كيرف] تم إلغاء القوس والعودة للرسم المستقيم.\n");
                            continue;
                        }
                        verts.Clear();
                        bulges.Clear();
                        pendingBoxes.Clear();
                        pendingBoxInsertKind = null;
                        ed.WriteMessage("\n[AI-Engineer] تم إلغاء المسار الحالي.\n");
                        break;
                    }

                    if (dr.Status == PromptStatus.Keyword)
                    {
                        string kw = (dr.StringResult ?? "").Trim().ToLowerInvariant();
                        if (kw == "menu")
                        {
                            string boxChoice = ShowCascadingShopMenu(Cursor.Position, cfg, panels, verts, pendingBoxes,
                                delegate { sessionDone = true; });
                            if (bar != null && !bar.IsDisposed) bar.RefreshLabels();
                            if (!string.IsNullOrEmpty(boxChoice))
                                pendingBoxInsertKind = boxChoice;
                            continue;
                        }
                        if (kw == "panel")
                        {
                            ShowPanelMenuAt(Cursor.Position, cfg, panels);
                            if (bar != null && !bar.IsDisposed) bar.RefreshLabels();
                            continue;
                        }
                        if (kw == "conduit")
                        {
                            ShowCarrierMenuAt(Cursor.Position, cfg);
                            if (bar != null && !bar.IsDisposed) bar.RefreshLabels();
                            continue;
                        }
                        if (kw == "wire")
                        {
                            PromptCustomWiresDialog(cfg, db);
                            if (bar != null && !bar.IsDisposed) bar.RefreshLabels();
                            continue;
                        }
                        if (kw == "arc")
                        {
                            if (verts.Count == 0)
                            {
                                PromptPointOptions pStartOpt = new PromptPointOptions("\n[قوس/كيرف] حدد نقطة بداية القوس: ");
                                PromptPointResult pStartRes = ed.GetPoint(pStartOpt);
                                if (pStartRes.Status != PromptStatus.OK) continue;
                                Point2d st2d = new Point2d(pStartRes.Value.X, pStartRes.Value.Y);
                                Point2d snSt; string dkSt;
                                MatchFromSnapCache(snapCache, st2d, unitsPerM, out snSt, out dkSt);
                                verts.Add(snSt);
                                bulges.Add(0.0);
                            }
                            PromptPointOptions pMidOpt = new PromptPointOptions("\n[قوس/كيرف] اضغط نقطة وسطية يمر بها الكيرف: ");
                            pMidOpt.BasePoint = new Point3d(verts[verts.Count - 1].X, verts[verts.Count - 1].Y, 0.0);
                            pMidOpt.UseBasePoint = true;
                            PromptPointResult pMidRes = ed.GetPoint(pMidOpt);
                            if (pMidRes.Status == PromptStatus.OK)
                            {
                                arcMidPt = new Point2d(pMidRes.Value.X, pMidRes.Value.Y);
                                ed.WriteMessage("\n[قوس/كيرف] حرّك الماوس الآن واضغط نقطة نهاية القوس...\n");
                            }
                            continue;
                        }
                        if (kw == "box") { pendingBoxInsertKind = "junction_box"; continue; }
                        if (kw == "pullbox") { pendingBoxInsertKind = "pull_box"; continue; }
                        if (kw == "switch") { pendingBoxInsertKind = "switch_box"; continue; }
                        if (kw == "lamp") { pendingBoxInsertKind = "lamp_box"; continue; }
                        if (kw == "socket") { pendingBoxInsertKind = "socket_box"; continue; }
                        if (kw == "ac") { pendingBoxInsertKind = "ac_box"; continue; }
                        if (kw == "ortho")
                        {
                            if (!cfg.OrthoLock || cfg.SnapAngleStepDeg < 1.0)
                            {
                                cfg.OrthoLock = true;
                                cfg.SnapAngleStepDeg = 90.0;
                            }
                            else if (Math.Abs(cfg.SnapAngleStepDeg - 90.0) < 0.5)
                            {
                                cfg.SnapAngleStepDeg = 45.0;
                            }
                            else if (Math.Abs(cfg.SnapAngleStepDeg - 45.0) < 0.5)
                            {
                                cfg.SnapAngleStepDeg = 30.0;
                            }
                            else
                            {
                                cfg.OrthoLock = false;
                                cfg.SnapAngleStepDeg = 0.0;
                            }
                            if (bar != null && !bar.IsDisposed) bar.RefreshLabels();
                            ed.WriteMessage("\n[AI-Engineer Shop] وضع الزاوية الآن: " +
                                (cfg.OrthoLock && cfg.SnapAngleStepDeg >= 1.0 ? (cfg.SnapAngleStepDeg.ToString("0", CultureInfo.InvariantCulture) + "°") : "حر (جميع الزوايا)") + "\n");
                            continue;
                        }
                        if (kw == "undo")
                        {
                            if (arcMidPt.HasValue) { arcMidPt = null; continue; }
                            if (verts.Count > 0)
                            {
                                verts.RemoveAt(verts.Count - 1);
                                if (bulges.Count > verts.Count) bulges.RemoveAt(bulges.Count - 1);
                                if (bulges.Count > 0) bulges[bulges.Count - 1] = 0.0;
                            }
                            continue;
                        }
                        if (kw == "finish")
                        {
                            sessionDone = true;
                            continue;
                        }
                    }

                    if (dr.Status == PromptStatus.None)
                    {
                        sessionDone = true;
                        continue;
                    }

                    if (dr.Status == PromptStatus.OK)
                    {
                        string barBox = ConsumePendingBoxKindFromBar();
                        if (!string.IsNullOrEmpty(barBox) && string.IsNullOrEmpty(pendingBoxInsertKind))
                            pendingBoxInsertKind = barBox;

                        Point2d rawPicked = new Point2d(jig.CurrentPoint.X, jig.CurrentPoint.Y);
                        Point2d picked;
                        string detectedKind;
                        string sTag = MatchFromSnapCache(snapCache, rawPicked, unitsPerM, out picked, out detectedKind);
                        if (string.IsNullOrEmpty(sTag) && verts.Count > 0 && !arcMidPt.HasValue)
                            picked = SnapPointByAngleStep(verts[verts.Count - 1], rawPicked, cfg);

                        // Auto-assign lamp_box / switch_box / ac_box / socket_box IMMEDIATELY without interrupting with popup menus!
                        // Menu only opens on explicit Right-Click (Menu/M).
                        if (string.IsNullOrEmpty(pendingBoxInsertKind) &&
                            !string.IsNullOrEmpty(detectedKind) &&
                            detectedKind != "panel" &&
                            detectedKind != "box_port")
                        {
                            pendingBoxInsertKind = detectedKind;
                        }

                        if (arcMidPt.HasValue && verts.Count > 0 && verts[verts.Count - 1].GetDistanceTo(picked) > 1e-4)
                        {
                            double arcB = CadToolExecutor.ComputeThreePointArcBulge(verts[verts.Count - 1], arcMidPt.Value, picked);
                            while (bulges.Count < verts.Count) bulges.Add(0.0);
                            bulges[verts.Count - 1] = arcB;
                            verts.Add(picked);
                            bulges.Add(0.0);
                            arcMidPt = null;
                        }
                        else if (verts.Count == 0 || verts[verts.Count - 1].GetDistanceTo(picked) > 1e-4)
                        {
                            verts.Add(picked);
                            while (bulges.Count < verts.Count) bulges.Add(0.0);
                        }

                        if (!string.IsNullOrEmpty(pendingBoxInsertKind))
                        {
                            CadToolExecutor.ShopBoxNodeRecord box = new CadToolExecutor.ShopBoxNodeRecord();
                            box.BoxId = Guid.NewGuid().ToString("N").Substring(0, 6);
                            box.BoxKind = pendingBoxInsertKind;
                            box.BoxLabelAr = CadToolExecutor.DefaultBoxLabelAr(pendingBoxInsertKind);
                            box.X = picked.X;
                            box.Y = picked.Y;
                            box.VerticalDropM = CadToolExecutor.ComputeVerticalDropForNodeM(cfg, box.BoxKind);
                            pendingBoxes.Add(box);

                            if (box.BoxKind == "lamp_box")
                            {
                                box.AngleRad = 0.0;
                            }
                            else if (verts.Count >= 2)
                            {
                                Vector2d dir = picked - verts[verts.Count - 2];
                                box.AngleRad = Math.Atan2(dir.Y, dir.X);
                            }

                            ed.WriteMessage("\n[شوب دروينج] تمت إضافة " + box.BoxLabelAr + " على المسار.\n");
                            pendingBoxInsertKind = null;
                        }
                    }
                }

                if (verts.Count >= 2)
                {
                    if (bar != null && !bar.IsDisposed) bar.RefreshLabels();

                    using (doc.LockDocument())
                    {
                        CadToolExecutor.ShopRouteRecord route = CadToolExecutor.CommitShopRouteFromUI(doc, cfg, verts, pendingBoxes, bulges);
                        if (!cfg.AutoUpdateBoqOnDraw) MarkShopBoqPending(doc.Database);

                        ed.WriteMessage(string.Format(
                            CultureInfo.InvariantCulture,
                            "\n[AI-Engineer Shop] تم تنفيذ {0}/{1} ({2}): طول أفقي {3:0.00}م | صاعد/نازل {4:0.00}م | أعواد ({5:0.##}م): {6} | جلب: {7} | أكواع: {8} | {9}\n",
                            route.Config.PanelName,
                            route.Config.CircuitName,
                            route.Config.FormatConductorSummary(),
                            route.TotalHorizontalM,
                            route.TotalVerticalDropM,
                            route.Config.StandardStickLengthM,
                            route.TotalSticksWithOffcutReuse,
                            route.TotalCouplings,
                            route.TotalElbows,
                            route.ConduitFillNote));
                        if (route.PullBoxRecommended && !string.IsNullOrEmpty(route.PullBoxRecommendationNote))
                            ed.WriteMessage("[AI-Engineer Shop تحذير] " + route.PullBoxRecommendationNote + "\n");
                    }
                }
            }
            finally
            {
                s_isInteractiveShopActive = false;
                if (bar != null && !bar.IsDisposed) bar.RefreshLabels();
                try { if (prevShortcut != null) AcadApp.SetSystemVariable("SHORTCUTMENU", prevShortcut); } catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.RestoreShortcut", ex); }
            }
        }

        private void RunEditOrBranchRouteSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;
            Database db = doc.Database;
            double unitsPerM = CadToolExecutor.GetShopUnitsPerMeters(db);

            PromptPointOptions ppo = new PromptPointOptions("\n[شوب دروينج - تعديل/نقطة/تفريع] اضغط على أي مسار ماسورة مرسوم لاختيار الإجراء: ");
            ppo.AllowNone = true;
            PromptPointResult ppr = ed.GetPoint(ppo);
            if (ppr.Status != PromptStatus.OK) return;

            Point2d clickPt = new Point2d(ppr.Value.X, ppr.Value.Y);
            CadToolExecutor.ShopRouteRecord route;
            int insertIdx;
            Point2d projPt;
            if (!CadToolExecutor.TryFindClosestRouteAndSegment(db, clickPt, 1.5, out route, out insertIdx, out projPt))
            {
                ed.WriteMessage("\n[AI-Engineer] اضغط بالقرب من مسار شوب دروينج مرسوم لتعديله أو التفريع منه.\n");
                return;
            }

            string action = "";
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;
            ToolStripMenuItem mAdd = new ToolStripMenuItem("+ إضافة نقطة وتعديل المسار (Add Vertex & Drag)");
            mAdd.Font = new WinFont(m.Font, FontStyle.Bold);
            mAdd.Click += delegate { action = "add_vertex"; };
            ToolStripMenuItem mMoveV = new ToolStripMenuItem("✎ تحريك نقطة موجودة بالمسار (Move Vertex)");
            mMoveV.Click += delegate { action = "move_vertex"; };
            ToolStripMenuItem mFillet = new ToolStripMenuItem("🔧 فيليت / دمج مع خط أو لينية أخرى (Fillet & Merge)");
            mFillet.Click += delegate { action = "fillet_join"; };
            ToolStripMenuItem mBrSw = new ToolStripMenuItem("↳ سحب فرع من هنا للسويتش (3x1.5mm² L+N+E)");
            mBrSw.Click += delegate { action = "branch_switch"; };
            ToolStripMenuItem mBrLamp = new ToolStripMenuItem("↳ سحب فرع من هنا للمبات (3x1.5mm² L+R+E)");
            mBrLamp.Click += delegate { action = "branch_lamp"; };
            ToolStripMenuItem mBrCur = new ToolStripMenuItem("↳ سحب فرع من هنا بالتشكيلة الحالية (" + s_sharedShopCfg.FormatConductorSummary() + ")");
            mBrCur.Click += delegate { action = "branch_current"; };
            ToolStripMenuItem mEditWires = new ToolStripMenuItem("⚡ تعديل الأسلاك/الكابل لهذا المسار (" + route.Config.FormatConductorSummary() + ")");
            mEditWires.Click += delegate { action = "edit_wires"; };
            ToolStripMenuItem mRenum = new ToolStripMenuItem("🔄 إعادة ترقيم اللينيات من اللوحة الرئيسية");
            mRenum.Click += delegate { action = "renumber"; };
            ToolStripMenuItem mRemV = new ToolStripMenuItem("✕ حذف أقرب نقطة كسر بالمسار");
            mRemV.Click += delegate { action = "remove_vertex"; };
            m.Items.AddRange(new ToolStripItem[] { mAdd, mMoveV, mFillet, new ToolStripSeparator(), mBrSw, mBrLamp, mBrCur, new ToolStripSeparator(), mEditWires, mRenum, mRemV });
            ShowMenuSync(m, Cursor.Position);

            if (string.IsNullOrEmpty(action)) return;

            if (action == "fillet_join")
            {
                RunFilletJoinRoutesSession();
                return;
            }
            if (action == "renumber")
            {
                RunRenumberFromPanelSession();
                return;
            }
            if (action == "move_vertex")
            {
                int vIdx;
                if (!CadToolExecutor.TryFindClosestCornerVertexIndex(route, clickPt, unitsPerM, out vIdx))
                {
                    ed.WriteMessage("\n[AI-Engineer] اضغط بالقرب من نقطة/زاوية على المسار لتحريكها.\n");
                    return;
                }
                ShopVertexDragJig moveJig = new ShopVertexDragJig(route.Vertices, vIdx, route.Vertices[vIdx], route.Config, unitsPerM, true);
                PromptResult mr = ed.Drag(moveJig);
                if (mr.Status == PromptStatus.OK)
                {
                    using (doc.LockDocument())
                    {
                        s_syncInProgress = true;
                        try
                        {
                            List<ObjectId> c = new List<ObjectId>();
                            List<ObjectId> er = new List<ObjectId>();
                            CadToolExecutor.TryReplaceVertexOnRoute(doc, route, vIdx, new Point2d(moveJig.CurrentPoint.X, moveJig.CurrentPoint.Y), c, er);
                            ed.WriteMessage("\n[AI-Engineer] تم تحريك النقطة وإعادة حساب المسار والكميات بنجاح.\n");
                        }
                        finally { s_syncInProgress = false; }
                    }
                }
                return;
            }

            if (action == "add_vertex")
            {
                ShopVertexDragJig dragJig = new ShopVertexDragJig(route.Vertices, insertIdx, projPt, route.Config, unitsPerM, false);
                PromptResult dr = ed.Drag(dragJig);
                if (dr.Status == PromptStatus.OK)
                {
                    using (doc.LockDocument())
                    {
                        s_syncInProgress = true;
                        try
                        {
                            List<ObjectId> created = new List<ObjectId>();
                            List<ObjectId> erased = new List<ObjectId>();
                            CadToolExecutor.TryApplyInsertedVertexToRoute(
                                doc, route, insertIdx, new Point2d(dragJig.CurrentPoint.X, dragJig.CurrentPoint.Y), created, erased);
                            ed.WriteMessage("\n[AI-Engineer] تمت إضافة النقطة وتحديث مسار " + route.Config.PanelName + "/" + route.Config.CircuitName + " بالكامل.\n");
                        }
                        finally { s_syncInProgress = false; }
                    }
                }
            }
            else if (action == "remove_vertex")
            {
                using (doc.LockDocument())
                {
                    s_syncInProgress = true;
                    try
                    {
                        string msg;
                        CadToolExecutor.TryRemoveNearestCornerVertex(doc, clickPt, out msg);
                        ed.WriteMessage("\n[AI-Engineer] " + msg + "\n");
                    }
                    finally { s_syncInProgress = false; }
                }
            }
            else if (action == "edit_wires")
            {
                CadToolExecutor.ShopRouteConfig editCfg = route.Config.Clone();
                PromptCustomWiresDialog(editCfg);
                using (doc.LockDocument())
                {
                    s_syncInProgress = true;
                    try
                    {
                        List<ObjectId> created = new List<ObjectId>();
                        List<ObjectId> erased = new List<ObjectId>();
                        CadToolExecutor.ShopRouteRecord upd;
                        string msg;
                        CadToolExecutor.TryAssignConductorsToExistingRoute(doc, route.RouteId, null, editCfg, created, erased, out upd, out msg);
                        ed.WriteMessage("\n[AI-Engineer] " + msg + "\n");
                    }
                    finally { s_syncInProgress = false; }
                }
            }
            else if (action.StartsWith("branch_", StringComparison.Ordinal))
            {
                CadToolExecutor.ShopRouteRecord parentR;
                Point2d branchStart;
                string tapMsg;
                using (doc.LockDocument())
                {
                    s_syncInProgress = true;
                    try
                    {
                        if (!CadToolExecutor.TryTapBranchFromExistingRoute(doc, clickPt, out parentR, out branchStart, out tapMsg))
                        {
                            ed.WriteMessage("\n[AI-Engineer] " + tapMsg + "\n");
                            return;
                        }
                        ed.WriteMessage("\n[AI-Engineer] " + tapMsg + "\n");
                    }
                    finally { s_syncInProgress = false; }
                }

                CadToolExecutor.ShopRouteConfig bCfg = s_sharedShopCfg.Clone();
                bCfg.PanelName = parentR.Config.PanelName;
                bCfg.CircuitName = parentR.Config.CircuitName;
                if (action == "branch_switch")
                    CadToolExecutor.ApplyWirePreset(bCfg, "p+n+e", 1.5);
                else if (action == "branch_lamp")
                    CadToolExecutor.ApplyWirePreset(bCfg, "l+r+e", 1.5);
                RunInteractiveShopSession(new List<Point2d> { branchStart }, bCfg);
            }
        }

        private void RunOffsetAndFilletToLampsSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;
            Database db = doc.Database;
            double unitsPerM = CadToolExecutor.GetShopUnitsPerMeters(db);

            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n[أوفست + فيليت للكشافات] حدد الكشافات المطلوب توصيلها (أو اضغط Enter لاستخدام كل الكشافات باللوحة): ";
            pso.AllowDuplicates = false;
            PromptSelectionResult sel = ed.GetSelection(pso);

            List<Point2d> lampPts = new List<Point2d>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (sel.Status == PromptStatus.OK && sel.Value != null && sel.Value.Count > 0)
                {
                    foreach (SelectedObject so in sel.Value)
                    {
                        if (so == null) continue;
                        Entity e = tr.GetObject(so.ObjectId, OpenMode.ForRead, false) as Entity;
                        if (e == null || e.IsErased) continue;
                        if (e is Circle)
                            lampPts.Add(new Point2d(((Circle)e).Center.X, ((Circle)e).Center.Y));
                        else if (e is BlockReference)
                        {
                            try
                            {
                                Extents3d ex = ((BlockReference)e).GeometricExtents;
                                lampPts.Add(new Point2d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5, (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5));
                            }
                            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.OffLampExt", ex); }
                        }
                    }
                }
                else
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in ms)
                    {
                        Entity e = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (e == null || e.IsErased) continue;
                        if (!string.Equals(e.Layer, "E-LTG-FIXT", StringComparison.OrdinalIgnoreCase)) continue;
                        if (e is Circle) lampPts.Add(new Point2d(((Circle)e).Center.X, ((Circle)e).Center.Y));
                        else if (e is BlockReference)
                        {
                            try
                            {
                                Extents3d ex = ((BlockReference)e).GeometricExtents;
                                lampPts.Add(new Point2d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5, (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5));
                            }
                            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.OffLampAllExt", ex); }
                        }
                    }
                }
                tr.Commit();
            }

            if (lampPts.Count < 1)
            {
                ed.WriteMessage("\n[AI-Engineer] لم يتم العثور على كشافات أو دوائر إنارة لتوصيلها.\n");
                return;
            }

            PromptPointOptions p1Opt = new PromptPointOptions("\n[أوفست + فيليت] حدد النقطة الأولى لخط السنتر / المحور: ");
            PromptPointResult p1Res = ed.GetPoint(p1Opt);
            if (p1Res.Status != PromptStatus.OK) return;

            PromptPointOptions p2Opt = new PromptPointOptions("\n[أوفست + فيليت] حدد النقطة الثانية لخط السنتر / المحور: ");
            p2Opt.UseBasePoint = true;
            p2Opt.BasePoint = p1Res.Value;
            PromptPointResult p2Res = ed.GetPoint(p2Opt);
            if (p2Res.Status != PromptStatus.OK) return;

            PromptDoubleOptions pOff = new PromptDoubleOptions("\nأدخل مسافة الأوفست بالمتر عن المحور (مثلاً 0 للمسار المباشر أو 0.35 للتفريع بالفيليت): ");
            pOff.AllowNegative = false;
            pOff.AllowZero = true;
            pOff.DefaultValue = 0.35;
            PromptDoubleResult rOff = ed.GetDouble(pOff);
            double offM = (rOff.Status == PromptStatus.OK) ? rOff.Value : 0.35;

            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    string msg;
                    CadToolExecutor.ExecuteOffsetAndFilletToLamps(
                        doc,
                        new Point2d(p1Res.Value.X, p1Res.Value.Y),
                        new Point2d(p2Res.Value.X, p2Res.Value.Y),
                        lampPts,
                        offM,
                        s_sharedShopCfg,
                        out msg);
                    ed.WriteMessage("\n[AI-Engineer Shop] " + msg + "\n");
                }
                finally { s_syncInProgress = false; }
            }
        }

        private void RunConvertCadLinesToShopSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;

            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n[تحويل لشوب دروينج] حدد الخطوط أو الأوفست والفيليت المرسومة (Lines/Polylines/Arcs) واضغط Enter: ";
            PromptSelectionResult sel = ed.GetSelection(pso);
            if (sel.Status != PromptStatus.OK || sel.Value == null || sel.Value.Count == 0)
            {
                ed.WriteMessage("\n[AI-Engineer] لم يتم اختيار عناصر للتحويل.\n");
                return;
            }

            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    string msg;
                    CadToolExecutor.ConvertCadSelectionToShopRoutes(doc, sel.Value.GetObjectIds(), s_sharedShopCfg, out msg);
                    ed.WriteMessage("\n[AI-Engineer Shop] " + msg + "\n");
                }
                finally { s_syncInProgress = false; }
            }
        }

        private sealed class AcadMainWindowOwner : IWin32Window
        {
            public IntPtr Handle
            {
                get
                {
                    try { return AcadApp.MainWindow.Handle; }
                    catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.MainHwnd", ex); return IntPtr.Zero; }
                }
            }
        }

        // Zero-lag Rubber-Band Jig with geometry caching, pure 2D snap, 3-pt Arc live preview & live target ring
        private sealed class ShopConduitDrawJig : DrawJig
        {
            private readonly List<Point2d> _fixedVertices;
            private readonly List<double> _fixedBulges;
            private readonly Point2d? _arcMidPt;
            private readonly CadToolExecutor.ShopRouteConfig _cfg;
            private readonly double _unitsPerM;
            private readonly string _pendingBoxKind;
            private readonly List<ShopSnapCandidate> _snapCache;
            public Point3d CurrentPoint;

            private Point2d _lastEvalPt = new Point2d(double.NaN, double.NaN);
            private Point2d _cachedTarget2d;
            private string _cachedSnapTag = "";
            private AcadPolyline _cachedPl;
            private readonly List<Point3d> _cachedCoupPts = new List<Point3d>();
            private readonly List<double> _cachedCoupAngs = new List<double>();
            private string _cachedHud = "";

            public ShopConduitDrawJig(
                List<Point2d> fixedVertices,
                List<double> fixedBulges,
                Point2d? arcMidPt,
                CadToolExecutor.ShopRouteConfig cfg,
                double unitsPerM,
                string pendingBoxKind,
                List<ShopSnapCandidate> snapCache)
            {
                _fixedVertices = fixedVertices;
                _fixedBulges = fixedBulges ?? new List<double>();
                _arcMidPt = arcMidPt;
                _cfg = cfg;
                _unitsPerM = Math.Max(1e-6, unitsPerM);
                _pendingBoxKind = pendingBoxKind;
                _snapCache = snapCache;
                CurrentPoint = fixedVertices.Count > 0
                    ? new Point3d(fixedVertices[fixedVertices.Count - 1].X, fixedVertices[fixedVertices.Count - 1].Y, 0.0)
                    : Point3d.Origin;
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                string angTxt = (_cfg.OrthoLock && _cfg.SnapAngleStepDeg >= 1.0) ? (_cfg.SnapAngleStepDeg.ToString("0", CultureInfo.InvariantCulture) + "°") : "حر";
                string prefix = _arcMidPt.HasValue
                    ? "\n[قوس/كيرف] حدد نقطة نهاية القوس"
                    : (string.IsNullOrEmpty(_pendingBoxKind)
                        ? string.Format(CultureInfo.InvariantCulture, "\n[{0}/{1} | {2} | زاوية:{3}] حدد النقطة التالية",
                            _cfg.PanelName, _cfg.CircuitName, _cfg.FormatCarrierSummary(), angTxt)
                        : "\n[وضع " + CadToolExecutor.DefaultBoxLabelAr(_pendingBoxKind) + "] حدد الموضع على المسار");

                JigPromptPointOptions opts = new JigPromptPointOptions(prefix +
                    " [Arc/Menu/Panel/Conduit/Wire/Ortho/Lamp/AC/Socket/Switch/Box/Pullbox/Undo/Finish]: ");
                opts.Keywords.Add("Arc", "V", "قوس/كيرف (V)");
                opts.Keywords.Add("Menu", "M", "قائمة الماوس (M)");
                opts.Keywords.Add("Panel", "P", "اللوحة واللينيا (P)");
                opts.Keywords.Add("Conduit", "C", "ماسورة/مقاس (C)");
                opts.Keywords.Add("Wire", "W", "سلك/كيبل (W)");
                opts.Keywords.Add("Ortho", "O", "تغيير الزاوية (O)");
                opts.Keywords.Add("Lamp", "L", "بوكس لمبة (L)");
                opts.Keywords.Add("AC", "A", "بوكس تكييف (A)");
                opts.Keywords.Add("Socket", "K", "علبة فيش (K)");
                opts.Keywords.Add("Switch", "S", "علبة مفتاح (S)");
                opts.Keywords.Add("Box", "B", "علبة تجميع (B)");
                opts.Keywords.Add("Pullbox", "T", "علبة ترييح (T)");
                opts.Keywords.Add("Undo", "U", "تراجع نقطة (U)");
                opts.Keywords.Add("Finish", "F", "إنهاء وحصر (F)");
                opts.UserInputControls = UserInputControls.NullResponseAccepted | UserInputControls.NoNegativeResponseAccepted;

                if (_fixedVertices.Count > 0)
                {
                    Point2d last = _fixedVertices[_fixedVertices.Count - 1];
                    opts.BasePoint = new Point3d(last.X, last.Y, 0.0);
                    opts.UseBasePoint = true;
                }

                PromptPointResult res = prompts.AcquirePoint(opts);
                if (res.Status == PromptStatus.OK)
                {
                    Point3d flat = new Point3d(res.Value.X, res.Value.Y, 0.0);
                    double deadband = Math.Max(1e-4, 0.004 * _unitsPerM);
                    if (flat.DistanceTo(CurrentPoint) < deadband)
                        return SamplerStatus.NoChange;
                    CurrentPoint = flat;
                    return SamplerStatus.OK;
                }
                if (res.Status == PromptStatus.Keyword || res.Status == PromptStatus.None)
                    return SamplerStatus.OK;
                return SamplerStatus.Cancel;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                if (draw == null) return true;
                try
                {
                    Point2d cur2d = new Point2d(CurrentPoint.X, CurrentPoint.Y);
                    bool needRebuild = double.IsNaN(_lastEvalPt.X) || _lastEvalPt.GetDistanceTo(cur2d) > 0.012 * _unitsPerM;

                    if (needRebuild)
                    {
                        _lastEvalPt = cur2d;
                        Point2d snapPt;
                        string detKind;
                        _cachedSnapTag = MatchFromSnapCache(_snapCache, cur2d, _unitsPerM, out snapPt, out detKind);
                        if (string.IsNullOrEmpty(_cachedSnapTag) && _fixedVertices.Count > 0 && !_arcMidPt.HasValue)
                            snapPt = SnapPointByAngleStep(_fixedVertices[_fixedVertices.Count - 1], cur2d, _cfg);
                        _cachedTarget2d = snapPt;

                        if (_cachedPl != null) { _cachedPl.Dispose(); _cachedPl = null; }
                        _cachedCoupPts.Clear();
                        _cachedCoupAngs.Clear();
                        _cachedHud = _cachedSnapTag;

                        List<Point2d> previewVerts = new List<Point2d>(_fixedVertices);
                        List<double> previewBulges = new List<double>(_fixedBulges);
                        while (previewBulges.Count < previewVerts.Count) previewBulges.Add(0.0);
                        if (previewVerts.Count == 0 || previewVerts[previewVerts.Count - 1].GetDistanceTo(snapPt) > 1e-4)
                        {
                            if (_arcMidPt.HasValue && previewVerts.Count > 0)
                            {
                                double liveB = CadToolExecutor.ComputeThreePointArcBulge(previewVerts[previewVerts.Count - 1], _arcMidPt.Value, snapPt);
                                previewBulges[previewVerts.Count - 1] = liveB;
                            }
                            previewVerts.Add(snapPt);
                            previewBulges.Add(0.0);
                        }

                        if (previewVerts.Count >= 2)
                        {
                            bool isTray = _cfg.CarrierKind == "tray" || _cfg.CarrierKind == "ladder" || _cfg.CarrierKind == "trunking";
                            double bendU = CadToolExecutor.GetEffectiveRouteBendM(_cfg, isTray) * _unitsPerM;
                            int e90, e45, eOth;
                            List<Point2d> ec;
                            List<double> ea;
                            _cachedPl = CadToolExecutor.BuildFilletedRoutePolyline(
                                previewVerts, previewBulges, bendU, "0", isTray ? 5 : 30, null, _cfg.ElbowStyle,
                                out e90, out e45, out eOth, out ec, out ea);

                            if (_cachedPl.NumberOfVertices >= 2)
                            {
                                double totalU = 0.0;
                                try { totalU = _cachedPl.GetDistanceAtParameter(_cachedPl.EndParam); }
                                catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.PreviewDist", ex); totalU = 0.0; }

                                double lenM = totalU / _unitsPerM;
                                double stickM = Math.Max(0.5, _cfg.StandardStickLengthM);
                                int whole = (int)Math.Floor((lenM + 1e-4) / stickM);
                                double rem = Math.Max(0.0, lenM - whole * stickM);
                                int couplings = Math.Max(0, whole + (rem > 0.015 ? 1 : 0) - 1);

                                for (int k = 1; k <= couplings; k++)
                                {
                                    double d = k * stickM * _unitsPerM;
                                    if (d > 1e-4 && d < totalU - 1e-4)
                                    {
                                        try
                                        {
                                            Point3d pt = _cachedPl.GetPointAtDist(d);
                                            Vector3d dv = _cachedPl.GetFirstDerivative(pt);
                                            _cachedCoupPts.Add(pt);
                                            _cachedCoupAngs.Add(Math.Atan2(dv.Y, dv.X));
                                        }
                                        catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.CoupCache", ex); }
                                    }
                                }

                                string snapBadge = string.IsNullOrEmpty(_cachedSnapTag) ? "" : (_cachedSnapTag + " | ");
                                _cachedHud = string.Format(
                                    CultureInfo.InvariantCulture,
                                    "{0}L={1:0.00}m | Sticks({2:0.##}m): {3}+{4:0.00}m | C:{5} | E:{6}",
                                    snapBadge, lenM, stickM, whole, rem, couplings, e90 + e45 + eOth);
                            }
                        }
                    }

                    // Visual cursor snap target ring
                    if (!string.IsNullOrEmpty(_cachedSnapTag))
                    {
                        Point3d sp3 = new Point3d(_cachedTarget2d.X, _cachedTarget2d.Y, 0.0);
                        draw.SubEntityTraits.Color = 4; // Cyan snap ring
                        draw.Geometry.Circle(sp3, 0.14 * _unitsPerM, Vector3d.ZAxis);
                        double ch = 0.09 * _unitsPerM;
                        draw.Geometry.WorldLine(new Point3d(sp3.X - ch, sp3.Y, 0.0), new Point3d(sp3.X + ch, sp3.Y, 0.0));
                        draw.Geometry.WorldLine(new Point3d(sp3.X, sp3.Y - ch, 0.0), new Point3d(sp3.X, sp3.Y + ch, 0.0));
                    }

                    if (_cachedPl != null && _cachedPl.NumberOfVertices >= 2)
                    {
                        bool isTray = _cfg.CarrierKind == "tray" || _cfg.CarrierKind == "ladder" || _cfg.CarrierKind == "trunking";
                        draw.SubEntityTraits.Color = (short)(isTray ? 8 : 30);
                        draw.Geometry.Draw(_cachedPl);
                        if (isTray)
                        {
                            double halfW = Math.Max(0.025, (_cfg.TrayWidthMm / 1000.0) * 0.5) * _unitsPerM;
                            draw.SubEntityTraits.Color = 5;
                            for (int pi = 0; pi < _cachedPl.NumberOfVertices - 1; pi++)
                            {
                                Point3d a = _cachedPl.GetPoint3dAt(pi);
                                Point3d b = _cachedPl.GetPoint3dAt(pi + 1);
                                double dx = b.X - a.X, dy = b.Y - a.Y;
                                double ln = Math.Sqrt(dx * dx + dy * dy);
                                if (ln < 1e-5) continue;
                                Vector3d nrm = new Vector3d(-dy / ln * halfW, dx / ln * halfW, 0.0);
                                draw.Geometry.WorldLine(a - nrm, b - nrm);
                                draw.Geometry.WorldLine(a + nrm, b + nrm);
                            }
                        }

                        draw.SubEntityTraits.Color = 1;
                        double tickH = 0.08 * _unitsPerM;
                        for (int k = 0; k < _cachedCoupPts.Count; k++)
                        {
                            Point3d pt = _cachedCoupPts[k];
                            double ang = _cachedCoupAngs[k];
                            Vector3d nrm = new Vector3d(-Math.Sin(ang) * tickH, Math.Cos(ang) * tickH, 0.0);
                            draw.Geometry.WorldLine(pt - nrm, pt + nrm);
                            draw.Geometry.Circle(pt, tickH * 0.55, Vector3d.ZAxis);
                        }
                    }

                    if (!string.IsNullOrEmpty(_cachedHud))
                    {
                        draw.SubEntityTraits.Color = 2;
                        Point3d txtPos = new Point3d(CurrentPoint.X + 0.18 * _unitsPerM, CurrentPoint.Y + 0.18 * _unitsPerM, 0.0);
                        draw.Geometry.Text(txtPos, Vector3d.ZAxis, Vector3d.XAxis, 0.14 * _unitsPerM, 1.0, 0.0, _cachedHud);
                    }
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.WorldDraw", ex); }
                return true;
            }
        }

        // Live Jig for dragging an inserted OR existing vertex on an existing route
        private sealed class ShopVertexDragJig : DrawJig
        {
            private readonly List<Point2d> _baseVerts;
            private readonly int _targetIdx;
            private readonly CadToolExecutor.ShopRouteConfig _cfg;
            private readonly double _unitsPerM;
            private readonly bool _replaceMode;
            public Point3d CurrentPoint;

            public ShopVertexDragJig(
                List<Point2d> baseVerts,
                int targetIdx,
                Point2d startPt,
                CadToolExecutor.ShopRouteConfig cfg,
                double unitsPerM,
                bool replaceMode)
            {
                _baseVerts = baseVerts ?? new List<Point2d>();
                _replaceMode = replaceMode;
                _targetIdx = replaceMode
                    ? Math.Max(0, Math.Min(Math.Max(0, _baseVerts.Count - 1), targetIdx))
                    : Math.Max(1, Math.Min(Math.Max(1, _baseVerts.Count - 1), targetIdx));
                _cfg = cfg;
                _unitsPerM = Math.Max(1e-6, unitsPerM);
                CurrentPoint = new Point3d(startPt.X, startPt.Y, 0.0);
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions opts = new JigPromptPointOptions(_replaceMode
                    ? "\n[شوب دروينج] اسحب النقطة للموضع الجديد ثم اضغط بالماوس: "
                    : "\n[شوب دروينج] اسحب النقطة الجديدة لمكانها ثم اضغط بالماوس: ");
                opts.UserInputControls = UserInputControls.NullResponseAccepted | UserInputControls.NoNegativeResponseAccepted;
                PromptPointResult res = prompts.AcquirePoint(opts);
                if (res.Status == PromptStatus.OK)
                {
                    Point3d flat = new Point3d(res.Value.X, res.Value.Y, 0.0);
                    if (flat.DistanceTo(CurrentPoint) < Math.Max(1e-4, 0.004 * _unitsPerM))
                        return SamplerStatus.NoChange;
                    CurrentPoint = flat;
                    return SamplerStatus.OK;
                }
                if (res.Status == PromptStatus.None) return SamplerStatus.OK;
                return SamplerStatus.Cancel;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                if (draw == null || _baseVerts.Count < 2) return true;
                try
                {
                    List<Point2d> preview = new List<Point2d>(_baseVerts);
                    Point2d np = new Point2d(CurrentPoint.X, CurrentPoint.Y);
                    if (_replaceMode && _targetIdx >= 0 && _targetIdx < preview.Count)
                        preview[_targetIdx] = np;
                    else
                        preview.Insert(_targetIdx, np);
                    double bendU = Math.Max(0.12, _cfg.ElbowRadiusM) * _unitsPerM;
                    int e90, e45, eOth;
                    List<Point2d> ec;
                    List<double> ea;
                    using (AcadPolyline pl = CadToolExecutor.BuildFilletedRoutePolyline(
                        preview, bendU, "0", 4, out e90, out e45, out eOth, out ec, out ea))
                    {
                        draw.SubEntityTraits.Color = 4;
                        draw.Geometry.Draw(pl);
                        draw.Geometry.Circle(CurrentPoint, 0.12 * _unitsPerM, Vector3d.ZAxis);
                    }
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.VertexDrag", ex); }
                return true;
            }
        }

        private void RunFilletJoinRoutesSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;
            double filletRad = Math.Max(0.12, s_sharedShopCfg.ElbowRadiusM);

            PromptEntityOptions pe1 = new PromptEntityOptions(string.Format(CultureInfo.InvariantCulture,
                "\n[فيليت ودمج مسارات | R={0:0.##}م] اختر الجزء المراد الاحتفاظ به من اللينية أو الخط الأول [Radius]: ", filletRad));
            pe1.Keywords.Add("Radius", "R", "نصف قطر الفيليت (R)");
            pe1.AllowNone = true;
            PromptEntityResult r1;
            while (true)
            {
                r1 = ed.GetEntity(pe1);
                if (r1.Status == PromptStatus.Keyword)
                {
                    PromptDoubleOptions pdo = new PromptDoubleOptions("\nأدخل نصف قطر الفيليت بالمتر (مثلاً 0.25 أو 0.40): ");
                    pdo.AllowNegative = false; pdo.AllowZero = false; pdo.DefaultValue = filletRad;
                    PromptDoubleResult dr = ed.GetDouble(pdo);
                    if (dr.Status == PromptStatus.OK) filletRad = Math.Max(0.08, dr.Value);
                    pe1.Message = string.Format(CultureInfo.InvariantCulture,
                        "\n[فيليت ودمج مسارات | R={0:0.##}م] اختر المسار أو الخط الأول: ", filletRad);
                    continue;
                }
                break;
            }
            if (r1.Status != PromptStatus.OK) return;

            PromptEntityOptions pe2 = new PromptEntityOptions(string.Format(CultureInfo.InvariantCulture,
                "\n[فيليت ودمج مسارات | R={0:0.##}م] اختر الخط الثاني أو الأوفست أو الجزء الثاني من اللينية الأخرى: ", filletRad));
            PromptEntityResult r2 = ed.GetEntity(pe2);
            if (r2.Status != PromptStatus.OK) return;

            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    string msg;
                    CadToolExecutor.ExecuteFilletJoinShopEntities(
                        doc,
                        r1.ObjectId, new Point2d(r1.PickedPoint.X, r1.PickedPoint.Y),
                        r2.ObjectId, new Point2d(r2.PickedPoint.X, r2.PickedPoint.Y),
                        filletRad,
                        out msg);
                    ed.WriteMessage("\n[AI-Engineer Shop] " + msg + "\n");
                }
                finally { s_syncInProgress = false; }
            }
            if (s_shopQuickBar != null && !s_shopQuickBar.IsDisposed) s_shopQuickBar.RefreshLabels();
        }

        private static void ExecuteShopToolFromUiAndSync(Document doc, Dictionary<string, object> args)
        {
            if (doc == null || args == null) return;
            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    Dictionary<string, object> res = CadToolExecutor.ExecuteTool(doc, "electrical_shop_drawing", args);
                    string msg = (res != null && res.ContainsKey("fitting_label_ar") && res["fitting_label_ar"] != null)
                        ? ("تمت إضافة: " + res["fitting_label_ar"])
                        : ((res != null && res.ContainsKey("error") && res["error"] != null)
                            ? res["error"].ToString()
                            : "تم التنفيذ.");
                    doc.Editor.WriteMessage("\n[AI-Engineer Shop] " + msg + "\n");
                }
                finally { s_syncInProgress = false; }
            }
            if (s_shopQuickBar != null && !s_shopQuickBar.IsDisposed) s_shopQuickBar.RefreshLabels();
        }

        private void RunApplyStyleToSelectedSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            PromptEntityOptions peo = new PromptEntityOptions("\nاختر مسار الشوب دروينج المراد تطبيق إعدادات السمك والكوع واللون عليه: ");
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            Dictionary<string, object> args = new Dictionary<string, object>
            {
                { "action", "update_route_style" },
                { "x", per.PickedPoint.X },
                { "y", per.PickedPoint.Y },
                { "conduit_line_width_mm", s_sharedShopCfg.ConduitLineWidthMm },
                { "elbow_radius_m", s_sharedShopCfg.ElbowRadiusM },
                { "custom_elbow_radius", s_sharedShopCfg.CustomElbowRadius },
                { "elbow_style", s_sharedShopCfg.ElbowStyle },
                { "tray_bend_factor", s_sharedShopCfg.TrayBendFactor },
                { "custom_color_index", s_sharedShopCfg.CustomColorIndex }
            };
            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    Dictionary<string, object> res = CadToolExecutor.ExecuteTool(doc, "electrical_shop_drawing", args);
                    ed.WriteMessage(res.ContainsKey("ok") && Convert.ToBoolean(res["ok"])
                        ? "\n[AI-Engineer Shop] تم تحديث سمك الخط ونصف قطر وزاوية الكوع للمسار بنجاح.\n"
                        : ("\n[AI-Engineer Shop] " + (res.ContainsKey("error") ? Convert.ToString(res["error"]) : "فشل التحديث") + "\n"));
                }
                finally { s_syncInProgress = false; }
            }
            if (s_shopQuickBar != null && !s_shopQuickBar.IsDisposed) s_shopQuickBar.RefreshLabels();
        }

        private void RunInteractiveTrayFittingSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string fKind = "tee_equal";
            double branchW = s_sharedShopCfg.TrayWidthMm;
            double? branchAng = null;
            bool isDrop = false;
            double dropDelta = -1.5;

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.RightToLeft = RightToLeft.Yes;
            string[,] opts = new string[,]
            {
                { "tee_equal|90", "حرف T متساوي 90° (Equal Tee)" },
                { "tee_reducing|90", "حرف T مسلوب 90° (Reducing Tee - اختيار العرض)" },
                { "tee_angled|free", "حرف T بزاوية مفتوحة (حسب حركة الماوس)" },
                { "tee_angled|45", "حرف T بزاوية 45° (Angled Wye Tee)" },
                { "tee_angled|custom", "حرف T بزاوية رقمية مخصصة..." },
                { "elbow|free", "كوع أفقي L بزاوية مفتوحة (حسب حركة الماوس)" },
                { "elbow|90", "كوع أفقي L 90° (نصف القطر = عامل × العرض)" },
                { "elbow|45", "كوع أفقي L 45° (نصف القطر = عامل × العرض)" },
                { "elbow|custom", "كوع أفقي L بزاوية رقمية مخصصة..." },
                { "cross_equal|90", "تقاطع + رباعي (Cross)" },
                { "reducer|0", "مسلوب Reducer (تغيير عرض التراي)" },
                { "drop|-1.5", "كوع نزول/صعود رأسي (Vertical Drop/Rise)" }
            };
            bool picked = false;
            for (int i = 0; i < opts.GetLength(0); i++)
            {
                string[] parts = opts[i, 0].Split('|');
                string kTag = parts[0];
                string aTag = parts[1];
                ToolStripMenuItem it = new ToolStripMenuItem(opts[i, 1]);
                it.Click += delegate
                {
                    picked = true;
                    if (kTag == "drop")
                    {
                        isDrop = true;
                        string dv = PromptSimpleInput("كوع صعود/نزول رأسي", "فرق المنسوب بالمتر (سالب للنزول، موجب للصعود):", "-1.5");
                        if (!string.IsNullOrWhiteSpace(dv))
                            double.TryParse(dv.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out dropDelta);
                        return;
                    }
                    fKind = (kTag == "tee_angled") ? "tee_equal" : kTag;
                    if (kTag == "tee_reducing" || kTag == "reducer")
                    {
                        string wStr = PromptSimpleInput("عرض التفريع / المسلوب", "أدخل العرض المطلوب بالمللي (مثال: 100 أو 150 أو 200):", Math.Max(50, branchW * 0.5).ToString("0", CultureInfo.InvariantCulture));
                        if (!string.IsNullOrWhiteSpace(wStr))
                            double.TryParse(wStr.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out branchW);
                    }
                    if (aTag == "custom")
                    {
                        string aStr = PromptSimpleInput("زاوية التراي (L / T)", "أدخل الزاوية بالدرجات (مثال: 30 أو 45 أو 60 أو 90):", "45");
                        double tmpA;
                        if (!string.IsNullOrWhiteSpace(aStr) && double.TryParse(aStr.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out tmpA))
                            branchAng = tmpA;
                    }
                    else
                    {
                        double tmpA;
                        if (double.TryParse(aTag, NumberStyles.Any, CultureInfo.InvariantCulture, out tmpA) && tmpA > 0)
                            branchAng = tmpA;
                    }
                };
                menu.Items.Add(it);
            }
            ShowMenuSync(menu, Cursor.Position);
            if (!picked) return;

            PromptPointResult pStart = ed.GetPoint(new PromptPointOptions("\nاختر نقطة على التراي الرئيسي (L/T/Reducer): "));
            if (pStart.Status != PromptStatus.OK) return;

            if (isDrop)
            {
                Dictionary<string, object> dArgs = new Dictionary<string, object>
                {
                    { "action", "add_tray_vertical_drop" },
                    { "x", pStart.Value.X },
                    { "y", pStart.Value.Y },
                    { "elevation_delta_m", dropDelta },
                    { "transition_back_horizontal", true }
                };
                ExecuteShopToolFromUiAndSync(doc, dArgs);
                return;
            }

            PromptPointOptions pEndOpts = new PromptPointOptions("\nاختر اتجاه ونهاية التفريع: ");
            pEndOpts.UseBasePoint = true;
            pEndOpts.BasePoint = pStart.Value;
            PromptPointResult pEnd = ed.GetPoint(pEndOpts);
            if (pEnd.Status != PromptStatus.OK) return;

            Dictionary<string, object> brArgs = new Dictionary<string, object>
            {
                { "action", "add_tray_branch" },
                { "fitting_kind", fKind },
                { "branch_width_mm", branchW },
                { "tray_bend_factor", s_sharedShopCfg.TrayBendFactor },
                { "points", new List<object> {
                    new List<object> { pStart.Value.X, pStart.Value.Y },
                    new List<object> { pEnd.Value.X, pEnd.Value.Y }
                } }
            };
            if (branchAng.HasValue) brArgs["branch_angle_deg"] = branchAng.Value;
            ExecuteShopToolFromUiAndSync(doc, brArgs);
        }

        private static void ShowAngleLockMenuAt(Point pt, CadToolExecutor.ShopRouteConfig cfg)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;
            double[] steps = new double[] { 90.0, 45.0, 30.0, 15.0, 0.0 };
            string[] labels = new string[]
            {
                "⊥ تعامد قياسي (90°)",
                "∠ مضاعفات 45° (0 / 45 / 90 / 135°)",
                "∠ مضاعفات 30° (0 / 30 / 60 / 90°)",
                "∠ مضاعفات 15° (دقيق)",
                "حر (أي زاوية بدون تقييد)"
            };
            for (int i = 0; i < steps.Length; i++)
            {
                double st = steps[i];
                ToolStripMenuItem it = new ToolStripMenuItem(labels[i]);
                it.Checked = (!cfg.OrthoLock && st < 1.0) || (cfg.OrthoLock && Math.Abs(cfg.SnapAngleStepDeg - st) < 0.5);
                it.Click += delegate
                {
                    cfg.SnapAngleStepDeg = st;
                    cfg.OrthoLock = st >= 1.0;
                };
                m.Items.Add(it);
            }
            ShowMenuSync(m, pt);
        }

        private static void ShowGeometryAndElbowMenuAt(Point pt, CadToolExecutor.ShopRouteConfig cfg)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;

            // 1. Line visual thickness (ConduitLineWidthMm)
            ToolStripMenuItem lwMenu = new ToolStripMenuItem("1. سماكة خط الماسورة بالرسم");
            double[] lwOpts = new double[] { 0.0, 15.0, 25.0, 35.0, 50.0, 75.0, 100.0 };
            for (int i = 0; i < lwOpts.Length; i++)
            {
                double w = lwOpts[i];
                ToolStripMenuItem it = new ToolStripMenuItem(w < 0.5 ? "تلقائي (حسب قطر الماسورة)" : (w.ToString("0", CultureInfo.InvariantCulture) + " mm"));
                it.Checked = (w < 0.5 && cfg.ConduitLineWidthMm < 0.5) || Math.Abs(cfg.ConduitLineWidthMm - w) < 0.5;
                it.Click += delegate { cfg.ConduitLineWidthMm = w; };
                lwMenu.DropDownItems.Add(it);
            }
            ToolStripMenuItem lwCustom = new ToolStripMenuItem("تخصيص سماكة مخصصة (mm)...");
            lwCustom.Click += delegate
            {
                string val = PromptSimpleInput("سماكة خط الماسورة (mm)", "أدخل السمك البصري للماسورة بالملليمتر (مثال: 40 أو 0 للتلقائي):", cfg.ConduitLineWidthMm.ToString("0", CultureInfo.InvariantCulture));
                double num;
                if (!string.IsNullOrWhiteSpace(val) && double.TryParse(val.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out num))
                    cfg.ConduitLineWidthMm = Math.Max(0.0, Math.Min(500.0, num));
            };
            lwMenu.DropDownItems.Add(new ToolStripSeparator());
            lwMenu.DropDownItems.Add(lwCustom);
            m.Items.Add(lwMenu);

            // 2. Elbow style / miter angle
            ToolStripMenuItem stMenu = new ToolStripMenuItem("2. شكل وزاوية الكوع (قوس / مشطوف 45° / حاد)");
            string[,] stOpts = new string[,]
            {
                { "arc", "قوس دائري ناعم (Smooth Arc)" },
                { "chamfer", "كوع مشطوف بزاوية 45° (Mitered Bevel)" },
                { "sharp", "زاوية حادة مباشرة (Sharp Miter)" }
            };
            for (int i = 0; i < stOpts.GetLength(0); i++)
            {
                string sk = stOpts[i, 0];
                ToolStripMenuItem it = new ToolStripMenuItem(stOpts[i, 1]);
                it.Checked = string.Equals(cfg.ElbowStyle ?? "arc", sk, StringComparison.OrdinalIgnoreCase);
                it.Click += delegate { cfg.ElbowStyle = sk; };
                stMenu.DropDownItems.Add(it);
            }
            m.Items.Add(stMenu);

            // 3. Conduit Elbow radius
            ToolStripMenuItem rMenu = new ToolStripMenuItem("3. نصف قطر قوس الكوع للمواسير (R mm)");
            double[] rOpts = new double[] { 80, 120, 180, 250, 350, 500 };
            for (int i = 0; i < rOpts.Length; i++)
            {
                double rMm = rOpts[i];
                ToolStripMenuItem it = new ToolStripMenuItem("R = " + rMm.ToString("0", CultureInfo.InvariantCulture) + " mm");
                it.Checked = cfg.CustomElbowRadius && Math.Abs(cfg.ElbowRadiusM * 1000.0 - rMm) < 2.0;
                it.Click += delegate { cfg.ElbowRadiusM = rMm / 1000.0; cfg.CustomElbowRadius = true; };
                rMenu.DropDownItems.Add(it);
            }
            ToolStripMenuItem rAuto = new ToolStripMenuItem("نصف قطر تلقائي حسب قطر الماسورة");
            rAuto.Checked = !cfg.CustomElbowRadius;
            rAuto.Click += delegate
            {
                cfg.CustomElbowRadius = false;
                cfg.ElbowRadiusM = Math.Max(0.14, (cfg.ConduitDiameterMm / 1000.0) * 5.0);
            };
            ToolStripMenuItem rCustom = new ToolStripMenuItem("إدخال نصف قطر مخصص (mm)...");
            rCustom.Click += delegate
            {
                string val = PromptSimpleInput("نصف قطر الكوع R (mm)", "أدخل نصف قطر قوس الكوع بالمللي (مثال: 220):", Math.Round(cfg.ElbowRadiusM * 1000.0).ToString("0", CultureInfo.InvariantCulture));
                double num;
                if (!string.IsNullOrWhiteSpace(val) && double.TryParse(val.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out num) && num >= 5.0)
                {
                    cfg.ElbowRadiusM = num / 1000.0;
                    cfg.CustomElbowRadius = true;
                }
            };
            rMenu.DropDownItems.Add(rAuto);
            rMenu.DropDownItems.Add(new ToolStripSeparator());
            rMenu.DropDownItems.Add(rCustom);
            m.Items.Add(rMenu);

            // 4. Cable Tray bend factor proportional to width W
            ToolStripMenuItem trMenu = new ToolStripMenuItem("4. نصف قطر كوع وزاوية التراي (حسب عرض التراي W)");
            double[] fOpts = new double[] { 0.5, 1.0, 1.5, 2.0 };
            for (int i = 0; i < fOpts.Length; i++)
            {
                double f = fOpts[i];
                double previewMm = cfg.TrayWidthMm * f;
                ToolStripMenuItem it = new ToolStripMenuItem(string.Format(CultureInfo.InvariantCulture, "{0:0.#} × العرض W (حالياً {1:0}mm)", f, previewMm));
                it.Checked = !cfg.CustomElbowRadius && Math.Abs(cfg.TrayBendFactor - f) < 0.05;
                it.Click += delegate { cfg.TrayBendFactor = f; cfg.CustomElbowRadius = false; };
                trMenu.DropDownItems.Add(it);
            }
            m.Items.Add(trMenu);

            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem applyItem = new ToolStripMenuItem("✨ تطبيق هذا السمك والكوع على مسار مرسوم باللوحة...");
            applyItem.Font = new WinFont(m.Font, FontStyle.Bold);
            applyItem.Click += delegate { SendShopCmd("_AIENGSHOPSTYLE "); };
            m.Items.Add(applyItem);

            ShowMenuSync(m, pt);
        }

        private void RunRenumberFromPanelSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            using (doc.LockDocument())
            {
                s_syncInProgress = true;
                try
                {
                    string msg;
                    CadToolExecutor.RenumberPanelCircuitsFromPanelOrder(doc, out msg);
                    doc.Editor.WriteMessage("\n[AI-Engineer Shop] " + msg + "\n");
                }
                finally { s_syncInProgress = false; }
            }
            if (s_shopQuickBar != null && !s_shopQuickBar.IsDisposed) s_shopQuickBar.RefreshLabels();
        }

        // Dynamic-Arch-style persistent 2-row floating Shop Drawing ribbon with 1-click dropdowns & box tools
        private sealed class ShopQuickBarForm : Form
        {
            private readonly CadToolExecutor.ShopRouteConfig _cfg;
            private Dictionary<string, List<string>> _panels;
            private readonly Database _db;
            private readonly Button _btnModeConduit;
            private readonly Button _btnModeWires;
            private readonly Button _btnModeCable;
            private readonly Button _btnPanel;
            private readonly Button _btnCarrier;
            private readonly Button _btnInstall;
            private readonly Button _btnConductor;
            private readonly Button _btnColor;
            private readonly Button _btnGeometry;
            private readonly Button _btnCrossing;
            private readonly Button _btnOrtho;
            private readonly Button _btnBoqMode;
            private readonly Button _btnDrawRoute;
            private readonly Button _btnEditRoute;
            private readonly Button _btnSplitRoute;
            private readonly Button _btnTraceCurve;
            private readonly Button _btnTrayFitting;
            private readonly Button _btnFilletJoin;
            private readonly Button _btnRenumber;
            private readonly Button _btnOffsetFillet;
            private readonly Button _btnConvertCad;
            private readonly Button _btnBoxLamp;
            private readonly Button _btnBoxAc;
            private readonly Button _btnBoxSock;
            private readonly Button _btnBoxSw;
            private readonly Button _btnBoxJunc;
            private readonly Button _btnBoxPull;
            private readonly Button _btnAssignWire;
            private readonly Button _btnCircBoq;
            private readonly Button _btnBoq;
            private readonly Button _btnClose;

            public ShopQuickBarForm(
                CadToolExecutor.ShopRouteConfig cfg,
                Dictionary<string, List<string>> panels,
                Database db)
            {
                _cfg = cfg;
                _panels = panels;
                _db = db;

                Text = "أدوات شوب دروينج الكهرباء (مواسير خط واحد + ألوان + علب + تقاطعات ذكية)";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(390, 145);
                ShowInTaskbar = false;
                BackColor = Color.FromArgb(24, 27, 34);
                ForeColor = Color.White;
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                int maxBarW = Math.Min(1220, Math.Max(920, Screen.PrimaryScreen.WorkingArea.Width - 40));
                MaximumSize = new Size(maxBarW, 240);
                Padding = new Padding(4);

                FlowLayoutPanel outer = new FlowLayoutPanel();
                outer.AutoSize = true;
                outer.FlowDirection = WinFlowDirection.TopDown;
                outer.WrapContents = false;

                // Row 1: Dropdown configuration pickers (wrapped cleanly to fit screen width)
                FlowLayoutPanel row1 = new FlowLayoutPanel();
                row1.AutoSize = true;
                row1.WrapContents = true;
                row1.MaximumSize = new Size(maxBarW - 20, 125);
                row1.FlowDirection = WinFlowDirection.RightToLeft;

                _btnModeConduit = MakeTabBtn("وضع مواسير", Color.FromArgb(46, 125, 92));
                _btnModeWires = MakeTabBtn("وضع أسلاك", Color.FromArgb(60, 70, 90));
                _btnModeCable = MakeTabBtn("وضع كابلات", Color.FromArgb(60, 70, 90));
                _btnPanel = MakeTabBtn("لوحة ▾", Color.FromArgb(46, 86, 138));
                _btnCarrier = MakeTabBtn("ماسورة/مقاس ▾", Color.FromArgb(36, 114, 96));
                _btnInstall = MakeTabBtn("🏗 معلق (3م) ▾", Color.FromArgb(110, 82, 46));
                _btnConductor = MakeTabBtn("سلك/مقاس ▾", Color.FromArgb(142, 92, 38));
                _btnColor = MakeTabBtn("لون: تلقائي ▾", Color.FromArgb(92, 74, 140));
                _btnGeometry = MakeTabBtn("📐 الكوع والسمك ▾", Color.FromArgb(46, 114, 128));
                _btnCrossing = MakeTabBtn("تقاطع: الأقل يتقطع ▾", Color.FromArgb(62, 78, 102));
                _btnOrtho = MakeTabBtn("∠ زاوية: 90° ▾", Color.FromArgb(34, 106, 94));
                _btnBoqMode = MakeTabBtn("⚡ الحصر: خفيف", Color.FromArgb(42, 118, 86));

                _btnModeConduit.Click += delegate { _cfg.WorkMode = "conduit"; RefreshLabels(); };
                _btnModeWires.Click += delegate { _cfg.WorkMode = "wires"; if (string.Equals(_cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase)) _cfg.ConductorMode = "wires"; RefreshLabels(); };
                _btnModeCable.Click += delegate { _cfg.WorkMode = "cable"; _cfg.ConductorMode = "cable"; RefreshLabels(); };
                _btnPanel.Click += delegate { ShowPanelMenuAt(Cursor.Position, _cfg, _panels); RefreshLabels(); };
                _btnCarrier.Click += delegate { _cfg.WorkMode = "conduit"; ShowCarrierMenuAt(Cursor.Position, _cfg); RefreshLabels(); };
                _btnInstall.Click += delegate { PromptInstallationAndStickDialog(_db, _cfg); RefreshLabels(); };
                _btnConductor.Click += delegate { _cfg.WorkMode = _cfg.ConductorMode == "cable" ? "cable" : "wires"; PromptCustomWiresDialog(_cfg, _db); RefreshLabels(); };
                _btnColor.Click += delegate { ShowColorMenuAt(Cursor.Position, _cfg); RefreshLabels(); };
                _btnGeometry.Click += delegate { ShowGeometryAndElbowMenuAt(Cursor.Position, _cfg); RefreshLabels(); };
                _btnCrossing.Click += delegate { ShowCrossingMenuAt(Cursor.Position, _cfg); RefreshLabels(); };
                _btnOrtho.Click += delegate { ShowAngleLockMenuAt(Cursor.Position, _cfg); RefreshLabels(); };
                _btnBoqMode.Click += delegate { _cfg.AutoUpdateBoqOnDraw = !_cfg.AutoUpdateBoqOnDraw; RefreshLabels(); };

                row1.Controls.Add(_btnBoqMode);
                row1.Controls.Add(_btnOrtho);
                row1.Controls.Add(_btnCrossing);
                row1.Controls.Add(_btnGeometry);
                row1.Controls.Add(_btnColor);
                row1.Controls.Add(_btnConductor);
                row1.Controls.Add(_btnInstall);
                row1.Controls.Add(_btnCarrier);
                row1.Controls.Add(_btnPanel);
                row1.Controls.Add(_btnModeCable);
                row1.Controls.Add(_btnModeWires);
                row1.Controls.Add(_btnModeConduit);

                // Row 2: 1-click CAD actions (Draw Conduit + Curves + Split + Direct Boxes + Wires + BOQ)
                FlowLayoutPanel row2 = new FlowLayoutPanel();
                row2.AutoSize = true;
                row2.WrapContents = true;
                row2.MaximumSize = new Size(maxBarW - 20, 125);
                row2.FlowDirection = WinFlowDirection.RightToLeft;

                _btnDrawRoute = MakeTabBtn("▶ رسم مسار (ماوس)", Color.FromArgb(38, 132, 74));
                _btnEditRoute = MakeTabBtn("+ نقطة/تعديل", Color.FromArgb(24, 128, 132));
                _btnSplitRoute = MakeTabBtn("✂ قطع/فصل", Color.FromArgb(166, 62, 82));
                _btnTraceCurve = MakeTabBtn("➰ تتبع منحنى", Color.FromArgb(28, 122, 168));
                _btnTrayFitting = MakeTabBtn("┳/┗ تراي T/L", Color.FromArgb(40, 104, 152));
                _btnFilletJoin = MakeTabBtn("🔧 فيليت/دمج", Color.FromArgb(148, 82, 46));
                _btnRenumber = MakeTabBtn("🔄 ترقيم اللوحة", Color.FromArgb(62, 102, 138));
                _btnOffsetFillet = MakeTabBtn("🔀 أوفست+فيليت", Color.FromArgb(52, 92, 136));
                _btnConvertCad = MakeTabBtn("✨ تحويل خطوط", Color.FromArgb(84, 72, 134));
                _btnBoxLamp = MakeTabBtn("+ بوكس لمبة", Color.FromArgb(136, 98, 36));
                _btnBoxAc = MakeTabBtn("+ بوكس تكييف", Color.FromArgb(156, 68, 58));
                _btnBoxSock = MakeTabBtn("+ علبة فيش", Color.FromArgb(42, 118, 146));
                _btnBoxSw = MakeTabBtn("+ علبة مفتاح", Color.FromArgb(108, 62, 134));
                _btnBoxJunc = MakeTabBtn("+ علبة تجميع", Color.FromArgb(68, 96, 126));
                _btnBoxPull = MakeTabBtn("+ علبة ترييح", Color.FromArgb(148, 86, 40));
                _btnAssignWire = MakeTabBtn("⚡ سحب أسلاك", Color.FromArgb(172, 102, 32));
                _btnCircBoq = MakeTabBtn("📋 حصر اللينية", Color.FromArgb(34, 132, 120));
                _btnBoq = MakeTabBtn("📊 جدول BOQ", Color.FromArgb(46, 108, 160));
                _btnClose = MakeTabBtn("✕", Color.FromArgb(90, 46, 46));

                _btnDrawRoute.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOP ");
                };
                _btnEditRoute.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOPEDIT ");
                };
                _btnTrayFitting.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOPTRAY ");
                };
                _btnFilletJoin.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOPFILLET ");
                };
                _btnRenumber.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOPRENUM ");
                };
                _btnOffsetFillet.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOPOFFSET ");
                };
                _btnConvertCad.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOPCONVERT ");
                };
                _btnSplitRoute.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOPSPLIT ");
                };
                _btnTraceCurve.Click += delegate
                {
                    if (!s_isInteractiveShopActive)
                        SendShopCmd("_AIENGSHOPCURVE ");
                };
                _btnBoxLamp.Click += delegate { TriggerBoxFromBar("lamp_box", "_AIENGSHOPBOX_LAMP "); };
                _btnBoxAc.Click += delegate { TriggerBoxFromBar("ac_box", "_AIENGSHOPBOX_AC "); };
                _btnBoxSock.Click += delegate { TriggerBoxFromBar("socket_box", "_AIENGSHOPBOX_SOCK "); };
                _btnBoxSw.Click += delegate { TriggerBoxFromBar("switch_box", "_AIENGSHOPBOX_SW "); };
                _btnBoxJunc.Click += delegate { TriggerBoxFromBar("junction_box", "_AIENGSHOPBOX_JUNC "); };
                _btnBoxPull.Click += delegate { TriggerBoxFromBar("pull_box", "_AIENGSHOPBOX_PULL "); };
                _btnAssignWire.Click += delegate { SendShopCmd("_AIENGSHOPWIRE "); };
                _btnCircBoq.Click += delegate { SendShopCmd("_AIENGSHOPCIRCBOQ "); };
                _btnBoq.Click += delegate { SendShopCmd("_AIENGSHOPBOQ "); };
                _btnClose.Click += delegate { CloseShopBarAndHooksIfOpen(); };
                FormClosing += delegate
                {
                    if (ReferenceEquals(s_shopQuickBar, this))
                    {
                        s_shopQuickBar = null;
                        RemoveShopContextMenu();
                    }
                };

                row2.Controls.Add(_btnClose);
                row2.Controls.Add(_btnBoq);
                row2.Controls.Add(_btnCircBoq);
                row2.Controls.Add(_btnAssignWire);
                row2.Controls.Add(_btnBoxPull);
                row2.Controls.Add(_btnBoxJunc);
                row2.Controls.Add(_btnBoxSw);
                row2.Controls.Add(_btnBoxSock);
                row2.Controls.Add(_btnBoxAc);
                row2.Controls.Add(_btnBoxLamp);
                row2.Controls.Add(_btnConvertCad);
                row2.Controls.Add(_btnOffsetFillet);
                row2.Controls.Add(_btnRenumber);
                row2.Controls.Add(_btnFilletJoin);
                row2.Controls.Add(_btnTrayFitting);
                row2.Controls.Add(_btnTraceCurve);
                row2.Controls.Add(_btnSplitRoute);
                row2.Controls.Add(_btnEditRoute);
                row2.Controls.Add(_btnDrawRoute);

                outer.Controls.Add(row1);
                outer.Controls.Add(row2);
                Controls.Add(outer);
                RefreshLabels();
            }

            public void UpdatePanels(Dictionary<string, List<string>> panels)
            {
                if (panels != null && panels.Count > 0)
                    _panels = panels;
            }

            private void TriggerBoxFromBar(string boxKind, string cmdName)
            {
                if (s_isInteractiveShopActive)
                    _pendingBoxKindFromBar = boxKind;
                else
                    SendShopCmd(cmdName);
            }

            public void RefreshLabels()
            {
                string wm = (_cfg.WorkMode ?? "conduit").Trim().ToLowerInvariant();
                Color activeClr = Color.FromArgb(46, 125, 92);
                Color idleClr = Color.FromArgb(56, 66, 84);
                _btnModeConduit.BackColor = (wm == "conduit") ? activeClr : idleClr;
                _btnModeWires.BackColor = (wm == "wires") ? Color.FromArgb(172, 102, 32) : idleClr;
                _btnModeCable.BackColor = (wm == "cable") ? Color.FromArgb(118, 74, 152) : idleClr;
                _btnPanel.Text = _cfg.PanelName + "/" + _cfg.CircuitName + " ▾";
                _btnCarrier.Text = _cfg.FormatCarrierSummary() + " ▾";
                bool isBuried = string.Equals(_cfg.InstallationType, "buried", StringComparison.OrdinalIgnoreCase);
                _btnInstall.Text = isBuried
                    ? string.Format(CultureInfo.InvariantCulture, "🏗 مدفون {0:0}سم | عود {1:0.##}م ▾", _cfg.TrenchDepthM * 100.0, _cfg.StandardStickLengthM)
                    : string.Format(CultureInfo.InvariantCulture, "🏗 معلق/سطحي | عود {0:0.##}م ▾", _cfg.StandardStickLengthM);
                _btnInstall.BackColor = isBuried ? Color.FromArgb(158, 94, 34) : Color.FromArgb(72, 86, 108);
                _btnConductor.Text = _cfg.FormatConductorSummary() + " ▾";
                _btnColor.Text = "لون: " + FormatColorLabelAr(_cfg.CustomColorIndex) + " ▾";
                bool isTrayCfg = _cfg.CarrierKind == "tray" || _cfg.CarrierKind == "ladder" || _cfg.CarrierKind == "trunking";
                double rMmShow = Math.Round(CadToolExecutor.GetEffectiveRouteBendM(_cfg, isTrayCfg) * 1000.0);
                string wShow = _cfg.ConduitLineWidthMm > 0.5 ? (_cfg.ConduitLineWidthMm.ToString("0", CultureInfo.InvariantCulture) + "mm") : "تلقائي";
                string stShow = _cfg.ElbowStyle == "chamfer" ? "45°" : (_cfg.ElbowStyle == "sharp" ? "حاد" : "قوس");
                _btnGeometry.Text = string.Format(CultureInfo.InvariantCulture, "📐 R={0:0} ({1})|سمك {2} ▾", rMmShow, stShow, wShow);
                _btnCrossing.Text = "تقاطع: " + FormatCrossingLabelAr(_cfg.CrossingMode) + " ▾";
                _btnOrtho.Text = (!_cfg.OrthoLock || _cfg.SnapAngleStepDeg < 1.0)
                    ? "∠ زاوية: حر ▾"
                    : string.Format(CultureInfo.InvariantCulture, "∠ زاوية: {0:0}° ▾", _cfg.SnapAngleStepDeg);
                _btnOrtho.BackColor = (_cfg.OrthoLock && _cfg.SnapAngleStepDeg >= 1.0) ? Color.FromArgb(34, 106, 94) : Color.FromArgb(68, 72, 84);
                _btnBoqMode.Text = _cfg.AutoUpdateBoqOnDraw ? "⚡ الحصر: فوري" : "⚡ الحصر: خفيف (يدوي)";
                _btnBoqMode.BackColor = _cfg.AutoUpdateBoqOnDraw ? Color.FromArgb(162, 92, 32) : Color.FromArgb(38, 122, 82);
                bool boqPending = IsShopBoqPending(_db);
                _btnBoq.Text = boqPending ? "📊 تحديث BOQ*" : "📊 جدول BOQ";
                _btnBoq.BackColor = boqPending ? Color.FromArgb(196, 102, 24) : Color.FromArgb(36, 96, 148);
            }

            private static Button MakeTabBtn(string text, Color bg)
            {
                Button b = new Button();
                b.Text = text;
                b.AutoSize = true;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.BackColor = bg;
                b.ForeColor = Color.White;
                b.Font = new WinFont("Segoe UI", 8.5f, FontStyle.Bold);
                b.Padding = new Padding(6, 3, 6, 3);
                b.Margin = new Padding(2);
                return b;
            }
        }

        private static string FormatColorLabelAr(int aci)
        {
            if (aci <= 0) return "تلقائي متباين";
            if (aci == 1) return "أحمر";
            if (aci == 2) return "أصفر";
            if (aci == 3) return "أخضر";
            if (aci == 4) return "سماوي";
            if (aci == 5) return "أزرق";
            if (aci == 6) return "ماجنتا";
            if (aci == 30) return "برتقالي";
            return "لون " + aci;
        }

        private static string FormatCrossingLabelAr(string mode)
        {
            string m = (mode ?? "").Trim().ToLowerInvariant();
            if (m == "larger_group_cuts") return "الأكبر يتقطع";
            if (m == "active_cuts_existing") return "الجديد يقطع القديم";
            if (m == "existing_cuts_active") return "القديم يقطع الجديد";
            if (m == "jumper_arc") return "قوس عبور";
            if (m == "none") return "بدون قطع";
            return "الأقل يتقطع";
        }

        private static void ShowColorMenuAt(Point pt, CadToolExecutor.ShopRouteConfig cfg)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;
            int[] codes = new int[] { 0, 30, 4, 3, 6, 2, 5, 1 };
            for (int i = 0; i < codes.Length; i++)
            {
                int aci = codes[i];
                ToolStripMenuItem it = new ToolStripMenuItem(FormatColorLabelAr(aci));
                it.Checked = cfg.CustomColorIndex == aci;
                it.Click += delegate { cfg.CustomColorIndex = aci; };
                m.Items.Add(it);
            }
            ShowMenuSync(m, pt);
        }

        private static void ShowCrossingMenuAt(Point pt, CadToolExecutor.ShopRouteConfig cfg)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;
            string[,] modes = new string[,]
            {
                { "smaller_group_cuts", "العدد الأقل يتقطع (والحزمة الأكبر مستمرة ✓)" },
                { "larger_group_cuts", "العدد الأكبر يتقطع (والأقل مستقيم)" },
                { "active_cuts_existing", "المسار الجديد يقطع القديم" },
                { "existing_cuts_active", "المسار القديم يقطع الجديد" },
                { "jumper_arc", "كوبري قوس عبور (Jumper Arc)" },
                { "none", "بدون قطع للتقاطعات" }
            };
            string cur = (cfg.CrossingMode ?? "smaller_group_cuts").Trim().ToLowerInvariant();
            for (int i = 0; i < modes.GetLength(0); i++)
            {
                string mk = modes[i, 0];
                ToolStripMenuItem it = new ToolStripMenuItem(modes[i, 1]);
                it.Checked = cur == mk;
                it.Click += delegate { cfg.CrossingMode = mk; };
                m.Items.Add(it);
            }
            ShowMenuSync(m, pt);
        }

        private static string _pendingBoxKindFromBar = null;

        private static string ConsumePendingBoxKindFromBar()
        {
            string val = _pendingBoxKindFromBar;
            _pendingBoxKindFromBar = null;
            return val;
        }

        private static string PromptShopDeviceKindMenuAtCursor()
        {
            string picked = null;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.RightToLeft = RightToLeft.Yes;
            ToolStripMenuItem[] items = new ToolStripMenuItem[]
            {
                new ToolStripMenuItem("بريزة قوى مفردة 16A + علبة حائط") { Tag = "socket_16a" },
                new ToolStripMenuItem("بريزة قوى مزدوجة 2x16A + علبة") { Tag = "socket_double" },
                new ToolStripMenuItem("مخرج تكييف 20A/DP + علبة") { Tag = "socket_ac_20a" },
                new ToolStripMenuItem("مفتاح إنارة 1 خط + علبة") { Tag = "switch_1g" },
                new ToolStripMenuItem("مفتاح إنارة 2 خط + علبة") { Tag = "switch_2g" },
                new ToolStripMenuItem("مفتاح ديفاتيري 2-Way + علبة") { Tag = "switch_2way" },
                new ToolStripMenuItem("كشاف إنارة (Luminaire)") { Tag = "luminaire" },
                new ToolStripMenuItem("علبة ترييح (Pull Box)") { Tag = "pull_box" },
                new ToolStripMenuItem("علبة كهرباء غاطسة (Back Box)") { Tag = "back_box" },
                new ToolStripMenuItem("وصلة ماسورة فليكسبل + كونيكتور") { Tag = "flex_whip" }
            };
            foreach (ToolStripMenuItem it in items)
            {
                ToolStripMenuItem cap = it;
                cap.Click += delegate { picked = cap.Tag.ToString(); };
                menu.Items.Add(cap);
            }
            ShowMenuSync(menu, Cursor.Position);
            return picked;
        }

        private static string PromptBoxKindMenuAtCursor()
        {
            string picked = null;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.RightToLeft = RightToLeft.Yes;
            ToolStripMenuItem[] items = new ToolStripMenuItem[]
            {
                new ToolStripMenuItem("بوكس لمبة (Lamp Box + نزول + فليكسبل اختياري)") { Tag = "lamp_box" },
                new ToolStripMenuItem("بوكس تكييف (AC Box)") { Tag = "ac_box" },
                new ToolStripMenuItem("علبة فيش/بريزة قوى (Socket Box + نزول 0.4م)") { Tag = "socket_box" },
                new ToolStripMenuItem("علبة مفتاح إنارة (Switch Box + نزول 1.2م)") { Tag = "switch_box" },
                new ToolStripMenuItem("علبة تجميع كهرباء (Junction Box)") { Tag = "junction_box" },
                new ToolStripMenuItem("علبة ترييح (Pull Box - فصل الماسورة وحساب أعواد جديد)") { Tag = "pull_box" }
            };
            foreach (ToolStripMenuItem it in items)
            {
                ToolStripMenuItem cap = it;
                cap.Click += delegate { picked = cap.Tag.ToString(); };
                menu.Items.Add(cap);
            }
            ShowMenuSync(menu, Cursor.Position);
            return picked;
        }

        private static void AppendSubmenuItemsInto(ToolStripItemCollection target, ToolStripMenuItem source)
        {
            while (source.DropDownItems.Count > 0)
                target.Add(source.DropDownItems[0]);
        }

        // Context-aware right-click menu: prioritizes items matching active cfg.WorkMode (conduit | wires | cable)
        private static string ShowCascadingShopMenu(
            Point screenPt,
            CadToolExecutor.ShopRouteConfig cfg,
            Dictionary<string, List<string>> panels,
            List<Point2d> verts,
            List<CadToolExecutor.ShopBoxNodeRecord> boxes,
            Action onFinish)
        {
            string requestedBoxKind = null;
            string wm = (cfg.WorkMode ?? "conduit").Trim().ToLowerInvariant();
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.RightToLeft = RightToLeft.Yes;

            double fillPct, fillMax, recDia;
            bool fillOk;
            string fillNote;
            CadToolExecutor.ComputeConduitFillCheck(cfg, out fillPct, out fillMax, out fillOk, out recDia, out fillNote);

            string modeTitleAr = wm == "wires" ? "وضع الأسلاك" : (wm == "cable" ? "وضع الكابلات والحوامل" : "وضع المواسير والفليكسبل");
            ToolStripMenuItem header = new ToolStripMenuItem(
                string.Format(CultureInfo.InvariantCulture, "[{0}] {1}/{2} | {3}",
                    modeTitleAr, cfg.PanelName, cfg.CircuitName, fillNote));
            header.Enabled = false;
            menu.Items.Add(header);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem boxMenu = new ToolStripMenuItem("+ إضافة علبة / ترييح / مخرج على المسار");
            ToolStripMenuItem bLamp = new ToolStripMenuItem("بوكس لمبة (Lamp Box)");
            bLamp.Click += delegate { requestedBoxKind = "lamp_box"; };
            ToolStripMenuItem bAc = new ToolStripMenuItem("بوكس تكييف (AC Box)");
            bAc.Click += delegate { requestedBoxKind = "ac_box"; };
            ToolStripMenuItem bSocket = new ToolStripMenuItem("علبة فيش/بريزة (Socket)");
            bSocket.Click += delegate { requestedBoxKind = "socket_box"; };
            ToolStripMenuItem bSwitch = new ToolStripMenuItem("علبة مفتاح إنارة (Switch)");
            bSwitch.Click += delegate { requestedBoxKind = "switch_box"; };
            ToolStripMenuItem bElec = new ToolStripMenuItem("علبة تجميع (Junction Box)");
            bElec.Click += delegate { requestedBoxKind = "junction_box"; };
            ToolStripMenuItem bPull = new ToolStripMenuItem("علبة ترييح (Pull Box - تفصل الماسورة والأعواد)");
            bPull.Click += delegate { requestedBoxKind = "pull_box"; };
            boxMenu.DropDownItems.AddRange(new ToolStripItem[] { bLamp, bAc, bSocket, bSwitch, bElec, bPull });

            ToolStripMenuItem flexWhipMenu = new ToolStripMenuItem(string.Format(CultureInfo.InvariantCulture,
                "وصلة فليكسبل للكشافات/المعدات ({0:0.##}م)", cfg.FlexibleDropLengthM));
            foreach (double fl in new double[] { 0.0, 0.6, 1.0, 1.2, 1.5, 2.0 })
            {
                double capFl = fl;
                ToolStripMenuItem fi = new ToolStripMenuItem(capFl <= 0.01 ? "بدون فليكسبل إضافي (0م)" : ("إضافة " + capFl.ToString("0.##", CultureInfo.InvariantCulture) + " متر فليكسبل لكل كشاف"));
                fi.Checked = Math.Abs(cfg.FlexibleDropLengthM - capFl) < 0.05;
                fi.Click += delegate { cfg.FlexibleDropLengthM = capFl; };
                flexWhipMenu.DropDownItems.Add(fi);
            }

            if (wm == "conduit")
            {
                ToolStripMenuItem emptyFirst = new ToolStripMenuItem("✓ رسم مواسير فقط الآن (تحديد الأسلاك في المرحلة الثانية)");
                emptyFirst.Checked = string.Equals(cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase);
                emptyFirst.Click += delegate
                {
                    cfg.ConductorMode = string.Equals(cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase)
                        ? "wires"
                        : "empty";
                };
                menu.Items.Add(emptyFirst);
                menu.Items.Add(flexWhipMenu);
                menu.Items.Add(boxMenu);
                menu.Items.Add(new ToolStripSeparator());
                AppendSubmenuItemsInto(menu.Items, BuildCarrierSubmenu(cfg));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(BuildPanelSubmenu(cfg, panels));
                menu.Items.Add(BuildConductorSubmenu(cfg));
            }
            else if (wm == "wires")
            {
                AppendSubmenuItemsInto(menu.Items, BuildConductorSubmenu(cfg));
                if (!fillOk)
                {
                    ToolStripMenuItem fixDia = new ToolStripMenuItem(string.Format(CultureInfo.InvariantCulture,
                        "⚠ ترقية قطر الماسورة تلقائياً إلى {0:0}mm (الامتلاء الحالي {1:0.0}%)", recDia, fillPct));
                    fixDia.Font = new WinFont(menu.Font, FontStyle.Bold);
                    fixDia.Click += delegate
                    {
                        cfg.CarrierKind = "conduit";
                        cfg.ConduitDiameterMm = recDia;
                    };
                    menu.Items.Add(fixDia);
                }
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(BuildPanelSubmenu(cfg, panels));
                menu.Items.Add(boxMenu);
                menu.Items.Add(BuildCarrierSubmenu(cfg));
            }
            else
            {
                cfg.ConductorMode = "cable";
                menu.Items.Add(BuildPanelSubmenu(cfg, panels));
                menu.Items.Add(BuildConductorSubmenu(cfg));
                menu.Items.Add(BuildCarrierSubmenu(cfg));
                menu.Items.Add(boxMenu);
            }

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem switchModeMenu = new ToolStripMenuItem("تبديل وضع العمل السريع (مواسير / أسلاك / كابلات)");
            ToolStripMenuItem mSwCond = new ToolStripMenuItem("→ وضع المواسير والفليكسبل والعلب") { Checked = wm == "conduit" };
            mSwCond.Click += delegate { cfg.WorkMode = "conduit"; };
            ToolStripMenuItem mSwWire = new ToolStripMenuItem("→ وضع الأسلاك ومسارات اللينيات") { Checked = wm == "wires" };
            mSwWire.Click += delegate
            {
                cfg.WorkMode = "wires";
                if (string.Equals(cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase))
                    cfg.ConductorMode = "wires";
            };
            ToolStripMenuItem mSwCab = new ToolStripMenuItem("→ وضع الكابلات والحوامل (Tray/Ladder)") { Checked = wm == "cable" };
            mSwCab.Click += delegate { cfg.WorkMode = "cable"; cfg.ConductorMode = "cable"; };
            switchModeMenu.DropDownItems.AddRange(new ToolStripItem[] { mSwCond, mSwWire, mSwCab });
            menu.Items.Add(switchModeMenu);

            string cm = (cfg.CrossingMode ?? "larger_group_cuts").ToLowerInvariant();
            ToolStripMenuItem crossingMenu = new ToolStripMenuItem("تقاطعات المسارات (" + FormatCrossingLabelAr(cm) + ") ▸");
            ToolStripMenuItem mCrGrp = new ToolStripMenuItem("العدد الأكبر يتقطع (تلقائي ✓)") { Checked = cm == "larger_group_cuts" };
            mCrGrp.Click += delegate { cfg.CrossingMode = "larger_group_cuts"; };
            ToolStripMenuItem mCrAct = new ToolStripMenuItem("المسار الجديد يقطع القديم") { Checked = cm == "active_cuts_existing" };
            mCrAct.Click += delegate { cfg.CrossingMode = "active_cuts_existing"; };
            ToolStripMenuItem mCrExt = new ToolStripMenuItem("المسار القديم يقطع الجديد") { Checked = cm == "existing_cuts_active" };
            mCrExt.Click += delegate { cfg.CrossingMode = "existing_cuts_active"; };
            ToolStripMenuItem mCrArc = new ToolStripMenuItem("كوبري عبور قوسي (Jumper Arc)") { Checked = cm == "jumper_arc" };
            mCrArc.Click += delegate { cfg.CrossingMode = "jumper_arc"; };
            ToolStripMenuItem mCrNone = new ToolStripMenuItem("بدون قص بصري للتقاطعات") { Checked = cm == "none" };
            mCrNone.Click += delegate { cfg.CrossingMode = "none"; };
            crossingMenu.DropDownItems.AddRange(new ToolStripItem[] { mCrGrp, mCrAct, mCrExt, mCrArc, mCrNone });
            menu.Items.Add(crossingMenu);

            ToolStripMenuItem mRiser = new ToolStripMenuItem(string.Format(CultureInfo.InvariantCulture,
                "تعديل ارتفاعات الصاعد والنازل (السقف {0:0.##}م / اللوحة {1:0.##}م)...",
                cfg.CeilingHeightM, cfg.PanelMountHeightM));
            mRiser.Click += delegate { PromptElevationsDialog(cfg); };
            menu.Items.Add(mRiser);

            if (verts != null && verts.Count > 0)
            {
                ToolStripMenuItem mUndo = new ToolStripMenuItem("↶ تراجع عن آخر نقطة");
                mUndo.Click += delegate { if (verts.Count > 0) verts.RemoveAt(verts.Count - 1); };
                menu.Items.Add(mUndo);
            }

            if (onFinish != null)
            {
                ToolStripMenuItem mFinish = new ToolStripMenuItem("✓ إنهاء المسار + كتابة التاج + تحديث الجدول فوراً");
                mFinish.Font = new WinFont(menu.Font, FontStyle.Bold);
                mFinish.Click += delegate { onFinish(); };
                menu.Items.Add(mFinish);
            }

            ShowMenuSync(menu, screenPt);
            return requestedBoxKind;
        }

        private static void ShowPanelMenuAt(Point pt, CadToolExecutor.ShopRouteConfig cfg, Dictionary<string, List<string>> panels)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;
            ToolStripMenuItem root = BuildPanelSubmenu(cfg, panels);
            while (root.DropDownItems.Count > 0)
                m.Items.Add(root.DropDownItems[0]);
            ShowMenuSync(m, pt);
        }

        private static void ShowCarrierMenuAt(Point pt, CadToolExecutor.ShopRouteConfig cfg)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;
            ToolStripMenuItem root = BuildCarrierSubmenu(cfg);
            while (root.DropDownItems.Count > 0)
                m.Items.Add(root.DropDownItems[0]);
            ShowMenuSync(m, pt);
        }

        private static void ShowConductorMenuAt(Point pt, CadToolExecutor.ShopRouteConfig cfg)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;
            ToolStripMenuItem root = BuildConductorSubmenu(cfg);
            while (root.DropDownItems.Count > 0)
                m.Items.Add(root.DropDownItems[0]);
            ShowMenuSync(m, pt);
        }

        private static ToolStripMenuItem BuildPanelSubmenu(CadToolExecutor.ShopRouteConfig cfg, Dictionary<string, List<string>> panels)
        {
            ToolStripMenuItem root = new ToolStripMenuItem("1. اللوحة ورقم اللينيا (" + cfg.PanelName + "/" + cfg.CircuitName + ")");
            List<string> pKeys = new List<string>(panels.Keys);
            pKeys.Sort(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < pKeys.Count; i++)
            {
                string pName = pKeys[i];
                ToolStripMenuItem pItem = new ToolStripMenuItem(pName);
                List<string> circs = new List<string>(panels[pName]);
                string[] defaults = new string[] { "L1", "L2", "L3", "L4", "L5", "L6", "R1", "R2", "P1", "P2", "P3", "P4" };
                for (int d = 0; d < defaults.Length; d++)
                    if (!circs.Contains(defaults[d])) circs.Add(defaults[d]);

                for (int ci = 0; ci < circs.Count; ci++)
                {
                    string cName = circs[ci];
                    ToolStripMenuItem cItem = new ToolStripMenuItem(pName + " / " + cName);
                    cItem.Checked = string.Equals(cfg.PanelName, pName, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(cfg.CircuitName, cName, StringComparison.OrdinalIgnoreCase);
                    cItem.Click += delegate { cfg.PanelName = pName; cfg.CircuitName = cName; };
                    pItem.DropDownItems.Add(cItem);
                }

                ToolStripMenuItem cCustom = new ToolStripMenuItem("+ إدخال رقم لينيا مخصص...");
                cCustom.Click += delegate
                {
                    string val = PromptSimpleInput("رقم اللينيا للوحة " + pName, "أدخل رقم أو اسم اللينيا (مثال: R7 أو 14):", cfg.CircuitName);
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        cfg.PanelName = pName;
                        cfg.CircuitName = val.Trim().ToUpperInvariant();
                    }
                };
                pItem.DropDownItems.Add(new ToolStripSeparator());
                pItem.DropDownItems.Add(cCustom);
                root.DropDownItems.Add(pItem);
            }

            ToolStripMenuItem addNew = new ToolStripMenuItem("+ إضافة لوحة ولينيا جديدة...");
            addNew.Click += delegate
            {
                string pn = PromptSimpleInput("إضافة لوحة جديدة", "اسم اللوحة (مثال: DB-GF-1):", cfg.PanelName);
                if (!string.IsNullOrWhiteSpace(pn))
                {
                    cfg.PanelName = pn.Trim().ToUpperInvariant();
                    string cn = PromptSimpleInput("رقم اللينيا", "اسم/رقم اللينيا:", cfg.CircuitName);
                    if (!string.IsNullOrWhiteSpace(cn))
                        cfg.CircuitName = cn.Trim().ToUpperInvariant();
                }
            };
            root.DropDownItems.Add(new ToolStripSeparator());
            root.DropDownItems.Add(addNew);
            return root;
        }

        private static ToolStripMenuItem BuildCarrierSubmenu(CadToolExecutor.ShopRouteConfig cfg)
        {
            ToolStripMenuItem root = new ToolStripMenuItem("2. نوع المسار والمقاس (" + cfg.FormatCarrierSummary() + ")");
            string[] conduits = new string[] { "PVC", "UPVC", "EMT", "IMC", "RGS", "Flexible" };
            double[] diams = new double[] { 16, 20, 25, 32, 40, 50, 63, 75, 100 };

            for (int ti = 0; ti < conduits.Length; ti++)
            {
                string cType = conduits[ti];
                ToolStripMenuItem tMenu = new ToolStripMenuItem("مواسير " + cType);
                for (int di = 0; di < diams.Length; di++)
                {
                    double mm = diams[di];
                    ToolStripMenuItem dItem = new ToolStripMenuItem(cType + " " + mm.ToString("0", CultureInfo.InvariantCulture) + " mm");
                    dItem.Checked = cfg.CarrierKind == "conduit" &&
                                    string.Equals(cfg.ConduitType, cType, StringComparison.OrdinalIgnoreCase) &&
                                    Math.Abs(cfg.ConduitDiameterMm - mm) < 0.5;
                    dItem.Click += delegate
                    {
                        cfg.CarrierKind = "conduit";
                        cfg.ConduitType = cType;
                        cfg.ConduitDiameterMm = mm;
                        cfg.ClampSpacingM = 1.2;
                        cfg.ElbowRadiusM = Math.Max(0.14, (mm / 1000.0) * 5.0);
                    };
                    tMenu.DropDownItems.Add(dItem);
                }
                root.DropDownItems.Add(tMenu);
            }

            root.DropDownItems.Add(new ToolStripSeparator());

            string[,] trays = new string[,] { { "tray", "Cable Tray (حامل مثقب)" }, { "ladder", "Cable Ladder (سلم كابلات)" }, { "trunking", "Trunking (ترنكنج)" } };
            double[] widths = new double[] { 50, 100, 150, 200, 300, 400, 500, 600 };
            for (int ti = 0; ti < trays.GetLength(0); ti++)
            {
                string kind = trays[ti, 0];
                string title = trays[ti, 1];
                ToolStripMenuItem trMenu = new ToolStripMenuItem(title);
                for (int wi = 0; wi < widths.Length; wi++)
                {
                    double w = widths[wi];
                    ToolStripMenuItem wItem = new ToolStripMenuItem(w.ToString("0", CultureInfo.InvariantCulture) + " x 50 mm");
                    wItem.Checked = cfg.CarrierKind == kind && Math.Abs(cfg.TrayWidthMm - w) < 0.5;
                    wItem.Click += delegate
                    {
                        cfg.CarrierKind = kind;
                        cfg.TrayWidthMm = w;
                        cfg.TrayHeightMm = 50.0;
                        cfg.ClampSpacingM = 1.5;
                        cfg.CustomElbowRadius = false;
                        cfg.ElbowRadiusM = Math.Max(0.15, (w / 1000.0) * Math.Max(0.25, cfg.TrayBendFactor));
                    };
                    trMenu.DropDownItems.Add(wItem);
                }
                root.DropDownItems.Add(trMenu);
            }

            ToolStripMenuItem directItem = new ToolStripMenuItem("كابل مباشر على الجدران/السقف (بدون ماسورة)");
            directItem.Checked = cfg.CarrierKind == "direct_cable";
            directItem.Click += delegate { cfg.CarrierKind = "direct_cable"; };
            root.DropDownItems.Add(directItem);

            root.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem stickMenu = new ToolStripMenuItem(string.Format(CultureInfo.InvariantCulture,
                "طول العود القياسي ({0:0.##} م)", cfg.StandardStickLengthM));
            foreach (double len in new double[] { 2.4, 2.5, 3.0, 4.0, 6.0 })
            {
                double capLen = len;
                ToolStripMenuItem li = new ToolStripMenuItem(capLen.ToString("0.##", CultureInfo.InvariantCulture) + " متر");
                li.Checked = Math.Abs(cfg.StandardStickLengthM - capLen) < 0.05;
                li.Click += delegate { cfg.StandardStickLengthM = capLen; };
                stickMenu.DropDownItems.Add(li);
            }
            root.DropDownItems.Add(stickMenu);

            ToolStripMenuItem reuseItem = new ToolStripMenuItem("استغلال الفضلات المتبقية في الحصر (Offcut Reuse)");
            reuseItem.Checked = cfg.ReuseCutOffcuts;
            reuseItem.Click += delegate { cfg.ReuseCutOffcuts = !cfg.ReuseCutOffcuts; };
            root.DropDownItems.Add(reuseItem);
            return root;
        }

        private static ToolStripMenuItem BuildConductorSubmenu(CadToolExecutor.ShopRouteConfig cfg)
        {
            ToolStripMenuItem root = new ToolStripMenuItem("3. الأسلاك أو الكابل (" + cfg.FormatConductorSummary() + ")");

            ToolStripMenuItem wPresets = new ToolStripMenuItem("تشكيلات أسلاك قياسية سريعة (L / N / R / PE / 2L / 3L)");
            string[,] presets = new string[,]
            {
                { "P+N+E", "تغذية لوحة/مفتاح/بريزة: لاين (L) + نيوترال (N) + إيرث (E)" },
                { "P+R+E", "مسار للمبة/مفتاح: كهرباء (L) + راجع (R) + إيرث (E)" },
                { "R+N+E", "تغذية لمبات من المفتاح: راجع (R) + نيوترال (N) + إيرث (E)" },
                { "P+R+N+E", "مسار إنارة كامل: لاين (L) + راجع (R) + نيوترال (N) + إيرث (E)" },
                { "P+2R+N+E", "مفتاحين (2-Gang): لاين (L) + 2 راجع (2R) + نيوترال (N) + إيرث (E)" },
                { "2L+N", "2 فاز + نيوترال (2L+N)" },
                { "2L+N+E", "2 فاز + نيوترال + إيرث (2L+N+E)" },
                { "3L", "3 فاز فقط (3L)" },
                { "3L+N", "3 فاز + نيوترال (3L+N)" },
                { "3L+N+E", "3 فاز + نيوترال + إيرث (3L+N+E)" }
            };
            double[] wSizes = new double[] { 1.5, 2.5, 4.0, 6.0, 10.0, 16.0 };
            for (int pi = 0; pi < presets.GetLength(0); pi++)
            {
                string key = presets[pi, 0];
                string lbl = presets[pi, 1];
                ToolStripMenuItem pm = new ToolStripMenuItem(lbl);
                for (int si = 0; si < wSizes.Length; si++)
                {
                    double sz = wSizes[si];
                    ToolStripMenuItem sm = new ToolStripMenuItem("مقاس " + sz.ToString("0.##", CultureInfo.InvariantCulture) + " mm²");
                    sm.Click += delegate { CadToolExecutor.ApplyWirePreset(cfg, key, sz); };
                    pm.DropDownItems.Add(sm);
                }
                wPresets.DropDownItems.Add(pm);
            }
            root.DropDownItems.Add(wPresets);

            ToolStripMenuItem wCustom = new ToolStripMenuItem("نافذة توصيف السلك والكابل (L / R / N / PE / 2L / 3L)...");
            wCustom.Click += delegate { PromptCustomWiresDialog(cfg); };
            root.DropDownItems.Add(wCustom);

            root.DropDownItems.Add(new ToolStripSeparator());

            string[] cabTypes = new string[] { "Cu/XLPE/PVC", "Cu/XLPE/SWA/PVC", "Cu/PVC", "LSZH Fire-Rated" };
            string[] phaseSpecs = new string[] { "L+N+E", "2L+N", "2L+N+E", "3L", "3L+N", "3L+N+E" };
            double[] cabSizes = new double[] { 1.5, 2.5, 4, 6, 10, 16, 25, 35, 50, 70, 95, 120, 150, 185, 240 };

            ToolStripMenuItem cableRoot = new ToolStripMenuItem("كابل متعدد الأطراف (Multi-Core Cable)");
            for (int ct = 0; ct < cabTypes.Length; ct++)
            {
                string cType = cabTypes[ct];
                ToolStripMenuItem ctMenu = new ToolStripMenuItem(cType);
                for (int cr = 0; cr < phaseSpecs.Length; cr++)
                {
                    string cSpec = phaseSpecs[cr];
                    string cCore = cSpec == "L+N+E" || cSpec == "2L+N" || cSpec == "3L" ? "3C"
                        : (cSpec == "2L+N+E" || cSpec == "3L+N" ? "4C" : "5C");
                    ToolStripMenuItem crMenu = new ToolStripMenuItem(cSpec + " (" + cCore + ")");
                    for (int cs = 0; cs < cabSizes.Length; cs++)
                    {
                        double cSz = cabSizes[cs];
                        int nCores = cCore == "3C" ? 3 : (cCore == "4C" ? 4 : 5);
                        ToolStripMenuItem szItem = new ToolStripMenuItem(nCores + "x" + cSz.ToString("0.##", CultureInfo.InvariantCulture) + "mm² (" + cSpec + ")");
                        szItem.Checked = cfg.ConductorMode == "cable" &&
                                         string.Equals(cfg.CableType, cType, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(cfg.CablePhaseSpec, cSpec, StringComparison.OrdinalIgnoreCase) &&
                                         Math.Abs(cfg.CableSizeMm2 - cSz) < 0.05;
                        szItem.Click += delegate
                        {
                            cfg.ConductorMode = "cable";
                            cfg.WorkMode = "cable";
                            cfg.CableType = cType;
                            cfg.CableCores = cCore;
                            cfg.CablePhaseSpec = cSpec;
                            cfg.CableSizeMm2 = cSz;
                            cfg.CableEarthSizeMm2 = 0.0;
                        };
                        crMenu.DropDownItems.Add(szItem);
                    }
                    ctMenu.DropDownItems.Add(crMenu);
                }
                cableRoot.DropDownItems.Add(ctMenu);
            }
            root.DropDownItems.Add(cableRoot);
            return root;
        }

        private static void ConfirmConductorsBeforeCommit(CadToolExecutor.ShopRouteConfig cfg)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.RightToLeft = RightToLeft.Yes;
            ToolStripMenuItem keep = new ToolStripMenuItem("✓ تأكيد الموصلات الحالية: " + cfg.FormatConductorSummary());
            keep.Font = new WinFont(m.Font, FontStyle.Bold);
            m.Items.Add(keep);
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem sub = BuildConductorSubmenu(cfg);
            while (sub.DropDownItems.Count > 0)
                m.Items.Add(sub.DropDownItems[0]);
            ShowMenuSync(m, Cursor.Position);
        }

        private static void ShowMenuSync(ContextMenuStrip menu, Point screenPt)
        {
            bool closed = false;
            menu.Closed += delegate { closed = true; };
            menu.Show(screenPt);
            while (!closed && menu.Visible)
            {
                System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(15);
            }
            menu.Dispose();
        }

        private static string PromptSimpleInput(string title, string label, string defaultVal)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.Manual;
                f.Location = Cursor.Position;
                f.Width = 320;
                f.Height = 140;
                f.RightToLeft = RightToLeft.Yes;
                f.MinimizeBox = false;
                f.MaximizeBox = false;

                Label lbl = new Label { Text = label, Left = 12, Top = 12, Width = 280 };
                TextBox tb = new TextBox { Text = defaultVal ?? "", Left = 12, Top = 36, Width = 280 };
                Button ok = new Button { Text = "موافق", Left = 132, Top = 68, Width = 75, DialogResult = DialogResult.OK };
                Button cancel = new Button { Text = "إلغاء", Left = 215, Top = 68, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                return f.ShowDialog(new AcadMainWindowOwner()) == DialogResult.OK ? tb.Text : null;
            }
        }

        private static void PromptCustomWiresDialog(CadToolExecutor.ShopRouteConfig cfg, Database db = null)
        {
            using (Form f = new Form())
            {
                f.Text = "توصيف الأسلاك والكابلات (IEC Shop Drawing Composer)";
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.Manual;
                Point loc = Cursor.Position;
                f.Location = new Point(Math.Max(20, loc.X - 240), Math.Max(20, loc.Y - 120));
                f.Width = 545;
                f.Height = 455;
                f.RightToLeft = RightToLeft.Yes;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.BackColor = Color.FromArgb(28, 32, 40);
                f.ForeColor = Color.White;

                Label previewLbl = new Label
                {
                    Text = "التوصيف الحالي: " + cfg.FormatConductorSummary(),
                    Left = 14,
                    Top = 10,
                    Width = 476,
                    Height = 28,
                    TextAlign = ContentAlignment.MiddleCenter,
                    BackColor = Color.FromArgb(17, 68, 94),
                    ForeColor = Color.White,
                    Font = new WinFont("Segoe UI", 9.5f, FontStyle.Bold)
                };
                f.Controls.Add(previewLbl);

                RadioButton rbWires = new RadioButton { Text = "أسلاك منفردة داخل ماسورة (Wires)", Left = 260, Top = 46, Width = 225, Checked = !string.Equals(cfg.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase) };
                RadioButton rbCable = new RadioButton { Text = "كابل متعدد الأطراف (Multi-Core Cable)", Left = 20, Top = 46, Width = 230, Checked = string.Equals(cfg.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase) };
                f.Controls.AddRange(new Control[] { rbWires, rbCable });

                // Quick IEC Preset Pills
                FlowLayoutPanel presetRow = new FlowLayoutPanel { Left = 14, Top = 74, Width = 476, Height = 32, FlowDirection = WinFlowDirection.RightToLeft, WrapContents = false };
                string[,] qPresets = new string[,]
                {
                    { "P+N+E|1.5", "سويتش L+N+E" },
                    { "P+R+E|1.5", "لمبة L+R+E" },
                    { "R+N+E|1.5", "لمبة R+N+E" },
                    { "P+R+N+E|1.5", "إنارة L+R+N+E" },
                    { "P+N+E|2.5", "برايز 3x2.5" },
                    { "2L+N|4.0", "2 فاز 2L+N" },
                    { "3L+N+E|6.0", "3 فاز 3L+N+E" }
                };

                string[] roles = new string[] { "Power", "Return", "Neutral", "Earth" };
                string[] labels = new string[]
                {
                    "باور / فازات (L / 2L / 3L)",
                    "راجع لمبة / سويتش (Return - R)",
                    "نيوترال (Neutral - N)",
                    "أرضي / إيرث (Earth - E / PE)"
                };
                CheckBox[] cbs = new CheckBox[4];
                NumericUpDown[] cnts = new NumericUpDown[4];
                ComboBox[] szs = new ComboBox[4];
                double[] wireSizeOpts = new double[] { 1.5, 2.5, 4.0, 6.0, 10.0, 16.0, 25.0, 35.0 };

                for (int i = 0; i < 4; i++)
                {
                    int y = 114 + i * 36;
                    bool curEn = false;
                    int curCnt = 1;
                    double curSz = 1.5;
                    for (int wi = 0; wi < cfg.Wires.Count; wi++)
                    {
                        if (string.Equals(cfg.Wires[wi].Role, roles[i], StringComparison.OrdinalIgnoreCase) && cfg.Wires[wi].Count > 0)
                        {
                            curEn = true;
                            curCnt = cfg.Wires[wi].Count;
                            curSz = cfg.Wires[wi].SizeMm2;
                        }
                    }

                    cbs[i] = new CheckBox { Text = labels[i], Checked = curEn, Left = 260, Top = y + 3, Width = 228 };
                    cnts[i] = new NumericUpDown { Minimum = 1, Maximum = 12, Value = Math.Max(1, curCnt), Left = 190, Top = y, Width = 60, BackColor = Color.FromArgb(40, 44, 54), ForeColor = Color.White };
                    szs[i] = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 18, Top = y, Width = 160, BackColor = Color.FromArgb(40, 44, 54), ForeColor = Color.White };
                    for (int si = 0; si < wireSizeOpts.Length; si++)
                        szs[i].Items.Add(wireSizeOpts[si].ToString("0.##", CultureInfo.InvariantCulture) + " mm²");
                    string targetTxt = curSz.ToString("0.##", CultureInfo.InvariantCulture) + " mm²";
                    szs[i].SelectedIndex = Math.Max(0, szs[i].Items.IndexOf(targetTxt));
                    f.Controls.AddRange(new Control[] { cbs[i], cnts[i], szs[i] });
                }

                // Multi-Core Cable Row
                Label cabLbl = new Label { Text = "إعداد الكابل:", Left = 405, Top = 264, Width = 80 };
                ComboBox cbCabType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 285, Top = 260, Width = 115 };
                cbCabType.Items.AddRange(new object[] { "Cu/XLPE/PVC", "Cu/XLPE/SWA/PVC", "Cu/PVC", "LSZH Fire-Rated" });
                cbCabType.SelectedIndex = Math.Max(0, cbCabType.Items.IndexOf(cfg.CableType ?? "Cu/XLPE/PVC"));

                ComboBox cbCabPhase = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 190, Top = 260, Width = 90 };
                cbCabPhase.Items.AddRange(new object[] { "L+N+E", "2L+N", "2L+N+E", "3L", "3L+N", "3L+N+E" });
                cbCabPhase.SelectedIndex = Math.Max(0, cbCabPhase.Items.IndexOf(cfg.CablePhaseSpec ?? "3L+N+E"));

                ComboBox cbCabSz = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 102, Top = 260, Width = 82 };
                foreach (double s in new double[] { 1.5, 2.5, 4, 6, 10, 16, 25, 35, 50, 70, 95, 120 })
                    cbCabSz.Items.Add(s.ToString("0.##", CultureInfo.InvariantCulture) + " mm²");
                cbCabSz.SelectedIndex = Math.Max(0, cbCabSz.Items.IndexOf(cfg.CableSizeMm2.ToString("0.##", CultureInfo.InvariantCulture) + " mm²"));

                ComboBox cbCabEarth = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 18, Top = 260, Width = 80 };
                cbCabEarth.Items.Add("E مساوي");
                foreach (double es in new double[] { 2.5, 4, 6, 10, 16, 25 })
                    cbCabEarth.Items.Add("E=" + es.ToString("0.##", CultureInfo.InvariantCulture));
                cbCabEarth.SelectedIndex = cfg.CableEarthSizeMm2 > 0.1
                    ? Math.Max(0, cbCabEarth.Items.IndexOf("E=" + cfg.CableEarthSizeMm2.ToString("0.##", CultureInfo.InvariantCulture)))
                    : 0;
                f.Controls.AddRange(new Control[] { cabLbl, cbCabType, cbCabPhase, cbCabSz, cbCabEarth });

                Action applyToCfg = delegate
                {
                    if (rbCable.Checked)
                    {
                        cfg.ConductorMode = "cable";
                        cfg.WorkMode = "cable";
                        cfg.CableType = cbCabType.SelectedItem != null ? cbCabType.SelectedItem.ToString() : "Cu/XLPE/PVC";
                        string pSpec = cbCabPhase.SelectedItem != null ? cbCabPhase.SelectedItem.ToString() : "3L+N+E";
                        cfg.CablePhaseSpec = pSpec;
                        cfg.CableCores = (pSpec == "L+N+E" || pSpec == "2L+N" || pSpec == "3L") ? "3C" : ((pSpec == "2L+N+E" || pSpec == "3L+N") ? "4C" : "5C");
                        string szT = cbCabSz.SelectedItem != null ? cbCabSz.SelectedItem.ToString().Replace(" mm²", "") : "16";
                        double parsedC = 16.0;
                        double.TryParse(szT, NumberStyles.Any, CultureInfo.InvariantCulture, out parsedC);
                        cfg.CableSizeMm2 = parsedC;
                        string eT = cbCabEarth.SelectedItem != null ? cbCabEarth.SelectedItem.ToString() : "E مساوي";
                        double parsedE = 0.0;
                        if (eT.StartsWith("E=")) double.TryParse(eT.Substring(2), NumberStyles.Any, CultureInfo.InvariantCulture, out parsedE);
                        cfg.CableEarthSizeMm2 = parsedE;
                    }
                    else
                    {
                        cfg.ConductorMode = "wires";
                        cfg.WorkMode = "wires";
                        cfg.Wires.Clear();
                        for (int i = 0; i < 4; i++)
                        {
                            if (!cbs[i].Checked) continue;
                            string sTxt = szs[i].SelectedItem != null ? szs[i].SelectedItem.ToString().Replace(" mm²", "") : "1.5";
                            double parsedSz = 1.5;
                            double.TryParse(sTxt, NumberStyles.Any, CultureInfo.InvariantCulture, out parsedSz);
                            cfg.Wires.Add(new CadToolExecutor.ShopWireSpec
                            {
                                Role = roles[i],
                                LabelAr = CadToolExecutor.DefaultWireLabelAr(roles[i]),
                                ColorName = CadToolExecutor.DefaultWireColorAr(roles[i]),
                                Count = (int)cnts[i].Value,
                                SizeMm2 = parsedSz,
                                Insulation = "Cu/PVC"
                            });
                        }
                    }
                    previewLbl.Text = "المعاينة: " + cfg.FormatConductorSummary();
                };

                for (int qi = 0; qi < qPresets.GetLength(0); qi++)
                {
                    string[] spec = qPresets[qi, 0].Split('|');
                    string pKey = spec[0];
                    double pSz = double.Parse(spec[1], CultureInfo.InvariantCulture);
                    Button qb = new Button
                    {
                        Text = qPresets[qi, 1],
                        AutoSize = true,
                        FlatStyle = FlatStyle.Flat,
                        BackColor = Color.FromArgb(48, 62, 82),
                        ForeColor = Color.White,
                        Font = new WinFont("Segoe UI", 7.5f, FontStyle.Bold),
                        Margin = new Padding(2)
                    };
                    qb.FlatAppearance.BorderSize = 0;
                    qb.Click += delegate
                    {
                        rbWires.Checked = true;
                        CadToolExecutor.ApplyWirePreset(cfg, pKey, pSz);
                        for (int i = 0; i < 4; i++)
                        {
                            bool en = false;
                            int cnt = 1;
                            double sz = pSz;
                            for (int wi = 0; wi < cfg.Wires.Count; wi++)
                            {
                                if (string.Equals(cfg.Wires[wi].Role, roles[i], StringComparison.OrdinalIgnoreCase))
                                {
                                    en = true;
                                    cnt = cfg.Wires[wi].Count;
                                    sz = cfg.Wires[wi].SizeMm2;
                                }
                            }
                            cbs[i].Checked = en;
                            cnts[i].Value = Math.Max(1, cnt);
                            string tTxt = sz.ToString("0.##", CultureInfo.InvariantCulture) + " mm²";
                            szs[i].SelectedIndex = Math.Max(0, szs[i].Items.IndexOf(tTxt));
                        }
                        applyToCfg();
                    };
                    presetRow.Controls.Add(qb);
                }
                f.Controls.Add(presetRow);

                // Custom multi-run & free-text cable spec bar (e.g. "4x6+6" or "3x4x6+6")
                Label runsLbl = new Label { Text = "عدد الكابلات المتوازية (Runs):", Left = 355, Top = 300, Width = 165, TextAlign = ContentAlignment.MiddleLeft };
                NumericUpDown numRuns = new NumericUpDown
                {
                    Minimum = 1,
                    Maximum = 12,
                    Value = Math.Max(1, Math.Min(12, cfg.CableRunsCount)),
                    Left = 285,
                    Top = 298,
                    Width = 60
                };
                TextBox txtQuickSpec = new TextBox
                {
                    Left = 108,
                    Top = 298,
                    Width = 166,
                    Text = string.Equals(cfg.ConductorMode, "cable", StringComparison.OrdinalIgnoreCase)
                        ? ((cfg.CableRunsCount > 1 ? cfg.CableRunsCount.ToString(CultureInfo.InvariantCulture) + "x" : "") +
                           (cfg.CableCores ?? "4C").Replace("C", "").Replace("c", "") + "x" +
                           cfg.CableSizeMm2.ToString("0.##", CultureInfo.InvariantCulture) +
                           (cfg.CableEarthSizeMm2 > 0.1 ? "+" + cfg.CableEarthSizeMm2.ToString("0.##", CultureInfo.InvariantCulture) : ""))
                        : "3x4x6+6"
                };
                Button btnParseSpec = new Button
                {
                    Text = "تطبيق النص",
                    Left = 18,
                    Top = 297,
                    Width = 84,
                    Height = 25,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(42, 96, 148),
                    ForeColor = Color.White,
                    Font = new WinFont("Segoe UI", 8f, FontStyle.Bold)
                };
                btnParseSpec.FlatAppearance.BorderSize = 0;
                f.Controls.AddRange(new Control[] { runsLbl, numRuns, txtQuickSpec, btnParseSpec });

                btnParseSpec.Click += delegate
                {
                    if (CadToolExecutor.ApplyCableSpecString(cfg, txtQuickSpec.Text))
                    {
                        rbCable.Checked = true;
                        numRuns.Value = Math.Max(1, Math.Min(12, cfg.CableRunsCount));
                        cbCabType.SelectedIndex = Math.Max(0, cbCabType.Items.IndexOf(cfg.CableType ?? "Cu/XLPE/PVC"));
                        cbCabPhase.SelectedIndex = Math.Max(0, cbCabPhase.Items.IndexOf(cfg.CablePhaseSpec ?? "3L+N"));
                        string szItem = cfg.CableSizeMm2.ToString("0.##", CultureInfo.InvariantCulture) + " mm²";
                        if (!cbCabSz.Items.Contains(szItem)) cbCabSz.Items.Add(szItem);
                        cbCabSz.SelectedIndex = Math.Max(0, cbCabSz.Items.IndexOf(szItem));
                        if (cfg.CableEarthSizeMm2 > 0.1)
                        {
                            string eItem = "E=" + cfg.CableEarthSizeMm2.ToString("0.##", CultureInfo.InvariantCulture);
                            if (!cbCabEarth.Items.Contains(eItem)) cbCabEarth.Items.Add(eItem);
                            cbCabEarth.SelectedIndex = Math.Max(0, cbCabEarth.Items.IndexOf(eItem));
                        }
                        else
                        {
                            cbCabEarth.SelectedIndex = 0;
                        }
                        previewLbl.Text = "المعاينة: " + cfg.FormatConductorSummary();
                    }
                    else
                    {
                        MessageBox.Show("صيغة غير مفهومة. مثال صحيح: 4x6+6 أو 3x4x6+6 أو 4x25+16", "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };

                EventHandler refreshPrev = delegate
                {
                    cfg.CableRunsCount = (int)numRuns.Value;
                    applyToCfg();
                };
                numRuns.ValueChanged += refreshPrev;
                rbWires.CheckedChanged += refreshPrev;
                rbCable.CheckedChanged += refreshPrev;
                cbCabType.SelectedIndexChanged += refreshPrev;
                cbCabPhase.SelectedIndexChanged += refreshPrev;
                cbCabSz.SelectedIndexChanged += refreshPrev;
                cbCabEarth.SelectedIndexChanged += refreshPrev;
                for (int i = 0; i < 4; i++)
                {
                    cbs[i].CheckedChanged += refreshPrev;
                    cnts[i].ValueChanged += refreshPrev;
                    szs[i].SelectedIndexChanged += refreshPrev;
                }

                int applyTargetMode = 0; // 0 = defaults only, 1 = selected routes, 2 = all routes
                Button ok = new Button { Text = "✓ اعتماد للقادم", Left = 18, Top = 352, Width = 115, Height = 32, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(36, 130, 74), ForeColor = Color.White };
                Button btnApplySel = new Button { Text = "↺ تطبيق على المحدد", Left = 140, Top = 352, Width = 135, Height = 32, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(24, 118, 168), ForeColor = Color.White };
                Button btnApplyAll = new Button { Text = "↺ تطبيق على الكل", Left = 282, Top = 352, Width = 130, Height = 32, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(164, 96, 32), ForeColor = Color.White };
                Button cancel = new Button { Text = "إلغاء", Left = 420, Top = 352, Width = 92, Height = 32, DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(88, 46, 46), ForeColor = Color.White };
                btnApplySel.Click += delegate { applyTargetMode = 1; };
                btnApplyAll.Click += delegate { applyTargetMode = 2; };
                f.Controls.AddRange(new Control[] { ok, btnApplySel, btnApplyAll, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;

                CadToolExecutor.ShopRouteConfig snapshot = cfg.Clone();
                if (f.ShowDialog(new AcadMainWindowOwner()) == DialogResult.OK)
                {
                    cfg.CableRunsCount = (int)numRuns.Value;
                    applyToCfg();
                    if (applyTargetMode == 1 || applyTargetMode == 2)
                        RunApplyConfigUpdateToDrawing(db, cfg, applyTargetMode == 2);
                }
                else
                {
                    cfg.ConductorMode = snapshot.ConductorMode;
                    cfg.WorkMode = snapshot.WorkMode;
                    cfg.CableType = snapshot.CableType;
                    cfg.CableCores = snapshot.CableCores;
                    cfg.CablePhaseSpec = snapshot.CablePhaseSpec;
                    cfg.CableSizeMm2 = snapshot.CableSizeMm2;
                    cfg.CableEarthSizeMm2 = snapshot.CableEarthSizeMm2;
                    cfg.CableRunsCount = snapshot.CableRunsCount;
                    cfg.Wires.Clear();
                    for (int i = 0; i < snapshot.Wires.Count; i++) cfg.Wires.Add(snapshot.Wires[i]);
                }
            }
        }

        private static void PromptInstallationAndStickDialog(Database db, CadToolExecutor.ShopRouteConfig cfg)
        {
            using (Form f = new Form())
            {
                f.Text = "إعدادات الدفن والتربة وطول العود القياسي (Buried Trench & Pipe Stick)";
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.Manual;
                Point loc = Cursor.Position;
                f.Location = new Point(Math.Max(20, loc.X - 210), Math.Max(20, loc.Y - 100));
                f.Width = 460;
                f.Height = 380;
                f.RightToLeft = RightToLeft.Yes;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.BackColor = Color.FromArgb(28, 32, 40);
                f.ForeColor = Color.White;

                bool wasBuried = string.Equals(cfg.InstallationType, "buried", StringComparison.OrdinalIgnoreCase);
                RadioButton rbSurface = new RadioButton { Text = "تمديد معلق / سطحي (Ceiling / Surface)", Left = 230, Top = 18, Width = 205, Checked = !wasBuried };
                RadioButton rbBuried = new RadioButton { Text = "مدفون تحت الأرض + رمل (Buried Trench)", Left = 18, Top = 18, Width = 210, Checked = wasBuried };
                f.Controls.AddRange(new Control[] { rbSurface, rbBuried });

                Label lStick = new Label { Text = "طول العود القياسي (متر):", Left = 240, Top = 56, Width = 190 };
                RadioButton rbStick3 = new RadioButton { Text = "عود 3 م", Left = 145, Top = 54, Width = 80, Checked = Math.Abs(cfg.StandardStickLengthM - 3.0) < 0.5 };
                RadioButton rbStick6 = new RadioButton { Text = "عود 6 م", Left = 55, Top = 54, Width = 80, Checked = Math.Abs(cfg.StandardStickLengthM - 6.0) < 0.5 };
                f.Controls.AddRange(new Control[] { lStick, rbStick3, rbStick6 });

                string[] lbls = new string[]
                {
                    "عمق الحفر الكلي (م) — افتراضي 0.80:",
                    "عرض الخندق (م) — افتراضي 0.40:",
                    "طبقة رمل أسفل الماسورة (م) — 0.10 = 10سم:",
                    "طبقة رمل أعلى الماسورة (م) — 0.10 = 10سم:"
                };
                double[] initVals = new double[] { cfg.TrenchDepthM, cfg.TrenchWidthM, cfg.SandBottomThicknessM, cfg.SandTopThicknessM };
                NumericUpDown[] nums = new NumericUpDown[4];
                for (int i = 0; i < 4; i++)
                {
                    int y = 95 + i * 36;
                    Label l = new Label { Text = lbls[i], Left = 165, Top = y + 4, Width = 270 };
                    nums[i] = new NumericUpDown
                    {
                        DecimalPlaces = 2,
                        Increment = 0.05m,
                        Minimum = 0,
                        Maximum = 5,
                        Value = (decimal)Math.Max(0.0, Math.Min(5.0, initVals[i])),
                        Left = 22,
                        Top = y,
                        Width = 115,
                        Enabled = wasBuried
                    };
                    f.Controls.AddRange(new Control[] { l, nums[i] });
                }

                CheckBox cbTape = new CheckBox
                {
                    Text = "شريط تحذير أصفر بطول الخندق (Warning Tape)",
                    Left = 95,
                    Top = 244,
                    Width = 340,
                    Checked = cfg.IncludeWarningTape,
                    Enabled = wasBuried
                };
                f.Controls.Add(cbTape);

                EventHandler toggleBuriedUi = delegate
                {
                    bool b = rbBuried.Checked;
                    for (int i = 0; i < 4; i++) nums[i].Enabled = b;
                    cbTape.Enabled = b;
                };
                rbSurface.CheckedChanged += toggleBuriedUi;
                rbBuried.CheckedChanged += toggleBuriedUi;

                int applyMode = 0;
                Button btnSave = new Button { Text = "✓ حفظ للقادم", Left = 18, Top = 290, Width = 105, Height = 32, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(36, 130, 74), ForeColor = Color.White };
                Button btnSel = new Button { Text = "↺ تطبيق على المحدد", Left = 130, Top = 290, Width = 115, Height = 32, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(24, 118, 168), ForeColor = Color.White };
                Button btnAll = new Button { Text = "↺ تطبيق على الكل", Left = 252, Top = 290, Width = 110, Height = 32, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(164, 96, 32), ForeColor = Color.White };
                Button btnCancel = new Button { Text = "إلغاء", Left = 368, Top = 290, Width = 72, Height = 32, DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(88, 46, 46), ForeColor = Color.White };
                btnSel.Click += delegate { applyMode = 1; };
                btnAll.Click += delegate { applyMode = 2; };
                f.Controls.AddRange(new Control[] { btnSave, btnSel, btnAll, btnCancel });
                f.AcceptButton = btnSave;
                f.CancelButton = btnCancel;

                if (f.ShowDialog(new AcadMainWindowOwner()) == DialogResult.OK)
                {
                    cfg.InstallationType = rbBuried.Checked ? "buried" : "surface";
                    cfg.StandardStickLengthM = rbStick6.Checked ? 6.0 : 3.0;
                    cfg.TrenchDepthM = (double)nums[0].Value;
                    cfg.TrenchWidthM = (double)nums[1].Value;
                    cfg.SandBottomThicknessM = (double)nums[2].Value;
                    cfg.SandTopThicknessM = (double)nums[3].Value;
                    cfg.IncludeWarningTape = cbTape.Checked;
                    if (applyMode == 1 || applyMode == 2)
                        RunApplyConfigUpdateToDrawing(db, cfg, applyMode == 2);
                }
            }
        }

        private static void PromptElevationsDialog(CadToolExecutor.ShopRouteConfig cfg)
        {
            using (Form f = new Form())
            {
                f.Text = "مناسيب الصاعد والنازل (بالمتر)";
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.Manual;
                f.Location = Cursor.Position;
                f.Width = 340;
                f.Height = 270;
                f.RightToLeft = RightToLeft.Yes;

                string[] names = new string[] { "ارتفاع السقف / البلاطة", "ارتفاع اللوحة", "ارتفاع المفتاح", "ارتفاع البريزة", "سماحية الأطراف (Slack)" };
                double[] vals = new double[] { cfg.CeilingHeightM, cfg.PanelMountHeightM, cfg.SwitchHeightM, cfg.SocketHeightM, cfg.SlackPerTerminationM };
                NumericUpDown[] nums = new NumericUpDown[5];

                for (int i = 0; i < 5; i++)
                {
                    int y = 15 + i * 35;
                    Label l = new Label { Text = names[i], Left = 140, Top = y + 4, Width = 175 };
                    nums[i] = new NumericUpDown
                    {
                        DecimalPlaces = 2,
                        Increment = 0.10m,
                        Minimum = 0,
                        Maximum = 30,
                        Value = (decimal)vals[i],
                        Left = 18,
                        Top = y,
                        Width = 110
                    };
                    f.Controls.AddRange(new Control[] { l, nums[i] });
                }

                Button ok = new Button { Text = "حفظ المناسيب", Left = 18, Top = 195, Width = 120, DialogResult = DialogResult.OK };
                f.Controls.Add(ok);
                f.AcceptButton = ok;

                if (f.ShowDialog(new AcadMainWindowOwner()) == DialogResult.OK)
                {
                    cfg.CeilingHeightM = (double)nums[0].Value;
                    cfg.PanelMountHeightM = (double)nums[1].Value;
                    cfg.SwitchHeightM = (double)nums[2].Value;
                    cfg.SocketHeightM = (double)nums[3].Value;
                    cfg.SlackPerTerminationM = (double)nums[4].Value;
                }
            }
        }

        private enum TrayGripKind
        {
            MoveCenter = 0,
            Vertex = 1,
            WidthResize = 2
        }

        private sealed class ShopTrayGripData : GripData
        {
            public readonly TrayGripKind Kind;
            public readonly string RouteId;
            public readonly int VertexIndex;
            public readonly List<Point2d> OrigVertices;
            public readonly double OrigWidthMm;
            public readonly double NormalX;
            public readonly double NormalY;
            public readonly double UnitsPerM;

            public ShopTrayGripData(
                TrayGripKind kind,
                Point3d pt,
                string routeId,
                int vertexIndex,
                List<Point2d> origVerts,
                double origWidthMm,
                Vector2d widthNormal,
                double unitsPerM)
            {
                Kind = kind;
                GripPoint = pt;
                RouteId = routeId;
                VertexIndex = vertexIndex;
                OrigVertices = origVerts;
                OrigWidthMm = origWidthMm;
                NormalX = widthNormal.X;
                NormalY = widthNormal.Y;
                UnitsPerM = Math.Max(1e-6, unitsPerM);
            }
        }

        private sealed class ShopTrayGripOverrule : GripOverrule
        {
            private static readonly Dictionary<IntPtr, List<GripData>> s_retained = new Dictionary<IntPtr, List<GripData>>();

            internal static void ClearRetained()
            {
                lock (s_reactorLock) { s_retained.Clear(); }
            }

            private static CadToolExecutor.ShopRouteRecord FindTrayRoute(Database db, string routeId)
            {
                if (db == null || string.IsNullOrWhiteSpace(routeId)) return null;
                CadToolExecutor.ShopDynamicNetworkState st = CadToolExecutor.GetOrLoadShopState(db);
                for (int i = 0; i < st.Routes.Count; i++)
                {
                    if (string.Equals(st.Routes[i].RouteId, routeId, StringComparison.OrdinalIgnoreCase))
                        return st.Routes[i];
                }
                return null;
            }

            public override void GetGripPoints(
                Entity entity,
                GripDataCollection grips,
                double curViewUnitSize,
                int gripSize,
                Vector3d curViewDir,
                GetGripPointsFlags bitFlags)
            {
                BlockReference br = entity as BlockReference;
                string rid;
                if (br == null || grips == null || !CadToolExecutor.IsTrayShopBlockEntity(br, out rid))
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                    return;
                }

                CadToolExecutor.ShopRouteRecord r = FindTrayRoute(br.Database, rid);
                if (r == null || r.Vertices == null || r.Vertices.Count < 2)
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                    return;
                }

                double upm = CadToolExecutor.GetShopUnitsPerMeters(br.Database);
                List<Point2d> vertsCopy = new List<Point2d>(r.Vertices);
                List<GripData> retained = new List<GripData>();

                double sumX = 0.0, sumY = 0.0;
                for (int i = 0; i < vertsCopy.Count; i++)
                {
                    sumX += vertsCopy[i].X;
                    sumY += vertsCopy[i].Y;
                }
                Point3d centerPt = new Point3d(sumX / vertsCopy.Count, sumY / vertsCopy.Count, 0.0);
                ShopTrayGripData centerGrip = new ShopTrayGripData(
                    TrayGripKind.MoveCenter, centerPt, rid, -1, vertsCopy, r.Config.TrayWidthMm,
                    Vector2d.YAxis, upm);
                grips.Add(centerGrip);
                retained.Add(centerGrip);

                for (int vi = 0; vi < vertsCopy.Count; vi++)
                {
                    Point3d vp = new Point3d(vertsCopy[vi].X, vertsCopy[vi].Y, 0.0);
                    ShopTrayGripData vg = new ShopTrayGripData(
                        TrayGripKind.Vertex, vp, rid, vi, vertsCopy, r.Config.TrayWidthMm,
                        Vector2d.YAxis, upm);
                    grips.Add(vg);
                    retained.Add(vg);
                }

                Point2d a = vertsCopy[0];
                Point2d b = vertsCopy[1];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-4)
                {
                    Point2d mid0 = new Point2d((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                    Vector2d nrm = new Vector2d(-dy / len, dx / len);
                    double halfWU = Math.Max(0.025, (r.Config.TrayWidthMm / 1000.0) * 0.5) * upm;
                    Point3d wPt = new Point3d(mid0.X + nrm.X * halfWU, mid0.Y + nrm.Y * halfWU, 0.0);
                    ShopTrayGripData wg = new ShopTrayGripData(
                        TrayGripKind.WidthResize, wPt, rid, -1, vertsCopy, r.Config.TrayWidthMm,
                        nrm, upm);
                    grips.Add(wg);
                    retained.Add(wg);
                }

                lock (s_reactorLock)
                {
                    s_retained[br.UnmanagedObject] = retained;
                }
            }

            public override void MoveGripPointsAt(
                Entity entity,
                GripDataCollection grips,
                Vector3d offset,
                MoveGripPointsFlags bitFlags)
            {
                BlockReference br = entity as BlockReference;
                string rid;
                if (br == null || grips == null || grips.Count == 0 || !CadToolExecutor.IsTrayShopBlockEntity(br, out rid))
                {
                    base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                    return;
                }

                ShopTrayGripData tg = grips[0] as ShopTrayGripData;
                if (tg == null || tg.Kind == TrayGripKind.MoveCenter)
                {
                    br.Position = br.Position + offset;
                    lock (s_reactorLock)
                    {
                        s_pendingTrayGripRouteId = "";
                        s_pendingTrayGripVertices = null;
                        s_pendingTrayGripWidthMm = null;
                        if (br.Database != null)
                            s_dirtyBoxDbs.Add(br.Database.UnmanagedObject);
                    }
                    return;
                }

                if (tg.Kind == TrayGripKind.Vertex && tg.VertexIndex >= 0 && tg.VertexIndex < tg.OrigVertices.Count)
                {
                    List<Point2d> nextVerts = new List<Point2d>(tg.OrigVertices);
                    Point2d orig = nextVerts[tg.VertexIndex];
                    nextVerts[tg.VertexIndex] = new Point2d(orig.X + offset.X, orig.Y + offset.Y);
                    lock (s_reactorLock)
                    {
                        s_pendingTrayGripDb = br.Database != null ? br.Database.UnmanagedObject : IntPtr.Zero;
                        s_pendingTrayGripRouteId = tg.RouteId;
                        s_pendingTrayGripVertices = nextVerts;
                        s_pendingTrayGripWidthMm = null;
                        if (br.Database != null)
                            s_dirtyBoxDbs.Add(br.Database.UnmanagedObject);
                    }
                    return;
                }

                if (tg.Kind == TrayGripKind.WidthResize)
                {
                    double proj = offset.X * tg.NormalX + offset.Y * tg.NormalY;
                    double rawMm = tg.OrigWidthMm + (proj * 2.0 / tg.UnitsPerM) * 1000.0;
                    double snappedMm = Math.Max(50.0, Math.Min(600.0, Math.Round(rawMm / 50.0) * 50.0));
                    if (Math.Abs(rawMm - 75.0) < 12.5) snappedMm = 75.0;
                    lock (s_reactorLock)
                    {
                        s_pendingTrayGripDb = br.Database != null ? br.Database.UnmanagedObject : IntPtr.Zero;
                        s_pendingTrayGripRouteId = tg.RouteId;
                        s_pendingTrayGripVertices = null;
                        s_pendingTrayGripWidthMm = snappedMm;
                        if (br.Database != null)
                            s_dirtyBoxDbs.Add(br.Database.UnmanagedObject);
                    }
                }
            }

            public override void OnGripStatusChanged(Entity entity, GripStatus newStatus)
            {
                if (newStatus == GripStatus.GripsToBeDeleted && entity != null)
                {
                    lock (s_reactorLock) { s_retained.Remove(entity.UnmanagedObject); }
                }
                base.OnGripStatusChanged(entity, newStatus);
            }
        }
    }
#endif
}
