using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

#if !PANEL_MFG_STANDALONE
[assembly: CommandClass(typeof(AIEngineer.AutoCAD.DialuxWizardCommands))]
#endif

namespace AIEngineer.AutoCAD
{
#if !PANEL_MFG_STANDALONE
    public sealed class DialuxWizardCommands
    {
        [CommandMethod("AIENGDIALUX", CommandFlags.Session)]
        public void RunDialuxExportWizard()
        {
            Autodesk.AutoCAD.ApplicationServices.Document doc =
                Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Dictionary<string, object> res = CadToolExecutor.ExecuteTool(doc, "export_dialux_stf", new Dictionary<string, object>
            {
                { "interactive_dialog", true }
            });
            Editor ed = doc.Editor;
            if (ed != null && res != null)
            {
                object msgObj;
                if (res.TryGetValue("message", out msgObj) && msgObj != null)
                    ed.WriteMessage("\n[AI-Engineer DIALux] " + msgObj.ToString() + "\n");
                else if (res.TryGetValue("error", out msgObj) && msgObj != null)
                    ed.WriteMessage("\n[AI-Engineer DIALux] " + msgObj.ToString() + "\n");
            }
        }
    }
#endif

    internal static partial class CadToolExecutor
    {
        internal sealed class PhotometricProfile
        {
            public string SourceFile = "";
            public string Manufacturer = "Generic";
            public string CatalogName = "LED_PANEL_60x60";
            public double TotalLumens = 3600.0;
            public double Watts = 36.0;
            public double WidthM = 0.60;
            public double LengthM = 0.60;
            public double HeightM = 0.05;
            public double DownwardFraction = 0.92;
            public double BeamAngleDeg = 115.0;
            public double MaxShr = 1.45;
            public string SpecSource = "preset";
            public bool LumensEstimated = false;
            public string LegendTag = "";
            public string IpRating = "";
            public int? CctKelvin;
            public string MountingType = "Recessed";
            public double[] VerticalAngles = null;
            public double[] HorizontalAngles = null;
            public double[,] CandelaMatrix = null; // [phiIdx, thetaIdx] in cd total
        }

        internal sealed class LightingStandardRule
        {
            public string SpaceCategory;
            public string StandardCode;
            public double TargetLux;
            public double MinUniformity;
            public double MaxUgr;
            public double MaxLpdWm2;
        }

        internal sealed class RoomPolygonInfo
        {
            public int Index;
            public string Id;
            public string Name;
            public string LayerName = "";
            public string Handle;
            public List<Point2d> VerticesM = new List<Point2d>();
            public double AreaM2;
            public double PerimeterM;
            public double MinXm;
            public double MinYm;
            public double MaxXm;
            public double MaxYm;
            public double CentroidXm;
            public double CentroidYm;
            public double VisualCenterXm;
            public double VisualCenterYm;
            public bool HasCurves;
            public bool IsCircularLike;
            public bool IsRectilinear;
            public double PrimaryAxisRad;
        }

        internal sealed class LightingGridPointLux
        {
            public double X;
            public double Y;
            public double DirectLux;
            public double TotalLux;
        }

        internal sealed class LightingEvalSummary
        {
            public double AvgLux;
            public double MinLux;
            public double MaxLux;
            public double UniformityU0;
            public double IndirectLux;
            public double DarkestXm;
            public double DarkestYm;
            public double ActualMaxShr;
            public int EvalPointsCount;
            public double BorderExclusionM;
            public bool PassLux;
            public bool PassU0;
            public bool PassShr;
            public bool PassLpd;
            public bool PassCode;
            public List<LightingGridPointLux> GridPoints = new List<LightingGridPointLux>();
        }

        internal sealed class LightingSubZone
        {
            public double X0;
            public double Y0;
            public double X1;
            public double Y1;
            public double Width { get { return Math.Max(0.0, X1 - X0); } }
            public double Height { get { return Math.Max(0.0, Y1 - Y0); } }
            public double Area { get { return Width * Height; } }
            public int Nx = 1;
            public int Ny = 1;
        }

        private static double ClampDouble(double v, double lo, double hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        private static string NormalizeRoomMatchText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim().ToLowerInvariant()
                .Replace("إ", "ا").Replace("أ", "ا").Replace("آ", "ا")
                .Replace("ة", "ه").Replace("ى", "ي").Replace("رقم", " ")
                .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                .Replace("واحد", "1").Replace("اثنين", "2").Replace("اتنين", "2").Replace("ثلاثه", "3").Replace("تلاته", "3")
                .Replace("اربعه", "4").Replace("خمسه", "5").Replace("سته", "6").Replace("سبعه", "7").Replace("ثمانيه", "8").Replace("تسعه", "9");
            s = Regex.Replace(s, @"[\(\)\[\]\-_:/\\.,]+", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s;
        }

        private static bool RoomMatchesNameFilter(RoomPolygonInfo rm, List<string> requestedNames)
        {
            if (requestedNames == null || requestedNames.Count == 0) return true;
            string rmNorm = NormalizeRoomMatchText(rm.Name);
            string idNorm = NormalizeRoomMatchText(rm.Id);
            for (int i = 0; i < requestedNames.Count; i++)
            {
                string qNorm = NormalizeRoomMatchText(requestedNames[i]);
                if (string.IsNullOrEmpty(qNorm)) continue;
                if (rmNorm == qNorm || idNorm == qNorm) return true;
                if (rmNorm.Contains(qNorm) || qNorm.Contains(rmNorm)) return true;

                // Group/plural queries: "غرف النوم" / "bedrooms" / "الحمامات" / "bathrooms"
                bool queryAllBedrooms = qNorm.Contains("غرف النوم") || qNorm.Contains("غرف نوم") || qNorm == "النوم" ||
                                        qNorm.Contains("bedrooms") || qNorm == "bedroom";
                if (queryAllBedrooms && (rmNorm.Contains("نوم") || rmNorm.Contains("bedroom") || rmNorm.Contains("master")))
                    return true;
                bool queryAllBaths = qNorm.Contains("الحمامات") || qNorm.Contains("حمامات") || qNorm.Contains("bathrooms");
                if (queryAllBaths && (rmNorm.Contains("حمام") || rmNorm.Contains("bath") || rmNorm.Contains("wc")))
                    return true;

                // Token-level match: e.g. "نوم 5" matches "غرفه نوم 5 20.2 م2"
                string[] qTokens = qNorm.Split(' ');
                bool allTokensHit = qTokens.Length > 0;
                for (int t = 0; t < qTokens.Length; t++)
                {
                    if (string.IsNullOrEmpty(qTokens[t])) continue;
                    if (!Regex.IsMatch(rmNorm, @"(^|\s)" + Regex.Escape(qTokens[t]) + @"(\s|$)"))
                    {
                        allTokensHit = false;
                        break;
                    }
                }
                if (allTokensHit) return true;
            }
            return false;
        }

        private static bool IsExcludedArchitecturalBoundaryLayer(string layerName)
        {
            if (string.IsNullOrEmpty(layerName)) return false;
            string u = layerName.Trim().ToUpperInvariant();
            if (u.Contains("ROOM") || u.Contains("SPACE") || u.Contains("ZONE")) return false;
            return u.Contains("GARDEN") || u.Contains("LANDSCAPE") || u.Contains("SITE") ||
                   u.Contains("BORDER") || u.Contains("TITLE") || u.Contains("FRAME") ||
                   u.Contains("PLOT") || u.Contains("DIM") || u.Contains("WALL") ||
                   u.Contains("DOOR") || u.Contains("WIND") || u.Contains("FURN") ||
                   u.Contains("EQUIP") || u.Contains("CASE") || u.Contains("CABINET") ||
                   u.Contains("FIXT") || u.Contains("SYMB") || u.Contains("ANNO") ||
                   u.Contains("HATCH") || u.Contains("GRID") || u.Contains("AXIS") ||
                   u.Contains("TEXT");
        }

        private static double ResolveLightingUnitsPerMeter(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            Dictionary<string, bool> layerHiddenFlags,
            out bool scaleInferred,
            out string scaleWarning)
        {
            double rawUnitsPerM = Convert.ToDouble(GetUnitsInfo(db)["units_per_m"], CultureInfo.InvariantCulture);
            if (rawUnitsPerM <= 1e-9) rawUnitsPerM = 1000.0;

            double dwgSpan, medFixSpan;
            Extents3d? mExt;
            ComputeDrawingFixtureMetrics(db, tr, true, layerHiddenFlags, out dwgSpan, out medFixSpan, out mExt);
            double resolved = ResolveEffectiveUnitsPerMeter(db, rawUnitsPerM, dwgSpan, medFixSpan, out scaleInferred, out scaleWarning);
            if (scaleInferred) return resolved;

            // Also infer units from closed room polygon sizes when no luminaire blocks exist yet (e.g. fresh architectural plan)
            List<double> polySpans = new List<double>();
            foreach (ObjectId id in ms)
            {
                if (id.IsErased) continue;
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased || IsAiAnnotationLayer(ent.Layer)) continue;
                bool isHiddenDynRoom = string.Equals(ent.Layer, "A-ROOMS", StringComparison.OrdinalIgnoreCase);
                if (!IsEntityVisible(ent, layerHiddenFlags) && !isHiddenDynRoom) continue;
                if (IsExcludedArchitecturalBoundaryLayer(ent.Layer)) continue;
                Polyline pl = ent as Polyline;
                if (pl == null || !pl.Closed || pl.NumberOfVertices < 3) continue;
                try
                {
                    Extents3d ex = pl.GeometricExtents;
                    if (!IsFiniteBounds(ex)) continue;
                    double sp = Math.Max(ex.MaxPoint.X - ex.MinPoint.X, ex.MaxPoint.Y - ex.MinPoint.Y);
                    if (sp > 0.2) polySpans.Add(sp);
                }
                catch (System.Exception __swallowed1) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L195", __swallowed1); }
            }

            if (polySpans.Count > 0)
            {
                polySpans.Sort();
                double medRoomSpan = polySpans[polySpans.Count / 2];
                UnitsValue iu = db.Insunits;
                if (medRoomSpan >= 1.5 && medRoomSpan <= 35.0 && (iu == UnitsValue.Undefined || iu == UnitsValue.Millimeters || iu == UnitsValue.Centimeters || iu == UnitsValue.Inches))
                {
                    if (iu != UnitsValue.Meters)
                    {
                        scaleInferred = true;
                        scaleWarning = "تم اكتشاف أن الغرف مرسومة بالمتر (1 وحدة = 1 متر) رغم ضبط INSUNITS على " + iu + "؛ تم توحيد المقياس تلقائياً.";
                    }
                    return 1.0;
                }
                if (medRoomSpan >= 150.0 && medRoomSpan < 950.0 && (iu == UnitsValue.Undefined || iu == UnitsValue.Meters))
                {
                    if (iu != UnitsValue.Centimeters)
                    {
                        scaleInferred = true;
                        scaleWarning = "تم اكتشاف أن الغرف مرسومة بالسنتيمتر رغم ضبط INSUNITS على " + iu + "؛ تم توحيد المقياس تلقائياً.";
                    }
                    return 100.0;
                }
                if (medRoomSpan >= 950.0 && medRoomSpan <= 35000.0 && (iu == UnitsValue.Undefined || iu == UnitsValue.Meters || iu == UnitsValue.Centimeters || iu == UnitsValue.Inches))
                {
                    if (iu != UnitsValue.Millimeters)
                    {
                        scaleInferred = true;
                        scaleWarning = "تم اكتشاف أن الغرف مرسومة بالمليمتر رغم ضبط INSUNITS على " + iu + "؛ تم توحيد المقياس تلقائياً.";
                    }
                    return 1000.0;
                }
            }
            return rawUnitsPerM;
        }

        internal static bool IsPointInPolygon2D(List<Point2d> poly, double x, double y)
        {
            if (poly == null || poly.Count < 3) return false;
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = poly[i].X, yi = poly[i].Y;
                double xj = poly[j].X, yj = poly[j].Y;
                bool intersect = ((yi > y) != (yj > y)) &&
                                 (x < (xj - xi) * (y - yi) / ((yj - yi) == 0 ? 1e-12 : (yj - yi)) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        internal static double PointToSegmentDistance2D(double px, double py, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax;
            double dy = by - ay;
            double lenSq = dx * dx + dy * dy;
            if (lenSq <= 1e-12)
                return Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay));
            double t = ((px - ax) * dx + (py - ay) * dy) / lenSq;
            if (t < 0.0) t = 0.0;
            else if (t > 1.0) t = 1.0;
            double projX = ax + t * dx;
            double projY = ay + t * dy;
            return Math.Sqrt((px - projX) * (px - projX) + (py - projY) * (py - projY));
        }

        internal static double DistanceToPolygonBoundary(List<Point2d> poly, double x, double y)
        {
            if (poly == null || poly.Count < 2) return 0.0;
            double best = double.MaxValue;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                double d = PointToSegmentDistance2D(x, y, a.X, a.Y, b.X, b.Y);
                if (d < best) best = d;
            }
            return best;
        }

        private static bool SegmentsProperlyIntersect2D(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
        {
            double rX = bx - ax, rY = by - ay;
            double sX = dx - cx, sY = dy - cy;
            double denom = rX * sY - rY * sX;
            if (Math.Abs(denom) <= 1e-10) return false;
            double qPx = cx - ax, qPy = cy - ay;
            double t = (qPx * sY - qPy * sX) / denom;
            double u = (qPx * rY - qPy * rX) / denom;
            return (t > 1e-4 && t < 1.0 - 1e-4 && u > -1e-4 && u < 1.0 + 1e-4);
        }

        internal static bool IsSegmentInsidePolygon(List<Point2d> poly, double x1, double y1, double x2, double y2)
        {
            if (poly == null || poly.Count < 3) return false;
            for (int k = 1; k <= 5; k++)
            {
                double f = k / 6.0;
                double sx = x1 + (x2 - x1) * f;
                double sy = y1 + (y2 - y1) * f;
                if (!IsPointInPolygon2D(poly, sx, sy)) return false;
            }
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                if (SegmentsProperlyIntersect2D(x1, y1, x2, y2, a.X, a.Y, b.X, b.Y))
                    return false;
            }
            return true;
        }

        internal static void ComputeInteriorVisualCenter(
            List<Point2d> poly,
            double minX,
            double minY,
            double maxX,
            double maxY,
            out double cx,
            out double cy)
        {
            cx = (minX + maxX) * 0.5;
            cy = (minY + maxY) * 0.5;
            if (poly == null || poly.Count < 3) return;

            double spanX = Math.Max(0.1, maxX - minX);
            double spanY = Math.Max(0.1, maxY - minY);
            double bestDist = IsPointInPolygon2D(poly, cx, cy) ? DistanceToPolygonBoundary(poly, cx, cy) : -1.0;
            double bestX = cx, bestY = cy;

            const int gridN = 14;
            for (int iy = 0; iy < gridN; iy++)
            {
                double py = minY + spanY * (iy + 0.5) / gridN;
                for (int ix = 0; ix < gridN; ix++)
                {
                    double px = minX + spanX * (ix + 0.5) / gridN;
                    if (!IsPointInPolygon2D(poly, px, py)) continue;
                    double d = DistanceToPolygonBoundary(poly, px, py);
                    if (d > bestDist)
                    {
                        bestDist = d;
                        bestX = px;
                        bestY = py;
                    }
                }
            }

            // Two local 5x5 refinement levels around the best interior pole
            double stepX = spanX / gridN;
            double stepY = spanY / gridN;
            for (int lvl = 0; lvl < 2; lvl++)
            {
                double curX = bestX, curY = bestY;
                for (int dy = -2; dy <= 2; dy++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        double px = curX + dx * stepX * 0.4;
                        double py = curY + dy * stepY * 0.4;
                        if (!IsPointInPolygon2D(poly, px, py)) continue;
                        double d = DistanceToPolygonBoundary(poly, px, py);
                        if (d > bestDist)
                        {
                            bestDist = d;
                            bestX = px;
                            bestY = py;
                        }
                    }
                }
                stepX *= 0.35;
                stepY *= 0.35;
            }

