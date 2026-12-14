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
using WinFlowDirection = System.Windows.Forms.FlowDirection;

#if !PANEL_MFG_STANDALONE
[assembly: CommandClass(typeof(AIEngineer.AutoCAD.DynamicArchCommands))]
#endif

namespace AIEngineer.AutoCAD
{
#if !PANEL_MFG_STANDALONE
    public sealed class DynamicArchCommands
    {
        private static readonly object s_dynLock = new object();
        private static readonly HashSet<IntPtr> s_dynHookedDbs = new HashSet<IntPtr>();
        private static readonly HashSet<IntPtr> s_dynDirtyDbs = new HashSet<IntPtr>();
        private static readonly Dictionary<IntPtr, long> s_lastSyncTicksByDb = new Dictionary<IntPtr, long>();
        private static bool s_dynSyncInProgress = false;
        private static int s_dynSuppressDepth = 0;
        private static bool s_gripSystemRegistered = false;
        private static bool s_docMgrEventsHooked = false;
        private static bool s_idleSyncHooked = false;
        private static readonly HashSet<IntPtr> s_pendingIdleSyncDbs = new HashSet<IntPtr>();
        private static readonly Dictionary<IntPtr, List<GripData>> s_retainedWallGrips = new Dictionary<IntPtr, List<GripData>>();
        private static readonly Dictionary<IntPtr, List<GripData>> s_retainedOpeningGrips = new Dictionary<IntPtr, List<GripData>>();
        private static readonly Dictionary<IntPtr, List<GripData>> s_retainedLabelGrips = new Dictionary<IntPtr, List<GripData>>();
        private static DynArchQuickBarForm s_quickBarInstance = null;
        private static DynWallGripOverrule s_wallGripOverrule;
        private static DynWallMultiModesGripPE s_wallMultiModePE;
        private static DynOpeningGripOverrule s_openingGripOverrule;
        private static DynOpeningMultiModesGripPE s_openingMultiModePE;
        private static DynRoomLabelGripOverrule s_roomLabelGripOverrule;
        private static uint s_currentGripModeId = 1;
        private static uint s_currentOpeningModeId = 1;
        private static bool s_hasPendingGripPt = false;
        private static Point3d s_pendingGripPt = Point3d.Origin;
        private static long s_pendingGripTicks = 0;
        private static string s_pendingOpeningId = "";
        private static readonly List<Drawable> s_wallDragTransients = new List<Drawable>();

        internal static void BeginInternalSync()
        {
            lock (s_dynLock)
            {
                s_dynSuppressDepth++;
            }
        }

        internal static void EndInternalSync()
        {
            lock (s_dynLock)
            {
                if (s_dynSuppressDepth > 0) s_dynSuppressDepth--;
            }
        }

        private static volatile bool s_isQuitting = false;
        private static bool s_quitEventsHooked = false;

