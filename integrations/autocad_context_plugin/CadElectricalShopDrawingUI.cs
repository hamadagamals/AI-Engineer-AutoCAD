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
        private static bool s_syncInProgress = false;

        internal static void EnsureDynamicBoxReactor(Document doc)
        {
            if (doc == null || doc.Database == null) return;
            CadToolExecutor.EnsureDocDestroyedHook();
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

        private static void OnDatabaseObjectModified(object sender, ObjectEventArgs e)
        {
            if (s_syncInProgress || e == null || e.DBObject == null) return;
            try
            {
                Entity ent = e.DBObject as Entity;
                if (ent == null || ent.IsErased || ent.Database == null) return;
                if (!HasShopTrackedXData(ent)) return;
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
                if (!HasShopTrackedXData(ent)) return;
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
            bool shouldSync = false;
            lock (s_reactorLock)
            {
                if (s_dirtyBoxDbs.Contains(key))
                {
                    s_dirtyBoxDbs.Remove(key);
                    shouldSync = true;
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
                    int updated = CadToolExecutor.SynchronizeDynamicShopNetwork(doc, c, er);
                    if (updated > 0)
                    {
                        doc.Editor.WriteMessage("\n[AI-Engineer] تم تحديث المسارات والجلب والحصر ديناميكياً بعد تحريك العلب (" + updated + " مسار).\n");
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

        [CommandMethod("AIENGSHOP", CommandFlags.Session)]
        public void RunShopDrawingCommand()
        {
            RunInteractiveShopSession();
        }

        [CommandMethod("ESHOP", CommandFlags.Session)]
        public void RunShopDrawingAlias()
        {
            RunInteractiveShopSession();
        }

        [CommandMethod("AIENGSHOPBOX", CommandFlags.Session)]
        public void PlaceBoxOnRouteCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;

            string boxKind = PromptBoxKindMenuAtCursor() ?? "junction_box";
            PromptPointOptions ppo = new PromptPointOptions("\n[شوب دروينج] اضغط على مسار الماسورة/التراي لوضع " +
                CadToolExecutor.DefaultBoxLabelAr(boxKind) + " [Electric/Pullbox/Switch/Lamp/Socket]: ");
            ppo.Keywords.Add("Electric");
            ppo.Keywords.Add("Pullbox");
            ppo.Keywords.Add("Switch");
            ppo.Keywords.Add("Lamp");
            ppo.Keywords.Add("Socket");
            ppo.AllowNone = true;

            while (true)
            {
                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) break;
                if (ppr.Status == PromptStatus.Keyword)
                {
                    string kw = (ppr.StringResult ?? "").Trim().ToLowerInvariant();
                    if (kw == "pullbox") boxKind = "pull_box";
                    else if (kw == "switch") boxKind = "switch_box";
                    else if (kw == "lamp") boxKind = "lamp_box";
                    else if (kw == "socket") boxKind = "socket_box";
                    else boxKind = "junction_box";
                    ppo.Message = "\n[شوب دروينج] اضغط على المسار لوضع " + CadToolExecutor.DefaultBoxLabelAr(boxKind) + ": ";
                    continue;
                }
                if (ppr.Status == PromptStatus.OK)
                {
                    using (doc.LockDocument())
                    {
                        List<ObjectId> c = new List<ObjectId>();
                        List<ObjectId> er = new List<ObjectId>();
                        string msg;
                        CadToolExecutor.TryInsertBoxOnExistingRoute(
                            doc, new Point2d(ppr.Value.X, ppr.Value.Y), boxKind, c, er, out msg);
                        ed.WriteMessage("\n[AI-Engineer] " + msg + "\n");
                    }
                    break;
                }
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

            CadToolExecutor.ShopRouteConfig wireCfg = CadToolExecutor.ShopRouteConfig.CreateDefault();
            wireCfg.WorkMode = "wires";
            wireCfg.ConductorMode = "wires";
            Dictionary<string, List<string>> panels = CadToolExecutor.DiscoverPanelsAndCircuitsFromDrawing(doc.Database);

            PromptPointOptions ppo = new PromptPointOptions(
                "\n[شوب دروينج - مرحلة الأسلاك] اضغط على أي مسار ماسورة مرسوم لإدخال الأسلاك فيه [Conductor/Panel/Finish]: ");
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
                    else ShowConductorMenuAt(Cursor.Position, wireCfg);
                    continue;
                }
                if (ppr.Status == PromptStatus.OK)
                {
                    ShowConductorMenuAt(Cursor.Position, wireCfg);
                    using (doc.LockDocument())
                    {
                        s_syncInProgress = true;
                        try
                        {
                            List<ObjectId> created = new List<ObjectId>();
                            List<ObjectId> erased = new List<ObjectId>();
                            CadToolExecutor.ShopRouteRecord updated;
                            string msg;
                            bool ok = CadToolExecutor.TryAssignConductorsToExistingRoute(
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

        private void RunInteractiveShopSession()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicBoxReactor(doc);
            Editor ed = doc.Editor;
            Database db = doc.Database;

            double unitsPerM = CadToolExecutor.GetShopUnitsPerMeters(db);

            CadToolExecutor.ShopRouteConfig cfg = CadToolExecutor.ShopRouteConfig.CreateDefault();
            Dictionary<string, List<string>> panels = CadToolExecutor.DiscoverPanelsAndCircuitsFromDrawing(db);
            foreach (KeyValuePair<string, List<string>> kv in panels)
            {
                cfg.PanelName = kv.Key;
                if (kv.Value.Count > 0) cfg.CircuitName = kv.Value[0];
                break;
            }

            // Show floating Shop Drawing tab bar cleanly & pop initial selector right at cursor
            object prevShortcut = null;
            try { prevShortcut = AcadApp.GetSystemVariable("SHORTCUTMENU"); } catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.GetShortcut", ex); }
            try { AcadApp.SetSystemVariable("SHORTCUTMENU", 11); } catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.SetShortcut", ex); }

            ShopQuickBarForm bar = new ShopQuickBarForm(cfg, panels, db);
            try
            {
                bar.Show(new AcadMainWindowOwner());
                bar.Location = new Point(Cursor.Position.X + 24, Math.Max(40, Cursor.Position.Y - 90));

                ed.WriteMessage("\n[AI-Engineer Shop] اضغط النقطة الأولى (اللوحة أو المفتاح أو أول لمبة) ثم تابع النقاط، واضغط كليك يمين أو (M) للقائمة أو (F)/Enter للإنهاء.\n");
                // Step 1: Pop cascading Panel/Conduit selector right at mouse cursor on launch
                ShowCascadingShopMenu(Cursor.Position, cfg, panels, null, null, null);
                bar.RefreshLabels();

                List<Point2d> verts = new List<Point2d>();
                List<CadToolExecutor.ShopBoxNodeRecord> pendingBoxes = new List<CadToolExecutor.ShopBoxNodeRecord>();
                string pendingBoxInsertKind = null;
                bool sessionDone = false;

                while (!sessionDone)
                {
                    if (!string.IsNullOrEmpty(pendingBoxInsertKind))
                    {
                        ed.WriteMessage("\n[شوب دروينج] اختر موضع " +
                            CadToolExecutor.DefaultBoxLabelAr(pendingBoxInsertKind) + " على المسار...\n");
                    }

                    ShopConduitDrawJig jig = new ShopConduitDrawJig(verts, cfg, unitsPerM, pendingBoxInsertKind);
                    PromptResult dr = ed.Drag(jig);

                    if (dr.Status == PromptStatus.Cancel)
                    {
                        verts.Clear();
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
                            bar.RefreshLabels();
                            if (!string.IsNullOrEmpty(boxChoice))
                                pendingBoxInsertKind = boxChoice;
                            continue;
                        }
                        if (kw == "panel")
                        {
                            ShowPanelMenuAt(Cursor.Position, cfg, panels);
                            bar.RefreshLabels();
                            continue;
                        }
                        if (kw == "conduit")
                        {
                            ShowCarrierMenuAt(Cursor.Position, cfg);
                            bar.RefreshLabels();
                            continue;
                        }
                        if (kw == "wire")
                        {
                            ShowConductorMenuAt(Cursor.Position, cfg);
                            bar.RefreshLabels();
                            continue;
                        }
                        if (kw == "box") { pendingBoxInsertKind = "junction_box"; continue; }
                        if (kw == "pullbox") { pendingBoxInsertKind = "pull_box"; continue; }
                        if (kw == "switch") { pendingBoxInsertKind = "switch_box"; continue; }
                        if (kw == "lamp") { pendingBoxInsertKind = "lamp_box"; continue; }
                        if (kw == "undo")
                        {
                            if (verts.Count > 0) verts.RemoveAt(verts.Count - 1);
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

                        Point2d picked = new Point2d(jig.CurrentPoint.X, jig.CurrentPoint.Y);
                        if (verts.Count == 0 || verts[verts.Count - 1].GetDistanceTo(picked) > 1e-4)
                            verts.Add(picked);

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

                            if (verts.Count >= 2)
                            {
                                Vector2d dir = picked - verts[verts.Count - 2];
                                box.AngleRad = Math.Atan2(dir.Y, dir.X);
                            }

                            ed.WriteMessage("\n[شوب دروينج] تمت إضافة " + box.BoxLabelAr + " على المسار. اضغط كليك يمين أو (W) لتغيير الأسلاك بعدها إن أردت.\n");
                            pendingBoxInsertKind = null;
                        }
                    }
                }

                if (verts.Count >= 2)
                {
                    // Only ask final wire confirmation when not in conduit-first empty mode
                    if (!string.Equals(cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase))
                    {
                        ConfirmConductorsBeforeCommit(cfg);
                    }
                    bar.RefreshLabels();

                    using (doc.LockDocument())
                    {
                        CadToolExecutor.ShopRouteRecord route = CadToolExecutor.CommitShopRouteFromUI(doc, cfg, verts, pendingBoxes);

                        ed.WriteMessage(string.Format(
                            CultureInfo.InvariantCulture,
                            "\n[AI-Engineer Shop] تم تنفيذ {0}/{1}: طول أفقي {2:0.00}م | صاعد/نازل {3:0.00}م | فليكسبل {4:0.00}م | أعواد ({5:0.##}م): {6} | جلب: {7} | أكواع: {8} | شدادات: {9} | {10}\n",
                            route.Config.PanelName,
                            route.Config.CircuitName,
                            route.TotalHorizontalM,
                            route.TotalVerticalDropM,
                            route.FlexibleConduitM,
                            route.Config.StandardStickLengthM,
                            route.TotalSticksWithOffcutReuse,
                            route.TotalCouplings,
                            route.TotalElbows,
                            route.TotalClamps,
                            route.ConduitFillNote));
                        if (route.PullBoxRecommended && !string.IsNullOrEmpty(route.PullBoxRecommendationNote))
                            ed.WriteMessage("[AI-Engineer Shop تحذير] " + route.PullBoxRecommendationNote + "\n");
                    }
                }
            }
            finally
            {
                try { bar.Close(); bar.Dispose(); } catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.CloseBar", ex); }
                try { if (prevShortcut != null) AcadApp.SetSystemVariable("SHORTCUTMENU", prevShortcut); } catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.RestoreShortcut", ex); }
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

        // Live Rubber-Band Jig showing curved elbows, tray walls, 3m coupling rings & live BOQ HUD
        private sealed class ShopConduitDrawJig : DrawJig
        {
            private readonly List<Point2d> _fixedVertices;
            private readonly CadToolExecutor.ShopRouteConfig _cfg;
            private readonly double _unitsPerM;
            private readonly string _pendingBoxKind;
            public Point3d CurrentPoint;

            public ShopConduitDrawJig(
                List<Point2d> fixedVertices,
                CadToolExecutor.ShopRouteConfig cfg,
                double unitsPerM,
                string pendingBoxKind)
            {
                _fixedVertices = fixedVertices;
                _cfg = cfg;
                _unitsPerM = Math.Max(1e-6, unitsPerM);
                _pendingBoxKind = pendingBoxKind;
                CurrentPoint = fixedVertices.Count > 0
                    ? new Point3d(fixedVertices[fixedVertices.Count - 1].X, fixedVertices[fixedVertices.Count - 1].Y, 0.0)
                    : Point3d.Origin;
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                string prefix = string.IsNullOrEmpty(_pendingBoxKind)
                    ? string.Format(CultureInfo.InvariantCulture, "\n[{0}/{1} | {2}] حدد النقطة التالية",
                        _cfg.PanelName, _cfg.CircuitName, _cfg.FormatCarrierSummary())
                    : "\n[وضع " + CadToolExecutor.DefaultBoxLabelAr(_pendingBoxKind) + "] حدد الموضع على المسار";

                JigPromptPointOptions opts = new JigPromptPointOptions(prefix +
                    " [Menu/Panel/Conduit/Wire/Box/Pullbox/Switch/Lamp/Undo/Finish]: ");
                opts.Keywords.Add("Menu", "M", "قائمة الماوس (M)");
                opts.Keywords.Add("Panel", "P", "اللوحة واللينيا (P)");
                opts.Keywords.Add("Conduit", "C", "ماسورة/تراي (C)");
                opts.Keywords.Add("Wire", "W", "سلك/كيبل (W)");
                opts.Keywords.Add("Box", "B", "علبة كهرباء (B)");
                opts.Keywords.Add("Pullbox", "T", "علبة ترييح (T)");
                opts.Keywords.Add("Switch", "S", "مفتاح (S)");
                opts.Keywords.Add("Lamp", "L", "لمبة (L)");
                opts.Keywords.Add("Undo", "U", "تراجع نقطة (U)");
                opts.Keywords.Add("Finish", "F", "إنهاء وحصر (F)");
                opts.UserInputControls = UserInputControls.NullResponseAccepted | UserInputControls.Accept3dCoordinates;

                if (_fixedVertices.Count > 0)
                {
                    Point2d last = _fixedVertices[_fixedVertices.Count - 1];
                    opts.BasePoint = new Point3d(last.X, last.Y, 0.0);
                    opts.UseBasePoint = true;
                }

                PromptPointResult res = prompts.AcquirePoint(opts);
                if (res.Status == PromptStatus.OK)
                {
                    if (res.Value.DistanceTo(CurrentPoint) < 1e-4)
                        return SamplerStatus.NoChange;
                    CurrentPoint = res.Value;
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
                List<Point2d> previewVerts = new List<Point2d>(_fixedVertices);
                Point2d cur2d = new Point2d(CurrentPoint.X, CurrentPoint.Y);
                if (previewVerts.Count == 0 || previewVerts[previewVerts.Count - 1].GetDistanceTo(cur2d) > 1e-4)
                    previewVerts.Add(cur2d);

                if (previewVerts.Count < 2)
                {
                    draw.SubEntityTraits.Color = 2;
                    draw.Geometry.Circle(CurrentPoint, 0.12 * _unitsPerM, Vector3d.ZAxis);
                    return true;
                }

                bool isTray = _cfg.CarrierKind == "tray" || _cfg.CarrierKind == "ladder" || _cfg.CarrierKind == "trunking";
                double bendU = (isTray ? Math.Max(0.25, _cfg.TrayWidthMm / 1000.0 + 0.12) : Math.Max(0.12, _cfg.ElbowRadiusM)) * _unitsPerM;

                int e90, e45, eOth;
                List<Point2d> ec;
                List<double> ea;
                using (AcadPolyline pl = CadToolExecutor.BuildFilletedRoutePolyline(
                    previewVerts, bendU, "0", isTray ? 5 : 30,
                    out e90, out e45, out eOth, out ec, out ea))
                {
                    if (pl.NumberOfVertices < 2) return true;

                    draw.SubEntityTraits.Color = (short)(isTray ? 5 : 30);
                    draw.Geometry.Draw(pl);

                    double totalU = 0.0;
                    try { totalU = pl.GetDistanceAtParameter(pl.EndParam); }
                    catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.PreviewDist", ex); totalU = 0.0; }

                    double lenM = totalU / _unitsPerM;
                    double stickM = Math.Max(0.5, _cfg.StandardStickLengthM);
                    int whole = (int)Math.Floor((lenM + 1e-4) / stickM);
                    double rem = Math.Max(0.0, lenM - whole * stickM);
                    int couplings = Math.Max(0, whole + (rem > 0.015 ? 1 : 0) - 1);

                    // Draw live Coupling rings at every 3m step
                    draw.SubEntityTraits.Color = 1;
                    double tickH = 0.08 * _unitsPerM;
                    for (int k = 1; k <= couplings; k++)
                    {
                        double d = k * stickM * _unitsPerM;
                        if (d > 1e-4 && d < totalU - 1e-4)
                        {
                            try
                            {
                                Point3d pt = pl.GetPointAtDist(d);
                                Vector3d dv = pl.GetFirstDerivative(pt);
                                double ang = Math.Atan2(dv.Y, dv.X);
                                Vector3d nrm = new Vector3d(-Math.Sin(ang) * tickH, Math.Cos(ang) * tickH, 0.0);
                                draw.Geometry.WorldLine(pt - nrm, pt + nrm);
                                draw.Geometry.Circle(pt, tickH * 0.55, Vector3d.ZAxis);
                            }
                            catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.ObjModified", ex); }
                        }
                    }

                    // Live HUD text near cursor showing exact meters + sticks + couplings + elbows
                    draw.SubEntityTraits.Color = 2;
                    string hud = string.Format(
                        CultureInfo.InvariantCulture,
                        "L={0:0.00}m | Sticks({1:0.##}m): {2}+{3:0.00}m | Couplings:{4} | Elbows:{5}",
                        lenM, stickM, whole, rem, couplings, e90 + e45 + eOth);
                    Point3d txtPos = new Point3d(CurrentPoint.X + 0.18 * _unitsPerM, CurrentPoint.Y + 0.18 * _unitsPerM, 0.0);
                    draw.Geometry.Text(txtPos, Vector3d.ZAxis, Vector3d.XAxis, 0.14 * _unitsPerM, 1.0, 0.0, hud);
                }
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("ShopDrawingUI.WorldDraw", ex); }
                return true;
            }
        }

        // Compact floating bar with Work-Mode Switcher + 5 Shop-Drawing Tabs; clicking any tab pops its context menu
        private sealed class ShopQuickBarForm : Form
        {
            private readonly CadToolExecutor.ShopRouteConfig _cfg;
            private readonly Dictionary<string, List<string>> _panels;
            private readonly Database _db;
            private readonly Button _btnModeConduit;
            private readonly Button _btnModeWires;
            private readonly Button _btnModeCable;
            private readonly Button _btnPanel;
            private readonly Button _btnCarrier;
            private readonly Button _btnConductor;
            private readonly Button _btnBox;
            private readonly Button _btnFinish;

            public ShopQuickBarForm(
                CadToolExecutor.ShopRouteConfig cfg,
                Dictionary<string, List<string>> panels,
                Database db)
            {
                _cfg = cfg;
                _panels = panels;
                _db = db;

                Text = "أدوات شوب دروينج الكهرباء (مواسير / أسلاك / كابلات)";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                BackColor = Color.FromArgb(30, 34, 42);
                ForeColor = Color.White;
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                Padding = new Padding(4);

                FlowLayoutPanel outer = new FlowLayoutPanel();
                outer.AutoSize = true;
                outer.FlowDirection = WinFlowDirection.TopDown;
                outer.WrapContents = false;

                FlowLayoutPanel modeRow = new FlowLayoutPanel();
                modeRow.AutoSize = true;
                modeRow.WrapContents = false;
                modeRow.FlowDirection = WinFlowDirection.RightToLeft;

                _btnModeConduit = MakeTabBtn("وضع: مواسير وفليكسبل", Color.FromArgb(46, 134, 193));
                _btnModeWires = MakeTabBtn("وضع: أسلاك", Color.FromArgb(62, 68, 82));
                _btnModeCable = MakeTabBtn("وضع: كابلات وتراي", Color.FromArgb(62, 68, 82));

                _btnModeConduit.Click += delegate { _cfg.WorkMode = "conduit"; RefreshLabels(); };
                _btnModeWires.Click += delegate
                {
                    _cfg.WorkMode = "wires";
                    if (string.Equals(_cfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase))
                        _cfg.ConductorMode = "wires";
                    RefreshLabels();
                };
                _btnModeCable.Click += delegate
                {
                    _cfg.WorkMode = "cable";
                    _cfg.ConductorMode = "cable";
                    RefreshLabels();
                };

                modeRow.Controls.Add(_btnModeCable);
                modeRow.Controls.Add(_btnModeWires);
                modeRow.Controls.Add(_btnModeConduit);

                FlowLayoutPanel flow = new FlowLayoutPanel();
                flow.AutoSize = true;
                flow.WrapContents = false;
                flow.FlowDirection = WinFlowDirection.RightToLeft;

                _btnPanel = MakeTabBtn("لوحة/لينيا", Color.FromArgb(52, 84, 130));
                _btnCarrier = MakeTabBtn("ماسورة/تراي", Color.FromArgb(46, 108, 92));
                _btnConductor = MakeTabBtn("سلك/كيبل", Color.FromArgb(128, 86, 40));
                _btnBox = MakeTabBtn("+ علبة/ترييح/لمبة", Color.FromArgb(108, 62, 128));
                _btnFinish = MakeTabBtn("✓ كليك يمين ذكي (M)", Color.FromArgb(45, 125, 65));

                _btnPanel.Click += delegate { ShowPanelMenuAt(Cursor.Position, _cfg, _panels); RefreshLabels(); };
                _btnCarrier.Click += delegate { _cfg.WorkMode = "conduit"; ShowCarrierMenuAt(Cursor.Position, _cfg); RefreshLabels(); };
                _btnConductor.Click += delegate { _cfg.WorkMode = _cfg.ConductorMode == "cable" ? "cable" : "wires"; ShowConductorMenuAt(Cursor.Position, _cfg); RefreshLabels(); };
                _btnBox.Click += delegate
                {
                    string bk = PromptBoxKindMenuAtCursor();
                    if (!string.IsNullOrEmpty(bk))
                    {
                        _pendingBoxKindFromBar = bk;
                    }
                };
                _btnFinish.Click += delegate
                {
                    ShowCascadingShopMenu(Cursor.Position, _cfg, _panels, null, null, null);
                    RefreshLabels();
                };

                flow.Controls.Add(_btnFinish);
                flow.Controls.Add(_btnBox);
                flow.Controls.Add(_btnConductor);
                flow.Controls.Add(_btnCarrier);
                flow.Controls.Add(_btnPanel);
                outer.Controls.Add(modeRow);
                outer.Controls.Add(flow);
                Controls.Add(outer);
                RefreshLabels();
            }

            public void RefreshLabels()
            {
                string wm = (_cfg.WorkMode ?? "conduit").Trim().ToLowerInvariant();
                _btnModeConduit.BackColor = wm == "conduit" ? Color.FromArgb(46, 134, 193) : Color.FromArgb(62, 68, 82);
                _btnModeWires.BackColor = wm == "wires" ? Color.FromArgb(186, 108, 32) : Color.FromArgb(62, 68, 82);
                _btnModeCable.BackColor = wm == "cable" ? Color.FromArgb(46, 125, 92) : Color.FromArgb(62, 68, 82);

                _btnPanel.Text = _cfg.PanelName + "/" + _cfg.CircuitName;
                _btnCarrier.Text = _cfg.FormatCarrierSummary();
                _btnConductor.Text = _cfg.FormatConductorSummary();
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
                b.Margin = new Padding(3);
                return b;
            }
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
                new ToolStripMenuItem("علبة كهرباء (Junction / Outlet Box)") { Tag = "junction_box" },
                new ToolStripMenuItem("علبة ترييح (Pull Box - فصل الماسورة وحساب أعواد جديد)") { Tag = "pull_box" },
                new ToolStripMenuItem("علبة مفتاح إنارة (Switch Box + نزول 1.2م)") { Tag = "switch_box" },
                new ToolStripMenuItem("مخرج لمبة (Lamp Box + نزول + فليكسبل اختياري)") { Tag = "lamp_box" },
                new ToolStripMenuItem("علبة بريزة قوى (Socket Box + نزول 0.4م)") { Tag = "socket_box" }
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
            ToolStripMenuItem bElec = new ToolStripMenuItem("علبة كهرباء (Outlet / Junction Box)");
            bElec.Click += delegate { requestedBoxKind = "junction_box"; };
            ToolStripMenuItem bPull = new ToolStripMenuItem("علبة ترييح (Pull Box - تفصل الماسورة والأعواد)");
            bPull.Click += delegate { requestedBoxKind = "pull_box"; };
            ToolStripMenuItem bSwitch = new ToolStripMenuItem("علبة مفتاح إنارة (Switch)");
            bSwitch.Click += delegate { requestedBoxKind = "switch_box"; };
            ToolStripMenuItem bLamp = new ToolStripMenuItem("مخرج لمبة (Lamp Box)");
            bLamp.Click += delegate { requestedBoxKind = "lamp_box"; };
            ToolStripMenuItem bSocket = new ToolStripMenuItem("علبة بريزة قوى (Socket)");
            bSocket.Click += delegate { requestedBoxKind = "socket_box"; };
            boxMenu.DropDownItems.AddRange(new ToolStripItem[] { bElec, bPull, bSwitch, bLamp, bSocket });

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

            string cm = (cfg.CrossingMode ?? "active_cuts_existing").ToLowerInvariant();
            ToolStripMenuItem crossingMenu = new ToolStripMenuItem("تقاطعات المسارات (مين يقطع مين) ▸");
            ToolStripMenuItem mCrAct = new ToolStripMenuItem("المسار الجديد يقطع القديم") { Checked = cm == "active_cuts_existing" };
            mCrAct.Click += delegate { cfg.CrossingMode = "active_cuts_existing"; };
            ToolStripMenuItem mCrExt = new ToolStripMenuItem("المسار القديم يقطع الجديد") { Checked = cm == "existing_cuts_active" };
            mCrExt.Click += delegate { cfg.CrossingMode = "existing_cuts_active"; };
            ToolStripMenuItem mCrArc = new ToolStripMenuItem("كوبري عبور قوسي (Jumper Arc)") { Checked = cm == "jumper_arc" };
            mCrArc.Click += delegate { cfg.CrossingMode = "jumper_arc"; };
            ToolStripMenuItem mCrNone = new ToolStripMenuItem("بدون قص بصري للتقاطعات") { Checked = cm == "none" };
            mCrNone.Click += delegate { cfg.CrossingMode = "none"; };
            crossingMenu.DropDownItems.AddRange(new ToolStripItem[] { mCrAct, mCrExt, mCrArc, mCrNone });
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
                        cfg.ElbowRadiusM = Math.Max(0.25, w / 1000.0 + 0.12);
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

            ToolStripMenuItem wPresets = new ToolStripMenuItem("تشكيلات أسلاك إنارة ومخارج سريعة");
            string[,] presets = new string[,]
            {
                { "P+N+E", "إنارة/بريزة قياسي: باور (L) + نيوترال (N) + إيرث (PE)" },
                { "P+R+E", "نازل مفتاح: باور (L) + راجع (R) + إيرث (PE)" },
                { "P+R+N+E", "مسار إنارة كامل: باور (L) + راجع (R) + نيوترال (N) + إيرث (PE)" },
                { "R+N+E", "تغذية لمبات من المفتاح: راجع (R) + نيوترال (N) + إيرث (PE)" },
                { "P+2R+N+E", "مفتاحين إنارة (2-Gang): باور + 2 راجع + نيوترال + إيرث" }
            };
            double[] wSizes = new double[] { 1.5, 2.5, 4.0, 6.0, 10.0 };
            for (int pi = 0; pi < presets.GetLength(0); pi++)
            {
                string key = presets[pi, 0];
                string lbl = presets[pi, 1];
                ToolStripMenuItem pm = new ToolStripMenuItem(lbl);
                for (int si = 0; si < wSizes.Length; si++)
                {
                    double sz = wSizes[si];
                    ToolStripMenuItem sm = new ToolStripMenuItem("مقاس " + sz.ToString("0.##", CultureInfo.InvariantCulture) + " mm2");
                    sm.Click += delegate { CadToolExecutor.ApplyWirePreset(cfg, key, sz); };
                    pm.DropDownItems.Add(sm);
                }
                wPresets.DropDownItems.Add(pm);
            }
            root.DropDownItems.Add(wPresets);

            ToolStripMenuItem wCustom = new ToolStripMenuItem("تشكيلة أسلاك مخصصة (اختيار P / N / R / E يدوياً)...");
            wCustom.Click += delegate { PromptCustomWiresDialog(cfg); };
            root.DropDownItems.Add(wCustom);

            root.DropDownItems.Add(new ToolStripSeparator());

            string[] cabTypes = new string[] { "Cu/XLPE/PVC", "Cu/XLPE/SWA/PVC", "Cu/PVC", "LSZH Fire-Rated" };
            string[] cores = new string[] { "2C", "3C", "4C", "3.5C", "4C+E", "5C" };
            double[] cabSizes = new double[] { 1.5, 2.5, 4, 6, 10, 16, 25, 35, 50, 70, 95, 120, 150, 185, 240 };

            ToolStripMenuItem cableRoot = new ToolStripMenuItem("كابل متعدد الأطراف (Cable)");
            for (int ct = 0; ct < cabTypes.Length; ct++)
            {
                string cType = cabTypes[ct];
                ToolStripMenuItem ctMenu = new ToolStripMenuItem(cType);
                for (int cr = 0; cr < cores.Length; cr++)
                {
                    string cCore = cores[cr];
                    ToolStripMenuItem crMenu = new ToolStripMenuItem(cCore);
                    for (int cs = 0; cs < cabSizes.Length; cs++)
                    {
                        double cSz = cabSizes[cs];
                        ToolStripMenuItem szItem = new ToolStripMenuItem(cCore + " x " + cSz.ToString("0.##", CultureInfo.InvariantCulture) + " mm2");
                        szItem.Checked = cfg.ConductorMode == "cable" &&
                                         string.Equals(cfg.CableType, cType, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(cfg.CableCores, cCore, StringComparison.OrdinalIgnoreCase) &&
                                         Math.Abs(cfg.CableSizeMm2 - cSz) < 0.05;
                        szItem.Click += delegate
                        {
                            cfg.ConductorMode = "cable";
                            cfg.CableType = cType;
                            cfg.CableCores = cCore;
                            cfg.CableSizeMm2 = cSz;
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

        private static void PromptCustomWiresDialog(CadToolExecutor.ShopRouteConfig cfg)
        {
            using (Form f = new Form())
            {
                f.Text = "تحديد الأسلاك والمقاسات للمسار";
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.Manual;
                f.Location = Cursor.Position;
                f.Width = 420;
                f.Height = 250;
                f.RightToLeft = RightToLeft.Yes;
                f.MinimizeBox = false;
                f.MaximizeBox = false;

                string[] roles = new string[] { "Power", "Neutral", "Return", "Earth" };
                string[] labels = new string[] { "باور / فاز (Power - L)", "نيوترال (Neutral - N)", "راجع لمبة/مفتاح (Return - R)", "أرضي / إيرث (Earth - PE)" };
                CheckBox[] cbs = new CheckBox[4];
                NumericUpDown[] cnts = new NumericUpDown[4];
                ComboBox[] szs = new ComboBox[4];

                for (int i = 0; i < 4; i++)
                {
                    int y = 16 + i * 36;
                    bool curEn = false;
                    int curCnt = 1;
                    double curSz = 2.5;
                    for (int wi = 0; wi < cfg.Wires.Count; wi++)
                    {
                        if (string.Equals(cfg.Wires[wi].Role, roles[i], StringComparison.OrdinalIgnoreCase) && cfg.Wires[wi].Count > 0)
                        {
                            curEn = true;
                            curCnt = cfg.Wires[wi].Count;
                            curSz = cfg.Wires[wi].SizeMm2;
                        }
                    }

                    cbs[i] = new CheckBox { Text = labels[i], Checked = curEn, Left = 210, Top = y + 3, Width = 185 };
                    cnts[i] = new NumericUpDown { Minimum = 1, Maximum = 12, Value = Math.Max(1, curCnt), Left = 145, Top = y, Width = 55 };
                    szs[i] = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 15, Top = y, Width = 120 };
                    foreach (double s in new double[] { 1.5, 2.5, 4.0, 6.0, 10.0, 16.0 })
                        szs[i].Items.Add(s.ToString("0.##", CultureInfo.InvariantCulture) + " mm2");
                    string targetTxt = curSz.ToString("0.##", CultureInfo.InvariantCulture) + " mm2";
                    szs[i].SelectedIndex = Math.Max(0, szs[i].Items.IndexOf(targetTxt));
                    f.Controls.AddRange(new Control[] { cbs[i], cnts[i], szs[i] });
                }

                Button ok = new Button { Text = "تطبيق على المسار", Left = 15, Top = 168, Width = 130, DialogResult = DialogResult.OK };
                f.Controls.Add(ok);
                f.AcceptButton = ok;

                if (f.ShowDialog(new AcadMainWindowOwner()) == DialogResult.OK)
                {
                    cfg.ConductorMode = "wires";
                    cfg.Wires.Clear();
                    for (int i = 0; i < 4; i++)
                    {
                        if (!cbs[i].Checked) continue;
                        string sTxt = szs[i].SelectedItem != null ? szs[i].SelectedItem.ToString().Replace(" mm2", "") : "2.5";
                        double parsedSz = 2.5;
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
    }
#endif
}