            if (bestDist < 0.0)
            {
                // Fallback midpoint test along vertex diagonals
                for (int i = 0; i < poly.Count; i++)
                {
                    Point2d a = poly[i];
                    Point2d b = poly[(i + 2) % poly.Count];
                    double mx = (a.X + b.X) * 0.5, my = (a.Y + b.Y) * 0.5;
                    if (IsPointInPolygon2D(poly, mx, my))
                    {
                        bestX = mx; bestY = my;
                        break;
                    }
                }
            }
            cx = bestX;
            cy = bestY;
        }

        internal static void ComputePolygonMetrics(
            List<Point2d> verts,
            bool hasCurves,
            out double areaM2,
            out double perimeterM,
            out double centroidX,
            out double centroidY,
            out double minX,
            out double minY,
            out double maxX,
            out double maxY,
            out bool isRectilinear,
            out bool isCircularLike,
            out double primaryAxisRad)
        {
            areaM2 = 0.0;
            perimeterM = 0.0;
            centroidX = 0.0;
            centroidY = 0.0;
            minX = double.MaxValue;
            minY = double.MaxValue;
            maxX = double.MinValue;
            maxY = double.MinValue;
            isRectilinear = false;
            isCircularLike = false;
            primaryAxisRad = 0.0;

            if (verts == null || verts.Count < 3)
            {
                minX = minY = maxX = maxY = 0.0;
                return;
            }

            int n = verts.Count;
            double area2 = 0.0;
            double sx = 0.0, sy = 0.0;
            double maxEdge = 0.0;
            double cos4 = 0.0, sin4 = 0.0;

            for (int i = 0; i < n; i++)
            {
                Point2d a = verts[i];
                Point2d b = verts[(i + 1) % n];
                if (a.X < minX) minX = a.X;
                if (a.Y < minY) minY = a.Y;
                if (a.X > maxX) maxX = a.X;
                if (a.Y > maxY) maxY = a.Y;

                double cross = a.X * b.Y - b.X * a.Y;
                area2 += cross;
                sx += (a.X + b.X) * cross;
                sy += (a.Y + b.Y) * cross;

                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                perimeterM += len;
                if (len > maxEdge) maxEdge = len;
                if (len > 1e-4)
                {
                    double ang = Math.Atan2(dy, dx);
                    cos4 += len * Math.Cos(4.0 * ang);
                    sin4 += len * Math.Sin(4.0 * ang);
                }
            }

            areaM2 = Math.Abs(area2) * 0.5;
            if (Math.Abs(area2) > 1e-9)
            {
                centroidX = sx / (3.0 * area2);
                centroidY = sy / (3.0 * area2);
            }
            else
            {
                centroidX = (minX + maxX) * 0.5;
                centroidY = (minY + maxY) * 0.5;
            }

            if (Math.Abs(cos4) + Math.Abs(sin4) > 1e-9)
            {
                primaryAxisRad = 0.25 * Math.Atan2(sin4, cos4);
                // Keep axis angle cleanly snapped if practically horizontal/vertical
                if (Math.Abs(primaryAxisRad) < 0.015) primaryAxisRad = 0.0;
            }

            double circularity = (perimeterM > 1e-6) ? (4.0 * Math.PI * areaM2) / (perimeterM * perimeterM) : 0.0;
            isCircularLike = (hasCurves && circularity >= 0.84) || circularity >= 0.92;

            if (!hasCurves && n >= 4)
            {
                bool allOrtho = true;
                for (int i = 0; i < n; i++)
                {
                    Point2d a = verts[i];
                    Point2d b = verts[(i + 1) % n];
                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < 0.03) continue;
                    double rel = Math.Atan2(dy, dx) - primaryAxisRad;
                    double quarter = Math.Round(rel / (Math.PI * 0.5)) * (Math.PI * 0.5);
                    if (Math.Abs(rel - quarter) > 0.065) // > ~3.7 deg
                    {
                        allOrtho = false;
                        break;
                    }
                }
                isRectilinear = allOrtho;
            }
        }

        internal static double ComputeRoomIndexK(double areaM2, double perimeterM, double hm)
        {
            double safeA = Math.Max(0.25, areaM2);
            double safeP = Math.Max(1.0, perimeterM);
            double safeHm = Math.Max(0.5, hm);
            // Generalized ECP / EN / CIBSE Room Index K = 2*A / (P*Hm) — exact for L, U, curved, and rectangular rooms
            return (2.0 * safeA) / (safeP * safeHm);
        }

        internal static void ApplyBeamAndShrFromMetadata(PhotometricProfile p)
        {
            if (p == null) return;
            string up = ((p.CatalogName ?? "") + " " + (p.Manufacturer ?? "") + " " + (p.MountingType ?? "")).ToUpperInvariant();
            if (p.BeamAngleDeg <= 5.0 || Math.Abs(p.BeamAngleDeg - 115.0) < 1e-3)
            {
                if (up.Contains("SPOT") || up.Contains("MR16") || up.Contains("GU10"))
                    p.BeamAngleDeg = 55.0;
                else if (up.Contains("HIGHBAY") || up.Contains("HIGH BAY"))
                    p.BeamAngleDeg = 90.0;
                else if (up.Contains("DOWNLIGHT") || up.Contains("DL_") || up.Contains("BULB"))
                    p.BeamAngleDeg = 90.0;
                else if (up.Contains("PANEL") || up.Contains("TROFFER") || up.Contains("BATTEN") || up.Contains("LINEAR") || up.Contains("CLEANROOM"))
                    p.BeamAngleDeg = 115.0;
            }
            double beamHalfRad = ClampDouble(p.BeamAngleDeg, 20.0, 150.0) * 0.5 * Math.PI / 180.0;
            p.MaxShr = ClampDouble(1.70 * Math.Sin(beamHalfRad), 0.70, 1.55);
            if (up.Contains("SPOT") && p.BeamAngleDeg <= 65.0) p.MaxShr = Math.Min(p.MaxShr, 0.95);
            else if (up.Contains("DOWNLIGHT") && p.MaxShr > 1.25) p.MaxShr = 1.25;
            else if ((up.Contains("PANEL") || up.Contains("BATTEN") || up.Contains("LINEAR")) && p.MaxShr < 1.35 && p.BeamAngleDeg >= 105.0) p.MaxShr = 1.45;
        }

        private sealed class LightingSpacePreset
        {
            public string SpaceCategory;
            public string[] Keywords;
            public double LuxEcp;
            public double LuxEn12464;
            public double MinUniformity;
            public double MaxUgr;
            public double MaxLpdWm2;
            public string DefaultCatalog;
            public string DefaultManufacturer;
            public double DefaultWatts;
            public double DefaultLumens;
            public double WidthM;
            public double LengthM;
            public double HeightM;
        }

        // Extensible building-space lighting table: add new room types (hospital, school, commercial, etc.) as a single entry below.
        // Order matters: more specific rooms (e.g. operating theatre, ICU, corridor, bathroom) appear before broader fallbacks.
        private static readonly LightingSpacePreset[] s_lightingSpacePresets = new LightingSpacePreset[]
        {
            // Circulation & utility must match before room-type keywords (e.g. "ممر الفصول", "حمام عنبر")
            new LightingSpacePreset
            {
                SpaceCategory = "Corridor / Circulation",
                Keywords = new string[] { "corridor", "hallway", "passage", "ممر", "طرقة", "كريدور" },
                LuxEcp = 100.0, LuxEn12464 = 100.0, MinUniformity = 0.40, MaxUgr = 28.0, MaxLpdWm2 = 4.5,
                DefaultCatalog = "LED_DOWNLIGHT_12W", DefaultManufacturer = "Architectural_4000K",
                DefaultWatts = 12.0, DefaultLumens = 1100.0, WidthM = 0.18, LengthM = 0.18, HeightM = 0.07
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Staircase",
                Keywords = new string[] { "stair", "سلم", "درج" },
                LuxEcp = 150.0, LuxEn12464 = 150.0, MinUniformity = 0.40, MaxUgr = 25.0, MaxLpdWm2 = 5.5,
                DefaultCatalog = "LED_DOWNLIGHT_12W", DefaultManufacturer = "Architectural_4000K",
                DefaultWatts = 12.0, DefaultLumens = 1100.0, WidthM = 0.18, LengthM = 0.18, HeightM = 0.07
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Parking / Garage",
                Keywords = new string[] { "parking", "garage", "جراج", "موقف" },
                LuxEcp = 75.0, LuxEn12464 = 75.0, MinUniformity = 0.40, MaxUgr = 25.0, MaxLpdWm2 = 3.0,
                DefaultCatalog = "LED_BATTEN_IP65_36W", DefaultManufacturer = "Industrial_IP65",
                DefaultWatts = 36.0, DefaultLumens = 4000.0, WidthM = 0.15, LengthM = 1.20, HeightM = 0.08
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Restroom / WC",
                Keywords = new string[] { "bath", "toilet", "wc", "restroom", "حمام", "دورة", "دورات مياه", "تواليت" },
                LuxEcp = 150.0, LuxEn12464 = 200.0, MinUniformity = 0.40, MaxUgr = 25.0, MaxLpdWm2 = 6.0,
                DefaultCatalog = "LED_SPOT_IP44_12W", DefaultManufacturer = "Waterproof_IP44",
                DefaultWatts = 12.0, DefaultLumens = 1100.0, WidthM = 0.18, LengthM = 0.18, HeightM = 0.07
            },
            // Hospital / Healthcare (IEC 60364-7-710 & EN 12464-1 Healthcare)
            new LightingSpacePreset
            {
                SpaceCategory = "Hospital / Operating Theatre",
                Keywords = new string[] { "operating", "surgery", "theatre", "عملية", "عمليات", "جراحة" },
                LuxEcp = 1000.0, LuxEn12464 = 1000.0, MinUniformity = 0.70, MaxUgr = 19.0, MaxLpdWm2 = 16.0,
                DefaultCatalog = "LED_PANEL_CLEANROOM_60x60", DefaultManufacturer = "Medical_Cleanroom_IP65",
                DefaultWatts = 48.0, DefaultLumens = 5200.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.07
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Hospital / ICU & Emergency",
                Keywords = new string[] { "icu", "intensive", "recovery", "triage", "emergency", "عناية", "افاقة", "إفاقة", "إنعاش", "طوارئ", "اسعاف", "إسعاف" },
                LuxEcp = 500.0, LuxEn12464 = 500.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 11.5,
                DefaultCatalog = "LED_PANEL_CLEANROOM_60x60", DefaultManufacturer = "Medical_Cleanroom_IP54",
                DefaultWatts = 40.0, DefaultLumens = 4400.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.07
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Hospital / Pharmacy & Sterile",
                Keywords = new string[] { "pharmacy", "steril", "cssd", "صيدلية", "تعقيم" },
                LuxEcp = 500.0, LuxEn12464 = 500.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 11.0,
                DefaultCatalog = "LED_PANEL_CLEANROOM_60x60", DefaultManufacturer = "Medical_Cleanroom_IP54",
                DefaultWatts = 40.0, DefaultLumens = 4400.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.07
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Hospital / Radiology",
                Keywords = new string[] { "xray", "x-ray", "radiology", "mri", "اشعة", "أشعة", "رنين", "مقطعية" },
                LuxEcp = 200.0, LuxEn12464 = 200.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 7.5,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Medical_UGR19_4000K",
                DefaultWatts = 36.0, DefaultLumens = 3800.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Hospital / Nurse Station",
                Keywords = new string[] { "nurse", "nursing", "تمريض", "ممرض" },
                LuxEcp = 300.0, LuxEn12464 = 300.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 9.0,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Commercial_UGR19_4000K",
                DefaultWatts = 36.0, DefaultLumens = 3800.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Hospital / Patient Ward",
                Keywords = new string[] { "ward", "patient", "inpatient", "عنبر", "مرضى", "تنويم", "مريض" },
                LuxEcp = 150.0, LuxEn12464 = 200.0, MinUniformity = 0.50, MaxUgr = 19.0, MaxLpdWm2 = 6.5,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Medical_Comfort_4000K",
                DefaultWatts = 24.0, DefaultLumens = 2600.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Medical / Clinic",
                Keywords = new string[] { "clinic", "hospital", "exam", "عيادة", "كشف", "مستشفى", "فحص" },
                LuxEcp = 500.0, LuxEn12464 = 500.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 11.0,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Medical_UGR19_4000K",
                DefaultWatts = 36.0, DefaultLumens = 3800.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            // School / Educational (EN 12464-1 Educational & ECP)
            new LightingSpacePreset
            {
                SpaceCategory = "School / Art & Drawing",
                Keywords = new string[] { "drawing", "art room", "drafting", "مرسم", "فنية", "رسم هندسي" },
                LuxEcp = 500.0, LuxEn12464 = 750.0, MinUniformity = 0.70, MaxUgr = 19.0, MaxLpdWm2 = 12.0,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Educational_UGR19_4000K",
                DefaultWatts = 40.0, DefaultLumens = 4200.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "School / Library",
                Keywords = new string[] { "library", "reading", "مكتبة", "قراءة", "مطالعة" },
                LuxEcp = 500.0, LuxEn12464 = 500.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 10.5,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Educational_UGR19_4000K",
                DefaultWatts = 36.0, DefaultLumens = 3800.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Laboratory",
                Keywords = new string[] { "lab", "computer", "ict", "science", "معمل", "مختبر", "تحاليل", "حاسب", "كمبيوتر", "علوم", "فيزياء", "كيمياء" },
                LuxEcp = 500.0, LuxEn12464 = 500.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 11.5,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Educational_UGR19_4000K",
                DefaultWatts = 40.0, DefaultLumens = 4200.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "School / Admin & Staff",
                Keywords = new string[] { "teacher", "faculty", "staff", "principal", "admin", "مدرسين", "معلمين", "ادارة", "إدارة", "مدير", "شئون" },
                LuxEcp = 400.0, LuxEn12464 = 500.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 10.0,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Office_UGR19_4000K",
                DefaultWatts = 36.0, DefaultLumens = 3800.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "School / Auditorium & Sports",
                Keywords = new string[] { "auditorium", "gym", "sports", "multipurpose", "مسرح", "صالة رياضية", "أنشطة", "انشطة", "متعدد الأغراض" },
                LuxEcp = 300.0, LuxEn12464 = 300.0, MinUniformity = 0.50, MaxUgr = 22.0, MaxLpdWm2 = 9.0,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Educational_4000K",
                DefaultWatts = 36.0, DefaultLumens = 3800.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Canteen / Dining",
                Keywords = new string[] { "canteen", "cafeteria", "كافتيريا", "كانتين", "مطعم" },
                LuxEcp = 200.0, LuxEn12464 = 200.0, MinUniformity = 0.50, MaxUgr = 22.0, MaxLpdWm2 = 8.0,
                DefaultCatalog = "LED_DOWNLIGHT_18W", DefaultManufacturer = "Architectural_4000K",
                DefaultWatts = 18.0, DefaultLumens = 1800.0, WidthM = 0.24, LengthM = 0.24, HeightM = 0.08
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Classroom",
                Keywords = new string[] { "class", "lecture", "school", "فصل", "محاضرات", "مدرسة" },
                LuxEcp = 300.0, LuxEn12464 = 300.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 9.0,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Educational_UGR19_4000K",
                DefaultWatts = 36.0, DefaultLumens = 3800.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            // Residential & Commercial/Industrial General
            new LightingSpacePreset
            {
                SpaceCategory = "Bedroom",
                Keywords = new string[] { "bed", "نوم" },
                LuxEcp = 150.0, LuxEn12464 = 150.0, MinUniformity = 0.40, MaxUgr = 22.0, MaxLpdWm2 = 6.0,
                DefaultCatalog = "LED_DOWNLIGHT_15W", DefaultManufacturer = "Architectural_Warm_3000K",
                DefaultWatts = 15.0, DefaultLumens = 1500.0, WidthM = 0.22, LengthM = 0.22, HeightM = 0.08
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Living / Reception",
                Keywords = new string[] { "living", "lounge", "صالة", "معيشة", "ريسيبشن" },
                LuxEcp = 200.0, LuxEn12464 = 200.0, MinUniformity = 0.50, MaxUgr = 22.0, MaxLpdWm2 = 7.5,
                DefaultCatalog = "LED_DOWNLIGHT_18W", DefaultManufacturer = "Architectural_Neutral_4000K",
                DefaultWatts = 18.0, DefaultLumens = 1800.0, WidthM = 0.24, LengthM = 0.24, HeightM = 0.08
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Lobby / Entrance",
                Keywords = new string[] { "lobby", "reception", "entrance", "foyer", "بهو", "استقبال", "مدخل", "موزع" },
                LuxEcp = 200.0, LuxEn12464 = 200.0, MinUniformity = 0.50, MaxUgr = 22.0, MaxLpdWm2 = 8.0,
                DefaultCatalog = "LED_DOWNLIGHT_18W", DefaultManufacturer = "Architectural_Neutral_4000K",
                DefaultWatts = 18.0, DefaultLumens = 1800.0, WidthM = 0.24, LengthM = 0.24, HeightM = 0.08
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Kitchen / Pantry",
                Keywords = new string[] { "kitchen", "pantry", "مطبخ", "أوفيس" },
                LuxEcp = 300.0, LuxEn12464 = 500.0, MinUniformity = 0.60, MaxUgr = 22.0, MaxLpdWm2 = 9.0,
                DefaultCatalog = null, DefaultManufacturer = null,
                DefaultWatts = 0, DefaultLumens = 0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Meeting Room",
                Keywords = new string[] { "meeting", "conf", "board", "اجتماعات", "مؤتمرات" },
                LuxEcp = 500.0, LuxEn12464 = 500.0, MinUniformity = 0.60, MaxUgr = 19.0, MaxLpdWm2 = 10.5,
                DefaultCatalog = "LED_PANEL_UGR19_60x60", DefaultManufacturer = "Office_UGR19_4000K",
                DefaultWatts = 36.0, DefaultLumens = 3800.0, WidthM = 0.60, LengthM = 0.60, HeightM = 0.06
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Warehouse / Storage",
                Keywords = new string[] { "warehouse", "store", "storage", "مخزن", "مستودع" },
                LuxEcp = 150.0, LuxEn12464 = 150.0, MinUniformity = 0.40, MaxUgr = 25.0, MaxLpdWm2 = 6.0,
                DefaultCatalog = "LED_HIGHBAY_100W", DefaultManufacturer = "Industrial_4000K",
                DefaultWatts = 100.0, DefaultLumens = 13000.0, WidthM = 0.35, LengthM = 0.35, HeightM = 0.15
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Workshop / Industrial",
                Keywords = new string[] { "workshop", "factory", "ورشة", "مصنع" },
                LuxEcp = 300.0, LuxEn12464 = 300.0, MinUniformity = 0.60, MaxUgr = 22.0, MaxLpdWm2 = 9.5,
                DefaultCatalog = "LED_BATTEN_IP65_36W", DefaultManufacturer = "Industrial_IP65",
                DefaultWatts = 36.0, DefaultLumens = 4000.0, WidthM = 0.15, LengthM = 1.20, HeightM = 0.08
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Retail / Showroom",
                Keywords = new string[] { "shop", "retail", "showroom", "محل", "معرض" },
                LuxEcp = 300.0, LuxEn12464 = 300.0, MinUniformity = 0.50, MaxUgr = 22.0, MaxLpdWm2 = 12.0,
                DefaultCatalog = "LED_DOWNLIGHT_24W", DefaultManufacturer = "Commercial_4000K",
                DefaultWatts = 24.0, DefaultLumens = 2500.0, WidthM = 0.25, LengthM = 0.25, HeightM = 0.08
            },
            new LightingSpacePreset
            {
                SpaceCategory = "Electrical / Switchgear Room",
                Keywords = new string[] { "mdb", "elec", "panel", "switchgear", "ips", "كهرباء", "لوحات" },
                LuxEcp = 200.0, LuxEn12464 = 200.0, MinUniformity = 0.50, MaxUgr = 25.0, MaxLpdWm2 = 7.5,
                DefaultCatalog = "LED_BATTEN_IP65_36W", DefaultManufacturer = "Industrial_IP65",
                DefaultWatts = 36.0, DefaultLumens = 4000.0, WidthM = 0.15, LengthM = 1.20, HeightM = 0.08
            }
        };

        private static LightingSpacePreset FindLightingPresetByRoomName(string roomName)
        {
            string rn = (roomName ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(rn)) return null;
            for (int i = 0; i < s_lightingSpacePresets.Length; i++)
            {
                LightingSpacePreset preset = s_lightingSpacePresets[i];
                for (int k = 0; k < preset.Keywords.Length; k++)
                {
                    if (rn.Contains(preset.Keywords[k]))
                        return preset;
                }
            }
            return null;
        }

        private static LightingStandardRule ResolveLightingStandard(string roomName, string standardPref, double? explicitTargetLux)
        {
            string std = (standardPref ?? "ECP").Trim().ToUpperInvariant();
            if (std != "EN12464" && std != "CIBSE" && std != "ECP") std = "ECP";

            LightingStandardRule rule = new LightingStandardRule
            {
                SpaceCategory = "General / Office",
                StandardCode = std,
                TargetLux = (std == "EN12464") ? 500.0 : 400.0,
                MinUniformity = 0.60,
                MaxUgr = 19.0,
                MaxLpdWm2 = 10.0
            };

            LightingSpacePreset preset = FindLightingPresetByRoomName(roomName);
            if (preset != null)
            {
                rule.SpaceCategory = preset.SpaceCategory;
                rule.TargetLux = (std == "EN12464") ? preset.LuxEn12464 : preset.LuxEcp;
                rule.MinUniformity = preset.MinUniformity;
                rule.MaxUgr = preset.MaxUgr;
                rule.MaxLpdWm2 = preset.MaxLpdWm2;
            }

            if (explicitTargetLux.HasValue && explicitTargetLux.Value > 1.0)
                rule.TargetLux = explicitTargetLux.Value;

            return rule;
        }

        private static void FinalizePhotometricCurveStats(PhotometricProfile p)
        {
            if (p == null) return;
            if (p.CandelaMatrix == null || p.VerticalAngles == null || p.HorizontalAngles == null ||
                p.VerticalAngles.Length < 2 || p.HorizontalAngles.Length < 1)
            {
                ApplyBeamAndShrFromMetadata(p);
                return;
            }
            int nH = p.HorizontalAngles.Length;
            int nV = p.VerticalAngles.Length;
            double downFlux = 0.0;
            double totFlux = 0.0;
            double[] avgCdByV = new double[nV];

            for (int th = 0; th < nV; th++)
            {
                double sumCd = 0.0;
                for (int phi = 0; phi < nH; phi++)
                    sumCd += p.CandelaMatrix[phi, th];
                avgCdByV[th] = sumCd / Math.Max(1, nH);

                double thRad = p.VerticalAngles[th] * Math.PI / 180.0;
                double dTh = (th + 1 < nV
                    ? Math.Abs(p.VerticalAngles[th + 1] - p.VerticalAngles[th])
                    : Math.Abs(p.VerticalAngles[th] - p.VerticalAngles[th - 1])) * Math.PI / 180.0;
                double dFlux = avgCdByV[th] * 2.0 * Math.PI * Math.Sin(thRad) * Math.Max(0.005, dTh);
                totFlux += dFlux;
                if (p.VerticalAngles[th] <= 90.0) downFlux += dFlux;
            }
            if (totFlux > 1e-6)
                p.DownwardFraction = ClampDouble(downFlux / totFlux, 0.10, 1.0);

            double iPeak = 0.0;
            for (int th = 0; th < nV; th++)
            {
                if (p.VerticalAngles[th] <= 35.0 && avgCdByV[th] > iPeak)
                    iPeak = avgCdByV[th];
            }
            if (iPeak > 1e-6)
            {
                double halfPeak = iPeak * 0.5;
                double halfAngle = 57.5;
                for (int th = 1; th < nV; th++)
                {
                    if (avgCdByV[th - 1] >= halfPeak && avgCdByV[th] <= halfPeak)
                    {
                        double spanCd = Math.Max(1e-6, avgCdByV[th - 1] - avgCdByV[th]);
                        double frac = (avgCdByV[th - 1] - halfPeak) / spanCd;
                        halfAngle = p.VerticalAngles[th - 1] + frac * (p.VerticalAngles[th] - p.VerticalAngles[th - 1]);
                        break;
                    }
                }
                p.BeamAngleDeg = ClampDouble(halfAngle * 2.0, 20.0, 150.0);
            }
            ApplyBeamAndShrFromMetadata(p);
        }

        private static PhotometricProfile ParsePhotometricFile(string filePath, double fallbackLumens, double fallbackWatts, string fallbackName)
        {
            PhotometricProfile p = new PhotometricProfile
            {
                TotalLumens = fallbackLumens > 0 ? fallbackLumens : 3600.0,
                Watts = fallbackWatts > 0 ? fallbackWatts : 36.0,
                CatalogName = string.IsNullOrWhiteSpace(fallbackName) ? "LED_PANEL_60x60" : fallbackName,
                SpecSource = "preset"
            };
            ApplyBeamAndShrFromMetadata(p);
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return p;

            p.SourceFile = filePath;
            p.SpecSource = "ies_file";
            string ext = Path.GetExtension(filePath).Trim().ToLowerInvariant();
            string[] rawLines = File.ReadAllLines(filePath);

            if (ext == ".ldt")
            {
                // EULUMDAT format
                if (rawLines.Length >= 25)
                {
                    p.Manufacturer = (rawLines[0] ?? "").Trim();
                    if (string.IsNullOrEmpty(p.Manufacturer)) p.Manufacturer = "EULUMDAT";
                    string lName = (rawLines.Length > 8 ? rawLines[8] : "").Trim();
                    if (!string.IsNullOrEmpty(lName)) p.CatalogName = lName;

                    int mc = 1, ng = 1;
                    int.TryParse((rawLines[3] ?? "1").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out mc);
                    int.TryParse((rawLines[5] ?? "1").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out ng);
                    double lenMm = 600, widMm = 600;
                    double.TryParse((rawLines[12] ?? "600").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out lenMm);
                    double.TryParse((rawLines[13] ?? "600").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out widMm);
                    if (lenMm > 10) p.LengthM = lenMm / 1000.0;
                    if (widMm > 10) p.WidthM = widMm / 1000.0;

                    double lm = 0, wt = 0;
                    if (rawLines.Length > 28) double.TryParse(rawLines[28].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out lm);
                    if (rawLines.Length > 29) double.TryParse(rawLines[29].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out wt);
                    if (lm > 10) p.TotalLumens = lm;
                    if (wt > 0.5) p.Watts = wt;

                    int tokIdx = 42;
                    List<string> numTokens = new List<string>();
                    for (int li = 42; li < rawLines.Length; li++)
                    {
                        string[] parts = (rawLines[li] ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        for (int pi = 0; pi < parts.Length; pi++) numTokens.Add(parts[pi]);
                    }
                    if (numTokens.Count >= mc + ng && tokIdx > 0)
                    {
                        double[] phis = new double[Math.Max(1, mc)];
                        int ti = 0;
                        for (int i = 0; i < mc && ti < numTokens.Count; i++, ti++)
                            double.TryParse(numTokens[ti], NumberStyles.Any, CultureInfo.InvariantCulture, out phis[i]);
                        double[] thetas = new double[Math.Max(1, ng)];
                        for (int i = 0; i < ng && ti < numTokens.Count; i++, ti++)
                            double.TryParse(numTokens[ti], NumberStyles.Any, CultureInfo.InvariantCulture, out thetas[i]);

                        double[,] cd = new double[mc, ng];
                        double scaleKlm = p.TotalLumens / 1000.0;
                        for (int phi = 0; phi < mc; phi++)
                        {
                            for (int th = 0; th < ng && ti < numTokens.Count; th++, ti++)
                            {
                                double val = 0;
                                double.TryParse(numTokens[ti], NumberStyles.Any, CultureInfo.InvariantCulture, out val);
                                cd[phi, th] = val * scaleKlm;
                            }
                        }
                        p.HorizontalAngles = phis;
                        p.VerticalAngles = thetas;
                        p.CandelaMatrix = cd;
                        FinalizePhotometricCurveStats(p);
                    }
                }
                return p;
            }

            // Standard LM-63 .ies format
            int tiltIdx = -1;
            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = (rawLines[i] ?? "").Trim();
                if (line.StartsWith("[MANUFAC]", StringComparison.OrdinalIgnoreCase))
                    p.Manufacturer = line.Substring(9).Trim();
                else if (line.StartsWith("[LUMCAT]", StringComparison.OrdinalIgnoreCase))
                    p.CatalogName = line.Substring(8).Trim();
                else if (line.StartsWith("[LUMINAIRE]", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(p.CatalogName))
                    p.CatalogName = line.Substring(11).Trim();
                else if (line.StartsWith("TILT=", StringComparison.OrdinalIgnoreCase))
                {
                    tiltIdx = i;
                    break;
                }
            }
            if (tiltIdx < 0) return p;

            int dataStart = tiltIdx + 1;
            if (!rawLines[tiltIdx].Trim().Equals("TILT=NONE", StringComparison.OrdinalIgnoreCase))
                dataStart = tiltIdx + 5;

            List<double> nums = new List<double>();
            for (int i = dataStart; i < rawLines.Length; i++)
            {
                string[] parts = Regex.Split((rawLines[i] ?? "").Trim(), @"[\s,]+");
                for (int k = 0; k < parts.Length; k++)
                {
                    double v;
                    if (!string.IsNullOrEmpty(parts[k]) && double.TryParse(parts[k], NumberStyles.Any, CultureInfo.InvariantCulture, out v))
                        nums.Add(v);
                }
            }

            // Header has 13 numeric parameters before angles/candela values
            if (nums.Count >= 15)
            {
                int numLamps = Math.Max(1, (int)Math.Round(nums[0]));
                double lmPerLamp = nums[1];
                double mult = nums[2] > 0 ? nums[2] : 1.0;
                int nVert = Math.Max(1, (int)Math.Round(nums[3]));
                int nHoriz = Math.Max(1, (int)Math.Round(nums[4]));
                int unitType = (int)Math.Round(nums[6]); // 1=feet, 2=meters
                double wVal = nums[7];
                double lVal = nums[8];
                double hVal = nums[9];
                double ballast = nums[10] > 0 ? nums[10] : 1.0;
                double future = nums[11] > 0 ? nums[11] : 1.0;
                double watts = nums[12];

                if (lmPerLamp > 0) p.TotalLumens = numLamps * lmPerLamp * ballast * future;
                if (watts > 0) p.Watts = watts;
                double uScale = (unitType == 1) ? 0.3048 : 1.0;
                if (wVal > 0) p.WidthM = wVal * uScale;
                if (lVal > 0) p.LengthM = lVal * uScale;
                if (hVal > 0) p.HeightM = hVal * uScale;

                int expectedLen = 13 + nVert + nHoriz + (nVert * nHoriz);
                if (nums.Count >= expectedLen)
                {
                    int cursor = 13;
                    double[] vAng = new double[nVert];
                    for (int i = 0; i < nVert; i++) vAng[i] = nums[cursor++];
                    double[] hAng = new double[nHoriz];
                    for (int i = 0; i < nHoriz; i++) hAng[i] = nums[cursor++];

                    double[,] cd = new double[nHoriz, nVert];
                    for (int phi = 0; phi < nHoriz; phi++)
                    {
                        for (int th = 0; th < nVert; th++)
                            cd[phi, th] = nums[cursor++] * mult * ballast * future;
                    }
                    p.VerticalAngles = vAng;
                    p.HorizontalAngles = hAng;
                    p.CandelaMatrix = cd;
                    FinalizePhotometricCurveStats(p);
                }
            }
            return p;
        }

        private static double SampleCandela(PhotometricProfile p, double thetaDeg, double phiDeg)
        {
            return SampleCandela(p, thetaDeg, phiDeg, 0.0);
        }

        internal static double SampleCandela(PhotometricProfile p, double thetaDeg, double phiDeg, double fixtureRotDeg)
        {
            if (p.CandelaMatrix == null || p.VerticalAngles == null || p.HorizontalAngles == null || p.VerticalAngles.Length == 0)
            {
                // Flux-conserving cosine-power distribution: integral over lower hemisphere = TotalLumens * DownwardFraction
                if (thetaDeg >= 90.0) return 0.0;
                double thRad = thetaDeg * Math.PI / 180.0;
                double halfRad = ClampDouble(p.BeamAngleDeg, 20.0, 150.0) * 0.5 * Math.PI / 180.0;
                double nPow = ClampDouble(Math.Log(0.5) / Math.Log(Math.Max(0.05, Math.Cos(halfRad))), 0.85, 10.0);
                double fd = ClampDouble(p.DownwardFraction, 0.20, 1.0);
                double iPeak = ((nPow + 1.0) * p.TotalLumens * fd) / (2.0 * Math.PI);
                return iPeak * Math.Pow(Math.Max(0.0, Math.Cos(thRad)), nPow);
            }

            double[] vAng = p.VerticalAngles;
            double[] hAng = p.HorizontalAngles;
            double phi = (phiDeg - fixtureRotDeg) % 360.0;
            if (phi < 0) phi += 360.0;
            if (hAng.Length > 1 && hAng[hAng.Length - 1] <= 90.5 && phi > 90.0)
            {
                phi = phi % 180.0;
                if (phi > 90.0) phi = 180.0 - phi;
            }
            else if (hAng.Length > 1 && hAng[hAng.Length - 1] <= 180.5 && phi > 180.0)
            {
                phi = 360.0 - phi;
            }

            int v0 = 0, v1 = 0;
            double vt = 0;
            for (int i = 0; i < vAng.Length - 1; i++)
            {
                if (thetaDeg >= vAng[i] && thetaDeg <= vAng[i + 1])
                {
                    v0 = i; v1 = i + 1;
                    double span = vAng[v1] - vAng[v0];
                    vt = span > 1e-6 ? (thetaDeg - vAng[v0]) / span : 0.0;
                    break;
                }
                if (i == vAng.Length - 2 && thetaDeg > vAng[vAng.Length - 1])
                    v0 = v1 = vAng.Length - 1;
            }

            int h0 = 0, h1 = 0;
            double ht = 0;
            for (int i = 0; i < hAng.Length - 1; i++)
            {
                if (phi >= hAng[i] && phi <= hAng[i + 1])
                {
                    h0 = i; h1 = i + 1;
                    double span = hAng[h1] - hAng[h0];
                    ht = span > 1e-6 ? (phi - hAng[h0]) / span : 0.0;
                    break;
                }
                if (i == hAng.Length - 2 && phi > hAng[hAng.Length - 1])
                    h0 = h1 = hAng.Length - 1;
            }

            double c00 = p.CandelaMatrix[h0, v0];
            double c01 = p.CandelaMatrix[h0, v1];
            double c10 = p.CandelaMatrix[h1, v0];
            double c11 = p.CandelaMatrix[h1, v1];
            double c0 = c00 + (c01 - c00) * vt;
            double c1 = c10 + (c11 - c10) * vt;
            return Math.Max(0.0, c0 + (c1 - c0) * ht);
        }

        private static double EstimateUtilizationFactor(double roomIndexK, double reflCeil, double reflWall, double reflFloor, double downFraction)
        {
            return EstimateUtilizationFactor(roomIndexK, reflCeil, reflWall, reflFloor, downFraction, 115.0, 0.0, 0.80, 2.20);
        }

        internal static double EstimateUtilizationFactor(
            double roomIndexK,
            double reflCeil,
            double reflWall,
            double reflFloor,
            double downFraction,
            double beamAngleDeg,
            double ceilingCavityDepthM,
            double workplaneM,
            double hm)
        {
            double k = ClampDouble(roomIndexK, 0.35, 6.0);
            double rcr = 5.0 / k;
            double rc = ClampDouble(reflCeil, 0.05, 0.90);
            double rw = ClampDouble(reflWall, 0.05, 0.85);
            double rf = ClampDouble(reflFloor, 0.02, 0.50);
            double fd = ClampDouble(downFraction, 0.20, 1.0);
            double safeHm = Math.Max(0.5, hm);

            // Effective cavity reflectances (IESNA / CIBSE Zonal Cavity approximation)
            double rhoCc = rc;
            if (ceilingCavityDepthM > 0.05)
            {
                double ccr = rcr * (ceilingCavityDepthM / safeHm);
                rhoCc = rc / (1.0 + 0.14 * ccr * (1.0 - rw));
            }
            double fcr = rcr * (ClampDouble(workplaneM, 0.0, 1.5) / safeHm);
            double rhoFc = rf / (1.0 + 0.14 * fcr * (1.0 - rw));

            // CIBSE BZ-calibrated Direct Ratio D_R(K, beamAngle)
            double halfRad = ClampDouble(beamAngleDeg, 20.0, 150.0) * 0.5 * Math.PI / 180.0;
            double beamShape = 0.38 + 0.65 * Math.Pow(Math.Max(0.1, Math.Cos(halfRad)), 1.5);
            double directRatio = ClampDouble(1.0 - Math.Exp(-beamShape * Math.Pow(k, 0.78)), 0.18, 0.96);

            // Sumpner Zonal Cavity Transfer (Direct + Wall/Ceiling/Floor Inter-reflection)
            double eDirRatio = fd * directRatio;
            double wallFirstBounce = fd * (1.0 - directRatio);
            double upFlux = Math.Max(0.0, 1.0 - fd);
            double areaRatioWalls = 2.0 / k; // (P * Hm) / A = 2 / K
            double totalAreaFactor = 2.0 + areaRatioWalls;
            double rhoAvg = ClampDouble((rhoCc + rhoFc + areaRatioWalls * rw) / totalAreaFactor, 0.05, 0.85);
            double ref1 = wallFirstBounce * rw + upFlux * rhoCc + eDirRatio * rhoFc;
            double eIndRatio = ref1 / (totalAreaFactor * Math.Max(0.15, 1.0 - rhoAvg));

            // Real luminaire optical housing losses when synthetic preset (~0.92 LOR vs 1.0 raw flux)
            double cu = ClampDouble(eDirRatio + eIndRatio, 0.22, 0.90);
            return cu;
        }

        private static ObjectId EnsureLuminaireBlockDef(Database db, Transaction tr, BlockTable bt, string blockName, double widthInUnits, double lengthInUnits)
        {
            if (bt.Has(blockName)) return bt[blockName];

            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = blockName;
            string bnUp = (blockName ?? "").ToUpperInvariant();
            bool isRoundSpot = bnUp.Contains("DOWNLIGHT") || bnUp.Contains("SPOT") || bnUp.Contains("DL_") || bnUp.Contains("BULB");

            if (isRoundSpot)
            {
                double rOuter = Math.Max(1e-3, Math.Min(widthInUnits, lengthInUnits) * 0.5);
                Circle outer = new Circle(Point3d.Origin, Vector3d.ZAxis, rOuter);
                outer.ColorIndex = 0;
                btr.AppendEntity(outer);

                Circle inner = new Circle(Point3d.Origin, Vector3d.ZAxis, rOuter * 0.55);
                inner.ColorIndex = 0;
                btr.AppendEntity(inner);

                if (bnUp.Contains("IP44") || bnUp.Contains("WP"))
                {
                    Line c1 = new Line(new Point3d(-rOuter, 0, 0), new Point3d(rOuter, 0, 0));
                    c1.ColorIndex = 0;
                    Line c2 = new Line(new Point3d(0, -rOuter, 0), new Point3d(0, rOuter, 0));
                    c2.ColorIndex = 0;
                    btr.AppendEntity(c1);
                    btr.AppendEntity(c2);
                }
            }
            else
            {
                double hw = Math.Max(1e-3, widthInUnits * 0.5);
                double hl = Math.Max(1e-3, lengthInUnits * 0.5);

                Polyline rect = new Polyline();
                rect.AddVertexAt(0, new Point2d(-hl, -hw), 0, 0, 0);
                rect.AddVertexAt(1, new Point2d(hl, -hw), 0, 0, 0);
                rect.AddVertexAt(2, new Point2d(hl, hw), 0, 0, 0);
                rect.AddVertexAt(3, new Point2d(-hl, hw), 0, 0, 0);
                rect.Closed = true;
                rect.ColorIndex = 0; // ByBlock
                btr.AppendEntity(rect);

                Line d1 = new Line(new Point3d(-hl, -hw, 0), new Point3d(hl, hw, 0));
                d1.ColorIndex = 0;
                Line d2 = new Line(new Point3d(-hl, hw, 0), new Point3d(hl, -hw, 0));
                d2.ColorIndex = 0;
                btr.AppendEntity(d1);
                btr.AppendEntity(d2);
            }

            bt.UpgradeOpen();
            ObjectId defId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);
            return defId;
        }

        private static PhotometricProfile BuildPhotometricProfileFromLegendSpec(
            ProjectLegendSpecItem leg,
            PhotometricProfile basePhot,
            double? explicitWatts,
            double? explicitLumens)
        {
            if (leg == null) return basePhot;

            double watts = (explicitWatts.HasValue && explicitWatts.Value > 0.1)
                ? explicitWatts.Value
                : (leg.Watt.HasValue && leg.Watt.Value > 0.1
                    ? leg.Watt.Value
                    : (leg.Va.HasValue && leg.Va.Value > 0.1
                        ? leg.Va.Value * (leg.PowerFactor ?? 0.90)
                        : (basePhot != null ? basePhot.Watts : 18.0)));

            bool lumEstimated = false;
            double lumens;
            if (explicitLumens.HasValue && explicitLumens.Value > 1.0)
            {
                lumens = explicitLumens.Value;
            }
            else if (leg.Lumens.HasValue && leg.Lumens.Value > 10.0)
            {
                lumens = leg.Lumens.Value;
            }
            else
            {
                double eff = (leg.EfficacyLmW.HasValue && leg.EfficacyLmW.Value >= 30.0) ? leg.EfficacyLmW.Value : 100.0;
                lumens = Math.Round(watts * eff, 0);
                lumEstimated = true;
            }

            PhotometricProfile p = null;
            if (!string.IsNullOrWhiteSpace(leg.IesPath) && File.Exists(leg.IesPath))
            {
                p = ParsePhotometricFile(leg.IesPath, lumens, watts, leg.BlockName);
                p.SpecSource = "legend_ies";
            }
            else
            {
                p = new PhotometricProfile
                {
                    CatalogName = string.IsNullOrWhiteSpace(leg.BlockName) ? "LEGEND_LUMINAIRE" : leg.BlockName,
                    Manufacturer = string.IsNullOrWhiteSpace(leg.Description) ? "Project_Legend" : leg.Description,
                    Watts = watts,
                    TotalLumens = lumens,
                    WidthM = leg.WidthM ?? (watts <= 15.0 ? 0.18 : 0.60),
                    LengthM = leg.LengthM ?? (watts <= 15.0 ? 0.18 : 0.60),
                    HeightM = leg.HeightM ?? 0.06,
                    DownwardFraction = 0.92,
                    BeamAngleDeg = leg.BeamAngleDeg ?? 115.0,
                    SpecSource = lumEstimated ? "legend_estimated_lumens" : "legend",
                    LumensEstimated = lumEstimated
                };
            }

            p.LegendTag = leg.LegendTag ?? "";
            p.IpRating = leg.IpRating ?? "";
            p.CctKelvin = leg.CctKelvin;
            if (!string.IsNullOrWhiteSpace(leg.MountingType)) p.MountingType = leg.MountingType;
            if (leg.BeamAngleDeg.HasValue && p.CandelaMatrix == null) p.BeamAngleDeg = leg.BeamAngleDeg.Value;
            ApplyBeamAndShrFromMetadata(p);
            return p;
        }

        private static PhotometricProfile ResolveSpaceAppropriatePhotometry(
            LightingStandardRule rule,
            PhotometricProfile basePhot,
            bool autoSelectFixture)
        {
            if (!autoSelectFixture || rule == null) return basePhot;
            for (int i = 0; i < s_lightingSpacePresets.Length; i++)
            {
                LightingSpacePreset preset = s_lightingSpacePresets[i];
                if (string.Equals(preset.SpaceCategory, rule.SpaceCategory, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(preset.DefaultCatalog))
                {
                    PhotometricProfile p = new PhotometricProfile
                    {
                        CatalogName = preset.DefaultCatalog,
                        Manufacturer = preset.DefaultManufacturer,
                        Watts = preset.DefaultWatts,
                        TotalLumens = preset.DefaultLumens,
                        WidthM = preset.WidthM,
                        LengthM = preset.LengthM,
                        HeightM = preset.HeightM,
                        SpecSource = "space_preset"
                    };
                    ApplyBeamAndShrFromMetadata(p);
                    return p;
                }
            }
            return basePhot;
        }

        private static List<RoomPolygonInfo> ExtractClosedRoomsFromModelSpace(
            Document doc,
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            Dictionary<string, bool> layerHiddenFlags,
            double unitsPerM,
            Dictionary<string, object> args)
        {
            List<string> ignoredAvailable;
            return ExtractClosedRoomsFromModelSpace(doc, db, ms, tr, layerHiddenFlags, unitsPerM, args, out ignoredAvailable, null);
        }

        private static List<RoomPolygonInfo> ExtractClosedRoomsFromModelSpace(
            Document doc,
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            Dictionary<string, bool> layerHiddenFlags,
            double unitsPerM,
            Dictionary<string, object> args,
            out List<string> allDetectedNames)
        {
            return ExtractClosedRoomsFromModelSpace(doc, db, ms, tr, layerHiddenFlags, unitsPerM, args, out allDetectedNames, null);
        }

        private static RoomPolygonInfo BuildRoomInfoFromVertices(
            string handle,
            string layerName,
            List<Point2d> vertsM,
            bool hasCurves,
            bool isCircHint,
            double knownAreaM2,
            double knownPerimM)
        {
            double compArea, compPerim, cenX, cenY, minX, minY, maxX, maxY, axisRad;
            bool isRect, isCirc;
            ComputePolygonMetrics(
                vertsM, hasCurves,
                out compArea, out compPerim, out cenX, out cenY,
                out minX, out minY, out maxX, out maxY,
                out isRect, out isCirc, out axisRad);

            double finalArea = knownAreaM2 > 1e-4 ? knownAreaM2 : compArea;
            double finalPerim = knownPerimM > 1e-4 ? knownPerimM : compPerim;
            double visX, visY;
            ComputeInteriorVisualCenter(vertsM, minX, minY, maxX, maxY, out visX, out visY);

            return new RoomPolygonInfo
            {
                Handle = handle ?? "",
                LayerName = layerName ?? "",
                VerticesM = vertsM,
                AreaM2 = finalArea,
                PerimeterM = finalPerim,
                MinXm = minX,
                MinYm = minY,
                MaxXm = maxX,
                MaxYm = maxY,
                CentroidXm = cenX,
                CentroidYm = cenY,
                VisualCenterXm = visX,
                VisualCenterYm = visY,
                HasCurves = hasCurves,
                IsCircularLike = isCircHint || isCirc,
                IsRectilinear = isRect,
                PrimaryAxisRad = axisRad
            };
        }

        private static List<RoomPolygonInfo> ExtractClosedRoomsFromModelSpace(
            Document doc,
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            Dictionary<string, bool> layerHiddenFlags,
            double unitsPerM,
            Dictionary<string, object> args,
            out List<string> allDetectedNames,
            DocumentRoomAndTextSnapshot prebuiltSnap)
        {
            allDetectedNames = new List<string>();
            string roomLayerFilter = GetStr(args, "room_layer") ?? GetStr(args, "layer_filter");
            bool selectedOnly = GetBool(args, "selected_only", false);
            List<string> explicitHandles = ExtractStringListArg(args, "handles");
            List<string> requestedRoomNames = ExtractStringListArg(args, "room_names");
            string singleRoomName = GetStr(args, "room_name");
            if (!string.IsNullOrWhiteSpace(singleRoomName)) requestedRoomNames.Add(singleRoomName.Trim());
            bool explicitTargeting = selectedOnly || explicitHandles.Count > 0 || !string.IsNullOrWhiteSpace(roomLayerFilter);

            bool needExcluded = explicitHandles.Count > 0 ||
                (!string.IsNullOrWhiteSpace(roomLayerFilter) && IsExcludedArchitecturalBoundaryLayer(roomLayerFilter));

            DocumentRoomAndTextSnapshot snap = prebuiltSnap;
            if (snap == null || (needExcluded && !snap.IncludeExcludedBoundaries))
            {
                snap = GetOrBuildRoomAndTextSnapshot(
                    doc, db, ms, tr, layerHiddenFlags, IsExcludedArchitecturalBoundaryLayer, needExcluded);
            }

            double effUnitsPerM = (unitsPerM > 1e-9) ? unitsPerM : (snap.UnitsPerM > 1e-9 ? snap.UnitsPerM : 1000.0);

            HashSet<string> targetSet = new HashSet<string>(explicitHandles, StringComparer.OrdinalIgnoreCase);
            if (selectedOnly && explicitHandles.Count == 0)
            {
                List<string> sel = GetSelectedHandleStrings(doc);
                for (int i = 0; i < sel.Count; i++) targetSet.Add(sel[i]);
            }

            // O(k) handle lookup for selected points instead of full ModelSpace rescan
            List<Point2d> selectedPointsM = new List<Point2d>();
            if (selectedOnly && targetSet.Count > 0)
            {
                foreach (string sh in targetSet)
                {
                    long hv;
                    if (!long.TryParse(sh, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hv)) continue;
                    ObjectId oid;
                    if (!db.TryGetObjectId(new Handle(hv), out oid) || oid.IsNull || oid.IsErased) continue;
                    Entity selEnt = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (selEnt == null || selEnt.IsErased || selEnt is Polyline || selEnt is Circle || selEnt is Ellipse || selEnt is Spline)
                        continue;
                    try
                    {
                        Extents3d selEx = selEnt.GeometricExtents;
                        if (IsFiniteBounds(selEx))
                            selectedPointsM.Add(new Point2d(((selEx.MinPoint.X + selEx.MaxPoint.X) * 0.5) / effUnitsPerM, ((selEx.MinPoint.Y + selEx.MaxPoint.Y) * 0.5) / effUnitsPerM));
                    }
                    catch (System.Exception __swallowed2) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:SelPt", __swallowed2); }
                }
            }

            List<RoomPolygonInfo> rooms = new List<RoomPolygonInfo>();
            List<RoomPolygonInfo> allRoomsCandidate = new List<RoomPolygonInfo>();

            for (int ci = 0; ci < snap.CandidateRooms.Count; ci++)
            {
                CachedRawRoomPoly cand = snap.CandidateRooms[ci];
                if (!string.IsNullOrWhiteSpace(roomLayerFilter))
                {
                    if (!MatchesPatternOrSubstring(cand.LayerName ?? "", roomLayerFilter)) continue;
                }
                else if (explicitHandles.Count == 0)
                {
                    if (IsExcludedArchitecturalBoundaryLayer(cand.LayerName)) continue;
                }

                double areaM2 = cand.AreaRaw / (effUnitsPerM * effUnitsPerM);
                if (areaM2 < 0.8 || areaM2 > 25000.0) continue;

                List<Point2d> vertsM = new List<Point2d>(cand.VerticesRaw.Count);
                for (int vi = 0; vi < cand.VerticesRaw.Count; vi++)
                    vertsM.Add(new Point2d(cand.VerticesRaw[vi].X / effUnitsPerM, cand.VerticesRaw[vi].Y / effUnitsPerM));

                RoomPolygonInfo rm = BuildRoomInfoFromVertices(
                    cand.Handle,
                    cand.LayerName,
                    vertsM,
                    cand.HasCurves,
                    cand.IsCircularLike,
                    areaM2,
                    cand.PerimeterRaw / effUnitsPerM);
                allRoomsCandidate.Add(rm);

                if (explicitHandles.Count > 0 && !targetSet.Contains(rm.Handle)) continue;
                if (selectedOnly && !targetSet.Contains(rm.Handle)) continue;
                rooms.Add(rm);
            }

            // If selectedOnly was true and user clicked a lamp/label inside a room instead of the room border, resolve enclosing rooms!
            if (selectedOnly && rooms.Count == 0 && selectedPointsM.Count > 0 && allRoomsCandidate.Count > 0)
            {
                HashSet<string> matchedHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int sp = 0; sp < selectedPointsM.Count; sp++)
                {
                    RoomPolygonInfo bestEnclosing = null;
                    for (int ri = 0; ri < allRoomsCandidate.Count; ri++)
                    {
                        RoomPolygonInfo cand = allRoomsCandidate[ri];
                        if (IsPointInPolygon2D(cand.VerticesM, selectedPointsM[sp].X, selectedPointsM[sp].Y))
                        {
                            if (bestEnclosing == null || cand.AreaM2 < bestEnclosing.AreaM2)
                                bestEnclosing = cand;
                        }
                    }
                    if (bestEnclosing != null && matchedHandles.Add(bestEnclosing.Handle))
                        rooms.Add(bestEnclosing);
                }
            }

            if (!explicitTargeting && rooms.Count > 1)
            {
                List<RoomPolygonInfo> dedicatedRooms = new List<RoomPolygonInfo>();
                for (int i = 0; i < rooms.Count; i++)
                {
                    string lu = (rooms[i].LayerName ?? "").ToUpperInvariant();
                    if (lu.Contains("ROOM") || lu.Contains("SPACE"))
                        dedicatedRooms.Add(rooms[i]);
                }
                if (dedicatedRooms.Count > 0)
                    rooms = dedicatedRooms;

                if (rooms.Count >= 3)
                {
                    List<RoomPolygonInfo> nonContainerRooms = new List<RoomPolygonInfo>();
                    for (int i = 0; i < rooms.Count; i++)
                    {
                        RoomPolygonInfo cand = rooms[i];
                        int containedCount = 0;
                        for (int j = 0; j < rooms.Count; j++)
                        {
                            if (i == j) continue;
                            if (rooms[j].AreaM2 < cand.AreaM2 * 0.85 &&
                                IsPointInPolygon2D(cand.VerticesM, rooms[j].VisualCenterXm, rooms[j].VisualCenterYm))
                            {
                                containedCount++;
                            }
                        }
                        if (containedCount < 2)
                            nonContainerRooms.Add(cand);
                    }
                    if (nonContainerRooms.Count > 0)
                        rooms = nonContainerRooms;
                }
            }

            rooms.Sort(delegate(RoomPolygonInfo a, RoomPolygonInfo b)
            {
                int cy = b.VisualCenterYm.CompareTo(a.VisualCenterYm);
                return cy != 0 ? cy : a.VisualCenterXm.CompareTo(b.VisualCenterXm);
            });

            List<NearbyTextItem> scratchTexts = new List<NearbyTextItem>();
            double textUnitScale = (snap.UnitsPerM > 1e-9 && Math.Abs(snap.UnitsPerM - effUnitsPerM) > 1e-3)
                ? (snap.UnitsPerM / effUnitsPerM)
                : 1.0;

            for (int r = 0; r < rooms.Count; r++)
            {
                RoomPolygonInfo rm = rooms[r];
                rm.Index = r + 1;
                rm.Id = "R" + rm.Index.ToString(CultureInfo.InvariantCulture);
                string bestLabel = "";
                double bestDist = double.MaxValue;

                snap.TextGridM.Query(
                    rm.MinXm / textUnitScale - 0.5,
                    rm.MinYm / textUnitScale - 0.5,
                    rm.MaxXm / textUnitScale + 0.5,
                    rm.MaxYm / textUnitScale + 0.5,
                    scratchTexts);
                List<NearbyTextItem> textsSrc = scratchTexts.Count > 0 ? scratchTexts : snap.AllTextsM;

                for (int t = 0; t < textsSrc.Count; t++)
                {
                    NearbyTextItem nt = textsSrc[t];
                    double txX = nt.Cx * textUnitScale;
                    double txY = nt.Cy * textUnitScale;
                    if (IsPointInPolygon2D(rm.VerticesM, txX, txY))
                    {
                        double dx = txX - rm.VisualCenterXm;
                        double dy = txY - rm.VisualCenterYm;
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestLabel = nt.Text;
                        }
                    }
                }
                rm.Name = !string.IsNullOrWhiteSpace(bestLabel) ? bestLabel : ("Room_" + rm.Index.ToString(CultureInfo.InvariantCulture));
                allDetectedNames.Add(rm.Name);
            }

            if (requestedRoomNames.Count > 0)
            {
                List<RoomPolygonInfo> filtered = new List<RoomPolygonInfo>();
                for (int r = 0; r < rooms.Count; r++)
                {
                    if (RoomMatchesNameFilter(rooms[r], requestedRoomNames))
                        filtered.Add(rooms[r]);
                }
                return filtered;
            }
            return rooms;
        }

        private static string SanitizeStfValue(string val, string fallback)
        {
            string s = (val ?? "").Replace("\r", " ").Replace("\n", " ").Replace("[", "(").Replace("]", ")").Replace("=", "-").Trim();
            return string.IsNullOrEmpty(s) ? fallback : s;
        }

        private static string SanitizeStfRoomName(string rawName, string fallback)
        {
            string s = (rawName ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return fallback;
            // Dialux.ImportStf.dll reads STF files using single-byte ANSI/Latin-1; translate Arabic labels cleanly to readable English ASCII
            KeyValuePair<string, string>[] map = new KeyValuePair<string, string>[]
            {
                new KeyValuePair<string, string>("غرفة نوم", "Bedroom"),
                new KeyValuePair<string, string>("الرئيسية", "Master"),
                new KeyValuePair<string, string>("الحمام الرئيسي", "Main Bathroom"),
                new KeyValuePair<string, string>("حمام الضيوف", "Guest WC"),
                new KeyValuePair<string, string>("موزع الضيوف", "Guest Lobby"),
                new KeyValuePair<string, string>("موزع دورات المياه", "Restroom Lobby"),
                new KeyValuePair<string, string>("موزع خدمات المرضى", "Patient Service Lobby"),
                new KeyValuePair<string, string>("ممر التوزيع", "Distribution Corridor"),
                new KeyValuePair<string, string>("ممر الفصول الرئيسي", "Main School Corridor"),
                new KeyValuePair<string, string>("ممر المستشفى الرئيسي", "Main Hospital Corridor"),
                new KeyValuePair<string, string>("الصالة المشتركة", "Family Living"),
                new KeyValuePair<string, string>("الاستقبال والصالون", "Reception & Salon"),
                new KeyValuePair<string, string>("مدخل الشقة", "Apartment Entrance"),
                new KeyValuePair<string, string>("مدخل المدرسة", "School Entrance"),
                new KeyValuePair<string, string>("مدخل الطوارئ والاستقبال", "ER Entrance & Reception"),
                new KeyValuePair<string, string>("المطبخ", "Kitchen"),
                new KeyValuePair<string, string>("فصل دراسي", "Classroom"),
                new KeyValuePair<string, string>("المكتبة والمطالعة", "Library"),
                new KeyValuePair<string, string>("معمل العلوم والحاسب", "Science & Computer Lab"),
                new KeyValuePair<string, string>("الإدارة وشئون الطلاب", "Administration"),
                new KeyValuePair<string, string>("غرفة المدرسين", "Teachers Room"),
                new KeyValuePair<string, string>("دورات مياه الطلاب", "Students Restroom"),
                new KeyValuePair<string, string>("غرفة العمليات الرئيسية", "Operating Theatre"),
                new KeyValuePair<string, string>("غرفة عمليات", "Operating Room"),
                new KeyValuePair<string, string>("العناية المركزة", "ICU"),
                new KeyValuePair<string, string>("عنبر مرضى", "Patient Ward"),
                new KeyValuePair<string, string>("حمام المرضى", "Patient Bathroom"),
                new KeyValuePair<string, string>("محطة التمريض", "Nurse Station"),
                new KeyValuePair<string, string>("قسم الطوارئ والإسعاف", "Emergency Dept"),
                new KeyValuePair<string, string>("عيادة الكشف", "Outpatient Clinic"),
                new KeyValuePair<string, string>("صيدلية ومعمل تحاليل", "Pharmacy & Lab"),
                new KeyValuePair<string, string>("قسم الأشعة", "Radiology"),
                new KeyValuePair<string, string>("حمام", "Bathroom"),
                new KeyValuePair<string, string>("ممر", "Corridor"),
                new KeyValuePair<string, string>("مدخل", "Entrance"),
                new KeyValuePair<string, string>("م²", "m2")
            };
            for (int i = 0; i < map.Length; i++)
                s = s.Replace(map[i].Key, map[i].Value);

            s = s.Replace("²", "2").Replace("×", "x");
            // Strip any remaining non-ASCII characters so single-byte DIALux STF parser never produces mojibake
            StringBuilder ascii = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch >= 32 && ch <= 126) ascii.Append(ch);
            }
            string clean = Regex.Replace(ascii.ToString(), @"\s{2,}", " ").Trim();
            return SanitizeStfValue(string.IsNullOrEmpty(clean) ? fallback : clean, fallback);
        }

        private static string WriteDialuxStfFile(
            string stfPath,
            string projectName,
            List<RoomPolygonInfo> rooms,
            List<List<double[]>> luminairesPerRoomM, // [xM, yM, zM, rotDeg]
            PhotometricProfile profile,
            double roomHeightM,
            double workplaneM,
            double reflCeil,
            double reflWalls,
            double reflFloor,
            double mf)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("[VERSION]\r\n");
            sb.Append("STFF=1.0.5\r\n");
            sb.Append("Progname=AIEngineer.AutoCAD\r\n");
            sb.Append("Progvers=2.0\r\n\r\n");

            sb.Append("[PROJECT]\r\n");
            sb.Append("Name=" + SanitizeStfValue(projectName, "AutoCAD_Lighting_Project") + "\r\n");
            sb.Append("Date=" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\r\n");
            sb.Append("Operator=AI-Engineer\r\n");
            sb.Append("NrRooms=" + rooms.Count.ToString(CultureInfo.InvariantCulture) + "\r\n");
            for (int r = 0; r < rooms.Count; r++)
                sb.Append("Room" + (r + 1).ToString(CultureInfo.InvariantCulture) + "=ROOM.R" + (r + 1).ToString(CultureInfo.InvariantCulture) + "\r\n");
            sb.Append("\r\n");

            string lumSection = "LUMINAIRE.L1";
            sb.Append("[" + lumSection + "]\r\n");
            sb.Append("Manufacturer=" + SanitizeStfValue(profile.Manufacturer, "Generic") + "\r\n");
            sb.Append("OrderNr=" + SanitizeStfValue(profile.CatalogName, "LED-36W") + "\r\n");
            sb.Append("Name=" + SanitizeStfValue(profile.CatalogName, "LED_PANEL_60x60") + "\r\n");
            if (!string.IsNullOrWhiteSpace(profile.SourceFile))
                sb.Append("Photometry=" + SanitizeStfValue(Path.GetFileName(profile.SourceFile), "") + "\r\n");
            sb.Append("Box=" + profile.LengthM.ToString("0.000", CultureInfo.InvariantCulture) + " " +
                          profile.WidthM.ToString("0.000", CultureInfo.InvariantCulture) + " " +
                          profile.HeightM.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
            sb.Append("Shape=1\r\n");
            sb.Append("Load=" + profile.Watts.ToString("0.##", CultureInfo.InvariantCulture) + "\r\n");
            sb.Append("Flux=" + profile.TotalLumens.ToString("0.##", CultureInfo.InvariantCulture) + "\r\n\r\n");

            for (int r = 0; r < rooms.Count; r++)
            {
                RoomPolygonInfo rm = rooms[r];
                List<double[]> lums = (luminairesPerRoomM != null && r < luminairesPerRoomM.Count) ? luminairesPerRoomM[r] : new List<double[]>();

                sb.Append("[ROOM.R" + (r + 1).ToString(CultureInfo.InvariantCulture) + "]\r\n");
                sb.Append("Name=" + SanitizeStfRoomName(rm.Name, "Room_" + (r + 1).ToString(CultureInfo.InvariantCulture)) + "\r\n");
                sb.Append("Height=" + roomHeightM.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("WorkingPlane=" + workplaneM.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("MF=" + mf.ToString("0.00", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("R_Ceiling=" + reflCeil.ToString("0.00", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("R_Floor=" + reflFloor.ToString("0.00", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("NrPoints=" + rm.VerticesM.Count.ToString(CultureInfo.InvariantCulture) + "\r\n");
                for (int v = 0; v < rm.VerticesM.Count; v++)
                {
                    sb.Append("Point" + (v + 1).ToString(CultureInfo.InvariantCulture) + "=" +
                              rm.VerticesM[v].X.ToString("0.000", CultureInfo.InvariantCulture) + " " +
                              rm.VerticesM[v].Y.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                    sb.Append("R_Wall" + (v + 1).ToString(CultureInfo.InvariantCulture) + "=" +
                              reflWalls.ToString("0.00", CultureInfo.InvariantCulture) + "\r\n");
                }
                sb.Append("NrStruct=0\r\n");
                sb.Append("NrLums=" + lums.Count.ToString(CultureInfo.InvariantCulture) + "\r\n");
                for (int k = 0; k < lums.Count; k++)
                {
                    double[] lp = lums[k];
                    string pfx = "Lum" + (k + 1).ToString(CultureInfo.InvariantCulture);
                    sb.Append(pfx + "=" + lumSection + "\r\n");
                    sb.Append(pfx + ".Pos=" + lp[0].ToString("0.000", CultureInfo.InvariantCulture) + " " +
                              lp[1].ToString("0.000", CultureInfo.InvariantCulture) + " " +
                              lp[2].ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                    sb.Append(pfx + ".Rot=0.000 0.000 " + lp[3].ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                }
                sb.Append("\r\n");
            }

            string fullStf = Path.GetFullPath(stfPath);
            string dir = Path.GetDirectoryName(fullStf);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(fullStf, sb.ToString(), new UTF8Encoding(false));
            return fullStf;
        }

        private static Point2d RotatePoint2d(double x, double y, double cosA, double sinA)
        {
            return new Point2d(x * cosA - y * sinA, x * sinA + y * cosA);
        }

        private static bool NudgePointInsideClearance(
            List<Point2d> poly,
            double visX,
            double visY,
            double minClearM,
            ref double px,
            ref double py)
        {
            if (IsPointInPolygon2D(poly, px, py) && DistanceToPolygonBoundary(poly, px, py) >= minClearM)
                return true;

            double bestX = px, bestY = py;
            double bestDist = IsPointInPolygon2D(poly, px, py) ? DistanceToPolygonBoundary(poly, px, py) : -1.0;

            // Radial probe first to stay close to ideal grid node while clearing concave wall corners
            double[] radii = new double[] { minClearM + 0.05, minClearM * 1.45, minClearM * 2.0 };
            for (int ri = 0; ri < radii.Length; ri++)
            {
                double rad = radii[ri];
                for (int ai = 0; ai < 12; ai++)
                {
                    double ang = (2.0 * Math.PI * ai) / 12.0;
                    double tx = px + rad * Math.Cos(ang);
                    double ty = py + rad * Math.Sin(ang);
                    if (!IsPointInPolygon2D(poly, tx, ty)) continue;
                    double d = DistanceToPolygonBoundary(poly, tx, ty);
                    if (d > bestDist)
                    {
                        bestDist = d;
                        bestX = tx;
                        bestY = ty;
                    }
                }
                if (bestDist >= minClearM)
                {
                    px = bestX;
                    py = bestY;
                    return true;
                }
            }

            // Pull linearly toward the interior visual center
            for (int k = 1; k <= 12; k++)
            {
                double t = k / 12.0;
                double tx = px + (visX - px) * t;
                double ty = py + (visY - py) * t;
                if (!IsPointInPolygon2D(poly, tx, ty)) continue;
                double d = DistanceToPolygonBoundary(poly, tx, ty);
                if (d > bestDist)
                {
                    bestDist = d;
                    bestX = tx;
                    bestY = ty;
                }
                if (d >= minClearM)
                {
                    px = tx;
                    py = ty;
                    return true;
                }
            }

            if (bestDist > 0.0)
            {
                px = bestX;
                py = bestY;
                return bestDist >= Math.Min(0.18, minClearM * 0.5);
            }
            return false;
        }

        private static List<double> DeduplicateSortedCoords(List<double> raw, double mergeTol)
        {
            List<double> sorted = new List<double>(raw);
            sorted.Sort();
            List<double> res = new List<double>();
            int i = 0;
            while (i < sorted.Count)
            {
                double sum = sorted[i];
                int cnt = 1;
                double anchor = sorted[i];
                int j = i + 1;
                while (j < sorted.Count && Math.Abs(sorted[j] - anchor) <= mergeTol)
                {
                    sum += sorted[j];
                    cnt++;
                    j++;
                }
                res.Add(sum / cnt);
                i = j;
            }
            return res;
        }

        private static List<LightingSubZone> BuildGreedyRectPartition(
            List<double> xs,
            List<double> ys,
            bool[,] inside,
            bool horizontalFirst)
        {
            int nx = xs.Count - 1;
            int ny = ys.Count - 1;
            bool[,] used = new bool[nx, ny];
            List<LightingSubZone> zones = new List<LightingSubZone>();

            if (horizontalFirst)
            {
                for (int iy = 0; iy < ny; iy++)
                {
                    for (int ix = 0; ix < nx; ix++)
                    {
                        if (!inside[ix, iy] || used[ix, iy]) continue;
                        int xEnd = ix;
                        while (xEnd + 1 < nx && inside[xEnd + 1, iy] && !used[xEnd + 1, iy]) xEnd++;
                        int yEnd = iy;
                        while (yEnd + 1 < ny)
                        {
                            bool rowOk = true;
                            for (int kx = ix; kx <= xEnd; kx++)
                            {
                                if (!inside[kx, yEnd + 1] || used[kx, yEnd + 1]) { rowOk = false; break; }
                            }
                            if (!rowOk) break;
                            yEnd++;
                        }
                        for (int ky = iy; ky <= yEnd; ky++)
                            for (int kx = ix; kx <= xEnd; kx++)
                                used[kx, ky] = true;
                        zones.Add(new LightingSubZone { X0 = xs[ix], X1 = xs[xEnd + 1], Y0 = ys[iy], Y1 = ys[yEnd + 1] });
                    }
                }
            }
            else
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    for (int iy = 0; iy < ny; iy++)
                    {
                        if (!inside[ix, iy] || used[ix, iy]) continue;
                        int yEnd = iy;
                        while (yEnd + 1 < ny && inside[ix, yEnd + 1] && !used[ix, yEnd + 1]) yEnd++;
                        int xEnd = ix;
                        while (xEnd + 1 < nx)
                        {
                            bool colOk = true;
                            for (int ky = iy; ky <= yEnd; ky++)
                            {
                                if (!inside[xEnd + 1, ky] || used[xEnd + 1, ky]) { colOk = false; break; }
                            }
                            if (!colOk) break;
                            xEnd++;
                        }
                        for (int ky = iy; ky <= yEnd; ky++)
                            for (int kx = ix; kx <= xEnd; kx++)
                                used[kx, ky] = true;
                        zones.Add(new LightingSubZone { X0 = xs[ix], X1 = xs[xEnd + 1], Y0 = ys[iy], Y1 = ys[yEnd + 1] });
                    }
                }
            }
            return zones;
        }

        internal static List<LightingSubZone> DecomposeRectilinearIntoSubZones(RoomPolygonInfo rm)
        {
            List<LightingSubZone> fallback = new List<LightingSubZone>
            {
                new LightingSubZone { X0 = rm.MinXm, X1 = rm.MaxXm, Y0 = rm.MinYm, Y1 = rm.MaxYm }
            };
            if (rm == null || rm.VerticesM.Count < 4) return fallback;

            double cosM = Math.Cos(-rm.PrimaryAxisRad);
            double sinM = Math.Sin(-rm.PrimaryAxisRad);
            List<Point2d> rotVerts = new List<Point2d>(rm.VerticesM.Count);
            List<double> rawXs = new List<double>(rm.VerticesM.Count);
            List<double> rawYs = new List<double>(rm.VerticesM.Count);
            for (int i = 0; i < rm.VerticesM.Count; i++)
            {
                Point2d rp = RotatePoint2d(rm.VerticesM[i].X, rm.VerticesM[i].Y, cosM, sinM);
                rotVerts.Add(rp);
                rawXs.Add(rp.X);
                rawYs.Add(rp.Y);
            }

            List<double> xs = DeduplicateSortedCoords(rawXs, 0.06);
            List<double> ys = DeduplicateSortedCoords(rawYs, 0.06);
            if (xs.Count < 2 || ys.Count < 2 || xs.Count > 28 || ys.Count > 28) return fallback;

            int nx = xs.Count - 1;
            int ny = ys.Count - 1;
            bool[,] inside = new bool[nx, ny];
            int insideCnt = 0;
            for (int ix = 0; ix < nx; ix++)
            {
                double cw = xs[ix + 1] - xs[ix];
                double cx = 0.5 * (xs[ix] + xs[ix + 1]);
                for (int iy = 0; iy < ny; iy++)
                {
                    double ch = ys[iy + 1] - ys[iy];
                    double cy = 0.5 * (ys[iy] + ys[iy + 1]);
                    if (cw >= 0.08 && ch >= 0.08 && IsPointInPolygon2D(rotVerts, cx, cy))
                    {
                        inside[ix, iy] = true;
                        insideCnt++;
                    }
                }
            }
            if (insideCnt == 0) return fallback;

            List<LightingSubZone> horiz = BuildGreedyRectPartition(xs, ys, inside, true);
            List<LightingSubZone> vert = BuildGreedyRectPartition(xs, ys, inside, false);
            List<LightingSubZone> chosen = horiz;
            if (vert.Count > 0 && (horiz.Count == 0 || vert.Count < horiz.Count))
                chosen = vert;
            else if (vert.Count == horiz.Count && vert.Count > 0)
            {
                double minH = double.MaxValue, minV = double.MaxValue;
                for (int i = 0; i < horiz.Count; i++) minH = Math.Min(minH, Math.Min(horiz[i].Width, horiz[i].Height));
                for (int i = 0; i < vert.Count; i++) minV = Math.Min(minV, Math.Min(vert[i].Width, vert[i].Height));
                if (minV > minH + 0.05) chosen = vert;
            }
            return chosen.Count > 0 ? chosen : fallback;
        }

        private static List<double[]> BuildSubZoneFixtures(
            RoomPolygonInfo rm,
            List<LightingSubZone> zones,
            double mountH,
            double minClearM)
        {
            double cosP = Math.Cos(rm.PrimaryAxisRad);
            double sinP = Math.Sin(rm.PrimaryAxisRad);
            double rotDeg = rm.PrimaryAxisRad * 180.0 / Math.PI;
            List<double[]> raw = new List<double[]>();

            for (int zi = 0; zi < zones.Count; zi++)
            {
                LightingSubZone z = zones[zi];
                int nx = Math.Max(1, z.Nx);
                int ny = Math.Max(1, z.Ny);
                double sx = z.Width / nx;
                double sy = z.Height / ny;
                for (int iy = 0; iy < ny; iy++)
                {
                    double ly = z.Y0 + sy * (iy + 0.5);
                    for (int ix = 0; ix < nx; ix++)
                    {
                        double lx = z.X0 + sx * (ix + 0.5);
                        Point2d wp = RotatePoint2d(lx, ly, cosP, sinP);
                        double fx = wp.X, fy = wp.Y;
                        if (NudgePointInsideClearance(rm.VerticesM, rm.VisualCenterXm, rm.VisualCenterYm, minClearM, ref fx, ref fy))
                            raw.Add(new double[] { fx, fy, mountH, rotDeg });
                    }
                }
            }

            // Merge/dedupe accidental overlap closer than 0.42m between neighboring zones
            List<double[]> deduped = new List<double[]>();
            for (int i = 0; i < raw.Count; i++)
            {
                bool tooClose = false;
                for (int j = 0; j < deduped.Count; j++)
                {
                    double dx = raw[i][0] - deduped[j][0];
                    double dy = raw[i][1] - deduped[j][1];
                    if ((dx * dx + dy * dy) < (0.42 * 0.42)) { tooClose = true; break; }
                }
                if (!tooClose) deduped.Add(raw[i]);
            }
            return deduped;
        }

        internal static List<double[]> BuildPolarRingFixtures(
            RoomPolygonInfo rm,
            int targetCount,
            double maxAllowedSpacingM,
            double mountH,
            double minClearM)
        {
            double cosM = Math.Cos(-rm.PrimaryAxisRad);
            double sinM = Math.Sin(-rm.PrimaryAxisRad);
            double cosP = Math.Cos(rm.PrimaryAxisRad);
            double sinP = Math.Sin(rm.PrimaryAxisRad);
            Point2d vcRot = RotatePoint2d(rm.VisualCenterXm, rm.VisualCenterYm, cosM, sinM);

            double rx = 0.0, ry = 0.0;
            for (int i = 0; i < rm.VerticesM.Count; i++)
            {
                Point2d rp = RotatePoint2d(rm.VerticesM[i].X, rm.VerticesM[i].Y, cosM, sinM);
                rx = Math.Max(rx, Math.Abs(rp.X - vcRot.X));
                ry = Math.Max(ry, Math.Abs(rp.Y - vcRot.Y));
            }
            rx = Math.Max(0.5, rx);
            ry = Math.Max(0.5, ry);

            int n = Math.Max(1, targetCount);
            List<double[]> res = new List<double[]>();
            if (n == 1)
            {
                res.Add(new double[] { rm.VisualCenterXm, rm.VisualCenterYm, mountH, 0.0 });
                return res;
            }

            double usableFracX = Math.Max(0.35, (rx - minClearM - 0.15) / rx);
            double usableFracY = Math.Max(0.35, (ry - minClearM - 0.15) / ry);
            double maxUsableFrac = Math.Min(0.86, Math.Max(usableFracX, usableFracY));
            double avgUsableR = 0.5 * (rx + ry) * maxUsableFrac;

            int minRingsFromShr = Math.Max(1, (int)Math.Ceiling(Math.Min(rx, ry) / Math.Max(0.8, maxAllowedSpacingM * 0.9)));
            int rings = Math.Max(minRingsFromShr, n <= 7 ? 1 : (n <= 18 ? 2 : 3));
            bool includeCenter = (n >= 5 && (n % 2 == 1 || rings >= 2 || avgUsableR > maxAllowedSpacingM * 0.68));
            if (includeCenter)
                res.Add(new double[] { rm.VisualCenterXm, rm.VisualCenterYm, mountH, 0.0 });

            int remaining = n - res.Count;
            double radiusSum = 0.0;
            double[] ringFracs = new double[rings];
            for (int rk = 0; rk < rings; rk++)
            {
                ringFracs[rk] = rings == 1
                    ? Math.Min(0.68, maxUsableFrac)
                    : (maxUsableFrac * (rk + 1.0) / rings);
                if (rings >= 2 && rk == rings - 1) ringFracs[rk] = Math.Min(0.85, maxUsableFrac);
                radiusSum += ringFracs[rk];
            }

            int assigned = 0;
            for (int rk = 0; rk < rings; rk++)
            {
                int cntRing = (rk == rings - 1)
                    ? Math.Max(1, remaining - assigned)
                    : Math.Max(3, (int)Math.Round(remaining * (ringFracs[rk] / Math.Max(1e-6, radiusSum))));
                if (assigned + cntRing > remaining) cntRing = Math.Max(1, remaining - assigned);
                assigned += cntRing;

                double phaseOff = (rk % 2 == 1) ? (Math.PI / cntRing) : 0.0;
                for (int k = 0; k < cntRing; k++)
                {
                    double ang = phaseOff + (2.0 * Math.PI * k) / cntRing;
                    double lx = vcRot.X + rx * ringFracs[rk] * Math.Cos(ang);
                    double ly = vcRot.Y + ry * ringFracs[rk] * Math.Sin(ang);
                    Point2d wp = RotatePoint2d(lx, ly, cosP, sinP);
                    double fx = wp.X, fy = wp.Y;
                    if (NudgePointInsideClearance(rm.VerticesM, rm.VisualCenterXm, rm.VisualCenterYm, minClearM, ref fx, ref fy))
                        res.Add(new double[] { fx, fy, mountH, rm.PrimaryAxisRad * 180.0 / Math.PI });
                }
            }
            if (res.Count == 0)
                res.Add(new double[] { rm.VisualCenterXm, rm.VisualCenterYm, mountH, 0.0 });
            return res;
        }

        internal static List<double[]> BuildCurvedLloydFixtures(
            RoomPolygonInfo rm,
            int targetCount,
            double mountH,
            double minClearM)
        {
            int n = Math.Max(1, targetCount);
            if (n == 1)
                return new List<double[]> { new double[] { rm.VisualCenterXm, rm.VisualCenterYm, mountH, rm.PrimaryAxisRad * 180.0 / Math.PI } };

            double spanX = Math.Max(0.6, rm.MaxXm - rm.MinXm);
            double spanY = Math.Max(0.6, rm.MaxYm - rm.MinYm);
            double effClear = minClearM;
            List<Point2d> samples = new List<Point2d>();

            for (int pass = 0; pass < 3; pass++)
            {
                samples.Clear();
                int gx = 18, gy = 18;
                for (int iy = 0; iy < gy; iy++)
                {
                    double py = rm.MinYm + spanY * (iy + 0.5) / gy;
                    for (int ix = 0; ix < gx; ix++)
                    {
                        double px = rm.MinXm + spanX * (ix + 0.5) / gx;
                        if (IsPointInPolygon2D(rm.VerticesM, px, py) && DistanceToPolygonBoundary(rm.VerticesM, px, py) >= effClear)
                            samples.Add(new Point2d(px, py));
                    }
                }
                if (samples.Count >= Math.Max(n * 2, 12)) break;
                effClear *= 0.55;
            }
            if (samples.Count == 0)
                return new List<double[]> { new double[] { rm.VisualCenterXm, rm.VisualCenterYm, mountH, rm.PrimaryAxisRad * 180.0 / Math.PI } };

            // Farthest-point seeding starting from interior visual center
            List<Point2d> seeds = new List<Point2d>(n);
            Point2d first = samples[0];
            double bestF = double.MaxValue;
            for (int si = 0; si < samples.Count; si++)
            {
                double d = (samples[si].X - rm.VisualCenterXm) * (samples[si].X - rm.VisualCenterXm) +
                           (samples[si].Y - rm.VisualCenterYm) * (samples[si].Y - rm.VisualCenterYm);
                if (d < bestF) { bestF = d; first = samples[si]; }
            }
            seeds.Add(first);

            while (seeds.Count < n && seeds.Count < samples.Count)
            {
                int farIdx = -1;
                double farMinDistSq = -1.0;
                for (int si = 0; si < samples.Count; si++)
                {
                    double minDSq = double.MaxValue;
                    for (int ki = 0; ki < seeds.Count; ki++)
                    {
                        double dx = samples[si].X - seeds[ki].X;
                        double dy = samples[si].Y - seeds[ki].Y;
                        double dSq = dx * dx + dy * dy;
                        if (dSq < minDSq) minDSq = dSq;
                    }
                    if (minDSq > farMinDistSq)
                    {
                        farMinDistSq = minDSq;
                        farIdx = si;
                    }
                }
                if (farIdx < 0) break;
                seeds.Add(samples[farIdx]);
            }

            // Constrained Lloyd relaxation (8 iterations)
            double[] sumX = new double[seeds.Count];
            double[] sumY = new double[seeds.Count];
            int[] cnt = new int[seeds.Count];
            for (int iter = 0; iter < 8; iter++)
            {
                Array.Clear(sumX, 0, sumX.Length);
                Array.Clear(sumY, 0, sumY.Length);
                Array.Clear(cnt, 0, cnt.Length);

                for (int si = 0; si < samples.Count; si++)
                {
                    int bestSeed = 0;
                    double bestD = double.MaxValue;
                    for (int ki = 0; ki < seeds.Count; ki++)
                    {
                        double dx = samples[si].X - seeds[ki].X;
                        double dy = samples[si].Y - seeds[ki].Y;
                        double d = dx * dx + dy * dy;
                        if (d < bestD) { bestD = d; bestSeed = ki; }
                    }
                    sumX[bestSeed] += samples[si].X;
                    sumY[bestSeed] += samples[si].Y;
                    cnt[bestSeed]++;
                }

                for (int ki = 0; ki < seeds.Count; ki++)
                {
                    if (cnt[ki] == 0) continue;
                    double nx = sumX[ki] / cnt[ki];
                    double ny = sumY[ki] / cnt[ki];
                    if (NudgePointInsideClearance(rm.VerticesM, rm.VisualCenterXm, rm.VisualCenterYm, effClear, ref nx, ref ny))
                        seeds[ki] = new Point2d(nx, ny);
                }
            }

            double rotDeg = rm.PrimaryAxisRad * 180.0 / Math.PI;
            List<double[]> res = new List<double[]>(seeds.Count);
            for (int ki = 0; ki < seeds.Count; ki++)
                res.Add(new double[] { seeds[ki].X, seeds[ki].Y, mountH, rotDeg });
            return res;
        }

        internal static LightingEvalSummary EvaluateRoomIlluminanceGrid(
            RoomPolygonInfo rm,
            List<double[]> placedM,
            PhotometricProfile roomPhot,
            LightingStandardRule rule,
            double hm,
            double mf,
            double cu,
            double reflCeil,
            double reflWall,
            double reflFloor,
            double workplaneM)
        {
            LightingEvalSummary eval = new LightingEvalSummary();
            if (rm == null || placedM == null || placedM.Count == 0 || roomPhot == null || rule == null)
                return eval;

            double lenM = Math.Max(0.8, rm.MaxXm - rm.MinXm);
            double widM = Math.Max(0.8, rm.MaxYm - rm.MinYm);
            double maxDim = Math.Min(10.0, Math.Max(lenM, widM));
            double minDim = Math.Min(lenM, widM);

            // EN 12464-1 calculation grid pitch p = 0.2 * 5^(log10(d))
            double gridPitchM = ClampDouble(0.2 * Math.Pow(5.0, Math.Log10(Math.Max(1.0, maxDim))), 0.22, 1.25);
            int evalNx = Math.Max(5, Math.Min(24, (int)Math.Ceiling(lenM / gridPitchM)));
            int evalNy = Math.Max(5, Math.Min(24, (int)Math.Ceiling(widM / gridPitchM)));

            // EN 12464-1 wall zone exclusion band (0.50m for spaces >= 2m, smoothly scaled for narrow corridors)
            double[] borderTry = (minDim >= 2.0)
                ? new double[] { 0.50, 0.25, 0.05 }
                : new double[] { Math.Min(0.25, minDim * 0.18), 0.05, 0.0 };

            List<LightingGridPointLux> pts = new List<LightingGridPointLux>();
            double chosenBorder = 0.0;

            for (int bi = 0; bi < borderTry.Length; bi++)
            {
                double bd = borderTry[bi];
                pts.Clear();
                for (int gy = 0; gy < evalNy; gy++)
                {
                    double y = rm.MinYm + widM * (gy + 0.5) / evalNy;
                    for (int gx = 0; gx < evalNx; gx++)
                    {
                        double x = rm.MinXm + lenM * (gx + 0.5) / evalNx;
                        if (!IsPointInPolygon2D(rm.VerticesM, x, y)) continue;
                        if (bd > 1e-4 && DistanceToPolygonBoundary(rm.VerticesM, x, y) < bd) continue;
                        pts.Add(new LightingGridPointLux { X = x, Y = y });
                    }
                }
                if (pts.Count >= 6)
                {
                    chosenBorder = bd;
                    break;
                }
            }
            if (pts.Count == 0)
            {
                pts.Add(new LightingGridPointLux { X = rm.VisualCenterXm, Y = rm.VisualCenterYm });
                chosenBorder = 0.0;
            }
            eval.BorderExclusionM = chosenBorder;

            double sumDirect = 0.0;
            for (int pi = 0; pi < pts.Count; pi++)
            {
                LightingGridPointLux pt = pts[pi];
                double eDirect = 0.0;
                for (int fi = 0; fi < placedM.Count; fi++)
                {
                    double dx = pt.X - placedM[fi][0];
                    double dy = pt.Y - placedM[fi][1];
                    double dSq = dx * dx + dy * dy + hm * hm;
                    double d = Math.Sqrt(dSq);
                    double cosTheta = hm / d;
                    double thetaDeg = Math.Acos(ClampDouble(cosTheta, -1.0, 1.0)) * 180.0 / Math.PI;
                    double phiDeg = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                    double rotDeg = placedM[fi].Length > 3 ? placedM[fi][3] : 0.0;
                    double cd = SampleCandela(roomPhot, thetaDeg, phiDeg, rotDeg);
                    eDirect += (cd * cosTheta / dSq) * mf;
                }
                pt.DirectLux = eDirect;
                sumDirect += eDirect;
            }

            double avgDirect = sumDirect / pts.Count;

            // Sumpner inter-reflection balance using real polygon Area & Perimeter (NO double counting!)
            double fd = ClampDouble(roomPhot.DownwardFraction, 0.20, 1.0);
            double totalFluxDown = placedM.Count * roomPhot.TotalLumens * fd;
            double totalFluxUp = placedM.Count * roomPhot.TotalLumens * Math.Max(0.0, 1.0 - fd);
            double directWorkplaneFlux = Math.Min(totalFluxDown, (avgDirect / Math.Max(0.1, mf)) * Math.Max(0.5, rm.AreaM2));
            double wallFirstFlux = Math.Max(0.0, totalFluxDown - directWorkplaneFlux);

            double fcr = (5.0 / Math.Max(0.35, ComputeRoomIndexK(rm.AreaM2, rm.PerimeterM, hm))) * (ClampDouble(workplaneM, 0.0, 1.5) / Math.Max(0.5, hm));
            double rhoFc = reflFloor / (1.0 + 0.14 * fcr * (1.0 - reflWall));
            double wallArea = Math.Max(1.0, rm.PerimeterM * hm);
            double totalRoomSurfArea = 2.0 * Math.Max(0.5, rm.AreaM2) + wallArea;
            double rhoAvg = ClampDouble((rm.AreaM2 * reflCeil + rm.AreaM2 * rhoFc + wallArea * reflWall) / totalRoomSurfArea, 0.05, 0.85);
            double ref1Flux = wallFirstFlux * reflWall + totalFluxUp * reflCeil + directWorkplaneFlux * rhoFc;
            double eIndirect = (ref1Flux * mf) / (totalRoomSurfArea * Math.Max(0.15, 1.0 - rhoAvg));
            eval.IndirectLux = eIndirect;

            double sumTotal = 0.0, minE = double.MaxValue, maxE = 0.0;
            double darkX = rm.VisualCenterXm, darkY = rm.VisualCenterYm;
            for (int pi = 0; pi < pts.Count; pi++)
            {
                double tot = pts[pi].DirectLux + eIndirect;
                pts[pi].TotalLux = tot;
                sumTotal += tot;
                if (tot < minE)
                {
                    minE = tot;
                    darkX = pts[pi].X;
                    darkY = pts[pi].Y;
                }
                if (tot > maxE) maxE = tot;
            }

            // Nearest-neighbor spacing check for SHR compliance
            double maxNnDist = 0.0;
            if (placedM.Count >= 2)
            {
                for (int i = 0; i < placedM.Count; i++)
                {
                    double nn = double.MaxValue;
                    for (int j = 0; j < placedM.Count; j++)
                    {
                        if (i == j) continue;
                        double dx = placedM[i][0] - placedM[j][0];
                        double dy = placedM[i][1] - placedM[j][1];
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d < nn) nn = d;
                    }
                    if (nn < double.MaxValue && nn > maxNnDist) maxNnDist = nn;
                }
            }
            else
            {
                maxNnDist = Math.Sqrt(rm.AreaM2);
            }

            double avgLux = sumTotal / pts.Count;
            double u0 = avgLux > 1e-6 ? Math.Min(1.0, minE / avgLux) : 0.0;
            double lpd = (placedM.Count * roomPhot.Watts) / Math.Max(0.5, rm.AreaM2);

            eval.AvgLux = avgLux;
            eval.MinLux = minE;
            eval.MaxLux = maxE;
            eval.UniformityU0 = u0;
            eval.DarkestXm = darkX;
            eval.DarkestYm = darkY;
            eval.ActualMaxShr = maxNnDist / Math.Max(0.5, hm);
            eval.EvalPointsCount = pts.Count;
            eval.GridPoints = pts;
            eval.PassLux = avgLux >= rule.TargetLux * 0.98;
            eval.PassU0 = u0 >= rule.MinUniformity - 0.01;
            eval.PassShr = placedM.Count == 1 ? (rm.AreaM2 <= 4.5 || eval.ActualMaxShr <= roomPhot.MaxShr * 1.4) : (eval.ActualMaxShr <= roomPhot.MaxShr * 1.15);
            eval.PassLpd = rule.MaxLpdWm2 <= 0.1 || lpd <= rule.MaxLpdWm2 * 1.35;
            eval.PassCode = eval.PassLux && eval.PassU0 && eval.PassShr;
            return eval;
        }

        internal static List<double[]> SolveOptimalRoomFixtures(
            RoomPolygonInfo rm,
            PhotometricProfile roomPhot,
            LightingStandardRule rule,
            double mountH,
            double hm,
            double mf,
            double cu,
            double reflCeil,
            double reflWall,
            double reflFloor,
            double workplaneM,
            bool allowSpaceOverride,
            int? reqFixtureCount,
            int? reqGridCols,
            int? reqGridRows,
            out int outNx,
            out int outNy,
            out string shapeStrategy,
            out LightingEvalSummary outEval)
        {
            double maxClearBound = Math.Max(0.22, Math.Min(rm.MaxXm - rm.MinXm, rm.MaxYm - rm.MinYm) * 0.30);
            double minClearM = Math.Min(maxClearBound, Math.Max(0.5 * Math.Max(roomPhot.WidthM, roomPhot.LengthM) + 0.14, 0.35));
            double maxSpacingM = Math.Max(0.9, roomPhot.MaxShr * hm);
            double cosM = Math.Cos(-rm.PrimaryAxisRad);
            double sinM = Math.Sin(-rm.PrimaryAxisRad);
            double rotDeg = rm.PrimaryAxisRad * 180.0 / Math.PI;

            // Compute oriented bounding dimensions
            double oMinX = double.MaxValue, oMinY = double.MaxValue, oMaxX = double.MinValue, oMaxY = double.MinValue;
            for (int i = 0; i < rm.VerticesM.Count; i++)
            {
                Point2d rp = RotatePoint2d(rm.VerticesM[i].X, rm.VerticesM[i].Y, cosM, sinM);
                if (rp.X < oMinX) oMinX = rp.X; if (rp.Y < oMinY) oMinY = rp.Y;
                if (rp.X > oMaxX) oMaxX = rp.X; if (rp.Y > oMaxY) oMaxY = rp.Y;
            }
            double oLenM = Math.Max(0.8, oMaxX - oMinX);
            double oWidM = Math.Max(0.8, oMaxY - oMinY);
            double fillRatio = rm.AreaM2 / Math.Max(0.5, oLenM * oWidM);

            bool hasExplicitLock = (reqGridCols.HasValue && reqGridCols.Value > 0 && reqGridRows.HasValue && reqGridRows.Value > 0) ||
                                   (reqFixtureCount.HasValue && reqFixtureCount.Value > 0);

            int reqCount = Math.Max(1, (int)Math.Ceiling((rule.TargetLux * rm.AreaM2) / Math.Max(10.0, roomPhot.TotalLumens * cu * mf)));
            if (allowSpaceOverride && rm.AreaM2 >= 9.5 && roomPhot.CatalogName.IndexOf("DOWNLIGHT", StringComparison.OrdinalIgnoreCase) >= 0 && reqCount < 4)
                reqCount = 4;

            // Explicit fixed grid/count override mode
            if (reqGridCols.HasValue && reqGridCols.Value > 0 && reqGridRows.HasValue && reqGridRows.Value > 0)
            {
                outNx = reqGridCols.Value;
                outNy = reqGridRows.Value;
                shapeStrategy = "explicit_grid";
                RoomPolygonInfo rBox = rm;
                double sx = oLenM / outNx;
                double sy = oWidM / outNy;
                double cosP = Math.Cos(rBox.PrimaryAxisRad);
                double sinP = Math.Sin(rBox.PrimaryAxisRad);
                List<double[]> expl = new List<double[]>();
                for (int iy = 0; iy < outNy; iy++)
                {
                    double ly = oMinY + sy * (iy + 0.5);
                    for (int ix = 0; ix < outNx; ix++)
                    {
                        double lx = oMinX + sx * (ix + 0.5);
                        Point2d wp = RotatePoint2d(lx, ly, cosP, sinP);
                        double fx = wp.X, fy = wp.Y;
                        if (NudgePointInsideClearance(rm.VerticesM, rm.VisualCenterXm, rm.VisualCenterYm, minClearM * 0.5, ref fx, ref fy))
                            expl.Add(new double[] { fx, fy, mountH, rotDeg });
                    }
                }
                if (expl.Count == 0) expl.Add(new double[] { rm.VisualCenterXm, rm.VisualCenterYm, mountH, rotDeg });
                outEval = EvaluateRoomIlluminanceGrid(rm, expl, roomPhot, rule, hm, mf, cu, reflCeil, reflWall, reflFloor, workplaneM);
                return expl;
            }

            if (reqFixtureCount.HasValue && reqFixtureCount.Value > 0)
                reqCount = reqFixtureCount.Value;

            // Strategy 1: Circular / Elliptical Polar Rings
            if (rm.IsCircularLike && !hasExplicitLock)
            {
                shapeStrategy = "polar_circular";
                int targetN = reqCount;
                List<double[]> bestPlaced = null;
                LightingEvalSummary bestEval = null;
                double bestScore = -1.0;

                for (int iter = 0; iter < 6; iter++)
                {
                    List<double[]> cand = BuildPolarRingFixtures(rm, targetN, maxSpacingM, mountH, minClearM);
                    LightingEvalSummary ev = EvaluateRoomIlluminanceGrid(rm, cand, roomPhot, rule, hm, mf, cu, reflCeil, reflWall, reflFloor, workplaneM);
                    double sc = (ev.PassCode ? 10.0 : 0.0) + Math.Min(1.2, ev.AvgLux / Math.Max(1.0, rule.TargetLux)) + 1.5 * Math.Min(1.2, ev.UniformityU0 / Math.Max(0.1, rule.MinUniformity));
                    if (bestPlaced == null || sc > bestScore)
                    {
                        bestPlaced = cand;
                        bestEval = ev;
                        bestScore = sc;
                    }
                    if (ev.PassCode) break;
                    int nextN = targetN;
                    if (!ev.PassLux)
                        nextN = Math.Max(targetN + 1, (int)Math.Ceiling(targetN * (rule.TargetLux * 1.04) / Math.Max(1.0, ev.AvgLux)));
                    else
                        nextN = targetN + (targetN <= 6 ? 2 : 3);
                    targetN = Math.Min(96, Math.Min(targetN * 2 + 2, nextN));
                    if (targetN == bestPlaced.Count && iter > 0) targetN++;
                }
                outNx = bestPlaced.Count;
                outNy = 1;
                outEval = bestEval;
                return bestPlaced;
            }

            // Strategy 2: Curved / Freeform Non-Rectilinear Polygon -> Farthest-Point + Constrained Lloyd Relaxation
            if (rm.HasCurves || (!rm.IsRectilinear && fillRatio < 0.88))
            {
                shapeStrategy = rm.HasCurves ? "curved_lloyd" : "polygon_lloyd";
                if (hasExplicitLock)
                {
                    List<double[]> explLloyd = BuildCurvedLloydFixtures(rm, reqCount, mountH, minClearM);
                    outNx = explLloyd.Count;
                    outNy = 1;
                    outEval = EvaluateRoomIlluminanceGrid(rm, explLloyd, roomPhot, rule, hm, mf, cu, reflCeil, reflWall, reflFloor, workplaneM);
                    return explLloyd;
                }

                int minFromShr = Math.Max(1, (int)Math.Ceiling(rm.AreaM2 / (maxSpacingM * maxSpacingM)));
                int targetN = Math.Max(reqCount, minFromShr);
                List<double[]> bestPlaced = null;
                LightingEvalSummary bestEval = null;
                double bestScore = -1.0;

                for (int iter = 0; iter < 6; iter++)
                {
                    List<double[]> cand = BuildCurvedLloydFixtures(rm, targetN, mountH, minClearM);
                    LightingEvalSummary ev = EvaluateRoomIlluminanceGrid(rm, cand, roomPhot, rule, hm, mf, cu, reflCeil, reflWall, reflFloor, workplaneM);
                    double sc = (ev.PassCode ? 10.0 : 0.0) + Math.Min(1.2, ev.AvgLux / Math.Max(1.0, rule.TargetLux)) + 1.5 * Math.Min(1.2, ev.UniformityU0 / Math.Max(0.1, rule.MinUniformity));
                    if (bestPlaced == null || sc > bestScore)
                    {
                        bestPlaced = cand;
                        bestEval = ev;
                        bestScore = sc;
                    }
                    if (ev.PassCode) break;
                    int nextN = targetN;
                    if (!ev.PassLux)
                        nextN = Math.Max(targetN + 1, (int)Math.Ceiling(targetN * (rule.TargetLux * 1.04) / Math.Max(1.0, ev.AvgLux)));
                    else
                        nextN = targetN + Math.Max(1, (int)Math.Ceiling(targetN * 0.25));
                    targetN = Math.Min(96, Math.Min(targetN * 2 + 2, nextN));
                }
                outNx = bestPlaced.Count;
                outNy = 1;
                outEval = bestEval;
                return bestPlaced;
            }

            // Strategy 3: Sub-Zone Decomposed Rectilinear (Rectangle, L-shape, U-shape, Rotated Orthos)
            List<LightingSubZone> zones = DecomposeRectilinearIntoSubZones(rm);
            bool isSingleRect = (zones.Count == 1 && fillRatio >= 0.90);
            shapeStrategy = isSingleRect ? "rect_grid" : ("subzone_rectilinear_" + zones.Count.ToString(CultureInfo.InvariantCulture));

            if (isSingleRect && hasExplicitLock && reqFixtureCount.HasValue)
            {
                ResolveSymmetricGridForCount(reqFixtureCount.Value, oLenM / oWidM, out outNx, out outNy);
                zones[0].Nx = outNx;
                zones[0].Ny = outNy;
                List<double[]> cand = BuildSubZoneFixtures(rm, zones, mountH, minClearM);
                outEval = EvaluateRoomIlluminanceGrid(rm, cand, roomPhot, rule, hm, mf, cu, reflCeil, reflWall, reflFloor, workplaneM);
                return cand;
            }

            // Initialize each sub-zone's (Nx, Ny) respecting area proportion AND SHR limit
            double sumZArea = 0.0;
            for (int zi = 0; zi < zones.Count; zi++) sumZArea += zones[zi].Area;
            if (sumZArea <= 1e-6) sumZArea = rm.AreaM2;

            for (int zi = 0; zi < zones.Count; zi++)
            {
                LightingSubZone z = zones[zi];
                int shareN = Math.Max(1, (int)Math.Round(reqCount * (z.Area / sumZArea)));
                double zAspect = z.Width / Math.Max(0.3, z.Height);
                int znx = Math.Max(1, (int)Math.Round(Math.Sqrt(shareN * zAspect)));
                int zny = Math.Max(1, (int)Math.Ceiling((double)shareN / znx));
                if (shareN == 4 && zAspect >= 0.55 && zAspect <= 1.85) { znx = 2; zny = 2; }
                while ((z.Width / znx) > maxSpacingM && znx < 20) znx++;
                while ((z.Height / zny) > maxSpacingM && zny < 20) zny++;
                z.Nx = znx;
                z.Ny = zny;
            }

            if (hasExplicitLock && reqFixtureCount.HasValue && !isSingleRect)
            {
                List<double[]> cand = BuildSubZoneFixtures(rm, zones, mountH, minClearM);
                outNx = cand.Count;
                outNy = 1;
                outEval = EvaluateRoomIlluminanceGrid(rm, cand, roomPhot, rule, hm, mf, cu, reflCeil, reflWall, reflFloor, workplaneM);
                return cand;
            }

            List<double[]> bestRectPlaced = null;
            LightingEvalSummary bestRectEval = null;
            int bestNx = 1, bestNy = 1;
            double bestRectScore = -1.0;

            for (int iter = 0; iter < 6; iter++)
            {
                List<double[]> cand = BuildSubZoneFixtures(rm, zones, mountH, minClearM);
                if (cand.Count == 0)
                    cand.Add(new double[] { rm.VisualCenterXm, rm.VisualCenterYm, mountH, rotDeg });

                LightingEvalSummary ev = EvaluateRoomIlluminanceGrid(rm, cand, roomPhot, rule, hm, mf, cu, reflCeil, reflWall, reflFloor, workplaneM);
                double sc = (ev.PassCode ? 10.0 : 0.0) + Math.Min(1.2, ev.AvgLux / Math.Max(1.0, rule.TargetLux)) + 1.5 * Math.Min(1.2, ev.UniformityU0 / Math.Max(0.1, rule.MinUniformity));
                if (bestRectPlaced == null || sc > bestRectScore)
                {
                    bestRectPlaced = cand;
                    bestRectEval = ev;
                    bestRectScore = sc;
                    if (isSingleRect) { bestNx = zones[0].Nx; bestNy = zones[0].Ny; }
                    else { bestNx = cand.Count; bestNy = 1; }
                }
                if (ev.PassCode || cand.Count >= 120) break;

                // Closed-loop correction: find sub-zone needing boost (darkest point for U0, or all zones proportionally for Lux)
                if (!ev.PassLux)
                {
                    double mult = Math.Min(2.0, Math.Max(1.12, (rule.TargetLux * 1.04) / Math.Max(1.0, ev.AvgLux)));
                    int targetTot = Math.Max(cand.Count + 1, (int)Math.Ceiling(cand.Count * mult));
                    int safety = 0;
                    int curSum = 0;
                    for (int zi = 0; zi < zones.Count; zi++) curSum += zones[zi].Nx * zones[zi].Ny;
                    while (curSum < targetTot && safety < 24)
                    {
                        safety++;
                        int pickZ = 0;
                        double worstStep = -1.0;
                        bool pickX = true;
                        for (int zi = 0; zi < zones.Count; zi++)
                        {
                            double sx = zones[zi].Width / zones[zi].Nx;
                            double sy = zones[zi].Height / zones[zi].Ny;
                            if (sx > worstStep) { worstStep = sx; pickZ = zi; pickX = true; }
                            if (sy > worstStep) { worstStep = sy; pickZ = zi; pickX = false; }
                        }
                        int prevZ = zones[pickZ].Nx * zones[pickZ].Ny;
                        if (pickX) zones[pickZ].Nx++;
                        else zones[pickZ].Ny++;
                        curSum += (zones[pickZ].Nx * zones[pickZ].Ny - prevZ);
                    }
                }
                else
                {
                    // Uniformity / SHR boost on the specific sub-zone containing the darkest point
                    Point2d darkRot = RotatePoint2d(ev.DarkestXm, ev.DarkestYm, cosM, sinM);
                    int darkZoneIdx = 0;
                    double bestZDist = double.MaxValue;
                    for (int zi = 0; zi < zones.Count; zi++)
                    {
                        LightingSubZone z = zones[zi];
                        if (darkRot.X >= z.X0 - 1e-4 && darkRot.X <= z.X1 + 1e-4 && darkRot.Y >= z.Y0 - 1e-4 && darkRot.Y <= z.Y1 + 1e-4)
                        {
                            darkZoneIdx = zi;
                            break;
                        }
                        double zcx = 0.5 * (z.X0 + z.X1), zcy = 0.5 * (z.Y0 + z.Y1);
                        double zd = (darkRot.X - zcx) * (darkRot.X - zcx) + (darkRot.Y - zcy) * (darkRot.Y - zcy);
                        if (zd < bestZDist) { bestZDist = zd; darkZoneIdx = zi; }
                    }
                    LightingSubZone dz = zones[darkZoneIdx];
                    if ((dz.Width / dz.Nx) >= (dz.Height / dz.Ny)) dz.Nx++;
                    else dz.Ny++;
                }
            }

            outNx = bestNx;
            outNy = bestNy;
            outEval = bestRectEval;
            return bestRectPlaced;
        }

        private static short GetIsoluxColorIndex(double ratioToTarget)
        {
            if (ratioToTarget < 0.70) return 5;      // Blue (Dark)
            if (ratioToTarget < 0.92) return 4;      // Cyan (Slightly Below)
            if (ratioToTarget <= 1.35) return 3;     // Green (Optimal Code Band)
            if (ratioToTarget <= 1.85) return 2;     // Yellow (Bright)
            return 1;                                // Red (Overlit Hotspot)
        }

        private static void DrawIsoluxHeatmapOverlay(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            RoomPolygonInfo rm,
            LightingEvalSummary eval,
            double targetLux,
            double unitsPerM,
            ObjectId uStyle,
            List<ObjectId> createdIds)
        {
            if (eval == null || eval.GridPoints == null || eval.GridPoints.Count == 0) return;
            string isoLayer = EnsureLayerSafe(db, tr, "_AI_LUX_HEATMAP", 4, "Continuous");
            double cellArea = rm.AreaM2 / Math.Max(1, eval.GridPoints.Count);
            double dotRadius = ClampDouble(Math.Sqrt(cellArea) * 0.16, 0.06, 0.14) * unitsPerM;
            double txtH = ClampDouble(Math.Sqrt(cellArea) * 0.12, 0.055, 0.095) * unitsPerM;
            int stride = eval.GridPoints.Count > 120 ? 2 : 1;

            for (int i = 0; i < eval.GridPoints.Count; i += stride)
            {
                LightingGridPointLux pt = eval.GridPoints[i];
                double px = pt.X * unitsPerM;
                double py = pt.Y * unitsPerM;
                short aci = GetIsoluxColorIndex(pt.TotalLux / Math.Max(1.0, targetLux));

                Circle dot = new Circle(new Point3d(px, py, 0.0), Vector3d.ZAxis, dotRadius);
                dot.Layer = isoLayer;
                dot.ColorIndex = aci;
                ms.AppendEntity(dot);
                tr.AddNewlyCreatedDBObject(dot, true);
                createdIds.Add(dot.ObjectId);

                DBText lbl = new DBText();
                lbl.SetDatabaseDefaults(db);
                lbl.Layer = isoLayer;
                lbl.ColorIndex = aci;
                lbl.TextStyleId = uStyle;
                lbl.Height = txtH;
                lbl.TextString = Math.Round(pt.TotalLux).ToString(CultureInfo.InvariantCulture);
                lbl.Position = new Point3d(px + dotRadius * 1.3, py - txtH * 0.4, 0.0);
                ms.AppendEntity(lbl);
                tr.AddNewlyCreatedDBObject(lbl, true);
                createdIds.Add(lbl.ObjectId);
            }
        }

        private static void EmitPolygonAwareWiringForPhase(
            BlockTableRecord ms,
            Transaction tr,
            List<Point2d> vertsM,
            double visCenterXm,
            double visCenterYm,
            List<Point2d> ptsUnits,
            double unitsPerM,
            string wireLayer,
            short colorIdx,
            List<ObjectId> createdIds)
        {
            if (ptsUnits == null || ptsUnits.Count < 2) return;

            // Nearest-neighbor ordering starting from bottom-leftmost point
            List<Point2d> remaining = new List<Point2d>(ptsUnits);
            List<Point2d> ordered = new List<Point2d>(ptsUnits.Count);
            int startIdx = 0;
            double bestScore = double.MaxValue;
            for (int i = 0; i < remaining.Count; i++)
            {
                double s = remaining[i].X + remaining[i].Y * 0.85;
                if (s < bestScore) { bestScore = s; startIdx = i; }
            }
            ordered.Add(remaining[startIdx]);
            remaining.RemoveAt(startIdx);

            while (remaining.Count > 0)
            {
                Point2d cur = ordered[ordered.Count - 1];
                int bestNext = 0;
                double bestD = double.MaxValue;
                for (int i = 0; i < remaining.Count; i++)
                {
                    bool insideDirect = IsSegmentInsidePolygon(
                        vertsM, cur.X / unitsPerM, cur.Y / unitsPerM,
                        remaining[i].X / unitsPerM, remaining[i].Y / unitsPerM);
                    double d = cur.GetDistanceTo(remaining[i]) * (insideDirect ? 1.0 : 2.2);
                    if (d < bestD) { bestD = d; bestNext = i; }
                }
                ordered.Add(remaining[bestNext]);
                remaining.RemoveAt(bestNext);
            }

            Point2d visPtUnits = new Point2d(visCenterXm * unitsPerM, visCenterYm * unitsPerM);
            Polyline curPl = new Polyline();
            curPl.Layer = wireLayer;
            curPl.ColorIndex = colorIdx;
            curPl.AddVertexAt(0, ordered[0], 0.14, 0.0, 0.0);

            for (int wi = 1; wi < ordered.Count; wi++)
            {
                Point2d aU = ordered[wi - 1];
                Point2d bU = ordered[wi];
                bool directOk = IsSegmentInsidePolygon(vertsM, aU.X / unitsPerM, aU.Y / unitsPerM, bU.X / unitsPerM, bU.Y / unitsPerM);
                if (directOk)
                {
                    curPl.AddVertexAt(curPl.NumberOfVertices, bU, 0.14, 0.0, 0.0);
                }
                else
                {
                    bool viaCenterOk = IsSegmentInsidePolygon(vertsM, aU.X / unitsPerM, aU.Y / unitsPerM, visCenterXm, visCenterYm) &&
                                       IsSegmentInsidePolygon(vertsM, visCenterXm, visCenterYm, bU.X / unitsPerM, bU.Y / unitsPerM);
                    if (viaCenterOk)
                    {
                        curPl.AddVertexAt(curPl.NumberOfVertices, visPtUnits, 0.08, 0.0, 0.0);
                        curPl.AddVertexAt(curPl.NumberOfVertices, bU, 0.14, 0.0, 0.0);
                    }
                    else
                    {
                        if (curPl.NumberOfVertices >= 2)
                        {
                            ms.AppendEntity(curPl);
                            tr.AddNewlyCreatedDBObject(curPl, true);
                            createdIds.Add(curPl.ObjectId);
                        }
                        else
                        {
                            curPl.Dispose();
                        }
                        curPl = new Polyline();
                        curPl.Layer = wireLayer;
                        curPl.ColorIndex = colorIdx;
                        curPl.AddVertexAt(0, bU, 0.14, 0.0, 0.0);
                    }
                }
            }

            if (curPl.NumberOfVertices >= 2)
            {
                ms.AppendEntity(curPl);
                tr.AddNewlyCreatedDBObject(curPl, true);
                createdIds.Add(curPl.ObjectId);
            }
            else
            {
                curPl.Dispose();
            }
        }

        private static Dictionary<string, object> LightingDesignEngine(Document doc, Dictionary<string, object> args)
        {
            Database db = doc.Database;
            string standard = (GetStr(args, "standard") ?? "ECP").Trim().ToUpperInvariant();
            string iesPath = GetStr(args, "ies_path") ?? GetStr(args, "ldt_path");
            if (GetBool(args, "browse_ies", false))
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "اختر ملف الفوتومتري للكشاف (Select IES / EULUMDAT Photometry)";
                    dlg.Filter = "Photometry Files (*.ies;*.ldt)|*.ies;*.ldt|All Files (*.*)|*.*";
                    if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName))
                        iesPath = dlg.FileName;
                }
            }

            double? reqLumensOpt = GetNullableDouble(args, "fixture_lumens");
            double? reqWattsOpt = GetNullableDouble(args, "fixture_watts");
            bool hasExplicitWatts = reqWattsOpt.HasValue && reqWattsOpt.Value > 0.1;
            bool hasExplicitLumens = reqLumensOpt.HasValue && reqLumensOpt.Value > 1.0;
            double reqWatts = hasExplicitWatts ? reqWattsOpt.Value : 36.0;
            double reqLumens = hasExplicitLumens ? reqLumensOpt.Value : (hasExplicitWatts ? reqWatts * 100.0 : 3600.0);
            int? reqFixtureCount = GetNullableInt(args, "fixture_count");
            int? reqGridCols = GetNullableInt(args, "grid_cols");
            int? reqGridRows = GetNullableInt(args, "grid_rows");

            string rawBlockArg = GetStr(args, "block_name");
            string legendTagArg = GetStr(args, "legend_tag");
            string fixtureSourceArg = (GetStr(args, "fixture_source") ?? "auto").Trim().ToLowerInvariant();
            bool preferLegendInAuto = GetBool(args, "prefer_legend_in_auto", true);
            bool strictLegendLumens = GetBool(args, "strict_legend_lumens", false);
            bool drawIsolux = GetBool(args, "draw_isolux", false);

            bool autoSelectBySpace = (fixtureSourceArg != "legend" && fixtureSourceArg != "manual") &&
                                     string.IsNullOrWhiteSpace(legendTagArg) &&
                                     (string.IsNullOrWhiteSpace(rawBlockArg) || rawBlockArg.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(iesPath)) autoSelectBySpace = false;

            string fixtureName = autoSelectBySpace
                ? (hasExplicitWatts ? ("LED_DOWNLIGHT_" + Math.Round(reqWatts).ToString(CultureInfo.InvariantCulture) + "W") : "LED_PANEL_60x60")
                : (!string.IsNullOrWhiteSpace(rawBlockArg) && !rawBlockArg.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)
                    ? rawBlockArg.Trim()
                    : (!string.IsNullOrWhiteSpace(legendTagArg) ? legendTagArg.Trim() : "LED_PANEL_60x60"));

            PhotometricProfile phot = ParsePhotometricFile(iesPath, reqLumens, reqWatts, fixtureName);
            if (hasExplicitWatts || hasExplicitLumens)
            {
                phot.Watts = reqWatts;
                phot.TotalLumens = reqLumens;
                if (reqWatts <= 15.0 && autoSelectBySpace) { phot.WidthM = 0.16; phot.LengthM = 0.16; }
                phot.SpecSource = string.IsNullOrWhiteSpace(iesPath) ? "manual" : "ies_override";
                ApplyBeamAndShrFromMetadata(phot);
            }

            double? explicitLux = GetNullableDouble(args, "target_lux");
            double roomH = Math.Max(1.8, GetDouble(args, "room_height_m", 3.0));
            double workplaneM = Math.Max(0.0, Math.Min(roomH - 0.5, GetDouble(args, "workplane_m", 0.80)));
            double mountH = Math.Max(workplaneM + 0.5, GetDouble(args, "mounting_height_m", roomH));
            double mf = Math.Max(0.4, Math.Min(1.0, GetDouble(args, "maintenance_factor", 0.80)));
            double reflCeil = Math.Max(0.1, Math.Min(0.9, GetDouble(args, "reflectance_ceiling", 0.70)));
            double reflWall = Math.Max(0.1, Math.Min(0.85, GetDouble(args, "reflectance_walls", 0.50)));
            double reflFloor = Math.Max(0.05, Math.Min(0.5, GetDouble(args, "reflectance_floor", 0.20)));

            bool drawFixtures = GetBool(args, "draw_fixtures", true);
            bool balanceCircuits = GetBool(args, "balance_circuits", true);
            bool stampLabels = GetBool(args, "stamp_labels", true);
            bool drawTable = GetBool(args, "draw_table", true);
            bool exportExcel = GetBool(args, "export_excel", false);
            bool exportStf = GetBool(args, "export_stf", false);
            bool replaceExisting = GetBool(args, "replace_existing", true);
            bool zoom = GetBool(args, "zoom", true);
            string fixLayerReq = GetStr(args, "fixture_layer") ?? "E-LTG-FIXT";
            List<string> reqRoomNames = ExtractStringListArg(args, "room_names");
            string singleRoomFilter = GetStr(args, "room_name");
            if (!string.IsNullOrWhiteSpace(singleRoomFilter)) reqRoomNames.Add(singleRoomFilter.Trim());
            bool isSubsetFilter = reqRoomNames.Count > 0 || GetBool(args, "selected_only", false) || ExtractStringListArg(args, "handles").Count > 0;

            double unitsPerM = 1000.0;
            bool scaleInferred = false;
            string scaleWarning = "";

            List<RoomPolygonInfo> rooms = null;
            List<List<double[]>> fixturesPerRoomM = new List<List<double[]>>();
            List<Dictionary<string, object>> roomSummaries = new List<Dictionary<string, object>>();
            List<string> warnings = new List<string>();
            List<ObjectId> createdIds = new List<ObjectId>();
            List<ObjectId> erasedIds = new List<ObjectId>();
            Extents3d? mainDrawingExt = null;
            Extents3d? tableExt = null;
            int totalFixturesPlaced = 0;
            double totalWattsAll = 0;
            PhotometricProfile primarySummaryPhot = phot;

            bool switchedToModel = false;
            try { if (!db.TileMode) { db.TileMode = true; switchedToModel = true; } } catch (System.Exception __swallowed4) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L1339", __swallowed4); }

            using (DocumentLock docLock = doc.LockDocument())
            {
                if (string.IsNullOrWhiteSpace(iesPath) &&
                    (fixtureSourceArg == "legend" || !string.IsNullOrWhiteSpace(legendTagArg) || preferLegendInAuto || !autoSelectBySpace))
                {
                    EnsureAutoDrawingLegendExtracted(doc, null);
                }

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    Dictionary<string, bool> layerHiddenFlags = BuildLayerHiddenMap(db, tr);

                    string roomLayerFilter = GetStr(args, "room_layer") ?? GetStr(args, "layer_filter");
                    List<string> explicitHandles = ExtractStringListArg(args, "handles");
                    bool needExcl = explicitHandles.Count > 0 ||
                        (!string.IsNullOrWhiteSpace(roomLayerFilter) && IsExcludedArchitecturalBoundaryLayer(roomLayerFilter));

                    DocumentRoomAndTextSnapshot snap = GetOrBuildRoomAndTextSnapshot(
                        doc, db, ms, tr, layerHiddenFlags, IsExcludedArchitecturalBoundaryLayer, needExcl);

                    unitsPerM = snap.UnitsPerM > 1e-9 ? snap.UnitsPerM : 1000.0;
                    scaleInferred = snap.ScaleInferred;
                    scaleWarning = snap.ScaleWarning ?? "";
                    mainDrawingExt = snap.MainDrawingExtents;

                    List<string> allDetectedNames;
                    rooms = ExtractClosedRoomsFromModelSpace(doc, db, ms, tr, layerHiddenFlags, unitsPerM, args, out allDetectedNames, snap);
                    if (rooms.Count == 0)
                    {
                        tr.Commit();
                        if (reqRoomNames.Count > 0 && allDetectedNames.Count > 0)
                        {
                            return Err("لم يتم العثور على غرفة مطابقة لـ '" + string.Join(", ", reqRoomNames.ToArray()) +
                                       "'. الغرف المكتشفة في اللوحة: " + string.Join(" | ", allDetectedNames.ToArray()));
                        }
                        return Err("لم يتم العثور على غرف مغلقة (Closed Polylines/Circles >= 0.8 m²) في الرسم لحساب وتوزيع الإضاءة عليها.");
                    }

                    // Resolve Legend Luminaire if requested explicitly or named block/tag exists in Legend DB
                    ProjectLegendSpecItem explicitLegendSpec = null;
                    string legendMatchedBy = "";
                    bool shouldCheckLegend = string.IsNullOrWhiteSpace(iesPath) &&
                        (fixtureSourceArg == "legend" || !string.IsNullOrWhiteSpace(legendTagArg) ||
                         (fixtureSourceArg != "manual" && !autoSelectBySpace));
                    if (shouldCheckLegend)
                    {
                        TryResolveLegendLuminaire(
                            doc, db, tr, bt, unitsPerM,
                            rawBlockArg, legendTagArg,
                            fixtureSourceArg == "legend",
                            out explicitLegendSpec, out legendMatchedBy);

                        if (explicitLegendSpec != null)
                        {
                            if (strictLegendLumens && !explicitLegendSpec.Lumens.HasValue && !hasExplicitLumens)
                            {
                                tr.Commit();
                                return Err("الكشاف '" + explicitLegendSpec.BlockName + "' في الليجند لا يحتوي على قيمة اللومن (lm). يرجى إدخال `fixture_lumens` أو حفظها عبر `manage_project_legend_db`.");
                            }
                            phot = BuildPhotometricProfileFromLegendSpec(
                                explicitLegendSpec, phot,
                                hasExplicitWatts ? reqWattsOpt : null,
                                hasExplicitLumens ? reqLumensOpt : null);
                            primarySummaryPhot = phot;
                            autoSelectBySpace = false;
                            if (phot.LumensEstimated)
                                warnings.Add("الكشاف '" + phot.CatalogName + "' من الليجند يحتوي على الوات فقط (" + phot.Watts + "W)؛ تم تقدير اللومن تلقائياً بـ " + phot.TotalLumens + " lm (100 lm/W).");
                        }
                        else if (fixtureSourceArg == "legend")
                        {
                            tr.Commit();
                            return Err("لم يتم العثور على الكشاف المطلوب في جدول الليجند (" + (legendTagArg ?? rawBlockArg ?? "المحدد") + "). نفّذ `manage_project_legend_db(action='extract_from_drawing')` أو حدد صف الكشاف بالماوس.");
                        }
                    }

                    string fixLayer = EnsureLayerSafe(db, tr, fixLayerReq, 2, "Continuous");
                    string wireLayer = EnsureLayerSafe(db, tr, "E-LTG-WIRE", 1, "Continuous");
                    string lblLayer = EnsureLayerSafe(db, tr, "_AI_LIGHTING_LABELS", 3, "Continuous");
                    string isoLayerName = "_AI_LUX_HEATMAP";

                    if (replaceExisting && drawFixtures)
                    {
                        foreach (ObjectId oid in ms)
                        {
                            if (oid.IsErased) continue;
                            Entity oe = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                            if (oe == null || oe.IsErased) continue;
                            bool isOldFix = oe is BlockReference && string.Equals(oe.Layer, fixLayer, StringComparison.OrdinalIgnoreCase);
                            bool isOldLbl = string.Equals(oe.Layer, lblLayer, StringComparison.OrdinalIgnoreCase);
                            bool isOldWire = string.Equals(oe.Layer, wireLayer, StringComparison.OrdinalIgnoreCase);
                            bool isOldIso = string.Equals(oe.Layer, isoLayerName, StringComparison.OrdinalIgnoreCase);
                            if (isOldFix || isOldLbl || isOldWire || isOldIso)
                            {
                                if (isSubsetFilter)
                                {
                                    bool insideTarget = false;
                                    try
                                    {
                                        Extents3d oeEx = oe.GeometricExtents;
                                        double cxM = ((oeEx.MinPoint.X + oeEx.MaxPoint.X) * 0.5) / unitsPerM;
                                        double cyM = ((oeEx.MinPoint.Y + oeEx.MaxPoint.Y) * 0.5) / unitsPerM;
                                        for (int ri = 0; ri < rooms.Count; ri++)
                                        {
                                            if (IsPointInPolygon2D(rooms[ri].VerticesM, cxM, cyM))
                                            {
                                                insideTarget = true;
                                                break;
                                            }
                                        }
                                    }
                                    catch (System.Exception __swallowed6) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:CleanupSubset", __swallowed6); }
                                    if (!insideTarget) continue;
                                }
                                oe.UpgradeOpen();
                                oe.Erase(true);
                                erasedIds.Add(oid);
                            }
                        }
                    }

                    ObjectId uStyle = EnsureUnicodeTextStyle(db, tr);

                    ExcelSheetData calcSheet = new ExcelSheetData
                    {
                        Title = explicitLegendSpec != null
                            ? ("جدول حسابات وتوزيع الإضاءة (" + standard + ") - من الليجند: " + phot.CatalogName)
                            : (autoSelectBySpace
                                ? ("جدول حسابات وتوزيع الإضاءة (" + standard + ") - اختيار ذكي حسب الفراغ والليجند")
                                : ("جدول حسابات وتوزيع الإضاءة (" + standard + ") - " + phot.CatalogName)),
                        SheetName = "Lighting_Calculations",
                        Headers = new List<string> { "م", "الغرفة", "المساحة (m²)", "الكود المستهدف (lx)", "عدد الكشافات", "التوزيع", "متوسط الإضاءة (lx)", "التجانس U0", "القدرة (W)", "الحالة", "العدد × القدرة" }
                    };

                    double hm = Math.Max(0.5, mountH - workplaneM);
                    double ceilCavM = Math.Max(0.0, roomH - mountH);
                    double lblH = 0.095 * unitsPerM;

                    for (int r = 0; r < rooms.Count; r++)
                    {
                        RoomPolygonInfo rm = rooms[r];
                        LightingStandardRule rule = ResolveLightingStandard(rm.Name, standard, explicitLux);
                        bool allowSpaceOverride = autoSelectBySpace && !hasExplicitWatts && !hasExplicitLumens;
                        PhotometricProfile roomPhot = phot;

                        if (explicitLegendSpec != null)
                        {
                            roomPhot = phot;
                        }
                        else if (allowSpaceOverride && preferLegendInAuto)
                        {
                            ProjectLegendSpecItem legPicked;
                            if (TryAutoPickLegendLuminaireForSpace(doc, db, tr, bt, unitsPerM, rule.SpaceCategory, rule.TargetLux, out legPicked))
                            {
                                roomPhot = BuildPhotometricProfileFromLegendSpec(legPicked, phot, null, null);
                                if (roomPhot.LumensEstimated)
                                {
                                    string wMsg = "تم اختيار الكشاف '" + roomPhot.CatalogName + "' من الليجند لغرفة '" + rm.Name + "' بتقدير " + roomPhot.TotalLumens + " lm (100 lm/W).";
                                    if (!warnings.Contains(wMsg)) warnings.Add(wMsg);
                                }
                            }
                            else
                            {
                                roomPhot = ResolveSpaceAppropriatePhotometry(rule, phot, true);
                            }
                        }
                        else
                        {
                            roomPhot = ResolveSpaceAppropriatePhotometry(rule, phot, allowSpaceOverride);
                        }

                        if (!allowSpaceOverride && autoSelectBySpace && explicitLegendSpec == null && !roomPhot.SpecSource.StartsWith("legend", StringComparison.Ordinal))
                        {
                            string spaceCat = (rule.SpaceCategory ?? "").ToLowerInvariant();
                            if (spaceCat.Contains("bedroom") || spaceCat.Contains("living") || spaceCat.Contains("lobby"))
                            {
                                roomPhot = new PhotometricProfile
                                {
                                    CatalogName = "LED_DOWNLIGHT_" + Math.Round(phot.Watts).ToString(CultureInfo.InvariantCulture) + "W",
                                    Manufacturer = phot.Manufacturer,
                                    Watts = phot.Watts,
                                    TotalLumens = phot.TotalLumens,
                                    WidthM = phot.Watts <= 10.0 ? 0.14 : 0.20,
                                    LengthM = phot.Watts <= 10.0 ? 0.14 : 0.20,
                                    HeightM = 0.08,
                                    SpecSource = phot.SpecSource
                                };
                                ApplyBeamAndShrFromMetadata(roomPhot);
                            }
                            else if (spaceCat.Contains("restroom") || spaceCat.Contains("wc"))
                            {
                                roomPhot = new PhotometricProfile
                                {
                                    CatalogName = "LED_SPOT_IP44_" + Math.Round(phot.Watts).ToString(CultureInfo.InvariantCulture) + "W",
                                    Manufacturer = phot.Manufacturer,
                                    Watts = phot.Watts,
                                    TotalLumens = phot.TotalLumens,
                                    WidthM = 0.16,
                                    LengthM = 0.16,
                                    HeightM = 0.07,
                                    SpecSource = phot.SpecSource
                                };
                                ApplyBeamAndShrFromMetadata(roomPhot);
                            }
                        }

                        if (r == 0) primarySummaryPhot = roomPhot;

                        // Reuse exact existing block definition when coming from drawing Legend (fallback to generated if absent)
                        ObjectId roomFixDefId = ObjectId.Null;
                        if (drawFixtures)
                        {
                            if (bt.Has(roomPhot.CatalogName))
                                roomFixDefId = bt[roomPhot.CatalogName];
                            else
                                roomFixDefId = EnsureLuminaireBlockDef(db, tr, bt, SanitizeSymbolName(roomPhot.CatalogName), roomPhot.WidthM * unitsPerM, roomPhot.LengthM * unitsPerM);
                        }

                        // Generalized code Room Index K = 2*A / (P*Hm) + Zonal Cavity UF
                        double kIndex = ComputeRoomIndexK(rm.AreaM2, rm.PerimeterM, hm);
                        double cu = EstimateUtilizationFactor(
                            kIndex, reflCeil, reflWall, reflFloor,
                            roomPhot.DownwardFraction, roomPhot.BeamAngleDeg,
                            ceilCavM, workplaneM, hm);

                        int nx, ny;
                        string shapeStrategy;
                        LightingEvalSummary eval;
                        List<double[]> placedM = SolveOptimalRoomFixtures(
                            rm, roomPhot, rule, mountH, hm, mf, cu,
                            reflCeil, reflWall, reflFloor, workplaneM,
                            allowSpaceOverride, reqFixtureCount, reqGridCols, reqGridRows,
                            out nx, out ny, out shapeStrategy, out eval);

                        fixturesPerRoomM.Add(placedM);

                        double avgLux = eval.AvgLux;
                        double minE = eval.MinLux;
                        double u0 = eval.UniformityU0;
                        double roomWatts = placedM.Count * roomPhot.Watts;
                        double lpd = roomWatts / Math.Max(0.5, rm.AreaM2);
                        bool passCode = eval.PassCode;

                        totalFixturesPlaced += placedM.Count;
                        totalWattsAll += roomWatts;

                        // Place real CAD fixture blocks (honoring room axis rotation) + polygon-safe 3-phase wiring
                        if (drawFixtures)
                        {
                            List<Point2d>[] phasePts = new List<Point2d>[] { new List<Point2d>(), new List<Point2d>(), new List<Point2d>() };
                            short[] phaseColors = new short[] { 1, 2, 5 }; // L1=Red, L2=Yellow, L3=Blue
                            for (int fi = 0; fi < placedM.Count; fi++)
                            {
                                double fx = placedM[fi][0] * unitsPerM;
                                double fy = placedM[fi][1] * unitsPerM;
                                double rotRad = (placedM[fi].Length > 3 ? placedM[fi][3] : 0.0) * Math.PI / 180.0;
                                BlockReference br = new BlockReference(new Point3d(fx, fy, 0.0), roomFixDefId);
                                br.Layer = fixLayer;
                                br.Rotation = rotRad;
                                int ph = fi % 3;
                                if (balanceCircuits) br.ColorIndex = phaseColors[ph];
                                ms.AppendEntity(br);
                                tr.AddNewlyCreatedDBObject(br, true);
                                createdIds.Add(br.ObjectId);
                                phasePts[ph].Add(new Point2d(fx, fy));
                            }

                            if (balanceCircuits)
                            {
                                for (int ph = 0; ph < 3; ph++)
                                {
                                    EmitPolygonAwareWiringForPhase(
                                        ms, tr, rm.VerticesM, rm.VisualCenterXm, rm.VisualCenterYm,
                                        phasePts[ph], unitsPerM, wireLayer, phaseColors[ph], createdIds);
                                }
                            }
                        }

                        if (drawIsolux)
                        {
                            DrawIsoluxHeatmapOverlay(db, ms, tr, rm, eval, rule.TargetLux, unitsPerM, uStyle, createdIds);
                        }

                        if (stampLabels)
                        {
                            double lenM = Math.Max(0.8, rm.MaxXm - rm.MinXm);
                            string tagPfx = !string.IsNullOrEmpty(roomPhot.LegendTag) ? ("[" + roomPhot.LegendTag + "] ") : "";
                            string lblText = placedM.Count.ToString(CultureInfo.InvariantCulture) + "×" + tagPfx +
                                             Math.Round(roomPhot.Watts).ToString(CultureInfo.InvariantCulture) + "W" +
                                             "\\P" + avgLux.ToString("0", CultureInfo.InvariantCulture) + " lx | U0:" + u0.ToString("0.00", CultureInfo.InvariantCulture);
                            MText mt = new MText();
                            mt.SetDatabaseDefaults(db);
                            mt.Layer = lblLayer;
                            mt.ColorIndex = passCode ? (short)3 : (short)2;
                            mt.TextStyleId = uStyle;
                            mt.TextHeight = lblH;
                            mt.Width = Math.Max(0.4, Math.Min(3.2, lenM - 0.30) * unitsPerM);
                            mt.Attachment = AttachmentPoint.MiddleCenter;
                            mt.Location = new Point3d(rm.VisualCenterXm * unitsPerM, Math.Max(rm.MinYm + 0.35, rm.VisualCenterYm - 0.18) * unitsPerM, 0.0);
                            mt.Contents = lblText;
                            ms.AppendEntity(mt);
                            tr.AddNewlyCreatedDBObject(mt, true);
                            createdIds.Add(mt.ObjectId);
                        }

                        string layoutBadge = (shapeStrategy == "rect_grid" || shapeStrategy == "explicit_grid")
                            ? (nx.ToString(CultureInfo.InvariantCulture) + "x" + ny.ToString(CultureInfo.InvariantCulture))
                            : (shapeStrategy == "polar_circular"
                                ? ("Polar " + placedM.Count)
                                : (shapeStrategy.IndexOf("lloyd", StringComparison.OrdinalIgnoreCase) >= 0
                                    ? ("Curved " + placedM.Count)
                                    : ("Zones " + placedM.Count)));

                        calcSheet.Rows.Add(new List<string>
                        {
                            rm.Index.ToString(CultureInfo.InvariantCulture),
                            rm.Name,
                            rm.AreaM2.ToString("0.00", CultureInfo.InvariantCulture),
                            rule.TargetLux.ToString("0", CultureInfo.InvariantCulture),
                            placedM.Count.ToString(CultureInfo.InvariantCulture),
                            layoutBadge,
                            avgLux.ToString("0", CultureInfo.InvariantCulture),
                            u0.ToString("0.00", CultureInfo.InvariantCulture),
                            roomWatts.ToString("0.#", CultureInfo.InvariantCulture),
                            passCode ? "PASS" : "REVIEW",
                            placedM.Count.ToString(CultureInfo.InvariantCulture) + " × " + Math.Round(roomPhot.Watts).ToString(CultureInfo.InvariantCulture) + "W = " + roomWatts.ToString("0.#", CultureInfo.InvariantCulture) + "W"
                        });

                        roomSummaries.Add(new Dictionary<string, object>
                        {
                            { "room_id", rm.Id },
                            { "room_name", rm.Name },
                            { "space_category", rule.SpaceCategory },
                            { "luminaire", roomPhot.CatalogName },
                            { "legend_tag", roomPhot.LegendTag },
                            { "spec_source", roomPhot.SpecSource },
                            { "watts_per_fixture", roomPhot.Watts },
                            { "lumens_per_fixture", roomPhot.TotalLumens },
                            { "lumens_estimated", roomPhot.LumensEstimated },
                            { "area_m2", Math.Round(rm.AreaM2, 2) },
                            { "perimeter_m", Math.Round(rm.PerimeterM, 2) },
                            { "room_index_k", Math.Round(kIndex, 2) },
                            { "target_lux", rule.TargetLux },
                            { "fixtures_count", placedM.Count },
                            { "grid", layoutBadge },
                            { "shape_strategy", shapeStrategy },
                            { "avg_lux", Math.Round(avgLux, 1) },
                            { "min_lux", Math.Round(minE, 1) },
                            { "uniformity_u0", Math.Round(u0, 2) },
                            { "min_uniformity_req", rule.MinUniformity },
                            { "actual_shr", Math.Round(eval.ActualMaxShr, 2) },
                            { "max_shr_allowed", Math.Round(roomPhot.MaxShr, 2) },
                            { "border_exclusion_m", eval.BorderExclusionM },
                            { "watts", Math.Round(roomWatts, 1) },
                            { "lpd_w_m2", Math.Round(lpd, 2) },
                            { "cu_estimated", Math.Round(cu, 2) },
                            { "status", passCode ? "PASS" : "REVIEW" }
                        });
                    }

                    // When updating a subset of rooms (e.g. only Room 3), merge updated rows into existing full table instead of erasing other rooms!
                    ExcelSheetData existingSheet = null;
                    lock (s_lastCoordLock)
                    {
                        if (isSubsetFilter) s_lastLightingTableByDb.TryGetValue(db.UnmanagedObject, out existingSheet);
                    }
                    if (isSubsetFilter && existingSheet != null && existingSheet.Rows != null && existingSheet.Rows.Count > calcSheet.Rows.Count)
                    {
                        ExcelSheetData merged = new ExcelSheetData
                        {
                            Title = existingSheet.Title,
                            SheetName = existingSheet.SheetName,
                            Headers = new List<string>(existingSheet.Headers)
                        };
                        for (int er = 0; er < existingSheet.Rows.Count; er++)
                            merged.Rows.Add(new List<string>(existingSheet.Rows[er]));

                        for (int ur = 0; ur < calcSheet.Rows.Count; ur++)
                        {
                            List<string> newRow = calcSheet.Rows[ur];
                            string newNorm = NormalizeRoomMatchText(newRow.Count > 1 ? newRow[1] : "");
                            bool replaced = false;
                            for (int mr = 0; mr < merged.Rows.Count; mr++)
                            {
                                string oldNorm = NormalizeRoomMatchText(merged.Rows[mr].Count > 1 ? merged.Rows[mr][1] : "");
                                if (!string.IsNullOrEmpty(newNorm) && (oldNorm == newNorm || oldNorm.Contains(newNorm) || newNorm.Contains(oldNorm)))
                                {
                                    newRow[0] = merged.Rows[mr][0]; // keep original row number!
                                    merged.Rows[mr] = newRow;
                                    replaced = true;
                                    break;
                                }
                            }
                            if (!replaced)
                            {
                                newRow[0] = (merged.Rows.Count + 1).ToString(CultureInfo.InvariantCulture);
                                merged.Rows.Add(newRow);
                            }
                        }

                        int mergedFixTotal = 0;
                        double mergedWattTotal = 0.0;
                        for (int mr = 0; mr < merged.Rows.Count; mr++)
                        {
                            int fc; double fw;
                            if (merged.Rows[mr].Count > 4 && int.TryParse(merged.Rows[mr][4], NumberStyles.Any, CultureInfo.InvariantCulture, out fc))
                                mergedFixTotal += fc;
                            if (merged.Rows[mr].Count > 8 && double.TryParse(merged.Rows[mr][8], NumberStyles.Any, CultureInfo.InvariantCulture, out fw))
                                mergedWattTotal += fw;
                        }
                        merged.FooterRow = new List<string>
                        {
                            "", "الإجمالي",
                            "", "",
                            mergedFixTotal.ToString(CultureInfo.InvariantCulture),
                            "", "", "",
                            mergedWattTotal.ToString("0.#", CultureInfo.InvariantCulture) + " W",
                            "",
                            ""
                        };
                        calcSheet = merged;
                    }
                    else
                    {
                        calcSheet.FooterRow = new List<string>
                        {
                            "", "الإجمالي",
                            "", "",
                            totalFixturesPlaced.ToString(CultureInfo.InvariantCulture),
                            "", "", "",
                            totalWattsAll.ToString("0.#", CultureInfo.InvariantCulture) + " W",
                            "",
                            ""
                        };
                    }

                    lock (s_lastCoordLock)
                    {
                        s_lastLightingTableByDb[db.UnmanagedObject] = calcSheet;
                        s_lastGeneratedTableKindByDb[db.UnmanagedObject] = "lighting";
                    }

                    if (drawTable)
                    {
                        tableExt = RenderStyledScheduleTable(
                            doc, db, ms, tr, calcSheet, "_AI_LIGHTING_TABLE",
                            replaceExisting, GetStr(args, "table_position") ?? "outside_right",
                            GetNullableDouble(args, "table_gap"), null, mainDrawingExt,
                            createdIds, erasedIds);
                    }

                    db.UpdateExt(false);
                    tr.Commit();
                }

                if (createdIds.Count > 0 || erasedIds.Count > 0)
                {
                    CadUndoEntry undo = new CadUndoEntry();
                    undo.ToolName = "lighting_design_engine";
                    undo.Summary = "Lighting design (" + totalFixturesPlaced.ToString(CultureInfo.InvariantCulture) + " fixtures across " + rooms.Count.ToString(CultureInfo.InvariantCulture) + " rooms)";
                    undo.CreatedIds.AddRange(createdIds);
                    undo.ErasedIds.AddRange(erasedIds);
                    PushUndoEntry(doc, undo);
                }

                if (zoom && tableExt.HasValue && IsFiniteBounds(tableExt.Value))
                    ZoomToExtents3d(doc, tableExt.Value, 1.18);
                else
                    doc.Editor.Regen();
                doc.Editor.UpdateScreen();
            }

            Dictionary<string, object> res = new Dictionary<string, object>
            {
                { "standard", standard },
                { "fixture_source", fixtureSourceArg },
                { "luminaire", primarySummaryPhot.CatalogName },
                { "legend_tag", primarySummaryPhot.LegendTag },
                { "spec_source", primarySummaryPhot.SpecSource },
                { "lumens_per_fixture", primarySummaryPhot.TotalLumens },
                { "lumens_estimated", primarySummaryPhot.LumensEstimated },
                { "watts_per_fixture", primarySummaryPhot.Watts },
                { "beam_angle_deg", Math.Round(primarySummaryPhot.BeamAngleDeg, 1) },
                { "max_shr", Math.Round(primarySummaryPhot.MaxShr, 2) },
                { "ies_loaded", !string.IsNullOrEmpty(primarySummaryPhot.SourceFile) },
                { "isolux_drawn", drawIsolux },
                { "units_per_m", unitsPerM },
                { "scale_inferred", scaleInferred },
                { "scale_warning", scaleWarning },
                { "rooms_processed", rooms.Count },
                { "total_fixtures", totalFixturesPlaced },
                { "total_watts", Math.Round(totalWattsAll, 1) },
                { "fixture_layer", fixLayerReq },
                { "created_count", createdIds.Count },
                { "erased_count", erasedIds.Count },
                { "switched_to_model", switchedToModel },
                { "warnings", warnings },
                { "rooms", roomSummaries }
            };

            if (exportExcel)
            {
                ExcelSheetData xlSheet;
                lock (s_lastCoordLock) { s_lastLightingTableByDb.TryGetValue(db.UnmanagedObject, out xlSheet); }
                if (xlSheet != null)
                {
                    string xlTarget = GetStr(args, "excel_path") ?? ExcelTableInterop.ResolveDefaultExportPath(doc, "lighting_calculations", ".xlsx");
                    res["excel_exported"] = true;
                    res["excel_path"] = ExcelTableInterop.WriteSpreadsheet(xlTarget, xlSheet);
                }
            }

            if (exportStf)
            {
                string stfOut = GetStr(args, "stf_path") ?? ExcelTableInterop.ResolveDefaultExportPath(doc, "dialux_project", ".stf");
                string projName = Path.GetFileNameWithoutExtension(doc.Name ?? "Lighting_Project");
                res["stf_exported"] = true;
                res["stf_path"] = WriteDialuxStfFile(stfOut, projName, rooms, fixturesPerRoomM, primarySummaryPhot, roomH, workplaneM, reflCeil, reflWall, reflFloor, mf);
            }

            return Ok(res);
        }

        internal sealed class DialuxRoomReviewRow
        {
            public int Index;
            public string RoomName = "";
            public string Handle = "";
            public double AreaM2;
            public string SpaceCategory = "General / Office";
            public double TargetLux = 400.0;
            public double CeilingHeightM = 3.0;
            public double MountingHeightM = 3.0;
            public double WorkplaneM = 0.80;
            public double ReflCeiling = 0.70;
            public double ReflWalls = 0.50;
            public double ReflFloor = 0.20;
            public int FixtureCount;
            public bool HeightConfirmed;
            public string StatusNote = "";
        }

        internal sealed class DialuxLuminaireReviewRow
        {
            public string BlockName = "";
            public int Qty;
            public double Watt = 36.0;
            public double Lumens = 3600.0;
            public double LengthM = 0.60;
            public double WidthM = 0.60;
            public double HeightM = 0.05;
            public string MountingType = "Recessed";
            public string IesPath = "";
            public string Manufacturer = "Generic";
            public PhotometricProfile Photometry;
            public bool HasVerifiedLegendSpec;
            public bool MissingSpec { get { return !HasVerifiedLegendSpec; } }
            public string SpecStatus = "";
        }

        internal sealed class DialuxExportReviewForm : Form
        {
            private readonly DataGridView _roomsGrid = new DataGridView();
            private readonly DataGridView _lumGrid = new DataGridView();
            private readonly TextBox _txtPath = new TextBox();
            private readonly NumericUpDown _numMf = new NumericUpDown();
            private readonly NumericUpDown _numApplyHeight = new NumericUpDown();
            private readonly CheckBox _chkSaveDb = new CheckBox();
            private readonly Label _lblSummary = new Label();
            private readonly List<DialuxRoomReviewRow> _rooms;
            private readonly List<DialuxLuminaireReviewRow> _lums;

            internal DataGridView RoomsGrid { get { return _roomsGrid; } }
            internal DataGridView LuminairesGrid { get { return _lumGrid; } }
            internal string SelectedStfPath { get { return (_txtPath.Text ?? "").Trim(); } }
            internal double SelectedMaintenanceFactor { get { return (double)_numMf.Value; } }
            internal bool SaveToProjectDb { get { return _chkSaveDb.Checked; } }
            internal int MissingCount
            {
                get
                {
                    int c = 0;
                    for (int i = 0; i < _rooms.Count; i++) if (!_rooms[i].HeightConfirmed) c++;
                    for (int i = 0; i < _lums.Count; i++) if (_lums[i].MissingSpec) c++;
                    return c;
                }
            }

            public DialuxExportReviewForm(
                List<DialuxRoomReviewRow> rooms,
                List<DialuxLuminaireReviewRow> luminaires,
                string defaultStfPath,
                double defaultMf)
            {
                _rooms = rooms ?? new List<DialuxRoomReviewRow>();
                _lums = luminaires ?? new List<DialuxLuminaireReviewRow>();

                Text = "AI-Engineer Pro — DIALux Pre-Export Review & Missing Parameters";
                Width = 920;
                Height = 620;
                MinimumSize = new Size(720, 480);
                StartPosition = FormStartPosition.CenterParent;
                BackColor = Color.FromArgb(24, 28, 36);
                ForeColor = Color.FromArgb(230, 237, 243);
                try { Font = new System.Drawing.Font("Segoe UI", 9.5F, FontStyle.Regular); } catch (System.Exception __swallowed7) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L1918", __swallowed7); }

                Panel header = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Color.FromArgb(17, 24, 39), Padding = new Padding(12, 8, 12, 8) };
                Panel accent = new Panel { Dock = DockStyle.Top, Height = 3, BackColor = Color.FromArgb(59, 130, 246) };
                Label title = new Label
                {
                    Text = "⚡ مراجعة بيانات DIALux والبنود الناقصة قبل التصدير (.stf)",
                    Dock = DockStyle.Top,
                    AutoSize = true,
                    ForeColor = Color.White
                };
                try { title.Font = new System.Drawing.Font("Segoe UI", 11F, FontStyle.Bold); } catch (System.Exception __swallowed8) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L1929", __swallowed8); }
                _lblSummary.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "الغرف المكتشفة: {0} | أنواع الكشافات: {1} | بنود افتراضية/ناقصة تحتاج تأكيد أو تعديل: {2}",
                    _rooms.Count, _lums.Count, MissingCount);
                _lblSummary.Dock = DockStyle.Top;
                _lblSummary.AutoSize = true;
                _lblSummary.ForeColor = MissingCount > 0 ? Color.FromArgb(251, 191, 36) : Color.FromArgb(74, 222, 128);
                header.Controls.Add(_lblSummary);
                header.Controls.Add(title);

                FlowLayoutPanel topBar = new FlowLayoutPanel
                {
                    Dock = DockStyle.Top,
                    AutoSize = true,
                    BackColor = Color.FromArgb(30, 41, 59),
                    Padding = new Padding(10, 6, 10, 6),
                    WrapContents = true
                };
                _numMf.Minimum = 0.40M; _numMf.Maximum = 1.00M; _numMf.DecimalPlaces = 2; _numMf.Increment = 0.05M;
                _numMf.Value = (decimal)Math.Max(0.40, Math.Min(1.00, defaultMf));
                _numMf.Width = 65;

                _numApplyHeight.Minimum = 2.0M; _numApplyHeight.Maximum = 25.0M; _numApplyHeight.DecimalPlaces = 2; _numApplyHeight.Increment = 0.1M;
                _numApplyHeight.Value = _rooms.Count > 0 ? (decimal)Math.Max(2.0, Math.Min(25.0, _rooms[0].CeilingHeightM)) : 3.0M;
                _numApplyHeight.Width = 65;

                Button btnApplyAll = new Button
                {
                    Text = "تطبيق الارتفاع على كل الغرف",
                    AutoSize = true,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(37, 99, 235),
                    ForeColor = Color.White,
                    Margin = new Padding(6, 0, 12, 0)
                };
                btnApplyAll.Click += delegate
                {
                    double hVal = (double)_numApplyHeight.Value;
                    for (int r = 0; r < _roomsGrid.Rows.Count; r++)
                    {
                        _roomsGrid.Rows[r].Cells["CeilingH"].Value = hVal.ToString("0.00", CultureInfo.InvariantCulture);
                        _roomsGrid.Rows[r].Cells["MountH"].Value = hVal.ToString("0.00", CultureInfo.InvariantCulture);
                        _roomsGrid.Rows[r].Cells["Status"].Value = "مؤكد يدوياً";
                        _roomsGrid.Rows[r].Cells["CeilingH"].Style.BackColor = Color.FromArgb(20, 83, 45);
                    }
                };

                Label lblPath = new Label { Text = "ملف STF:", AutoSize = true, Margin = new Padding(4, 6, 4, 2) };
                _txtPath.Text = defaultStfPath ?? "";
                _txtPath.Width = 260;
                _txtPath.BackColor = Color.FromArgb(15, 23, 42);
                _txtPath.ForeColor = Color.White;
                Button btnBrowse = new Button
                {
                    Text = "...",
                    Width = 34,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(51, 65, 85),
                    ForeColor = Color.White
                };
                btnBrowse.Click += delegate
                {
                    using (SaveFileDialog sfd = new SaveFileDialog())
                    {
                        sfd.Filter = "DIALux Interface File (*.stf)|*.stf";
                        sfd.DefaultExt = "stf";
                        sfd.FileName = Path.GetFileName(_txtPath.Text);
                        if (sfd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(sfd.FileName))
                            _txtPath.Text = sfd.FileName;
                    }
                };

                topBar.Controls.Add(new Label { Text = "MF:", AutoSize = true, Margin = new Padding(2, 6, 2, 2) });
                topBar.Controls.Add(_numMf);
                topBar.Controls.Add(new Label { Text = "  ارتفاع السقف (م):", AutoSize = true, Margin = new Padding(6, 6, 2, 2) });
                topBar.Controls.Add(_numApplyHeight);
                topBar.Controls.Add(btnApplyAll);
                topBar.Controls.Add(lblPath);
                topBar.Controls.Add(_txtPath);
                topBar.Controls.Add(btnBrowse);

                TabControl tabs = new TabControl { Dock = DockStyle.Fill };
                TabPage tabRooms = new TabPage("الغرف والارتفاعات / Rooms & Heights");
                TabPage tabLums = new TabPage("الكشافات والليجند / Luminaires & IES");

                StyleGrid(_roomsGrid);
                _roomsGrid.Columns.Add("RoomName", "اسم الغرفة");
                _roomsGrid.Columns.Add("AreaM2", "المساحة m2");
                _roomsGrid.Columns.Add("SpaceType", "نوع الغرفة");
                _roomsGrid.Columns.Add("CeilingH", "ارتفاع السقف (م)");
                _roomsGrid.Columns.Add("MountH", "ارتفاع الكشاف (م)");
                _roomsGrid.Columns.Add("Workplane", "مستوى العمل (م)");
                _roomsGrid.Columns.Add("TargetLux", "Lux المطلوب");
                _roomsGrid.Columns.Add("FixCount", "الكشافات");
                _roomsGrid.Columns.Add("Status", "الحالة");
                _roomsGrid.Columns["AreaM2"].ReadOnly = true;
                _roomsGrid.Columns["FixCount"].ReadOnly = true;
                _roomsGrid.Columns["Status"].ReadOnly = true;

                for (int i = 0; i < _rooms.Count; i++)
                {
                    DialuxRoomReviewRow rr = _rooms[i];
                    int rowIdx = _roomsGrid.Rows.Add(
                        rr.RoomName,
                        rr.AreaM2.ToString("0.##", CultureInfo.InvariantCulture),
                        rr.SpaceCategory,
                        rr.CeilingHeightM.ToString("0.00", CultureInfo.InvariantCulture),
                        rr.MountingHeightM.ToString("0.00", CultureInfo.InvariantCulture),
                        rr.WorkplaneM.ToString("0.00", CultureInfo.InvariantCulture),
                        rr.TargetLux.ToString("0", CultureInfo.InvariantCulture),
                        rr.FixtureCount.ToString(CultureInfo.InvariantCulture),
                        rr.StatusNote);
                    if (!rr.HeightConfirmed)
                        _roomsGrid.Rows[rowIdx].Cells["CeilingH"].Style.BackColor = Color.FromArgb(120, 53, 15);
                }

                StyleGrid(_lumGrid);
                _lumGrid.Columns.Add("BlockName", "اسم البلوك");
                _lumGrid.Columns.Add("Qty", "الكمية");
                _lumGrid.Columns.Add("Watt", "القدرة (W)");
                _lumGrid.Columns.Add("Lumens", "اللومن (lm)");
                _lumGrid.Columns.Add("MountType", "التركيب");
                _lumGrid.Columns.Add("IesPath", "ملف .ies / .ldt");
                _lumGrid.Columns.Add("SpecStatus", "مصدر المواصفة");
                _lumGrid.Columns["BlockName"].ReadOnly = true;
                _lumGrid.Columns["Qty"].ReadOnly = true;
                _lumGrid.Columns["SpecStatus"].ReadOnly = true;

                for (int i = 0; i < _lums.Count; i++)
                {
                    DialuxLuminaireReviewRow lr = _lums[i];
                    int rowIdx = _lumGrid.Rows.Add(
                        lr.BlockName,
                        lr.Qty.ToString(CultureInfo.InvariantCulture),
                        lr.Watt.ToString("0.##", CultureInfo.InvariantCulture),
                        lr.Lumens.ToString("0", CultureInfo.InvariantCulture),
                        lr.MountingType,
                        lr.IesPath,
                        lr.SpecStatus);
                    if (lr.MissingSpec)
                        _lumGrid.Rows[rowIdx].Cells["Watt"].Style.BackColor = Color.FromArgb(127, 29, 29);
                }

                tabRooms.Controls.Add(_roomsGrid);
                tabLums.Controls.Add(_lumGrid);
                tabs.TabPages.Add(tabRooms);
                tabs.TabPages.Add(tabLums);

                Panel footer = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = Color.FromArgb(17, 24, 39), Padding = new Padding(12, 8, 12, 8) };
                _chkSaveDb.Text = "حفظ الارتفاعات والمواصفات في قاعدة بيانات المشروع";
                _chkSaveDb.Checked = true;
                _chkSaveDb.AutoSize = true;
                _chkSaveDb.Location = new Point(12, 14);

                Button btnOk = new Button
                {
                    Text = "✅ اعتماد وتصدير DIALux (.stf)",
                    DialogResult = DialogResult.OK,
                    AutoSize = true,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(22, 101, 52),
                    ForeColor = Color.White,
                    Anchor = AnchorStyles.Right | AnchorStyles.Top,
                    Location = new Point(660, 9)
                };
                btnOk.Click += delegate { ApplyGridsBackToModels(); Close(); };

                Button btnCancel = new Button
                {
                    Text = "إلغاء",
                    DialogResult = DialogResult.Cancel,
                    AutoSize = true,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(71, 85, 105),
                    ForeColor = Color.White,
                    Anchor = AnchorStyles.Right | AnchorStyles.Top,
                    Location = new Point(580, 9)
                };

                footer.Controls.Add(_chkSaveDb);
                footer.Controls.Add(btnCancel);
                footer.Controls.Add(btnOk);

                Controls.Add(tabs);
                Controls.Add(topBar);
                Controls.Add(header);
                Controls.Add(accent);
                Controls.Add(footer);
                AcceptButton = btnOk;
                CancelButton = btnCancel;
            }

            private static void StyleGrid(DataGridView g)
            {
                g.Dock = DockStyle.Fill;
                g.AllowUserToAddRows = false;
                g.AllowUserToDeleteRows = false;
                g.RowHeadersVisible = false;
                g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
                g.BackgroundColor = Color.FromArgb(19, 23, 32);
                g.GridColor = Color.FromArgb(51, 65, 85);
                g.DefaultCellStyle.BackColor = Color.FromArgb(26, 32, 44);
                g.DefaultCellStyle.ForeColor = Color.FromArgb(230, 237, 243);
                g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(37, 99, 235);
                g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(30, 41, 59);
                g.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
                g.EnableHeadersVisualStyles = false;
            }

            internal void ApplyGridsBackToModels()
            {
                for (int i = 0; i < _rooms.Count && i < _roomsGrid.Rows.Count; i++)
                {
                    DataGridViewRow row = _roomsGrid.Rows[i];
                    _rooms[i].RoomName = Convert.ToString(row.Cells["RoomName"].Value, CultureInfo.InvariantCulture) ?? _rooms[i].RoomName;
                    _rooms[i].SpaceCategory = Convert.ToString(row.Cells["SpaceType"].Value, CultureInfo.InvariantCulture) ?? _rooms[i].SpaceCategory;
                    double v;
                    if (double.TryParse(Convert.ToString(row.Cells["CeilingH"].Value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v) && v >= 1.8)
                        _rooms[i].CeilingHeightM = v;
                    if (double.TryParse(Convert.ToString(row.Cells["MountH"].Value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v) && v >= 1.5)
                        _rooms[i].MountingHeightM = Math.Min(_rooms[i].CeilingHeightM, v);
                    if (double.TryParse(Convert.ToString(row.Cells["Workplane"].Value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v) && v >= 0.0)
                        _rooms[i].WorkplaneM = v;
                    if (double.TryParse(Convert.ToString(row.Cells["TargetLux"].Value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v) && v > 10.0)
                        _rooms[i].TargetLux = v;
                    _rooms[i].HeightConfirmed = true;
                }

                for (int i = 0; i < _lums.Count && i < _lumGrid.Rows.Count; i++)
                {
                    DataGridViewRow row = _lumGrid.Rows[i];
                    double v;
                    if (double.TryParse(Convert.ToString(row.Cells["Watt"].Value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v) && v > 0.0)
                        _lums[i].Watt = v;
                    if (double.TryParse(Convert.ToString(row.Cells["Lumens"].Value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v) && v > 0.0)
                        _lums[i].Lumens = v;
                    _lums[i].MountingType = Convert.ToString(row.Cells["MountType"].Value, CultureInfo.InvariantCulture) ?? _lums[i].MountingType;
                    string ies = (Convert.ToString(row.Cells["IesPath"].Value, CultureInfo.InvariantCulture) ?? "").Trim();
                    _lums[i].IesPath = ies;
                    if (!string.IsNullOrEmpty(ies) && File.Exists(ies))
                        _lums[i].Photometry = ParsePhotometricFile(ies, _lums[i].Lumens, _lums[i].Watt, _lums[i].BlockName);
                    else if (_lums[i].Photometry != null)
                    {
                        _lums[i].Photometry.Watts = _lums[i].Watt;
                        _lums[i].Photometry.TotalLumens = _lums[i].Lumens;
                    }
                    _lums[i].HasVerifiedLegendSpec = _lums[i].Watt > 0.0;
                }
            }
        }

        private static PhotometricProfile ResolveDialuxLuminaireDefaults(string blockName, double fallbackWatts, double fallbackLumens)
        {
            string bn = (blockName ?? "").Trim();
            string up = bn.ToUpperInvariant();
            for (int i = 0; i < s_lightingSpacePresets.Length; i++)
            {
                LightingSpacePreset p = s_lightingSpacePresets[i];
                if (!string.IsNullOrEmpty(p.DefaultCatalog) &&
                    string.Equals(p.DefaultCatalog, bn, StringComparison.OrdinalIgnoreCase))
                {
                    return new PhotometricProfile
                    {
                        CatalogName = p.DefaultCatalog,
                        Manufacturer = p.DefaultManufacturer ?? "Generic",
                        Watts = p.DefaultWatts > 0 ? p.DefaultWatts : fallbackWatts,
                        TotalLumens = p.DefaultLumens > 0 ? p.DefaultLumens : fallbackLumens,
                        WidthM = p.WidthM > 0 ? p.WidthM : 0.22,
                        LengthM = p.LengthM > 0 ? p.LengthM : 0.22,
                        HeightM = p.HeightM > 0 ? p.HeightM : 0.08
                    };
                }
            }

            double parsedW = 0.0;
            Match mw = Regex.Match(up, @"(?:^|[_\-\s])(\d{1,3}(?:\.\d+)?)\s*W(?:$|[_\-\s])");
            if (mw.Success)
                double.TryParse(mw.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out parsedW);

            bool isRound = up.Contains("DOWNLIGHT") || up.Contains("SPOT") || up.Contains("DL_") || up.Contains("BULB");
            bool isLinear = up.Contains("BATTEN") || up.Contains("LINEAR") || up.Contains("STRIP");
            double usedW = parsedW > 0.5 ? parsedW : fallbackWatts;
            double usedLm = parsedW > 0.5
                ? Math.Round(parsedW * (up.Contains("IP44") || parsedW <= 12.0 ? 92.0 : 100.0), 0)
                : fallbackLumens;
            if (parsedW > 0.5 && !up.Contains("IP44") && usedLm < parsedW * 99.0)
                usedLm = Math.Round(parsedW * 100.0, 0);

            return new PhotometricProfile
            {
                CatalogName = string.IsNullOrEmpty(bn) ? "LED_Fixture" : bn,
                Manufacturer = up.Contains("CLEANROOM") ? "Medical_Cleanroom" : (up.Contains("IP44") ? "Waterproof_IP44" : "Architectural_LED"),
                Watts = usedW,
                TotalLumens = usedLm,
                WidthM = isRound ? (usedW <= 8.0 ? 0.16 : (usedW <= 13.0 ? 0.18 : 0.22)) : (isLinear ? 0.15 : 0.60),
                LengthM = isRound ? (usedW <= 8.0 ? 0.16 : (usedW <= 13.0 ? 0.18 : 0.22)) : (isLinear ? 1.20 : 0.60),
                HeightM = isRound ? 0.08 : 0.06
            };
        }

        private static string WriteSyntheticLm63IesFile(string iesPath, DialuxLuminaireReviewRow def)
        {
            if (def == null || string.IsNullOrWhiteSpace(iesPath)) return "";
            double lm = def.Lumens > 10.0 ? def.Lumens : 1500.0;
            double w = def.Watt > 0.5 ? def.Watt : 15.0;
            double bw = def.WidthM > 0.02 ? def.WidthM : 0.22;
            double bl = def.LengthM > 0.02 ? def.LengthM : 0.22;
            double bh = def.HeightM > 0.01 ? def.HeightM : 0.07;

            StringBuilder sb = new StringBuilder();
            sb.Append("IESNA:LM-63-2002\r\n");
            sb.Append("[TEST] AI-Engineer Synthetic ECP/EN12464 Photometry\r\n");
            sb.Append("[MANUFAC] " + SanitizeStfValue(def.Manufacturer, "Generic_LED") + "\r\n");
            sb.Append("[LUMCAT] " + SanitizeStfValue(def.BlockName, "LED_Fixture") + "\r\n");
            sb.Append("[LUMINAIRE] " + SanitizeStfValue(def.BlockName, "LED_Fixture") + " (" + w.ToString("0.#", CultureInfo.InvariantCulture) + "W / " + lm.ToString("0", CultureInfo.InvariantCulture) + "lm)\r\n");
            sb.Append("TILT=NONE\r\n");
            sb.Append(string.Format(CultureInfo.InvariantCulture,
                "1 {0:0.##} 1 19 1 1 2 {1:0.###} {2:0.###} {3:0.###} 1.0 1.0 {4:0.##}\r\n",
                lm, bw, bl, bh, w));
            sb.Append("0 5 10 15 20 25 30 35 40 45 50 55 60 65 70 75 80 85 90\r\n");
            sb.Append("0\r\n");

            double i0 = lm / Math.PI;
            List<string> vals = new List<string>(19);
            for (int deg = 0; deg <= 90; deg += 5)
            {
                double rad = deg * Math.PI / 180.0;
                double cd = Math.Max(0.0, i0 * Math.Cos(rad));
                vals.Add(cd.ToString("0.##", CultureInfo.InvariantCulture));
            }
            sb.Append(string.Join(" ", vals.ToArray()) + "\r\n");

            string fullIes = Path.GetFullPath(iesPath);
            string dir = Path.GetDirectoryName(fullIes);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(fullIes, sb.ToString(), new UTF8Encoding(false));
            return fullIes;
        }

        private static string WriteDialuxStfFile(
            string stfPath,
            string projectName,
            List<RoomPolygonInfo> rooms,
            List<List<KeyValuePair<string, double[]>>> luminairesPerRoom,
            Dictionary<string, DialuxLuminaireReviewRow> lumDefs,
            List<DialuxRoomReviewRow> roomRows,
            double mf)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("[VERSION]\r\n");
            sb.Append("STFF=1.0.5\r\n");
            sb.Append("Progname=AIEngineer.AutoCAD\r\n");
            sb.Append("Progvers=2.0\r\n\r\n");

            sb.Append("[PROJECT]\r\n");
            sb.Append("Name=" + SanitizeStfRoomName(projectName, "AutoCAD_Lighting_Project") + "\r\n");
            sb.Append("Date=" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\r\n");
            sb.Append("Operator=AI-Engineer\r\n");
            sb.Append("NrRooms=" + rooms.Count.ToString(CultureInfo.InvariantCulture) + "\r\n");
            for (int r = 0; r < rooms.Count; r++)
                sb.Append("Room" + (r + 1).ToString(CultureInfo.InvariantCulture) + "=ROOM.R" + (r + 1).ToString(CultureInfo.InvariantCulture) + "\r\n");
            sb.Append("\r\n");

            Dictionary<string, string> blockToSection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<DialuxLuminaireReviewRow> orderedDefs = new List<DialuxLuminaireReviewRow>(lumDefs.Values);
            if (orderedDefs.Count == 0)
            {
                orderedDefs.Add(new DialuxLuminaireReviewRow { BlockName = "LED_Fixture", Watt = 36.0, Lumens = 3600.0 });
            }
            for (int li = 0; li < orderedDefs.Count; li++)
            {
                DialuxLuminaireReviewRow def = orderedDefs[li];
                string sec = "LUMINAIRE.L" + (li + 1).ToString(CultureInfo.InvariantCulture);
                blockToSection[def.BlockName] = sec;
                PhotometricProfile prof = def.Photometry;
                string upName = (def.BlockName ?? "").ToUpperInvariant();
                int stfShape = (upName.Contains("DOWNLIGHT") || upName.Contains("SPOT") || upName.Contains("DL_")) ? 0 : 1;
                string catModel = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} ({1:0.#}W / {2:0}lm)",
                    SanitizeStfValue(def.BlockName, "LED_Fixture"),
                    def.Watt,
                    def.Lumens);
                sb.Append("[" + sec + "]\r\n");
                sb.Append("Manufacturer=" + SanitizeStfValue(prof != null ? prof.Manufacturer : def.Manufacturer, "Generic") + "\r\n");
                sb.Append("Model=" + catModel + "\r\n");
                sb.Append("OrderNr=" + SanitizeStfValue(def.BlockName, "LED-36W") + "\r\n");
                sb.Append("Name=" + SanitizeStfValue(def.BlockName, "LED_Fixture") + "\r\n");
                if (!string.IsNullOrWhiteSpace(def.IesPath))
                    sb.Append("Photometry=" + SanitizeStfValue(Path.GetFileName(def.IesPath), "") + "\r\n");
                double boxL = prof != null && prof.LengthM > 0 ? prof.LengthM : def.LengthM;
                double boxW = prof != null && prof.WidthM > 0 ? prof.WidthM : def.WidthM;
                double boxH = prof != null && prof.HeightM > 0 ? prof.HeightM : def.HeightM;
                sb.Append("Box=" + boxL.ToString("0.000", CultureInfo.InvariantCulture) + " " +
                              boxW.ToString("0.000", CultureInfo.InvariantCulture) + " " +
                              boxH.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("Shape=" + stfShape.ToString(CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("NrLamps=1\r\n");
                sb.Append("MountingType=1\r\n");
                sb.Append("Load=" + def.Watt.ToString("0.##", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("Flux=" + def.Lumens.ToString("0.##", CultureInfo.InvariantCulture) + "\r\n\r\n");
            }

            for (int r = 0; r < rooms.Count; r++)
            {
                RoomPolygonInfo rm = rooms[r];
                DialuxRoomReviewRow rRow = (roomRows != null && r < roomRows.Count) ? roomRows[r] : new DialuxRoomReviewRow();
                List<KeyValuePair<string, double[]>> lums =
                    (luminairesPerRoom != null && r < luminairesPerRoom.Count)
                    ? luminairesPerRoom[r]
                    : new List<KeyValuePair<string, double[]>>();

                sb.Append("[ROOM.R" + (r + 1).ToString(CultureInfo.InvariantCulture) + "]\r\n");
                sb.Append("Name=" + SanitizeStfRoomName(!string.IsNullOrWhiteSpace(rRow.RoomName) ? rRow.RoomName : rm.Name, "Room_" + (r + 1).ToString(CultureInfo.InvariantCulture)) + "\r\n");
                sb.Append("Height=" + rRow.CeilingHeightM.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("WorkingPlane=" + rRow.WorkplaneM.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("MF=" + mf.ToString("0.00", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("R_Ceiling=" + rRow.ReflCeiling.ToString("0.00", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("R_Floor=" + rRow.ReflFloor.ToString("0.00", CultureInfo.InvariantCulture) + "\r\n");
                sb.Append("NrPoints=" + rm.VerticesM.Count.ToString(CultureInfo.InvariantCulture) + "\r\n");
                for (int v = 0; v < rm.VerticesM.Count; v++)
                {
                    sb.Append("Point" + (v + 1).ToString(CultureInfo.InvariantCulture) + "=" +
                              rm.VerticesM[v].X.ToString("0.000", CultureInfo.InvariantCulture) + " " +
                              rm.VerticesM[v].Y.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                    sb.Append("R_Wall" + (v + 1).ToString(CultureInfo.InvariantCulture) + "=" +
                              rRow.ReflWalls.ToString("0.00", CultureInfo.InvariantCulture) + "\r\n");
                }
                sb.Append("NrStruct=0\r\n");
                sb.Append("NrLums=" + lums.Count.ToString(CultureInfo.InvariantCulture) + "\r\n");
                for (int k = 0; k < lums.Count; k++)
                {
                    KeyValuePair<string, double[]> lum = lums[k];
                    string sec;
                    if (!blockToSection.TryGetValue(lum.Key ?? "", out sec))
                        sec = "LUMINAIRE.L1";
                    double[] lp = lum.Value;
                    double zM = (lp != null && lp.Length > 2 && lp[2] > 0) ? lp[2] : rRow.MountingHeightM;
                    string pfx = "Lum" + (k + 1).ToString(CultureInfo.InvariantCulture);
                    sb.Append(pfx + "=" + sec + "\r\n");
                    sb.Append(pfx + ".Pos=" + lp[0].ToString("0.000", CultureInfo.InvariantCulture) + " " +
                              lp[1].ToString("0.000", CultureInfo.InvariantCulture) + " " +
                              zM.ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                    sb.Append(pfx + ".Rot=0.000 0.000 " + lp[3].ToString("0.000", CultureInfo.InvariantCulture) + "\r\n");
                }
                sb.Append("\r\n");
            }

            string fullStf = Path.GetFullPath(stfPath);
            string dir = Path.GetDirectoryName(fullStf);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // MUST write UTF-8 WITHOUT BOM (or pure ASCII) because DIALux evo's StfManager.IsStfFile rejects files starting with EF BB BF BOM!
            File.WriteAllText(fullStf, sb.ToString(), new UTF8Encoding(false));
            return fullStf;
        }

        private static bool HasAnyXDataApp(Entity ent, params string[] appNames)
        {
            if (ent == null || appNames == null) return false;
            for (int i = 0; i < appNames.Length; i++)
            {
                try
                {
                    using (ResultBuffer rb = ent.GetXDataForApplication(appNames[i]))
                    {
                        if (rb != null) return true;
                    }
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:HasAnyXDataApp", ex); }
            }
            return false;
        }

        private static bool IsNonLuminaireMepOrShopBlock(
            Transaction tr,
            BlockReference br,
            string blockName,
            string layerName,
            ProjectLegendSpecItem legSpec,
            bool inLegendDb)
        {
            if (br == null) return true;

            string lyrUp = (layerName ?? "").Trim().ToUpperInvariant();
            string bnUp = (blockName ?? "").Trim().ToUpperInvariant();

            if (HasAnyXDataApp(br,
                "AIENG_SHOP_BOX", "AIENG_SHOP_ROUTE", "AIENG_SHOP_FITTING", "AIENG_SHOP_TAG",
                "AIENG_DYN_ROOM", "AIENG_DYN_OPENING", "AIENG_DYN_WALL", "AIENG_DYN_COL"))
                return true;

            if (inLegendDb && legSpec != null && !string.IsNullOrWhiteSpace(legSpec.Category))
            {
                string catLow = legSpec.Category.Trim().ToLowerInvariant();
                if (catLow == "switches" || catLow == "switch" ||
                    catLow == "sockets" || catLow == "socket" || catLow == "power" ||
                    catLow == "panel" || catLow == "panels" || catLow == "distribution" ||
                    catLow == "conduit" || catLow == "box" || catLow == "boxes" || catLow == "cable")
                    return true;
            }

            if (lyrUp.StartsWith("_AI_", StringComparison.Ordinal))
            {
                bool isExplicitShopLuminaire =
                    lyrUp == "_AI_SHOP_DEVS" && bnUp == "AIENG_SHOP_DEV_LUMINAIRE";
                if (!isExplicitShopLuminaire) return true;
            }

            if (lyrUp == "E-LTG-SW" || lyrUp == "E-LTG-SW-BOX" || lyrUp == "E-LTG-WIRE" ||
                lyrUp == "E-PWR-SOCK" || lyrUp == "E-PWR-WIRE" || lyrUp == "E-PANEL" || lyrUp == "E-PWR-PANEL" ||
                lyrUp == "A-ROOMS" || lyrUp == "A-WALL" || lyrUp == "A-WALLS" ||
                lyrUp == "A-DOOR" || lyrUp == "A-DOORS" || lyrUp == "A-WIND" || lyrUp == "A-WINDOWS" ||
                lyrUp == "A-FURN" || lyrUp == "DEFPOINTS" ||
                lyrUp.Contains("-SW") || lyrUp.Contains("_SW") || lyrUp.Contains("SWITCH") ||
                lyrUp.Contains("SOCK") || lyrUp.Contains("RECEPT") || lyrUp.Contains("OUTLET") ||
                lyrUp.Contains("WIRE") || lyrUp.Contains("CABLE") || lyrUp.Contains("CONDUIT") ||
                lyrUp.Contains("TRAY") || lyrUp.Contains("DUCT") ||
                lyrUp.Contains("PANELBOARD") || lyrUp.Contains("DB_PANEL") || lyrUp.Contains("MDB") || lyrUp.Contains("SMDB"))
                return true;

            if (bnUp.StartsWith("AIENG_SHOP_DEV_", StringComparison.Ordinal))
                return bnUp != "AIENG_SHOP_DEV_LUMINAIRE";

            if (bnUp.StartsWith("AIENG_SHOP_", StringComparison.Ordinal) ||
                bnUp.StartsWith("AIENG_DYN_", StringComparison.Ordinal) ||
                bnUp.StartsWith("EL_SW", StringComparison.Ordinal) ||
                bnUp.StartsWith("EL_SOCK", StringComparison.Ordinal) ||
                bnUp.StartsWith("EL_DB", StringComparison.Ordinal) ||
                bnUp.StartsWith("SW_", StringComparison.Ordinal) ||
                bnUp.StartsWith("SOCK_", StringComparison.Ordinal) ||
                bnUp.StartsWith("DB_", StringComparison.Ordinal) ||
                bnUp.StartsWith("MDB", StringComparison.Ordinal) ||
                bnUp.StartsWith("SMDB", StringComparison.Ordinal))
                return true;

            if (bnUp.Contains("SWITCH") || bnUp.Contains("SOCKET") || bnUp.Contains("RECEPT") ||
                bnUp.Contains("OUTLET") || bnUp.Contains("DIMMER") ||
                bnUp.Contains("LAMP_BOX") || bnUp.Contains("SWITCH_BOX") ||
                bnUp.Contains("PULL_BOX") || bnUp.Contains("PULLBOX") ||
                bnUp.Contains("BACK_BOX") || bnUp.Contains("BACKBOX") ||
                bnUp.Contains("JUNCTION") || bnUp.Contains("CONDUIT") || bnUp.Contains("FLEX_WHIP") ||
                bnUp.Contains("DB_PANEL") || bnUp.Contains("PANELBOARD") || bnUp.Contains("PANEL_BOARD") ||
                bnUp.Contains("DISTRIBUTION") || bnUp.Contains("BREAKER") || bnUp.Contains("MCCB") ||
                bnUp.EndsWith("_BOX", StringComparison.Ordinal) ||
                bnUp.EndsWith("_SW", StringComparison.Ordinal))
                return true;

            return false;
        }

        private static void TryReadAttributeLuminaireWattsLumens(Transaction tr, BlockReference br, ref double wattOpt, ref double lumOpt)
        {
            if (tr == null || br == null || br.AttributeCollection == null) return;
            foreach (ObjectId attId in br.AttributeCollection)
            {
                if (attId.IsErased) continue;
                AttributeReference att = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                if (att == null || att.IsErased) continue;
                string tag = (att.Tag ?? "").Trim().ToUpperInvariant();
                string val = (att.TextString ?? "").Trim();
                if (string.IsNullOrEmpty(val)) continue;
                Match m = Regex.Match(val, @"(\d{1,6}(?:\.\d+)?)");
                if (!m.Success) continue;
                double num;
                if (!double.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out num) || num <= 0.0) continue;
                if (wattOpt <= 0.0 && (tag == "WATT" || tag == "WATTS" || tag == "W" || tag == "LOAD" || tag == "POWER"))
                    wattOpt = num;
                else if (lumOpt <= 0.0 && (tag == "LUMEN" || tag == "LUMENS" || tag == "FLUX" || tag == "LM"))
                    lumOpt = num;
            }
        }

        private static void CleanDialuxBackgroundDatabase(Database outDb)
        {
            if (outDb == null) return;
            using (Transaction tr = outDb.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(outDb.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                foreach (ObjectId id in ms)
                {
                    if (id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    string lyr = (ent.Layer ?? "").Trim().ToUpperInvariant();
                    bool remove = lyr.StartsWith("_AI_", StringComparison.Ordinal) ||
                                  lyr == "E-LTG-SW" || lyr == "E-LTG-SW-BOX" || lyr == "E-LTG-WIRE" ||
                                  lyr == "E-PWR-SOCK" || lyr == "E-PWR-WIRE" || lyr == "E-PANEL" || lyr == "E-PWR-PANEL" ||
                                  HasAnyXDataApp(ent, "AIENG_SHOP_ROUTE", "AIENG_SHOP_BOX", "AIENG_SHOP_FITTING", "AIENG_SHOP_TAG");
                    if (!remove && ent is BlockReference)
                    {
                        BlockReference br = (BlockReference)ent;
                        string bn = ResolveBlockName(tr, br);
                        if (IsNonLuminaireMepOrShopBlock(tr, br, bn, ent.Layer, null, false))
                            remove = true;
                    }
                    if (remove)
                    {
                        try
                        {
                            ent.UpgradeOpen();
                            ent.Erase(true);
                        }
                        catch (System.Exception ex) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:HasAnyXDataApp", ex); }
                    }
                }
                tr.Commit();
            }
        }

        private static Dictionary<string, object> ExportDialuxStf(Document doc, Dictionary<string, object> args)
        {
            if (args == null) args = new Dictionary<string, object>();
            Database db = doc.Database;
            string stfPath = GetStr(args, "file_path") ?? GetStr(args, "stf_path");
            bool browse = GetBool(args, "browse", false);
            bool interactiveDialog = GetBool(args, "interactive_dialog", false);
            bool previewMissingOnly = GetBool(args, "preview_missing_only", false);
            bool saveToProjectDb = GetBool(args, "save_to_project_db", true);
            string blockFilter = GetStr(args, "block_name");
            string fixLayerFilter = GetStr(args, "fixture_layer");
            string iesPath = GetStr(args, "ies_path") ?? GetStr(args, "ldt_path");
            string stdPref = GetStr(args, "standard") ?? "ECP";

            double? explicitRoomH = GetNullableDouble(args, "room_height_m");
            double? explicitMountH = GetNullableDouble(args, "mounting_height_m");
            double? explicitWorkplaneM = GetNullableDouble(args, "workplane_m");
            double defRoomH = Math.Max(1.8, explicitRoomH ?? 3.0);
            double defWorkplaneM = Math.Max(0.0, explicitWorkplaneM ?? 0.80);
            double defMountH = Math.Max(defWorkplaneM + 0.5, explicitMountH ?? defRoomH);
            double mf = Math.Max(0.4, Math.Min(1.0, GetDouble(args, "maintenance_factor", 0.80)));
            double reflCeil = GetDouble(args, "reflectance_ceiling", 0.70);
            double reflWall = GetDouble(args, "reflectance_walls", 0.50);
            double reflFloor = GetDouble(args, "reflectance_floor", 0.20);
            double defLumens = GetDouble(args, "fixture_lumens", 3600.0);
            double defWatts = GetDouble(args, "fixture_watts", 36.0);

            Dictionary<string, Dictionary<string, object>> savedRoomPrefs = GetSavedDialuxRoomPrefs(doc);

            double unitsPerM = 1000.0;
            List<RoomPolygonInfo> rooms = null;
            List<List<KeyValuePair<string, double[]>>> fixturesPerRoom = new List<List<KeyValuePair<string, double[]>>>();
            Dictionary<string, DialuxLuminaireReviewRow> lumDefs =
                new Dictionary<string, DialuxLuminaireReviewRow>(StringComparer.OrdinalIgnoreCase);
            int totalLumExported = 0;

            using (DocumentLock docLock = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, bool> layerHiddenFlags = BuildLayerHiddenMap(db, tr);
                double dwgSpan, medSpan;
                Extents3d? mExt;
                ComputeDrawingFixtureMetrics(db, tr, true, layerHiddenFlags, out dwgSpan, out medSpan, out mExt);
                double rawU = Convert.ToDouble(GetUnitsInfo(db)["units_per_m"], CultureInfo.InvariantCulture);
                bool scInf;
                string scWarn;
                unitsPerM = ResolveEffectiveUnitsPerMeter(db, rawU, dwgSpan, medSpan, out scInf, out scWarn);
                if (unitsPerM <= 1e-9) unitsPerM = 1000.0;

                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                rooms = ExtractClosedRoomsFromModelSpace(doc, db, ms, tr, layerHiddenFlags, unitsPerM, args);
                if (rooms.Count == 0)
                {
                    tr.Commit();
                    return Err("لم يتم العثور على غرف مغلقة (Closed Polylines) لتصديرها إلى DIALux .stf.");
                }
                for (int r = 0; r < rooms.Count; r++) fixturesPerRoom.Add(new List<KeyValuePair<string, double[]>>());

                foreach (ObjectId id in ms)
                {
                    if (id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased || IsAiAnnotationLayer(ent.Layer)) continue;
                    BlockReference br = ent as BlockReference;
                    if (br == null) continue;

                    string bn = ResolveBlockName(tr, br);
                    if (IsAnonymousBlockName(bn) || IsSystemBlockName(bn)) continue;

                    ProjectLegendSpecItem legSpec;
                    bool inLegendDb = TryGetProjectLegendSpec(doc, bn, out legSpec);

                    if (IsNonLuminaireMepOrShopBlock(tr, br, bn, ent.Layer, legSpec, inLegendDb))
                        continue;

                    if (!string.IsNullOrWhiteSpace(blockFilter))
                    {
                        if (!string.Equals(bn, blockFilter, StringComparison.OrdinalIgnoreCase) && !MatchesPatternOrSubstring(bn, blockFilter))
                            continue;
                    }
                    else if (!string.IsNullOrWhiteSpace(fixLayerFilter))
                    {
                        if (!MatchesPatternOrSubstring(ent.Layer ?? "", fixLayerFilter)) continue;
                    }
                    else
                    {
                        string lyrUp = (ent.Layer ?? "").ToUpperInvariant();
                        string bnUp = bn.ToUpperInvariant();
                        bool looksLighting = lyrUp.Contains("LTG") || lyrUp.Contains("LIGHT") || lyrUp.Contains("LUMIN") ||
                                             bnUp.Contains("LED") || bnUp.Contains("LIGHT") || bnUp.Contains("LAMP") ||
                                             bnUp.Contains("LUMIN") || bnUp.Contains("FIXT") || bnUp.Contains("DOWNLIGHT") ||
                                             bnUp.Contains("SPOT") || bnUp.Contains("BATTEN") ||
                                             bnUp.Contains("LED_PANEL") || bnUp.Contains("LIGHT_PANEL") || bnUp.Contains("FLAT_PANEL") ||
                                             (bnUp.Contains("PANEL") && (bnUp.Contains("60") || bnUp.Contains("120") || bnUp.Contains("30"))) ||
                                             (inLegendDb && string.Equals(legSpec.Category, "lighting", StringComparison.OrdinalIgnoreCase));
                        if (!looksLighting) continue;
                    }

                    Extents3d ex;
                    try { ex = br.GeometricExtents; }
                    catch { continue; }
                    if (!IsFiniteBounds(ex)) continue;
                    double xm = ((ex.MinPoint.X + ex.MaxPoint.X) * 0.5) / unitsPerM;
                    double ym = ((ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5) / unitsPerM;
                    double rotDeg = br.Rotation * 180.0 / Math.PI;

                    for (int r = 0; r < rooms.Count; r++)
                    {
                        if (IsPointInPolygon2D(rooms[r].VerticesM, xm, ym))
                        {
                            fixturesPerRoom[r].Add(new KeyValuePair<string, double[]>(bn, new double[] { xm, ym, defMountH, rotDeg }));
                            totalLumExported++;

                            DialuxLuminaireReviewRow lRow;
                            if (!lumDefs.TryGetValue(bn, out lRow))
                            {
                                PhotometricProfile presetProf = ResolveDialuxLuminaireDefaults(bn, defWatts, defLumens);
                                double w = presetProf.Watts;
                                double lm = presetProf.TotalLumens;
                                bool hasKnownPreset = Math.Abs(w - defWatts) > 0.1 ||
                                    bn.IndexOf("LED_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    bn.IndexOf("DOWNLIGHT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    bn.IndexOf("PANEL", StringComparison.OrdinalIgnoreCase) >= 0;
                                bool hasSpec = false;
                                if (!inLegendDb)
                                {
                                    double attrW = 0.0, attrLm = 0.0;
                                    TryReadAttributeLuminaireWattsLumens(tr, br, ref attrW, ref attrLm);
                                    if (attrW > 0.1)
                                    {
                                        w = attrW;
                                        lm = attrLm > 10.0 ? attrLm : Math.Round(attrW * 100.0, 0);
                                        presetProf.Watts = w;
                                        presetProf.TotalLumens = lm;
                                        hasKnownPreset = true;
                                    }
                                    else if (attrLm > 10.0)
                                    {
                                        lm = attrLm;
                                        presetProf.TotalLumens = lm;
                                        hasKnownPreset = true;
                                    }
                                }
                                if (inLegendDb && legSpec != null && ((legSpec.Watt.HasValue && legSpec.Watt.Value > 0.0) || (legSpec.Lumens.HasValue && legSpec.Lumens.Value > 10.0)))
                                {
                                    presetProf = BuildPhotometricProfileFromLegendSpec(legSpec, presetProf, null, null);
                                    w = presetProf.Watts;
                                    lm = presetProf.TotalLumens;
                                    hasSpec = true;
                                }
                                string effectiveIes = !string.IsNullOrWhiteSpace(iesPath)
                                    ? iesPath
                                    : (inLegendDb && legSpec != null && !string.IsNullOrWhiteSpace(legSpec.IesPath) ? legSpec.IesPath : "");
                                PhotometricProfile prof = !string.IsNullOrWhiteSpace(effectiveIes)
                                    ? ParsePhotometricFile(effectiveIes, lm, w, bn)
                                    : presetProf;
                                if (!string.IsNullOrWhiteSpace(effectiveIes) && prof != null)
                                {
                                    w = prof.Watts;
                                    lm = prof.TotalLumens;
                                    hasSpec = true;
                                }
                                bool verifiedForMissingGate = hasSpec || hasKnownPreset;
                                lRow = new DialuxLuminaireReviewRow
                                {
                                    BlockName = bn,
                                    Qty = 0,
                                    Watt = w,
                                    Lumens = lm,
                                    LengthM = prof != null && prof.LengthM > 0 ? prof.LengthM : presetProf.LengthM,
                                    WidthM = prof != null && prof.WidthM > 0 ? prof.WidthM : presetProf.WidthM,
                                    HeightM = prof != null && prof.HeightM > 0 ? prof.HeightM : presetProf.HeightM,
                                    MountingType = !string.IsNullOrWhiteSpace(presetProf.MountingType) ? presetProf.MountingType : "Recessed",
                                    IesPath = effectiveIes ?? "",
                                    Manufacturer = prof != null && !string.IsNullOrWhiteSpace(prof.Manufacturer) ? prof.Manufacturer : presetProf.Manufacturer,
                                    Photometry = prof,
                                    HasVerifiedLegendSpec = verifiedForMissingGate,
                                    SpecStatus = hasSpec ? "من جدول الليجند" : (hasKnownPreset ? "مستنتج بدقة من اسم الكشاف" : "ناقص في الليجند (عدّل W / IES)")
                                };
                                lumDefs[bn] = lRow;
                            }
                            lRow.Qty++;
                            break;
                        }
                    }
                }
                tr.Commit();
            }

            List<DialuxRoomReviewRow> roomRows = new List<DialuxRoomReviewRow>(rooms.Count);
            for (int r = 0; r < rooms.Count; r++)
            {
                RoomPolygonInfo rm = rooms[r];
                LightingStandardRule std = ResolveLightingStandard(rm.Name, stdPref, null);
                double rCeilH = defRoomH;
                double rMountH = defMountH;
                double rWorkH = defWorkplaneM;
                double rRefC = reflCeil, rRefW = reflWall, rRefF = reflFloor;
                bool confirmed = explicitRoomH.HasValue;

                Dictionary<string, object> savedP;
                if (savedRoomPrefs.TryGetValue(rm.Name, out savedP) && savedP != null)
                {
                    if (savedP.ContainsKey("ceiling_height_m")) { rCeilH = GetDouble(savedP, "ceiling_height_m", rCeilH); confirmed = true; }
                    if (savedP.ContainsKey("mounting_height_m")) rMountH = GetDouble(savedP, "mounting_height_m", rCeilH);
                    if (savedP.ContainsKey("workplane_m")) rWorkH = GetDouble(savedP, "workplane_m", rWorkH);
                    if (savedP.ContainsKey("refl_ceiling")) rRefC = GetDouble(savedP, "refl_ceiling", rRefC);
                    if (savedP.ContainsKey("refl_walls")) rRefW = GetDouble(savedP, "refl_walls", rRefW);
                    if (savedP.ContainsKey("refl_floor")) rRefF = GetDouble(savedP, "refl_floor", rRefF);
                }

                roomRows.Add(new DialuxRoomReviewRow
                {
                    Index = r + 1,
                    RoomName = rm.Name,
                    Handle = rm.Handle,
                    AreaM2 = Math.Round(rm.AreaM2, 2),
                    SpaceCategory = std.SpaceCategory,
                    TargetLux = std.TargetLux,
                    CeilingHeightM = rCeilH,
                    MountingHeightM = Math.Min(rCeilH, rMountH),
                    WorkplaneM = rWorkH,
                    ReflCeiling = rRefC,
                    ReflWalls = rRefW,
                    ReflFloor = rRefF,
                    FixtureCount = fixturesPerRoom[r].Count,
                    HeightConfirmed = confirmed,
                    StatusNote = confirmed ? "محفوظ / مؤكد" : "افتراضي - يحتاج مراجعة الارتفاع"
                });
            }

            // Apply programmatic overrides (room_overrides[] & luminaire_overrides[])
            List<object> roomOverrides = ExtractDictObjectList(args, "room_overrides");
            for (int oi = 0; oi < roomOverrides.Count; oi++)
            {
                Dictionary<string, object> ov = roomOverrides[oi] as Dictionary<string, object>;
                if (ov == null) continue;
                string targetRm = (GetStr(ov, "room_name") ?? GetStr(ov, "name") ?? "").Trim();
                for (int ri = 0; ri < roomRows.Count; ri++)
                {
                    if (!string.Equals(roomRows[ri].RoomName, targetRm, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(roomRows[ri].Handle, targetRm, StringComparison.OrdinalIgnoreCase))
                        continue;
                    double? ch = GetNullableDouble(ov, "ceiling_height_m");
                    double? mh = GetNullableDouble(ov, "mounting_height_m");
                    double? wp = GetNullableDouble(ov, "workplane_m");
                    double? lx = GetNullableDouble(ov, "target_lux");
                    string sp = GetStr(ov, "space_category");
                    if (ch.HasValue && ch.Value >= 1.8) roomRows[ri].CeilingHeightM = ch.Value;
                    if (mh.HasValue && mh.Value >= 1.5) roomRows[ri].MountingHeightM = Math.Min(roomRows[ri].CeilingHeightM, mh.Value);
                    else if (ch.HasValue) roomRows[ri].MountingHeightM = ch.Value;
                    if (wp.HasValue && wp.Value >= 0.0) roomRows[ri].WorkplaneM = wp.Value;
                    if (lx.HasValue && lx.Value > 10.0) roomRows[ri].TargetLux = lx.Value;
                    if (!string.IsNullOrWhiteSpace(sp)) roomRows[ri].SpaceCategory = sp.Trim();
                    roomRows[ri].HeightConfirmed = true;
                    roomRows[ri].StatusNote = "مؤكد بالتعديل";
                }
            }

            List<object> lumOverrides = ExtractDictObjectList(args, "luminaire_overrides");
            for (int oi = 0; oi < lumOverrides.Count; oi++)
            {
                Dictionary<string, object> ov = lumOverrides[oi] as Dictionary<string, object>;
                if (ov == null) continue;
                string bn = (GetStr(ov, "block_name") ?? GetStr(ov, "name") ?? "").Trim();
                DialuxLuminaireReviewRow lRow;
                if (!lumDefs.TryGetValue(bn, out lRow)) continue;
                double? wt = GetNullableDouble(ov, "watt");
                double? lm = GetNullableDouble(ov, "lumens");
                string mt = GetStr(ov, "mounting_type");
                string ies = GetStr(ov, "ies_path") ?? GetStr(ov, "ldt_path");
                if (wt.HasValue && wt.Value > 0.0) lRow.Watt = wt.Value;
                if (lm.HasValue && lm.Value > 0.0) lRow.Lumens = lm.Value;
                if (!string.IsNullOrWhiteSpace(mt)) lRow.MountingType = mt.Trim();
                if (!string.IsNullOrWhiteSpace(ies)) lRow.IesPath = ies.Trim();
                if (!string.IsNullOrEmpty(lRow.IesPath) && File.Exists(lRow.IesPath))
                    lRow.Photometry = ParsePhotometricFile(lRow.IesPath, lRow.Lumens, lRow.Watt, lRow.BlockName);
                lRow.HasVerifiedLegendSpec = lRow.Watt > 0.0;
                lRow.SpecStatus = "مؤكد يدوياً";
            }

            if (string.IsNullOrWhiteSpace(stfPath))
                stfPath = ExcelTableInterop.ResolveDefaultExportPath(doc, "dialux_project", ".stf");

            if (interactiveDialog && !previewMissingOnly)
            {
                List<DialuxLuminaireReviewRow> lumList = new List<DialuxLuminaireReviewRow>(lumDefs.Values);
                using (DialuxExportReviewForm dlg = new DialuxExportReviewForm(roomRows, lumList, stfPath, mf))
                {
                    if (dlg.ShowDialog() != DialogResult.OK)
                        return Err("تم إلغاء تصدير DIALux من نافذة المراجعة.");
                    stfPath = dlg.SelectedStfPath;
                    mf = dlg.SelectedMaintenanceFactor;
                    saveToProjectDb = dlg.SaveToProjectDb;
                }
            }

            List<string> missingRooms = new List<string>();
            List<object> roomSummaryDicts = new List<object>(roomRows.Count);
            for (int r = 0; r < roomRows.Count; r++)
            {
                DialuxRoomReviewRow rr = roomRows[r];
                if (!rr.HeightConfirmed) missingRooms.Add(rr.RoomName);
                roomSummaryDicts.Add(new Dictionary<string, object>
                {
                    { "room_name", rr.RoomName },
                    { "area_m2", rr.AreaM2 },
                    { "space_category", rr.SpaceCategory },
                    { "ceiling_height_m", rr.CeilingHeightM },
                    { "mounting_height_m", rr.MountingHeightM },
                    { "workplane_m", rr.WorkplaneM },
                    { "target_lux", rr.TargetLux },
                    { "fixture_count", rr.FixtureCount },
                    { "height_confirmed", rr.HeightConfirmed },
                    { "status", rr.StatusNote }
                });
            }

            List<string> missingLumBlocks = new List<string>();
            List<object> lumSummaryDicts = new List<object>(lumDefs.Count);
            foreach (DialuxLuminaireReviewRow lr in lumDefs.Values)
            {
                if (lr.MissingSpec) missingLumBlocks.Add(lr.BlockName);
                lumSummaryDicts.Add(new Dictionary<string, object>
                {
                    { "block_name", lr.BlockName },
                    { "qty", lr.Qty },
                    { "watt", lr.Watt },
                    { "lumens", lr.Lumens },
                    { "mounting_type", lr.MountingType },
                    { "ies_path", lr.IesPath },
                    { "has_verified_legend_spec", lr.HasVerifiedLegendSpec },
                    { "status", lr.SpecStatus }
                });
            }

            Dictionary<string, object> missingSummary = new Dictionary<string, object>
            {
                { "rooms_with_default_height", missingRooms },
                { "luminaires_missing_legend_spec", missingLumBlocks },
                { "missing_count", missingRooms.Count + missingLumBlocks.Count }
            };

            if (previewMissingOnly)
            {
                return Ok(new Dictionary<string, object>
                {
                    { "preview_only", true },
                    { "rooms_count", roomRows.Count },
                    { "luminaires_count", totalLumExported },
                    { "missing_count", missingRooms.Count + missingLumBlocks.Count },
                    { "missing_parameters_summary", missingSummary },
                    { "rooms_summary", roomSummaryDicts },
                    { "luminaires_summary", lumSummaryDicts },
                    { "suggested_defaults", new Dictionary<string, object> {
                        { "ceiling_height_m", defRoomH }, { "mounting_height_m", defMountH },
                        { "workplane_m", defWorkplaneM }, { "maintenance_factor", mf },
                        { "reflectances", new[] { reflCeil, reflWall, reflFloor } }
                    } },
                    { "message", string.Format(
                        CultureInfo.InvariantCulture,
                        "معاينة DIALux: {0} غرفة و{1} كشاف ({2} نوع). ارتفاعات غرف افتراضية: [{3}] | كشافات بدون مواصفة Legend مؤكدة: [{4}]. عدّل القيم عبر room_overrides/luminaire_overrides أو النافذة التفاعلية ثم صدّر.",
                        roomRows.Count, totalLumExported, lumDefs.Count,
                        missingRooms.Count > 0 ? string.Join("، ", missingRooms.ToArray()) : "لا يوجد",
                        missingLumBlocks.Count > 0 ? string.Join("، ", missingLumBlocks.ToArray()) : "لا يوجد") }
                });
            }

            if (browse && !interactiveDialog)
            {
                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Title = "حفظ ملف DIALux STF";
                    dlg.Filter = "DIALux Interface File (*.stf)|*.stf";
                    dlg.DefaultExt = "stf";
                    dlg.FileName = Path.GetFileName(stfPath);
                    if (dlg.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.FileName))
                        return Err("تم إلغاء حفظ ملف .stf.");
                    stfPath = dlg.FileName;
                }
            }

            // Persist confirmed room heights & luminaire Watt/VA specs back to project DB
            if (saveToProjectDb)
            {
                Dictionary<string, Dictionary<string, object>> toSaveRooms =
                    new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                for (int r = 0; r < roomRows.Count; r++)
                {
                    DialuxRoomReviewRow rr = roomRows[r];
                    if (!rr.HeightConfirmed) continue;
                    toSaveRooms[rr.RoomName] = new Dictionary<string, object>
                    {
                        { "ceiling_height_m", rr.CeilingHeightM },
                        { "mounting_height_m", rr.MountingHeightM },
                        { "workplane_m", rr.WorkplaneM },
                        { "space_category", rr.SpaceCategory },
                        { "refl_ceiling", rr.ReflCeiling },
                        { "refl_walls", rr.ReflWalls },
                        { "refl_floor", rr.ReflFloor }
                    };
                }
                if (toSaveRooms.Count > 0) SaveDialuxRoomPrefs(doc, toSaveRooms);

                List<object> verifiedLumItems = new List<object>();
                foreach (DialuxLuminaireReviewRow lr in lumDefs.Values)
                {
                    if (!lr.HasVerifiedLegendSpec || lr.Watt <= 0.0) continue;
                    verifiedLumItems.Add(new Dictionary<string, object>
                    {
                        { "block_name", lr.BlockName },
                        { "watt", lr.Watt },
                        { "va", Math.Round(lr.Watt / 0.90, 2) },
                        { "power_factor", 0.90 },
                        { "category", "lighting" },
                        { "source", "dialux_review" }
                    });
                }
                if (verifiedLumItems.Count > 0)
                {
                    ExecuteTool(doc, "manage_project_legend_db", new Dictionary<string, object>
                    {
                        { "action", "set_items" },
                        { "items", verifiedLumItems }
                    });
                }
            }

            // Sync each room's fixture mounting height into export coordinates
            for (int r = 0; r < rooms.Count && r < roomRows.Count; r++)
            {
                double mh = roomRows[r].MountingHeightM;
                List<KeyValuePair<string, double[]>> rLums = fixturesPerRoom[r];
                for (int k = 0; k < rLums.Count; k++) rLums[k].Value[2] = mh;
            }

            string projName = Path.GetFileNameWithoutExtension(doc.Name ?? "AutoCAD_Lighting");
            string fullStfTarget = Path.GetFullPath(stfPath);
            bool pathHasNonAscii = false;
            for (int ci = 0; ci < fullStfTarget.Length; ci++)
            {
                if (fullStfTarget[ci] > 126) { pathHasNonAscii = true; break; }
            }
            string requestedOriginalPath = fullStfTarget;
            if (pathHasNonAscii)
            {
                // DIALux evo's Dialux.ImportStf.dll rejects ANY path containing Arabic/non-ASCII folder or file names!
                string safeStem = Regex.Replace(Path.GetFileNameWithoutExtension(fullStfTarget) ?? "dialux_project", @"[^A-Za-z0-9_\-]+", "_").Trim('_');
                if (string.IsNullOrEmpty(safeStem)) safeStem = "dialux_project_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string rootDir = Path.GetPathRoot(fullStfTarget) ?? "C:\\";
                bool rootAscii = true;
                for (int ri = 0; ri < rootDir.Length; ri++) if (rootDir[ri] > 126) { rootAscii = false; break; }
                string safeDir = rootAscii ? Path.Combine(rootDir, "DIALux_Export") : Path.Combine(Path.GetTempPath(), "DIALux_Export");
                fullStfTarget = Path.Combine(safeDir, safeStem + ".stf");
                stfPath = fullStfTarget;
            }
            string stfDir = Path.GetDirectoryName(fullStfTarget);
            string stfStem = Path.GetFileNameWithoutExtension(fullStfTarget);
            List<string> generatedIesFiles = new List<string>();
            foreach (DialuxLuminaireReviewRow lr in lumDefs.Values)
            {
                if (string.IsNullOrWhiteSpace(lr.IesPath) || !File.Exists(lr.IesPath))
                {
                    string safeCat = Regex.Replace(lr.BlockName ?? "Luminaire", @"[^A-Za-z0-9_\-]+", "_").Trim('_');
                    if (string.IsNullOrEmpty(safeCat)) safeCat = "Luminaire";
                    string iesDest = string.IsNullOrEmpty(stfDir) ? (stfStem + "_" + safeCat + ".ies") : Path.Combine(stfDir, stfStem + "_" + safeCat + ".ies");
                    string writtenIes = WriteSyntheticLm63IesFile(iesDest, lr);
                    if (!string.IsNullOrEmpty(writtenIes))
                    {
                        lr.IesPath = writtenIes;
                        generatedIesFiles.Add(writtenIes);
                    }
                }
                else
                {
                    generatedIesFiles.Add(lr.IesPath);
                }
            }

            string writtenStf = WriteDialuxStfFile(stfPath, projName, rooms, fixturesPerRoom, lumDefs, roomRows, mf);

            Dictionary<string, object> result = new Dictionary<string, object>
            {
                { "stf_path", writtenStf },
                { "ies_files", generatedIesFiles },
                { "rooms_exported", rooms.Count },
                { "luminaires_exported", totalLumExported },
                { "luminaire_types_exported", lumDefs.Count },
                { "units_converted_from", db.Insunits.ToString() },
                { "effective_units_per_m", unitsPerM },
                { "missing_parameters_summary", missingSummary },
                { "rooms_summary", roomSummaryDicts },
                { "luminaires_summary", lumSummaryDicts },
                { "how_to_import_in_dialux", "DIALux evo 14.1: If a blank 'Site 1' is already open, close it first (File -> Close project) or open a fresh Start Screen, then click File -> Import -> STF file... and choose '" + writtenStf + "' (or click Construction -> DWG and import the .ies files under Light -> Luminaires), then click Calculation -> Start Calculation." }
            };

            if (GetBool(args, "export_clean_dwg", true))
            {
                string dwgCopy = Path.ChangeExtension(writtenStf, ".dwg");
                using (DocumentLock dl = doc.LockDocument())
                using (Database outDb = db.Wblock())
                {
                    CleanDialuxBackgroundDatabase(outDb);
                    outDb.SaveAs(dwgCopy, DwgVersion.Current);
                }
                result["dwg_background_path"] = dwgCopy;
            }
            return Ok(result);
        }

        private sealed class DialuxMeasuredRoomResult
        {
            public string RoomName = "";
            public double MeasuredLux;
            public double MeasuredU0;
        }

        private static double ParseDialuxNumber(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return -1.0;
            string s = Regex.Replace(raw.Trim(), @"(?i)(lux|lx|w/m2|w|%|m2|m²)", "").Trim();
            if (s.IndexOf(',') >= 0 && s.IndexOf('.') < 0)
            {
                // European decimal comma (e.g. "81,9")
                if (Regex.IsMatch(s, @"^-?\d+,\d+$")) s = s.Replace(',', '.');
            }
            s = s.Replace(",", "");
            double val;
            return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out val) ? val : -1.0;
        }

        private static List<string> SplitDelimitedRow(string line, char delim)
        {
            List<string> cols = new List<string>();
            if (line == null) return cols;
            StringBuilder cur = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else inQuotes = !inQuotes;
                }
                else if (ch == delim && !inQuotes)
                {
                    cols.Add(cur.ToString().Trim());
                    cur.Clear();
                }
                else
                {
                    cur.Append(ch);
                }
            }
            cols.Add(cur.ToString().Trim());
            return cols;
        }

        private static string NormalizeDialuxRoomCompareKey(string raw)
        {
            string s = SanitizeStfRoomName(raw ?? "", "").ToLowerInvariant();
            s = Regex.Replace(s, @"\d+(?:\.\d+)?\s*x\s*\d+(?:\.\d+)?\s*m\b", " ");
            s = Regex.Replace(s, @"\(\s*\d+(?:\.\d+)?\s*m2\s*\)", " ");
            s = Regex.Replace(s, @"\bm2\b", " ");
            s = Regex.Replace(s, @"[^a-z0-9]+", " ").Trim();
            return s;
        }

        private static bool DialuxReportMatchesCadRoom(string reportName, RoomPolygonInfo cadRoom)
        {
            if (string.IsNullOrWhiteSpace(reportName) || cadRoom == null) return false;
            if (string.Equals(reportName.Trim(), (cadRoom.Name ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
            string rKey = NormalizeDialuxRoomCompareKey(reportName);
            string cKey = NormalizeDialuxRoomCompareKey(cadRoom.Name);
            if (!string.IsNullOrEmpty(rKey) && !string.IsNullOrEmpty(cKey))
            {
                if (string.Equals(rKey, cKey, StringComparison.OrdinalIgnoreCase)) return true;
                if (rKey.Contains(cKey) || cKey.Contains(rKey)) return true;
            }
            string rawR = NormalizeRoomMatchText(reportName);
            string rawC = NormalizeRoomMatchText(cadRoom.Name);
            return !string.IsNullOrEmpty(rawR) && !string.IsNullOrEmpty(rawC) &&
                   (rawR.Contains(rawC) || rawC.Contains(rawR));
        }

        private static byte[] ReadStreamBounded(Stream src, int maxBytes)
        {
            if (src == null) return new byte[0];
            byte[] buf = new byte[8192];
            int n;
            if (maxBytes <= 0)
            {
                while ((n = src.Read(buf, 0, buf.Length)) > 0) { }
                return new byte[0];
            }
            using (MemoryStream ms = new MemoryStream())
            {
                int total = 0;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    if (total < maxBytes)
                    {
                        int take = Math.Min(n, maxBytes - total);
                        ms.Write(buf, 0, take);
                        total += take;
                    }
                }
                return ms.ToArray();
            }
        }

        private static int ParseHexNibble(char ch)
        {
            if (ch >= '0' && ch <= '9') return ch - '0';
            if (ch >= 'a' && ch <= 'f') return 10 + (ch - 'a');
            if (ch >= 'A' && ch <= 'F') return 10 + (ch - 'A');
            return -1;
        }

        private static string DecodePdfHexString(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return "";
            List<int> nibbles = new List<int>(hex.Length);
            for (int i = 0; i < hex.Length; i++)
            {
                int v = ParseHexNibble(hex[i]);
                if (v >= 0) nibbles.Add(v);
            }
            if (nibbles.Count == 0) return "";
            if ((nibbles.Count % 2) != 0) nibbles.Add(0);
            byte[] bytes = new byte[nibbles.Count / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)((nibbles[i * 2] << 4) | nibbles[i * 2 + 1]);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            return Encoding.GetEncoding(28591).GetString(bytes);
        }

        private static string ExtractPdfTextManaged(string pdfPath)
        {
            if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath)) return "";
            const long MaxPdfFileBytes = 32L * 1024L * 1024L;
            const int MaxInflatedStreamBytes = 8 * 1024 * 1024;
            try
            {
                if (new FileInfo(pdfPath).Length > MaxPdfFileBytes) return "";
            }
            catch { return ""; }

            byte[] bytes = File.ReadAllBytes(pdfPath);
            string latin1 = Encoding.GetEncoding(28591).GetString(bytes);
            StringBuilder outText = new StringBuilder();
            Regex rxStream = new Regex(@"stream\r?\n(.*?)\r?\nendstream", RegexOptions.Singleline);
            Regex rxTj = new Regex(@"\(([^\(\)\\]*(?:\\.[^\(\)\\]*)*)\)\s*Tj|<([0-9A-Fa-f\s]+)>\s*Tj|\[(.*?)\]\s*TJ", RegexOptions.Singleline);
            Regex rxPart = new Regex(@"\(([^\(\)\\]*(?:\\.[^\(\)\\]*)*)\)|<([0-9A-Fa-f\s]+)>", RegexOptions.Singleline);

            MatchCollection streams = rxStream.Matches(latin1);
            for (int si = 0; si < streams.Count; si++)
            {
                string body = streams[si].Groups[1].Value;
                string decoded = body;
                try
                {
                    byte[] rawChunk = Encoding.GetEncoding(28591).GetBytes(body);
                    // Skip 2-byte zlib header if FlateDecode (0x78 ...)
                    if (rawChunk.Length > 6 && rawChunk[0] == 0x78)
                    {
                        using (MemoryStream msIn = new MemoryStream(rawChunk, 2, rawChunk.Length - 2))
                        using (System.IO.Compression.DeflateStream ds = new System.IO.Compression.DeflateStream(msIn, System.IO.Compression.CompressionMode.Decompress))
                        {
                            byte[] inflated = ReadStreamBounded(ds, MaxInflatedStreamBytes);
                            decoded = Encoding.GetEncoding(28591).GetString(inflated);
                        }
                    }
                }
                catch (System.Exception __swallowed9) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3028", __swallowed9); }

                MatchCollection tjs = rxTj.Matches(decoded);
                for (int ti = 0; ti < tjs.Count; ti++)
                {
                    if (tjs[ti].Groups[1].Success)
                    {
                        outText.AppendLine(tjs[ti].Groups[1].Value.Replace("\\(", "(").Replace("\\)", ")").Replace("\\\\", "\\"));
                    }
                    else if (tjs[ti].Groups[2].Success)
                    {
                        string hexDecoded = DecodePdfHexString(tjs[ti].Groups[2].Value);
                        if (!string.IsNullOrEmpty(hexDecoded)) outText.AppendLine(hexDecoded);
                    }
                    else if (tjs[ti].Groups[3].Success)
                    {
                        StringBuilder line = new StringBuilder();
                        MatchCollection parts = rxPart.Matches(tjs[ti].Groups[3].Value);
                        for (int pi = 0; pi < parts.Count; pi++)
                        {
                            if (parts[pi].Groups[1].Success)
                                line.Append(parts[pi].Groups[1].Value.Replace("\\(", "(").Replace("\\)", ")").Replace("\\\\", "\\"));
                            else if (parts[pi].Groups[2].Success)
                                line.Append(DecodePdfHexString(parts[pi].Groups[2].Value));
                        }
                        if (line.Length > 0) outText.AppendLine(line.ToString());
                    }
                }
            }
            return outText.ToString();
        }

        private static string ExtractPdfTextFromFile(string pdfPath)
        {
            if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath)) return "";
            const long MaxPdfFileBytes = 32L * 1024L * 1024L;
            const int MaxPythonOutBytes = 8 * 1024 * 1024;
            try
            {
                if (new FileInfo(pdfPath).Length > MaxPdfFileBytes) return "";
            }
            catch { return ""; }

            // Try Python pdfplumber / pypdf / PyPDF2 / PyMuPDF (fitz) first (supports CID ToUnicode tables exported by DIALux evo PDF reports)
            try
            {
                string pyCode =
                    "import os,sys\n" +
                    "p=os.environ['AIENG_PDF_PATH']\n" +
                    "txt=''\n" +
                    "def _try():\n" +
                    " global txt\n" +
                    " try:\n" +
                    "  import pdfplumber\n" +
                    "  with pdfplumber.open(p) as pdf:\n" +
                    "   txt='\\n'.join([(pg.extract_text() or '') for pg in pdf.pages])\n" +
                    "  return True\n" +
                    " except Exception:\n" +
                    "  pass\n" +
                    " for mod in ('pypdf','PyPDF2'):\n" +
                    "  try:\n" +
                    "   m=__import__(mod)\n" +
                    "   r=m.PdfReader(p)\n" +
                    "   txt='\\n'.join([(pg.extract_text() or '') for pg in r.pages])\n" +
                    "   return True\n" +
                    "  except Exception:\n" +
                    "   pass\n" +
                    " try:\n" +
                    "  import fitz\n" +
                    "  with fitz.open(p) as doc:\n" +
                    "   txt='\\n'.join([(pg.get_text() or '') for pg in doc])\n" +
                    "  return True\n" +
                    " except Exception:\n" +
                    "  pass\n" +
                    " return False\n" +
                    "if _try() and txt:\n" +
                    " sys.stdout.buffer.write(txt.encode('utf-8'))\n" +
                    "else:\n" +
                    " sys.exit(1)\n";

                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = "-c \"" + pyCode + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables["AIENG_PDF_PATH"] = pdfPath;
                using (System.Diagnostics.Process proc = System.Diagnostics.Process.Start(psi))
                {
                    if (proc != null)
                    {
                        byte[] outBytes = null;
                        System.Threading.Thread tOut = new System.Threading.Thread(delegate()
                        {
                            try { outBytes = ReadStreamBounded(proc.StandardOutput.BaseStream, MaxPythonOutBytes); }
                            catch (System.Exception __swallowed10) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3126", __swallowed10); }
                        });
                        tOut.IsBackground = true;
                        System.Threading.Thread tErr = new System.Threading.Thread(delegate()
                        {
                            try { ReadStreamBounded(proc.StandardError.BaseStream, 0); }
                            catch (System.Exception __swallowed11) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3132", __swallowed11); }
                        });
                        tErr.IsBackground = true;
                        tOut.Start();
                        tErr.Start();

                        bool exited = proc.WaitForExit(15000);
                        if (!exited)
                        {
                            try { proc.Kill(); } catch (System.Exception __swallowed12) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3141", __swallowed12); }
                            try { proc.WaitForExit(2000); } catch (System.Exception __swallowed13) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3142", __swallowed13); }
                            try { tOut.Join(1000); } catch (System.Exception __swallowed14) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3143", __swallowed14); }
                            try { tErr.Join(1000); } catch (System.Exception __swallowed15) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3144", __swallowed15); }
                        }
                        else
                        {
                            try { tOut.Join(2000); } catch (System.Exception __swallowed16) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3148", __swallowed16); }
                            try { tErr.Join(1000); } catch (System.Exception __swallowed17) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3149", __swallowed17); }
                            if (proc.ExitCode == 0 && outBytes != null && outBytes.Length > 0)
                            {
                                string pyTxt = Encoding.UTF8.GetString(outBytes);
                                if (!string.IsNullOrWhiteSpace(pyTxt)) return pyTxt;
                            }
                        }
                    }
                }
            }
            catch (System.Exception __swallowed18) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3159", __swallowed18); }

            return ExtractPdfTextManaged(pdfPath);
        }

        private static void ParseDialuxFreeformPdfText(
            string pdfText,
            List<RoomPolygonInfo> knownRooms,
            List<DialuxMeasuredRoomResult> outResults)
        {
            if (string.IsNullOrWhiteSpace(pdfText)) return;
            string[] lines = pdfText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            HashSet<string> seenRoomKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Regex rxLux = new Regex(@"(?:eav|em|e_m|avg|average)?\s*[:=]?\s*(\d{1,4}(?:[.,]\d{1,2})?)\s*(?:lx|lux)\b", RegexOptions.IgnoreCase);
            Regex rxEavNoUnit = new Regex(@"(?:\beav\b|\bem\b|\baverage\b)\s*[:=]?\s*(\d{1,4}(?:[.,]\d{1,2})?)", RegexOptions.IgnoreCase);
            Regex rxU0 = new Regex(@"(?:u0|uo|g1|uniformity)?\s*[:=]?\s*(0[.,]\d{1,3}|1[.,]00?)\b", RegexOptions.IgnoreCase);

            for (int i = 0; i < lines.Length; i++)
            {
                string ln = (lines[i] ?? "").Trim();
                if (ln.Length < 3) continue;

                RoomPolygonInfo matchedRm = null;
                if (knownRooms != null)
                {
                    for (int ri = 0; ri < knownRooms.Count; ri++)
                    {
                        if (DialuxReportMatchesCadRoom(ln, knownRooms[ri]))
                        {
                            matchedRm = knownRooms[ri];
                            break;
                        }
                    }
                }
                if (matchedRm == null) continue;
                string dedupKey = matchedRm.Handle;
                if (seenRoomKeys.Contains(dedupKey)) continue;

                // Search current line and up to next 4 lines (stopping if another room header starts) for Lux & U0
                double foundLux = -1.0;
                double foundU0 = -1.0;
                for (int j = i; j < Math.Min(lines.Length, i + 5); j++)
                {
                    string sub = (lines[j] ?? "").Trim();
                    if (string.IsNullOrEmpty(sub)) continue;
                    if (j > i && knownRooms != null)
                    {
                        bool hitOtherRoom = false;
                        for (int ri = 0; ri < knownRooms.Count; ri++)
                        {
                            if (!string.Equals(knownRooms[ri].Handle, matchedRm.Handle, StringComparison.OrdinalIgnoreCase) &&
                                DialuxReportMatchesCadRoom(sub, knownRooms[ri]))
                            {
                                hitOtherRoom = true;
                                break;
                            }
                        }
                        if (hitOtherRoom) break;
                    }
                    // Skip lines that only state target/code threshold without actual reading
                    string subLow = sub.ToLowerInvariant();
                    if (subLow.Contains("target") && !subLow.Contains("working plane") && !subLow.Contains("eav"))
                        continue;

                    if (foundLux < 0)
                    {
                        Match ml = rxLux.Match(sub);
                        if (ml.Success) foundLux = ParseDialuxNumber(ml.Groups[1].Value);
                        else
                        {
                            Match me = rxEavNoUnit.Match(sub);
                            if (me.Success) foundLux = ParseDialuxNumber(me.Groups[1].Value);
                        }
                    }
                    if (foundU0 < 0 && foundLux >= 0)
                    {
                        MatchCollection ums = rxU0.Matches(sub);
                        for (int ui = 0; ui < ums.Count; ui++)
                        {
                            double uVal = ParseDialuxNumber(ums[ui].Groups[1].Value);
                            if (uVal > 0.05 && uVal <= 1.0 && Math.Abs(uVal - foundLux) > 0.05)
                            {
                                foundU0 = uVal;
                                break;
                            }
                        }
                    }
                    if (foundLux >= 0 && foundU0 >= 0) break;
                }

                if (foundLux >= 0.0)
                {
                    seenRoomKeys.Add(dedupKey);
                    outResults.Add(new DialuxMeasuredRoomResult
                    {
                        RoomName = ln,
                        MeasuredLux = foundLux,
                        MeasuredU0 = foundU0
                    });
                }
            }
        }

        private static List<DialuxMeasuredRoomResult> ParseDialuxReportFile(string path, List<RoomPolygonInfo> knownRooms, out string detectedFormat)
        {
            detectedFormat = "none";
            List<DialuxMeasuredRoomResult> list = new List<DialuxMeasuredRoomResult>();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return list;
            const long MaxReportFileBytes = 32L * 1024L * 1024L;
            try
            {
                if (new FileInfo(path).Length > MaxReportFileBytes) return list;
            }
            catch { return list; }

            string ext = (Path.GetExtension(path) ?? "").Trim().ToLowerInvariant();
            if (ext == ".pdf")
            {
                detectedFormat = "pdf";
                string pdfTxt = ExtractPdfTextFromFile(path);
                ParseDialuxFreeformPdfText(pdfTxt, knownRooms, list);
                return list;
            }

            string rawText = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(rawText)) return list;

            if (ext == ".xml" || rawText.TrimStart().StartsWith("<", StringComparison.Ordinal))
            {
                detectedFormat = "xml";
                System.Xml.XmlDocument xmlDoc = new System.Xml.XmlDocument();
                xmlDoc.XmlResolver = null;
                System.Xml.XmlReaderSettings xSettings = new System.Xml.XmlReaderSettings();
                xSettings.DtdProcessing = System.Xml.DtdProcessing.Prohibit;
                xSettings.XmlResolver = null;
                xSettings.MaxCharactersFromEntities = 1024;
                xSettings.MaxCharactersInDocument = 16 * 1024 * 1024;
                try
                {
                    using (StringReader sr = new StringReader(rawText))
                    using (System.Xml.XmlReader xr = System.Xml.XmlReader.Create(sr, xSettings))
                    {
                        xmlDoc.Load(xr);
                    }
                }
                catch (System.Xml.XmlException)
                {
                    return list;
                }
                System.Xml.XmlNodeList nodes = xmlDoc.SelectNodes("//*");
                if (nodes != null)
                {
                    foreach (System.Xml.XmlNode node in nodes)
                    {
                        string localName = (node.LocalName ?? node.Name ?? "").ToLowerInvariant();
                        if (!localName.Contains("room") && !localName.Contains("space") && !localName.Contains("result") && !localName.Contains("row") && !localName.Contains("plane"))
                            continue;

                        string rmName = "";
                        double lux = -1.0;
                        double u0 = -1.0;

                        if (node.Attributes != null)
                        {
                            foreach (System.Xml.XmlAttribute attr in node.Attributes)
                            {
                                string an = (attr.Name ?? "").ToLowerInvariant();
                                if (string.IsNullOrEmpty(rmName) && (an == "name" || an.Contains("room") || an.Contains("space")))
                                    rmName = attr.Value;
                                else if (lux < 0 && (an == "eav" || an == "em" || an == "e_m" || an.Contains("avg") || an.Contains("lux") || an.Contains("illum")))
                                    lux = ParseDialuxNumber(attr.Value);
                                else if (u0 < 0 && (an == "u0" || an == "uo" || an == "g1" || an.Contains("unif")))
                                    u0 = ParseDialuxNumber(attr.Value);
                            }
                        }
                        foreach (System.Xml.XmlNode ch in node.ChildNodes)
                        {
                            if (ch.NodeType != System.Xml.XmlNodeType.Element) continue;
                            string cn = (ch.LocalName ?? ch.Name ?? "").ToLowerInvariant();
                            string cv = (ch.InnerText ?? "").Trim();
                            if (string.IsNullOrEmpty(rmName) && (cn == "name" || cn.Contains("room") || cn.Contains("space")))
                                rmName = cv;
                            else if (lux < 0 && (cn == "eav" || cn == "em" || cn == "e_m" || cn.Contains("avg") || cn.Contains("lux") || cn.Contains("illum")))
                                lux = ParseDialuxNumber(cv);
                            else if (u0 < 0 && (cn == "u0" || cn == "uo" || cn == "g1" || cn.Contains("unif")))
                                u0 = ParseDialuxNumber(cv);
                        }
                        if (!string.IsNullOrWhiteSpace(rmName) && lux >= 0.0)
                            list.Add(new DialuxMeasuredRoomResult { RoomName = rmName.Trim(), MeasuredLux = lux, MeasuredU0 = u0 });
                    }
                }
                return list;
            }

            // Delimited CSV / TSV / Semicolon DIALux table
            detectedFormat = "csv";
            string[] lines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            char delim = ',';
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (string.IsNullOrEmpty(ln)) continue;
                int semi = ln.Split(';').Length - 1;
                int tab = ln.Split('\t').Length - 1;
                int comma = ln.Split(',').Length - 1;
                if (semi > comma && semi >= tab) delim = ';';
                else if (tab > comma && tab >= semi) delim = '\t';
                break;
            }

            int roomCol = -1, luxCol = -1, u0Col = -1;
            int dataStartRow = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (string.IsNullOrEmpty(ln)) continue;
                List<string> cols = SplitDelimitedRow(ln, delim);
                if (cols.Count < 2) continue;

                int rC = -1, lC = -1, uC = -1;
                for (int c = 0; c < cols.Count; c++)
                {
                    string h = cols[c].ToLowerInvariant();
                    if (rC < 0 && (h.Contains("room") || h.Contains("space") || h.Contains("zone") || h == "name" || h.Contains("غرف") || h.Contains("فراغ")))
                        rC = c;
                    else if (lC < 0 && (h.Contains("eav") || h.Contains("e_m") || h == "em" || h.Contains("avg") || h.Contains("illum") || h.Contains("lux") || h.Contains("متوسط") || h.Contains("إنارة") || h.Contains("انارة")))
                        lC = c;
                    else if (uC < 0 && (h == "u0" || h == "uo" || h == "g1" || h.Contains("unif") || h.Contains("تجانس")))
                        uC = c;
                }
                if (rC >= 0 && lC >= 0)
                {
                    roomCol = rC; luxCol = lC; u0Col = uC;
                    dataStartRow = i + 1;
                    break;
                }
            }

            if (roomCol < 0 || luxCol < 0)
            {
                roomCol = 0; luxCol = 1; u0Col = 2;
                dataStartRow = 0;
            }

            for (int i = dataStartRow; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (string.IsNullOrEmpty(ln)) continue;
                List<string> cols = SplitDelimitedRow(ln, delim);
                if (roomCol >= cols.Count || luxCol >= cols.Count) continue;
                string rName = cols[roomCol].Trim();
                double mLux = ParseDialuxNumber(cols[luxCol]);
                double mU0 = (u0Col >= 0 && u0Col < cols.Count) ? ParseDialuxNumber(cols[u0Col]) : -1.0;
                if (!string.IsNullOrWhiteSpace(rName) && mLux >= 0.0)
                    list.Add(new DialuxMeasuredRoomResult { RoomName = rName, MeasuredLux = mLux, MeasuredU0 = mU0 });
            }
            return list;
        }

        private static void ResolveSymmetricGridForCount(int reqCount, double aspect, out int nx, out int ny)
        {
            int c = Math.Max(1, reqCount);
            double safeAsp = Math.Max(0.25, Math.Min(4.0, aspect));
            if (c == 4 && safeAsp >= 0.55 && safeAsp <= 1.85)
            {
                nx = 2;
                ny = 2;
                return;
            }
            int bestNx = c, bestNy = 1;
            double bestDiff = double.MaxValue;
            for (int d = 1; d <= c; d++)
            {
                if (c % d != 0) continue;
                int other = c / d;
                double diff = Math.Abs(((double)d / other) - safeAsp);
                if (diff < bestDiff) { bestDiff = diff; bestNx = d; bestNy = other; }
            }
            nx = bestNx;
            ny = bestNy;
        }

        private sealed class PendingDialuxRebalance
        {
            public RoomPolygonInfo Room;
            public DialuxMeasuredRoomResult Measured;
            public LightingStandardRule Rule;
            public int OldCount;
            public string CurBlock;
            public PhotometricProfile BlockDefaults;
            public int FinalCount;
            public int Nx;
            public int Ny;
            public double EstCalibratedLm;
        }

        private static Dictionary<string, object> RebalanceLightingFromDialux(Document doc, Dictionary<string, object> args)
        {
            if (args == null) args = new Dictionary<string, object>();
            Database db = doc.Database;
            string reportPath = GetStr(args, "report_path") ?? GetStr(args, "file_path");
            string standard = (GetStr(args, "standard") ?? "ECP").Trim().ToUpperInvariant();
            bool browse = GetBool(args, "browse", false);
            bool reExportStf = GetBool(args, "re_export_stf", true);
            bool trimOverlit = GetBool(args, "trim_overlit", false);
            double? overrideMinU0 = GetNullableDouble(args, "min_uniformity_u0");
            bool zoom = GetBool(args, "zoom", true);

            List<RoomPolygonInfo> rooms = null;
            Dictionary<string, int> curCountByRoom = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> curBlockByRoom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            double unitsPerM = 1.0;

            using (DocumentLock docLock = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, bool> layerHiddenFlags = BuildLayerHiddenMap(db, tr);
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                bool scInfTmp;
                string scWarnTmp;
                unitsPerM = ResolveLightingUnitsPerMeter(db, ms, tr, layerHiddenFlags, out scInfTmp, out scWarnTmp);
                if (unitsPerM <= 1e-9) unitsPerM = 1.0;

                rooms = ExtractClosedRoomsFromModelSpace(doc, db, ms, tr, layerHiddenFlags, unitsPerM, new Dictionary<string, object>());
                for (int i = 0; i < rooms.Count; i++) curCountByRoom[rooms[i].Handle] = 0;

                foreach (ObjectId id in ms)
                {
                    if (id.IsErased) continue;
                    BlockReference br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (br == null || IsAiAnnotationLayer(br.Layer)) continue;
                    string lyrUp = (br.Layer ?? "").ToUpperInvariant();
                    string bn = ResolveBlockName(tr, br);
                    ProjectLegendSpecItem reLeg;
                    bool inReLeg = TryGetProjectLegendSpec(doc, bn, out reLeg);
                    if (IsNonLuminaireMepOrShopBlock(tr, br, bn, br.Layer, reLeg, inReLeg))
                        continue;
                    if (!lyrUp.Contains("LTG") && !lyrUp.Contains("LIGHT") && !lyrUp.Contains("LUMIN") &&
                        bn.ToUpperInvariant().IndexOf("LED_", StringComparison.Ordinal) < 0 &&
                        !(inReLeg && reLeg != null && string.Equals(reLeg.Category, "lighting", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    double fx = br.Position.X / unitsPerM;
                    double fy = br.Position.Y / unitsPerM;
                    for (int r = 0; r < rooms.Count; r++)
                    {
                        if (IsPointInPolygon2D(rooms[r].VerticesM, fx, fy))
                        {
                            curCountByRoom[rooms[r].Handle] = curCountByRoom[rooms[r].Handle] + 1;
                            if (!curBlockByRoom.ContainsKey(rooms[r].Handle)) curBlockByRoom[rooms[r].Handle] = bn;
                            break;
                        }
                    }
                }
                tr.Commit();
            }

            if (rooms == null || rooms.Count == 0)
                return Err("لم يتم العثور على غرف مغلقة (A-ROOMS) في الرسم لإعادة الموازنة.");

            List<DialuxMeasuredRoomResult> parsedResults = new List<DialuxMeasuredRoomResult>();
            string formatUsed = "inline";

            List<object> inlineRows = ExtractDictObjectList(args, "dialux_results");
            for (int i = 0; i < inlineRows.Count; i++)
            {
                Dictionary<string, object> rd = inlineRows[i] as Dictionary<string, object>;
                if (rd == null) continue;
                string rn = GetStr(rd, "room_name") ?? GetStr(rd, "name");
                double? ml = GetNullableDouble(rd, "measured_lux") ?? GetNullableDouble(rd, "avg_lux") ?? GetNullableDouble(rd, "eav");
                double? mu = GetNullableDouble(rd, "measured_u0") ?? GetNullableDouble(rd, "u0") ?? GetNullableDouble(rd, "uniformity");
                if (!string.IsNullOrWhiteSpace(rn) && ml.HasValue && ml.Value >= 0.0)
                    parsedResults.Add(new DialuxMeasuredRoomResult { RoomName = rn.Trim(), MeasuredLux = ml.Value, MeasuredU0 = mu ?? -1.0 });
            }

            if (parsedResults.Count == 0)
            {
                if (browse && string.IsNullOrWhiteSpace(reportPath))
                {
                    using (OpenFileDialog dlg = new OpenFileDialog())
                    {
                        dlg.Title = "اختر ملف تقرير نتائج DIALux (PDF / CSV / XML / TXT)";
                        dlg.Filter = "DIALux Results (*.pdf;*.csv;*.xml;*.txt;*.tsv)|*.pdf;*.csv;*.xml;*.txt;*.tsv|PDF Reports (*.pdf)|*.pdf|All Files (*.*)|*.*";
                        if (dlg.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.FileName))
                            return Err("تم إلغاء اختيار ملف تقرير DIALux.");
                        reportPath = dlg.FileName;
                    }
                }
                if (string.IsNullOrWhiteSpace(reportPath) || !File.Exists(reportPath))
                    return Err("يجب تمرير مسار ملف تقرير DIALux (`report_path` بصيغة PDF أو CSV أو XML) أو تمرير `dialux_results` مباشرة.");
                parsedResults = ParseDialuxReportFile(reportPath, rooms, out formatUsed);
            }

            if (parsedResults.Count == 0)
                return Err("لم يتم العثور على صفوف نتائج غرف صالحة (اسم الغرفة + قيمة Lux) داخل ملف تقرير DIALux.");

            int roomsChecked = 0;
            int roomsRebalanced = 0;
            int roomsPassed = 0;
            List<object> roomDetails = new List<object>();
            List<PendingDialuxRebalance> pendingRebalance = new List<PendingDialuxRebalance>();

            for (int r = 0; r < rooms.Count; r++)
            {
                RoomPolygonInfo rm = rooms[r];
                DialuxMeasuredRoomResult meas = null;
                for (int pi = 0; pi < parsedResults.Count; pi++)
                {
                    if (DialuxReportMatchesCadRoom(parsedResults[pi].RoomName, rm))
                    {
                        meas = parsedResults[pi];
                        break;
                    }
                }
                if (meas == null) continue;

                roomsChecked++;
                LightingStandardRule rule = ResolveLightingStandard(rm.Name, standard, null);
                double reqU0 = overrideMinU0 ?? rule.MinUniformity;
                int oldCount = Math.Max(1, curCountByRoom.ContainsKey(rm.Handle) ? curCountByRoom[rm.Handle] : 1);
                string curBlock = curBlockByRoom.ContainsKey(rm.Handle) ? curBlockByRoom[rm.Handle] : "auto";
                PhotometricProfile blockDefaults = ResolveDialuxLuminaireDefaults(curBlock, 36.0, 3600.0);
                ProjectLegendSpecItem reLegSpec;
                if (TryGetProjectLegendSpec(doc, curBlock, out reLegSpec) && reLegSpec != null)
                    blockDefaults = BuildPhotometricProfileFromLegendSpec(reLegSpec, blockDefaults, null, null);

                bool failLux = meas.MeasuredLux < rule.TargetLux * 0.95;
                bool failU0 = meas.MeasuredU0 > 0.0 && meas.MeasuredU0 < reqU0 - 0.02;
                bool overLit = trimOverlit && meas.MeasuredLux > rule.TargetLux * 1.85 && oldCount > 2;

                if (!failLux && !failU0 && !overLit)
                {
                    roomsPassed++;
                    roomDetails.Add(new Dictionary<string, object>
                    {
                        { "room_name", rm.Name },
                        { "dialux_name", meas.RoomName },
                        { "dialux_lux", Math.Round(meas.MeasuredLux, 1) },
                        { "dialux_u0", meas.MeasuredU0 >= 0 ? Math.Round(meas.MeasuredU0, 2) : (object)null },
                        { "target_lux", rule.TargetLux },
                        { "old_count", oldCount },
                        { "new_count", oldCount },
                        { "status", "PASS_KEPT" }
                    });
                    continue;
                }

                // Compute new fixture count & denser rectangular grid aligned with room aspect ratio
                double safeMeasLux = Math.Max(10.0, meas.MeasuredLux);
                double desiredMult = (rule.TargetLux * 1.12) / safeMeasLux;
                int targetCount = Math.Max(1, (int)Math.Ceiling(oldCount * desiredMult));
                if (failU0 && targetCount <= oldCount)
                {
                    targetCount = oldCount <= 4 ? 6 : (oldCount <= 6 ? 9 : oldCount + 2);
                }
                if (overLit)
                {
                    targetCount = Math.Max(1, (int)Math.Ceiling(oldCount * (rule.TargetLux * 1.10 / safeMeasLux)));
                }
                // Snap awkward 1D prime counts in 2D rooms (min side >= 2.1m) onto a balanced >=2x2 rectangular grid
                double lenM = Math.Max(0.8, rm.MaxXm - rm.MinXm);
                double widM = Math.Max(0.8, rm.MaxYm - rm.MinYm);
                double aspect = lenM / widM;
                int nx, ny;
                if (lenM >= 2.05 && widM >= 2.05 && targetCount >= 3)
                {
                    if (targetCount < 4) targetCount = 4;
                    nx = Math.Max(2, (int)Math.Round(Math.Sqrt(targetCount * aspect)));
                    ny = Math.Max(2, (int)Math.Ceiling((double)targetCount / nx));
                    while (nx * ny < targetCount)
                    {
                        if ((lenM / nx) >= (widM / ny)) nx++;
                        else ny++;
                    }
                }
                else
                {
                    ResolveSymmetricGridForCount(targetCount, aspect, out nx, out ny);
                    if (nx * ny < targetCount && targetCount >= 4)
                    {
                        if (nx >= ny) ny++;
                        else nx++;
                    }
                }
                int finalCount = nx * ny;

                // Estimate effective lumens per fixture observed in DIALux so table output reflects reality
                double rawCalibratedLm = Math.Round(blockDefaults.TotalLumens * (safeMeasLux / Math.Max(10.0, (oldCount * blockDefaults.TotalLumens * 0.50 / Math.Max(1.0, rm.AreaM2)))), 0);
                double minCalibratedLm = Math.Max(250.0, Math.Round(blockDefaults.TotalLumens * 0.35, 0));
                double maxCalibratedLm = Math.Round(blockDefaults.TotalLumens * 1.15, 0);
                double estCalibratedLm = Math.Max(minCalibratedLm, Math.Min(maxCalibratedLm, rawCalibratedLm));

                pendingRebalance.Add(new PendingDialuxRebalance
                {
                    Room = rm,
                    Measured = meas,
                    Rule = rule,
                    OldCount = oldCount,
                    CurBlock = curBlock,
                    BlockDefaults = blockDefaults,
                    FinalCount = finalCount,
                    Nx = nx,
                    Ny = ny,
                    EstCalibratedLm = estCalibratedLm
                });
            }

            string priorUndoActionId = GetLastUndoActionId(doc);
            for (int fi = 0; fi < pendingRebalance.Count; fi++)
            {
                PendingDialuxRebalance item = pendingRebalance[fi];
                bool isLastRoom = (fi == pendingRebalance.Count - 1);
                Dictionary<string, object> ltgArgs = new Dictionary<string, object>
                {
                    { "room_name", item.Room.Name },
                    { "standard", standard },
                    { "block_name", item.CurBlock },
                    { "fixture_watts", item.BlockDefaults.Watts },
                    { "fixture_lumens", item.EstCalibratedLm },
                    { "fixture_count", item.FinalCount },
                    { "grid_cols", item.Nx },
                    { "grid_rows", item.Ny },
                    { "balance_circuits", false },
                    { "draw_table", isLastRoom },
                    { "replace_existing", true },
                    { "zoom", false }
                };
                Dictionary<string, object> ltgRes = LightingDesignEngine(doc, ltgArgs);
                if (ltgRes != null && ltgRes.ContainsKey("ok") && (ltgRes["ok"] is bool) && (bool)ltgRes["ok"])
                {
                    roomsRebalanced++;
                    double estNewDialuxLux = Math.Round(item.Measured.MeasuredLux * ((double)item.FinalCount / Math.Max(1, item.OldCount)), 1);
                    roomDetails.Add(new Dictionary<string, object>
                    {
                        { "room_name", item.Room.Name },
                        { "dialux_name", item.Measured.RoomName },
                        { "dialux_lux", Math.Round(item.Measured.MeasuredLux, 1) },
                        { "dialux_u0", item.Measured.MeasuredU0 >= 0 ? Math.Round(item.Measured.MeasuredU0, 2) : (object)null },
                        { "target_lux", item.Rule.TargetLux },
                        { "old_count", item.OldCount },
                        { "new_count", item.FinalCount },
                        { "new_grid", item.Nx + "x" + item.Ny },
                        { "calibrated_fixture_lumens", item.EstCalibratedLm },
                        { "estimated_new_dialux_lux", estNewDialuxLux },
                        { "luminaire", item.CurBlock },
                        { "status", "REBALANCED" }
                    });
                }
            }

            if (roomsRebalanced > 0)
            {
                CoalesceRecentUndoEntries(
                    doc,
                    priorUndoActionId,
                    "rebalance_lighting_from_dialux",
                    "Rebalance Lighting from DIALux (" + roomsRebalanced.ToString(CultureInfo.InvariantCulture) + " rooms updated)");
            }

            Dictionary<string, object> res = new Dictionary<string, object>
            {
                { "report_format", formatUsed },
                { "report_path", reportPath ?? "" },
                { "standard", standard },
                { "rooms_checked", roomsChecked },
                { "rooms_rebalanced", roomsRebalanced },
                { "rooms_passed", roomsPassed },
                { "details", roomDetails }
            };

            if (reExportStf && roomsRebalanced > 0)
            {
                Dictionary<string, object> stfArgs = new Dictionary<string, object>
                {
                    { "room_height_m", GetDouble(args, "room_height_m", 3.0) },
                    { "standard", standard },
                    { "export_clean_dwg", true }
                };
                if (!string.IsNullOrWhiteSpace(GetStr(args, "stf_path")))
                    stfArgs["file_path"] = GetStr(args, "stf_path");
                Dictionary<string, object> stfRes = ExportDialuxStf(doc, stfArgs);
                if (stfRes != null && stfRes.ContainsKey("stf_path")) res["stf_path"] = stfRes["stf_path"];
                if (stfRes != null && stfRes.ContainsKey("dwg_background_path")) res["dwg_background_path"] = stfRes["dwg_background_path"];
                if (stfRes != null && stfRes.ContainsKey("ies_files")) res["ies_files"] = stfRes["ies_files"];
            }

            if (zoom)
            {
                try { ZoomView(doc, new Dictionary<string, object> { { "mode", "extents" } }); } catch (System.Exception __swallowed19) { CadDiagnosticLog.Warn("CadLightingAndDialuxTools:L3739", __swallowed19); }
            }
            return Ok(res);
        }
    }
}
