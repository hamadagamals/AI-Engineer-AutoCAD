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
            if (_registered)
            {
                Overrule.Overruling = true;
                return;
            }
            try
            {
                _instance = new DynamicRoomGripOverrule();
                _instance.SetXDataFilter(DynamicRoomEngine.XDataAppName);
                // addLast: false ensures our overrule runs BEFORE AutoCAD's built-in BlockReference grip handler!
                Overrule.AddOverrule(RXObject.GetClass(typeof(BlockReference)), _instance, false);
                Overrule.Overruling = true;
                _registered = true;
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("DynamicRoomGripOverrule.Register", ex);
            }
        }

        public static void Unregister()
        {
            if (!_registered || _instance == null) return;
            try
            {
                Overrule.RemoveOverrule(RXObject.GetClass(typeof(BlockReference)), _instance);
                _instance.Dispose();
                _instance = null;
                _registered = false;
                _retainedGrips.Clear();
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("DynamicRoomGripOverrule.Unregister", ex);
            }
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
            DynamicRoomGripOverrule.Register();
            Database db = doc.Database;
            string action = (GetStr(args, "action") ?? "create").Trim().ToLowerInvariant();
            string targetHandle = (GetStr(args, "handle") ?? "").Trim();
            bool zoom = GetBool(args, "zoom", true);
            bool replaceExisting = GetBool(args, "replace_existing", false);

            if (action == "inspect" || action == "list")
            {
                List<Dictionary<string, object>> found = new List<Dictionary<string, object>>();
                using (DocumentLock docLock = doc.LockDocument())
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in ms)
                    {
                        BlockReference br = tr.GetObject(oid, OpenMode.ForRead) as BlockReference;
                        if (br == null || br.IsErased) continue;
                        DynamicRoomParams rp = DynamicRoomEngine.ReadParamsFromEntity(br);
                        if (rp == null) continue;
                        found.Add(BuildDynamicRoomPayload(br, rp));
                    }
                    tr.Commit();
                }
                return Ok(new Dictionary<string, object>
                {
                    { "count", found.Count },
                    { "dynamic_rooms", found }
                });
            }

            BlockReference resultRef = null;
            DynamicRoomParams finalParams = null;
            string blockName = "";
            string handleStr = "";
            List<ObjectId> createdIds = new List<ObjectId>();
            List<ObjectId> erasedIds = new List<ObjectId>();
            Extents3d? roomExt = null;

            using (DocumentLock docLock = doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // Try finding existing dynamic room to update
                    BlockReference existingRef = null;
                    if (action == "update" || !string.IsNullOrEmpty(targetHandle))
                    {
                        foreach (ObjectId oid in ms)
                        {
                            BlockReference br = tr.GetObject(oid, OpenMode.ForRead) as BlockReference;
                            if (br == null || br.IsErased) continue;
                            if (!DynamicRoomEngine.HasDynamicRoomXData(br)) continue;
                            if (!string.IsNullOrEmpty(targetHandle))
                            {
                                if (string.Equals(br.Handle.ToString(), targetHandle, StringComparison.OrdinalIgnoreCase))
                                {
                                    existingRef = br;
                                    break;
                                }
                            }
                            else
                            {
                                existingRef = br; // latest dynamic room
                            }
                        }
                    }

                    if (existingRef != null)
                    {
                        existingRef.UpgradeOpen();
                        DynamicRoomParams p = DynamicRoomEngine.ReadParamsFromEntity(existingRef) ?? new DynamicRoomParams();
                        ApplyDynamicRoomArgs(p, args);
                        p.ClampValid();
                        DynamicRoomEngine.WriteParamsAndRebuildBlock(db, tr, existingRef, p);
                        resultRef = existingRef;
                        finalParams = p;
                        blockName = existingRef.Name;
                        handleStr = existingRef.Handle.ToString();
                        try { roomExt = existingRef.GeometricExtents; } catch (System.Exception ex) { CadDiagnosticLog.Warn("DynamicRoom.ExtentsExisting", ex); }
                    }
                    else
                    {
                        if (replaceExisting)
                        {
                            HashSet<string> archLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                            {
                                "A-WALLS", "A-ROOMS", "A-DOORS-WINDOWS", "A-TEXT", "A-DIM", "A-WALL", "A-DOOR", "A-WINDOW"
                            };
                            foreach (ObjectId oid in ms)
                            {
                                Entity oe = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                                if (oe == null || oe.IsErased) continue;
                                if (DynamicRoomEngine.HasDynamicRoomXData(oe) || archLayers.Contains(oe.Layer ?? ""))
                                {
                                    oe.UpgradeOpen();
                                    oe.Erase(true);
                                    erasedIds.Add(oid);
                                }
                            }
                        }

                        // Resolve units (default Meters on empty drawings)
                        int nonAiCount = 0;
                        foreach (ObjectId oid in ms)
                        {
                            Entity oe = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                            if (oe == null || oe.IsErased || IsAiAnnotationLayer(oe.Layer)) continue;
                            nonAiCount++;
                        }
                        double unitsPerM = 1.0;
                        if (nonAiCount == 0)
                        {
                            try { db.Insunits = UnitsValue.Meters; } catch (System.Exception ex) { CadDiagnosticLog.Warn("DynamicRoom.SetInsunits", ex); }
                            unitsPerM = 1.0;
                        }
                        else
                        {
                            Dictionary<string, bool> lh = BuildLayerHiddenMap(db, tr);
                            bool scInf;
                            string scWarn;
                            unitsPerM = ResolveLightingUnitsPerMeter(db, ms, tr, lh, out scInf, out scWarn);
                            if (unitsPerM <= 1e-9) unitsPerM = 1.0;
                        }

                        DynamicRoomParams p = new DynamicRoomParams();
                        p.UnitsPerM = unitsPerM;
                        ApplyDynamicRoomArgs(p, args);
                        p.ClampValid();

                        // Create unique dedicated BlockTableRecord for this dynamic room
                        int idx = 1;
                        while (bt.Has("_AI_DYN_ROOM_" + idx.ToString(CultureInfo.InvariantCulture))) idx++;
                        blockName = "_AI_DYN_ROOM_" + idx.ToString(CultureInfo.InvariantCulture);
                        p.Id = "DYN_RM_" + idx.ToString(CultureInfo.InvariantCulture);

                        bt.UpgradeOpen();
                        BlockTableRecord roomBtr = new BlockTableRecord();
                        roomBtr.Name = blockName;
                        ObjectId btrId = bt.Add(roomBtr);
                        tr.AddNewlyCreatedDBObject(roomBtr, true);

                        DynamicRoomEngine.RebuildDynamicRoomBlockContents(db, tr, roomBtr, p);

                        double[] originArr = GetDoubleArray(args, "origin_m");
                        double ox = (originArr != null && originArr.Length >= 2) ? originArr[0] : 0.0;
                        double oy = (originArr != null && originArr.Length >= 2) ? originArr[1] : 0.0;

                        string lWalls = EnsureLayerSafe(db, tr, "A-WALLS", 7, "Continuous");
                        BlockReference bref = new BlockReference(new Point3d(ox * unitsPerM, oy * unitsPerM, 0.0), btrId);
                        bref.Layer = lWalls;
                        bref.ColorIndex = 256;
                        ms.AppendEntity(bref);
                        tr.AddNewlyCreatedDBObject(bref, true);
                        DynamicRoomEngine.WriteParamsXData(db, tr, bref, p);
                        createdIds.Add(bref.ObjectId);

                        resultRef = bref;
                        finalParams = p;
                        handleStr = bref.Handle.ToString();
                        try { roomExt = bref.GeometricExtents; } catch (System.Exception ex) { CadDiagnosticLog.Warn("DynamicRoom.ExtentsNew", ex); }
                    }

                    db.UpdateExt(true);
                    tr.Commit();
                }

                if (createdIds.Count > 0 || erasedIds.Count > 0)
                {
                    CadUndoEntry undo = new CadUndoEntry();
                    undo.ToolName = "create_dynamic_room";
                    undo.Summary = "Dynamic Room Block (" + finalParams.Name + " " + finalParams.WidthM.ToString("0.00", CultureInfo.InvariantCulture) + "x" + finalParams.DepthM.ToString("0.00", CultureInfo.InvariantCulture) + "m)";
                    undo.CreatedIds.AddRange(createdIds);
                    undo.ErasedIds.AddRange(erasedIds);
                    PushUndoEntry(doc, undo);
                }

                if (zoom && roomExt.HasValue && IsFiniteBounds(roomExt.Value))
                    ZoomToExtents3d(doc, roomExt.Value, 1.35);
                else
                    doc.Editor.Regen();

                // Ensure AutoCAD grips & pickfirst are active and pre-select the dynamic room so all 10 arrows appear immediately!
                try
                {
                    Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("GRIPS", 2);
                    Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("PICKFIRST", 1);
                    if (resultRef != null && !resultRef.ObjectId.IsNull)
                        doc.Editor.SetImpliedSelection(new ObjectId[] { resultRef.ObjectId });
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("DynamicRoom.SelectGrips", ex); }
                doc.Editor.UpdateScreen();
            }

            Dictionary<string, object> payload = BuildDynamicRoomPayload(resultRef, finalParams);
            payload["block_name"] = blockName;
            payload["handle"] = handleStr;
            payload["door_is_block"] = finalParams.HasDoor;
            payload["window_is_block"] = finalParams.HasWindow;
            payload["interactive_grips"] = new string[]
            {
                "Move Room (base square)",
                "Stretch Width East (cyan arrow)",
                "Stretch Depth North (cyan arrow)",
                "Wall Thickness (west diamond)",
                "Reshape L-Shape Corner (gold diamond at NE inner corner)",
                "Slide Door Position across any wall (green double-arrow)",
                "Stretch Door Width (cyan arrow)",
                "Click to Flip Door Swing (green flip arrow)",
                "Slide Window Position across any wall (cyan double-arrow)",
                "Stretch Window Width (cyan arrow)"
            };
            return Ok(payload);
        }

        private static void ApplyDynamicRoomArgs(DynamicRoomParams p, Dictionary<string, object> args)
        {
            if (args == null) return;
            string nm = GetStr(args, "name");
            if (!string.IsNullOrWhiteSpace(nm)) p.Name = nm.Trim();
            string cat = GetStr(args, "category");
            if (!string.IsNullOrWhiteSpace(cat)) p.Category = cat.Trim();

            double? w = GetNullableDouble(args, "width_m");
            if (w.HasValue) p.WidthM = w.Value;
            double? d = GetNullableDouble(args, "depth_m");
            if (d.HasValue) p.DepthM = d.Value;
            double? t = GetNullableDouble(args, "wall_thickness_m");
            if (t.HasValue) p.WallThicknessM = t.Value;

            string shape = (GetStr(args, "shape") ?? "").Trim().ToLowerInvariant();
            double? nw = GetNullableDouble(args, "notch_width_m");
            double? nd = GetNullableDouble(args, "notch_depth_m");
            if (shape == "rectangle" || shape == "rect" || shape == "مستطيل")
            {
                p.NotchWidthM = 0.0;
                p.NotchDepthM = 0.0;
            }
            else if (shape == "l_shape" || shape == "l" || shape == "حرف l" || nw.HasValue || nd.HasValue)
            {
                p.NotchWidthM = nw.HasValue ? nw.Value : Math.Round(p.WidthM * 0.40, 2);
                p.NotchDepthM = nd.HasValue ? nd.Value : Math.Round(p.DepthM * 0.40, 2);
            }

            if (args.ContainsKey("has_door")) p.HasDoor = GetBool(args, "has_door", p.HasDoor);
            string dSide = GetStr(args, "door_side");
            if (!string.IsNullOrWhiteSpace(dSide)) p.DoorSide = DynamicRoomParams.NormalizeSide(dSide, p.DoorSide);
            double? dw = GetNullableDouble(args, "door_width_m");
            if (dw.HasValue) p.DoorWidthM = dw.Value;
            double? dOff = GetNullableDouble(args, "door_offset_m");
            if (dOff.HasValue) p.DoorOffsetM = dOff.Value;
            if (args.ContainsKey("door_hinge_end")) p.DoorHingeEnd = GetBool(args, "door_hinge_end", p.DoorHingeEnd);
            if (args.ContainsKey("door_swing_out")) p.DoorSwingOut = GetBool(args, "door_swing_out", p.DoorSwingOut);

            if (args.ContainsKey("has_window")) p.HasWindow = GetBool(args, "has_window", p.HasWindow);
            string wSide = GetStr(args, "window_side");
            if (!string.IsNullOrWhiteSpace(wSide)) p.WindowSide = DynamicRoomParams.NormalizeSide(wSide, p.WindowSide);
            double? ww = GetNullableDouble(args, "window_width_m");
            if (ww.HasValue) p.WindowWidthM = ww.Value;
            double? wOff = GetNullableDouble(args, "window_offset_m");
            if (wOff.HasValue) p.WindowOffsetM = wOff.Value;

            if (args.ContainsKey("draw_dimensions")) p.DrawDimensions = GetBool(args, "draw_dimensions", p.DrawDimensions);
            int? dc = GetNullableInt(args, "dim_color");
            if (dc.HasValue && dc.Value >= 1 && dc.Value <= 255) p.DimColorIndex = (short)dc.Value;
        }

        private static Dictionary<string, object> BuildDynamicRoomPayload(BlockReference br, DynamicRoomParams p)
        {
            return new Dictionary<string, object>
            {
                { "handle", br != null ? br.Handle.ToString() : "" },
                { "name", p.Name },
                { "shape", p.IsLShape ? "l_shape" : "rectangle" },
                { "width_m", Math.Round(p.WidthM, 2) },
                { "depth_m", Math.Round(p.DepthM, 2) },
                { "outer_width_m", Math.Round(p.OuterWidthM, 2) },
                { "outer_depth_m", Math.Round(p.OuterDepthM, 2) },
                { "wall_thickness_m", Math.Round(p.WallThicknessM, 2) },
                { "clear_area_m2", Math.Round(p.ClearAreaM2, 2) },
                { "notch_width_m", Math.Round(p.NotchWidthM, 2) },
                { "notch_depth_m", Math.Round(p.NotchDepthM, 2) },
                { "has_door", p.HasDoor },
                { "door_side", p.DoorSide },
                { "door_width_m", Math.Round(p.DoorWidthM, 2) },
                { "door_offset_m", Math.Round(p.DoorOffsetM, 2) },
                { "has_window", p.HasWindow },
                { "window_side", p.WindowSide },
                { "window_width_m", Math.Round(p.WindowWidthM, 2) },
                { "window_offset_m", Math.Round(p.GetResolvedWindowOffset(), 2) },
                { "dim_color", (int)p.DimColorIndex }
            };
        }
    }

    public sealed class DynamicRoomCommands
    {
        [CommandMethod("AIENGROOM")]
        public void InsertDynamicRoomCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            DynamicRoomGripOverrule.Register();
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
                { "width_m", 5.0 },
                { "depth_m", 4.0 },
                { "wall_thickness_m", 0.20 },
                { "door_side", "south" },
                { "door_width_m", 1.00 },
                { "window_side", "north" },
                { "window_width_m", 1.50 },
                { "dim_color", 9 },
                { "origin_m", new double[] { ox, oy } },
                { "zoom", true }
            };
            Dictionary<string, object> res = CadToolExecutor.CreateOrUpdateDynamicRoom(doc, args);
            ed.WriteMessage("\n[AI-Engineer] تم إدراج غرفة ديناميكية ببلوك باب وبلوك شباك وأسهم سحب تفاعلية. اضغط على الغرفة لإظهار أسهم التحكم.\n");
        }
    }
}
