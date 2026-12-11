using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AIEngineer.AutoCAD.DynamicRoomCommands))]

namespace AIEngineer.AutoCAD
{
    /// <summary>
    /// Serializable parametric definition stored in XData ("AIENG_DYN_ROOM") on each Dynamic Room BlockReference.
    /// </summary>
    internal sealed class DynamicRoomParams
    {
        public string Id = "";
        public string Name = "غرفة";
        public string Category = "room";
        public double WidthM = 5.0;
        public double DepthM = 4.0;
        public double WallThicknessM = 0.20;
        public double NotchWidthM = 0.0;   // > 0.30 with NotchDepthM > 0.30 => L-shape (NE corner cutout)
        public double NotchDepthM = 0.0;
        public bool HasDoor = true;
        public string DoorSide = "south";  // south, north, east, west
        public double DoorWidthM = 1.00;
        public double DoorOffsetM = 0.45;  // clear distance from wall inner start to door opening start
        public bool DoorHingeEnd = false;
        public bool DoorSwingOut = false;
        public bool HasWindow = true;
        public string WindowSide = "north"; // south, north, east, west
        public double WindowWidthM = 1.50;
        public double WindowOffsetM = -1.0; // < 0 => centered on wall
        public bool DrawDimensions = true;
        public short DimColorIndex = 9;     // soft architectural light gray
        public double UnitsPerM = 1.0;

        public void ClampValid()
        {
            WidthM = Clamp(Math.Round(WidthM, 3), 1.60, 40.0);
            DepthM = Clamp(Math.Round(DepthM, 3), 1.60, 40.0);
            WallThicknessM = Clamp(Math.Round(WallThicknessM, 3), 0.10, 0.50);

            if (NotchWidthM < 0.35 || NotchDepthM < 0.35 || WidthM < 2.60 || DepthM < 2.60)
            {
                NotchWidthM = 0.0;
                NotchDepthM = 0.0;
            }
            else
            {
                NotchWidthM = Clamp(Math.Round(NotchWidthM, 3), 0.40, Math.Max(0.40, WidthM - 1.20));
                NotchDepthM = Clamp(Math.Round(NotchDepthM, 3), 0.40, Math.Max(0.40, DepthM - 1.20));
            }

            DoorSide = NormalizeSide(DoorSide, "south");
            WindowSide = NormalizeSide(WindowSide, "north");
            if (DimColorIndex < 1 || DimColorIndex > 255) DimColorIndex = 9;
            if (UnitsPerM <= 1e-6) UnitsPerM = 1.0;

            double doorWallLen = GetClearWallLength(DoorSide);
            DoorWidthM = Clamp(Math.Round(DoorWidthM, 3), 0.70, Math.Max(0.70, Math.Min(2.40, doorWallLen - 0.30)));
            double maxDoorOff = Math.Max(0.10, doorWallLen - DoorWidthM - 0.15);
            if (DoorOffsetM < 0.0)
                DoorOffsetM = Math.Max(0.15, Math.Min(maxDoorOff, 0.35));
            else
                DoorOffsetM = Clamp(Math.Round(DoorOffsetM, 3), 0.10, maxDoorOff);

            double winWallLen = GetClearWallLength(WindowSide);
            WindowWidthM = Clamp(Math.Round(WindowWidthM, 3), 0.50, Math.Max(0.50, Math.Min(4.50, winWallLen - 0.30)));
            if (WindowOffsetM >= 0.0)
            {
                double maxWinOff = Math.Max(0.10, winWallLen - WindowWidthM - 0.15);
                WindowOffsetM = Clamp(Math.Round(WindowOffsetM, 3), 0.10, maxWinOff);
            }

            // Prevent door & window overlap when placed on the same wall
            if (HasDoor && HasWindow && DoorSide == WindowSide)
            {
                double wOff = GetResolvedWindowOffset();
                if (Math.Min(wOff + WindowWidthM, DoorOffsetM + DoorWidthM) - Math.Max(wOff, DoorOffsetM) > -0.15)
                {
                    double rightAvail = (winWallLen - 0.15) - (DoorOffsetM + DoorWidthM + 0.20);
                    double leftAvail = (DoorOffsetM - 0.20) - 0.15;
                    if (rightAvail >= leftAvail && rightAvail >= 0.55)
                    {
                        WindowWidthM = Math.Min(WindowWidthM, rightAvail);
                        WindowOffsetM = Math.Round(DoorOffsetM + DoorWidthM + 0.20 + (rightAvail - WindowWidthM) * 0.5, 3);
                    }
                    else if (leftAvail >= 0.55)
                    {
                        WindowWidthM = Math.Min(WindowWidthM, leftAvail);
                        WindowOffsetM = Math.Round(0.15 + (leftAvail - WindowWidthM) * 0.5, 3);
                    }
                }
            }
        }

        public bool IsLShape { get { return NotchWidthM >= 0.35 && NotchDepthM >= 0.35; } }
        public double OuterWidthM { get { return WidthM + 2.0 * WallThicknessM; } }
        public double OuterDepthM { get { return DepthM + 2.0 * WallThicknessM; } }
        public double ClearAreaM2 { get { return Math.Max(0.1, WidthM * DepthM - (IsLShape ? NotchWidthM * NotchDepthM : 0.0)); } }

        public double GetClearWallLength(string side)
        {
            if (side == "north") return IsLShape ? Math.Max(1.0, WidthM - NotchWidthM) : WidthM;
            if (side == "east") return IsLShape ? Math.Max(1.0, DepthM - NotchDepthM) : DepthM;
            if (side == "south") return WidthM;
            return DepthM;
        }

        public double GetResolvedWindowOffset()
        {
            double len = GetClearWallLength(WindowSide);
            double maxOff = Math.Max(0.10, len - WindowWidthM - 0.15);
            if (WindowOffsetM < 0.0)
                return Clamp(Math.Round((len - WindowWidthM) * 0.5, 3), 0.10, maxOff);
            return Clamp(WindowOffsetM, 0.10, maxOff);
        }

        public static string NormalizeSide(string raw, string fallback)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant();
            if (s == "south" || s == "s" || s == "bottom" || s == "جنوب" || s == "جنوبي" || s == "اسفل" || s == "أسفل") return "south";
            if (s == "north" || s == "n" || s == "top" || s == "شمال" || s == "شمالي" || s == "اعلى" || s == "أعلى") return "north";
            if (s == "east" || s == "e" || s == "right" || s == "شرق" || s == "شرقي" || s == "يمين") return "east";
            if (s == "west" || s == "w" || s == "left" || s == "غرب" || s == "غربي" || s == "يسار" || s == "شمال_يسار") return "west";
            return fallback;
        }

        public string SerializeCompact()
        {
            Dictionary<string, object> d = new Dictionary<string, object>
            {
                { "id", Id },
                { "n", Name },
                { "c", Category },
                { "w", Math.Round(WidthM, 3) },
                { "d", Math.Round(DepthM, 3) },
                { "t", Math.Round(WallThicknessM, 3) },
                { "nw", Math.Round(NotchWidthM, 3) },
                { "nd", Math.Round(NotchDepthM, 3) },
                { "hd", HasDoor },
                { "ds", DoorSide },
                { "dw", Math.Round(DoorWidthM, 3) },
                { "do", Math.Round(DoorOffsetM, 3) },
                { "dhe", DoorHingeEnd },
                { "dso", DoorSwingOut },
                { "hw", HasWindow },
                { "ws", WindowSide },
                { "ww", Math.Round(WindowWidthM, 3) },
                { "wo", Math.Round(WindowOffsetM, 3) },
                { "dim", DrawDimensions },
                { "dc", (int)DimColorIndex },
                { "u", Math.Round(UnitsPerM, 4) }
            };
            return SimpleJson.Serialize(d);
        }