        internal static void RegisterDynWallGripSystem()
        {
            s_isQuitting = false;
            lock (s_dynLock)
            {
                if (s_gripSystemRegistered) return;
                s_gripSystemRegistered = true;
            }
            try
            {
                if (!s_quitEventsHooked)
                {
                    AcadApp.QuitWillStart += OnAcadQuitWillStart;
                    AcadApp.QuitAborted += OnAcadQuitAborted;
                    s_quitEventsHooked = true;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.HookQuit", ex); }

            try
            {
                s_wallGripOverrule = new DynWallGripOverrule();
                s_wallGripOverrule.SetXDataFilter(CadToolExecutor.DynWallRegApp);
                Overrule.AddOverrule(RXObject.GetClass(typeof(Line)), s_wallGripOverrule, true);

                s_openingGripOverrule = new DynOpeningGripOverrule();
                s_openingGripOverrule.SetXDataFilter(CadToolExecutor.DynOpeningRegApp);
                Overrule.AddOverrule(RXObject.GetClass(typeof(BlockReference)), s_openingGripOverrule, true);

                s_roomLabelGripOverrule = new DynRoomLabelGripOverrule();
                s_roomLabelGripOverrule.SetXDataFilter(CadToolExecutor.DynRoomRegApp);
                Overrule.AddOverrule(RXObject.GetClass(typeof(MText)), s_roomLabelGripOverrule, true);

                Overrule.Overruling = true;
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.RegGripOverrule", ex); }

            try
            {
                RXClass mmClass = RXObject.GetClass(typeof(MultiModesGripPE));
                RXClass lineClass = RXObject.GetClass(typeof(Line));
                if (lineClass != null && mmClass != null && lineClass.QueryX(mmClass) == IntPtr.Zero)
                {
                    s_wallMultiModePE = new DynWallMultiModesGripPE();
                    lineClass.AddX(mmClass, s_wallMultiModePE);
                }
                RXClass brClass = RXObject.GetClass(typeof(BlockReference));
                if (brClass != null && mmClass != null && brClass.QueryX(mmClass) == IntPtr.Zero)
                {
                    s_openingMultiModePE = new DynOpeningMultiModesGripPE();
                    brClass.AddX(mmClass, s_openingMultiModePE);
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.RegMultiModePE", ex); }

            try
            {
                DocumentCollection dm = AcadApp.DocumentManager;
                if (dm != null)
                {
                    if (!s_docMgrEventsHooked)
                    {
                        dm.DocumentActivated += OnDocActivatedAutoHookDyn;
                        dm.DocumentCreated += OnDocCreatedAutoHookDyn;
                        s_docMgrEventsHooked = true;
                    }
                    if (dm.MdiActiveDocument != null)
                        ActivateDynReactorIfActive(dm.MdiActiveDocument);
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.HookDocMgr", ex); }
        }

        private static void OnAcadQuitWillStart(object sender, EventArgs e)
        {
            s_isQuitting = true;
            ClearWallDragTransients();
            try
            {
                lock (s_dynLock)
                {
                    if (s_idleSyncHooked)
                    {
                        AcadApp.Idle -= OnDynArchIdleSync;
                        s_idleSyncHooked = false;
                    }
                    s_pendingIdleSyncDbs.Clear();
                    s_retainedWallGrips.Clear();
                    s_retainedOpeningGrips.Clear();
                    s_retainedLabelGrips.Clear();
                }
                if (s_quickBarInstance != null && !s_quickBarInstance.IsDisposed)
                {
                    s_quickBarInstance.Close();
                    s_quickBarInstance = null;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.QuitCleanup", ex); }
            try { Overrule.Overruling = false; }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.QuitOverruleOff", ex); }
        }

        private static void OnAcadQuitAborted(object sender, EventArgs e)
        {
            s_isQuitting = false;
            try { Overrule.Overruling = true; }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.AbortOverruleOn", ex); }
        }

        internal static void UnregisterDynWallGripSystem()
        {
            ClearWallDragTransients();
            try
            {
                lock (s_dynLock)
                {
                    if (s_idleSyncHooked)
                    {
                        AcadApp.Idle -= OnDynArchIdleSync;
                        s_idleSyncHooked = false;
                    }
                    s_pendingIdleSyncDbs.Clear();
                    s_retainedWallGrips.Clear();
                    s_retainedOpeningGrips.Clear();
                    s_retainedLabelGrips.Clear();
                }
                if (s_quickBarInstance != null && !s_quickBarInstance.IsDisposed)
                {
                    s_quickBarInstance.Close();
                    s_quickBarInstance = null;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.UnregCleanup", ex); }
            try
            {
                if (s_quitEventsHooked)
                {
                    AcadApp.QuitWillStart -= OnAcadQuitWillStart;
                    AcadApp.QuitAborted -= OnAcadQuitAborted;
                    s_quitEventsHooked = false;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.UnhookQuit", ex); }

            try
            {
                DocumentCollection dm = AcadApp.DocumentManager;
                if (dm != null && s_docMgrEventsHooked)
                {
                    dm.DocumentActivated -= OnDocActivatedAutoHookDyn;
                    dm.DocumentCreated -= OnDocCreatedAutoHookDyn;
                    s_docMgrEventsHooked = false;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.UnhookDocMgr", ex); }

            try
            {
                if (s_wallGripOverrule != null)
                {
                    Overrule.RemoveOverrule(RXObject.GetClass(typeof(Line)), s_wallGripOverrule);
                    s_wallGripOverrule = null;
                }
                if (s_openingGripOverrule != null)
                {
                    Overrule.RemoveOverrule(RXObject.GetClass(typeof(BlockReference)), s_openingGripOverrule);
                    s_openingGripOverrule = null;
                }
                if (s_roomLabelGripOverrule != null)
                {
                    Overrule.RemoveOverrule(RXObject.GetClass(typeof(MText)), s_roomLabelGripOverrule);
                    s_roomLabelGripOverrule = null;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.UnregGripOverrule", ex); }

            try
            {
                RXClass mmClass = RXObject.GetClass(typeof(MultiModesGripPE));
                if (s_wallMultiModePE != null)
                {
                    RXClass lineClass = RXObject.GetClass(typeof(Line));
                    if (lineClass != null && mmClass != null)
                        lineClass.DelX(mmClass);
                    s_wallMultiModePE = null;
                }
                if (s_openingMultiModePE != null)
                {
                    RXClass brClass = RXObject.GetClass(typeof(BlockReference));
                    if (brClass != null && mmClass != null)
                        brClass.DelX(mmClass);
                    s_openingMultiModePE = null;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.UnregMultiModePE", ex); }

            lock (s_dynLock)
            {
                s_gripSystemRegistered = false;
            }
        }

        private static void OnDocActivatedAutoHookDyn(object sender, DocumentCollectionEventArgs e)
        {
            if (!s_isQuitting && e != null && e.Document != null) ActivateDynReactorIfActive(e.Document);
        }

        private static void OnDocCreatedAutoHookDyn(object sender, DocumentCollectionEventArgs e)
        {
            if (!s_isQuitting && e != null && e.Document != null) ActivateDynReactorIfActive(e.Document);
        }

        private static void ActivateDynReactorIfActive(Document doc)
        {
            if (s_isQuitting || doc == null || doc.Database == null || doc.Database.IsDisposed) return;
            try
            {
                CadToolExecutor.DynArchState st = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
                if (st != null && st.Active && st.Rooms.Count > 0)
                {
                    EnsureDynamicArchReactor(doc);
                    EnsureMultiFunctionalGripsEnabled();
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.AutoHookDyn", ex); }
        }

        internal static void EnsureMultiFunctionalGripsEnabled()
        {
            try
            {
                object cur = AcadApp.GetSystemVariable("GRIPMULTIFUNCTIONAL");
                int val = cur != null ? Convert.ToInt32(cur, CultureInfo.InvariantCulture) : 3;
                if (val < 2)
                    AcadApp.SetSystemVariable("GRIPMULTIFUNCTIONAL", 3);
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.GripMultifunctional", ex); }
        }

        internal static void SetPendingGripTarget(Point3d pt, string openingId = "")
        {
            s_pendingGripPt = pt;
            s_pendingOpeningId = openingId ?? "";
            s_pendingGripTicks = Environment.TickCount;
            s_hasPendingGripPt = true;
        }

        internal static bool TryConsumePendingGripPoint(out Point3d pt)
        {
            string unused;
            return TryConsumePendingGripTarget(out pt, out unused);
        }

        internal static bool TryConsumePendingGripTarget(out Point3d pt, out string openingId)
        {
            pt = Point3d.Origin;
            openingId = "";
            if (!s_hasPendingGripPt) return false;
            long elapsed = unchecked((uint)Environment.TickCount - (uint)s_pendingGripTicks);
            s_hasPendingGripPt = false;
            openingId = s_pendingOpeningId ?? "";
            s_pendingOpeningId = "";
            if (elapsed > 20000) return false;
            pt = s_pendingGripPt;
            return true;
        }

        internal static void SendGripActionCommand(Point3d pt, string cmdText, string openingId = "")
        {
            SetPendingGripTarget(pt, openingId);
            try
            {
                Document active = AcadApp.DocumentManager != null ? AcadApp.DocumentManager.MdiActiveDocument : null;
                if (active == null) return;
                active.SendStringToExecute(cmdText, true, false, false);
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.GripMenuCmd", ex); }
        }

        internal static void ClearWallDragTransients()
        {
            if (s_wallDragTransients.Count == 0) return;
            s_wallDragTransients.Clear();
        }

        internal static bool IsDynWallLine(Line ln)
        {
            if (ln == null) return false;
            if (!string.Equals(ln.Layer ?? "", CadToolExecutor.DynWallLayer, StringComparison.OrdinalIgnoreCase))
                return false;
            double x0, y0, x1, y1;
            return CadToolExecutor.TryParseDynWallPayload(ln, out x0, out y0, out x1, out y1);
        }

        internal static bool TryParseDynOpeningPayload(BlockReference br, out string openingId, out string kind, out double widthM)
        {
            openingId = "";
            kind = "door";
            widthM = 0.90;
            if (br == null) return false;
            try
            {
                using (ResultBuffer rb = br.GetXDataForApplication(CadToolExecutor.DynOpeningRegApp))
                {
                    if (rb == null) return false;
                    TypedValue[] vals = rb.AsArray();
                    string raw = "";
                    for (int i = 0; i < vals.Length; i++)
                    {
                        if (vals[i].TypeCode == (int)DxfCode.ExtendedDataAsciiString && vals[i].Value != null)
                        {
                            raw = vals[i].Value.ToString();
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(raw)) return false;
                    string[] parts = raw.Split('|');
                    openingId = parts.Length > 0 ? parts[0] : "";
                    kind = (parts.Length > 1 && parts[1] == "window") ? "window" : "door";
                    widthM = kind == "window" ? 1.50 : 0.90;
                    if (parts.Length >= 3)
                    {
                        double wParsed;
                        if (double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out wParsed) && wParsed > 0.25)
                            widthM = wParsed;
                    }
                    return !string.IsNullOrEmpty(openingId);
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("DynArchUI.ParseOpXData", ex);
                return false;
            }
        }

        internal static double ResolveUnitsPerM(Database db)
        {
            if (db != null) return CadToolExecutor.GetDynWallUnitsPerM(db);
            try
            {
                Document active = AcadApp.DocumentManager != null ? AcadApp.DocumentManager.MdiActiveDocument : null;
                if (active != null && active.Database != null)
                    return CadToolExecutor.GetDynWallUnitsPerM(active.Database);
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.ResolveUnits", ex); }
            return 1.0;
        }

        private sealed class DynGripMenuItem : Autodesk.AutoCAD.Runtime.IMenuItem
        {
            public string Text { get; set; }
            public bool Enabled { get; set; }
            public bool Visible { get; set; }
            public bool Checked { get; set; }
            public System.Drawing.Icon Icon { get; set; }
            public IEnumerable<Autodesk.AutoCAD.Runtime.IMenuItem> Items { get; private set; }
            public event EventHandler Click;
            private readonly System.Action _onClick;

            public DynGripMenuItem(string text, System.Action onClick)
            {
                Text = text ?? "";
                Enabled = true;
                Visible = true;
                Checked = false;
                _onClick = onClick;
                Items = new Autodesk.AutoCAD.Runtime.IMenuItem[0];
            }

            public void OnClicked(EventArgs e)
            {
                EventHandler h = Click;
                if (h != null) h(this, e);
                if (_onClick != null) _onClick();
            }
        }

        private enum DynGripKind
        {
            Midpoint = 0,
            Start = 1,
            End = 2
        }

        private sealed class DynWallGripData : GripData
        {
            public readonly DynGripKind Kind;
            public readonly Point3d LineStart;
            public readonly Point3d LineEnd;
            public readonly double UnitsPerM;
            public readonly Database DbRef;

            public DynWallGripData(DynGripKind kind, Point3d pt, Point3d lineStart, Point3d lineEnd, double unitsPerM, Database dbRef)
            {
                Kind = kind;
                GripPoint = pt;
                LineStart = lineStart;
                LineEnd = lineEnd;
                UnitsPerM = unitsPerM > 1e-6 ? unitsPerM : 1.0;
                DbRef = dbRef;
                GizmosEnabled = false;
                IsPerViewport = true;
            }

            public override bool WorldDraw(WorldDraw wd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, double dGripSize)
            {
                // Always defer to ViewportDraw so native base.WorldDraw cannot fault on IsPerViewport grips
                return false;
            }

            public override string GetTooltip()
            {
                if (Kind == DynGripKind.Midpoint)
                {
                    double lenM = LineStart.DistanceTo(LineEnd) / UnitsPerM;
                    return string.Format(
                        CultureInfo.InvariantCulture,
                        "جدار ({0:0.00} م) — اسحب X/Y | قِف أو كليك يمين لـ: إضافة نقطة / سمك الجدار / L / U / كيرف",
                        lenM);
                }
                return "نقطة طرف الجدار — اسحب باستقامة X/Y | قِف أو كليك يمين لـ: إضافة نقطة / حذف النقطة";
            }

            public override bool ViewportDraw(ViewportDraw vd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, int gripSizeInPixels)
            {
                if (s_isQuitting || vd == null)
                    return false;
                try
                {
                    Point3d center = imageGripPoint.HasValue ? imageGripPoint.Value : GripPoint;
                    Point2d pix = vd.Viewport.GetNumPixelsInUnitSquare(center);
                    double pxPerUnit = Math.Max(1e-6, (pix.X + pix.Y) * 0.5);
                    double unitSize = Math.Max(0.01, (gripSizeInPixels > 0 ? gripSizeInPixels : 5) / pxPerUnit);

                    if (Kind != DynGripKind.Midpoint)
                    {
                        double halfBox = unitSize * 0.95;
                        short boxCol = (type == DrawType.HoverGrip || type == DrawType.HotGrip || type == DrawType.DragImageGrip) ? (short)2 : (short)5;
                        using (Point3dCollection cornerBox = new Point3dCollection())
                        {
                            cornerBox.Add(new Point3d(center.X - halfBox, center.Y - halfBox, center.Z));
                            cornerBox.Add(new Point3d(center.X + halfBox, center.Y - halfBox, center.Z));
                            cornerBox.Add(new Point3d(center.X + halfBox, center.Y + halfBox, center.Z));
                            cornerBox.Add(new Point3d(center.X - halfBox, center.Y + halfBox, center.Z));
                            vd.SubEntityTraits.Color = boxCol;
                            vd.SubEntityTraits.FillType = FillType.FillAlways;
                            vd.Geometry.Polygon(cornerBox);
                        }
                        return true;
                    }

                    double dx = LineEnd.X - LineStart.X;
                    double dy = LineEnd.Y - LineStart.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    double ux = len > 1e-6 ? (dx / len) : 1.0;
                    double uy = len > 1e-6 ? (dy / len) : 0.0;
                    double nx = -uy;
                    double ny = ux;

                    double halfAlong = unitSize * 1.55;
                    double halfCross = unitSize * 0.55;
                    short gripCol = (type == DrawType.HoverGrip || type == DrawType.HotGrip || type == DrawType.DragImageGrip) ? (short)2 : (short)4;

                    using (Point3dCollection poly = new Point3dCollection())
                    {
                        poly.Add(new Point3d(center.X - ux * halfAlong - nx * halfCross, center.Y - uy * halfAlong - ny * halfCross, center.Z));
                        poly.Add(new Point3d(center.X + ux * halfAlong - nx * halfCross, center.Y + uy * halfAlong - ny * halfCross, center.Z));
                        poly.Add(new Point3d(center.X + ux * halfAlong + nx * halfCross, center.Y + uy * halfAlong + ny * halfCross, center.Z));
                        poly.Add(new Point3d(center.X - ux * halfAlong + nx * halfCross, center.Y - uy * halfAlong + ny * halfCross, center.Z));
                        vd.SubEntityTraits.Color = gripCol;
                        vd.SubEntityTraits.FillType = FillType.FillAlways;
                        vd.Geometry.Polygon(poly);
                    }

                    // Sleek perpendicular push/pull directional arrows beside the midpoint grip
                    double arrBase = unitSize * 1.15;
                    double arrTip = unitSize * 2.55;
                    double arrHalfW = unitSize * 0.72;
                    for (int dir = -1; dir <= 1; dir += 2)
                    {
                        using (Point3dCollection arrow = new Point3dCollection())
                        {
                            arrow.Add(new Point3d(center.X + nx * (dir * arrTip), center.Y + ny * (dir * arrTip), center.Z));
                            arrow.Add(new Point3d(center.X + nx * (dir * arrBase) - ux * arrHalfW, center.Y + ny * (dir * arrBase) - uy * arrHalfW, center.Z));
                            arrow.Add(new Point3d(center.X + nx * (dir * arrBase) + ux * arrHalfW, center.Y + ny * (dir * arrBase) + uy * arrHalfW, center.Z));
                            vd.SubEntityTraits.Color = (type == DrawType.HoverGrip || type == DrawType.HotGrip || type == DrawType.DragImageGrip) ? (short)3 : gripCol;
                            vd.Geometry.Polygon(arrow);
                        }
                    }

                    // Stateless 60fps live twin-wall + connected-edge dimension preview during drag
                    if (type == DrawType.DragImageGrip && imageGripPoint.HasValue)
                    {
                        bool isHoriz = Math.Abs(dx) >= Math.Abs(dy);
                        double pnx = isHoriz ? 0.0 : 1.0;
                        double pny = isHoriz ? 1.0 : 0.0;
                        Vector3d rawOff = imageGripPoint.Value - GripPoint;
                        double proj = rawOff.X * pnx + rawOff.Y * pny;
                        Vector3d orthoDelta = new Vector3d(pnx * proj, pny * proj, 0.0);

                        double thickU = 0.20 * UnitsPerM;
                        CadToolExecutor.DynRoomRecord rm = null;
                        int eIdx = -1;
                        Database db = DbRef;
                        if ((db == null || db.IsDisposed) && AcadApp.DocumentManager != null && AcadApp.DocumentManager.MdiActiveDocument != null)
                            db = AcadApp.DocumentManager.MdiActiveDocument.Database;
                        CadToolExecutor.DynArchState st = (db != null && !db.IsDisposed) ? CadToolExecutor.GetCachedDynArchStateIfPresent(db) : null;
                        if (st != null && st.Active && st.Rooms.Count > 0)
                        {
                            thickU = Math.Max(0.10, st.DefaultExtWallThicknessM) * UnitsPerM;
                            Point2d omM = new Point2d(((LineStart.X + LineEnd.X) * 0.5) / UnitsPerM, ((LineStart.Y + LineEnd.Y) * 0.5) / UnitsPerM);
                            int rIdx;
                            double dM, ratio;
                            if (CadToolExecutor.FindClosestWallEdgeM(st, omM, out rIdx, out eIdx, out dM, out ratio) && dM <= 0.6)
                            {
                                rm = st.Rooms[rIdx];
                                thickU = CadToolExecutor.GetRoomEdgeThicknessM(st, rm, eIdx) * UnitsPerM;
                            }
                        }

                        Point3d sMoved = LineStart + orthoDelta;
                        Point3d eMoved = LineEnd + orthoDelta;
                        vd.SubEntityTraits.Color = 4;
                        vd.Geometry.WorldLine(sMoved, eMoved);
                        vd.Geometry.WorldLine(sMoved + new Vector3d(pnx * thickU, pny * thickU, 0.0), eMoved + new Vector3d(pnx * thickU, pny * thickU, 0.0));
                        vd.Geometry.WorldLine(sMoved - new Vector3d(pnx * thickU, pny * thickU, 0.0), eMoved - new Vector3d(pnx * thickU, pny * thickU, 0.0));

                        if (rm != null && eIdx >= 0 && rm.Vertices.Count >= 3)
                        {
                            int n = rm.Vertices.Count;
                            int v0 = eIdx;
                            int v1 = (v0 + 1) % n;
                            int vPrev = (v0 - 1 + n) % n;
                            int vNext = (v1 + 1) % n;
                            Point3d pPrev = new Point3d(rm.Vertices[vPrev].X * UnitsPerM, rm.Vertices[vPrev].Y * UnitsPerM, 0.0);
                            Point3d p0M = new Point3d(rm.Vertices[v0].X * UnitsPerM, rm.Vertices[v0].Y * UnitsPerM, 0.0) + orthoDelta;
                            Point3d p1M = new Point3d(rm.Vertices[v1].X * UnitsPerM, rm.Vertices[v1].Y * UnitsPerM, 0.0) + orthoDelta;
                            Point3d pNext = new Point3d(rm.Vertices[vNext].X * UnitsPerM, rm.Vertices[vNext].Y * UnitsPerM, 0.0);

                            vd.SubEntityTraits.Color = 2;
                            vd.Geometry.WorldLine(pPrev, p0M);
                            vd.Geometry.WorldLine(p1M, pNext);

                            double lenPrevM = pPrev.DistanceTo(p0M) / UnitsPerM;
                            double lenNextM = p1M.DistanceTo(pNext) / UnitsPerM;
                            double txtH = 0.14 * UnitsPerM;
                            Point3d midPrev = new Point3d((pPrev.X + p0M.X) * 0.5, (pPrev.Y + p0M.Y) * 0.5 + 0.18 * UnitsPerM, 0.0);
                            Point3d midNext = new Point3d((p1M.X + pNext.X) * 0.5, (p1M.Y + pNext.Y) * 0.5 - 0.22 * UnitsPerM, 0.0);
                            vd.Geometry.Text(midPrev, Vector3d.ZAxis, Vector3d.XAxis, txtH, 1.0, 0.0, string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", lenPrevM));
                            vd.Geometry.Text(midNext, Vector3d.ZAxis, Vector3d.XAxis, txtH, 1.0, 0.0, string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", lenNextM));
                        }
                    }
                    return true;
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArchUI.GripVDraw", ex);
                    return false;
                }
            }

            public override IEnumerable<Autodesk.AutoCAD.Runtime.IMenuItem> OnRightClick(GripDataCollection hotGrips, ObjectIdCollection entities)
            {
                Point3d pt = GripPoint;
                List<Autodesk.AutoCAD.Runtime.IMenuItem> items = new List<Autodesk.AutoCAD.Runtime.IMenuItem>();
                if (Kind == DynGripKind.Midpoint)
                {
                    items.Add(new DynGripMenuItem("➕ إضافة نقطة هنا (Add Point)", delegate { SendGripActionCommand(pt, "_AIENGDYNADDPT "); }));
                    items.Add(new DynGripMenuItem("📏 تغيير سمك الجدار...", delegate { SendGripActionCommand(pt, "_AIENGDYNTHICK "); }));
                    items.Add(new DynGripMenuItem("🔀 كسر هنا إلى حرف L", delegate { SendGripActionCommand(pt, "_AIENGDYNSPLIT "); }));
                    items.Add(new DynGripMenuItem("🔲 عمل تجويف (حرف U)", delegate { SendGripActionCommand(pt, "_AIENGDYNNOTCH "); }));
                    items.Add(new DynGripMenuItem("〰 تحويل إلى كيرف (قوس)", delegate { SendGripActionCommand(pt, "_AIENGDYNCURVE "); }));
                    items.Add(new DynGripMenuItem("🧱 تحريك الغرفة وتسييح الجدران", delegate { SendGripActionCommand(pt, "_AIENGDYNMOVE "); }));
                    items.Add(new DynGripMenuItem("🪟 إضافة شباك هنا", delegate { SendGripActionCommand(pt, "_AIENGDYNWIN "); }));
                    items.Add(new DynGripMenuItem("🚪 إضافة باب هنا", delegate { SendGripActionCommand(pt, "_AIENGDYNDOOR "); }));
                }
                else
                {
                    items.Add(new DynGripMenuItem("➕ إضافة نقطة على الجدار", delegate { SendGripActionCommand(pt, "_AIENGDYNADDPT "); }));
                    items.Add(new DynGripMenuItem("❌ حذف هذه النقطة (دمج الضلعين)", delegate { SendGripActionCommand(pt, "_AIENGDYNDELPT "); }));
                    items.Add(new DynGripMenuItem("🔀 كسر الجدار (حرف L)", delegate { SendGripActionCommand(pt, "_AIENGDYNSPLIT "); }));
                    items.Add(new DynGripMenuItem("🔲 عمل تجويف (حرف U)", delegate { SendGripActionCommand(pt, "_AIENGDYNNOTCH "); }));
                    items.Add(new DynGripMenuItem("📏 تغيير سمك الجدار...", delegate { SendGripActionCommand(pt, "_AIENGDYNTHICK "); }));
                }
                return items;
            }

            public override void OnGripStatusChanged(ObjectId entityId, Status newStatus)
            {
                if (newStatus == Status.GripEnd || newStatus == Status.GripAbort)
                    ClearWallDragTransients();
                base.OnGripStatusChanged(entityId, newStatus);
            }
        }

        private sealed class DynWallGripOverrule : GripOverrule
        {
            public override void GetGripPoints(
                Entity entity,
                GripDataCollection grips,
                double curViewUnitSize,
                int gripSize,
                Vector3d curViewDir,
                GetGripPointsFlags bitFlags)
            {
                Line ln = entity as Line;
                if (ln == null || grips == null || !IsDynWallLine(ln))
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                    return;
                }

                double unitsPerM = ResolveUnitsPerM(ln.Database);
                Point3d s = ln.StartPoint;
                Point3d e = ln.EndPoint;
                Point3d mid = new Point3d((s.X + e.X) * 0.5, (s.Y + e.Y) * 0.5, 0.0);
                List<GripData> retained = new List<GripData>(3);
                DynWallGripData midGrip = new DynWallGripData(DynGripKind.Midpoint, mid, s, e, unitsPerM, ln.Database);
                grips.Add(midGrip);
                retained.Add(midGrip);

                if (s.DistanceTo(e) >= 0.25 * unitsPerM)
                {
                    DynWallGripData startGrip = new DynWallGripData(DynGripKind.Start, s, s, e, unitsPerM, ln.Database);
                    DynWallGripData endGrip = new DynWallGripData(DynGripKind.End, e, s, e, unitsPerM, ln.Database);
                    grips.Add(startGrip);
                    grips.Add(endGrip);
                    retained.Add(startGrip);
                    retained.Add(endGrip);
                }

                lock (s_dynLock)
                {
                    s_retainedWallGrips[ln.UnmanagedObject] = retained;
                }
            }

            public override void MoveGripPointsAt(
                Entity entity,
                GripDataCollection grips,
                Vector3d offset,
                MoveGripPointsFlags bitFlags)
            {
                Line ln = entity as Line;
                if (ln == null || grips == null || grips.Count == 0 || !IsDynWallLine(ln))
                {
                    base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                    return;
                }

                double ox0, oy0, ox1, oy1;
                double unitsPerM = ResolveUnitsPerM(ln.Database);
                if (!CadToolExecutor.TryParseDynWallPayload(ln, out ox0, out oy0, out ox1, out oy1))
                {
                    ox0 = ln.StartPoint.X / unitsPerM; oy0 = ln.StartPoint.Y / unitsPerM;
                    ox1 = ln.EndPoint.X / unitsPerM; oy1 = ln.EndPoint.Y / unitsPerM;
                }

                Point3d curMid = new Point3d((ln.StartPoint.X + ln.EndPoint.X) * 0.5, (ln.StartPoint.Y + ln.EndPoint.Y) * 0.5, 0.0);
                bool movingMid = false;
                bool movingStart = false;
                bool movingEnd = false;

                for (int i = 0; i < grips.Count; i++)
                {
                    GripData gd = grips[i];
                    if (gd == null) continue;
                    DynWallGripData wgd = gd as DynWallGripData;
                    if (wgd != null)
                    {
                        if (wgd.Kind == DynGripKind.Midpoint) movingMid = true;
                        else if (wgd.Kind == DynGripKind.Start) movingStart = true;
                        else if (wgd.Kind == DynGripKind.End) movingEnd = true;
                    }
                    else
                    {
                        double dMid = gd.GripPoint.DistanceTo(curMid);
                        double dS = gd.GripPoint.DistanceTo(ln.StartPoint);
                        double dE = gd.GripPoint.DistanceTo(ln.EndPoint);
                        if (dMid <= dS && dMid <= dE) movingMid = true;
                        else if (dS <= dE) movingStart = true;
                        else movingEnd = true;
                    }
                }

                if (movingMid || (movingStart && movingEnd))
                {
                    double dx = ox1 - ox0;
                    double dy = oy1 - oy0;
                    double nx, ny;
                    bool isHoriz = Math.Abs(dx) >= Math.Abs(dy);
                    if (isHoriz) { nx = 0.0; ny = 1.0; }
                    else { nx = 1.0; ny = 0.0; }

                    double proj = offset.X * nx + offset.Y * ny;
                    Vector3d clamped = new Vector3d(nx * proj, ny * proj, 0.0);
                    bool snapped = false;
                    double thickU = 0.20 * unitsPerM;
                    CadToolExecutor.DynRoomRecord matchedRm = null;
                    int matchedEdgeIdx = -1;

                    try
                    {
                        Database snapDb = ln.Database;
                        if (snapDb == null && AcadApp.DocumentManager != null && AcadApp.DocumentManager.MdiActiveDocument != null)
                            snapDb = AcadApp.DocumentManager.MdiActiveDocument.Database;
                        if (snapDb != null && !snapDb.IsDisposed)
                        {
                            CadToolExecutor.DynArchState st = CadToolExecutor.GetCachedDynArchStateIfPresent(snapDb);
                            if (st != null && st.Active && st.Rooms.Count > 0)
                            {
                                thickU = Math.Max(0.10, st.DefaultExtWallThicknessM) * unitsPerM;
                                Point2d omM = new Point2d((ox0 + ox1) * 0.5, (oy0 + oy1) * 0.5);
                                int rIdx, eIdx;
                                double dM, ratio;
                                if (CadToolExecutor.FindClosestWallEdgeM(st, omM, out rIdx, out eIdx, out dM, out ratio))
                                {
                                    List<int[]> shared = CadToolExecutor.FindSharedWallEdgesM(st, rIdx, eIdx);
                                    HashSet<int> excl = new HashSet<int>();
                                    for (int si = 0; si < shared.Count; si++) excl.Add(shared[si][0]);
                                    matchedRm = st.Rooms[rIdx];
                                    matchedEdgeIdx = eIdx;
                                    thickU = CadToolExecutor.GetRoomEdgeThicknessM(st, matchedRm, eIdx) * unitsPerM;
                                    CadToolExecutor.DynVertex2d pa = matchedRm.Vertices[eIdx];
                                    CadToolExecutor.DynVertex2d pb = matchedRm.Vertices[(eIdx + 1) % matchedRm.Vertices.Count];
                                    double candCoord = (isHoriz ? ((pa.Y + pb.Y) * 0.5) : ((pa.X + pb.X) * 0.5)) + (proj / unitsPerM);
                                    double spanMin = isHoriz ? Math.Min(pa.X, pb.X) : Math.Min(pa.Y, pb.Y);
                                    double spanMax = isHoriz ? Math.Max(pa.X, pb.X) : Math.Max(pa.Y, pb.Y);
                                    double snapCoord;
                                    string snapRm;
                                    if (CadToolExecutor.FindWallMagneticSnapCoordinateM(st, excl, isHoriz, candCoord, spanMin, spanMax, 0.15, out snapCoord, out snapRm))
                                    {
                                        double snapDelta = (snapCoord - candCoord) * unitsPerM;
                                        clamped = new Vector3d(nx * (proj + snapDelta), ny * (proj + snapDelta), 0.0);
                                        snapped = true;
                                    }
                                }
                            }
                        }
                    }
                    catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.GripSnap", ex); }

                    ln.StartPoint = ln.StartPoint + clamped;
                    ln.EndPoint = ln.EndPoint + clamped;
                    return;
                }

                // Endpoint / corner grip: strict dominant X or Y axis lock
                Vector3d endDelta = Math.Abs(offset.X) >= Math.Abs(offset.Y)
                    ? new Vector3d(offset.X, 0.0, 0.0)
                    : new Vector3d(0.0, offset.Y, 0.0);
                if (movingStart) ln.StartPoint = ln.StartPoint + endDelta;
                if (movingEnd) ln.EndPoint = ln.EndPoint + endDelta;
            }

            public override void OnGripStatusChanged(Entity entity, GripStatus newStatus)
            {
                if (newStatus == GripStatus.GripsDone || newStatus == GripStatus.GripsToBeDeleted)
                {
                    ClearWallDragTransients();
                    if (newStatus == GripStatus.GripsToBeDeleted && entity != null)
                    {
                        lock (s_dynLock) { s_retainedWallGrips.Remove(entity.UnmanagedObject); }
                    }
                }
                base.OnGripStatusChanged(entity, newStatus);
            }
        }

        private sealed class DynWallMultiModesGripPE : MultiModesGripPE
        {
            private static bool IsMidpointGrip(Line ln, GripData grip)
            {
                DynWallGripData wgd = grip as DynWallGripData;
                if (wgd != null) return wgd.Kind == DynGripKind.Midpoint;
                if (ln == null || grip == null) return false;
                Point3d mid = new Point3d((ln.StartPoint.X + ln.EndPoint.X) * 0.5, (ln.StartPoint.Y + ln.EndPoint.Y) * 0.5, 0.0);
                double len = ln.StartPoint.DistanceTo(ln.EndPoint);
                return grip.GripPoint.DistanceTo(mid) <= Math.Max(1e-3, len * 0.15);
            }

            private static GripMode MakeMode(uint id, string label, string tip, GripMode.ActionType action, string cmd, GripMode.CursorType cursor)
            {
                GripMode gm = new GripMode();
                gm.ModeId = id;
                gm.DisplayString = label;
                gm.ToolTip = tip;
                gm.Action = action;
                gm.CommandString = cmd;
                gm.Cursor = cursor;
                return gm;
            }

            public override bool GetGripModes(Entity entity, GripData grip, GripModeCollection modes, ref uint curMode)
            {
                try
                {
                    Line ln = entity as Line;
                    if (s_isQuitting || ln == null || ln.IsErased || ln.Database == null || modes == null || !IsDynWallLine(ln))
                        return false;

                    modes.Clear();
                    if (IsMidpointGrip(ln, grip))
                    {
                        modes.Add(MakeMode(1, "تحريك الجدار (X / Y فقط)", "اسحب الجدار باستقامة عمودية X أو Y بدون ميل", GripMode.ActionType.DragOn, "", GripMode.CursorType.CursorNone));
                        modes.Add(MakeMode(2, "➕ إضافة نقطة هنا (Add Point)", "أضف نقطة تقسيم على الخط مثل Polyline لتشكيله L أو U", GripMode.ActionType.Command, "_AIENGDYNADDPT ", GripMode.CursorType.CursorCrosshairPlus));
                        modes.Add(MakeMode(3, "📏 تغيير سمك الجدار...", "تحكم في سمك هذا الجدار (0.12 / 0.20 / 0.25 م)", GripMode.ActionType.Command, "_AIENGDYNTHICK ", GripMode.CursorType.CursorCrosshairLine));
                        modes.Add(MakeMode(4, "🔀 كسر هنا إلى حرف L", "اكسر الحائط عند هذه النقطة لعمل حرف L مباشرة", GripMode.ActionType.Command, "_AIENGDYNSPLIT ", GripMode.CursorType.CursorCrosshairPlus));
                        modes.Add(MakeMode(5, "🔲 عمل تجويف (حرف U)", "اعمل تجويف حرف U في هذا الحائط", GripMode.ActionType.Command, "_AIENGDYNNOTCH ", GripMode.CursorType.CursorCrosshairPlus));
                        modes.Add(MakeMode(6, "〰 تحويل إلى كيرف (قوس)", "حوّل هذا الحائط إلى منحنى / قوس", GripMode.ActionType.Command, "_AIENGDYNCURVE ", GripMode.CursorType.CursorCrosshairCurve));
                        modes.Add(MakeMode(7, "🧱 تحريك الغرفة وتسييح الجدران", "انقل الغرفة مع جذب وتسييح الجدران المشتركة", GripMode.ActionType.Command, "_AIENGDYNMOVE ", GripMode.CursorType.CursorCrosshairLine));
                        modes.Add(MakeMode(8, "🪟 إضافة شباك هنا", "ضع شباكاً ديناميكياً في هذا الموضع", GripMode.ActionType.Command, "_AIENGDYNWIN ", GripMode.CursorType.CursorCrosshairPlus));
                        modes.Add(MakeMode(9, "🚪 إضافة باب هنا", "ضع باباً ديناميكياً في هذا الموضع", GripMode.ActionType.Command, "_AIENGDYNDOOR ", GripMode.CursorType.CursorCrosshairPlus));
                    }
                    else
                    {
                        modes.Add(MakeMode(1, "تحريك الطرف (X / Y فقط)", "حرّك طرف الحائط باستقامة X أو Y", GripMode.ActionType.DragOn, "", GripMode.CursorType.CursorNone));
                        modes.Add(MakeMode(2, "➕ إضافة نقطة على الجدار", "أضف نقطة كسر على هذا الجدار", GripMode.ActionType.Command, "_AIENGDYNADDPT ", GripMode.CursorType.CursorCrosshairPlus));
                        modes.Add(MakeMode(3, "❌ حذف هذه النقطة", "احذف النقطة لدمج الضلعين في خط واحد", GripMode.ActionType.Command, "_AIENGDYNDELPT ", GripMode.CursorType.CursorCrosshairMinus));
                        modes.Add(MakeMode(4, "🔀 كسر الجدار (حرف L)", "اكسر الحائط عند هذه الزاوية أو الجدار لعمل حرف L", GripMode.ActionType.Command, "_AIENGDYNSPLIT ", GripMode.CursorType.CursorCrosshairPlus));
                        modes.Add(MakeMode(5, "🔲 عمل تجويف (حرف U)", "اعمل تجويف حرف U في الجدار", GripMode.ActionType.Command, "_AIENGDYNNOTCH ", GripMode.CursorType.CursorCrosshairPlus));
                        modes.Add(MakeMode(6, "📏 تغيير سمك الجدار...", "غيّر سمك الحوائط", GripMode.ActionType.Command, "_AIENGDYNTHICK ", GripMode.CursorType.CursorCrosshairLine));
                    }
                    curMode = 1;
                    return true;
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArchUI.WallGetModes", ex);
                    return false;
                }
            }

            public override uint CurrentModeId(Entity entity, GripData grip)
            {
                try
                {
                    Line ln = entity as Line;
                    if (s_isQuitting || ln == null || ln.IsErased || !IsDynWallLine(ln)) return 0;
                    return s_currentGripModeId;
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.WallCurModeId", ex); return 0; }
            }

            public override GripMode CurrentMode(Entity entity, GripData grip)
            {
                try
                {
                    Line ln = entity as Line;
                    if (s_isQuitting || ln == null || ln.IsErased || ln.Database == null || !IsDynWallLine(ln))
                        return null;
                    if (IsMidpointGrip(ln, grip))
                        return MakeMode(1, "تحريك الجدار (X / Y فقط)", "اسحب الجدار باستقامة عمودية X أو Y بدون ميل", GripMode.ActionType.DragOn, "", GripMode.CursorType.CursorNone);
                    return MakeMode(1, "تحريك الطرف (X / Y فقط)", "حرّك طرف الحائط باستقامة X أو Y", GripMode.ActionType.DragOn, "", GripMode.CursorType.CursorNone);
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.WallCurMode", ex); return null; }
            }

            public override bool SetCurrentMode(Entity entity, GripData grip, uint modeId)
            {
                try
                {
                    Line ln = entity as Line;
                    if (s_isQuitting || ln == null || ln.IsErased || !IsDynWallLine(ln)) return false;
                    s_currentGripModeId = modeId;
                    if (grip != null && modeId >= 2)
                        SetPendingGripTarget(grip.GripPoint);
                    return true;
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.WallSetMode", ex); return false; }
            }

            public override GripType GetGripType(Entity entity, GripData grip)
            {
                try
                {
                    Line ln = entity as Line;
                    if (ln != null && !ln.IsErased && IsDynWallLine(ln)) return GripType.Primary;
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.WallGripType", ex); }
                return GripType.Secondary;
            }

            public override void Reset(Entity entity)
            {
                s_currentGripModeId = 1;
            }
        }

        private enum DynOpeningGripKind
        {
            Center = 0,
            LeftArrow = 1,
            RightArrow = 2
        }

        private sealed class DynOpeningGripData : GripData
        {
            public readonly DynOpeningGripKind Kind;
            public readonly string OpeningId;
            public readonly string OpeningKind;
            public readonly Point3d CenterPt;
            public readonly double AngleRad;
            public readonly double WidthM;
            public readonly double UnitsPerM;
            public readonly Database DbRef;

            public DynOpeningGripData(DynOpeningGripKind kind, Point3d pt, Point3d centerPt, double angleRad, double widthM, double unitsPerM, string openingId, string openingKind, Database dbRef)
            {
                Kind = kind;
                GripPoint = pt;
                CenterPt = centerPt;
                AngleRad = angleRad;
                WidthM = widthM > 0.20 ? widthM : 0.90;
                UnitsPerM = unitsPerM > 1e-6 ? unitsPerM : 1.0;
                OpeningId = openingId ?? "";
                OpeningKind = openingKind ?? "door";
                DbRef = dbRef;
                GizmosEnabled = false;
                IsPerViewport = true;
            }

            public override bool WorldDraw(WorldDraw wd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, double dGripSize)
            {
                return false;
            }

            public override string GetTooltip()
            {
                string typeAr = (OpeningKind == "window") ? "شباك" : "باب";
                if (Kind == DynOpeningGripKind.Center)
                {
                    return string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} (عرض {1:0.00} م) — اسحب لتحريكه على الحائط | كليك يمين/قِف للتعديل أو العكس",
                        typeAr, WidthM);
                }
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "سهم تغيير عرض ال{0} ({1:0.00} م) — اسحب السهم أو قِف لاختيار مقاس جاهز",
                    typeAr, WidthM);
            }

            public override bool ViewportDraw(ViewportDraw vd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, int gripSizeInPixels)
            {
                if (s_isQuitting || vd == null)
                    return false;
                try
                {
                    Point3d p = imageGripPoint.HasValue ? imageGripPoint.Value : GripPoint;
                    Point2d pix = vd.Viewport.GetNumPixelsInUnitSquare(p);
                    double pxPerUnit = Math.Max(1e-6, (pix.X + pix.Y) * 0.5);
                    double unitSize = Math.Max(0.01, (gripSizeInPixels > 0 ? gripSizeInPixels : 5) / pxPerUnit);

                    if (Kind == DynOpeningGripKind.Center)
                    {
                        double r = unitSize * 1.15;
                        using (Point3dCollection centerBox = new Point3dCollection())
                        {
                            centerBox.Add(new Point3d(p.X - r, p.Y - r, p.Z));
                            centerBox.Add(new Point3d(p.X + r, p.Y - r, p.Z));
                            centerBox.Add(new Point3d(p.X + r, p.Y + r, p.Z));
                            centerBox.Add(new Point3d(p.X - r, p.Y + r, p.Z));
                            vd.SubEntityTraits.Color = (type == DrawType.HoverGrip || type == DrawType.HotGrip || type == DrawType.DragImageGrip) ? (short)2 : (short)3;
                            vd.SubEntityTraits.FillType = FillType.FillAlways;
                            vd.Geometry.Polygon(centerBox);
                        }
                        return true;
                    }

                    double dirSign = (Kind == DynOpeningGripKind.RightArrow) ? 1.0 : -1.0;
                    double ux = Math.Cos(AngleRad) * dirSign;
                    double uy = Math.Sin(AngleRad) * dirSign;
                    double nx = -uy;
                    double ny = ux;

                    double tipOut = unitSize * 2.1;
                    double baseBack = unitSize * 0.6;
                    double halfH = unitSize * 0.95;

                    using (Point3dCollection arrow = new Point3dCollection())
                    {
                        arrow.Add(new Point3d(p.X + ux * tipOut, p.Y + uy * tipOut, p.Z));
                        arrow.Add(new Point3d(p.X - ux * baseBack - nx * halfH, p.Y - uy * baseBack - ny * halfH, p.Z));
                        arrow.Add(new Point3d(p.X - ux * baseBack + nx * halfH, p.Y - uy * baseBack + ny * halfH, p.Z));
                        vd.SubEntityTraits.Color = (type == DrawType.HoverGrip || type == DrawType.HotGrip || type == DrawType.DragImageGrip) ? (short)2 : (short)4;
                        vd.SubEntityTraits.FillType = FillType.FillAlways;
                        vd.Geometry.Polygon(arrow);
                    }
                    if (type == DrawType.DragImageGrip && imageGripPoint.HasValue)
                    {
                        Vector3d uAxis = new Vector3d(Math.Cos(AngleRad), Math.Sin(AngleRad), 0.0);
                        double proj = (imageGripPoint.Value - GripPoint).DotProduct(uAxis);
                        double newW = Math.Max(0.45, Math.Min(6.00, WidthM + (proj / UnitsPerM) * dirSign * 2.0));
                        vd.SubEntityTraits.Color = 2;
                        vd.Geometry.Text(
                            CenterPt + new Vector3d(-uAxis.Y, uAxis.X, 0.0) * (0.28 * UnitsPerM),
                            Vector3d.ZAxis,
                            Vector3d.XAxis,
                            0.14 * UnitsPerM,
                            1.0,
                            0.0,
                            string.Format(CultureInfo.InvariantCulture, "W: {0:0.00} m", newW));
                    }
                    return true;
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArchUI.OpGripVDraw", ex);
                    return false;
                }
            }

            public override IEnumerable<Autodesk.AutoCAD.Runtime.IMenuItem> OnRightClick(GripDataCollection hotGrips, ObjectIdCollection entities)
            {
                Point3d pt = CenterPt;
                string opId = OpeningId;
                List<Autodesk.AutoCAD.Runtime.IMenuItem> items = new List<Autodesk.AutoCAD.Runtime.IMenuItem>();
                items.Add(new DynGripMenuItem("📏 تعديل العرض بالمتر...", delegate { SendGripActionCommand(pt, "_AIENGDYNOPWIDTH ", opId); }));
                items.Add(new DynGripMenuItem("📐 تعديل السماكة/العمق بالمتر...", delegate { SendGripActionCommand(pt, "_AIENGDYNOPTHICK ", opId); }));
                if (OpeningKind != "window")
                    items.Add(new DynGripMenuItem("🔄 عكس اتجاه الفتح (Flip)", delegate { SendGripActionCommand(pt, "_AIENGDYNFLIPOP ", opId); }));
                items.Add(new DynGripMenuItem("❌ حذف ال" + (OpeningKind == "window" ? "شباك" : "باب"), delegate { SendGripActionCommand(pt, "_AIENGDYNDELOP ", opId); }));
                return items;
            }

            public override void OnGripStatusChanged(ObjectId entityId, Status newStatus)
            {
                if (newStatus == Status.GripEnd || newStatus == Status.GripAbort)
                    ClearWallDragTransients();
                base.OnGripStatusChanged(entityId, newStatus);
            }
        }

        private sealed class DynOpeningGripOverrule : GripOverrule
        {
            public override void GetGripPoints(
                Entity entity,
                GripDataCollection grips,
                double curViewUnitSize,
                int gripSize,
                Vector3d curViewDir,
                GetGripPointsFlags bitFlags)
            {
                BlockReference br = entity as BlockReference;
                string opId, opKind;
                double widthM;
                if (br == null || grips == null || !TryParseDynOpeningPayload(br, out opId, out opKind, out widthM))
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                    return;
                }

                double unitsPerM = ResolveUnitsPerM(br.Database);
                double effW = widthM * Math.Max(0.2, Math.Abs(br.ScaleFactors.X));
                double halfU = effW * 0.5 * unitsPerM;
                Vector3d u = new Vector3d(Math.Cos(br.Rotation), Math.Sin(br.Rotation), 0.0);
                Point3d center = br.Position;

                List<GripData> retained = new List<GripData>(3);
                DynOpeningGripData gCenter = new DynOpeningGripData(DynOpeningGripKind.Center, center, center, br.Rotation, effW, unitsPerM, opId, opKind, br.Database);
                DynOpeningGripData gLeft = new DynOpeningGripData(DynOpeningGripKind.LeftArrow, center - u * halfU, center, br.Rotation, effW, unitsPerM, opId, opKind, br.Database);
                DynOpeningGripData gRight = new DynOpeningGripData(DynOpeningGripKind.RightArrow, center + u * halfU, center, br.Rotation, effW, unitsPerM, opId, opKind, br.Database);
                grips.Add(gCenter);
                grips.Add(gLeft);
                grips.Add(gRight);
                retained.Add(gCenter);
                retained.Add(gLeft);
                retained.Add(gRight);
                lock (s_dynLock)
                {
                    s_retainedOpeningGrips[br.UnmanagedObject] = retained;
                }
            }

            public override void MoveGripPointsAt(
                Entity entity,
                GripDataCollection grips,
                Vector3d offset,
                MoveGripPointsFlags bitFlags)
            {
                BlockReference br = entity as BlockReference;
                string opId, opKind;
                double widthM;
                if (br == null || grips == null || grips.Count == 0 || !TryParseDynOpeningPayload(br, out opId, out opKind, out widthM))
                {
                    base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                    return;
                }

                double unitsPerM = ResolveUnitsPerM(br.Database);
                double origW = widthM * unitsPerM;
                Vector3d u = new Vector3d(Math.Cos(br.Rotation), Math.Sin(br.Rotation), 0.0);
                double alongProj = offset.X * u.X + offset.Y * u.Y;

                DynOpeningGripData ogd = grips[0] as DynOpeningGripData;
                DynOpeningGripKind kind = ogd != null ? ogd.Kind : DynOpeningGripKind.Center;
                if (ogd == null)
                {
                    double dC = grips[0].GripPoint.DistanceTo(br.Position);
                    if (dC > 0.05 * unitsPerM)
                    {
                        double sign = ((grips[0].GripPoint - br.Position).DotProduct(u)) >= 0.0 ? 1.0 : -1.0;
                        kind = sign >= 0.0 ? DynOpeningGripKind.RightArrow : DynOpeningGripKind.LeftArrow;
                    }
                }

                if (kind == DynOpeningGripKind.Center)
                {
                    br.Position = br.Position + offset;
                    return;
                }

                double dirSign = (kind == DynOpeningGripKind.RightArrow) ? 1.0 : -1.0;
                double deltaW = alongProj * dirSign * 2.0;
                double newWidthU = Math.Max(0.45 * unitsPerM, Math.Min(6.00 * unitsPerM, origW + deltaW));
                double scaleX = Math.Max(0.25, newWidthU / Math.Max(1e-4, origW));
                br.ScaleFactors = new Scale3d(scaleX, 1.0, 1.0);
            }

            public override void OnGripStatusChanged(Entity entity, GripStatus newStatus)
            {
                if (newStatus == GripStatus.GripsDone || newStatus == GripStatus.GripsToBeDeleted)
                {
                    ClearWallDragTransients();
                    if (newStatus == GripStatus.GripsToBeDeleted && entity != null)
                    {
                        lock (s_dynLock) { s_retainedOpeningGrips.Remove(entity.UnmanagedObject); }
                    }
                }
                base.OnGripStatusChanged(entity, newStatus);
            }
        }

        private sealed class DynOpeningMultiModesGripPE : MultiModesGripPE
        {
            private static GripMode MakeMode(uint id, string label, string tip, GripMode.ActionType action, string cmd)
            {
                GripMode gm = new GripMode();
                gm.ModeId = id;
                gm.DisplayString = label;
                gm.ToolTip = tip;
                gm.Action = action;
                gm.CommandString = cmd;
                gm.Cursor = GripMode.CursorType.CursorCrosshairLine;
                return gm;
            }

            public override bool GetGripModes(Entity entity, GripData grip, GripModeCollection modes, ref uint curMode)
            {
                try
                {
                    BlockReference br = entity as BlockReference;
                    string opId, opKind;
                    double widthM;
                    if (s_isQuitting || br == null || br.IsErased || br.Database == null || modes == null || !TryParseDynOpeningPayload(br, out opId, out opKind, out widthM))
                        return false;

                    modes.Clear();
                    modes.Add(MakeMode(1, "تحريك / شد العرض بالماوس", "اسحب المركز للتحريك على الحائط أو السهم لضبط العرض", GripMode.ActionType.DragOn, ""));
                    modes.Add(MakeMode(2, "📏 إدخال العرض بالمتر...", "غيّر عرض الباب أو الشباك بقيمة دقيقة", GripMode.ActionType.Command, "_AIENGDYNOPWIDTH "));
                    modes.Add(MakeMode(3, "📐 إدخال السماكة/العمق بالمتر...", "غيّر سماكة/عمق إطار الباب أو الشباك", GripMode.ActionType.Command, "_AIENGDYNOPTHICK "));
                    if (opKind != "window")
                        modes.Add(MakeMode(4, "🔄 عكس اتجاه الفتح (Flip)", "اقلب اتجاه فتح ضلفة الباب", GripMode.ActionType.Command, "_AIENGDYNFLIPOP "));
                    modes.Add(MakeMode(5, "❌ حذف من الحائط", "احذف الباب أو الشباك وأغلق الجدار تلقائياً", GripMode.ActionType.Command, "_AIENGDYNDELOP "));
                    curMode = 1;
                    return true;
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArchUI.OpGetModes", ex);
                    return false;
                }
            }

            public override uint CurrentModeId(Entity entity, GripData grip)
            {
                try
                {
                    string id, kind;
                    double w;
                    BlockReference br = entity as BlockReference;
                    if (s_isQuitting || br == null || br.IsErased || !TryParseDynOpeningPayload(br, out id, out kind, out w)) return 0;
                    return s_currentOpeningModeId;
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.OpCurModeId", ex); return 0; }
            }

            public override GripMode CurrentMode(Entity entity, GripData grip)
            {
                try
                {
                    BlockReference br = entity as BlockReference;
                    string opId, opKind;
                    double w;
                    if (s_isQuitting || br == null || br.IsErased || br.Database == null || !TryParseDynOpeningPayload(br, out opId, out opKind, out w))
                        return null;
                    return MakeMode(1, "تحريك / شد العرض بالماوس", "اسحب المركز للتحريك على الحائط أو السهم لضبط العرض", GripMode.ActionType.DragOn, "");
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.OpCurMode", ex); return null; }
            }

            public override bool SetCurrentMode(Entity entity, GripData grip, uint modeId)
            {
                try
                {
                    BlockReference br = entity as BlockReference;
                    string opId, opKind;
                    double w;
                    if (s_isQuitting || br == null || br.IsErased || !TryParseDynOpeningPayload(br, out opId, out opKind, out w)) return false;
                    s_currentOpeningModeId = modeId;
                    if (modeId >= 2)
                        SetPendingGripTarget(br.Position, opId);
                    return true;
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.OpSetMode", ex); return false; }
            }

            public override GripType GetGripType(Entity entity, GripData grip)
            {
                try
                {
                    string id, kind;
                    double w;
                    BlockReference br = entity as BlockReference;
                    if (br != null && !br.IsErased && TryParseDynOpeningPayload(br, out id, out kind, out w))
                        return GripType.Primary;
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.OpGripType", ex); }
                return GripType.Secondary;
            }

            public override void Reset(Entity entity)
            {
                s_currentOpeningModeId = 1;
            }
        }

        private static bool TryParseDynRoomLabelPayload(MText mt, out string roomId, out double oxM, out double oyM)
        {
            roomId = "";
            oxM = 0.0;
            oyM = 0.0;
            if (mt == null) return false;
            try
            {
                using (ResultBuffer rb = mt.GetXDataForApplication(CadToolExecutor.DynRoomRegApp))
                {
                    if (rb == null) return false;
                    string raw = "";
                    TypedValue[] vals = rb.AsArray();
                    for (int i = 0; i < vals.Length; i++)
                    {
                        if (vals[i].TypeCode == (int)DxfCode.ExtendedDataAsciiString && vals[i].Value != null)
                        {
                            raw = vals[i].Value.ToString();
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(raw) || !raw.StartsWith("LBL|", StringComparison.Ordinal))
                        return false;
                    string[] parts = raw.Split('|');
                    if (parts.Length < 4) return false;
                    roomId = parts[1];
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out oxM);
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out oyM);
                    return !string.IsNullOrEmpty(roomId);
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("DynArchUI.ParseLblXData", ex);
                return false;
            }
        }

        private sealed class DynRoomLabelGripData : GripData
        {
            public readonly string RoomId;
            public readonly double UnitsPerM;
            public readonly Database DbRef;

            public DynRoomLabelGripData(Point3d pt, string roomId, double unitsPerM, Database dbRef)
            {
                GripPoint = pt;
                RoomId = roomId ?? "";
                UnitsPerM = unitsPerM > 1e-6 ? unitsPerM : 1.0;
                DbRef = dbRef;
                GizmosEnabled = false;
                IsPerViewport = true;
            }

            public override bool WorldDraw(WorldDraw wd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, double dGripSize)
            {
                return false;
            }

            public override string GetTooltip()
            {
                return "نقل الغرفة بالكامل — اسحب لتحريك الغرفة وتسييح جدرانها مع الغرف المجاورة | كليك يمين لخيارات الغرفة";
            }

            public override bool ViewportDraw(ViewportDraw vd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, int gripSizeInPixels)
            {
                if (s_isQuitting || vd == null) return false;
                try
                {
                    Point3d center = imageGripPoint.HasValue ? imageGripPoint.Value : GripPoint;
                    Point2d pix = vd.Viewport.GetNumPixelsInUnitSquare(center);
                    double pxPerUnit = Math.Max(1e-6, (pix.X + pix.Y) * 0.5);
                    double r = Math.Max(0.01, (gripSizeInPixels > 0 ? gripSizeInPixels : 5) / pxPerUnit) * 1.4;

                    short col = (type == DrawType.HoverGrip || type == DrawType.HotGrip || type == DrawType.DragImageGrip) ? (short)3 : (short)4;
                    using (Point3dCollection diamond = new Point3dCollection())
                    {
                        diamond.Add(new Point3d(center.X, center.Y + r, center.Z));
                        diamond.Add(new Point3d(center.X + r, center.Y, center.Z));
                        diamond.Add(new Point3d(center.X, center.Y - r, center.Z));
                        diamond.Add(new Point3d(center.X - r, center.Y, center.Z));
                        vd.SubEntityTraits.Color = col;
                        vd.SubEntityTraits.FillType = FillType.FillAlways;
                        vd.Geometry.Polygon(diamond);
                    }

                    if (type == DrawType.DragImageGrip && imageGripPoint.HasValue)
                    {
                        Database db = DbRef;
                        if ((db == null || db.IsDisposed) && AcadApp.DocumentManager != null && AcadApp.DocumentManager.MdiActiveDocument != null)
                            db = AcadApp.DocumentManager.MdiActiveDocument.Database;
                        CadToolExecutor.DynArchState st = (db != null && !db.IsDisposed) ? CadToolExecutor.GetCachedDynArchStateIfPresent(db) : null;
                        if (st != null && st.Active)
                        {
                            CadToolExecutor.DynRoomRecord rm = null;
                            int rIdx = -1;
                            for (int i = 0; i < st.Rooms.Count; i++)
                            {
                                if (string.Equals(st.Rooms[i].RoomId, RoomId, StringComparison.OrdinalIgnoreCase))
                                {
                                    rm = st.Rooms[i];
                                    rIdx = i;
                                    break;
                                }
                            }
                            if (rm != null && rm.Vertices.Count >= 3)
                            {
                                double dxM = (imageGripPoint.Value.X - GripPoint.X) / UnitsPerM;
                                double dyM = (imageGripPoint.Value.Y - GripPoint.Y) / UnitsPerM;
                                bool snapped = false;
                                HashSet<int> excl = new HashSet<int> { rIdx };
                                for (int ei = 0; ei < rm.Vertices.Count && !snapped; ei++)
                                {
                                    CadToolExecutor.DynVertex2d a = rm.Vertices[ei];
                                    CadToolExecutor.DynVertex2d b = rm.Vertices[(ei + 1) % rm.Vertices.Count];
                                    double ux, uy, nx, ny, sl;
                                    bool isH, isV;
                                    CadToolExecutor.ComputeWallEdgeUnitNormalM(rm, ei, out ux, out uy, out nx, out ny, out sl, out isH, out isV);
                                    if (isH)
                                    {
                                        double sy; string sn;
                                        if (CadToolExecutor.FindWallMagneticSnapCoordinateM(st, excl, true, ((a.Y + b.Y) * 0.5) + dyM, Math.Min(a.X, b.X) + dxM, Math.Max(a.X, b.X) + dxM, 0.22, out sy, out sn))
                                        {
                                            dyM += (sy - (((a.Y + b.Y) * 0.5) + dyM));
                                            snapped = true;
                                        }
                                    }
                                    else if (isV)
                                    {
                                        double sx; string sn;
                                        if (CadToolExecutor.FindWallMagneticSnapCoordinateM(st, excl, false, ((a.X + b.X) * 0.5) + dxM, Math.Min(a.Y, b.Y) + dyM, Math.Max(a.Y, b.Y) + dyM, 0.22, out sx, out sn))
                                        {
                                            dxM += (sx - (((a.X + b.X) * 0.5) + dxM));
                                            snapped = true;
                                        }
                                    }
                                }

                                vd.SubEntityTraits.Color = snapped ? (short)3 : (short)4;
                                int n = rm.Vertices.Count;
                                for (int i = 0; i < n; i++)
                                {
                                    CadToolExecutor.DynVertex2d a = rm.Vertices[i];
                                    CadToolExecutor.DynVertex2d b = rm.Vertices[(i + 1) % n];
                                    vd.Geometry.WorldLine(
                                        new Point3d((a.X + dxM) * UnitsPerM, (a.Y + dyM) * UnitsPerM, 0.0),
                                        new Point3d((b.X + dxM) * UnitsPerM, (b.Y + dyM) * UnitsPerM, 0.0));
                                }
                                if (snapped)
                                {
                                    vd.Geometry.Text(center + new Vector3d(0.2 * UnitsPerM, 0.2 * UnitsPerM, 0.0), Vector3d.ZAxis, Vector3d.XAxis, 0.14 * UnitsPerM, 1.0, 0.0, "ALIGNED SNAP OK");
                                }
                            }
                        }
                    }
                    return true;
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArchUI.RoomLblVDraw", ex);
                    return false;
                }
            }

            public override IEnumerable<Autodesk.AutoCAD.Runtime.IMenuItem> OnRightClick(GripDataCollection hotGrips, ObjectIdCollection entities)
            {
                Point3d pt = GripPoint;
                List<Autodesk.AutoCAD.Runtime.IMenuItem> items = new List<Autodesk.AutoCAD.Runtime.IMenuItem>();
                items.Add(new DynGripMenuItem("🧱 تحريك الغرفة وتسييح الجدران", delegate { SendGripActionCommand(pt, "_AIENGDYNMOVE "); }));
                items.Add(new DynGripMenuItem("🔄 تدوير الغرفة 90°", delegate { SendGripActionCommand(pt, "_AIENGDYNROTATE "); }));
                items.Add(new DynGripMenuItem("📏 تغيير سمك الجدار...", delegate { SendGripActionCommand(pt, "_AIENGDYNTHICK "); }));
                items.Add(new DynGripMenuItem("🪟 إضافة شباك للغرفة", delegate { SendGripActionCommand(pt, "_AIENGDYNWIN "); }));
                items.Add(new DynGripMenuItem("🚪 إضافة باب للغرفة", delegate { SendGripActionCommand(pt, "_AIENGDYNDOOR "); }));
                return items;
            }
        }

        private sealed class DynRoomLabelGripOverrule : GripOverrule
        {
            public override void GetGripPoints(
                Entity entity,
                GripDataCollection grips,
                double curViewUnitSize,
                int gripSize,
                Vector3d curViewDir,
                GetGripPointsFlags bitFlags)
            {
                MText mt = entity as MText;
                string roomId;
                double ox, oy;
                if (mt == null || grips == null || !TryParseDynRoomLabelPayload(mt, out roomId, out ox, out oy))
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                    return;
                }
                double unitsPerM = ResolveUnitsPerM(mt.Database);
                DynRoomLabelGripData lg = new DynRoomLabelGripData(mt.Location, roomId, unitsPerM, mt.Database);
                grips.Add(lg);
                lock (s_dynLock)
                {
                    s_retainedLabelGrips[mt.UnmanagedObject] = new List<GripData>(1) { lg };
                }
            }

            public override void MoveGripPointsAt(
                Entity entity,
                GripDataCollection grips,
                Vector3d offset,
                MoveGripPointsFlags bitFlags)
            {
                MText mt = entity as MText;
                string roomId;
                double ox, oy;
                if (mt == null || grips == null || !TryParseDynRoomLabelPayload(mt, out roomId, out ox, out oy))
                {
                    base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                    return;
                }
                mt.Location = mt.Location + offset;
            }

            public override void OnGripStatusChanged(Entity entity, GripStatus newStatus)
            {
                if (newStatus == GripStatus.GripsToBeDeleted && entity != null)
                {
                    lock (s_dynLock) { s_retainedLabelGrips.Remove(entity.UnmanagedObject); }
                }
                base.OnGripStatusChanged(entity, newStatus);
            }
        }

        internal static void EnsureDynamicArchReactor(Document doc)
        {
            if (doc == null || doc.Database == null) return;
            CadToolExecutor.EnsureDocDestroyedHook();
            IntPtr key = doc.Database.UnmanagedObject;
            lock (s_dynLock)
            {
                if (s_dynHookedDbs.Contains(key)) return;
                s_dynHookedDbs.Add(key);
            }
            doc.Database.ObjectModified += OnDynObjectModified;
            doc.Database.ObjectErased += OnDynObjectErased;
            doc.CommandEnded += OnDynCommandEnded;
        }

        internal static void DisableDynamicArchReactor(Document doc)
        {
            OnDocumentDestroyed(doc);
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
                    doc.Database.ObjectModified -= OnDynObjectModified;
                    doc.Database.ObjectErased -= OnDynObjectErased;
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.UnsubscribeDb", ex); }
            try
            {
                doc.CommandEnded -= OnDynCommandEnded;
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.UnsubscribeCmd", ex); }

            if (key != IntPtr.Zero)
            {
                lock (s_dynLock)
                {
                    s_dynHookedDbs.Remove(key);
                    s_dynDirtyDbs.Remove(key);
                    s_lastSyncTicksByDb.Remove(key);
                }
            }
        }

        private static bool HasDynamicArchXData(Entity ent)
        {
            if (ent == null) return false;
            using (ResultBuffer rbRoom = ent.GetXDataForApplication(CadToolExecutor.DynRoomRegApp))
            {
                if (rbRoom != null) return true;
            }
            using (ResultBuffer rbOp = ent.GetXDataForApplication(CadToolExecutor.DynOpeningRegApp))
            {
                if (rbOp != null) return true;
            }
            using (ResultBuffer rbCol = ent.GetXDataForApplication(CadToolExecutor.DynColRegApp))
            {
                if (rbCol != null) return true;
            }
            using (ResultBuffer rbWall = ent.GetXDataForApplication(CadToolExecutor.DynWallRegApp))
            {
                if (rbWall != null) return true;
            }
            return false;
        }

        private static void MarkEntityDatabaseDirty(DBObject dbObj)
        {
            if (s_dynSyncInProgress || s_isQuitting || dbObj == null) return;
            lock (s_dynLock)
            {
                if (s_dynSuppressDepth > 0) return;
            }
            try
            {
                Entity ent = dbObj as Entity;
                if (ent == null || ent.IsDisposed || ent.Database == null || ent.Database.IsDisposed) return;
                if (!ent.IsErased)
                {
                    string lyr = ent.Layer ?? "";
                    if (!lyr.StartsWith("A-", StringComparison.OrdinalIgnoreCase) &&
                        !lyr.StartsWith("_AI_DYN", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(lyr, "0", StringComparison.OrdinalIgnoreCase))
                        return;
                }
                if (!HasDynamicArchXData(ent)) return;
                lock (s_dynLock)
                {
                    if (s_dynSuppressDepth > 0) return;
                    s_dynDirtyDbs.Add(ent.Database.UnmanagedObject);
                }
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.MarkDirty", ex); }
        }

        private static void OnDynObjectModified(object sender, ObjectEventArgs e)
        {
            if (e == null || e.DBObject == null || e.DBObject.IsErased) return;
            MarkEntityDatabaseDirty(e.DBObject);
        }

        private static void OnDynObjectErased(object sender, ObjectErasedEventArgs e)
        {
            if (e == null || e.DBObject == null) return;
            MarkEntityDatabaseDirty(e.DBObject);
        }

        private static void OnDynCommandEnded(object sender, CommandEventArgs e)
        {
            if (s_dynSyncInProgress || s_isQuitting) return;
            Document doc = sender as Document ?? AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null || doc.Database.IsDisposed) return;
            IntPtr key = doc.Database.UnmanagedObject;
            string cmdName = (e != null && e.GlobalCommandName != null)
                ? e.GlobalCommandName.Trim().ToUpperInvariant()
                : "";
            if (cmdName == "QUIT" || cmdName == "CLOSE" || cmdName == "EXIT" || cmdName == "QSAVE" || cmdName == "SAVE" || cmdName == "SAVEAS")
            {
                lock (s_dynLock) { s_dynDirtyDbs.Remove(key); }
                return;
            }
            if (cmdName == "U" || cmdName == "UNDO" || cmdName == "MREDO" || cmdName == "REDO")
            {
                lock (s_dynLock) { s_dynDirtyDbs.Remove(key); }
                CadToolExecutor.InvalidateDynArchStateCache(doc.Database);
                return;
            }
            lock (s_dynLock)
            {
                if (s_dynSuppressDepth > 0)
                {
                    s_dynDirtyDbs.Remove(key);
                    return;
                }
                if (!s_dynDirtyDbs.Contains(key))
                    return;
                s_dynDirtyDbs.Remove(key);
                s_lastSyncTicksByDb[key] = DateTime.UtcNow.Ticks;
                s_pendingIdleSyncDbs.Add(key);
                if (!s_idleSyncHooked)
                {
                    AcadApp.Idle += OnDynArchIdleSync;
                    s_idleSyncHooked = true;
                }
            }
        }

        private static void OnDynArchIdleSync(object sender, EventArgs e)
        {
            List<IntPtr> keys;
            lock (s_dynLock)
            {
                if (s_idleSyncHooked)
                {
                    AcadApp.Idle -= OnDynArchIdleSync;
                    s_idleSyncHooked = false;
                }
                if (s_pendingIdleSyncDbs.Count == 0) return;
                keys = new List<IntPtr>(s_pendingIdleSyncDbs);
                s_pendingIdleSyncDbs.Clear();
            }

            if (s_isQuitting || s_dynSyncInProgress) return;
            DocumentCollection dm = AcadApp.DocumentManager;
            if (dm == null) return;

            List<IntPtr> deferAgain = new List<IntPtr>();
            for (int ki = 0; ki < keys.Count; ki++)
            {
                IntPtr dbPtr = keys[ki];
                Document target = null;
                foreach (Document d in dm)
                {
                    try
                    {
                        if (d != null && !d.IsDisposed && d.Database != null && !d.Database.IsDisposed && d.Database.UnmanagedObject == dbPtr)
                        {
                            target = d;
                            break;
                        }
                    }
                    catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.IdleFindDoc", ex); }
                }
                if (target == null) continue;
                try
                {
                    if (!string.IsNullOrEmpty(target.CommandInProgress))
                    {
                        deferAgain.Add(dbPtr);
                        continue;
                    }
                    try { target.Editor.SetImpliedSelection(new ObjectId[0]); }
                    catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.IdleClrSel", ex); }

                    s_dynSyncInProgress = true;
                    using (target.LockDocument())
                    {
                        CadToolExecutor.SynchronizeDynamicArchitecture(target);
                    }
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArchUI.IdleSync", ex);
                }
                finally
                {
                    s_dynSyncInProgress = false;
                }
            }

            if (deferAgain.Count > 0 && !s_isQuitting)
            {
                lock (s_dynLock)
                {
                    for (int di = 0; di < deferAgain.Count; di++) s_pendingIdleSyncDbs.Add(deferAgain[di]);
                    if (!s_idleSyncHooked)
                    {
                        AcadApp.Idle += OnDynArchIdleSync;
                        s_idleSyncHooked = true;
                    }
                }
            }
        }

        private static double GetUnitsPerMeterFromDb(Database db)
        {
            if (db == null) return 1.0;
            try
            {
                return CadToolExecutor.GetDynWallUnitsPerM(db);
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.GetUnits", ex); }
            return 1.0;
        }

        // ==================== DrawJig Helpers ====================

        private static void DrawJigDimLabel(WorldDraw draw, Point3d a, Point3d b, Vector3d outDir, string label, double unitsPerM, short colorIdx)
        {
            if (draw == null) return;
            Vector3d seg = b - a;
            double len = seg.Length;
            if (len < 1e-5) return;
            Vector3d dir = seg / len;
            if (dir.X < -1e-4 || (Math.Abs(dir.X) <= 1e-4 && dir.Y < 0.0)) dir = -dir;
            double offU = 0.30 * unitsPerM;
            double tickU = 0.05 * unitsPerM;
            Point3d p1 = a + outDir * offU;
            Point3d p2 = b + outDir * offU;

            draw.SubEntityTraits.Color = colorIdx;
            draw.Geometry.WorldLine(p1, p2);
            draw.Geometry.WorldLine(a + outDir * (0.08 * unitsPerM), p1 + outDir * tickU);
            draw.Geometry.WorldLine(b + outDir * (0.08 * unitsPerM), p2 + outDir * tickU);

            Point3d mid = new Point3d((p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5, 0.0) + outDir * (0.12 * unitsPerM);
            draw.Geometry.Text(mid, Vector3d.ZAxis, dir, 0.12 * unitsPerM, 1.0, 0.0, label);
        }

        private sealed class WallDragJig : DrawJig
        {
            private readonly CadToolExecutor.DynArchState _state;
            private readonly int _roomIdx;
            private readonly int _edgeIdx;
            private readonly List<int[]> _edges;
            private readonly HashSet<int> _excludedRooms;
            private readonly double _unitsPerM;
            private readonly double _nx;
            private readonly double _ny;
            private readonly bool _isHoriz;
            private readonly bool _isVert;
            private readonly Point3d _anchorPt;
            private Point3d _curPt;
            public double FinalDxM { get; private set; }
            public double FinalDyM { get; private set; }
            public bool IsSnapped { get; private set; }
            public string SnappedRoomName { get; private set; }

            public WallDragJig(
                CadToolExecutor.DynArchState state,
                int roomIdx,
                int edgeIdx,
                List<int[]> edges,
                double unitsPerM,
                Point3d anchorPt)
            {
                _state = state;
                _roomIdx = roomIdx;
                _edgeIdx = edgeIdx;
                _edges = edges;
                _unitsPerM = unitsPerM;
                _anchorPt = anchorPt;
                _curPt = anchorPt;
                _excludedRooms = new HashSet<int>();
                for (int i = 0; i < edges.Count; i++) _excludedRooms.Add(edges[i][0]);

                double ux, uy, segLen;
                CadToolExecutor.ComputeWallEdgeUnitNormalM(
                    state.Rooms[roomIdx], edgeIdx,
                    out ux, out uy, out _nx, out _ny, out segLen, out _isHoriz, out _isVert);
                SnappedRoomName = "";
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions jpo = new JigPromptPointOptions("\nاسحب الحائط بالماوس (أو اكتب المسافة بالمتر واضغط Enter): ");
                jpo.BasePoint = _anchorPt;
                jpo.UseBasePoint = true;
                jpo.UserInputControls =
                    UserInputControls.Accept3dCoordinates |
                    UserInputControls.NullResponseAccepted |
                    UserInputControls.GovernedByOrthoMode;

                PromptPointResult ppr = prompts.AcquirePoint(jpo);
                if (ppr.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                if (ppr.Value.DistanceTo(_curPt) < 1e-5) return SamplerStatus.NoChange;

                _curPt = ppr.Value;
                double rawDxM = (_curPt.X - _anchorPt.X) / _unitsPerM;
                double rawDyM = (_curPt.Y - _anchorPt.Y) / _unitsPerM;

                // Strictly lock movement perpendicular to wall along X or Y axis
                double dxM = 0.0, dyM = 0.0;
                if (_isHoriz) { dyM = rawDyM; }
                else if (_isVert) { dxM = rawDxM; }
                else
                {
                    double proj = rawDxM * _nx + rawDyM * _ny;
                    dxM = _nx * proj;
                    dyM = _ny * proj;
                }

                IsSnapped = false;
                SnappedRoomName = "";
                CadToolExecutor.DynRoomRecord rm = _state.Rooms[_roomIdx];
                CadToolExecutor.DynVertex2d pa = rm.Vertices[_edgeIdx];
                CadToolExecutor.DynVertex2d pb = rm.Vertices[(_edgeIdx + 1) % rm.Vertices.Count];
                if (_isHoriz)
                {
                    double candY = ((pa.Y + pb.Y) * 0.5) + dyM;
                    double snapY;
                    string snapNm;
                    if (CadToolExecutor.FindWallMagneticSnapCoordinateM(_state, _excludedRooms, true, candY, Math.Min(pa.X, pb.X), Math.Max(pa.X, pb.X), 0.18, out snapY, out snapNm))
                    {
                        dyM += (snapY - candY);
                        IsSnapped = true;
                        SnappedRoomName = snapNm;
                    }
                }
                else if (_isVert)
                {
                    double candX = ((pa.X + pb.X) * 0.5) + dxM;
                    double snapX;
                    string snapNm;
                    if (CadToolExecutor.FindWallMagneticSnapCoordinateM(_state, _excludedRooms, false, candX, Math.Min(pa.Y, pb.Y), Math.Max(pa.Y, pb.Y), 0.18, out snapX, out snapNm))
                    {
                        dxM += (snapX - candX);
                        IsSnapped = true;
                        SnappedRoomName = snapNm;
                    }
                }

                FinalDxM = dxM;
                FinalDyM = dyM;
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                if (draw == null) return false;
                CadToolExecutor.DynRoomRecord rm = _state.Rooms[_roomIdx];
                int n = rm.Vertices.Count;
                int v0 = _edgeIdx;
                int v1 = (v0 + 1) % n;
                int vPrev = (v0 - 1 + n) % n;
                int vNext = (v1 + 1) % n;

                double halfT = (CadToolExecutor.GetRoomEdgeThicknessM(_state, rm, _edgeIdx) * 0.5) * _unitsPerM;
                Point3d p0 = new Point3d((rm.Vertices[v0].X + FinalDxM) * _unitsPerM, (rm.Vertices[v0].Y + FinalDyM) * _unitsPerM, 0.0);
                Point3d p1 = new Point3d((rm.Vertices[v1].X + FinalDxM) * _unitsPerM, (rm.Vertices[v1].Y + FinalDyM) * _unitsPerM, 0.0);
                Point3d pPrev = new Point3d(rm.Vertices[vPrev].X * _unitsPerM, rm.Vertices[vPrev].Y * _unitsPerM, 0.0);
                Point3d pNext = new Point3d(rm.Vertices[vNext].X * _unitsPerM, rm.Vertices[vNext].Y * _unitsPerM, 0.0);

                Vector3d nVec = new Vector3d(_nx, _ny, 0.0);
                short previewCol = IsSnapped ? (short)3 : (short)4;
                draw.SubEntityTraits.Color = previewCol;

                // Clean 2-line preview of the moving wall + connecting return guides
                draw.Geometry.WorldLine(p0 + nVec * halfT, p1 + nVec * halfT);
                draw.Geometry.WorldLine(p0 - nVec * halfT, p1 - nVec * halfT);
                draw.Geometry.WorldLine(pPrev, p0);
                draw.Geometry.WorldLine(p1, pNext);

                // Minimal dimensions on BOTH connected edges in the direction of movement
                double prevLenM = pPrev.DistanceTo(p0) / _unitsPerM;
                double nextLenM = p1.DistanceTo(pNext) / _unitsPerM;
                Vector3d pPrevDir = p0 - pPrev;
                Vector3d pPrevN = pPrevDir.Length > 1e-4 ? new Vector3d(-pPrevDir.Y, pPrevDir.X, 0.0).GetNormal() : nVec;
                Vector3d pNextDir = pNext - p1;
                Vector3d pNextN = pNextDir.Length > 1e-4 ? new Vector3d(-pNextDir.Y, pNextDir.X, 0.0).GetNormal() : nVec;

                string snapSuffix = IsSnapped ? " [تسييح الجدارين ✓]" : "";
                DrawJigDimLabel(draw, pPrev, p0, pPrevN, string.Format(CultureInfo.InvariantCulture, "{0:0.00} m{1}", prevLenM, snapSuffix), _unitsPerM, 2);
                DrawJigDimLabel(draw, p1, pNext, pNextN, string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", nextLenM), _unitsPerM, 2);
                return true;
            }
        }

        private sealed class WallStepSplitJig : DrawJig
        {
            private readonly CadToolExecutor.DynRoomRecord _rm;
            private readonly int _edgeIdx;
            private readonly double _splitFrac;
            private readonly bool _moveSecond;
            private readonly double _unitsPerM;
            private readonly double _nx;
            private readonly double _ny;
            private readonly bool _isHoriz;
            private readonly bool _isVert;
            private readonly Point3d _splitPt;
            private Point3d _curPt;
            public double StepDxM { get; private set; }
            public double StepDyM { get; private set; }

            public WallStepSplitJig(CadToolExecutor.DynRoomRecord rm, int edgeIdx, double splitFrac, bool moveSecond, double unitsPerM)
            {
                _rm = rm;
                _edgeIdx = edgeIdx;
                _splitFrac = Math.Max(0.12, Math.Min(0.88, splitFrac));
                _moveSecond = moveSecond;
                _unitsPerM = unitsPerM;
                double ux, uy, segLen;
                CadToolExecutor.ComputeWallEdgeUnitNormalM(rm, edgeIdx, out ux, out uy, out _nx, out _ny, out segLen, out _isHoriz, out _isVert);
                CadToolExecutor.DynVertex2d a = rm.Vertices[edgeIdx];
                CadToolExecutor.DynVertex2d b = rm.Vertices[(edgeIdx + 1) % rm.Vertices.Count];
                _splitPt = new Point3d((a.X + (b.X - a.X) * _splitFrac) * unitsPerM, (a.Y + (b.Y - a.Y) * _splitFrac) * unitsPerM, 0.0);
                _curPt = _splitPt;
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions jpo = new JigPromptPointOptions("\nاسحب نصف الحائط للداخل أو الخارج لعمل كسر حرف L (أو اكتب المسافة بالمتر): ");
                jpo.BasePoint = _splitPt;
                jpo.UseBasePoint = true;
                jpo.UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted;
                PromptPointResult ppr = prompts.AcquirePoint(jpo);
                if (ppr.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                if (ppr.Value.DistanceTo(_curPt) < 1e-5) return SamplerStatus.NoChange;
                _curPt = ppr.Value;

                double dx = (_curPt.X - _splitPt.X) / _unitsPerM;
                double dy = (_curPt.Y - _splitPt.Y) / _unitsPerM;
                if (_isHoriz) { StepDxM = 0.0; StepDyM = dy; }
                else if (_isVert) { StepDxM = dx; StepDyM = 0.0; }
                else
                {
                    double proj = dx * _nx + dy * _ny;
                    StepDxM = _nx * proj;
                    StepDyM = _ny * proj;
                }
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                if (draw == null) return false;
                CadToolExecutor.DynVertex2d a = _rm.Vertices[_edgeIdx];
                CadToolExecutor.DynVertex2d b = _rm.Vertices[(_edgeIdx + 1) % _rm.Vertices.Count];
                Point3d pa = new Point3d(a.X * _unitsPerM, a.Y * _unitsPerM, 0.0);
                Point3d pb = new Point3d(b.X * _unitsPerM, b.Y * _unitsPerM, 0.0);
                Vector3d delta = new Vector3d(StepDxM * _unitsPerM, StepDyM * _unitsPerM, 0.0);
                Point3d pShiftedSplit = _splitPt + delta;

                draw.SubEntityTraits.Color = 4;
                if (_moveSecond)
                {
                    Point3d pbMoved = pb + delta;
                    draw.Geometry.WorldLine(pa, _splitPt);
                    draw.Geometry.WorldLine(_splitPt, pShiftedSplit);
                    draw.Geometry.WorldLine(pShiftedSplit, pbMoved);
                    double stepLen = delta.Length / _unitsPerM;
                    double halfLen = pShiftedSplit.DistanceTo(pbMoved) / _unitsPerM;
                    DrawJigDimLabel(draw, pShiftedSplit, pbMoved, new Vector3d(_nx, _ny, 0.0),
                        string.Format(CultureInfo.InvariantCulture, "L: {0:0.00}m | عمق: {1:0.00}m", halfLen, stepLen), _unitsPerM, 4);
                }
                else
                {
                    Point3d paMoved = pa + delta;
                    draw.Geometry.WorldLine(paMoved, pShiftedSplit);
                    draw.Geometry.WorldLine(pShiftedSplit, _splitPt);
                    draw.Geometry.WorldLine(_splitPt, pb);
                    double stepLen = delta.Length / _unitsPerM;
                    double halfLen = paMoved.DistanceTo(pShiftedSplit) / _unitsPerM;
                    DrawJigDimLabel(draw, paMoved, pShiftedSplit, new Vector3d(_nx, _ny, 0.0),
                        string.Format(CultureInfo.InvariantCulture, "L: {0:0.00}m | عمق: {1:0.00}m", halfLen, stepLen), _unitsPerM, 4);
                }
                return true;
            }
        }

        private sealed class UNotchDepthJig : DrawJig
        {
            private readonly CadToolExecutor.DynRoomRecord _rm;
            private readonly int _edgeIdx;
            private readonly double _offsetM;
            private readonly double _widthM;
            private readonly double _unitsPerM;
            private readonly double _ux;
            private readonly double _uy;
            private readonly double _nx;
            private readonly double _ny;
            private readonly Point3d _midPt;
            private Point3d _curPt;
            public double SignedDepthM { get; private set; }

            public UNotchDepthJig(CadToolExecutor.DynRoomRecord rm, int edgeIdx, double offsetM, double widthM, double unitsPerM)
            {
                _rm = rm;
                _edgeIdx = edgeIdx;
                _offsetM = offsetM;
                _widthM = widthM;
                _unitsPerM = unitsPerM;
                double segLen;
                bool eh, ev;
                CadToolExecutor.ComputeWallEdgeUnitNormalM(rm, edgeIdx, out _ux, out _uy, out _nx, out _ny, out segLen, out eh, out ev);
                CadToolExecutor.DynVertex2d a = rm.Vertices[edgeIdx];
                _midPt = new Point3d((a.X + _ux * (offsetM + widthM * 0.5)) * unitsPerM, (a.Y + _uy * (offsetM + widthM * 0.5)) * unitsPerM, 0.0);
                _curPt = _midPt;
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions jpo = new JigPromptPointOptions("\nاسحب عمق كسرة حرف U للداخل أو الخارج (أو اكتب العمق بالمتر): ");
                jpo.BasePoint = _midPt;
                jpo.UseBasePoint = true;
                jpo.UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted;
                PromptPointResult ppr = prompts.AcquirePoint(jpo);
                if (ppr.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                if (ppr.Value.DistanceTo(_curPt) < 1e-5) return SamplerStatus.NoChange;
                _curPt = ppr.Value;
                SignedDepthM = ((_curPt.X - _midPt.X) * _nx + (_curPt.Y - _midPt.Y) * _ny) / _unitsPerM;
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                if (draw == null) return false;
                CadToolExecutor.DynVertex2d a = _rm.Vertices[_edgeIdx];
                Point3d p1 = new Point3d((a.X + _ux * _offsetM) * _unitsPerM, (a.Y + _uy * _offsetM) * _unitsPerM, 0.0);
                Point3d p4 = new Point3d((a.X + _ux * (_offsetM + _widthM)) * _unitsPerM, (a.Y + _uy * (_offsetM + _widthM)) * _unitsPerM, 0.0);
                Vector3d dv = new Vector3d(_nx * SignedDepthM * _unitsPerM, _ny * SignedDepthM * _unitsPerM, 0.0);
                Point3d p2 = p1 + dv;
                Point3d p3 = p4 + dv;

                draw.SubEntityTraits.Color = 4;
                draw.Geometry.WorldLine(p1, p2);
                draw.Geometry.WorldLine(p2, p3);
                draw.Geometry.WorldLine(p3, p4);
                Vector3d dir = new Vector3d(_nx, _ny, 0.0) * (SignedDepthM >= 0 ? 1.0 : -1.0);
                DrawJigDimLabel(draw, p2, p3, dir,
                    string.Format(CultureInfo.InvariantCulture, "U: {0:0.00}m × {1:0.00}m", _widthM, Math.Abs(SignedDepthM)),
                    _unitsPerM, 4);
                return true;
            }
        }

        private sealed class CurveWallJig : DrawJig
        {
            private readonly CadToolExecutor.DynRoomRecord _rm;
            private readonly int _edgeIdx;
            private readonly double _unitsPerM;
            private readonly Point3d _pA;
            private readonly Point3d _pB;
            private readonly Point3d _mid;
            private readonly double _nx;
            private readonly double _ny;
            private readonly double _chordM;
            private Point3d _curPt;
            public double ComputedBulge { get; private set; }
            public double SagittaM { get; private set; }

            public CurveWallJig(CadToolExecutor.DynRoomRecord rm, int edgeIdx, double unitsPerM)
            {
                _rm = rm;
                _edgeIdx = edgeIdx;
                _unitsPerM = unitsPerM;
                CadToolExecutor.DynVertex2d a = rm.Vertices[edgeIdx];
                CadToolExecutor.DynVertex2d b = rm.Vertices[(edgeIdx + 1) % rm.Vertices.Count];
                _pA = new Point3d(a.X * unitsPerM, a.Y * unitsPerM, 0.0);
                _pB = new Point3d(b.X * unitsPerM, b.Y * unitsPerM, 0.0);
                _mid = new Point3d((_pA.X + _pB.X) * 0.5, (_pA.Y + _pB.Y) * 0.5, 0.0);
                double dx = b.X - a.X, dy = b.Y - a.Y;
                _chordM = Math.Max(0.10, Math.Sqrt(dx * dx + dy * dy));
                _nx = -dy / _chordM;
                _ny = dx / _chordM;
                _curPt = _mid;
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions jpo = new JigPromptPointOptions("\nاسحب الحائط لتشكيل الكيرف بالماوس (أو اكتب عمق القوس بالمتر): ");
                jpo.BasePoint = _mid;
                jpo.UseBasePoint = true;
                jpo.UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted;
                PromptPointResult ppr = prompts.AcquirePoint(jpo);
                if (ppr.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                if (ppr.Value.DistanceTo(_curPt) < 1e-5) return SamplerStatus.NoChange;
                _curPt = ppr.Value;

                double sag = ((_curPt.X - _mid.X) * _nx + (_curPt.Y - _mid.Y) * _ny) / _unitsPerM;
                SagittaM = Math.Abs(sag);
                // AutoCAD polyline bulge: positive bows right of A->B: (dy, -dx), i.e. opposite (_nx, _ny)
                double rawBulge = -2.0 * sag / _chordM;
                ComputedBulge = Math.Max(-1.35, Math.Min(1.35, rawBulge));
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                if (draw == null) return false;
                using (Autodesk.AutoCAD.DatabaseServices.Polyline pl = new Autodesk.AutoCAD.DatabaseServices.Polyline())
                {
                    pl.AddVertexAt(0, new Point2d(_pA.X, _pA.Y), ComputedBulge, 0.0, 0.0);
                    pl.AddVertexAt(1, new Point2d(_pB.X, _pB.Y), 0.0, 0.0, 0.0);
                    draw.SubEntityTraits.Color = 4;
                    draw.Geometry.Polyline(pl, 0, 1);
                }
                string label = string.Format(CultureInfo.InvariantCulture, "قوس: {0:0.00} m", SagittaM);
                draw.Geometry.Text(_curPt, Vector3d.ZAxis, Vector3d.XAxis, 0.12 * _unitsPerM, 1.0, 0.0, label);
                return true;
            }
        }

        private sealed class RoomMoveSnapJig : DrawJig
        {
            private readonly CadToolExecutor.DynArchState _state;
            private readonly int _roomIdx;
            private readonly double _unitsPerM;
            private readonly Point3d _basePt;
            private Point3d _curPt;
            private bool _freeMode = false;
            public double FinalDxM { get; private set; }
            public double FinalDyM { get; private set; }
            public bool IsSnapped { get; private set; }
            public string SnappedTarget { get; private set; }

            public RoomMoveSnapJig(CadToolExecutor.DynArchState state, int roomIdx, double unitsPerM, Point3d basePt)
            {
                _state = state;
                _roomIdx = roomIdx;
                _unitsPerM = unitsPerM;
                _basePt = basePt;
                _curPt = basePt;
                SnappedTarget = "";
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions jpo = new JigPromptPointOptions(
                    _freeMode
                        ? "\nاسحب الغرفة ([O] قفل X/Y | قرّب أي حائط لغرفة أخرى للتسييح التلقائي): "
                        : "\nاسحب الغرفة على محور X أو Y ([F] حركة حرة | قرّب أي حائط لغرفة أخرى للتسييح التلقائي): ");
                jpo.Keywords.Add("F", "F", "F(حر)");
                jpo.Keywords.Add("O", "O", "O(قفل_X_Y)");
                jpo.BasePoint = _basePt;
                jpo.UseBasePoint = true;
                jpo.UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted;

                PromptPointResult ppr = prompts.AcquirePoint(jpo);
                if (ppr.Status == PromptStatus.Keyword)
                {
                    if (ppr.StringResult == "F") _freeMode = true;
                    else if (ppr.StringResult == "O") _freeMode = false;
                    return SamplerStatus.OK;
                }
                if (ppr.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                if (ppr.Value.DistanceTo(_curPt) < 1e-5) return SamplerStatus.NoChange;
                _curPt = ppr.Value;

                double dxM = (_curPt.X - _basePt.X) / _unitsPerM;
                double dyM = (_curPt.Y - _basePt.Y) / _unitsPerM;
                if (!_freeMode)
                {
                    if (Math.Abs(dxM) >= Math.Abs(dyM)) dyM = 0.0;
                    else dxM = 0.0;
                }

                // Magnetic wall alignment snap against all other rooms
                IsSnapped = false;
                SnappedTarget = "";
                HashSet<int> excl = new HashSet<int> { _roomIdx };
                CadToolExecutor.DynRoomRecord rm = _state.Rooms[_roomIdx];
                int n = rm.Vertices.Count;
                for (int ei = 0; ei < n; ei++)
                {
                    CadToolExecutor.DynVertex2d a = rm.Vertices[ei];
                    CadToolExecutor.DynVertex2d b = rm.Vertices[(ei + 1) % n];
                    double ux, uy, nx, ny, segLen;
                    bool isH, isV;
                    CadToolExecutor.ComputeWallEdgeUnitNormalM(rm, ei, out ux, out uy, out nx, out ny, out segLen, out isH, out isV);
                    if (isH)
                    {
                        double candY = ((a.Y + b.Y) * 0.5) + dyM;
                        double snapY;
                        string sName;
                        if (CadToolExecutor.FindWallMagneticSnapCoordinateM(_state, excl, true, candY, Math.Min(a.X, b.X) + dxM, Math.Max(a.X, b.X) + dxM, 0.18, out snapY, out sName))
                        {
                            dyM += (snapY - candY);
                            IsSnapped = true;
                            SnappedTarget = sName;
                        }
                    }
                    else if (isV)
                    {
                        double candX = ((a.X + b.X) * 0.5) + dxM;
                        double snapX;
                        string sName;
                        if (CadToolExecutor.FindWallMagneticSnapCoordinateM(_state, excl, false, candX, Math.Min(a.Y, b.Y) + dyM, Math.Max(a.Y, b.Y) + dyM, 0.18, out snapX, out sName))
                        {
                            dxM += (snapX - candX);
                            IsSnapped = true;
                            SnappedTarget = sName;
                        }
                    }
                }

                FinalDxM = dxM;
                FinalDyM = dyM;
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                if (draw == null) return false;
                CadToolExecutor.DynRoomRecord rm = _state.Rooms[_roomIdx];
                short col = IsSnapped ? (short)3 : (short)4;
                draw.SubEntityTraits.Color = col;
                int n = rm.Vertices.Count;
                for (int i = 0; i < n; i++)
                {
                    CadToolExecutor.DynVertex2d a = rm.Vertices[i];
                    CadToolExecutor.DynVertex2d b = rm.Vertices[(i + 1) % n];
                    Point3d pa = new Point3d((a.X + FinalDxM) * _unitsPerM, (a.Y + FinalDyM) * _unitsPerM, 0.0);
                    Point3d pb = new Point3d((b.X + FinalDxM) * _unitsPerM, (b.Y + FinalDyM) * _unitsPerM, 0.0);
                    draw.Geometry.WorldLine(pa, pb);
                }
                double distM = Math.Sqrt(FinalDxM * FinalDxM + FinalDyM * FinalDyM);
                string tag = string.Format(
                    CultureInfo.InvariantCulture,
                    "ΔX={0:0.00}m, ΔY={1:0.00}m ({2:0.00}m){3}",
                    FinalDxM, FinalDyM, distM,
                    IsSnapped ? ("  ⚡ تطابق وتسييح مع " + SnappedTarget) : "");
                draw.Geometry.Text(_curPt + new Vector3d(0.2 * _unitsPerM, 0.2 * _unitsPerM, 0.0), Vector3d.ZAxis, Vector3d.XAxis, 0.13 * _unitsPerM, 1.0, 0.0, tag);
                return true;
            }
        }

        // ==================== Interactive AutoCAD Commands ====================

        internal static void CloseQuickBarIfOpen()
        {
            bool hasBar = s_quickBarInstance != null && !s_quickBarInstance.IsDisposed;
            bool hasHook;
            lock (s_dynLock) { hasHook = s_dynHookedDbs.Count > 0; }
            if (!hasBar && !hasHook) return;
            try
            {
                if (s_quickBarInstance != null && !s_quickBarInstance.IsDisposed)
                {
                    s_quickBarInstance.Close();
                    s_quickBarInstance = null;
                }
                Document active = AcadApp.DocumentManager.MdiActiveDocument;
                if (active != null) DisableDynamicArchReactor(active);
            }
            catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.CloseQuickBar", ex); }
        }

        internal static void ShowQuickBarIfInteractive(Document doc)
        {
            if (s_isQuitting || !Environment.UserInteractive || doc == null || doc.IsDisposed) return;
            try
            {
                if (AcadApp.MainWindow == null || AcadApp.MainWindow.Handle == IntPtr.Zero) return;
                ShopDrawingCommands.CloseShopBarAndHooksIfOpen();
                if (s_quickBarInstance != null && !s_quickBarInstance.IsDisposed) return;
                DynArchQuickBarForm bar = new DynArchQuickBarForm(doc);
                bar.FormClosed += delegate
                {
                    s_quickBarInstance = null;
                    try
                    {
                        Document active = AcadApp.DocumentManager.MdiActiveDocument;
                        if (active != null) DisableDynamicArchReactor(active);
                    }
                    catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.ClosedDisable", ex); }
                };
                s_quickBarInstance = bar;
                bar.Show(new AcadWindowOwner());
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("DynArchUI.ShowQuickBar", ex);
            }
        }

        [CommandMethod("AIENGDYNARCH", CommandFlags.Session)]
        public void RunDynamicArchCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EnsureDynamicArchReactor(doc);
            ShowQuickBarIfInteractive(doc);
            if (s_quickBarInstance != null && !s_quickBarInstance.IsDisposed)
                s_quickBarInstance.BringToFront();
        }

        private static bool ResolvePointFromGripOrPrompt(
            Document doc,
            string promptMsg,
            out Point3d pt,
            out bool fromGrip)
        {
            if (TryConsumePendingGripPoint(out pt))
            {
                fromGrip = true;
                return true;
            }
            fromGrip = false;
            PromptPointResult ppr = doc.Editor.GetPoint(new PromptPointOptions(promptMsg));
            if (ppr.Status != PromptStatus.OK) return false;
            pt = ppr.Value;
            return true;
        }

        [CommandMethod("AIENGDYNWALL", CommandFlags.Modal)]
        public void MoveWallInteractiveCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] حوّل المخطط أولاً (تحويل المخطط) قبل تحريك الجدران.\n");
                return;
            }

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط على الحائط المراد تحريكه (مقفول تلقائياً على X أو Y): ", out pickedPt, out fromGrip))
                return;

            int roomIdx, edgeIdx;
            double distM, ratio;
            Point2d ptM = new Point2d(pickedPt.X / unitsPerM, pickedPt.Y / unitsPerM);
            if (!CadToolExecutor.FindClosestWallEdgeM(state, ptM, out roomIdx, out edgeIdx, out distM, out ratio) || distM > 2.50)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لم يتم العثور على حائط قريب من نقطة الاختيار.\n");
                return;
            }

            List<int[]> sharedEdges = CadToolExecutor.FindSharedWallEdgesM(state, roomIdx, edgeIdx);
            WallDragJig jig = new WallDragJig(state, roomIdx, edgeIdx, sharedEdges, unitsPerM, pickedPt);
            PromptResult jRes = doc.Editor.Drag(jig);
            if (jRes.Status != PromptStatus.OK) return;

            if (Math.Sqrt(jig.FinalDxM * jig.FinalDxM + jig.FinalDyM * jig.FinalDyM) < 0.005)
                return;

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "move_wall" },
                    { "room_name", state.Rooms[roomIdx].RoomId },
                    { "edge_index", edgeIdx },
                    { "dx_m", jig.FinalDxM },
                    { "dy_m", jig.FinalDyM },
                    { "move_shared", true }
                });
                doc.Editor.WriteMessage(jig.IsSnapped
                    ? "\n[AI-Engineer] تم تحريك الحائط وتسييح الجدارين المتطابقين بنجاح.\n"
                    : "\n[AI-Engineer] تم تحريك الحائط باستقامة (X/Y) وتحديث الوصلات والفتحات.\n");
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNMOVE", CommandFlags.Modal)]
        public void MoveRoomAndSnapCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لا توجد غرف ديناميكية لتحريكها.\n");
                return;
            }

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط على أي حائط في الغرفة المراد تحريكها وتسييحها مع غرفة أخرى: ", out pickedPt, out fromGrip))
                return;

            int roomIdx, edgeIdx;
            double distM, ratio;
            Point2d ptM = new Point2d(pickedPt.X / unitsPerM, pickedPt.Y / unitsPerM);
            if (!CadToolExecutor.FindClosestWallEdgeM(state, ptM, out roomIdx, out edgeIdx, out distM, out ratio) || distM > 2.50)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لم يتم العثور على غرفة عند نقطة الاختيار.\n");
                return;
            }

            RoomMoveSnapJig jig = new RoomMoveSnapJig(state, roomIdx, unitsPerM, pickedPt);
            PromptResult jRes = doc.Editor.Drag(jig);
            if (jRes.Status != PromptStatus.OK) return;

            if (Math.Sqrt(jig.FinalDxM * jig.FinalDxM + jig.FinalDyM * jig.FinalDyM) < 0.005)
                return;

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "move_room" },
                    { "room_name", state.Rooms[roomIdx].RoomId },
                    { "dx_m", jig.FinalDxM },
                    { "dy_m", jig.FinalDyM }
                });
                doc.Editor.WriteMessage(jig.IsSnapped
                    ? "\n[AI-Engineer] تم تحريك الغرفة وتسييح الجدران المشتركة مع '" + jig.SnappedTarget + "'.\n"
                    : "\n[AI-Engineer] تم تحريك الغرفة وتحديث الحوائط بنجاح.\n");
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNROTATE", CommandFlags.Modal)]
        public void RotateRoomInteractiveCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لا توجد غرف ديناميكية لتدويرها.\n");
                return;
            }

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط على أي حائط في الغرفة المراد تدويرها 90°: ", out pickedPt, out fromGrip))
                return;

            int roomIdx, edgeIdx;
            double distM, ratio;
            Point2d ptM = new Point2d(pickedPt.X / unitsPerM, pickedPt.Y / unitsPerM);
            if (!CadToolExecutor.FindClosestWallEdgeM(state, ptM, out roomIdx, out edgeIdx, out distM, out ratio) || distM > 2.50)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لم يتم العثور على غرفة عند نقطة الاختيار.\n");
                return;
            }

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "rotate_room" },
                    { "room_name", state.Rooms[roomIdx].RoomId },
                    { "angle_deg", 90.0 }
                });
                doc.Editor.WriteMessage("\n[AI-Engineer] تم تدوير الغرفة 90° بنجاح مع الحفاظ على أبعادها والأبواب والشبابيك.\n");
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNSPLIT", CommandFlags.Modal)]
        public void SplitWallLStepCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] حوّل المخطط أولاً قبل تقسيم الجدران.\n");
                return;
            }

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط على النقطة المطلوب إضافتها على الحائط (لعمل كسر حرف L): ", out pickedPt, out fromGrip))
                return;

            int roomIdx, edgeIdx;
            double distM, ratio;
            Point2d ptM = new Point2d(pickedPt.X / unitsPerM, pickedPt.Y / unitsPerM);
            if (!CadToolExecutor.FindClosestWallEdgeM(state, ptM, out roomIdx, out edgeIdx, out distM, out ratio) || distM > 2.50)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لم يتم العثور على حائط قريب من النقطة.\n");
                return;
            }

            if (fromGrip) ratio = Math.Max(0.20, Math.Min(0.80, ratio));
            bool moveSecond = ratio <= 0.55;
            WallStepSplitJig jig = new WallStepSplitJig(state.Rooms[roomIdx], edgeIdx, ratio, moveSecond, unitsPerM);
            PromptResult jRes = doc.Editor.Drag(jig);
            if (jRes.Status != PromptStatus.OK) return;

            if (Math.Sqrt(jig.StepDxM * jig.StepDxM + jig.StepDyM * jig.StepDyM) < 0.15)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] تم الإلغاء لأن مسافة الكسرة أقل من 15 سم.\n");
                return;
            }

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "split_wall" },
                    { "room_name", state.Rooms[roomIdx].RoomId },
                    { "edge_index", edgeIdx },
                    { "split_ratio", ratio },
                    { "move_second_half", moveSecond },
                    { "dx_m", jig.StepDxM },
                    { "dy_m", jig.StepDyM }
                });
                doc.Editor.WriteMessage("\n[AI-Engineer] تم تقسيم الحائط وتشكيل كسر حرف L بسلاسة.\n");
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNCURVE", CommandFlags.Modal)]
        public void CurveWallInteractiveCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] حوّل المخطط أولاً قبل تحويل حائط لكيرف.\n");
                return;
            }

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط على الحائط المراد تحويله إلى كيرف (قوس): ", out pickedPt, out fromGrip))
                return;

            int roomIdx, edgeIdx;
            double distM, ratio;
            Point2d ptM = new Point2d(pickedPt.X / unitsPerM, pickedPt.Y / unitsPerM);
            if (!CadToolExecutor.FindClosestWallEdgeM(state, ptM, out roomIdx, out edgeIdx, out distM, out ratio) || distM > 2.50)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لم يتم العثور على حائط قريب.\n");
                return;
            }

            CurveWallJig jig = new CurveWallJig(state.Rooms[roomIdx], edgeIdx, unitsPerM);
            PromptResult jRes = doc.Editor.Drag(jig);
            if (jRes.Status != PromptStatus.OK) return;

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "set_edge_curve" },
                    { "room_name", state.Rooms[roomIdx].RoomId },
                    { "edge_index", edgeIdx },
                    { "bulge", jig.ComputedBulge }
                });
                doc.Editor.WriteMessage("\n[AI-Engineer] تم تحويل الحائط إلى قوس (كيرف) بنجاح.\n");
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNADDPT", CommandFlags.Modal)]
        public void AddWallVertexPointCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] حوّل المخطط أولاً قبل إضافة نقاط.\n");
                return;
            }

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط في الموضع المطلوب على الجدار لإضافة نقطة (كسر/تشكيل): ", out pickedPt, out fromGrip))
                return;

            int roomIdx, edgeIdx;
            double distM, ratio;
            Point2d ptM = new Point2d(pickedPt.X / unitsPerM, pickedPt.Y / unitsPerM);
            if (!CadToolExecutor.FindClosestWallEdgeM(state, ptM, out roomIdx, out edgeIdx, out distM, out ratio) || distM > 2.50)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لم يتم العثور على جدار قريب من النقطة.\n");
                return;
            }

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "add_vertex" },
                    { "room_name", state.Rooms[roomIdx].RoomId },
                    { "edge_index", edgeIdx },
                    { "split_ratio", ratio }
                });
                doc.Editor.WriteMessage("\n[AI-Engineer] تمت إضافة نقطة على الجدار بنجاح — اضغط على أي مقطع واسحبه لتشكيل L أو U.\n");
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNDELPT", CommandFlags.Modal)]
        public void RemoveWallVertexPointCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0) return;

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط على النقطة المراد حذفها من الجدار: ", out pickedPt, out fromGrip))
                return;

            Point2d ptM = new Point2d(pickedPt.X / unitsPerM, pickedPt.Y / unitsPerM);
            int bestRoom = -1, bestVert = -1;
            double bestDist = 1.50;
            for (int ri = 0; ri < state.Rooms.Count; ri++)
            {
                CadToolExecutor.DynRoomRecord rm = state.Rooms[ri];
                if (rm == null || rm.Vertices.Count <= 3) continue;
                for (int vi = 0; vi < rm.Vertices.Count; vi++)
                {
                    double d = Math.Sqrt((rm.Vertices[vi].X - ptM.X) * (rm.Vertices[vi].X - ptM.X) + (rm.Vertices[vi].Y - ptM.Y) * (rm.Vertices[vi].Y - ptM.Y));
                    if (d < bestDist) { bestDist = d; bestRoom = ri; bestVert = vi; }
                }
            }
            if (bestRoom < 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] تعذر حذف النقطة (تحتاج الغرفة إلى 3 أضلاع على الأقل).\n");
                return;
            }

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "remove_vertex" },
                    { "room_name", state.Rooms[bestRoom].RoomId },
                    { "vertex_index", bestVert }
                });
                doc.Editor.WriteMessage("\n[AI-Engineer] تم حذف النقطة ودمج الضلعين بنجاح.\n");
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNTHICK", CommandFlags.Modal)]
        public void SetWallThicknessInteractiveCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] حوّل المخطط أولاً قبل تعديل سمك الجدار.\n");
                return;
            }

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط على الجدار المراد تغيير سمكه: ", out pickedPt, out fromGrip))
                return;

            int roomIdx, edgeIdx;
            double distM, ratio;
            Point2d ptM = new Point2d(pickedPt.X / unitsPerM, pickedPt.Y / unitsPerM);
            if (!CadToolExecutor.FindClosestWallEdgeM(state, ptM, out roomIdx, out edgeIdx, out distM, out ratio) || distM > 2.50)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لم يتم العثور على جدار قريب.\n");
                return;
            }

            double curT = CadToolExecutor.GetRoomEdgeThicknessM(state, state.Rooms[roomIdx], edgeIdx);
            PromptDoubleOptions pdo = new PromptDoubleOptions(string.Format(
                CultureInfo.InvariantCulture,
                "\nأدخل سمك الجدار بالمتر (الحالي {0:0.00} م — مثال 0.12 أو 0.20 أو 0.25): ",
                curT));
            pdo.DefaultValue = Math.Abs(curT - 0.12) < 0.02 ? 0.20 : 0.12;
            pdo.AllowNegative = false;
            pdo.AllowZero = false;
            PromptDoubleResult res = doc.Editor.GetDouble(pdo);
            if (res.Status != PromptStatus.OK) return;

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "set_wall_thickness" },
                    { "room_name", state.Rooms[roomIdx].RoomId },
                    { "edge_index", edgeIdx },
                    { "wall_thickness_m", res.Value },
                    { "apply_shared", true }
                });
                doc.Editor.WriteMessage(string.Format(CultureInfo.InvariantCulture, "\n[AI-Engineer] تم تعديل سمك الجدار إلى {0:0.00} م.\n", res.Value));
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNOPWIDTH", CommandFlags.Modal)]
        public void SetOpeningWidthInteractiveCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Openings.Count == 0) return;

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            string opId;
            if (!TryConsumePendingGripTarget(out pickedPt, out opId))
            {
                PromptPointResult ppr = doc.Editor.GetPoint(new PromptPointOptions("\nاضغط على الباب أو الشباك لتعديل عرضه: "));
                if (ppr.Status != PromptStatus.OK) return;
                pickedPt = ppr.Value;
                opId = "";
            }

            PromptDoubleOptions pdo = new PromptDoubleOptions("\nأدخل العرض الجديد للباب/الشباك بالمتر (مثال 0.90 أو 1.20 أو 1.80): ");
            pdo.DefaultValue = 1.20;
            pdo.AllowNegative = false;
            pdo.AllowZero = false;
            PromptDoubleResult wRes = doc.Editor.GetDouble(pdo);
            if (wRes.Status != PromptStatus.OK) return;

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "modify_opening_at" },
                    { "opening_id", opId },
                    { "x", pickedPt.X / unitsPerM },
                    { "y", pickedPt.Y / unitsPerM },
                    { "width_m", wRes.Value }
                });
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNOPTHICK", CommandFlags.Modal)]
        public void SetOpeningThicknessInteractiveCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Openings.Count == 0) return;

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            string opId;
            if (!TryConsumePendingGripTarget(out pickedPt, out opId))
            {
                PromptPointResult ppr = doc.Editor.GetPoint(new PromptPointOptions("\nاضغط على الباب أو الشباك لتعديل سماكته/عمقه: "));
                if (ppr.Status != PromptStatus.OK) return;
                pickedPt = ppr.Value;
                opId = "";
            }

            PromptDoubleOptions pdo = new PromptDoubleOptions("\nأدخل السماكة/العمق الجديد للباب أو الشباك بالمتر (مثال 0.12 أو 0.20 أو 0.30): ");
            pdo.DefaultValue = 0.20;
            pdo.AllowNegative = false;
            pdo.AllowZero = false;
            PromptDoubleResult tRes = doc.Editor.GetDouble(pdo);
            if (tRes.Status != PromptStatus.OK) return;

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "modify_opening_at" },
                    { "opening_id", opId },
                    { "x", pickedPt.X / unitsPerM },
                    { "y", pickedPt.Y / unitsPerM },
                    { "thickness_m", tRes.Value }
                });
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNFLIPOP", CommandFlags.Modal)]
        public void FlipOpeningInteractiveCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            string opId;
            if (!TryConsumePendingGripTarget(out pickedPt, out opId))
            {
                PromptPointResult ppr = doc.Editor.GetPoint(new PromptPointOptions("\nاضغط على الباب لعكس اتجاه فتحه: "));
                if (ppr.Status != PromptStatus.OK) return;
                pickedPt = ppr.Value;
                opId = "";
            }

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "modify_opening_at" },
                    { "opening_id", opId },
                    { "x", pickedPt.X / unitsPerM },
                    { "y", pickedPt.Y / unitsPerM },
                    { "toggle_flip_swing", true }
                });
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNDELOP", CommandFlags.Modal)]
        public void DeleteOpeningInteractiveCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d pickedPt;
            string opId;
            if (!TryConsumePendingGripTarget(out pickedPt, out opId))
            {
                PromptPointResult ppr = doc.Editor.GetPoint(new PromptPointOptions("\nاضغط على الباب أو الشباك المراد حذفه: "));
                if (ppr.Status != PromptStatus.OK) return;
                pickedPt = ppr.Value;
                opId = "";
            }

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "modify_opening_at" },
                    { "opening_id", opId },
                    { "x", pickedPt.X / unitsPerM },
                    { "y", pickedPt.Y / unitsPerM },
                    { "delete", true }
                });
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        [CommandMethod("AIENGDYNNOTCH", CommandFlags.Modal)]
        public void AddUNotchCommand()
        {
            RunUNotchInteractive();
        }

        [CommandMethod("AIENGDYNDOOR", CommandFlags.Session)]
        public void InsertDynamicDoorCommand()
        {
            InsertOpeningInteractive("door");
        }

        [CommandMethod("AIENGDYNWIN", CommandFlags.Session)]
        public void InsertDynamicWindowCommand()
        {
            InsertOpeningInteractive("window");
        }

        [CommandMethod("AIENGDYNSYNC", CommandFlags.Session)]
        public void SyncDynamicArchCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                s_dynSyncInProgress = true;
                using (doc.LockDocument())
                {
                    Dictionary<string, object> res = CadToolExecutor.ExecuteTool(doc, "dynamic_architecture",
                        new Dictionary<string, object> { { "action", "sync_dynamic" } });
                    doc.Editor.WriteMessage("\n[AI-Engineer] تم تحديث ودمج الحوائط الديناميكية: " + SimpleJson.Serialize(res) + "\n");
                }
            }
            finally { s_dynSyncInProgress = false; }
        }

        [CommandMethod("AIENGDYNBAKE", CommandFlags.Session)]
        public void BakeDynamicArchCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                s_dynSyncInProgress = true;
                using (doc.LockDocument())
                {
                    CadToolExecutor.ExecuteTool(doc, "dynamic_architecture",
                        new Dictionary<string, object> { { "action", "bake_and_freeze" } });
                    doc.Editor.WriteMessage("\n[AI-Engineer] تم تثبيت المخطط المعماري وإغلاق وضع التعديل الديناميكي بنجاح.\n");
                }
            }
            finally { s_dynSyncInProgress = false; }
        }

        [CommandMethod("AIENGARCHBOQ", CommandFlags.Session)]
        public void RunLiveArchBoqCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                s_dynSyncInProgress = true;
                using (doc.LockDocument())
                {
                    Dictionary<string, object> res = CadToolExecutor.ExecuteTool(doc, "project_boq_and_manpower",
                        new Dictionary<string, object>
                        {
                            { "action", "arch_boq" },
                            { "auto_update_arch_boq", true }
                        });
                    doc.Editor.WriteMessage("\n[AI-Engineer] تم تحديث الحصر المعماري الصافي وتفعيله ديناميكياً: " + SimpleJson.Serialize(res) + "\n");
                }
            }
            finally { s_dynSyncInProgress = false; }
        }

        [CommandMethod("AIENGMANPOWER", CommandFlags.Session)]
        public void RunLiveManpowerCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                s_dynSyncInProgress = true;
                using (doc.LockDocument())
                {
                    Dictionary<string, object> res = CadToolExecutor.ExecuteTool(doc, "project_boq_and_manpower",
                        new Dictionary<string, object>
                        {
                            { "action", "manpower_schedule" },
                            { "auto_update_manpower", true }
                        });
                    doc.Editor.WriteMessage("\n[AI-Engineer] تم تحديث جدول العمالة وساعات العمل (فني + مساعد + مهندس): " + SimpleJson.Serialize(res) + "\n");
                }
            }
            finally { s_dynSyncInProgress = false; }
        }

        private static void RunUNotchInteractive()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null) return;
            EnsureDynamicArchReactor(doc);
            CadToolExecutor.DynArchState state = CadToolExecutor.GetOrLoadDynArchStateSnapshot(doc.Database);
            if (!state.Active || state.Rooms.Count == 0)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] حوّل المخطط أولاً قبل إضافة كسرة U.\n");
                return;
            }

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            Point3d p1Val;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, "\nاضغط على الحائط لبداية كسرة حرف U: ", out p1Val, out fromGrip))
                return;

            int roomIdx, edgeIdx;
            double distM, ratio1;
            Point2d pt1M = new Point2d(p1Val.X / unitsPerM, p1Val.Y / unitsPerM);
            if (!CadToolExecutor.FindClosestWallEdgeM(state, pt1M, out roomIdx, out edgeIdx, out distM, out ratio1) || distM > 1.50)
            {
                doc.Editor.WriteMessage("\n[AI-Engineer] لم يتم العثور على حائط قريب.\n");
                return;
            }

            CadToolExecutor.DynRoomRecord rm = state.Rooms[roomIdx];
            double ux, uy, nx, ny, segLen;
            bool eh, ev;
            CadToolExecutor.ComputeWallEdgeUnitNormalM(rm, edgeIdx, out ux, out uy, out nx, out ny, out segLen, out eh, out ev);
            CadToolExecutor.DynVertex2d a = rm.Vertices[edgeIdx];
            double startDistAlong = ((pt1M.X - a.X) * ux + (pt1M.Y - a.Y) * uy);
            startDistAlong = Math.Max(0.15, Math.Min(segLen - 0.55, startDistAlong));

            double widthM = Math.Min(1.50, Math.Max(0.40, segLen - 0.30));
            double offsetM = startDistAlong;
            if (fromGrip)
            {
                offsetM = Math.Max(0.15, Math.Min(segLen - widthM - 0.15, startDistAlong - widthM * 0.5));
            }
            else
            {
                PromptPointOptions p2o = new PromptPointOptions("\nاضغط النقطة الثانية على نفس الحائط لتحديد العرض (أو Enter لعرض 1.50 م): ");
                p2o.UseBasePoint = true;
                p2o.BasePoint = p1Val;
                p2o.AllowNone = true;
                PromptPointResult p2 = doc.Editor.GetPoint(p2o);
                if (p2.Status == PromptStatus.OK)
                {
                    double pt2Along = (((p2.Value.X / unitsPerM) - a.X) * ux + ((p2.Value.Y / unitsPerM) - a.Y) * uy);
                    double span = Math.Abs(pt2Along - startDistAlong);
                    if (span >= 0.40)
                    {
                        offsetM = Math.Max(0.15, Math.Min(startDistAlong, pt2Along));
                        widthM = Math.Min(segLen - offsetM - 0.15, span);
                    }
                }
                else if (p2.Status != PromptStatus.None)
                {
                    return;
                }
            }
            if (offsetM + widthM > segLen - 0.15)
                offsetM = Math.Max(0.15, segLen - widthM - 0.15);

            UNotchDepthJig jig = new UNotchDepthJig(rm, edgeIdx, offsetM, widthM, unitsPerM);
            PromptResult jRes = doc.Editor.Drag(jig);
            if (jRes.Status != PromptStatus.OK) return;

            double depthM = Math.Max(0.20, Math.Abs(jig.SignedDepthM));
            List<Point2d> verts2 = new List<Point2d>();
            for (int vi = 0; vi < rm.Vertices.Count; vi++) verts2.Add(new Point2d(rm.Vertices[vi].X, rm.Vertices[vi].Y));
            double mx = (a.X + rm.Vertices[(edgeIdx + 1) % rm.Vertices.Count].X) * 0.5;
            double my = (a.Y + rm.Vertices[(edgeIdx + 1) % rm.Vertices.Count].Y) * 0.5;
            double cx = 0.0, cy = 0.0;
            for (int vi = 0; vi < verts2.Count; vi++) { cx += verts2[vi].X; cy += verts2[vi].Y; }
            cx /= Math.Max(1, verts2.Count);
            cy /= Math.Max(1, verts2.Count);
            bool inward = ((cx - mx) * nx + (cy - my) * ny) * jig.SignedDepthM >= 0.0;

            BeginInternalSync();
            try
            {
                s_dynSyncInProgress = true;
                CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                {
                    { "action", "add_notch_u" },
                    { "room_name", rm.RoomId },
                    { "edge_index", edgeIdx },
                    { "offset_m", offsetM },
                    { "width_m", widthM },
                    { "depth_m", depthM },
                    { "inward", inward }
                });
            }
            finally
            {
                s_dynSyncInProgress = false;
                EndInternalSync();
            }
        }

        private static void InsertOpeningInteractive(string kind)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string promptMsg = (kind == "window")
                ? "\nاضغط على أي حائط لوضع الشباك الديناميكي (سيُقطع الحائط تلقائياً): "
                : "\nاضغط على أي حائط لوضع الباب الديناميكي بالفريم والضلفة: ";
            Point3d pickedPt;
            bool fromGrip;
            if (!ResolvePointFromGripOrPrompt(doc, promptMsg, out pickedPt, out fromGrip))
                return;

            PromptDoubleOptions pdo = new PromptDoubleOptions(kind == "window" ? "\nعرض الشباك بالمتر (مثال 1.50): " : "\nعرض الباب بالمتر (مثال 0.90): ");
            pdo.DefaultValue = kind == "window" ? 1.50 : 0.90;
            pdo.AllowNegative = false;
            PromptDoubleResult wRes = doc.Editor.GetDouble(pdo);
            double widthM = (wRes.Status == PromptStatus.OK) ? wRes.Value : pdo.DefaultValue;

            double unitsPerM = GetUnitsPerMeterFromDb(doc.Database);
            try
            {
                s_dynSyncInProgress = true;
                using (doc.LockDocument())
                {
                    CadToolExecutor.ExecuteTool(doc, "dynamic_architecture", new Dictionary<string, object>
                    {
                        { "action", kind == "window" ? "add_window" : "add_door" },
                        { "x", pickedPt.X / unitsPerM },
                        { "y", pickedPt.Y / unitsPerM },
                        { "width_m", widthM }
                    });
                }
            }
            finally { s_dynSyncInProgress = false; }
        }

        private sealed class AcadWindowOwner : IWin32Window
        {
            public IntPtr Handle
            {
                get
                {
                    try { return AcadApp.MainWindow.Handle; }
                    catch (System.Exception ex) { CadDiagnosticLog.Warn("DynArchUI.MainHwnd", ex); return IntPtr.Zero; }
                }
            }
        }

        private sealed class DynArchQuickBarForm : Form
        {
            private readonly Document _doc;

            public DynArchQuickBarForm(Document doc)
            {
                _doc = doc;
                Text = "أدوات المعماري الديناميكي (حوائط كتلة واحدة + سحب X/Y)";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(390, 145);
                ShowInTaskbar = false;
                BackColor = Color.FromArgb(24, 27, 34);
                ForeColor = Color.White;
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                MaximumSize = new Size(860, 140);
                Padding = new Padding(4);

                FlowLayoutPanel flow = new FlowLayoutPanel();
                flow.AutoSize = true;
                flow.MaximumSize = new Size(840, 120);
                flow.WrapContents = true;
                flow.FlowDirection = WinFlowDirection.RightToLeft;

                Button btnConvert = MakeBtn("تحويل المخطط", Color.FromArgb(46, 108, 160));
                Button btnMoveWall = MakeBtn("تحريك حائط ↕↔", Color.FromArgb(30, 136, 178));
                Button btnAddPt = MakeBtn("+ نقطة", Color.FromArgb(62, 124, 152));
                Button btnThick = MakeBtn("سمك جدار", Color.FromArgb(74, 112, 146));
                Button btnMoveRoom = MakeBtn("تحريك غرفة ⚡", Color.FromArgb(42, 142, 106));
                Button btnRotateRoom = MakeBtn("تدوير 90°", Color.FromArgb(52, 122, 132));
                Button btnSplitL = MakeBtn("كسر L", Color.FromArgb(136, 98, 36));
                Button btnNotchU = MakeBtn("كسرة U", Color.FromArgb(148, 86, 40));
                Button btnCurve = MakeBtn("كيرف حائط", Color.FromArgb(118, 68, 138));
                Button btnDoor = MakeBtn("+ باب", Color.FromArgb(38, 128, 118));
                Button btnWin = MakeBtn("+ شباك", Color.FromArgb(42, 110, 142));
                Button btnFlipOp = MakeBtn("عكس باب", Color.FromArgb(56, 118, 124));
                Button btnOpThick = MakeBtn("سمك باب/شباك", Color.FromArgb(72, 100, 134));
                Button btnDelOp = MakeBtn("حذف فتحة", Color.FromArgb(140, 74, 74));
                Button btnSync = MakeBtn("تسييح وتحديث", Color.FromArgb(52, 130, 72));
                Button btnBake = MakeBtn("✓ تثبيت (Bake)", Color.FromArgb(156, 62, 58));

                btnConvert.Click += delegate { RunAction("convert_in_place", new Dictionary<string, object>()); };
                btnMoveWall.Click += delegate { LaunchAcadCommand("_AIENGDYNWALL "); };
                btnAddPt.Click += delegate { LaunchAcadCommand("_AIENGDYNADDPT "); };
                btnThick.Click += delegate { LaunchAcadCommand("_AIENGDYNTHICK "); };
                btnMoveRoom.Click += delegate { LaunchAcadCommand("_AIENGDYNMOVE "); };
                btnRotateRoom.Click += delegate { LaunchAcadCommand("_AIENGDYNROTATE "); };
                btnSplitL.Click += delegate { LaunchAcadCommand("_AIENGDYNSPLIT "); };
                btnNotchU.Click += delegate { LaunchAcadCommand("_AIENGDYNNOTCH "); };
                btnCurve.Click += delegate { LaunchAcadCommand("_AIENGDYNCURVE "); };
                btnDoor.Click += delegate { LaunchAcadCommand("_AIENGDYNDOOR "); };
                btnWin.Click += delegate { LaunchAcadCommand("_AIENGDYNWIN "); };
                btnFlipOp.Click += delegate { LaunchAcadCommand("_AIENGDYNFLIPOP "); };
                btnOpThick.Click += delegate { LaunchAcadCommand("_AIENGDYNOPTHICK "); };
                btnDelOp.Click += delegate { LaunchAcadCommand("_AIENGDYNDELOP "); };
                btnSync.Click += delegate { RunAction("sync_dynamic", new Dictionary<string, object>()); };
                btnBake.Click += delegate { RunAction("bake_and_freeze", new Dictionary<string, object>()); Close(); };

                flow.Controls.Add(btnBake);
                flow.Controls.Add(btnSync);
                flow.Controls.Add(btnDelOp);
                flow.Controls.Add(btnOpThick);
                flow.Controls.Add(btnFlipOp);
                flow.Controls.Add(btnWin);
                flow.Controls.Add(btnDoor);
                flow.Controls.Add(btnCurve);
                flow.Controls.Add(btnNotchU);
                flow.Controls.Add(btnSplitL);
                flow.Controls.Add(btnRotateRoom);
                flow.Controls.Add(btnMoveRoom);
                flow.Controls.Add(btnThick);
                flow.Controls.Add(btnAddPt);
                flow.Controls.Add(btnMoveWall);
                flow.Controls.Add(btnConvert);
                Controls.Add(flow);
            }

            private void LaunchAcadCommand(string cmdText)
            {
                try
                {
                    Document active = AcadApp.DocumentManager.MdiActiveDocument ?? _doc;
                    if (active == null) return;
                    AcadApp.MainWindow.Focus();
                    active.SendStringToExecute(cmdText, true, false, false);
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArchUI.SendCmd", ex);
                }
            }

            private Button MakeBtn(string label, Color bg)
            {
                Button b = new Button();
                b.Text = label;
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = bg;
                b.ForeColor = Color.White;
                b.AutoSize = true;
                b.Padding = new Padding(6, 3, 6, 3);
                b.Margin = new Padding(2);
                b.Font = new System.Drawing.Font("Segoe UI", 9f, FontStyle.Bold);
                return b;
            }

            private void RunAction(string act, Dictionary<string, object> extra)
            {
                if (_doc == null) return;
                extra["action"] = act;
                try
                {
                    s_dynSyncInProgress = true;
                    using (_doc.LockDocument())
                    {
                        CadToolExecutor.ExecuteTool(_doc, "dynamic_architecture", extra);
                    }
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynArchUI.QuickBar_" + act, ex);
                }
                finally { s_dynSyncInProgress = false; }
            }
        }
    }
#endif
}
