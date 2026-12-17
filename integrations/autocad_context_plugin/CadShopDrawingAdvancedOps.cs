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
        // ==================== Phase 12: Crossings, Parallel Conduit Banks, Tray T/L/Cross/Drops & Support Hardware ====================

        internal sealed class RouteCrossingHit
        {
            public Point2d Point;
            public double DistAlongAM;
            public double DistAlongBM;
        }

        // Exact 2D segment-segment intersection finder for conduits & trays; excludes near-endpoint T-junctions
        internal static List<RouteCrossingHit> FindRouteCrossings(
            List<Point2d> vertsA,
            List<Point2d> vertsB,
            double unitsPerM,
            double minEndClearanceM)
        {
            List<RouteCrossingHit> hits = new List<RouteCrossingHit>();
            if (vertsA == null || vertsB == null || vertsA.Count < 2 || vertsB.Count < 2)
                return hits;
            double upm = unitsPerM > 1e-6 ? unitsPerM : 1.0;

            double[] cumAM = new double[vertsA.Count];
            for (int i = 1; i < vertsA.Count; i++)
                cumAM[i] = cumAM[i - 1] + vertsA[i - 1].GetDistanceTo(vertsA[i]) / upm;
            double totalAM = cumAM[vertsA.Count - 1];

            double[] cumBM = new double[vertsB.Count];
            for (int i = 1; i < vertsB.Count; i++)
                cumBM[i] = cumBM[i - 1] + vertsB[i - 1].GetDistanceTo(vertsB[i]) / upm;
            double totalBM = cumBM[vertsB.Count - 1];

            double endTol = Math.Max(0.02, minEndClearanceM);

            for (int i = 0; i < vertsA.Count - 1; i++)
            {
                Point2d a1 = vertsA[i];
                Point2d a2 = vertsA[i + 1];
                double rX = a2.X - a1.X;
                double rY = a2.Y - a1.Y;
                double lenAM = Math.Sqrt(rX * rX + rY * rY) / upm;
                if (lenAM < 1e-4) continue;

                for (int j = 0; j < vertsB.Count - 1; j++)
                {
                    Point2d b1 = vertsB[j];
                    Point2d b2 = vertsB[j + 1];
                    double sX = b2.X - b1.X;
                    double sY = b2.Y - b1.Y;
                    double lenBM = Math.Sqrt(sX * sX + sY * sY) / upm;
                    if (lenBM < 1e-4) continue;

                    double denom = rX * sY - rY * sX;
                    if (Math.Abs(denom) < 1e-9) continue; // Parallel

                    double qPx = b1.X - a1.X;
                    double qPy = b1.Y - a1.Y;
                    double t = (qPx * sY - qPy * sX) / denom;
                    double u = (qPx * rY - qPy * rX) / denom;

                    if (t <= 1e-4 || t >= 1.0 - 1e-4 || u <= 1e-4 || u >= 1.0 - 1e-4)
                        continue;

                    double distAM = cumAM[i] + t * lenAM;
                    double distBM = cumBM[j] + u * lenBM;
                    if (distAM < endTol || distAM > totalAM - endTol ||
                        distBM < endTol || distBM > totalBM - endTol)
                        continue;

                    Point2d pt = new Point2d(a1.X + t * rX, a1.Y + t * rY);
                    bool dup = false;
                    for (int h = 0; h < hits.Count; h++)
                    {
                        if (hits[h].Point.GetDistanceTo(pt) / upm < 0.05)
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (!dup)
                    {
                        hits.Add(new RouteCrossingHit
                        {
                            Point = pt,
                            DistAlongAM = Math.Round(distAM, 3),
                            DistAlongBM = Math.Round(distBM, 3)
                        });
                    }
                }
            }
            return hits;
        }

        private static List<double[]> MergeBreakIntervalsU(
            List<double[]> breakIntervalsM,
            double spanD0U,
            double spanD1U,
            double unitsPerM)
        {
            List<double[]> raw = new List<double[]>();
            if (breakIntervalsM != null)
            {
                double minKeepU = 0.015 * unitsPerM;
                for (int i = 0; i < breakIntervalsM.Count; i++)
                {
                    double[] bm = breakIntervalsM[i];
                    if (bm == null || bm.Length < 2) continue;
                    double sU = Math.Min(bm[0], bm[1]) * unitsPerM;
                    double eU = Math.Max(bm[0], bm[1]) * unitsPerM;
                    if (eU <= spanD0U + minKeepU || sU >= spanD1U - minKeepU) continue;
                    sU = Math.Max(spanD0U + minKeepU, sU);
                    eU = Math.Min(spanD1U - minKeepU, eU);
                    if (eU - sU > 1e-4 * unitsPerM)
                        raw.Add(new double[] { sU, eU });
                }
            }
            raw.Sort(delegate(double[] x, double[] y) { return x[0].CompareTo(y[0]); });

            List<double[]> merged = new List<double[]>();
            double bundleMergeTolU = 0.28 * Math.Max(1e-6, unitsPerM);
            for (int i = 0; i < raw.Count; i++)
            {
                if (merged.Count == 0 || raw[i][0] > merged[merged.Count - 1][1] + bundleMergeTolU)
                    merged.Add(new double[] { raw[i][0], raw[i][1] });
                else if (raw[i][1] > merged[merged.Count - 1][1])
                    merged[merged.Count - 1][1] = raw[i][1];
            }
            return merged;
        }

        // Visually splits a drawn span polyline at crossing break gaps (or draws jumper Arc) without reducing BOQ lengths!
        private static string RenderSpanWithVisualBreaks(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            Polyline masterPl,
            Polyline fullSpanPl,
            ShopRouteRecord route,
            int spanIndex,
            double spanD0U,
            double spanD1U,
            bool isTray,
            string carrierLayer,
            int carrierColor,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            List<double[]> gapsU = MergeBreakIntervalsU(route.VisualBreakIntervalsM, spanD0U, spanD1U, unitsPerM);
            double singleWidthU = isTray ? 0.0 : GetConduitVisualWidthUnits(route.Config, unitsPerM);
            LineWeight singleLw = isTray ? LineWeight.LineWeight030 : GetConduitLineWeight(route.Config.ConduitDiameterMm);
            if (gapsU.Count == 0)
            {
                fullSpanPl.Layer = carrierLayer;
                fullSpanPl.ColorIndex = isTray ? 8 : ClampColor(carrierColor);
                if (!isTray)
                {
                    fullSpanPl.ConstantWidth = singleWidthU;
                    fullSpanPl.LineWeight = singleLw;
                }
                else
                {
                    fullSpanPl.LineWeight = LineWeight.LineWeight013;
                }
                ms.AppendEntity(fullSpanPl);
                tr.AddNewlyCreatedDBObject(fullSpanPl, true);
                if (createdIds != null) createdIds.Add(fullSpanPl.ObjectId);
                string hStr = fullSpanPl.Handle.ToString();
                route.SpanHandles.Add(hStr);

                Dictionary<string, object> spanMeta = new Dictionary<string, object>
                {
                    { "route_id", route.RouteId },
                    { "span_index", spanIndex },
                    { "panel", route.Config.PanelName },
                    { "circuit", route.Config.CircuitName }
                };
                AttachShopXData(db, tr, fullSpanPl, ShopRouteRegApp, SimpleJson.Serialize(spanMeta));

                if (isTray)
                    DrawTraySideRails(db, ms, tr, fullSpanPl, route.Config.TrayWidthMm / 1000.0 * unitsPerM, carrierLayer, carrierColor, route.Config.CarrierKind, unitsPerM, route.RouteId, route.SpanHandles, createdIds);
                return hStr;
            }

            fullSpanPl.Dispose();

            List<double[]> keepRangesU = new List<double[]>();
            double cur = spanD0U;
            for (int gi = 0; gi < gapsU.Count; gi++)
            {
                if (gapsU[gi][0] - cur > 0.005 * unitsPerM)
                    keepRangesU.Add(new double[] { cur, gapsU[gi][0] });
                cur = gapsU[gi][1];
            }
            if (spanD1U - cur > 0.005 * unitsPerM)
                keepRangesU.Add(new double[] { cur, spanD1U });

            string firstHandle = "";
            for (int ki = 0; ki < keepRangesU.Count; ki++)
            {
                Polyline subPl = ExtractSubPolylineByDistance(masterPl, keepRangesU[ki][0], keepRangesU[ki][1]);
                if (subPl == null || subPl.NumberOfVertices < 2) continue;

                subPl.Layer = carrierLayer;
                subPl.ColorIndex = isTray ? 8 : ClampColor(carrierColor);
                if (!isTray)
                {
                    subPl.ConstantWidth = singleWidthU;
                    subPl.LineWeight = singleLw;
                }
                else
                {
                    subPl.LineWeight = LineWeight.LineWeight013;
                }
                ms.AppendEntity(subPl);
                tr.AddNewlyCreatedDBObject(subPl, true);
                if (createdIds != null) createdIds.Add(subPl.ObjectId);
                string sh = subPl.Handle.ToString();
                if (string.IsNullOrEmpty(firstHandle)) firstHandle = sh;
                route.SpanHandles.Add(sh);

                AttachShopXData(db, tr, subPl, ShopRouteRegApp, SimpleJson.Serialize(new Dictionary<string, object>
                {
                    { "route_id", route.RouteId },
                    { "span_index", spanIndex },
                    { "sub_part", ki },
                    { "panel", route.Config.PanelName },
                    { "circuit", route.Config.CircuitName }
                }));

                if (isTray)
                    DrawTraySideRails(db, ms, tr, subPl, route.Config.TrayWidthMm / 1000.0 * unitsPerM, carrierLayer, carrierColor, route.Config.CarrierKind, unitsPerM, route.RouteId, route.SpanHandles, createdIds);
            }

            // Crisp perpendicular end-cap ticks at each crossing cut (when not jumper_arc)
            if (!string.Equals(route.Config.CrossingMode, "jumper_arc", StringComparison.OrdinalIgnoreCase))
            {
                double capHalf = Math.Max(0.018 * unitsPerM, singleWidthU * 1.35 + 0.014 * unitsPerM);
                for (int gi = 0; gi < gapsU.Count; gi++)
                {
                    foreach (double edgeD in new double[] { gapsU[gi][0], gapsU[gi][1] })
                    {
                        try
                        {
                            if (edgeD <= spanD0U + 0.004 * unitsPerM || edgeD >= spanD1U - 0.004 * unitsPerM) continue;
                            Point3d pEdge = masterPl.GetPointAtDist(edgeD);
                            Vector3d dv = masterPl.GetFirstDerivative(pEdge);
                            double ang = Math.Atan2(dv.Y, dv.X);
                            double nx = -Math.Sin(ang) * capHalf;
                            double ny = Math.Cos(ang) * capHalf;
                            Line cap = new Line(
                                new Point3d(pEdge.X - nx, pEdge.Y - ny, 0.0),
                                new Point3d(pEdge.X + nx, pEdge.Y + ny, 0.0));
                            cap.Layer = carrierLayer;
                            cap.ColorIndex = ClampColor(carrierColor);
                            cap.LineWeight = LineWeight.LineWeight018;
                            ms.AppendEntity(cap);
                            tr.AddNewlyCreatedDBObject(cap, true);
                            if (createdIds != null) createdIds.Add(cap.ObjectId);
                            route.CrossingArcHandles.Add(cap.Handle.ToString());
                            AttachShopXData(db, tr, cap, ShopRouteRegApp, route.RouteId + ":crosstick");
                        }
                        catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.CrossTick", ex); }
                    }
                }
            }

            // Optional jumper bridge Arc across each crossing break when CrossingMode == "jumper_arc"
            if (string.Equals(route.Config.CrossingMode, "jumper_arc", StringComparison.OrdinalIgnoreCase))
            {
                for (int gi = 0; gi < gapsU.Count; gi++)
                {
                    try
                    {
                        Point3d pStart = masterPl.GetPointAtDist(gapsU[gi][0]);
                        Point3d pEnd = masterPl.GetPointAtDist(gapsU[gi][1]);
                        double dx = pEnd.X - pStart.X;
                        double dy = pEnd.Y - pStart.Y;
                        double radius = Math.Sqrt(dx * dx + dy * dy) * 0.5;
                        if (radius > 1e-4)
                        {
                            Point3d cen = new Point3d((pStart.X + pEnd.X) * 0.5, (pStart.Y + pEnd.Y) * 0.5, 0.0);
                            double baseAng = Math.Atan2(dy, dx);
                            Arc arc = new Arc(cen, radius, baseAng, baseAng + Math.PI);
                            arc.Layer = carrierLayer;
                            arc.ColorIndex = ClampColor(carrierColor);
                            ms.AppendEntity(arc);
                            tr.AddNewlyCreatedDBObject(arc, true);
                            if (createdIds != null) createdIds.Add(arc.ObjectId);
                            route.CrossingArcHandles.Add(arc.Handle.ToString());
                            AttachShopXData(db, tr, arc, ShopRouteRegApp, route.RouteId + ":jumper");
                        }
                    }
                    catch (Exception ex)
                    {
                        CadDiagnosticLog.Warn("ShopDrawing.JumperArc", ex);
                    }
                }
            }
            return firstHandle;
        }

        private static bool AddUniqueBreakIntervalM(List<double[]> list, double startM, double endM)
        {
            if (list == null || endM <= startM + 0.01) return false;
            double mid = (startM + endM) * 0.5;
            for (int i = 0; i < list.Count; i++)
            {
                double[] ex = list[i];
                if (ex != null && ex.Length >= 2 && Math.Abs(((ex[0] + ex[1]) * 0.5) - mid) < 0.04)
                    return false;
            }
            list.Add(new double[] { Math.Round(Math.Max(0.02, startM), 3), Math.Round(endM, 3) });
            return true;
        }

        private static int EstimateParallelBundleCountAtPoint(
            ShopDynamicNetworkState state,
            ShopRouteRecord route,
            Point2d hitPtU,
            double unitsPerM)
        {
            if (route == null) return 1;
            int cnt = Math.Max(1, route.BankTotalLanes);
            if (cnt > 1 || state == null || state.Routes == null) return cnt;

            double routeUx = 1.0, routeUy = 0.0;
            double bestRD2 = double.MaxValue;
            if (route.Vertices != null)
            {
                for (int si = 0; si < route.Vertices.Count - 1; si++)
                {
                    Point2d a = route.Vertices[si];
                    Point2d b = route.Vertices[si + 1];
                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double lenSq = dx * dx + dy * dy;
                    if (lenSq < 1e-12) continue;
                    double t = Math.Max(0.0, Math.Min(1.0, ((hitPtU.X - a.X) * dx + (hitPtU.Y - a.Y) * dy) / lenSq));
                    double d2 = Math.Pow(hitPtU.X - (a.X + t * dx), 2) + Math.Pow(hitPtU.Y - (a.Y + t * dy), 2);
                    if (d2 < bestRD2)
                    {
                        bestRD2 = d2;
                        double len = Math.Sqrt(lenSq);
                        routeUx = dx / len;
                        routeUy = dy / len;
                    }
                }
            }

            double nearU = 0.50 * Math.Max(1e-6, unitsPerM);
            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord cand = state.Routes[i];
                if (cand == null || string.Equals(cand.RouteId, route.RouteId, StringComparison.OrdinalIgnoreCase)) continue;
                if (cand.Vertices == null || cand.Vertices.Count < 2) continue;
                if (!string.IsNullOrEmpty(route.BankId) && string.Equals(route.BankId, cand.BankId, StringComparison.OrdinalIgnoreCase))
                {
                    cnt++;
                    continue;
                }
                for (int si = 0; si < cand.Vertices.Count - 1; si++)
                {
                    Point2d a = cand.Vertices[si];
                    Point2d b = cand.Vertices[si + 1];
                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double lenSq = dx * dx + dy * dy;
                    if (lenSq < 1e-12) continue;
                    double t = Math.Max(0.0, Math.Min(1.0, ((hitPtU.X - a.X) * dx + (hitPtU.Y - a.Y) * dy) / lenSq));
                    double d2 = Math.Pow(hitPtU.X - (a.X + t * dx), 2) + Math.Pow(hitPtU.Y - (a.Y + t * dy), 2);
                    if (d2 <= nearU * nearU)
                    {
                        double len = Math.Sqrt(lenSq);
                        double dot = Math.Abs((dx / len) * routeUx + (dy / len) * routeUy);
                        if (dot >= 0.85)
                        {
                            cnt++;
                            break;
                        }
                    }
                }
            }
            return cnt;
        }

        // Exact intersection distance along FILLETED polylines (no elbow-arc offset shift!)
        private static List<RouteCrossingHit> FindFilletedRouteCrossings(
            ShopRouteRecord routeA,
            ShopRouteRecord routeB,
            double unitsPerM,
            double minEndClearanceM)
        {
            List<RouteCrossingHit> hits = new List<RouteCrossingHit>();
            if (routeA == null || routeB == null || routeA.Vertices.Count < 2 || routeB.Vertices.Count < 2)
                return hits;
            double upm = Math.Max(1e-6, unitsPerM);
            double endTolM = Math.Max(0.05, minEndClearanceM);

            bool trayA = IsCarrierTrayOrLadder(routeA.Config.CarrierKind);
            bool trayB = IsCarrierTrayOrLadder(routeB.Config.CarrierKind);
            double bendUA = GetEffectiveRouteBendM(routeA.Config, trayA) * upm;
            double bendUB = GetEffectiveRouteBendM(routeB.Config, trayB) * upm;

            int e90, e45, eO; List<Point2d> ec; List<double> ea;
            using (Polyline plA = BuildFilletedRoutePolyline(routeA.Vertices, routeA.SegmentBulges, bendUA, "0", 30, BuildCornerBoxSkipSet(routeA, upm), routeA.Config.ElbowStyle, out e90, out e45, out eO, out ec, out ea))
            using (Polyline plB = BuildFilletedRoutePolyline(routeB.Vertices, routeB.SegmentBulges, bendUB, "0", 30, BuildCornerBoxSkipSet(routeB, upm), routeB.Config.ElbowStyle, out e90, out e45, out eO, out ec, out ea))
            {
                if (plA.NumberOfVertices < 2 || plB.NumberOfVertices < 2) return hits;
                double totalAM = 0.0, totalBM = 0.0;
                try
                {
                    totalAM = plA.GetDistanceAtParameter(plA.EndParam) / upm;
                    totalBM = plB.GetDistanceAtParameter(plB.EndParam) / upm;
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.CrossLen", ex); return hits; }

                Point3dCollection pts = new Point3dCollection();
                try
                {
                    plA.IntersectWith(plB, Intersect.OnBothOperands, pts, IntPtr.Zero, IntPtr.Zero);
                }
                catch (Exception ex)
                {
                    CadDiagnosticLog.Warn("ShopDrawing.FilletIntersect", ex);
                    return FindRouteCrossings(routeA.Vertices, routeB.Vertices, unitsPerM, minEndClearanceM);
                }

                for (int pi = 0; pi < pts.Count; pi++)
                {
                    Point3d p = pts[pi];
                    double dAM = 0.0, dBM = 0.0;
                    try
                    {
                        Point3d pA = plA.GetClosestPointTo(p, false);
                        Point3d pB = plB.GetClosestPointTo(p, false);
                        dAM = plA.GetDistAtPoint(pA) / upm;
                        dBM = plB.GetDistAtPoint(pB) / upm;
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.CrossDist", ex); continue; }

                    if (dAM < endTolM || dAM > totalAM - endTolM || dBM < endTolM || dBM > totalBM - endTolM)
                        continue;

                    Point2d p2 = new Point2d(p.X, p.Y);
                    bool dup = false;
                    for (int hi = 0; hi < hits.Count; hi++)
                    {
                        if (hits[hi].Point.GetDistanceTo(p2) / upm < 0.05) { dup = true; break; }
                    }
                    if (!dup)
                    {
                        hits.Add(new RouteCrossingHit
                        {
                            Point = p2,
                            DistAlongAM = Math.Round(dAM, 4),
                            DistAlongBM = Math.Round(dBM, 4)
                        });
                    }
                }
            }
            return hits;
        }

        private static int CountCrossingPeersNearPoint(
            ShopDynamicNetworkState state,
            ShopRouteRecord route,
            Point2d hitPtU,
            double unitsPerM)
        {
            if (state == null || state.Routes == null || route == null) return 0;
            double nearU = 0.42 * Math.Max(1e-6, unitsPerM);
            int crossers = 0;
            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord cand = state.Routes[i];
                if (cand == null || cand == route || cand.Vertices == null || cand.Vertices.Count < 2) continue;
                if (!string.IsNullOrEmpty(route.BankId) && string.Equals(route.BankId, cand.BankId, StringComparison.OrdinalIgnoreCase)) continue;
                if (IsPointNearPolylineVerts(cand.Vertices, hitPtU, nearU))
                    crossers++;
            }
            return crossers;
        }

        private static string SerializeBreakKey(List<double[]> intervals)
        {
            if (intervals == null || intervals.Count == 0) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < intervals.Count; i++)
            {
                if (intervals[i] == null || intervals[i].Length < 2) continue;
                sb.Append(intervals[i][0].ToString("0.###", CultureInfo.InvariantCulture));
                sb.Append('-');
                sb.Append(intervals[i][1].ToString("0.###", CultureInfo.InvariantCulture));
                sb.Append(';');
            }
            return sb.ToString();
        }

        internal static void RecomputeAllShopCrossingsGlobally(
            Document doc,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds)
        {
            if (doc == null || doc.Database == null) return;
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            if (state == null || state.Routes == null || state.Routes.Count < 2) return;

            Dictionary<string, string> prevKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord r = state.Routes[i];
                prevKeys[r.RouteId] = SerializeBreakKey(r.VisualBreakIntervalsM) + "|" + (r.CrossingArcHandles != null ? r.CrossingArcHandles.Count : 0);
                r.VisualBreakIntervalsM.Clear();
                r.CrossingsResolvedCount = 0;
            }

            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord rA = state.Routes[i];
                if (rA == null || rA.Vertices == null || rA.Vertices.Count < 2) continue;
                string modeA = (rA.Config.CrossingMode ?? "smaller_group_cuts").Trim().ToLowerInvariant();
                if (modeA == "none") continue;

                for (int j = i + 1; j < state.Routes.Count; j++)
                {
                    ShopRouteRecord rB = state.Routes[j];
                    if (rB == null || rB.Vertices == null || rB.Vertices.Count < 2) continue;
                    string modeB = (rB.Config.CrossingMode ?? "smaller_group_cuts").Trim().ToLowerInvariant();
                    if (modeB == "none") continue;

                    if (!string.IsNullOrEmpty(rA.BankId) && string.Equals(rA.BankId, rB.BankId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string cMode = modeB;
                    double gapM = Math.Max(0.04, Math.Min(0.60, rB.Config.CrossingGapM > 0.14 ? 0.09 : rB.Config.CrossingGapM));
                    double halfGap = Math.Max(0.035, gapM * 0.5);

                    List<RouteCrossingHit> hits = FindFilletedRouteCrossings(rA, rB, unitsPerM, 0.08);
                    for (int hi = 0; hi < hits.Count; hi++)
                    {
                        RouteCrossingHit hit = hits[hi];
                        bool cutB = false;
                        if (cMode == "smaller_group_cuts")
                        {
                            int cntA = EstimateParallelBundleCountAtPoint(state, rA, hit.Point, unitsPerM);
                            int cntB = EstimateParallelBundleCountAtPoint(state, rB, hit.Point, unitsPerM);
                            if (cntA == 1 && cntB == 1)
                            {
                                int crossA = CountCrossingPeersNearPoint(state, rA, hit.Point, unitsPerM);
                                int crossB = CountCrossingPeersNearPoint(state, rB, hit.Point, unitsPerM);
                                if (crossA > crossB) cntB = crossA; // rB represents fewer crossing pipes than multi-crossing on rA
                                else if (crossB > crossA) cntA = crossB;
                            }
                            if (cntB < cntA) cutB = true;
                            else if (cntA < cntB) cutB = false;
                            else cutB = true; // 1-vs-1 tie: newer route (higher index j) gets cut
                        }
                        else if (cMode == "larger_group_cuts")
                        {
                            int cntA = EstimateParallelBundleCountAtPoint(state, rA, hit.Point, unitsPerM);
                            int cntB = EstimateParallelBundleCountAtPoint(state, rB, hit.Point, unitsPerM);
                            if (cntB > cntA) cutB = true;
                            else if (cntA > cntB) cutB = false;
                            else cutB = true;
                        }
                        else if (cMode == "existing_cuts_active" || cMode == "jumper_arc")
                        {
                            cutB = true;
                        }
                        else
                        {
                            cutB = false; // active_cuts_existing -> earlier route cuts
                        }

                        if (cutB)
                        {
                            AddUniqueBreakIntervalM(rB.VisualBreakIntervalsM, hit.DistAlongBM - halfGap, hit.DistAlongBM + halfGap);
                            rB.CrossingsResolvedCount++;
                        }
                        else
                        {
                            AddUniqueBreakIntervalM(rA.VisualBreakIntervalsM, hit.DistAlongAM - halfGap, hit.DistAlongAM + halfGap);
                            rA.CrossingsResolvedCount++;
                        }
                    }
                }
            }

            List<ShopRouteRecord> toRedraw = new List<ShopRouteRecord>();
            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord r = state.Routes[i];
                string newKey = SerializeBreakKey(r.VisualBreakIntervalsM) + "|" + (r.CrossingArcHandles != null ? r.CrossingArcHandles.Count : 0);
                string oldKey;
                if (!prevKeys.TryGetValue(r.RouteId, out oldKey) || oldKey != newKey)
                    toRedraw.Add(r);
            }

            if (toRedraw.Count > 0)
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveShopStateToDwgNod(db, tr, state);
                    tr.Commit();
                }
                for (int i = 0; i < toRedraw.Count; i++)
                {
                    MaterializeShopRouteInDwg(doc, toRedraw[i], true, false, createdIds, erasedIds, false);
                }
            }
        }

        private static void ResolveRouteCrossingsAndTrayJunctions(
            Document doc,
            ShopRouteRecord activeRoute,
            List<ObjectId> createdIds,
            List<ObjectId> erasedIds)
        {
            if (doc == null || doc.Database == null || activeRoute == null || activeRoute.Vertices.Count < 2)
                return;
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);

            bool activeIsTray = IsCarrierTrayOrLadder(activeRoute.Config.CarrierKind);
            bool stateDirty = false;
            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord other = state.Routes[i];
                if (other == null || string.Equals(other.RouteId, activeRoute.RouteId, StringComparison.OrdinalIgnoreCase)) continue;
                if (other.Vertices == null || other.Vertices.Count < 2) continue;
                if (!string.IsNullOrEmpty(activeRoute.BankId) && string.Equals(activeRoute.BankId, other.BankId, StringComparison.OrdinalIgnoreCase)) continue;
                if (activeIsTray && IsCarrierTrayOrLadder(other.Config.CarrierKind) &&
                    Math.Abs(activeRoute.Config.MountElevationM - other.Config.MountElevationM) <= 0.15)
                {
                    if (TryDetectAndEmitTrayJunction(doc, db, state, other, activeRoute, unitsPerM, createdIds))
                        stateDirty = true;
                }
            }
            if (stateDirty)
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    SaveShopStateToDwgNod(db, tr, state);
                    tr.Commit();
                }
            }

            RecomputeAllShopCrossingsGlobally(doc, createdIds, erasedIds);
        }

        private static bool IsCarrierTrayOrLadder(string carrierKind)
        {
            string ck = (carrierKind ?? "").Trim().ToLowerInvariant();
            return ck == "tray" || ck == "ladder" || ck == "trunking";
        }

        private static Dictionary<string, object> ExecuteResolveCrossingsAction(
            Document doc,
            Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد مفتوحة.");

            Database db = doc.Database;
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            string routeId = GetStr(args, "route_id");
            string crossingMode = (GetStr(args, "crossing_mode") ?? "active_cuts_existing").Trim().ToLowerInvariant();
            double gapM = Math.Max(0.04, Math.Min(0.60, GetDouble(args, "crossing_gap_m", 0.09)));

            Point2d? nearPt = null;
            if (args.ContainsKey("x") && args.ContainsKey("y"))
                nearPt = new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0));

            ShopRouteRecord target = FindBestShopRouteTarget(db, state, routeId, nearPt, GetStr(args, "panel_name"), GetStr(args, "circuit_name"));
            if (target == null && state.Routes.Count > 0)
                target = state.Routes[state.Routes.Count - 1];
            if (target == null)
                return Err("لا توجد مسارات شوب دروينج لحساب تقاطعاتها.");

            // Clear old breaks for recomputation under requested rule
            for (int i = 0; i < state.Routes.Count; i++)
            {
                state.Routes[i].VisualBreakIntervalsM.Clear();
                state.Routes[i].CrossingsResolvedCount = 0;
            }
            target.Config.CrossingMode = crossingMode;
            target.Config.CrossingGapM = gapM;

            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                SaveShopStateToDwgNod(db, tr, state);
                tr.Commit();
            }

            for (int i = 0; i < state.Routes.Count; i++)
            {
                if (!object.ReferenceEquals(state.Routes[i], target))
                    MaterializeShopRouteInDwg(doc, state.Routes[i], false, false, created, erased, false);
            }
            MaterializeShopRouteInDwg(doc, target, true, true, created, erased, true);

            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Resolve Route Crossings (" + crossingMode + ")",
                CreatedIds = created,
                ErasedIds = erased
            });

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "route_id", target.RouteId },
                { "crossing_mode", crossingMode },
                { "crossing_gap_m", gapM },
                { "crossings_resolved", target.CrossingsResolvedCount },
                { "routes_count", state.Routes.Count }
            };
        }

        // ==================== Parallel Conduit Bank & Room Fan-Out ====================

        internal static List<Point2d> ComputeParallelOffsetVertices(
            List<Point2d> spine,
            double signedOffsetUnits)
        {
            List<Point2d> res = new List<Point2d>();
            if (spine == null || spine.Count < 2) return res;
            if (Math.Abs(signedOffsetUnits) < 1e-7)
            {
                res.AddRange(spine);
                return res;
            }

            int n = spine.Count;
            List<Point2d> pA = new List<Point2d>();
            List<Point2d> pB = new List<Point2d>();
            List<double> ux = new List<double>();
            List<double> uy = new List<double>();

            for (int i = 0; i < n - 1; i++)
            {
                double dx = spine[i + 1].X - spine[i].X;
                double dy = spine[i + 1].Y - spine[i].Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-6) continue;
                double vx = dx / len;
                double vy = dy / len;
                double nx = -vy * signedOffsetUnits;
                double ny = vx * signedOffsetUnits;
                ux.Add(vx);
                uy.Add(vy);
                pA.Add(new Point2d(spine[i].X + nx, spine[i].Y + ny));
                pB.Add(new Point2d(spine[i + 1].X + nx, spine[i + 1].Y + ny));
            }
            if (pA.Count == 0) return res;

            res.Add(pA[0]);
            double maxMiter = Math.Abs(signedOffsetUnits) * 3.5;
            for (int i = 0; i < pA.Count - 1; i++)
            {
                double det = ux[i] * uy[i + 1] - uy[i] * ux[i + 1];
                if (Math.Abs(det) < 1e-4)
                {
                    res.Add(pB[i]);
                }
                else
                {
                    double rx = pA[i + 1].X - pA[i].X;
                    double ry = pA[i + 1].Y - pA[i].Y;
                    double t = (rx * uy[i + 1] - ry * ux[i + 1]) / det;
                    Point2d cand = new Point2d(pA[i].X + t * ux[i], pA[i].Y + t * uy[i]);
                    if (cand.GetDistanceTo(spine[i + 1]) > maxMiter)
                    {
                        res.Add(pB[i]);
                        res.Add(pA[i + 1]);
                    }
                    else
                    {
                        res.Add(cand);
                    }
                }
            }
            res.Add(pB[pB.Count - 1]);
            return res;
        }

        private static Dictionary<string, object> ExecuteRouteParallelBank(
            Document doc,
            Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد مفتوحة.");

            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);

            List<Point2d> spine = new List<Point2d>();
            foreach (object pObj in AsListObj(args.ContainsKey("points") ? args["points"] : null))
            {
                List<object> xy = AsListObj(pObj);
                if (xy.Count >= 2)
                    spine.Add(new Point2d(
                        Convert.ToDouble(xy[0], CultureInfo.InvariantCulture),
                        Convert.ToDouble(xy[1], CultureInfo.InvariantCulture)));
            }
            if (spine.Count < 2)
                return Err("route_parallel_bank requires at least 2 [x,y] points.");

            List<string> circuitNames = ExtractStringListArg(args, "circuit_names");
            int conduitCount = Math.Max(2, Math.Min(16, GetInt(args, "conduit_count", Math.Max(2, circuitNames.Count > 0 ? circuitNames.Count : 4))));
            double spacingM = Math.Max(0.03, Math.Min(0.50, GetDouble(args, "spacing_m", 0.08)));

            ShopRouteConfig baseCfg = DictToShopConfig(args.ContainsKey("config") ? args["config"] as Dictionary<string, object> : args);
            string wirePreset = GetStr(args, "wire_preset");
            if (!string.Equals(baseCfg.ConductorMode, "empty", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(wirePreset) && !args.ContainsKey("wires"))
            {
                ApplyWirePreset(baseCfg, wirePreset, GetDouble(args, "wire_size_mm2", 2.5));
            }
            if (string.IsNullOrWhiteSpace(baseCfg.CarrierKind))
                baseCfg.CarrierKind = "conduit";

            string bankId = GetStr(args, "bank_id") ?? ("BANK_" + Guid.NewGuid().ToString("N").Substring(0, 6));
            double baseBendM = Math.Max(0.12, baseCfg.ElbowRadiusM);
            bool autoTag = GetBool(args, "auto_tag", true);

            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            List<object> lanesSummary = new List<object>();

            for (int k = 0; k < conduitCount; k++)
            {
                double signedOffU = (k - (conduitCount - 1) * 0.5) * spacingM * unitsPerM;
                List<Point2d> laneVerts = ComputeParallelOffsetVertices(spine, signedOffU);

                ShopRouteConfig laneCfg = baseCfg.Clone();
                laneCfg.RouteId = bankId + "_L" + (k + 1);
                laneCfg.ElbowRadiusM = Math.Round(baseBendM + k * spacingM * 0.5, 3);
                laneCfg.CustomColorIndex = s_shopDistinctColors[k % s_shopDistinctColors.Length];
                if (k < circuitNames.Count && !string.IsNullOrWhiteSpace(circuitNames[k]))
                    laneCfg.CircuitName = circuitNames[k].Trim().ToUpperInvariant();
                else
                    laneCfg.CircuitName = (string.IsNullOrWhiteSpace(baseCfg.CircuitName) ? "L" : baseCfg.CircuitName.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')) + (k + 1);

                ShopRouteRecord lane = new ShopRouteRecord();
                lane.RouteId = laneCfg.RouteId;
                lane.CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                lane.Config = laneCfg;
                lane.Vertices = laneVerts;
                lane.BankId = bankId;
                lane.BankLaneIndex = k;
                lane.BankTotalLanes = conduitCount;
                lane.BankSpacingM = spacingM;

                bool tagThisLane = autoTag && (k == 0);
                MaterializeShopRouteInDwg(doc, lane, tagThisLane, false, created, erased, true);

                lanesSummary.Add(new Dictionary<string, object>
                {
                    { "route_id", lane.RouteId },
                    { "lane_index", k },
                    { "circuit", lane.Config.CircuitName },
                    { "horizontal_m", lane.TotalHorizontalM },
                    { "hanger_stations", lane.HangerStationsCount },
                    { "threaded_rod_m", lane.ThreadedRodTotalM },
                    { "fischer_anchors", lane.FischerAnchorsCount },
                    { "unistrut_m", lane.UnistrutChannelTotalM }
                });
            }

            Dictionary<string, object> boqOut = UpsertShopBoqTable(doc, created, erased, false);
            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Parallel Conduit Bank " + bankId + " (" + conduitCount + " lanes)",
                CreatedIds = created,
                ErasedIds = erased
            });

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "bank_id", bankId },
                { "conduit_count", conduitCount },
                { "spacing_m", spacingM },
                { "lanes", lanesSummary },
                { "boq", boqOut }
            };
        }

        private static Dictionary<string, object> ExecuteBranchFromBank(
            Document doc,
            Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد مفتوحة.");

            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);

            List<Point2d> targetPts = new List<Point2d>();
            foreach (object pObj in AsListObj(args.ContainsKey("target_points") ? args["target_points"] : (args.ContainsKey("points") ? args["points"] : null)))
            {
                List<object> xy = AsListObj(pObj);
                if (xy.Count >= 2)
                    targetPts.Add(new Point2d(
                        Convert.ToDouble(xy[0], CultureInfo.InvariantCulture),
                        Convert.ToDouble(xy[1], CultureInfo.InvariantCulture)));
            }
            if (targetPts.Count == 0)
                return Err("branch_from_bank requires target_points ([[x,y], ...]) leading into the room.");

            Point2d? branchPt = null;
            List<object> bpArr = AsListObj(args.ContainsKey("branch_point") ? args["branch_point"] : null);
            if (bpArr.Count >= 2)
            {
                branchPt = new Point2d(
                    Convert.ToDouble(bpArr[0], CultureInfo.InvariantCulture),
                    Convert.ToDouble(bpArr[1], CultureInfo.InvariantCulture));
            }
            else if (args.ContainsKey("x") && args.ContainsKey("y"))
            {
                branchPt = new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0));
            }
            else
            {
                branchPt = targetPts[0];
            }

            ShopRouteRecord lane = FindBestShopRouteTarget(
                db, state, GetStr(args, "route_id"), branchPt, GetStr(args, "panel_name"), GetStr(args, "circuit_name"));
            string bankId = GetStr(args, "bank_id");
            if (lane == null && !string.IsNullOrWhiteSpace(bankId))
            {
                int laneIdx = GetInt(args, "lane_index", 0);
                for (int i = 0; i < state.Routes.Count; i++)
                {
                    if (string.Equals(state.Routes[i].BankId, bankId, StringComparison.OrdinalIgnoreCase) &&
                        state.Routes[i].BankLaneIndex == laneIdx)
                    {
                        lane = state.Routes[i];
                        break;
                    }
                }
            }
            if (lane == null || lane.Vertices == null || lane.Vertices.Count < 2)
                return Err("لم يتم العثور على مسار ماسورة/حزمة مطابق للتفريع منه.");

            // Find closest segment & point on lane
            int bestSeg = 0;
            Point2d snapPt = lane.Vertices[0];
            double bestDist = double.MaxValue;
            for (int i = 0; i < lane.Vertices.Count - 1; i++)
            {
                Point2d a = lane.Vertices[i];
                Point2d b = lane.Vertices[i + 1];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;
                double t = lenSq > 1e-12 ? ((branchPt.Value.X - a.X) * dx + (branchPt.Value.Y - a.Y) * dy) / lenSq : 0.0;
                t = Math.Max(0.05, Math.Min(0.95, t));
                Point2d cand = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = cand.GetDistanceTo(branchPt.Value);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestSeg = i;
                    snapPt = cand;
                }
            }

            bool trimDownstream = GetBool(args, "trim_downstream", true);
            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();

            if (trimDownstream)
            {
                List<Point2d> newVerts = new List<Point2d>();
                for (int i = 0; i <= bestSeg; i++)
                    newVerts.Add(lane.Vertices[i]);
                if (newVerts[newVerts.Count - 1].GetDistanceTo(snapPt) > 1e-3 * unitsPerM)
                    newVerts.Add(snapPt);
                for (int ti = 0; ti < targetPts.Count; ti++)
                {
                    if (newVerts[newVerts.Count - 1].GetDistanceTo(targetPts[ti]) > 1e-3 * unitsPerM)
                        newVerts.Add(targetPts[ti]);
                }
                lane.Vertices = newVerts;
                MaterializeShopRouteInDwg(doc, lane, true, true, created, erased, true);

                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "electrical_shop_drawing",
                    Summary = "Peel-off Conduit Branch " + lane.Config.PanelName + "/" + lane.Config.CircuitName,
                    CreatedIds = created,
                    ErasedIds = erased
                });

                Dictionary<string, object> res = ShopRouteToDict(lane);
                res["ok"] = true;
                res["branch_mode"] = "peel_off_trim";
                return res;
            }
            else
            {
                // Keep ongoing trunk and insert Junction Box + spawn new sub-branch route
                string boxMsg;
                TryInsertBoxOnExistingRoute(doc, snapPt, "junction_box", created, erased, out boxMsg);

                ShopRouteRecord subBranch = new ShopRouteRecord();
                subBranch.RouteId = lane.RouteId + "_BR" + (state.Routes.Count + 1);
                subBranch.CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                subBranch.Config = lane.Config.Clone();
                subBranch.Config.RouteId = subBranch.RouteId;
                subBranch.Config.CircuitName = GetStr(args, "circuit_name") ?? (lane.Config.CircuitName + "-BR");
                subBranch.Vertices.Add(snapPt);
                for (int ti = 0; ti < targetPts.Count; ti++)
                {
                    if (subBranch.Vertices[subBranch.Vertices.Count - 1].GetDistanceTo(targetPts[ti]) > 1e-3 * unitsPerM)
                        subBranch.Vertices.Add(targetPts[ti]);
                }
                MaterializeShopRouteInDwg(doc, subBranch, true, true, created, erased, true);

                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "electrical_shop_drawing",
                    Summary = "Tee Conduit Branch " + subBranch.Config.CircuitName,
                    CreatedIds = created,
                    ErasedIds = erased
                });

                Dictionary<string, object> res = ShopRouteToDict(subBranch);
                res["ok"] = true;
                res["branch_mode"] = "junction_tee";
                return res;
            }
        }

        // ==================== Tray T / L / Cross / Reducer / Vertical Drop Fittings ====================

        internal static string FormatTrayFittingLabelAr(ShopTrayFittingRecord f)
        {
            if (f == null) return "إكسسوار تراي";
            string cTitle = string.Equals(f.CarrierKind, "ladder", StringComparison.OrdinalIgnoreCase)
                ? "لادر"
                : (string.Equals(f.CarrierKind, "trunking", StringComparison.OrdinalIgnoreCase) ? "ترنكنج" : "تراي");
            string k = (f.FittingKind ?? "").Trim().ToLowerInvariant();

            if (k == "tee_equal")
                return Math.Abs(f.BranchAngleDeg - 90.0) > 6.0
                    ? string.Format(CultureInfo.InvariantCulture, "حرف T زاوية {0:0}° متساوي {1} {2:0}x{3:0}mm", Math.Abs(f.BranchAngleDeg), cTitle, f.MainWidthMm, f.HeightMm)
                    : string.Format(CultureInfo.InvariantCulture, "حرف T متساوي {0} {1:0}x{2:0}mm", cTitle, f.MainWidthMm, f.HeightMm);
            if (k == "tee_reducing")
                return Math.Abs(f.BranchAngleDeg - 90.0) > 6.0
                    ? string.Format(CultureInfo.InvariantCulture, "حرف T زاوية {0:0}° مسلوب {1} {2:0}->{3:0}x{4:0}mm", Math.Abs(f.BranchAngleDeg), cTitle, f.MainWidthMm, f.BranchWidthMm, f.HeightMm)
                    : string.Format(CultureInfo.InvariantCulture, "حرف T مسلوب {0} {1:0}->{2:0}x{3:0}mm", cTitle, f.MainWidthMm, f.BranchWidthMm, f.HeightMm);
            if (k == "cross_equal")
                return string.Format(CultureInfo.InvariantCulture, "تقاطع + Cross متساوي {0} {1:0}x{2:0}mm", cTitle, f.MainWidthMm, f.HeightMm);
            if (k == "cross_reducing")
                return string.Format(CultureInfo.InvariantCulture, "تقاطع + Cross مسلوب {0} {1:0}->{2:0}x{3:0}mm", cTitle, f.MainWidthMm, f.BranchWidthMm, f.HeightMm);
            if (k == "reducer")
                return string.Format(CultureInfo.InvariantCulture, "مسلوب Reducer {0} {1:0}->{2:0}x{3:0}mm", cTitle, f.MainWidthMm, f.BranchWidthMm, f.HeightMm);
            if (k == "vertical_drop_90")
                return string.Format(CultureInfo.InvariantCulture, "كوع نزول رأسي {0} {1:0}x{2:0}mm ({3:0.##}م)", cTitle, f.MainWidthMm, f.HeightMm, f.ElevationDeltaM);
            if (k == "vertical_rise_90")
                return string.Format(CultureInfo.InvariantCulture, "كوع صعود رأسي {0} {1:0}x{2:0}mm (+{3:0.##}م)", cTitle, f.MainWidthMm, f.HeightMm, Math.Abs(f.ElevationDeltaM));
            if (k.StartsWith("elbow"))
                return string.Format(CultureInfo.InvariantCulture, "كوع أفقي L {0:0}° {1} {2:0}x{3:0}mm (R={4:0.##}W)", Math.Abs(f.BranchAngleDeg > 1.0 ? f.BranchAngleDeg : (k == "elbow_45" ? 45.0 : 90.0)), cTitle, f.MainWidthMm, f.HeightMm, f.BendFactor);
            return string.Format(CultureInfo.InvariantCulture, "كوع أفقي L 90° {0} {1:0}x{2:0}mm", cTitle, f.MainWidthMm, f.HeightMm);
        }

        private static bool TryDetectAndEmitTrayJunction(
            Document doc,
            Database db,
            ShopDynamicNetworkState state,
            ShopRouteRecord mainTray,
            ShopRouteRecord branchTray,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            if (mainTray == null || branchTray == null || branchTray.Vertices.Count < 2 || mainTray.Vertices.Count < 2)
                return false;

            double tolU = Math.Max(0.28, (Math.Max(mainTray.Config.TrayWidthMm, branchTray.Config.TrayWidthMm) / 1000.0) * 0.85) * unitsPerM;

            // Check BOTH ends of branchTray (start->next AND end->prev) so drawing INTO or OUT OF mainTray emits T/L!
            Point2d[] probes = new Point2d[]
            {
                branchTray.Vertices[0],
                branchTray.Vertices[branchTray.Vertices.Count - 1]
            };
            Point2d[] neighbors = new Point2d[]
            {
                branchTray.Vertices[1],
                branchTray.Vertices[branchTray.Vertices.Count - 2]
            };

            double bestDist = double.MaxValue;
            Point2d snapPt = Point2d.Origin;
            Point2d legADir = new Point2d(1.0, 0.0);
            Point2d legBDir = new Point2d(0.0, 1.0);
            double mainSegAngle = 0.0;
            bool isEndpointElbow = false;

            for (int pi = 0; pi < probes.Length; pi++)
            {
                Point2d probe = probes[pi];
                Point2d nbr = neighbors[pi];
                double bLen = probe.GetDistanceTo(nbr);
                if (bLen < 1e-4) continue;
                Point2d bUnit = new Point2d((nbr.X - probe.X) / bLen, (nbr.Y - probe.Y) / bLen);

                for (int i = 0; i < mainTray.Vertices.Count - 1; i++)
                {
                    Point2d a = mainTray.Vertices[i];
                    Point2d b = mainTray.Vertices[i + 1];
                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double lenSq = dx * dx + dy * dy;
                    if (lenSq < 1e-8) continue;
                    double len = Math.Sqrt(lenSq);
                    double rawT = ((probe.X - a.X) * dx + (probe.Y - a.Y) * dy) / lenSq;
                    double t = Math.Max(0.0, Math.Min(1.0, rawT));
                    Point2d proj = new Point2d(a.X + t * dx, a.Y + t * dy);
                    double d = proj.GetDistanceTo(probe);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        snapPt = proj;
                        mainSegAngle = Math.Atan2(dy, dx);
                        legBDir = bUnit;

                        bool atMainStart = (i == 0 && t <= 0.06);
                        bool atMainEnd = (i == mainTray.Vertices.Count - 2 && t >= 0.94);
                        isEndpointElbow = atMainStart || atMainEnd;
                        if (atMainStart)
                            legADir = new Point2d(dx / len, dy / len);
                        else if (atMainEnd)
                            legADir = new Point2d(-dx / len, -dy / len);
                        else
                            legADir = new Point2d(dx / len, dy / len);
                    }
                }
            }

            if (bestDist > tolU) return false;

            // Skip if fitting already recorded right at this point
            for (int fi = 0; fi < state.TrayFittings.Count; fi++)
            {
                ShopTrayFittingRecord ex = state.TrayFittings[fi];
                double dx = ex.X - snapPt.X;
                double dy = ex.Y - snapPt.Y;
                if (Math.Sqrt(dx * dx + dy * dy) <= 0.16 * unitsPerM)
                    return false;
            }

            double branchDirRad = Math.Atan2(legBDir.Y, legBDir.X);
            double mainW = Math.Max(mainTray.Config.TrayWidthMm, branchTray.Config.TrayWidthMm);
            double brW = Math.Min(mainTray.Config.TrayWidthMm, branchTray.Config.TrayWidthMm);
            bool equalW = Math.Abs(mainTray.Config.TrayWidthMm - branchTray.Config.TrayWidthMm) < 5.0;

            ShopTrayFittingRecord tf = new ShopTrayFittingRecord();
            tf.FittingId = "TF_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            tf.CarrierKind = mainTray.Config.CarrierKind;
            tf.MainWidthMm = mainW;
            tf.BranchWidthMm = brW;
            tf.HeightMm = Math.Max(mainTray.Config.TrayHeightMm, branchTray.Config.TrayHeightMm);
            tf.BendFactor = Math.Max(0.25, Math.Min(4.0, mainTray.Config.TrayBendFactor));
            tf.X = snapPt.X;
            tf.Y = snapPt.Y;

            if (isEndpointElbow)
            {
                double dot = Math.Max(-1.0, Math.Min(1.0, legADir.X * legBDir.X + legADir.Y * legBDir.Y));
                double turnRad = Math.PI - Math.Acos(dot); // deflection bend angle (e.g. 90 deg when perpendicular, 45 deg obtuse turn)
                double angDeg = Math.Acos(dot) * (180.0 / Math.PI);
                if (angDeg < 12.0 || angDeg > 168.0) return false;
                tf.FittingKind = Math.Abs(turnRad * (180.0 / Math.PI) - 45.0) <= 12.0 || Math.Abs(angDeg - 135.0) <= 12.0
                    ? "elbow_45"
                    : "elbow_90";
                tf.AngleRad = Math.Atan2(legADir.Y, legADir.X);
                tf.BranchDirRad = branchDirRad;
                tf.BranchAngleDeg = Math.Round(angDeg, 1);
            }
            else
            {
                double relRad = branchDirRad - mainSegAngle;
                while (relRad > Math.PI) relRad -= 2.0 * Math.PI;
                while (relRad < -Math.PI) relRad += 2.0 * Math.PI;
                double absDeg = Math.Abs(relRad) * (180.0 / Math.PI);
                if (absDeg < 12.0 || absDeg > 168.0) return false;

                tf.FittingKind = equalW ? "tee_equal" : "tee_reducing";
                tf.AngleRad = mainSegAngle;
                tf.BranchDirRad = branchDirRad;
                tf.BranchAngleDeg = Math.Round(relRad * (180.0 / Math.PI), 1);
            }
            tf.LabelAr = FormatTrayFittingLabelAr(tf);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                DrawTrayFittingSymbolInDwg(db, ms, tr, tf, unitsPerM, createdIds);
                state.TrayFittings.Add(tf);
                SaveShopStateToDwgNod(db, tr, state);
                tr.Commit();
            }
            return true;
        }

        private static void DrawTrayFittingSymbolInDwg(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            ShopTrayFittingRecord f,
            double unitsPerM,
            List<ObjectId> createdIds)
        {
            if (db == null || ms == null || tr == null || f == null) return;
            string fitLayer = EnsureLayerSafe(db, tr, ShopFittingLayer, 1, "Continuous");
            double halfMainU = Math.Max(0.04, (f.MainWidthMm / 1000.0) * 0.5) * unitsPerM;
            double halfBrU = Math.Max(0.04, (f.BranchWidthMm / 1000.0) * 0.5) * unitsPerM;
            double ca = Math.Cos(f.AngleRad);
            double sa = Math.Sin(f.AngleRad);
            double nx = -sa;
            double ny = ca;

            Func<double, double, Point3d> toWorld = delegate(double lx, double ly)
            {
                return new Point3d(f.X + lx * ca - ly * sa, f.Y + lx * sa + ly * ca, 0.0);
            };

            Point3d lblPos = new Point3d(f.X + nx * (halfMainU + 0.16 * unitsPerM), f.Y + ny * (halfMainU + 0.16 * unitsPerM), 0.0);
            List<Entity> ents = new List<Entity>();
            string k = (f.FittingKind ?? "").Trim().ToLowerInvariant();
            if (k.StartsWith("vertical_"))
            {
                Polyline box = new Polyline();
                box.AddVertexAt(0, new Point2d(toWorld(-halfMainU, -halfMainU).X, toWorld(-halfMainU, -halfMainU).Y), 0, 0, 0);
                box.AddVertexAt(1, new Point2d(toWorld(halfMainU, -halfMainU).X, toWorld(halfMainU, -halfMainU).Y), 0, 0, 0);
                box.AddVertexAt(2, new Point2d(toWorld(halfMainU, halfMainU).X, toWorld(halfMainU, halfMainU).Y), 0, 0, 0);
                box.AddVertexAt(3, new Point2d(toWorld(-halfMainU, halfMainU).X, toWorld(-halfMainU, halfMainU).Y), 0, 0, 0);
                box.Closed = true;
                ents.Add(box);
                ents.Add(new Line(toWorld(-halfMainU, -halfMainU), toWorld(halfMainU, halfMainU)));
                ents.Add(new Line(toWorld(-halfMainU, halfMainU), toWorld(halfMainU, -halfMainU)));
            }
            else if (k.StartsWith("cross"))
            {
                double arm = Math.Max(halfMainU, halfBrU) * 1.45;
                Polyline cBox = new Polyline();
                cBox.AddVertexAt(0, new Point2d(toWorld(-arm, -halfMainU).X, toWorld(-arm, -halfMainU).Y), 0, 0, 0);
                cBox.AddVertexAt(1, new Point2d(toWorld(arm, -halfMainU).X, toWorld(arm, -halfMainU).Y), 0, 0, 0);
                cBox.AddVertexAt(2, new Point2d(toWorld(arm, halfMainU).X, toWorld(arm, halfMainU).Y), 0, 0, 0);
                cBox.AddVertexAt(3, new Point2d(toWorld(-arm, halfMainU).X, toWorld(-arm, halfMainU).Y), 0, 0, 0);
                cBox.Closed = true;
                ents.Add(cBox);
                ents.Add(new Line(toWorld(-halfBrU, -arm), toWorld(-halfBrU, arm)));
                ents.Add(new Line(toWorld(halfBrU, -arm), toWorld(halfBrU, arm)));
            }
            else if (k == "reducer")
            {
                double halfLen = Math.Max(halfMainU, 0.15 * unitsPerM);
                Polyline red = new Polyline();
                red.AddVertexAt(0, new Point2d(toWorld(-halfLen, -halfMainU).X, toWorld(-halfLen, -halfMainU).Y), 0, 0, 0);
                red.AddVertexAt(1, new Point2d(toWorld(halfLen, -halfBrU).X, toWorld(halfLen, -halfBrU).Y), 0, 0, 0);
                red.AddVertexAt(2, new Point2d(toWorld(halfLen, halfBrU).X, toWorld(halfLen, halfBrU).Y), 0, 0, 0);
                red.AddVertexAt(3, new Point2d(toWorld(-halfLen, halfMainU).X, toWorld(-halfLen, halfMainU).Y), 0, 0, 0);
                red.Closed = true;
                ents.Add(red);
            }
            else if (k.StartsWith("elbow"))
            {
                // Non-inverting L-elbow built from two exact radiating leg direction vectors (works at ANY angle 12..168 deg)
                double bAngRad = !double.IsNaN(f.BranchDirRad) && !double.IsInfinity(f.BranchDirRad)
                    ? f.BranchDirRad
                    : (f.AngleRad + (Math.Abs(f.BranchAngleDeg) > 1.0 ? f.BranchAngleDeg : 90.0) * (Math.PI / 180.0));
                Vector2d legA = (!double.IsNaN(f.BranchDirRad) && !double.IsInfinity(f.BranchDirRad))
                    ? new Vector2d(Math.Cos(f.AngleRad), Math.Sin(f.AngleRad))
                    : new Vector2d(-Math.Cos(f.AngleRad), -Math.Sin(f.AngleRad));
                Vector2d legB = new Vector2d(Math.Cos(bAngRad), Math.Sin(bAngRad));
                double halfA = halfMainU;
                double halfB = halfBrU;
                if (legA.X * legB.Y - legA.Y * legB.X < 0.0)
                {
                    Vector2d tmpV = legA; legA = legB; legB = tmpV;
                    double tmpH = halfA; halfA = halfB; halfB = tmpH;
                }

                // Counter-clockwise order: legA -> legB turns left (+cross), so +leftA points INSIDE, -leftA points OUTSIDE;
                // on legB, +rightB = (legB.Y, -legB.X) points INSIDE toward legA, -rightB points OUTSIDE heel
                Vector2d inA = new Vector2d(-legA.Y, legA.X);
                Vector2d inB = new Vector2d(legB.Y, -legB.X);
                double factor = Math.Max(0.25, f.BendFactor);
                double throat = Math.Max(Math.Min(halfA, halfB) * 0.45, Math.Min(halfA, halfB) * factor * 0.65);
                double armA = halfA + throat + 0.06 * unitsPerM;
                double armB = halfB + throat + 0.06 * unitsPerM;

                Point2d center = new Point2d(f.X, f.Y);
                Func<Vector2d, double, Vector2d, double, Point2d> pt2 = delegate(Vector2d dVec, double dl, Vector2d nVec, double nl)
                {
                    return new Point2d(center.X + dVec.X * dl + nVec.X * nl, center.Y + dVec.Y * dl + nVec.Y * nl);
                };

                // Intersect outer rails & inner rails safely for mitered bevel corners
                Point2d outBaseA = center - inA * halfA;
                Point2d outBaseB = center - inB * halfB;
                Point2d inBaseA = center + inA * halfA;
                Point2d inBaseB = center + inB * halfB;

                Point2d outerMiter = Intersect2DLinesOrFallback(outBaseA, legA, outBaseB, legB, center - (inA + inB) * Math.Max(halfA, halfB));
                Point2d innerMiter = Intersect2DLinesOrFallback(inBaseA, legA, inBaseB, legB, center + (inA + inB) * Math.Min(halfA, halfB) * 0.5);

                double dInA = Math.Max(0.0, (innerMiter - inBaseA).DotProduct(legA));
                double dInB = Math.Max(0.0, (innerMiter - inBaseB).DotProduct(legB));
                armA = Math.Max(armA, dInA + throat * 0.6 + 0.05 * unitsPerM);
                armB = Math.Max(armB, dInB + throat * 0.6 + 0.05 * unitsPerM);

                Polyline elb = new Polyline();
                int vIdx = 0;
                elb.AddVertexAt(vIdx++, pt2(legA, armA, inA, -halfA), 0, 0, 0);
                elb.AddVertexAt(vIdx++, outerMiter, 0, 0, 0);
                elb.AddVertexAt(vIdx++, pt2(legB, armB, inB, -halfB), 0, 0, 0);
                elb.AddVertexAt(vIdx++, pt2(legB, armB, inB, halfB), 0, 0, 0);
                elb.AddVertexAt(vIdx++, pt2(legB, dInB + throat * 0.35, inB, halfB), 0, 0, 0);
                elb.AddVertexAt(vIdx++, pt2(legA, dInA + throat * 0.35, inA, halfA), 0, 0, 0);
                elb.AddVertexAt(vIdx++, pt2(legA, armA, inA, halfA), 0, 0, 0);
                elb.Closed = true;
                ents.Add(elb);

                Vector2d outBis = -(legA + legB);
                double bl = outBis.Length;
                if (bl > 1e-4)
                {
                    outBis = outBis / bl;
                    lblPos = new Point3d(f.X + outBis.X * (Math.Max(halfA, halfB) + 0.18 * unitsPerM), f.Y + outBis.Y * (Math.Max(halfA, halfB) + 0.18 * unitsPerM), 0.0);
                }
            }
            else
            {
                // Tee (Equal, Reducing, or ANY custom/open angle): non-inverting right-handed world vector frame!
                double factor = Math.Max(0.25, f.BendFactor);
                double throat = Math.Max(0.04 * unitsPerM, Math.Min(halfMainU, halfBrU) * 0.45 * factor);
                double worldBrAng = (!double.IsNaN(f.BranchDirRad) && !double.IsInfinity(f.BranchDirRad))
                    ? f.BranchDirRad
                    : (f.AngleRad + (Math.Abs(f.BranchAngleDeg) > 1.0 ? f.BranchAngleDeg : 90.0) * (Math.PI / 180.0));

                Vector2d mu = new Vector2d(ca, sa);
                Vector2d mn = new Vector2d(-sa, ca);
                Vector2d bu = new Vector2d(Math.Cos(worldBrAng), Math.Sin(worldBrAng));
                if (bu.DotProduct(mn) < 0.0)
                {
                    // Flip (mu, mn) together -> remains right-handed AND guarantees branch is ALWAYS in +mn half-plane!
                    mu = -mu;
                    mn = -mn;
                }

                double cosT = bu.DotProduct(mu);
                double sinT = Math.Max(0.18, bu.DotProduct(mn));
                Vector2d bLeft = new Vector2d(-bu.Y, bu.X); // points toward -mu side of branch

                // Distances along branch where +/-bLeft branch edges meet main front rail (dot(X-P, mn) = halfMainU)
                double tRight = (halfMainU + halfBrU * cosT) / sinT;
                double tLeft = (halfMainU - halfBrU * cosT) / sinT;
                Point2d center = new Point2d(f.X, f.Y);
                Point2d xRightPt = center + bu * tRight - bLeft * halfBrU;
                Point2d xLeftPt = center + bu * tLeft + bLeft * halfBrU;
                double xRightAlongMain = (xRightPt - center).DotProduct(mu);
                double xLeftAlongMain = (xLeftPt - center).DotProduct(mu);

                double maxSpanX = Math.Max(Math.Abs(xRightAlongMain), Math.Abs(xLeftAlongMain));
                double arm = Math.Max(Math.Max(halfMainU, halfBrU) * 1.45 + throat, maxSpanX + throat + 0.06 * unitsPerM);
                double tipDist = Math.Max(tRight, tLeft) + throat + Math.Max(0.10 * unitsPerM, halfBrU * 0.85);

                Polyline tee = new Polyline();
                int vi = 0;
                Func<Vector2d, double, Vector2d, double, Point2d> addM = delegate(Vector2d uV, double uD, Vector2d nV, double nD)
                {
                    return new Point2d(center.X + uV.X * uD + nV.X * nD, center.Y + uV.Y * uD + nV.Y * nD);
                };

                tee.AddVertexAt(vi++, addM(mu, -arm, mn, -halfMainU), 0, 0, 0);
                tee.AddVertexAt(vi++, addM(mu, arm, mn, -halfMainU), 0, 0, 0);
                tee.AddVertexAt(vi++, addM(mu, arm, mn, halfMainU), 0, 0, 0);
                tee.AddVertexAt(vi++, addM(mu, Math.Min(arm - 0.01 * unitsPerM, xRightAlongMain + throat * 0.55), mn, halfMainU), 0, 0, 0);
                tee.AddVertexAt(vi++, new Point2d(center.X + bu.X * (tRight + throat * 0.55) - bLeft.X * halfBrU, center.Y + bu.Y * (tRight + throat * 0.55) - bLeft.Y * halfBrU), 0, 0, 0);
                tee.AddVertexAt(vi++, new Point2d(center.X + bu.X * tipDist - bLeft.X * halfBrU, center.Y + bu.Y * tipDist - bLeft.Y * halfBrU), 0, 0, 0);
                tee.AddVertexAt(vi++, new Point2d(center.X + bu.X * tipDist + bLeft.X * halfBrU, center.Y + bu.Y * tipDist + bLeft.Y * halfBrU), 0, 0, 0);
                tee.AddVertexAt(vi++, new Point2d(center.X + bu.X * (tLeft + throat * 0.55) + bLeft.X * halfBrU, center.Y + bu.Y * (tLeft + throat * 0.55) + bLeft.Y * halfBrU), 0, 0, 0);
                tee.AddVertexAt(vi++, addM(mu, Math.Max(-arm + 0.01 * unitsPerM, xLeftAlongMain - throat * 0.55), mn, halfMainU), 0, 0, 0);
                tee.AddVertexAt(vi++, addM(mu, -arm, mn, halfMainU), 0, 0, 0);
                tee.Closed = true;
                ents.Add(tee);

                // Place label cleanly on opposite (-mn) side of main tray so it NEVER hits branch or throat!
                lblPos = new Point3d(center.X - mn.X * (halfMainU + 0.16 * unitsPerM), center.Y - mn.Y * (halfMainU + 0.16 * unitsPerM), 0.0);
            }

            DBText lbl = new DBText();
            lbl.TextString = f.LabelAr;
            lbl.Height = 0.08 * unitsPerM;
            lbl.Position = lblPos;
            ents.Add(lbl);

            for (int i = 0; i < ents.Count; i++)
            {
                Entity e = ents[i];
                e.Layer = fitLayer;
                e.ColorIndex = 1;
                ms.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
                AttachShopXData(db, tr, e, ShopFittingRegApp, f.FittingId);
                f.EntityHandles.Add(e.Handle.ToString());
                if (createdIds != null) createdIds.Add(e.ObjectId);
            }
        }

        private static Point2d Intersect2DLinesOrFallback(Point2d pA, Vector2d dirA, Point2d pB, Vector2d dirB, Point2d fallback)
        {
            double det = dirA.X * (-dirB.Y) - dirA.Y * (-dirB.X);
            if (Math.Abs(det) < 1e-6) return fallback;
            double rhsX = pB.X - pA.X;
            double rhsY = pB.Y - pA.Y;
            double t = (rhsX * (-dirB.Y) - rhsY * (-dirB.X)) / det;
            Point2d hit = new Point2d(pA.X + t * dirA.X, pA.Y + t * dirA.Y);
            if (hit.GetDistanceTo(pA) > 4.0 * Math.Max(0.5, pA.GetDistanceTo(pB) + 0.5))
                return fallback;
            return hit;
        }

        private static Dictionary<string, object> ExecuteAddTrayBranch(
            Document doc,
            Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد مفتوحة.");

            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);

            List<Point2d> pts = new List<Point2d>();
            foreach (object pObj in AsListObj(args.ContainsKey("points") ? args["points"] : null))
            {
                List<object> xy = AsListObj(pObj);
                if (xy.Count >= 2)
                    pts.Add(new Point2d(
                        Convert.ToDouble(xy[0], CultureInfo.InvariantCulture),
                        Convert.ToDouble(xy[1], CultureInfo.InvariantCulture)));
            }
            if (pts.Count < 1)
                return Err("add_tray_branch requires at least 1 [x,y] point on/near main tray.");

            ShopRouteRecord mainTray = FindBestShopRouteTarget(db, state, GetStr(args, "main_route_id"), pts[0], null, null);
            if (mainTray == null)
            {
                for (int i = 0; i < state.Routes.Count; i++)
                {
                    if (IsCarrierTrayOrLadder(state.Routes[i].Config.CarrierKind))
                    {
                        mainTray = state.Routes[i];
                        break;
                    }
                }
            }
            if (mainTray == null)
                return Err("لم يتم العثور على حامل كابلات رئيسي (Tray/Ladder) للتفريع منه.");

            double brWidth = Math.Max(50.0, GetDouble(args, "branch_width_mm", GetDouble(args, "tray_width_mm", mainTray.Config.TrayWidthMm)));
            double heightMm = Math.Max(25.0, GetDouble(args, "tray_height_mm", mainTray.Config.TrayHeightMm));
            double? reqAngleDegOpt = GetNullableDouble(args, "branch_angle_deg");
            double bendFactor = Math.Max(0.25, Math.Min(4.0, GetDouble(args, "tray_bend_factor", GetDouble(args, "throat_factor", mainTray.Config.TrayBendFactor))));
            string rawKind = (GetStr(args, "fitting_kind") ?? "").Trim().ToLowerInvariant();
            bool isElbowBranch = rawKind.StartsWith("elbow") || rawKind == "l_bend" || rawKind == "l";

            // Snap first point onto mainTray centerline (allow endpoint snap when making an L-bend)
            double mainAngle = 0.0;
            Point2d snapStart = pts[0];
            double bestD = double.MaxValue;
            double tMin = isElbowBranch ? 0.0 : 0.05;
            double tMax = isElbowBranch ? 1.0 : 0.95;
            for (int i = 0; i < mainTray.Vertices.Count - 1; i++)
            {
                Point2d a = mainTray.Vertices[i];
                Point2d b = mainTray.Vertices[i + 1];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;
                double t = lenSq > 1e-12 ? ((pts[0].X - a.X) * dx + (pts[0].Y - a.Y) * dy) / lenSq : 0.0;
                t = Math.Max(tMin, Math.Min(tMax, t));
                Point2d proj = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = proj.GetDistanceTo(pts[0]);
                if (d < bestD)
                {
                    bestD = d;
                    snapStart = proj;
                    mainAngle = Math.Atan2(dy, dx);
                }
            }
            pts[0] = snapStart;

            double resolvedAngleDeg = 90.0;
            if (pts.Count == 1)
            {
                double angDeg = reqAngleDegOpt ?? (rawKind == "elbow_45" ? 45.0 : 90.0);
                double lenU = Math.Max(0.5, GetDouble(args, "branch_length_m", 2.0)) * unitsPerM;
                double rad = mainAngle + angDeg * (Math.PI / 180.0);
                pts.Add(new Point2d(snapStart.X + Math.Cos(rad) * lenU, snapStart.Y + Math.Sin(rad) * lenU));
                resolvedAngleDeg = angDeg;
            }
            else
            {
                Vector2d dir = pts[1] - snapStart;
                double lenU = dir.Length;
                if (lenU < 1e-4) lenU = 1.5 * unitsPerM;
                double rawWorldAng = Math.Atan2(dir.Y, dir.X);
                double relRad = rawWorldAng - mainAngle;
                while (relRad > Math.PI) relRad -= 2.0 * Math.PI;
                while (relRad < -Math.PI) relRad += 2.0 * Math.PI;
                double sideSign = relRad >= 0.0 ? 1.0 : -1.0;
                if (reqAngleDegOpt.HasValue && Math.Abs(reqAngleDegOpt.Value) > 1.0)
                {
                    double targetAbs = Math.Min(165.0, Math.Max(10.0, Math.Abs(reqAngleDegOpt.Value)));
                    double usedSignedDeg = (reqAngleDegOpt.Value < 0.0 ? -1.0 : sideSign) * targetAbs;
                    double worldTarget = mainAngle + usedSignedDeg * (Math.PI / 180.0);
                    pts[1] = new Point2d(snapStart.X + Math.Cos(worldTarget) * lenU, snapStart.Y + Math.Sin(worldTarget) * lenU);
                    resolvedAngleDeg = usedSignedDeg;
                }
                else
                {
                    resolvedAngleDeg = Math.Round(relRad * (180.0 / Math.PI), 1);
                    if (Math.Abs(resolvedAngleDeg) < 10.0) resolvedAngleDeg = 90.0 * sideSign;
                }
            }

            ShopRouteRecord branch = new ShopRouteRecord();
            branch.RouteId = "TBR_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            branch.CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            branch.Config = mainTray.Config.Clone();
            branch.Config.RouteId = branch.RouteId;
            branch.Config.TrayWidthMm = brWidth;
            branch.Config.TrayHeightMm = heightMm;
            branch.Config.TrayBendFactor = bendFactor;
            branch.Config.CustomElbowRadius = false;
            branch.Config.CircuitName = GetStr(args, "circuit_name") ?? (mainTray.Config.CircuitName + (isElbowBranch ? "-L" : "-T"));
            branch.Vertices = pts;
            if (!isElbowBranch && rawKind != "reducer")
            {
                double sinAbs = Math.Max(0.35, Math.Abs(Math.Sin(resolvedAngleDeg * (Math.PI / 180.0))));
                branch.VisualTrimStartU = ((mainTray.Config.TrayWidthMm / 1000.0) * 0.5 * unitsPerM) / sinAbs;
            }

            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            MaterializeShopRouteInDwg(doc, branch, true, false, created, erased, false);

            bool equalW = Math.Abs(mainTray.Config.TrayWidthMm - brWidth) < 5.0;
            string reqKind = rawKind;
            if (isElbowBranch)
            {
                reqKind = Math.Abs(Math.Abs(resolvedAngleDeg) - 45.0) <= 10.0 ? "elbow_45" : "elbow_90";
            }
            else if (string.IsNullOrEmpty(reqKind) || reqKind == "tee" || reqKind == "t")
            {
                reqKind = equalW ? "tee_equal" : "tee_reducing";
            }

            double brDirWorld = pts.Count >= 2
                ? Math.Atan2(pts[1].Y - snapStart.Y, pts[1].X - snapStart.X)
                : (mainAngle + resolvedAngleDeg * (Math.PI / 180.0));

            double fitAngleRad = mainAngle;
            if (isElbowBranch && mainTray.Vertices.Count >= 2)
            {
                // Point legADir AWAY from the junction along mainTray
                if (snapStart.GetDistanceTo(mainTray.Vertices[0]) <= 0.12 * unitsPerM)
                {
                    Point2d dV = mainTray.Vertices[1];
                    fitAngleRad = Math.Atan2(dV.Y - mainTray.Vertices[0].Y, dV.X - mainTray.Vertices[0].X);
                }
                else
                {
                    fitAngleRad = mainAngle + Math.PI;
                }
            }

            ShopTrayFittingRecord tf = new ShopTrayFittingRecord();
            tf.FittingId = "TF_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            tf.FittingKind = reqKind;
            tf.CarrierKind = mainTray.Config.CarrierKind;
            tf.MainWidthMm = Math.Max(mainTray.Config.TrayWidthMm, brWidth);
            tf.BranchWidthMm = Math.Min(mainTray.Config.TrayWidthMm, brWidth);
            tf.HeightMm = heightMm;
            tf.BranchAngleDeg = resolvedAngleDeg;
            tf.BranchDirRad = brDirWorld;
            tf.BendFactor = bendFactor;
            tf.X = snapStart.X;
            tf.Y = snapStart.Y;
            tf.AngleRad = fitAngleRad;
            tf.LabelAr = FormatTrayFittingLabelAr(tf);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                DrawTrayFittingSymbolInDwg(db, ms, tr, tf, unitsPerM, created);
                state = GetOrLoadShopState(db);
                state.TrayFittings.Add(tf);
                SaveShopStateToDwgNod(db, tr, state);
                tr.Commit();
            }

            Dictionary<string, object> boqOut = UpsertShopBoqTable(doc, created, erased, false);
            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Add Tray Branch (" + tf.LabelAr + ")",
                CreatedIds = created,
                ErasedIds = erased
            });

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "branch_route_id", branch.RouteId },
                { "fitting_id", tf.FittingId },
                { "fitting_kind", tf.FittingKind },
                { "branch_angle_deg", Math.Round(tf.BranchAngleDeg, 2) },
                { "bend_factor", Math.Round(tf.BendFactor, 3) },
                { "fitting_label_ar", tf.LabelAr },
                { "boq", boqOut }
            };
        }

        private static Dictionary<string, object> ExecuteAddTrayVerticalDrop(
            Document doc,
            Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد مفتوحة.");

            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);

            double deltaM = GetDouble(args, "elevation_delta_m", -1.50);
            if (Math.Abs(deltaM) < 0.05) deltaM = -1.50;
            bool transitionBack = GetBool(args, "transition_back_horizontal", false);

            Point2d pt = Point2d.Origin;
            if (args.ContainsKey("x") && args.ContainsKey("y"))
                pt = new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0));

            ShopRouteRecord route = FindBestShopRouteTarget(db, state, GetStr(args, "route_id"), pt, GetStr(args, "panel_name"), GetStr(args, "circuit_name"));
            if (route == null && state.Routes.Count > 0)
            {
                for (int i = 0; i < state.Routes.Count; i++)
                {
                    if (IsCarrierTrayOrLadder(state.Routes[i].Config.CarrierKind))
                    {
                        route = state.Routes[i];
                        break;
                    }
                }
            }
            if (route != null && !args.ContainsKey("x") && route.Vertices.Count > 0)
                pt = route.Vertices[route.Vertices.Count - 1];

            double trayW = route != null ? route.Config.TrayWidthMm : GetDouble(args, "tray_width_mm", 300.0);
            double trayH = route != null ? route.Config.TrayHeightMm : GetDouble(args, "tray_height_mm", 50.0);
            string carrierKind = route != null ? route.Config.CarrierKind : (GetStr(args, "carrier_kind") ?? "tray");

            int bendCount = transitionBack ? 2 : 1;
            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();
            List<string> fitIds = new List<string>();
            string primaryLabel = "";

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                for (int bi = 0; bi < bendCount; bi++)
                {
                    ShopTrayFittingRecord tf = new ShopTrayFittingRecord();
                    tf.FittingId = "TFV_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    tf.FittingKind = deltaM < 0 ? "vertical_drop_90" : "vertical_rise_90";
                    tf.CarrierKind = carrierKind;
                    tf.MainWidthMm = trayW;
                    tf.BranchWidthMm = trayW;
                    tf.HeightMm = trayH;
                    tf.ElevationDeltaM = Math.Round(deltaM, 3);
                    tf.X = pt.X;
                    tf.Y = pt.Y;
                    tf.AngleRad = 0.0;
                    tf.LabelAr = FormatTrayFittingLabelAr(tf);
                    if (bi == 0)
                    {
                        primaryLabel = tf.LabelAr;
                        DrawTrayFittingSymbolInDwg(db, ms, tr, tf, unitsPerM, created);
                    }
                    state.TrayFittings.Add(tf);
                    fitIds.Add(tf.FittingId);
                }

                if (route != null)
                {
                    route.VerticalTrayRunM = Math.Round(route.VerticalTrayRunM + Math.Abs(deltaM), 3);
                    route.TotalVerticalDropM = Math.Round(route.TotalVerticalDropM + Math.Abs(deltaM), 3);
                    route.TotalConductorRunM = Math.Round(route.TotalConductorRunM + Math.Abs(deltaM), 3);
                }

                SaveShopStateToDwgNod(db, tr, state);
                tr.Commit();
            }

            Dictionary<string, object> boqOut = UpsertShopBoqTable(doc, created, erased, false);
            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Vertical Tray Drop (" + deltaM.ToString("0.##", CultureInfo.InvariantCulture) + "m)",
                CreatedIds = created,
                ErasedIds = erased
            });

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "fitting_ids", fitIds.ToArray() },
                { "fitting_label_ar", primaryLabel },
                { "vertical_tray_m_added", Math.Round(Math.Abs(deltaM), 3) },
                { "elbows_added", bendCount },
                { "boq", boqOut }
            };
        }

        // ==================== Support Hardware Calculator (Threaded Rods, Fischer Anchors, Unistrut, Nuts) ====================

        internal static void ComputeRouteSupportHardware(ShopRouteRecord r)
        {
            if (r == null) return;
            r.HangerStationsCount = 0;
            r.ThreadedRodPiecesCount = 0;
            r.ThreadedRodTotalM = 0.0;
            r.FischerAnchorsCount = 0;
            r.UnistrutChannelTotalM = 0.0;
            r.NutsAndWashersSetsCount = 0;

            if (r.Config == null || !r.Config.IncludeSupportHardwareInBoq) return;
            if (string.Equals(r.Config.InstallationType, "buried", StringComparison.OrdinalIgnoreCase)) return;
            string ck = (r.Config.CarrierKind ?? "conduit").Trim().ToLowerInvariant();
            if (ck == "direct_cable") return;
            if (r.TotalHorizontalM <= 0.25) return;

            int stations = Math.Max(1, (int)Math.Ceiling(r.TotalHorizontalM / Math.Max(0.40, r.Config.ClampSpacingM)));
            bool isTrayOrLadder = IsCarrierTrayOrLadder(ck);
            bool isParallelBankPrimary = !string.IsNullOrEmpty(r.BankId) && r.BankTotalLanes > 1 && r.BankLaneIndex == 0;
            bool isParallelBankSecondary = !string.IsNullOrEmpty(r.BankId) && r.BankTotalLanes > 1 && r.BankLaneIndex > 0;

            if (isTrayOrLadder || isParallelBankPrimary)
            {
                double rodLenEachM = Math.Max(0.25, r.Config.SlabHeightM - r.Config.MountElevationM + 0.15);
                r.HangerStationsCount = stations;
                r.ThreadedRodPiecesCount = stations * 2;
                r.ThreadedRodTotalM = Math.Round(r.ThreadedRodPiecesCount * rodLenEachM, 2);
                r.FischerAnchorsCount = stations * 2;

                double spanWidthM = isTrayOrLadder
                    ? (Math.Max(50.0, r.Config.TrayWidthMm) / 1000.0 + 0.15)
                    : ((r.BankTotalLanes - 1) * Math.Max(0.03, r.BankSpacingM) + (r.Config.ConduitDiameterMm / 1000.0) + 0.15);
                r.UnistrutChannelTotalM = Math.Round(stations * spanWidthM, 2);
                r.NutsAndWashersSetsCount = stations * 4;
            }
            else if (isParallelBankSecondary)
            {
                // Shared trapeze hanger & threaded rods already tallied on lane 0
                return;
            }
            else
            {
                // Single conduit saddle clamp + 2 Fischer plugs & screws per support
                int clamps = Math.Max(1, r.TotalClamps > 0 ? r.TotalClamps : stations);
                r.HangerStationsCount = clamps;
                r.FischerAnchorsCount = clamps * 2;
            }
        }

        // ==================== Auto Offset + Fillet Trunk to Lamps & Native CAD Line Converter ====================

        internal static List<ShopRouteRecord> ExecuteOffsetAndFilletToLamps(
            Document doc,
            Point2d axisStart,
            Point2d axisEnd,
            List<Point2d> lampPts,
            double offsetDistM,
            ShopRouteConfig baseCfg,
            out string statusMsg)
        {
            List<ShopRouteRecord> generated = new List<ShopRouteRecord>();
            statusMsg = "";
            if (doc == null || doc.Database == null || lampPts == null || lampPts.Count == 0)
            {
                statusMsg = "لم يتم تحديد كشافات لعمل أوفست وفيليت لها.";
                return generated;
            }
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            double dx = axisEnd.X - axisStart.X;
            double dy = axisEnd.Y - axisStart.Y;
            double axLen = Math.Sqrt(dx * dx + dy * dy);
            if (axLen < 1e-4 * unitsPerM)
            {
                statusMsg = "طول خط المحور قصير جداً.";
                return generated;
            }
            double ux = dx / axLen, uy = dy / axLen;
            double nx = -uy, ny = ux;

            // Project all lamps into (along axis tU, signed perp sU) and cluster parallel offset lanes
            List<KeyValuePair<double, Point2d>> posSide = new List<KeyValuePair<double, Point2d>>();
            List<KeyValuePair<double, Point2d>> negSide = new List<KeyValuePair<double, Point2d>>();
            List<KeyValuePair<double, Point2d>> centerLamps = new List<KeyValuePair<double, Point2d>>();
            double centerTolU = Math.Max(0.18, Math.Abs(offsetDistM) * 0.45) * unitsPerM;

            for (int i = 0; i < lampPts.Count; i++)
            {
                Point2d lp = lampPts[i];
                double vx = lp.X - axisStart.X, vy = lp.Y - axisStart.Y;
                double tU = vx * ux + vy * uy;
                double sU = vx * nx + vy * ny;
                if (Math.Abs(sU) <= centerTolU || Math.Abs(offsetDistM) < 1e-4)
                    centerLamps.Add(new KeyValuePair<double, Point2d>(tU, lp));
                else if (sU > 0.0)
                    posSide.Add(new KeyValuePair<double, Point2d>(tU, lp));
                else
                    negSide.Add(new KeyValuePair<double, Point2d>(tU, lp));
            }

            List<List<KeyValuePair<double, Point2d>>> laneGroups = new List<List<KeyValuePair<double, Point2d>>>();
            List<double> laneSignedOffsetsU = new List<double>();
            double offU = Math.Abs(offsetDistM) * unitsPerM;

            if (centerLamps.Count > 0)
            {
                laneGroups.Add(centerLamps);
                laneSignedOffsetsU.Add(0.0);
            }
            if (posSide.Count > 0)
            {
                laneGroups.Add(posSide);
                laneSignedOffsetsU.Add(offU);
            }
            if (negSide.Count > 0)
            {
                laneGroups.Add(negSide);
                laneSignedOffsetsU.Add(-offU);
            }

            List<ObjectId> allCreated = new List<ObjectId>();
            List<ObjectId> allErased = new List<ObjectId>();
            ShopRouteConfig cfgBase = (baseCfg ?? ShopRouteConfig.CreateDefault()).Clone();

            for (int li = 0; li < laneGroups.Count; li++)
            {
                List<KeyValuePair<double, Point2d>> grp = laneGroups[li];
                grp.Sort(delegate(KeyValuePair<double, Point2d> a, KeyValuePair<double, Point2d> b) { return a.Key.CompareTo(b.Key); });
                double sOff = laneSignedOffsetsU[li];

                if (Math.Abs(sOff) < 1e-4)
                {
                    // Centerline straight route through every center lamp
                    List<Point2d> verts = new List<Point2d>();
                    List<ShopBoxNodeRecord> boxes = new List<ShopBoxNodeRecord>();
                    for (int k = 0; k < grp.Count; k++)
                    {
                        Point2d lp = grp[k].Value;
                        verts.Add(lp);
                        ShopBoxNodeRecord bx = new ShopBoxNodeRecord();
                        bx.BoxId = Guid.NewGuid().ToString("N").Substring(0, 6);
                        bx.BoxKind = "lamp_box";
                        bx.BoxLabelAr = DefaultBoxLabelAr("lamp_box");
                        bx.X = lp.X;
                        bx.Y = lp.Y;
                        bx.AngleRad = 0.0;
                        bx.VerticalDropM = ComputeVerticalDropForNodeM(cfgBase, "lamp_box");
                        boxes.Add(bx);
                    }
                    if (verts.Count >= 2)
                    {
                        ShopRouteRecord rr = CommitShopRouteFromUI(doc, cfgBase, verts, boxes);
                        generated.Add(rr);
                    }
                    continue;
                }

                // Parallel offset trunk line at sOff + clean 90-degree filleted peel-off branch to each lamp!
                double minT = Math.Min(0.0, grp[0].Key);
                double maxT = Math.Max(axLen, grp[grp.Count - 1].Key);
                if (grp.Count >= 1)
                {
                    Point2d trunkA = new Point2d(axisStart.X + ux * grp[0].Key + nx * sOff, axisStart.Y + uy * grp[0].Key + ny * sOff);
                    Point2d trunkB = new Point2d(axisStart.X + ux * grp[grp.Count - 1].Key + nx * sOff, axisStart.Y + uy * grp[grp.Count - 1].Key + ny * sOff);
                    if (trunkA.GetDistanceTo(trunkB) > 0.05 * unitsPerM && grp.Count >= 2)
                    {
                        List<Point2d> tVerts = new List<Point2d> { trunkA, trunkB };
                        List<ShopBoxNodeRecord> tBoxes = new List<ShopBoxNodeRecord>();
                        for (int k = 0; k < grp.Count; k++)
                        {
                            Point2d tp = new Point2d(axisStart.X + ux * grp[k].Key + nx * sOff, axisStart.Y + uy * grp[k].Key + ny * sOff);
                            if (k > 0 && k < grp.Count - 1)
                            {
                                ShopBoxNodeRecord jb = new ShopBoxNodeRecord();
                                jb.BoxId = Guid.NewGuid().ToString("N").Substring(0, 6);
                                jb.BoxKind = "junction_box";
                                jb.BoxLabelAr = DefaultBoxLabelAr("junction_box");
                                jb.X = tp.X;
                                jb.Y = tp.Y;
                                jb.VerticalDropM = ComputeVerticalDropForNodeM(cfgBase, "junction_box");
                                tBoxes.Add(jb);
                            }
                        }
                        ShopRouteRecord trunkR = CommitShopRouteFromUI(doc, cfgBase, tVerts, tBoxes);
                        generated.Add(trunkR);
                    }

                    // Each lamp gets a crisp perpendicular filleted stub from trunk point tp -> lamp center lp
                    for (int k = 0; k < grp.Count; k++)
                    {
                        Point2d tp = new Point2d(axisStart.X + ux * grp[k].Key + nx * sOff, axisStart.Y + uy * grp[k].Key + ny * sOff);
                        Point2d lp = grp[k].Value;
                        if (tp.GetDistanceTo(lp) <= 0.04 * unitsPerM) continue;

                        List<Point2d> brVerts = new List<Point2d>();
                        if (k == 0 && grp.Count == 1)
                            brVerts.Add(axisStart);
                        brVerts.Add(tp);
                        brVerts.Add(lp);

                        ShopBoxNodeRecord lBox = new ShopBoxNodeRecord();
                        lBox.BoxId = Guid.NewGuid().ToString("N").Substring(0, 6);
                        lBox.BoxKind = "lamp_box";
                        lBox.BoxLabelAr = DefaultBoxLabelAr("lamp_box");
                        lBox.X = lp.X;
                        lBox.Y = lp.Y;
                        lBox.AngleRad = 0.0;
                        lBox.VerticalDropM = ComputeVerticalDropForNodeM(cfgBase, "lamp_box");

                        ShopRouteRecord brR = CommitShopRouteFromUI(doc, cfgBase, brVerts, new List<ShopBoxNodeRecord> { lBox });
                        generated.Add(brR);
                    }
                }
            }

            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم توليد {0} مسار بأوفست {1:0.##}م + فيليت وتوصيل {2} كشاف ببوكسات اللمبات وحساب الكميات.",
                generated.Count, Math.Abs(offsetDistM), lampPts.Count);
            return generated;
        }

        private static Dictionary<string, object> ExecuteOffsetAndFilletToLampsAction(Document doc, Dictionary<string, object> args)
        {
            double unitsPerM = GetShopUnitsPerMeters(doc.Database);
            double offM = GetDouble(args, "offset_m", 0.35);
            ShopRouteConfig cfg = DictToShopConfig(args);
            List<Point2d> lPts = new List<Point2d>();
            foreach (object po in AsListObj(args.ContainsKey("lamp_points") ? args["lamp_points"] : null))
            {
                List<object> xy = AsListObj(po);
                if (xy.Count >= 2)
                    lPts.Add(new Point2d(Convert.ToDouble(xy[0], CultureInfo.InvariantCulture), Convert.ToDouble(xy[1], CultureInfo.InvariantCulture)));
            }
            if (lPts.Count < 2)
                return Err("offset_fillet_lamps requires at least 2 lamp_points.");
            double sumX = 0.0, sumY = 0.0, minX = double.MaxValue, maxX = double.MinValue;
            for (int i = 0; i < lPts.Count; i++)
            {
                sumX += lPts[i].X; sumY += lPts[i].Y;
                if (lPts[i].X < minX) minX = lPts[i].X;
                if (lPts[i].X > maxX) maxX = lPts[i].X;
            }
            Point2d a = new Point2d(minX, sumY / lPts.Count);
            Point2d b = new Point2d(maxX, sumY / lPts.Count);
            if (args.ContainsKey("axis_start") && args.ContainsKey("axis_end"))
            {
                List<object> sL = AsListObj(args["axis_start"]);
                List<object> eL = AsListObj(args["axis_end"]);
                if (sL.Count >= 2 && eL.Count >= 2)
                {
                    a = new Point2d(Convert.ToDouble(sL[0], CultureInfo.InvariantCulture), Convert.ToDouble(sL[1], CultureInfo.InvariantCulture));
                    b = new Point2d(Convert.ToDouble(eL[0], CultureInfo.InvariantCulture), Convert.ToDouble(eL[1], CultureInfo.InvariantCulture));
                }
            }
            string msg;
            List<ShopRouteRecord> routes = ExecuteOffsetAndFilletToLamps(doc, a, b, lPts, offM, cfg, out msg);
            return new Dictionary<string, object> { { "ok", routes.Count > 0 }, { "routes_created", routes.Count }, { "message", msg } };
        }

        // Convert selected native AutoCAD Lines/Polylines/Fillets/Offsets directly into tracked Shop Routes + BOQ
        internal static int ConvertCadSelectionToShopRoutes(
            Document doc,
            ObjectId[] entIds,
            ShopRouteConfig baseCfg,
            out string statusMsg)
        {
            statusMsg = "";
            if (doc == null || doc.Database == null || entIds == null || entIds.Length == 0)
            {
                statusMsg = "لم يتم تحديد أي خطوط أو بولي لاين لتحويلها.";
                return 0;
            }
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            double joinTol = 0.045 * unitsPerM;

            List<List<Point2d>> polylinesRaw = new List<List<Point2d>>();
            List<List<double>> bulgesRaw = new List<List<double>>();
            List<Point2d[]> segList = new List<Point2d[]>();
            List<double> segBulgeList = new List<double>();
            List<ObjectId> eraseAfter = new List<ObjectId>();

            ShopDynamicNetworkState existingState = GetOrLoadShopState(db);
            HashSet<string> activeSpanHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingState != null && existingState.Routes != null)
            {
                for (int ri = 0; ri < existingState.Routes.Count; ri++)
                {
                    ShopRouteRecord rr = existingState.Routes[ri];
                    if (rr.SpanHandles == null) continue;
                    for (int si = 0; si < rr.SpanHandles.Count; si++)
                        activeSpanHandles.Add(rr.SpanHandles[si]);
                }
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                for (int i = 0; i < entIds.Length; i++)
                {
                    Entity ent = tr.GetObject(entIds[i], OpenMode.ForRead, false) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    // Skip ALREADY-tracked Shop route spans & boxes (allow untracked/copied CAD polylines) & architectural A- walls
                    if (activeSpanHandles.Contains(ent.Handle.ToString()) || ReadShopXData(ent, ShopBoxRegApp) != null) continue;
                    string lyr = (ent.Layer ?? "").ToUpperInvariant();
                    if (lyr.StartsWith("A-")) continue;

                    if (ent is Polyline)
                    {
                        Polyline pl = (Polyline)ent;
                        if (pl.NumberOfVertices >= 2)
                        {
                            List<double> bgs = null;
                            List<Point2d> verts = ExtractEditableSpineFromSpanPolyline(pl, unitsPerM, out bgs);
                            if (verts.Count >= 2)
                            {
                                polylinesRaw.Add(verts);
                                bulgesRaw.Add(bgs ?? new List<double>());
                                eraseAfter.Add(ent.ObjectId);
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
                            segList.Add(new Point2d[] { p1, p2 });
                            segBulgeList.Add(0.0);
                            eraseAfter.Add(ent.ObjectId);
                        }
                    }
                    else if (ent is Arc)
                    {
                        Arc arc = (Arc)ent;
                        Point2d p1 = new Point2d(arc.StartPoint.X, arc.StartPoint.Y);
                        Point2d p2 = new Point2d(arc.EndPoint.X, arc.EndPoint.Y);
                        if (p1.GetDistanceTo(p2) > 0.01 * unitsPerM)
                        {
                            double b = Math.Tan(arc.TotalAngle * 0.25) * (arc.Normal.Z < 0 ? -1.0 : 1.0);
                            segList.Add(new Point2d[] { p1, p2 });
                            segBulgeList.Add(b);
                            eraseAfter.Add(ent.ObjectId);
                        }
                    }
                    else if (ent is Spline)
                    {
                        Curve cv = (Curve)ent;
                        double tl = 0.0;
                        try { tl = cv.GetDistanceAtParameter(cv.EndParam); } catch { tl = 0.0; }
                        if (tl > 0.02 * unitsPerM)
                        {
                            int segs = Math.Max(6, Math.Min(36, (int)Math.Ceiling(tl / Math.Max(0.5 * unitsPerM, 1e-3))));
                            List<Point2d> spPts = new List<Point2d>();
                            List<double> spBgs = new List<double>();
                            for (int si = 0; si <= segs; si++)
                            {
                                Point3d p = cv.GetPointAtDist(Math.Min(tl, (tl * si) / segs));
                                spPts.Add(new Point2d(p.X, p.Y));
                                spBgs.Add(0.0);
                            }
                            if (spPts.Count >= 2)
                            {
                                polylinesRaw.Add(spPts);
                                bulgesRaw.Add(spBgs);
                                eraseAfter.Add(ent.ObjectId);
                            }
                        }
                    }
                }
                tr.Commit();
            }

            // Chain connected Lines/Arcs into continuous multi-vertex paths preserving Bulges
            bool[] used = new bool[segList.Count];
            for (int i = 0; i < segList.Count; i++)
            {
                if (used[i]) continue;
                used[i] = true;
                List<Point2d> chain = new List<Point2d> { segList[i][0], segList[i][1] };
                List<double> chainBgs = new List<double> { segBulgeList[i], 0.0 };
                bool grew = true;
                while (grew)
                {
                    grew = false;
                    Point2d tail = chain[chain.Count - 1];
                    Point2d head = chain[0];
                    for (int j = 0; j < segList.Count; j++)
                    {
                        if (used[j]) continue;
                        Point2d a = segList[j][0];
                        Point2d b = segList[j][1];
                        double jb = segBulgeList[j];
                        if (a.GetDistanceTo(tail) <= joinTol)
                        {
                            chainBgs[chainBgs.Count - 1] = jb;
                            chain.Add(b); chainBgs.Add(0.0); used[j] = true; grew = true; break;
                        }
                        if (b.GetDistanceTo(tail) <= joinTol)
                        {
                            chainBgs[chainBgs.Count - 1] = -jb;
                            chain.Add(a); chainBgs.Add(0.0); used[j] = true; grew = true; break;
                        }
                        if (b.GetDistanceTo(head) <= joinTol)
                        {
                            chain.Insert(0, a); chainBgs.Insert(0, jb); used[j] = true; grew = true; break;
                        }
                        if (a.GetDistanceTo(head) <= joinTol)
                        {
                            chain.Insert(0, b); chainBgs.Insert(0, -jb); used[j] = true; grew = true; break;
                        }
                    }
                }
                if (chain.Count >= 2)
                {
                    polylinesRaw.Add(chain);
                    bulgesRaw.Add(chainBgs);
                }
            }

            if (polylinesRaw.Count == 0)
            {
                statusMsg = "لم يتم العثور على خطوط أو بولي لاين جديدة صالحة للتحويل ضمن العناصر المختارة (تأكد أن الخط المختار ليس مسار شوب مسجل مسبقاً أو طبقة معمارية A-).";
                return 0;
            }

            // Collect scene luminaires/switches once using RXClass pre-filter (zero lag on 87k+ entities!)
            List<Point2d> lampCenters = new List<Point2d>();
            List<Point2d> switchCenters = new List<Point2d>();
            Autodesk.AutoCAD.Runtime.RXClass blockRx = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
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
                    if (oc == null || (!oc.IsDerivedFrom(blockRx) && !oc.IsDerivedFrom(circRx))) continue;
                    Entity e = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                    if (e == null || e.IsErased) continue;
                    string lyr = (e.Layer ?? "").ToUpperInvariant();
                    if (lyr == "E-LTG-FIXT")
                    {
                        if (e is Circle) lampCenters.Add(new Point2d(((Circle)e).Center.X, ((Circle)e).Center.Y));
                        else if (e is BlockReference)
                        {
                            try
                            {
                                Extents3d ex = ((BlockReference)e).GeometricExtents;
                                lampCenters.Add(new Point2d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5, (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5));
                            }
                            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ConvertLampEx", ex); }
                        }
                    }
                    else if (lyr == "E-LTG-SW" && e is BlockReference)
                    {
                        Point3d sp = ((BlockReference)e).Position;
                        switchCenters.Add(new Point2d(sp.X, sp.Y));
                    }
                }
                tr.Commit();
            }

            // Remove original temporary CAD lines cleanly before drawing weighted Shop Conduits
            if (eraseAfter.Count > 0)
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    for (int ei = 0; ei < eraseAfter.Count; ei++)
                    {
                        Entity ent = tr.GetObject(eraseAfter[ei], OpenMode.ForWrite, false) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    tr.Commit();
                }
            }

            int createdCount = 0;
            ShopRouteConfig cfg = (baseCfg ?? ShopRouteConfig.CreateDefault()).Clone();
            double attachTolU = 0.28 * unitsPerM;

            bool finalUpdateBoq = cfg.AutoUpdateBoqOnDraw;
            for (int pi = 0; pi < polylinesRaw.Count; pi++)
            {
                List<Point2d> verts = polylinesRaw[pi];
                List<double> bgs = pi < bulgesRaw.Count ? bulgesRaw[pi] : null;
                List<ShopBoxNodeRecord> boxes = new List<ShopBoxNodeRecord>();
                for (int li = 0; li < lampCenters.Count; li++)
                {
                    Point2d lc = lampCenters[li];
                    if (IsPointNearPolylineVerts(verts, lc, attachTolU))
                    {
                        boxes.Add(new ShopBoxNodeRecord
                        {
                            BoxId = Guid.NewGuid().ToString("N").Substring(0, 6),
                            BoxKind = "lamp_box",
                            BoxLabelAr = DefaultBoxLabelAr("lamp_box"),
                            X = lc.X,
                            Y = lc.Y,
                            AngleRad = 0.0,
                            VerticalDropM = ComputeVerticalDropForNodeM(cfg, "lamp_box")
                        });
                    }
                }
                for (int si = 0; si < switchCenters.Count; si++)
                {
                    Point2d sc = switchCenters[si];
                    if (IsPointNearPolylineVerts(verts, sc, attachTolU))
                    {
                        boxes.Add(new ShopBoxNodeRecord
                        {
                            BoxId = Guid.NewGuid().ToString("N").Substring(0, 6),
                            BoxKind = "switch_box",
                            BoxLabelAr = DefaultBoxLabelAr("switch_box"),
                            X = sc.X,
                            Y = sc.Y,
                            VerticalDropM = ComputeVerticalDropForNodeM(cfg, "switch_box")
                        });
                    }
                }

                ShopRouteConfig perCfg = cfg.Clone();
                perCfg.AutoUpdateBoqOnDraw = (pi == polylinesRaw.Count - 1) && finalUpdateBoq;
                CommitShopRouteFromUI(doc, perCfg, verts, boxes, bgs);
                createdCount++;
            }

            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم تحويل {0} مسار من الخطوط/الأوفست والمنحنيات إلى شوب دروينج كامل بخصائص المسار والحصر.",
                createdCount);
            return createdCount;
        }

        private static bool IsPointNearPolylineVerts(List<Point2d> verts, Point2d pt, double tolU)
        {
            for (int i = 0; i < verts.Count - 1; i++)
            {
                Point2d a = verts[i], b = verts[i + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
                if (l2 < 1e-8) continue;
                double t = Math.Max(0.0, Math.Min(1.0, ((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / l2));
                double d = Math.Sqrt(Math.Pow(pt.X - (a.X + t * dx), 2.0) + Math.Pow(pt.Y - (a.Y + t * dy), 2.0));
                if (d <= tolU) return true;
            }
            return false;
        }

        private static ObjectId[] ResolveSelectionOrHandlesIds(Document doc, Dictionary<string, object> args)
        {
            List<ObjectId> ids = new List<ObjectId>();
            if (doc == null || doc.Database == null) return ids.ToArray();
            Database db = doc.Database;
            if (args != null && args.ContainsKey("handles") && args["handles"] != null)
            {
                foreach (object ho in AsListObj(args["handles"]))
                {
                    if (ho == null) continue;
                    ObjectId oid = ResolveHandle(db, ho.ToString());
                    if (!oid.IsNull && !oid.IsErased && !ids.Contains(oid))
                        ids.Add(oid);
                }
            }
            if (ids.Count == 0)
            {
                Autodesk.AutoCAD.EditorInput.PromptSelectionResult sel = doc.Editor.SelectImplied();
                if (sel != null && sel.Status == Autodesk.AutoCAD.EditorInput.PromptStatus.OK && sel.Value != null)
                {
                    foreach (ObjectId oid in sel.Value.GetObjectIds())
                    {
                        if (!oid.IsNull && !oid.IsErased && !ids.Contains(oid))
                            ids.Add(oid);
                    }
                }
            }
            return ids.ToArray();
        }

        private static Dictionary<string, object> ExecuteConvertCadLinesAction(Document doc, Dictionary<string, object> args)
        {
            ObjectId[] ids = ResolveSelectionOrHandlesIds(doc, args);
            ShopRouteConfig baseDef = GetActiveShopDefaultsForDb(doc != null ? doc.Database : null);
            ShopRouteConfig cfg = DictToShopConfig(args, baseDef);
            cfg.AutoUpdateBoqOnDraw = GetBool(args, "update_boq", true);
            string msg;
            int cnt = ConvertCadSelectionToShopRoutes(doc, ids, cfg, out msg);
            ShopDynamicNetworkState st = doc != null && doc.Database != null ? GetOrLoadShopState(doc.Database) : new ShopDynamicNetworkState();
            return new Dictionary<string, object>
            {
                { "ok", cnt > 0 },
                { "routes_converted", cnt },
                { "routes_count", st.Routes != null ? st.Routes.Count : cnt },
                { "carrier_summary", cfg.FormatCarrierSummary() },
                { "conductor_summary", cfg.FormatConductorSummary() },
                { "installation_type", cfg.InstallationType },
                { "standard_stick_m", cfg.StandardStickLengthM },
                { "message", msg }
            };
        }

        private static Dictionary<string, object> ExecuteTraceCurveAction(Document doc, Dictionary<string, object> args)
        {
            ObjectId[] ids = ResolveSelectionOrHandlesIds(doc, args);
            if (ids.Length == 0)
                return Err("لم يتم تحديد أي خط أو منحنى في أوتوكاد لتحويله.");
            ShopRouteConfig baseDef = GetActiveShopDefaultsForDb(doc != null ? doc.Database : null);
            ShopRouteConfig cfg = DictToShopConfig(args, baseDef);
            bool updateBoq = GetBool(args, "update_boq", true);
            Point2d? sidePt = (args != null && args.ContainsKey("x") && args.ContainsKey("y"))
                ? (Point2d?)new Point2d(GetDouble(args, "x", 0.0), GetDouble(args, "y", 0.0))
                : null;
            double? offM = (args != null && args.ContainsKey("offset_m") && args["offset_m"] != null)
                ? (double?)GetDouble(args, "offset_m", 0.0)
                : null;

            List<string> createdIds = new List<string>();
            string lastMsg = "";
            for (int i = 0; i < ids.Length; i++)
            {
                ShopRouteRecord rOut;
                string sMsg;
                bool doBoq = updateBoq && (i == ids.Length - 1);
                if (TryCreateRouteFromCadCurve(doc, ids[i], sidePt, offM, cfg, doBoq, out rOut, out sMsg) && rOut != null)
                {
                    createdIds.Add(rOut.RouteId);
                    lastMsg = sMsg;
                }
            }
            ShopDynamicNetworkState st = doc != null && doc.Database != null ? GetOrLoadShopState(doc.Database) : new ShopDynamicNetworkState();
            return new Dictionary<string, object>
            {
                { "ok", createdIds.Count > 0 },
                { "routes_converted", createdIds.Count },
                { "converted_route_ids", createdIds.ToArray() },
                { "routes_count", st.Routes != null ? st.Routes.Count : createdIds.Count },
                { "carrier_summary", cfg.FormatCarrierSummary() },
                { "conductor_summary", cfg.FormatConductorSummary() },
                { "message", string.IsNullOrEmpty(lastMsg) ? "تعذر تحويل العناصر المختارة." : lastMsg }
            };
        }

        // ==================== Fillet & Merge Two Routes / CAD Offset Lines + Panel-Outward Renumbering ====================

        private static List<Point2d> CollectPanelPositions2d(Database db)
        {
            List<Point2d> panels = new List<Point2d>();
            if (db == null) return panels;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in ms)
                    {
                        BlockReference br = tr.GetObject(oid, OpenMode.ForRead, false) as BlockReference;
                        if (br == null || br.IsErased) continue;
                        if (string.Equals(br.Layer, "E-PANEL", StringComparison.OrdinalIgnoreCase))
                            panels.Add(new Point2d(br.Position.X, br.Position.Y));
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.CollectPanels", ex); }
            return panels;
        }

        private static double MinDistToAnyPoint(Point2d pt, List<Point2d> targets)
        {
            if (targets == null || targets.Count == 0) return double.MaxValue;
            double best = double.MaxValue;
            for (int i = 0; i < targets.Count; i++)
            {
                double d = pt.GetDistanceTo(targets[i]);
                if (d < best) best = d;
            }
            return best;
        }

        // Renumbers circuits sequentially (L1, L2, L3...) ordered strictly starting from the Panel end (never from the lamp end)
        internal static int RenumberPanelCircuitsFromPanelOrder(Document doc, out string statusMsg)
        {
            statusMsg = "";
            if (doc == null || doc.Database == null) return 0;
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);
            if (state.Routes.Count == 0)
            {
                statusMsg = "لا توجد لينيات مسجلة لإعادة ترقيمها.";
                return 0;
            }

            List<Point2d> panelPts = CollectPanelPositions2d(db);
            Dictionary<string, List<ShopRouteRecord>> byPanel = new Dictionary<string, List<ShopRouteRecord>>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < state.Routes.Count; i++)
            {
                ShopRouteRecord r = state.Routes[i];
                if (r.Vertices != null && r.Vertices.Count >= 2 && panelPts.Count > 0)
                {
                    double dStart = MinDistToAnyPoint(r.Vertices[0], panelPts);
                    double dEnd = MinDistToAnyPoint(r.Vertices[r.Vertices.Count - 1], panelPts);
                    if (dEnd + 0.05 * unitsPerM < dStart)
                        r.Vertices.Reverse(); // Ensure spine always runs Panel -> Lamps!
                }
                string pName = string.IsNullOrWhiteSpace(r.Config.PanelName) ? "DB-1" : r.Config.PanelName.Trim();
                List<ShopRouteRecord> bucket;
                if (!byPanel.TryGetValue(pName, out bucket))
                {
                    bucket = new List<ShopRouteRecord>();
                    byPanel[pName] = bucket;
                }
                bucket.Add(r);
            }

            List<ShopRouteRecord> changed = new List<ShopRouteRecord>();
            foreach (KeyValuePair<string, List<ShopRouteRecord>> kv in byPanel)
            {
                List<ShopRouteRecord> group = kv.Value;
                group.Sort(delegate(ShopRouteRecord a, ShopRouteRecord b)
                {
                    double da = (a.Vertices.Count > 0 && panelPts.Count > 0) ? MinDistToAnyPoint(a.Vertices[0], panelPts) : 0.0;
                    double dbDist = (b.Vertices.Count > 0 && panelPts.Count > 0) ? MinDistToAnyPoint(b.Vertices[0], panelPts) : 0.0;
                    int cmp = da.CompareTo(dbDist);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.RouteId, b.RouteId, StringComparison.OrdinalIgnoreCase);
                });

                int nextIdx = 1;
                for (int i = 0; i < group.Count; i++)
                {
                    ShopRouteRecord r = group[i];
                    string cur = (r.Config.CircuitName ?? "").Trim();
                    string prefix = "L";
                    if (cur.StartsWith("AC", StringComparison.OrdinalIgnoreCase)) prefix = "AC";
                    else if (cur.StartsWith("P", StringComparison.OrdinalIgnoreCase) && !cur.StartsWith("PL", StringComparison.OrdinalIgnoreCase)) prefix = "P";
                    string newName = prefix + nextIdx.ToString(CultureInfo.InvariantCulture);
                    nextIdx++;
                    if (!string.Equals(r.Config.CircuitName, newName, StringComparison.OrdinalIgnoreCase))
                    {
                        r.Config.CircuitName = newName;
                        changed.Add(r);
                    }
                }
            }

            if (changed.Count > 0)
            {
                List<ObjectId> c = new List<ObjectId>();
                List<ObjectId> er = new List<ObjectId>();
                for (int i = 0; i < changed.Count; i++)
                    MaterializeShopRouteInDwg(doc, changed[i], true, false, c, er, false);
                UpsertShopBoqTable(doc, c, er, false);
            }

            statusMsg = "تمت مراجعة وترقيم " + changed.Count + " لينية ابتداءً من اللوحة الرئيسية بالترتيب الهندسي الصحيح وتحديث جدول الحصر.";
            return changed.Count;
        }

        private static bool ExtractVerticesAndRouteFromEntity(
            Database db,
            Transaction tr,
            ShopDynamicNetworkState state,
            ObjectId entId,
            Point2d clickPt,
            double unitsPerM,
            out ShopRouteRecord shopRoute,
            out List<Point2d> verts,
            out int closestSegIdx)
        {
            shopRoute = null;
            verts = new List<Point2d>();
            closestSegIdx = 0;
            if (entId.IsNull || entId.IsErased) return false;
            Entity ent = tr.GetObject(entId, OpenMode.ForRead, false) as Entity;
            if (ent == null || ent.IsErased) return false;

            string xRoute = ReadShopXData(ent, ShopRouteRegApp);
            if (!string.IsNullOrEmpty(xRoute) && state != null)
            {
                string rid = "";
                try
                {
                    if (xRoute.TrimStart().StartsWith("{"))
                    {
                        Dictionary<string, object> xd = SimpleJson.DeserializeObject(xRoute) as Dictionary<string, object>;
                        if (xd != null && xd.ContainsKey("route_id") && xd["route_id"] != null) rid = xd["route_id"].ToString();
                    }
                    else if (xRoute.Contains(":"))
                        rid = xRoute.Split(':')[0];
                }
                catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.ParseRouteXData", ex); }

                for (int i = 0; i < state.Routes.Count; i++)
                {
                    if (string.Equals(state.Routes[i].RouteId, rid, StringComparison.OrdinalIgnoreCase))
                    {
                        shopRoute = state.Routes[i];
                        verts = new List<Point2d>(shopRoute.Vertices);
                        break;
                    }
                }
            }

            if (shopRoute == null)
            {
                if (ent is Line)
                {
                    Line ln = (Line)ent;
                    verts.Add(new Point2d(ln.StartPoint.X, ln.StartPoint.Y));
                    verts.Add(new Point2d(ln.EndPoint.X, ln.EndPoint.Y));
                }
                else if (ent is Polyline)
                {
                    verts = ExtractEditableSpineFromSpanPolyline((Polyline)ent, unitsPerM);
                }
            }

            if (verts.Count < 2) return false;
            double bestD = double.MaxValue;
            for (int i = 0; i < verts.Count - 1; i++)
            {
                Point2d a = verts[i], b = verts[i + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
                if (l2 < 1e-8) continue;
                double t = Math.Max(0.0, Math.Min(1.0, ((clickPt.X - a.X) * dx + (clickPt.Y - a.Y) * dy) / l2));
                double d = Math.Sqrt(Math.Pow(clickPt.X - (a.X + t * dx), 2.0) + Math.Pow(clickPt.Y - (a.Y + t * dy), 2.0));
                if (d < bestD) { bestD = d; closestSegIdx = i; }
            }
            return true;
        }

        private static List<Point2d> SliceKeptSideTowardCorner(
            List<Point2d> verts,
            int segIdx,
            Point2d clickPt,
            Point2d cornerPt,
            bool endAtCorner)
        {
            Point2d a = verts[segIdx], b = verts[segIdx + 1];
            double vxC = clickPt.X - cornerPt.X, vyC = clickPt.Y - cornerPt.Y;
            double dx = a.X - b.X, dy = a.Y - b.Y;
            bool keepStartSide = (vxC * dx + vyC * dy) >= 0.0;

            List<Point2d> half = new List<Point2d>();
            if (keepStartSide)
            {
                for (int i = 0; i <= segIdx; i++) half.Add(verts[i]);
            }
            else
            {
                for (int i = verts.Count - 1; i >= segIdx + 1; i--) half.Add(verts[i]);
            }
            half.Add(cornerPt);
            if (!endAtCorner) half.Reverse();
            return half;
        }

        // Fillet & Join between: (Shop Route + CAD Line/Offset), (Shop Route A + Shop Route B), or (Two CAD Lines)
        internal static bool ExecuteFilletJoinShopEntities(
            Document doc,
            ObjectId entId1,
            Point2d pick1,
            ObjectId entId2,
            Point2d pick2,
            double filletRadiusM,
            out string statusMsg)
        {
            statusMsg = "";
            if (doc == null || doc.Database == null) return false;
            Database db = doc.Database;
            double unitsPerM = GetShopUnitsPerMeters(db);
            ShopDynamicNetworkState state = GetOrLoadShopState(db);

            ShopRouteRecord r1 = null, r2 = null;
            List<Point2d> v1 = null, v2 = null;
            int seg1 = 0, seg2 = 0;
            bool ok1, ok2;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ok1 = ExtractVerticesAndRouteFromEntity(db, tr, state, entId1, pick1, unitsPerM, out r1, out v1, out seg1);
                ok2 = ExtractVerticesAndRouteFromEntity(db, tr, state, entId2, pick2, unitsPerM, out r2, out v2, out seg2);
                tr.Commit();
            }

            if (!ok1 || !ok2)
            {
                statusMsg = "لم يتم التعرف على أحد الخطين المختارين للفيليت (اختر مسار شوب دروينج أو خط/بولي لاين).";
                return false;
            }

            Point2d a1 = v1[seg1], b1 = v1[seg1 + 1];
            Point2d a2 = v2[seg2], b2 = v2[seg2 + 1];
            double dx1 = b1.X - a1.X, dy1 = b1.Y - a1.Y;
            double dx2 = b2.X - a2.X, dy2 = b2.Y - a2.Y;
            double det = dx1 * dy2 - dy1 * dx2;
            Point2d cornerPt;
            if (Math.Abs(det) > 1e-6)
            {
                double t = ((a2.X - a1.X) * dy2 - (a2.Y - a1.Y) * dx2) / det;
                cornerPt = new Point2d(a1.X + t * dx1, a1.Y + t * dy1);
            }
            else
            {
                cornerPt = new Point2d((pick1.X + pick2.X) * 0.5, (pick1.Y + pick2.Y) * 0.5);
            }

            List<Point2d> wing1 = SliceKeptSideTowardCorner(v1, seg1, pick1, cornerPt, true);
            List<Point2d> wing2 = SliceKeptSideTowardCorner(v2, seg2, pick2, cornerPt, false);
            if (wing1.Count < 2 || wing2.Count < 2)
            {
                statusMsg = "تعذر دمج المسارين عند هذه النقطة.";
                return false;
            }

            List<Point2d> panelPts = CollectPanelPositions2d(db);
            double radM = Math.Max(0.12, filletRadiusM);

            // Decide orientation + Circuit Identity strictly from the Panel-connected side!
            bool wing2IsPanelSide = false;
            if (r1 != null && r2 != null && r1 != r2)
            {
                double d1Panel = panelPts.Count > 0 ? MinDistToAnyPoint(wing1[0], panelPts) : 9999.0;
                double d2Panel = panelPts.Count > 0 ? MinDistToAnyPoint(wing2[wing2.Count - 1], panelPts) : 9999.0;
                if (d2Panel + 0.05 * unitsPerM < d1Panel) wing2IsPanelSide = true;
            }
            else if (r1 == null && r2 != null)
            {
                wing2IsPanelSide = true;
            }

            List<Point2d> combinedVerts = new List<Point2d>();
            if (wing2IsPanelSide)
            {
                wing2.Reverse();
                wing1.Reverse();
                combinedVerts.AddRange(wing2);
                for (int i = 1; i < wing1.Count; i++) combinedVerts.Add(wing1[i]);
            }
            else
            {
                combinedVerts.AddRange(wing1);
                for (int i = 1; i < wing2.Count; i++) combinedVerts.Add(wing2[i]);
            }

            // Deduplicate consecutive identical points
            List<Point2d> cleanCombined = new List<Point2d>();
            for (int i = 0; i < combinedVerts.Count; i++)
            {
                if (cleanCombined.Count == 0 || cleanCombined[cleanCombined.Count - 1].GetDistanceTo(combinedVerts[i]) > 0.01 * unitsPerM)
                    cleanCombined.Add(combinedVerts[i]);
            }

            List<ObjectId> created = new List<ObjectId>();
            List<ObjectId> erased = new List<ObjectId>();

            ShopRouteRecord targetRoute = wing2IsPanelSide ? r2 : r1;
            ShopRouteRecord secondaryRoute = wing2IsPanelSide ? r1 : r2;

            // Erase raw CAD entity(s) if any
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (r1 == null)
                {
                    Entity e1 = tr.GetObject(entId1, OpenMode.ForWrite, false) as Entity;
                    if (e1 != null && !e1.IsErased) { e1.Erase(true); erased.Add(entId1); }
                }
                if (r2 == null)
                {
                    Entity e2 = tr.GetObject(entId2, OpenMode.ForWrite, false) as Entity;
                    if (e2 != null && !e2.IsErased) { e2.Erase(true); erased.Add(entId2); }
                }
                tr.Commit();
            }

            if (targetRoute == null)
            {
                // Both were raw CAD lines -> create new tracked Shop Route
                ShopRouteConfig newCfg = ShopRouteConfig.CreateDefault();
                newCfg.ElbowRadiusM = radM;
                ShopRouteRecord nr = CommitShopRouteFromUI(doc, newCfg, cleanCombined, new List<ShopBoxNodeRecord>());
                statusMsg = string.Format(CultureInfo.InvariantCulture,
                    "تم عمل فيليت ({0:0.##}م) وتحويل الخطين إلى لينية {1}/{2} بطول {3:0.00}م وحساب الكميات بالجدول.",
                    radM, nr.Config.PanelName, nr.Config.CircuitName, nr.TotalHorizontalM);
                return true;
            }

            // Collect preserved boxes along the newly merged spine + detect any lamps/switches on raw extension!
            List<ShopBoxNodeRecord> preservedBoxes = new List<ShopBoxNodeRecord>();
            double tolU = 0.25 * unitsPerM;
            for (int bi = 0; bi < targetRoute.Boxes.Count; bi++)
            {
                ShopBoxNodeRecord bx = targetRoute.Boxes[bi];
                if (IsPointNearPolylineVerts(cleanCombined, new Point2d(bx.X, bx.Y), tolU))
                    preservedBoxes.Add(bx);
            }
            if (secondaryRoute != null && secondaryRoute != targetRoute)
            {
                for (int bi = 0; bi < secondaryRoute.Boxes.Count; bi++)
                {
                    ShopBoxNodeRecord bx = secondaryRoute.Boxes[bi];
                    if (IsPointNearPolylineVerts(cleanCombined, new Point2d(bx.X, bx.Y), tolU))
                        preservedBoxes.Add(bx);
                }
                // Remove absorbed secondaryRoute from state & DWG cleanly
                string dummyDel;
                TryDeleteShopRoute(doc, secondaryRoute.RouteId, null, created, erased, out dummyDel);
            }

            // Also scan ModelSpace luminaires near added portion so converted/filleted lines attach lamps cleanly
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId oid in ms)
                {
                    Entity e = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                    if (e == null || e.IsErased) continue;
                    if (!string.Equals(e.Layer, "E-LTG-FIXT", StringComparison.OrdinalIgnoreCase)) continue;
                    Point2d lp;
                    if (e is Circle) lp = new Point2d(((Circle)e).Center.X, ((Circle)e).Center.Y);
                    else if (e is BlockReference)
                    {
                        try
                        {
                            Extents3d ex = ((BlockReference)e).GeometricExtents;
                            lp = new Point2d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5, (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5);
                        }
                        catch (Exception ex) { CadDiagnosticLog.Warn("ShopDrawing.FilletLamp", ex); continue; }
                    }
                    else continue;

                    if (IsPointNearPolylineVerts(cleanCombined, lp, tolU))
                    {
                        bool exists = false;
                        for (int bi = 0; bi < preservedBoxes.Count; bi++)
                        {
                            if (Math.Sqrt(Math.Pow(preservedBoxes[bi].X - lp.X, 2) + Math.Pow(preservedBoxes[bi].Y - lp.Y, 2)) <= 0.18 * unitsPerM)
                            { exists = true; break; }
                        }
                        if (!exists)
                        {
                            preservedBoxes.Add(new ShopBoxNodeRecord
                            {
                                BoxId = Guid.NewGuid().ToString("N").Substring(0, 6),
                                BoxKind = "lamp_box",
                                BoxLabelAr = DefaultBoxLabelAr("lamp_box"),
                                X = lp.X,
                                Y = lp.Y,
                                AngleRad = 0.0,
                                VerticalDropM = ComputeVerticalDropForNodeM(targetRoute.Config, "lamp_box")
                            });
                        }
                    }
                }
                tr.Commit();
            }

            targetRoute.Vertices = cleanCombined;
            targetRoute.Boxes = preservedBoxes;
            targetRoute.Config.ElbowRadiusM = radM;
            targetRoute.VisualBreakIntervalsM.Clear();

            MaterializeShopRouteInDwg(doc, targetRoute, true, true, created, erased, true);

            if (secondaryRoute != null && secondaryRoute != targetRoute)
            {
                string renMsg;
                RenumberPanelCircuitsFromPanelOrder(doc, out renMsg);
            }

            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "electrical_shop_drawing",
                Summary = "Fillet & Merge Shop Route " + targetRoute.Config.PanelName + "/" + targetRoute.Config.CircuitName,
                CreatedIds = created,
                ErasedIds = erased
            });

            statusMsg = string.Format(CultureInfo.InvariantCulture,
                "تم عمل فيليت ({0:0.##}م) وتكملة لينية {1}/{2} (الطول المحدث {3:0.00}م | أكواع: {4}) وتحديث الحصر والـ BOQ.",
                radM, targetRoute.Config.PanelName, targetRoute.Config.CircuitName, targetRoute.TotalHorizontalM, targetRoute.TotalElbows);
            return true;
        }

        private static Dictionary<string, object> ExecuteFilletJoinAction(Document doc, Dictionary<string, object> args)
        {
            double radM = GetDouble(args, "fillet_radius_m", 0.30);
            string h1 = GetStr(args, "handle_1") ?? "";
            string h2 = GetStr(args, "handle_2") ?? "";
            long v1, v2;
            ObjectId id1 = ObjectId.Null, id2 = ObjectId.Null;
            if (long.TryParse(h1, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v1))
                doc.Database.TryGetObjectId(new Handle(v1), out id1);
            if (long.TryParse(h2, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v2))
                doc.Database.TryGetObjectId(new Handle(v2), out id2);

            Point2d p1 = new Point2d(GetDouble(args, "x1", 0.0), GetDouble(args, "y1", 0.0));
            Point2d p2 = new Point2d(GetDouble(args, "x2", 0.0), GetDouble(args, "y2", 0.0));
            string msg;
            bool ok = ExecuteFilletJoinShopEntities(doc, id1, p1, id2, p2, radM, out msg);
            return new Dictionary<string, object> { { "ok", ok }, { "message", msg } };
        }
    }
}