        public static DynamicRoomParams Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                Dictionary<string, object> d = SimpleJson.Deserialize(json) as Dictionary<string, object>;
                if (d == null) return null;
                DynamicRoomParams p = new DynamicRoomParams();
                p.Id = GetS(d, "id", "");
                p.Name = GetS(d, "n", "غرفة");
                p.Category = GetS(d, "c", "room");
                p.WidthM = GetD(d, "w", 5.0);
                p.DepthM = GetD(d, "d", 4.0);
                p.WallThicknessM = GetD(d, "t", 0.20);
                p.NotchWidthM = GetD(d, "nw", 0.0);
                p.NotchDepthM = GetD(d, "nd", 0.0);
                p.HasDoor = GetB(d, "hd", true);
                p.DoorSide = GetS(d, "ds", "south");
                p.DoorWidthM = GetD(d, "dw", 1.00);
                p.DoorOffsetM = GetD(d, "do", 0.45);
                p.DoorHingeEnd = GetB(d, "dhe", false);
                p.DoorSwingOut = GetB(d, "dso", false);
                p.HasWindow = GetB(d, "hw", true);
                p.WindowSide = GetS(d, "ws", "north");
                p.WindowWidthM = GetD(d, "ww", 1.50);
                p.WindowOffsetM = GetD(d, "wo", -1.0);
                p.DrawDimensions = GetB(d, "dim", true);
                p.DimColorIndex = (short)Math.Max(1, Math.Min(255, (int)Math.Round(GetD(d, "dc", 9.0))));
                p.UnitsPerM = GetD(d, "u", 1.0);
                p.ClampValid();
                return p;
            }
            catch
            {
                return null;
            }
        }

        private static double Clamp(double v, double lo, double hi) { return v < lo ? lo : (v > hi ? hi : v); }
        private static string GetS(Dictionary<string, object> d, string k, string fb)
        {
            object v;
            return (d.TryGetValue(k, out v) && v != null) ? Convert.ToString(v, CultureInfo.InvariantCulture) : fb;
        }
        private static double GetD(Dictionary<string, object> d, string k, double fb)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return fb;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return fb; }
        }
        private static bool GetB(Dictionary<string, object> d, string k, bool fb)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return fb;
            if (v is bool) return (bool)v;
            bool parsed;
            return bool.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out parsed) ? parsed : fb;
        }
    }

    internal enum DynamicRoomGripKind
    {
        MoveBase = 0,
        StretchWidthEast = 1,
        StretchDepthNorth = 2,
        StretchWallThickness = 3,
        ReshapeLNotch = 4,
        SlideDoorPosition = 5,
        StretchDoorWidth = 6,
        FlipDoorSwing = 7,
        SlideWindowPosition = 8,
        StretchWindowWidth = 9
    }

    internal sealed class DynamicRoomGripData : GripData
    {
        public DynamicRoomGripKind Kind;
        public string TipText = "";
        public double DirectionAngleRad; // World-space angle of arrow direction

        public DynamicRoomGripData(DynamicRoomGripKind kind, Point3d worldPt, double dirAngleRad, string tip)
        {
            Kind = kind;
            GripPoint = worldPt;
            DirectionAngleRad = dirAngleRad;
            TipText = tip ?? "";
            IsPerViewport = true;
            DrawAtDragImageGripPoint = true;
            if (kind == DynamicRoomGripKind.FlipDoorSwing)
                TriggerGrip = true;
        }

        public override string GetTooltip()
        {
            return TipText;
        }

        public override bool WorldDraw(WorldDraw wd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, double dGripSize)
        {
            // Return false so AutoCAD ALWAYS invokes ViewportDraw per viewport for crisp pixel-scaled arrows
            return false;
        }

        public override ReturnValue OnHotGrip(ObjectId entityId, Context contextFlags)
        {
            // Instant one-click flip for Door Hinge / Swing direction without needing drag!
            if (Kind == DynamicRoomGripKind.FlipDoorSwing && !entityId.IsNull)
            {
                try
                {
                    Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                    Database db = entityId.Database;
                    if (db != null)
                    {
                        using (DocumentLock dl = doc != null ? doc.LockDocument() : null)
                        using (Transaction tr = db.TransactionManager.StartTransaction())
                        {
                            BlockReference bref = tr.GetObject(entityId, OpenMode.ForWrite) as BlockReference;
                            if (bref != null)
                            {
                                DynamicRoomParams p = DynamicRoomEngine.ReadParamsFromEntity(bref);
                                if (p != null)
                                {
                                    // Cycle 4 states: In-Left -> In-Right -> Out-Right -> Out-Left
                                    if (!p.DoorSwingOut && !p.DoorHingeEnd) { p.DoorHingeEnd = true; }
                                    else if (!p.DoorSwingOut && p.DoorHingeEnd) { p.DoorSwingOut = true; }
                                    else if (p.DoorSwingOut && p.DoorHingeEnd) { p.DoorHingeEnd = false; }
                                    else { p.DoorSwingOut = false; }

                                    DynamicRoomEngine.WriteParamsAndRebuildBlock(db, tr, bref, p);
                                    tr.Commit();
                                    return ReturnValue.GetNewGripPoints;
                                }
                            }
                            tr.Commit();
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynamicRoomGripData.OnHotGrip", ex);
                }
            }
            return base.OnHotGrip(entityId, contextFlags);
        }

        public override bool ViewportDraw(ViewportDraw vd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, int gripSizeInPixels)
        {
            try
            {
                Point3d pt = imageGripPoint.HasValue ? imageGripPoint.Value : GripPoint;
                Point2d unitPx = vd.Viewport.GetNumPixelsInUnitSquare(pt);
                double pxPerUnit = Math.Max(1e-6, Math.Min(unitPx.X, unitPx.Y));
                double sz = Math.Max(6.0, gripSizeInPixels * 1.15) / pxPerUnit;

                // Dynamic-Block cyan for arrows, warm gold for L-shape corner, green for door move, blue for base move
                short colorIdx = 4; // Cyan (classic AutoCAD Dynamic Block arrow color)
                if (type == DrawType.HotGrip) colorIdx = 1; // Red when hot
                else if (type == DrawType.HoverGrip) colorIdx = 2; // Yellow on hover
                else if (Kind == DynamicRoomGripKind.MoveBase) colorIdx = 5;
                else if (Kind == DynamicRoomGripKind.ReshapeLNotch) colorIdx = 40; // Gold/amber
                else if (Kind == DynamicRoomGripKind.SlideDoorPosition || Kind == DynamicRoomGripKind.FlipDoorSwing) colorIdx = 3; // Green

                vd.SubEntityTraits.Color = colorIdx;
                vd.SubEntityTraits.FillType = FillType.FillAlways;

                if (Kind == DynamicRoomGripKind.MoveBase)
                {
                    Point3dCollection sq = new Point3dCollection
                    {
                        new Point3d(pt.X - sz, pt.Y - sz, pt.Z),
                        new Point3d(pt.X + sz, pt.Y - sz, pt.Z),
                        new Point3d(pt.X + sz, pt.Y + sz, pt.Z),
                        new Point3d(pt.X - sz, pt.Y + sz, pt.Z)
                    };
                    vd.Geometry.Polygon(sq);
                    return true;
                }

                if (Kind == DynamicRoomGripKind.ReshapeLNotch || Kind == DynamicRoomGripKind.StretchWallThickness)
                {
                    double r = sz * 1.35;
                    Point3dCollection dia = new Point3dCollection
                    {
                        new Point3d(pt.X, pt.Y + r, pt.Z),
                        new Point3d(pt.X + r, pt.Y, pt.Z),
                        new Point3d(pt.X, pt.Y - r, pt.Z),
                        new Point3d(pt.X - r, pt.Y, pt.Z)
                    };
                    vd.Geometry.Polygon(dia);
                    return true;
                }

                double ca = Math.Cos(DirectionAngleRad);
                double sa = Math.Sin(DirectionAngleRad);
                Func<double, double, Point3d> lp = delegate(double lx, double ly)
                {
                    return new Point3d(pt.X + lx * ca - ly * sa, pt.Y + lx * sa + ly * ca, pt.Z);
                };

                if (Kind == DynamicRoomGripKind.SlideDoorPosition || Kind == DynamicRoomGripKind.SlideWindowPosition)
                {
                    // Double-headed cyan/green slide arrow (<=>)
                    double len = sz * 1.9;
                    double hw = sz * 0.95;
                    Point3dCollection triR = new Point3dCollection { lp(len, 0), lp(sz * 0.25, hw), lp(sz * 0.25, -hw) };
                    Point3dCollection triL = new Point3dCollection { lp(-len, 0), lp(-sz * 0.25, hw), lp(-sz * 0.25, -hw) };
                    vd.Geometry.Polygon(triR);
                    vd.Geometry.Polygon(triL);
                    return true;
                }

                // Classic Dynamic-Block directional triangle arrow (►)
                double tipLen = sz * 2.1;
                double baseOff = -sz * 0.7;
                double halfW = sz * 1.1;
                Point3dCollection tri = new Point3dCollection
                {
                    lp(tipLen, 0),
                    lp(baseOff, halfW),
                    lp(baseOff, -halfW)
                };
                vd.Geometry.Polygon(tri);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// AutoCAD GripOverrule filtered strictly to BlockReferences carrying "AIENG_DYN_ROOM" XData.
    /// Provides real interactive Dynamic-Block arrow grips for resizing rooms, changing wall thickness,
    /// sliding/resizing/flipping doors and windows across any wall, and reshaping into an L-shape.
    /// </summary>
    internal sealed class DynamicRoomGripOverrule : GripOverrule
    {
        private static DynamicRoomGripOverrule _instance;
        private static bool _registered;
        // Retain strong managed references to GripData objects so .NET GC never collects them while AutoCAD draws grips
        private static readonly Dictionary<ObjectId, List<DynamicRoomGripData>> _retainedGrips =
            new Dictionary<ObjectId, List<DynamicRoomGripData>>();

        public static void Register()
        {
            // Unified DynArch (CadDynamicArchUI) handles wall Line grips and opening BlockReference grips directly
            // so registering a second BlockReference GripOverrule is unnecessary and would compete for grips.
            _registered = false;
        }

        public static void Unregister()
        {
            if (_registered && _instance != null)
            {
                try
                {
                    Overrule.RemoveOverrule(RXObject.GetClass(typeof(BlockReference)), _instance);
                    _instance.Dispose();
                }
                catch (System.Exception ex)
                {
                    CadDiagnosticLog.Warn("DynamicRoomGripOverrule.Unregister", ex);
                }
            }
            _instance = null;
            _registered = false;
            _retainedGrips.Clear();
        }

        public override bool IsApplicable(RXObject overruledSubject)
        {
            BlockReference bref = overruledSubject as BlockReference;
            if (bref == null) return false;
            return DynamicRoomEngine.HasDynamicRoomXData(bref);
        }

        private static List<DynamicRoomGripData> BuildGripsForRoom(BlockReference bref, DynamicRoomParams p)
        {
            List<DynamicRoomGripData> list = new List<DynamicRoomGripData>();
            double u = p.UnitsPerM;
            double rot = bref.Rotation;
            double ca = Math.Cos(rot);
            double sa = Math.Sin(rot);
            Point3d org = bref.Position;
            Func<double, double, Point3d> toWorld = delegate(double lxM, double lyM)
            {
                double x = lxM * u;
                double y = lyM * u;
                return new Point3d(org.X + x * ca - y * sa, org.Y + x * sa + y * ca, org.Z);
            };

            double t = p.WallThicknessM;
            double ow = p.OuterWidthM;
            double od = p.OuterDepthM;

            // 0. Base Move Grip
            list.Add(new DynamicRoomGripData(
                DynamicRoomGripKind.MoveBase,
                toWorld(0.0, 0.0),
                rot,
                "نقل الغرفة بالكامل | Move Room"));

            // 1. East Width Stretch Arrow
            double eastMidY = p.IsLShape ? (t + (p.DepthM - p.NotchDepthM) * 0.5) : (od * 0.5);
            list.Add(new DynamicRoomGripData(
                DynamicRoomGripKind.StretchWidthEast,
                toWorld(ow + 0.22, eastMidY),
                rot,
                "سحب عرض الغرفة (" + p.WidthM.ToString("0.00", CultureInfo.InvariantCulture) + " م) | Stretch Width"));

            // 2. North Depth Stretch Arrow
            double northMidX = p.IsLShape ? (t + (p.WidthM - p.NotchWidthM) * 0.5) : (ow * 0.5);
            list.Add(new DynamicRoomGripData(
                DynamicRoomGripKind.StretchDepthNorth,
                toWorld(northMidX, od + 0.22),
                rot + 0.5 * Math.PI,
                "سحب عمق الغرفة (" + p.DepthM.ToString("0.00", CultureInfo.InvariantCulture) + " م) | Stretch Depth"));

            // 3. Wall Thickness Grip (West inner wall face)
            list.Add(new DynamicRoomGripData(
                DynamicRoomGripKind.StretchWallThickness,
                toWorld(t, od * 0.5),
                rot,
                "سحب سمك الجدار (" + Math.Round(t * 100.0).ToString(CultureInfo.InvariantCulture) + " سم) | Wall Thickness"));

            // 4. L-Shape Reshape Corner Grip (NE inner corner)
            double nx = t + p.WidthM - p.NotchWidthM;
            double ny = t + p.DepthM - p.NotchDepthM;
            list.Add(new DynamicRoomGripData(
                DynamicRoomGripKind.ReshapeLNotch,
                toWorld(nx, ny),
                rot + 1.25 * Math.PI,
                p.IsLShape
                    ? ("تشكيل حرف L (" + p.NotchWidthM.ToString("0.00", CultureInfo.InvariantCulture) + "×" + p.NotchDepthM.ToString("0.00", CultureInfo.InvariantCulture) + " م) — اسحب للزاوية للرجوع لمستطيل")
                    : "اسحب للداخل لتحويل الغرفة إلى شكل حرف L | Reshape L-Corner"));

            // 5-7. Door Position, Width & Flip Grips
            if (p.HasDoor)
            {
                Point2d dMid, dEnd, dFlip;
                double dWallAngle, dFlipAngle;
                DynamicRoomEngine.ComputeOpeningGripLocals(p, p.DoorSide, p.DoorOffsetM, p.DoorWidthM, p.DoorSwingOut,
                    out dMid, out dEnd, out dFlip, out dWallAngle, out dFlipAngle);

                list.Add(new DynamicRoomGripData(
                    DynamicRoomGripKind.SlideDoorPosition,
                    toWorld(dMid.X, dMid.Y),
                    rot + dWallAngle,
                    "تحريك مكان الباب على أي جدار (" + p.DoorSide + ") | Move Door"));

                list.Add(new DynamicRoomGripData(
                    DynamicRoomGripKind.StretchDoorWidth,
                    toWorld(dEnd.X, dEnd.Y),
                    rot + dWallAngle,
                    "تغيير عرض الباب (" + p.DoorWidthM.ToString("0.00", CultureInfo.InvariantCulture) + " م) | Door Width"));

                list.Add(new DynamicRoomGripData(
                    DynamicRoomGripKind.FlipDoorSwing,
                    toWorld(dFlip.X, dFlip.Y),
                    rot + dFlipAngle,
                    "اضغط لعكس اتجاه فتح الباب | Click to Flip Door Swing"));
            }

            // 8-9. Window Position & Width Grips
            if (p.HasWindow)
            {
                double wOff = p.GetResolvedWindowOffset();
                Point2d wMid, wEnd, wUnused;
                double wWallAngle, wUnusedAng;
                DynamicRoomEngine.ComputeOpeningGripLocals(p, p.WindowSide, wOff, p.WindowWidthM, false,
                    out wMid, out wEnd, out wUnused, out wWallAngle, out wUnusedAng);

                list.Add(new DynamicRoomGripData(
                    DynamicRoomGripKind.SlideWindowPosition,
                    toWorld(wMid.X, wMid.Y),
                    rot + wWallAngle,
                    "تحريك مكان الشباك على أي جدار (" + p.WindowSide + ") | Move Window"));

                list.Add(new DynamicRoomGripData(
                    DynamicRoomGripKind.StretchWindowWidth,
                    toWorld(wEnd.X, wEnd.Y),
                    rot + wWallAngle,
                    "تغيير عرض الشباك (" + p.WindowWidthM.ToString("0.00", CultureInfo.InvariantCulture) + " م) | Window Width"));
            }
            return list;
        }

        public override void OnGripStatusChanged(Entity entity, GripStatus status)
        {
            if (status == GripStatus.GripsToBeDeleted && entity != null && !entity.ObjectId.IsNull)
            {
                _retainedGrips.Remove(entity.ObjectId);
            }
            base.OnGripStatusChanged(entity, status);
        }

        public override void GetGripPoints(
            Entity entity,
            GripDataCollection grips,
            double curViewUnitSize,
            int gripSize,
            Vector3d curViewDir,
            GetGripPointsFlags bitFlags)
        {
            BlockReference bref = entity as BlockReference;
            DynamicRoomParams p = bref != null ? DynamicRoomEngine.ReadParamsFromEntity(bref) : null;
            if (bref == null || p == null)
            {
                base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                return;
            }

            List<DynamicRoomGripData> built = BuildGripsForRoom(bref, p);
            if (!bref.ObjectId.IsNull)
                _retainedGrips[bref.ObjectId] = built;
            for (int i = 0; i < built.Count; i++)
                grips.Add(built[i]);
        }

        public override void GetGripPoints(
            Entity entity,
            Point3dCollection gripPoints,
            IntegerCollection snapModes,
            IntegerCollection geometryIds)
        {
            BlockReference bref = entity as BlockReference;
            DynamicRoomParams p = bref != null ? DynamicRoomEngine.ReadParamsFromEntity(bref) : null;
            if (bref == null || p == null)
            {
                base.GetGripPoints(entity, gripPoints, snapModes, geometryIds);
                return;
            }
            List<DynamicRoomGripData> built = BuildGripsForRoom(bref, p);
            for (int i = 0; i < built.Count; i++)
                gripPoints.Add(built[i].GripPoint);
        }

        public override void MoveGripPointsAt(
            Entity entity,
            IntegerCollection indices,
            Vector3d offset)
        {
            BlockReference bref = entity as BlockReference;
            DynamicRoomParams p = bref != null ? DynamicRoomEngine.ReadParamsFromEntity(bref) : null;
            if (bref == null || p == null || indices == null || indices.Count == 0)
            {
                base.MoveGripPointsAt(entity, indices, offset);
                return;
            }
            List<DynamicRoomGripData> built = BuildGripsForRoom(bref, p);
            int idx = indices[0];
            if (idx < 0 || idx >= built.Count)
            {
                base.MoveGripPointsAt(entity, indices, offset);
                return;
            }
            ApplySingleGripMove(bref, built[idx], offset);
        }

        public override void MoveGripPointsAt(
            Entity entity,
            GripDataCollection grips,
            Vector3d offset,
            MoveGripPointsFlags bitFlags)
        {
            BlockReference bref = entity as BlockReference;
            if (bref == null || grips == null || grips.Count == 0)
            {
                base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                return;
            }

            DynamicRoomGripData activeGrip = grips[0] as DynamicRoomGripData;
            if (activeGrip == null)
            {
                base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                return;
            }

            ApplySingleGripMove(bref, activeGrip, offset);
        }

        private static void ApplySingleGripMove(BlockReference bref, DynamicRoomGripData activeGrip, Vector3d offset)
        {
            if (activeGrip.Kind == DynamicRoomGripKind.MoveBase)
            {
                bref.TransformBy(Matrix3d.Displacement(offset));
                return;
            }

            // During transient drag-clone preview, entity is not DB-resident yet; do not touch DB transactions.
            if (bref.ObjectId.IsNull || bref.Database == null)
                return;

            DynamicRoomParams p = DynamicRoomEngine.ReadParamsFromEntity(bref);
            if (p == null) return;

            double u = p.UnitsPerM;
            double rot = bref.Rotation;
            double ca = Math.Cos(-rot);
            double sa = Math.Sin(-rot);
            double dxM = (offset.X * ca - offset.Y * sa) / u;
            double dyM = (offset.X * sa + offset.Y * ca) / u;

            // Compute dragged target point in local room meters
            Vector3d relWorld = (activeGrip.GripPoint + offset) - bref.Position;
            double targetLxM = (relWorld.X * ca - relWorld.Y * sa) / u;
            double targetLyM = (relWorld.X * sa + relWorld.Y * ca) / u;

            switch (activeGrip.Kind)
            {
                case DynamicRoomGripKind.StretchWidthEast:
                    p.WidthM = Snap05(p.WidthM + dxM);
                    break;

                case DynamicRoomGripKind.StretchDepthNorth:
                    p.DepthM = Snap05(p.DepthM + dyM);
                    break;

                case DynamicRoomGripKind.StretchWallThickness:
                    p.WallThicknessM = Math.Round(Math.Max(0.10, Math.Min(0.45, p.WallThicknessM + dxM)), 2);
                    break;

                case DynamicRoomGripKind.ReshapeLNotch:
                    {
                        double t = p.WallThicknessM;
                        double cutW = (t + p.WidthM) - targetLxM;
                        double cutD = (t + p.DepthM) - targetLyM;
                        if (cutW < 0.35 || cutD < 0.35)
                        {
                            p.NotchWidthM = 0.0;
                            p.NotchDepthM = 0.0;
                        }
                        else
                        {
                            p.NotchWidthM = Snap05(cutW);
                            p.NotchDepthM = Snap05(cutD);
                        }
                    }
                    break;

                case DynamicRoomGripKind.SlideDoorPosition:
                    {
                        string newSide;
                        double newOff;
                        DynamicRoomEngine.ProjectPointToBestWall(p, targetLxM, targetLyM, p.DoorWidthM, out newSide, out newOff);
                        p.DoorSide = newSide;
                        p.DoorOffsetM = Snap05(newOff);
                    }
                    break;

                case DynamicRoomGripKind.StretchDoorWidth:
                    {
                        double delta = (p.DoorSide == "south" || p.DoorSide == "north") ? dxM : dyM;
                        p.DoorWidthM = Snap05(p.DoorWidthM + delta);
                    }
                    break;

                case DynamicRoomGripKind.FlipDoorSwing:
                    if (!p.DoorSwingOut && !p.DoorHingeEnd) { p.DoorHingeEnd = true; }
                    else if (!p.DoorSwingOut && p.DoorHingeEnd) { p.DoorSwingOut = true; }
                    else if (p.DoorSwingOut && p.DoorHingeEnd) { p.DoorHingeEnd = false; }
                    else { p.DoorSwingOut = false; }
                    break;

                case DynamicRoomGripKind.SlideWindowPosition:
                    {
                        string newSide;
                        double newOff;
                        DynamicRoomEngine.ProjectPointToBestWall(p, targetLxM, targetLyM, p.WindowWidthM, out newSide, out newOff);
                        p.WindowSide = newSide;
                        p.WindowOffsetM = Snap05(newOff);
                    }
                    break;

                case DynamicRoomGripKind.StretchWindowWidth:
                    {
                        double delta = (p.WindowSide == "south" || p.WindowSide == "north") ? dxM : dyM;
                        p.WindowWidthM = Snap05(p.WindowWidthM + delta);
                    }
                    break;
            }

            p.ClampValid();

            try
            {
                Database db = bref.Database;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DynamicRoomEngine.WriteParamsAndRebuildBlock(db, tr, bref, p);
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("DynamicRoomGripOverrule.MoveGripPointsAt", ex);
            }
        }

        private static double Snap05(double val)
        {
            return Math.Round(val * 20.0, MidpointRounding.AwayFromZero) / 20.0;
        }
    }

    internal static class DynamicRoomEngine
    {
        public const string XDataAppName = "AIENG_DYN_ROOM";

        public static bool HasDynamicRoomXData(Entity ent)
        {
            if (ent == null) return false;
            try
            {
                using (ResultBuffer rb = ent.GetXDataForApplication(XDataAppName))
                {
                    return rb != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static DynamicRoomParams ReadParamsFromEntity(Entity ent)
        {
            if (ent == null) return null;
            try
            {
                using (ResultBuffer rb = ent.GetXDataForApplication(XDataAppName))
                {
                    if (rb == null) return null;
                    string payload = "";
                    foreach (TypedValue tv in rb)
                    {
                        if (tv.TypeCode == (int)DxfCode.ExtendedDataAsciiString && tv.Value != null)
                            payload += tv.Value.ToString();
                    }
                    return DynamicRoomParams.Deserialize(payload);
                }
            }
            catch
            {
                return null;
            }
        }

        public static void WriteParamsXData(Database db, Transaction tr, Entity ent, DynamicRoomParams p)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(XDataAppName))
            {
                rat.UpgradeOpen();
                RegAppTableRecord rec = new RegAppTableRecord();
                rec.Name = XDataAppName;
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }

            string json = p.SerializeCompact();
            ResultBuffer rb = new ResultBuffer();
            rb.Add(new TypedValue((int)DxfCode.ExtendedDataRegAppName, XDataAppName));
            // Split into <= 240 char chunks to respect DXF ExtendedDataAsciiString 255-byte limit safely
            for (int pos = 0; pos < json.Length; pos += 220)
            {
                int len = Math.Min(220, json.Length - pos);
                rb.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, json.Substring(pos, len)));
            }
            ent.XData = rb;
            rb.Dispose();
        }

        public static void ComputeOpeningGripLocals(
            DynamicRoomParams p,
            string side,
            double clearOffsetM,
            double widthM,
            bool swingOut,
            out Point2d midPtM,
            out Point2d endPtM,
            out Point2d flipPtM,
            out double wallAngleRad,
            out double flipAngleRad)
        {
            double t = p.WallThicknessM;
            double halfT = t * 0.5;
            double cStart = t + clearOffsetM;
            double cMid = cStart + widthM * 0.5;
            double cEnd = cStart + widthM;

            if (side == "south")
            {
                midPtM = new Point2d(cMid, halfT);
                endPtM = new Point2d(cEnd, halfT);
                flipPtM = new Point2d(cMid, swingOut ? -0.35 : (t + 0.35));
                wallAngleRad = 0.0;
                flipAngleRad = swingOut ? (1.5 * Math.PI) : (0.5 * Math.PI);
            }
            else if (side == "north")
            {
                double wy = p.DepthM + 1.5 * t;
                midPtM = new Point2d(cMid, wy);
                endPtM = new Point2d(cEnd, wy);
                flipPtM = new Point2d(cMid, swingOut ? (wy + halfT + 0.35) : (wy - halfT - 0.35));
                wallAngleRad = 0.0;
                flipAngleRad = swingOut ? (0.5 * Math.PI) : (1.5 * Math.PI);
            }
            else if (side == "east")
            {
                double wx = p.WidthM + 1.5 * t;
                midPtM = new Point2d(wx, cMid);
                endPtM = new Point2d(wx, cEnd);
                flipPtM = new Point2d(swingOut ? (wx + halfT + 0.35) : (wx - halfT - 0.35), cMid);
                wallAngleRad = 0.5 * Math.PI;
                flipAngleRad = swingOut ? 0.0 : Math.PI;
            }
            else // west
            {
                midPtM = new Point2d(halfT, cMid);
                endPtM = new Point2d(halfT, cEnd);
                flipPtM = new Point2d(swingOut ? -0.35 : (t + 0.35), cMid);
                wallAngleRad = 0.5 * Math.PI;
                flipAngleRad = swingOut ? Math.PI : 0.0;
            }
        }

        public static void ProjectPointToBestWall(DynamicRoomParams p, double lxM, double lyM, double openingW, out string bestSide, out double clearOffsetM)
        {
            double t = p.WallThicknessM;
            double halfT = t * 0.5;
            double northLen = p.GetClearWallLength("north");
            double eastLen = p.GetClearWallLength("east");

            double dSouth = Math.Abs(lyM - halfT) + (lxM < 0 ? -lxM : (lxM > p.OuterWidthM ? lxM - p.OuterWidthM : 0.0));
            double dNorth = Math.Abs(lyM - (p.DepthM + 1.5 * t)) + (lxM < 0 ? -lxM : (lxM > (northLen + 2 * t) ? lxM - (northLen + 2 * t) : 0.0));
            double dWest = Math.Abs(lxM - halfT) + (lyM < 0 ? -lyM : (lyM > p.OuterDepthM ? lyM - p.OuterDepthM : 0.0));
            double dEast = Math.Abs(lxM - (p.WidthM + 1.5 * t)) + (lyM < 0 ? -lyM : (lyM > (eastLen + 2 * t) ? lyM - (eastLen + 2 * t) : 0.0));

            bestSide = "south";
            double minDist = dSouth;
            if (dNorth < minDist) { minDist = dNorth; bestSide = "north"; }
            if (dWest < minDist) { minDist = dWest; bestSide = "west"; }
            if (dEast < minDist) { minDist = dEast; bestSide = "east"; }

            double wallLen = p.GetClearWallLength(bestSide);
            double along = (bestSide == "south" || bestSide == "north") ? (lxM - t) : (lyM - t);
            clearOffsetM = Math.Max(0.10, Math.Min(Math.Max(0.10, wallLen - openingW - 0.15), along - openingW * 0.5));
        }

        public static void WriteParamsAndRebuildBlock(Database db, Transaction tr, BlockReference bref, DynamicRoomParams p)
        {
            p.ClampValid();
            WriteParamsXData(db, tr, bref, p);
            BlockTableRecord btr = (BlockTableRecord)tr.GetObject(bref.BlockTableRecord, OpenMode.ForWrite);
            RebuildDynamicRoomBlockContents(db, tr, btr, p);
            bref.RecordGraphicsModified(true);
        }

        public static void RebuildDynamicRoomBlockContents(Database db, Transaction tr, BlockTableRecord btr, DynamicRoomParams p)
        {
            p.ClampValid();

            // Clear old geometry inside this room's private block definition
            foreach (ObjectId oid in btr)
            {
                Entity oldEnt = tr.GetObject(oid, OpenMode.ForWrite) as Entity;
                if (oldEnt != null && !oldEnt.IsErased)
                    oldEnt.Erase(true);
            }

            string lWalls = EnsureLayer(db, tr, "A-WALLS", 7, "Continuous");
            string lRooms = EnsureLayer(db, tr, "A-ROOMS", 8, "DASHED");
            string lDoors = EnsureLayer(db, tr, "A-DOORS-WINDOWS", 4, "Continuous");
            string lText = EnsureLayer(db, tr, "A-TEXT", 2, "Continuous");
            string lDim = EnsureLayer(db, tr, "A-DIM", p.DimColorIndex, "Continuous");

            double u = p.UnitsPerM;
            double t = p.WallThicknessM;
            double halfT = t * 0.5;
            double w = p.WidthM;
            double d = p.DepthM;

            // 1. Build wall centerline segments (4 for rectangle, 6 for L-shape)
            List<CadToolExecutor.ArchWallSegment> segments = new List<CadToolExecutor.ArchWallSegment>();
            if (!p.IsLShape)
            {
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = true, CenterCoord = halfT, StartCoord = halfT, EndCoord = w + 1.5 * t, ThicknessM = t, IsExterior = true, RoomPos = p.Id });
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = true, CenterCoord = d + 1.5 * t, StartCoord = halfT, EndCoord = w + 1.5 * t, ThicknessM = t, IsExterior = true, RoomNeg = p.Id });
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = false, CenterCoord = halfT, StartCoord = halfT, EndCoord = d + 1.5 * t, ThicknessM = t, IsExterior = true, RoomPos = p.Id });
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = false, CenterCoord = w + 1.5 * t, StartCoord = halfT, EndCoord = d + 1.5 * t, ThicknessM = t, IsExterior = true, RoomNeg = p.Id });
            }
            else
            {
                double xStep = (w - p.NotchWidthM) + 1.5 * t;
                double yStep = (d - p.NotchDepthM) + 1.5 * t;
                // South (full width)
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = true, CenterCoord = halfT, StartCoord = halfT, EndCoord = w + 1.5 * t, ThicknessM = t, IsExterior = true, RoomPos = p.Id });
                // West (full depth)
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = false, CenterCoord = halfT, StartCoord = halfT, EndCoord = d + 1.5 * t, ThicknessM = t, IsExterior = true, RoomPos = p.Id });
                // North (upper left wing)
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = true, CenterCoord = d + 1.5 * t, StartCoord = halfT, EndCoord = xStep, ThicknessM = t, IsExterior = true, RoomNeg = p.Id });
                // Inner step vertical wall
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = false, CenterCoord = xStep, StartCoord = yStep, EndCoord = d + 1.5 * t, ThicknessM = t, IsExterior = true, RoomNeg = p.Id });
                // Inner step horizontal wall
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = true, CenterCoord = yStep, StartCoord = xStep, EndCoord = w + 1.5 * t, ThicknessM = t, IsExterior = true, RoomNeg = p.Id });
                // East (lower right wing)
                segments.Add(new CadToolExecutor.ArchWallSegment { IsHorizontal = false, CenterCoord = w + 1.5 * t, StartCoord = halfT, EndCoord = yStep, ThicknessM = t, IsExterior = true, RoomNeg = p.Id });
            }

            // 2. Build Door & Window opening specs
            List<CadToolExecutor.ArchDoorOpening> doors = new List<CadToolExecutor.ArchDoorOpening>();
            if (p.HasDoor)
            {
                bool isHoriz = (p.DoorSide == "south" || p.DoorSide == "north");
                double wallCenter = (p.DoorSide == "south" || p.DoorSide == "west")
                    ? halfT
                    : (p.DoorSide == "north" ? (d + 1.5 * t) : (w + 1.5 * t));
                double s0 = t + p.DoorOffsetM;
                double s1 = s0 + p.DoorWidthM;
                bool swingPos;
                if (p.DoorSide == "south") swingPos = !p.DoorSwingOut;
                else if (p.DoorSide == "north") swingPos = p.DoorSwingOut;
                else if (p.DoorSide == "west") swingPos = !p.DoorSwingOut;
                else swingPos = p.DoorSwingOut;

                string wallSideTag = isHoriz ? (swingPos ? "S" : "N") : (swingPos ? "W" : "E");
                double faceInside = wallCenter + (swingPos ? halfT : -halfT);
                Point2d hinge = isHoriz
                    ? new Point2d(p.DoorHingeEnd ? s1 : s0, faceInside)
                    : new Point2d(faceInside, p.DoorHingeEnd ? s1 : s0);
                doors.Add(new CadToolExecutor.ArchDoorOpening
                {
                    RoomA = "EXTERIOR",
                    RoomB = p.Id,
                    IsHorizontalWall = isHoriz,
                    WallCenterCoord = wallCenter,
                    StartCoord = s0,
                    EndCoord = s1,
                    IsOpenPassage = false,
                    SwingIntoB = !p.DoorSwingOut,
                    HingeM = hinge,
                    WallSideInB = wallSideTag
                });
            }

            List<CadToolExecutor.ArchWindowOpening> windows = new List<CadToolExecutor.ArchWindowOpening>();
            if (p.HasWindow)
            {
                bool isHoriz = (p.WindowSide == "south" || p.WindowSide == "north");
                double wallCenter = (p.WindowSide == "south" || p.WindowSide == "west")
                    ? halfT
                    : (p.WindowSide == "north" ? (d + 1.5 * t) : (w + 1.5 * t));
                double s0 = t + p.GetResolvedWindowOffset();
                windows.Add(new CadToolExecutor.ArchWindowOpening
                {
                    RoomId = p.Id,
                    IsHorizontalWall = isHoriz,
                    WallCenterCoord = wallCenter,
                    StartCoord = s0,
                    EndCoord = s0 + p.WindowWidthM,
                    HeightM = 1.25
                });
            }

            // 3. Draw interior A-ROOMS closed polyline
            Autodesk.AutoCAD.DatabaseServices.Polyline roomPl = new Autodesk.AutoCAD.DatabaseServices.Polyline();
            roomPl.Layer = lRooms;
            roomPl.ColorIndex = 256;
            if (!p.IsLShape)
            {
                roomPl.AddVertexAt(0, new Point2d(t * u, t * u), 0, 0, 0);
                roomPl.AddVertexAt(1, new Point2d((t + w) * u, t * u), 0, 0, 0);
                roomPl.AddVertexAt(2, new Point2d((t + w) * u, (t + d) * u), 0, 0, 0);
                roomPl.AddVertexAt(3, new Point2d(t * u, (t + d) * u), 0, 0, 0);
            }
            else
            {
                roomPl.AddVertexAt(0, new Point2d(t * u, t * u), 0, 0, 0);
                roomPl.AddVertexAt(1, new Point2d((t + w) * u, t * u), 0, 0, 0);
                roomPl.AddVertexAt(2, new Point2d((t + w) * u, (t + d - p.NotchDepthM) * u), 0, 0, 0);
                roomPl.AddVertexAt(3, new Point2d((t + w - p.NotchWidthM) * u, (t + d - p.NotchDepthM) * u), 0, 0, 0);
                roomPl.AddVertexAt(4, new Point2d((t + w - p.NotchWidthM) * u, (t + d) * u), 0, 0, 0);
                roomPl.AddVertexAt(5, new Point2d(t * u, (t + d) * u), 0, 0, 0);
            }
            roomPl.Closed = true;
            btr.AppendEntity(roomPl);
            tr.AddNewlyCreatedDBObject(roomPl, true);

            // 4. Draw clean cut double-line walls with zero corner overlap
            DrawCutWallsIntoBtr(btr, tr, lWalls, u, segments, doors, windows);

            // 5. Insert REAL nested AutoCAD BlockReferences for Door & Window!
            for (int i = 0; i < doors.Count; i++)
            {
                CadToolExecutor.ArchDoorOpening dr = doors[i];
                bool hingeAtEnd = dr.IsHorizontalWall
                    ? (Math.Abs(dr.HingeM.X - dr.EndCoord) < Math.Abs(dr.HingeM.X - dr.StartCoord))
                    : (Math.Abs(dr.HingeM.Y - dr.EndCoord) < Math.Abs(dr.HingeM.Y - dr.StartCoord));
                Point3d insPt;
                double rotRad;
                bool useRight;
                if (dr.IsHorizontalWall)
                {
                    bool swingUp = (dr.WallSideInB == "S");
                    if (swingUp)
                    {
                        insPt = new Point3d(dr.StartCoord * u, dr.WallCenterCoord * u, 0.0);
                        rotRad = 0.0;
                        useRight = hingeAtEnd;
                    }
                    else
                    {
                        insPt = new Point3d(dr.EndCoord * u, dr.WallCenterCoord * u, 0.0);
                        rotRad = Math.PI;
                        useRight = !hingeAtEnd;
                    }
                }
                else
                {
                    bool swingRight = (dr.WallSideInB == "W");
                    if (!swingRight)
                    {
                        insPt = new Point3d(dr.WallCenterCoord * u, dr.StartCoord * u, 0.0);
                        rotRad = 0.5 * Math.PI;
                        useRight = hingeAtEnd;
                    }
                    else
                    {
                        insPt = new Point3d(dr.WallCenterCoord * u, dr.EndCoord * u, 0.0);
                        rotRad = 1.5 * Math.PI;
                        useRight = !hingeAtEnd;
                    }
                }
                ObjectId doorDefId = CadToolExecutor.EnsureArchDoorBlockDef(db, tr, dr.WidthM, t, u, useRight);
                BlockReference dRef = new BlockReference(insPt, doorDefId);
                dRef.Rotation = rotRad;
                dRef.Layer = lDoors;
                dRef.ColorIndex = 256;
                btr.AppendEntity(dRef);
                tr.AddNewlyCreatedDBObject(dRef, true);
            }

            for (int i = 0; i < windows.Count; i++)
            {
                CadToolExecutor.ArchWindowOpening wn = windows[i];
                ObjectId winDefId = CadToolExecutor.EnsureArchWindowBlockDef(db, tr, wn.WidthM, t, u);
                Point3d wIns = wn.IsHorizontalWall
                    ? new Point3d(wn.StartCoord * u, wn.WallCenterCoord * u, 0.0)
                    : new Point3d(wn.WallCenterCoord * u, wn.StartCoord * u, 0.0);
                BlockReference wRef = new BlockReference(wIns, winDefId);
                wRef.Rotation = wn.IsHorizontalWall ? 0.0 : (0.5 * Math.PI);
                wRef.Layer = lDoors;
                wRef.ColorIndex = 256;
                btr.AppendEntity(wRef);
                tr.AddNewlyCreatedDBObject(wRef, true);
            }

            // 6. Room center MText label
            double lblX = p.IsLShape ? (t + (w - p.NotchWidthM) * 0.55) : (t + w * 0.5);
            double lblY = p.IsLShape ? (t + (d - p.NotchDepthM) * 0.55) : (t + d * 0.5);
            double textH = Math.Max(0.09 * u, Math.Min(0.16 * u, Math.Min(w, d) * 0.045 * u));
            MText mt = new MText();
            mt.SetDatabaseDefaults(db);
            mt.Layer = lText;
            mt.ColorIndex = 256;
            mt.TextHeight = textH;
            mt.Width = 0.0;
            mt.Attachment = AttachmentPoint.MiddleCenter;
            mt.Location = new Point3d(lblX * u, lblY * u, 0.0);
            string dimLine = p.IsLShape
                ? ("L-Shape (" + p.ClearAreaM2.ToString("0.00", CultureInfo.InvariantCulture) + " m²)")
                : (w.ToString("0.00", CultureInfo.InvariantCulture) + "×" + d.ToString("0.00", CultureInfo.InvariantCulture) + " m (" + p.ClearAreaM2.ToString("0.0", CultureInfo.InvariantCulture) + " m²)");
            string wallLine = "Wall: " + Math.Round(t * 100.0).ToString(CultureInfo.InvariantCulture) + " cm";
            mt.Contents = p.Name + "\\P" + dimLine + "\\P" + wallLine;
            btr.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);

            // 7. Subtle Light-Gray Dimensions (Zero duplication!)
            if (p.DrawDimensions)
            {
                double ow = p.OuterWidthM;
                double od = p.OuterDepthM;
                double off = 0.55;
                // Bottom overall clear/outer width
                CadToolExecutor.AddArchDimension(db, btr, tr, lDim, u,
                    new Point3d(0.0, 0.0, 0.0),
                    new Point3d(ow * u, 0.0, 0.0),
                    new Point3d(ow * 0.5 * u, -off * u, 0.0),
                    ow.ToString("0.00", CultureInfo.InvariantCulture) + " m", null, p.DimColorIndex);

                // Left overall depth
                CadToolExecutor.AddArchDimension(db, btr, tr, lDim, u,
                    new Point3d(0.0, 0.0, 0.0),
                    new Point3d(0.0, od * u, 0.0),
                    new Point3d(-off * u, od * 0.5 * u, 0.0),
                    od.ToString("0.00", CultureInfo.InvariantCulture) + " m", null, p.DimColorIndex);

                if (p.IsLShape)
                {
                    double topWingW = (w - p.NotchWidthM) + 2.0 * t;
                    double eastWingD = (d - p.NotchDepthM) + 2.0 * t;
                    CadToolExecutor.AddArchDimension(db, btr, tr, lDim, u,
                        new Point3d(0.0, od * u, 0.0),
                        new Point3d(topWingW * u, od * u, 0.0),
                        new Point3d(topWingW * 0.5 * u, (od + off) * u, 0.0),
                        topWingW.ToString("0.00", CultureInfo.InvariantCulture) + " m", null, p.DimColorIndex);

                    CadToolExecutor.AddArchDimension(db, btr, tr, lDim, u,
                        new Point3d(ow * u, 0.0, 0.0),
                        new Point3d(ow * u, eastWingD * u, 0.0),
                        new Point3d((ow + off) * u, eastWingD * 0.5 * u, 0.0),
                        eastWingD.ToString("0.00", CultureInfo.InvariantCulture) + " m", null, p.DimColorIndex);
                }
            }
        }

        private static void DrawCutWallsIntoBtr(
            BlockTableRecord btr,
            Transaction tr,
            string wallLayer,
            double u,
            List<CadToolExecutor.ArchWallSegment> segments,
            List<CadToolExecutor.ArchDoorOpening> doors,
            List<CadToolExecutor.ArchWindowOpening> windows)
        {
            List<List<double[]>> segSolidRuns = new List<List<double[]>>();
            for (int i = 0; i < segments.Count; i++)
            {
                CadToolExecutor.ArchWallSegment seg = segments[i];
                double halfT = seg.ThicknessM * 0.5;
                List<double[]> cuts = new List<double[]>();
                for (int d = 0; d < doors.Count; d++)
                {
                    CadToolExecutor.ArchDoorOpening dr = doors[d];
                    if (dr.IsHorizontalWall == seg.IsHorizontal && Math.Abs(dr.WallCenterCoord - seg.CenterCoord) < 0.03)
                    {
                        double cs = Math.Max(seg.StartCoord - halfT, dr.StartCoord);
                        double ce = Math.Min(seg.EndCoord + halfT, dr.EndCoord);
                        if (ce - cs > 0.05) cuts.Add(new double[] { cs, ce });
                    }
                }
                for (int w = 0; w < windows.Count; w++)
                {
                    CadToolExecutor.ArchWindowOpening wn = windows[w];
                    if (wn.IsHorizontalWall == seg.IsHorizontal && Math.Abs(wn.WallCenterCoord - seg.CenterCoord) < 0.03)
                    {
                        double cs = Math.Max(seg.StartCoord - halfT, wn.StartCoord);
                        double ce = Math.Min(seg.EndCoord + halfT, wn.EndCoord);
                        if (ce - cs > 0.05) cuts.Add(new double[] { cs, ce });
                    }
                }
                cuts.Sort(delegate(double[] a, double[] b) { return a[0].CompareTo(b[0]); });
                double cursor = seg.StartCoord - halfT;
                double segMax = seg.EndCoord + halfT;
                List<double[]> solidRuns = new List<double[]>();
                for (int c = 0; c < cuts.Count; c++)
                {
                    if (cuts[c][0] > cursor + 0.01) solidRuns.Add(new double[] { cursor, cuts[c][0] });
                    if (cuts[c][1] > cursor) cursor = cuts[c][1];
                }
                if (segMax > cursor + 0.01) solidRuns.Add(new double[] { cursor, segMax });
                segSolidRuns.Add(solidRuns);
            }

            for (int i = 0; i < segments.Count; i++)
            {
                CadToolExecutor.ArchWallSegment seg = segments[i];
                double halfT = seg.ThicknessM * 0.5;
                List<double[]> solidRuns = segSolidRuns[i];
                double[] faces = new double[] { seg.CenterCoord - halfT, seg.CenterCoord + halfT };

                for (int fi = 0; fi < faces.Length; fi++)
                {
                    double faceCoord = faces[fi];
                    List<double[]> perpMasks = new List<double[]>();
                    for (int j = 0; j < segments.Count; j++)
                    {
                        if (segments[j].IsHorizontal == seg.IsHorizontal) continue;
                        double pHalf = segments[j].ThicknessM * 0.5;
                        List<double[]> pRuns = segSolidRuns[j];
                        for (int pr = 0; pr < pRuns.Count; pr++)
                        {
                            if (faceCoord > pRuns[pr][0] + 0.005 && faceCoord < pRuns[pr][1] - 0.005)
                                perpMasks.Add(new double[] { segments[j].CenterCoord - pHalf, segments[j].CenterCoord + pHalf });
                        }
                    }
                    perpMasks.Sort(delegate(double[] a, double[] b) { return a[0].CompareTo(b[0]); });

                    for (int r = 0; r < solidRuns.Count; r++)
                    {
                        double runStart = solidRuns[r][0];
                        double runEnd = solidRuns[r][1];
                        double cur = runStart;
                        for (int m = 0; m < perpMasks.Count; m++)
                        {
                            double ms0 = Math.Max(runStart, perpMasks[m][0]);
                            double ms1 = Math.Min(runEnd, perpMasks[m][1]);
                            if (ms1 <= ms0 + 0.005) continue;
                            if (ms0 > cur + 0.01)
                                EmitFace(btr, tr, wallLayer, seg.IsHorizontal, faceCoord, cur, ms0, u);
                            if (ms1 > cur) cur = ms1;
                        }
                        if (runEnd > cur + 0.01)
                            EmitFace(btr, tr, wallLayer, seg.IsHorizontal, faceCoord, cur, runEnd, u);
                    }
                }
            }
        }

        private static void EmitFace(BlockTableRecord btr, Transaction tr, string layer, bool isHoriz, double faceM, double s0M, double s1M, double u)
        {
            Point3d p0 = isHoriz ? new Point3d(s0M * u, faceM * u, 0.0) : new Point3d(faceM * u, s0M * u, 0.0);
            Point3d p1 = isHoriz ? new Point3d(s1M * u, faceM * u, 0.0) : new Point3d(faceM * u, s1M * u, 0.0);
            Line ln = new Line(p0, p1);
            ln.Layer = layer;
            ln.ColorIndex = 256;
            btr.AppendEntity(ln);
            tr.AddNewlyCreatedDBObject(ln, true);
        }

        private static string EnsureLayer(Database db, Transaction tr, string name, short colorIndex, string lineType)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(name))
            {
                lt.UpgradeOpen();
                LayerTableRecord ltr = new LayerTableRecord();
                ltr.Name = name;
                ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, colorIndex);
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
            return name;
        }
    }

    internal static partial class CadToolExecutor
    {
        internal static Dictionary<string, object> CreateOrUpdateDynamicRoom(Document doc, Dictionary<string, object> args)
        {
            if (doc == null) return Err("No active AutoCAD document.");
            Database db = doc.Database;
            string action = (GetStr(args, "action") ?? "create").Trim().ToLowerInvariant();
            string targetHandle = (GetStr(args, "handle") ?? "").Trim();
            bool zoom = GetBool(args, "zoom", true);

            if (action == "inspect" || action == "list")
            {
                Dictionary<string, object> stRes = ExecuteDynamicArchitecture(doc, new Dictionary<string, object> { { "action", "status" } });
                List<object> rooms = AsList(stRes.ContainsKey("rooms") ? stRes["rooms"] : null);
                return Ok(new Dictionary<string, object>
                {
                    { "count", rooms.Count },
                    { "dynamic_rooms", rooms },
                    { "engine", "dynamic_architecture" }
                });
            }

            if (action == "update" || !string.IsNullOrEmpty(targetHandle))
            {
                using (DocumentLock docLock = doc.LockDocument())
                {
                    double unitsPerM = GetDynWallUnitsPerM(db);
                    DynArchState state = LoadDynArchStateFromDwgNod(db);
                    DynRoomRecord rm = null;
                    if (!string.IsNullOrEmpty(targetHandle))
                    {
                        for (int ri = 0; ri < state.Rooms.Count; ri++)
                        {
                            DynRoomRecord cand = state.Rooms[ri];
                            if (string.Equals(cand.ControlPolyHandle, targetHandle, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(cand.RefPolyHandle, targetHandle, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(cand.LabelHandle, targetHandle, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(cand.RoomId, targetHandle, StringComparison.OrdinalIgnoreCase))
                            {
                                rm = cand;
                                break;
                            }
                        }
                    }
                    if (rm == null && state.Rooms.Count > 0)
                        rm = state.Rooms[state.Rooms.Count - 1];

                    if (rm != null)
                    {
                        double x0, y0, x1, y1;
                        ComputeRoomBoundsM(rm, out x0, out y0, out x1, out y1);
                        double newW = Math.Max(0.80, GetNullableDouble(args, "width_m") ?? Math.Max(0.80, x1 - x0));
                        double newD = Math.Max(0.80, GetNullableDouble(args, "depth_m") ?? Math.Max(0.80, y1 - y0));
                        double? argT = GetNullableDouble(args, "wall_thickness_m");
                        if (argT.HasValue)
                        {
                            double clT = Math.Max(0.08, Math.Min(0.60, argT.Value));
                            rm.WallThicknessM = clT;
                            rm.EdgeThicknessesM.Clear();
                            state.DefaultExtWallThicknessM = clT;
                        }
                        string nm = GetStr(args, "name");
                        if (!string.IsNullOrWhiteSpace(nm)) rm.Name = nm.Trim();
                        if (args.ContainsKey("draw_dimensions"))
                            state.AutoDimensions = GetBool(args, "draw_dimensions", state.AutoDimensions);

                        string shp = (GetStr(args, "shape") ?? "").Trim().ToLowerInvariant();
                        double? nwOpt = GetNullableDouble(args, "notch_width_m");
                        double? ndOpt = GetNullableDouble(args, "notch_depth_m");
                        string nCorner = (GetStr(args, "notch_corner") ?? "ne").Trim().ToLowerInvariant();
                        if (args.ContainsKey("width_m") || args.ContainsKey("depth_m") || !string.IsNullOrEmpty(shp) || nwOpt.HasValue || ndOpt.HasValue)
                        {
                            rm.Vertices.Clear();
                            double nW = nwOpt ?? Math.Round(newW * 0.40, 2);
                            double nD = ndOpt ?? Math.Round(newD * 0.40, 2);
                            if ((shp == "l_shape" || shp == "l" || shp == "حرف l" || nwOpt.HasValue || ndOpt.HasValue) &&
                                nW >= 0.35 && nD >= 0.35 && newW > nW + 0.8 && newD > nD + 0.8)
                            {
                                if (nCorner == "nw")
                                {
                                    rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 + newD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + nW, Y = y0 + newD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + nW, Y = y0 + newD - nD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 + newD - nD });
                                }
                                else if (nCorner == "se")
                                {
                                    rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW - nW, Y = y0 });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW - nW, Y = y0 + nD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 + nD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 + newD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 + newD });
                                }
                                else if (nCorner == "sw")
                                {
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + nW, Y = y0 });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 + newD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 + newD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 + nD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + nW, Y = y0 + nD });
                                }
                                else
                                {
                                    rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 + newD - nD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW - nW, Y = y0 + newD - nD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0 + newW - nW, Y = y0 + newD });
                                    rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 + newD });
                                }
                            }
                            else
                            {
                                rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 });
                                rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 });
                                rm.Vertices.Add(new DynVertex2d { X = x0 + newW, Y = y0 + newD });
                                rm.Vertices.Add(new DynVertex2d { X = x0, Y = y0 + newD });
                            }
                            UpdateRoomControlPolyVertices(db, rm, unitsPerM);
                        }

                        // Optional door/window updates in-place
                        if (args.ContainsKey("has_door") && !GetBool(args, "has_door", true))
                        {
                            for (int oi = state.Openings.Count - 1; oi >= 0; oi--)
                                if (state.Openings[oi].Kind == "door" && state.Openings[oi].RoomId == rm.RoomId) state.Openings.RemoveAt(oi);
                        }
                        else if (args.ContainsKey("door_width_m") || args.ContainsKey("door_side") || args.ContainsKey("door_thickness_m") || args.ContainsKey("door_swing_out") || args.ContainsKey("door_hinge_end"))
                        {
                            DynOpeningRecord dOp = null;
                            for (int oi = 0; oi < state.Openings.Count; oi++)
                                if (state.Openings[oi].Kind == "door" && state.Openings[oi].RoomId == rm.RoomId) { dOp = state.Openings[oi]; break; }
                            if (dOp != null)
                            {
                                double? dw = GetNullableDouble(args, "door_width_m");
                                if (dw.HasValue) dOp.WidthM = Math.Max(0.45, Math.Min(4.50, dw.Value));
                                double? dt = GetNullableDouble(args, "door_thickness_m");
                                if (dt.HasValue) { dOp.WallThicknessM = Math.Max(0.06, Math.Min(0.60, dt.Value)); dOp.CustomThickness = true; }
                                if (args.ContainsKey("door_swing_out")) dOp.FlipSwing = GetBool(args, "door_swing_out", dOp.FlipSwing);
                                if (args.ContainsKey("door_hinge_end")) dOp.FlipHinge = GetBool(args, "door_hinge_end", dOp.FlipHinge);
                                string ds = GetStr(args, "door_side");
                                if (!string.IsNullOrWhiteSpace(ds))
                                {
                                    int eIdx = ResolveRoomEdgeIndex(rm, ds, -1);
                                    DynVertex2d va = rm.Vertices[eIdx], vb = rm.Vertices[(eIdx + 1) % rm.Vertices.Count];
                                    dOp.SegmentIndex = eIdx;
                                    dOp.X = (va.X + vb.X) * 0.5;
                                    dOp.Y = (va.Y + vb.Y) * 0.5;
                                }
                            }
                        }

                        if (args.ContainsKey("has_window") && !GetBool(args, "has_window", true))
                        {
                            for (int oi = state.Openings.Count - 1; oi >= 0; oi--)
                                if (state.Openings[oi].Kind == "window" && state.Openings[oi].RoomId == rm.RoomId) state.Openings.RemoveAt(oi);
                        }
                        else if (args.ContainsKey("window_width_m") || args.ContainsKey("window_side") || args.ContainsKey("window_thickness_m"))
                        {
                            DynOpeningRecord wOp = null;
                            for (int oi = 0; oi < state.Openings.Count; oi++)
                                if (state.Openings[oi].Kind == "window" && state.Openings[oi].RoomId == rm.RoomId) { wOp = state.Openings[oi]; break; }
                            if (wOp != null)
                            {
                                double? ww = GetNullableDouble(args, "window_width_m");
                                if (ww.HasValue) wOp.WidthM = Math.Max(0.45, Math.Min(4.50, ww.Value));
                                double? wt = GetNullableDouble(args, "window_thickness_m");
                                if (wt.HasValue) { wOp.WallThicknessM = Math.Max(0.06, Math.Min(0.60, wt.Value)); wOp.CustomThickness = true; }
                                string ws = GetStr(args, "window_side");
                                if (!string.IsNullOrWhiteSpace(ws))
                                {
                                    int eIdx = ResolveRoomEdgeIndex(rm, ws, -1);
                                    DynVertex2d va = rm.Vertices[eIdx], vb = rm.Vertices[(eIdx + 1) % rm.Vertices.Count];
                                    wOp.SegmentIndex = eIdx;
                                    wOp.X = (va.X + vb.X) * 0.5;
                                    wOp.Y = (va.Y + vb.Y) * 0.5;
                                }
                            }
                        }

                        List<ObjectId> updCreated = new List<ObjectId>();
                        List<ObjectId> updErased = new List<ObjectId>();
                        RebuildFusedDynamicArchitecture(doc, state, updCreated, updErased, false);
#if !PANEL_MFG_STANDALONE
                        DynamicArchCommands.EnsureDynamicArchReactor(doc);
                        DynamicArchCommands.EnsureMultiFunctionalGripsEnabled();
#endif
                        double ux0, uy0, ux1, uy1;
                        ComputeRoomBoundsM(rm, out ux0, out uy0, out ux1, out uy1);
                        return Ok(new Dictionary<string, object>
                        {
                            { "handle", !string.IsNullOrEmpty(rm.ControlPolyHandle) ? rm.ControlPolyHandle : rm.RefPolyHandle },
                            { "room_id", rm.RoomId },
                            { "name", rm.Name },
                            { "width_m", Math.Round(ux1 - ux0, 2) },
                            { "depth_m", Math.Round(uy1 - uy0, 2) },
                            { "wall_thickness_m", Math.Round(rm.WallThicknessM, 2) },
                            { "clear_area_m2", Math.Round(rm.AreaSqm, 2) },
                            { "engine", "dynamic_architecture" },
                            { "door_is_block", true },
                            { "window_is_block", true }
                        });
                    }
                }
            }

            // Default create path -> delegate cleanly to full multi-wall DynArch engine
            Dictionary<string, object> createArgs = new Dictionary<string, object>(args ?? new Dictionary<string, object>(), StringComparer.OrdinalIgnoreCase);
            createArgs["action"] = "add_room";
            if (!createArgs.ContainsKey("width_m")) createArgs["width_m"] = 5.0;
            if (!createArgs.ContainsKey("depth_m")) createArgs["depth_m"] = 4.0;
            if (!GetBoolValSafe(createArgs, "replace_existing") && string.IsNullOrWhiteSpace(GetStr(createArgs, "snap_to_room")))
            {
                DynArchState curArch = GetOrLoadDynArchState(db);
                if (curArch != null && curArch.Rooms.Count > 0)
                {
                    bool hasExplicitCoords = createArgs.ContainsKey("x_m") || createArgs.ContainsKey("y_m") || createArgs.ContainsKey("origin_m");
                    double nx0 = GetDouble(createArgs, "x_m", 0.0);
                    double ny0 = GetDouble(createArgs, "y_m", 0.0);
                    List<object> origArr = AsList(createArgs.ContainsKey("origin_m") ? createArgs["origin_m"] : null);
                    if (origArr.Count >= 2 && !createArgs.ContainsKey("x_m") && !createArgs.ContainsKey("y_m"))
                    {
                        nx0 = Convert.ToDouble(origArr[0], CultureInfo.InvariantCulture);
                        ny0 = Convert.ToDouble(origArr[1], CultureInfo.InvariantCulture);
                    }
                    double nw = Math.Max(0.80, GetDouble(createArgs, "width_m", 5.0));
                    double nd = Math.Max(0.80, GetDouble(createArgs, "depth_m", 4.0));
                    double nx1 = nx0 + nw;
                    double ny1 = ny0 + nd;
                    double clearance = 0.80;
                    double maxAllX1 = double.MinValue;
                    double firstRoomY0 = 0.0;
                    bool overlapsExisting = !hasExplicitCoords;

                    for (int ri = 0; ri < curArch.Rooms.Count; ri++)
                    {
                        double ex0, ey0, ex1, ey1;
                        ComputeRoomBoundsM(curArch.Rooms[ri], out ex0, out ey0, out ex1, out ey1);
                        if (ri == 0) firstRoomY0 = ey0;
                        if (ex1 > maxAllX1) maxAllX1 = ex1;
                        if (nx1 + clearance > ex0 && nx0 - clearance < ex1 &&
                            ny1 + clearance > ey0 && ny0 - clearance < ey1)
                        {
                            overlapsExisting = true;
                        }
                    }

                    if (overlapsExisting && maxAllX1 > double.MinValue)
                    {
                        createArgs["x_m"] = Math.Round(maxAllX1 + 2.00, 2);
                        createArgs["y_m"] = hasExplicitCoords ? ny0 : firstRoomY0;
                        createArgs.Remove("origin_m");
                    }
                }
            }
            if (!createArgs.ContainsKey("wall_thickness_m")) createArgs["wall_thickness_m"] = 0.20;
            if (!createArgs.ContainsKey("has_door")) createArgs["has_door"] = true;
            if (!createArgs.ContainsKey("door_side")) createArgs["door_side"] = "south";
            if (!createArgs.ContainsKey("door_width_m")) createArgs["door_width_m"] = 1.00;
            if (!createArgs.ContainsKey("has_window")) createArgs["has_window"] = true;
            if (!createArgs.ContainsKey("window_side")) createArgs["window_side"] = "north";
            if (!createArgs.ContainsKey("window_width_m")) createArgs["window_width_m"] = 1.50;
            if (!createArgs.ContainsKey("draw_dimensions")) createArgs["draw_dimensions"] = true;
            createArgs["select_room"] = true;
            createArgs["zoom"] = zoom;

            Dictionary<string, object> archRes = ExecuteDynamicArchitecture(doc, createArgs);
            if (!GetBoolValSafe(archRes, "ok")) return archRes;

            List<object> createdRooms = AsList(archRes.ContainsKey("rooms") ? archRes["rooms"] : null);
            Dictionary<string, object> lastRoom = createdRooms.Count > 0 ? AsDict(createdRooms[createdRooms.Count - 1]) : null;
            string roomId = lastRoom != null ? (GetStr(lastRoom, "room_id") ?? "R1") : "R1";
            string roomHandle = lastRoom != null
                ? (GetStr(lastRoom, "handle") ?? GetStr(lastRoom, "ref_handle") ?? GetStr(lastRoom, "control_handle") ?? "")
                : "";
            if (string.IsNullOrWhiteSpace(roomHandle)) roomHandle = roomId;

            Dictionary<string, object> resp = new Dictionary<string, object>(archRes)
            {
                { "handle", roomHandle },
                { "room_id", roomId },
                { "block_name", "DynArch:" + roomId },
                { "name", GetStr(createArgs, "name") ?? "غرفة" },
                { "width_m", Math.Round(GetDouble(createArgs, "width_m", 5.0), 2) },
                { "depth_m", Math.Round(GetDouble(createArgs, "depth_m", 4.0), 2) },
                { "wall_thickness_m", Math.Round(GetDouble(createArgs, "wall_thickness_m", 0.20), 2) },
                { "clear_area_m2", lastRoom != null ? Math.Round(GetDouble(lastRoom, "area_m2", 20.0), 2) : 20.0 },
                { "has_door", GetBool(createArgs, "has_door", true) },
                { "has_window", GetBool(createArgs, "has_window", true) },
                { "door_is_block", GetBool(createArgs, "has_door", true) },
                { "window_is_block", GetBool(createArgs, "has_window", true) },
                { "engine", "dynamic_architecture" },
                { "interactive_grips", new string[]
                {
                    "Wall Midpoint Cyan Arrows (◀ ▶ / ▲ ▼): Stretch ANY wall in X/Y with live 60fps preview & dimensions",
                    "All 4 Wall Corner Grips: Drag any corner OR right-click for L-Shape (AIENGDYNSPLIT), U-Notch (AIENGDYNNOTCH), Add/Delete Point",
                    "Wall Right-Click Menu: Wall Thickness (AIENGDYNTHICK), Multiple U-Notches, Curved Wall Arc (AIENGDYNCURVE), Add Door / Add Extra Window",
                    "Door & Window Center Grip: Slide along ANY wall (auto-heals old wall and cuts new opening)",
                    "Door & Window Cyan Arrows (◀ ▶): Stretch opening width OR right-click for Thickness/Depth (AIENGDYNOPTHICK), Flip Swing, Delete"
                } }
            };
            return Ok(resp);
        }

        private static bool GetBoolValSafe(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return false;
            if (d[k] is bool) return (bool)d[k];
            bool b;
            return bool.TryParse(Convert.ToString(d[k], CultureInfo.InvariantCulture), out b) && b;
        }
    }

    public sealed class DynamicRoomCommands
    {
        [CommandMethod("AIENGROOM")]
        public void InsertDynamicRoomCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            PromptPointOptions ppo = new PromptPointOptions("\nاختر نقطة إدراج الغرفة الديناميكية (أو Enter لنقطة 0,0): ");
            ppo.AllowNone = true;
            PromptPointResult ppr = ed.GetPoint(ppo);
            if (ppr.Status == PromptStatus.Cancel) return;
            double ox = (ppr.Status == PromptStatus.OK) ? ppr.Value.X : 0.0;
            double oy = (ppr.Status == PromptStatus.OK) ? ppr.Value.Y : 0.0;

            Dictionary<string, object> args = new Dictionary<string, object>
            {
                { "action", "create" },
                { "name", "غرفة" },
                { "width_m", 6.0 },
                { "depth_m", 4.0 },
                { "wall_thickness_m", 0.20 },
                { "door_side", "south" },
                { "door_width_m", 1.00 },
                { "window_side", "north" },
                { "window_width_m", 1.50 },
                { "origin_m", new double[] { ox, oy } },
                { "zoom", true }
            };
            CadToolExecutor.CreateOrUpdateDynamicRoom(doc, args);
            ed.WriteMessage("\n[AI-Engineer] تم إدراج غرفة ديناميكية كاملة بالأسهم الزرقاء على كل الحوائط والزوايا والباب والشباك (كليك يمين أو AIENGDYNARCH لـ L / U / كيرف / سماكة / شبابيك إضافية).\n");
        }
    }
}
