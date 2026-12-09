using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Eplan.EplApi.Base;
using Eplan.EplApi.DataModel;
using Eplan.EplApi.DataModel.Graphics;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Generates a true-scale 3D Isometric Panel View page (/901) inside EPLAN
    /// using real millimeter W x H x D dimensions + RYB copper busbars + solid occlusion shading,
    /// AND exports an offline 360-degree interactive HTML5 3D Viewer.
    /// </summary>
    internal static class EplanPanel3D
    {
        private sealed class IsoBoxSpec
        {
            public string Tag;
            public string Model;
            public string PartNr;
            public double X, Y, Z, W, H, D;
            public string Kind;
            public string ColorHex;
            public string Mount;
        }

        public static Dictionary<string, object> Generate3DPanelLayout(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageName = EplanSafety.GetArgString(args, "pageName", "PANEL-3D").Trim();
            string counter = EplanSafety.GetArgString(args, "counter", "901").Trim();
            string title = EplanSafety.GetArgString(args, "title", "3D Isometric Panel Layout — Real WxHxD Dimensions (AI-Engineer)").Trim();
            string plotFrame = EplanSafety.GetArgString(args, "plotFrame", "FN1_001").Trim();
            bool autoAssignParts = EplanSafety.GetArgBool(args, "autoAssignParts", true);
            bool openBrowser = EplanSafety.GetArgBool(args, "openViewer", true);

            var devices = EplanPanelLayout.CollectPanelDevices(p, autoAssignParts);
            if (devices.Count == 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "No main schematic devices found in project to render in 3D." }
                };
            }

            var mainDev = EplanPanelLayout.PickMainBreaker(devices);
            var branchDevs = devices.Where(d => !object.ReferenceEquals(d, mainDev)).ToList();

            bool hasCustomW = args != null && args.ContainsKey("enclosureWidthMm");
            bool hasCustomH = args != null && args.ContainsKey("enclosureHeightMm");
            double encW = hasCustomW ? Math.Max(400.0, EplanSafety.GetArgDouble(args, "enclosureWidthMm", 600.0)) : EplanPanelLayout.ComputeSuitableSplitWidth(branchDevs, true);
            double encH = hasCustomH ? Math.Max(400.0, EplanSafety.GetArgDouble(args, "enclosureHeightMm", 800.0)) : EplanPanelLayout.ComputeSuitableSplitHeight(branchDevs, true);
            double encD = Math.Max(150.0, EplanSafety.GetArgDouble(args, "enclosureDepthMm", 250.0));

            Page pg = EplanPanelLayout.PrepareLayoutPage(p, pageName, counter, title, plotFrame);
            double paperW = pg.PlotFrame != null && pg.PlotFrame.Size.X > 100 ? pg.PlotFrame.Size.X : 420.0;
            double paperH = pg.PlotFrame != null && pg.PlotFrame.Size.Y > 100 ? pg.PlotFrame.Size.Y : 297.0;
            double pageScale = EplanPanelLayout.ComputePageScale(paperW, paperH, encW, encH);
            try { pg.Properties.PAGE_SCALE.Set(pageScale); } catch { }
            pg.GridSize = pageScale;

            // Isometric origin centered nicely inside left half of 2100x1485 (1:5) sheet
            double ox = 86.0 * pageScale; // ~430 mm (front-left x=0,z=250 reaches ~268 >= 100 margin)
            double oy = 62.0 * pageScale; // ~310 mm (front-bottom reaches ~205 >= 80 title block)

            var htmlItems = new List<IsoBoxSpec>();
            var rows = new List<EplanPanelLayout.PanelDevice>();

            EplanPanelLayout.DrawText(pg,
                string.Format(CultureInfo.InvariantCulture,
                    "3D ISOMETRIC PANEL MODEL — {0:F0}(W) x {1:F0}(H) x {2:F0}(D) mm | Scale 1:{3:F0}",
                    encW, encH, encD, pageScale),
                52.0 * pageScale, oy + encH + (34.0 * pageScale), 2.8 * pageScale);

            // --- PAINTER'S ORDER (Back -> Front) ---

            // 1. 3D Enclosure Rear Wall (z=0..8), Left Side Wall (x=0..8), Bottom Floor (y=0..8), Top Roof (y=encH-8..encH)
            DrawIsoBox(pg, ox, oy, 0, 0, 0, encW, encH, 8, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey);
            DrawIsoBox(pg, ox, oy, 0, 0, 8, 8, encH, encD - 8, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorWhite);
            DrawIsoBox(pg, ox, oy, 8, 0, 8, encW - 16, 8, encD - 8, EplanPanelLayout.ColorWhite, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey);
            DrawIsoBox(pg, ox, oy, 25, 25, 10, encW - 50, encH - 50, 8, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorWhite); // Mounting plate z=10..18

            double cx = encW / 2.0;

            // 2. Bottom Cable Glands & 3D Incoming RYB Conductors
            short[] ryb = { EplanPanelLayout.ColorRed, EplanPanelLayout.ColorYellow, EplanPanelLayout.ColorBlue };
            string[] rybHex = { "#dc2626", "#eab308", "#2563eb" };
            DrawIsoBox(pg, ox, oy, cx - 20, -8, 42, 40, 16, 30, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorWhite); // Main gland

            if (mainDev != null)
            {
                double mainW = mainDev.WidthMm;
                double mainH = mainDev.HeightMm;
                double mainD = mainDev.DepthMm > 10 ? mainDev.DepthMm : 86.0;
                double mainX = cx - (mainW / 2.0);
                double mainY = 115.0;
                double mainZ = 18.0;

                // Bottom incoming RYB conductors rising through gland into -Q0 bottom lugs
                double pitch = mainW / 3.0;
                for (int pIdx = 0; pIdx < 3; pIdx++)
                {
                    double xGland = cx + (pIdx - 1) * 9.0;
                    double xLug = cx + (pIdx - 1) * pitch;
                    double zCond = mainZ + 22.0;
                    DrawIsoLine(pg, ox, oy, xGland, -35, zCond, xGland, 30, zCond, 0.45, ryb[pIdx]);
                    DrawIsoLine(pg, ox, oy, xGland, 30, zCond, xLug, 65, zCond, 0.45, ryb[pIdx]);
                    DrawIsoLine(pg, ox, oy, xLug, 65, zCond, xLug, mainY, zCond, 0.45, ryb[pIdx]);
                }

                // 3. PE (Green) & N (Cyan) 3D Copper Bars
                DrawIsoBox(pg, ox, oy, 40, 52, 18, 120, 16, 12, EplanPanelLayout.ColorGreen, EplanPanelLayout.ColorGreen, EplanPanelLayout.ColorGreen);
                DrawIsoBox(pg, ox, oy, encW - 160, 52, 18, 120, 16, 12, EplanPanelLayout.ColorCyan, EplanPanelLayout.ColorCyan, EplanPanelLayout.ColorCyan);
                htmlItems.Add(new IsoBoxSpec { Tag = "PE BAR", Model = "Cu Earth Bar", PartNr = "Cu 16x12", X = 40, Y = 52, Z = 18, W = 120, H = 16, D = 12, Kind = "bar", ColorHex = "#16a34a", Mount = "Bottom Left" });
                htmlItems.Add(new IsoBoxSpec { Tag = "N BAR", Model = "Cu Neutral Bar", PartNr = "Cu 16x12", X = encW - 160, Y = 52, Z = 18, W = 120, H = 16, D = 12, Kind = "bar", ColorHex = "#06b6d4", Mount = "Bottom Right" });

                // 4. Vertical Central RYB Copper Busbars (20x5mm real cross-section extruded along height!)
                double busBaseY = mainY + mainH + 22.0;
                double busTopY = encH - 55.0;
                double[] busXs = { cx - 24.0, cx, cx + 24.0 };
                double busZ = 34.0; // Stands 16mm off backplate on insulator cleats

                // Insulated cleats in 3D
                DrawIsoBox(pg, ox, oy, cx - 36, busBaseY + 25, 18, 72, 14, 16, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorWhite);
                DrawIsoBox(pg, ox, oy, cx - 36, busTopY - 24, 18, 72, 14, 16, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorWhite);

                for (int pIdx = 0; pIdx < 3; pIdx++)
                {
                    double xMain = cx + (pIdx - 1) * pitch;
                    DrawIsoLine(pg, ox, oy, xMain, mainY + mainH, 40, busXs[pIdx] + 2.5, busBaseY, busZ + 10, 0.45, ryb[pIdx]);
                    DrawIsoBox(pg, ox, oy, busXs[pIdx] - 2.5, busBaseY, busZ, 5.0, busTopY - busBaseY, 20.0, ryb[pIdx], ryb[pIdx], ryb[pIdx]);
                    htmlItems.Add(new IsoBoxSpec
                    {
                        Tag = "BUS-L" + (pIdx + 1),
                        Model = "Cu Busbar 20x5mm",
                        PartNr = pIdx == 0 ? "RED L1" : pIdx == 1 ? "YELLOW L2" : "BLUE L3",
                        X = busXs[pIdx] - 2.5, Y = busBaseY, Z = busZ, W = 5, H = busTopY - busBaseY, D = 20,
                        Kind = "busbar", ColorHex = rybHex[pIdx], Mount = "Center Vertical Spine"
                    });
                }

                // 5. Outgoing 3D Phase Cables along Backplate Side Channels + 3D Split Busbar-Mounted Breakers
                int leftCount = (int)Math.Ceiling(branchDevs.Count / 2.0);
                var leftBranches = branchDevs.Take(leftCount).ToList();
                var rightBranches = branchDevs.Skip(leftCount).ToList();
                double topSlotY = encH - 165.0;
                double slotStepY = 125.0;

                // Draw Left Wing (-Q1, -Q2) in 3D
                for (int i = 0; i < leftBranches.Count; i++)
                {
                    var dev = leftBranches[i];
                    double bCenterY = topSlotY - (i * slotStepY);
                    if (bCenterY - 40.0 < mainY + mainH + 55.0) break;

                    double bW = dev.HeightMm; // 85mm wide
                    double bH = dev.WidthMm;  // 54mm tall
                    double bD = dev.DepthMm > 10 ? dev.DepthMm : 73.0; // 73mm deep
                    double bx = cx - 44.0 - bW;
                    double by = bCenterY - (bH / 2.0);
                    double bz = 18.0;

                    // Outgoing cables to bottom left glands
                    double ductX = 42.0 + (i * 14.0);
                    DrawIsoSideCables(pg, ox, oy, bx, by, bH, ductX, bz + 12, ryb);
                    DrawIsoBox(pg, ox, oy, ductX - 5, -6, 24, 10, 14, 14, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorWhite);

                    // Z-Staggered RYB Copper Stabs (L3 z=36, L2 z=44, L1 z=52 -> visible 3D separation!)
                    double poleH = bH / 3.0;
                    for (int pIdx = 2; pIdx >= 0; pIdx--)
                    {
                        double pyMid = (by + bH) - (pIdx + 0.5) * poleH;
                        double stabZ = busZ + ((2 - pIdx) * 8.0);
                        double xFrom = Math.Min(busXs[pIdx], bx + bW);
                        double xTo = Math.Max(busXs[pIdx], bx + bW);
                        DrawIsoBox(pg, ox, oy, xFrom, pyMid - 2.5, stabZ, xTo - xFrom, 5.0, 12.0, ryb[pIdx], ryb[pIdx], ryb[pIdx]);
                    }

                    // 3D Breaker Body (85 x 54 x 73 mm) + Protruding 3D Toggle Handle
                    Draw3DMcbBox(pg, ox, oy, bx, by, bz, bW, bH, bD, dev.Tag, dev.Detail, pageScale);
                    rows.Add(dev);
                    htmlItems.Add(new IsoBoxSpec
                    {
                        Tag = dev.Tag, Model = dev.ModelName, PartNr = dev.PartNr,
                        X = bx, Y = by, Z = bz, W = bW, H = bH, D = bD,
                        Kind = "mcb", ColorHex = "#e2e8f0", Mount = "Left Busbar-" + (i + 1)
                    });
                }

                // Draw Right Wing (-Q3, -Q4) in 3D
                for (int i = 0; i < rightBranches.Count; i++)
                {
                    var dev = rightBranches[i];
                    double bCenterY = topSlotY - (i * slotStepY);
                    if (bCenterY - 40.0 < mainY + mainH + 55.0) break;

                    double bW = dev.HeightMm;
                    double bH = dev.WidthMm;
                    double bD = dev.DepthMm > 10 ? dev.DepthMm : 73.0;
                    double bx = cx + 44.0;
                    double by = bCenterY - (bH / 2.0);
                    double bz = 18.0;

                    double ductX = encW - 56.0 + (i * 14.0);
                    DrawIsoSideCables(pg, ox, oy, bx + bW, by, bH, ductX, bz + 12, ryb);
                    DrawIsoBox(pg, ox, oy, ductX - 5, -6, 24, 10, 14, 14, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorWhite);

                    double poleH = bH / 3.0;
                    for (int pIdx = 2; pIdx >= 0; pIdx--)
                    {
                        double pyMid = (by + bH) - (pIdx + 0.5) * poleH;
                        double stabZ = busZ + ((2 - pIdx) * 8.0);
                        double xFrom = Math.Min(busXs[pIdx], bx);
                        double xTo = Math.Max(busXs[pIdx], bx);
                        DrawIsoBox(pg, ox, oy, xFrom, pyMid - 2.5, stabZ, xTo - xFrom, 5.0, 12.0, ryb[pIdx], ryb[pIdx], ryb[pIdx]);
                    }

                    Draw3DMcbBox(pg, ox, oy, bx, by, bz, bW, bH, bD, dev.Tag, dev.Detail, pageScale);
                    rows.Add(dev);
                    htmlItems.Add(new IsoBoxSpec
                    {
                        Tag = dev.Tag, Model = dev.ModelName, PartNr = dev.PartNr,
                        X = bx, Y = by, Z = bz, W = bW, H = bH, D = bD,
                        Kind = "mcb", ColorHex = "#e2e8f0", Mount = "Right Busbar-" + (i + 1)
                    });
                }

                // 6. Main 3D MCCB -Q0 (NSX100F 105 x 161 x 86 mm) drawn LAST of internals for proper occlusion!
                Draw3DMccbBox(pg, ox, oy, mainX, mainY, mainZ, mainW, mainH, mainD, mainDev.Tag, mainDev.PartNr, ryb, pageScale);
                rows.Insert(0, mainDev);
                htmlItems.Add(new IsoBoxSpec
                {
                    Tag = mainDev.Tag, Model = mainDev.ModelName, PartNr = mainDev.PartNr,
                    X = mainX, Y = mainY, Z = mainZ, W = mainW, H = mainH, D = mainD,
                    Kind = "mccb", ColorHex = "#cbd5e1", Mount = "Bottom Center (MCCB)"
                });
            }

            // 7. Outer Cabinet Front Cutaway Frame & Top Roof Outline (keeps interior 100% visible)
            DrawIsoBox(pg, ox, oy, 0, encH - 8, 8, encW, 8, encD - 8, EplanPanelLayout.ColorWhite, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey);
            // Front opening cutaway wireframe edges (Right wall front boundary)
            DrawIsoLine(pg, ox, oy, encW, 0, 8, encW, 0, encD, 0.30, EplanPanelLayout.ColorBlack);
            DrawIsoLine(pg, ox, oy, encW, 0, encD, encW, encH, encD, 0.30, EplanPanelLayout.ColorBlack);
            DrawIsoLine(pg, ox, oy, encW, 0, encD, 0, 0, encD, 0.30, EplanPanelLayout.ColorBlack);

            // 3D W / H / D Dimension Callouts directly on 3D Cabinet Axes
            DrawIsoDim(pg, ox, oy, 0, encH + 28, 0, encW, encH + 28, 0,
                string.Format(CultureInfo.InvariantCulture, "W = {0:F0} mm", encW), pageScale);
            DrawIsoDim(pg, ox, oy, -38, 0, encD, -38, encH, encD,
                string.Format(CultureInfo.InvariantCulture, "H = {0:F0} mm", encH), pageScale);
            DrawIsoDim(pg, ox, oy, encW + 25, 0, 0, encW + 25, 0, encD,
                string.Format(CultureInfo.InvariantCulture, "D = {0:F0} mm", encD), pageScale);

            // 8. Real-Scale 3D W x H x D Schedule Table on Right Half
            double tableX = 225.0 * pageScale; // ~1125
            double maxTableW = (paperW * pageScale) - tableX - (10.0 * pageScale);
            if (maxTableW >= 520.0)
            {
                Draw3DScheduleTable(pg, tableX, oy + encH + (12.0 * pageScale), maxTableW, rows, encW, encH, encD, pageScale);
            }

            // 9. Export 100% Offline 360-Degree Interactive 3D HTML Viewer
            string viewerPath = WriteInteractive3DViewerHtml(p.ProjectName ?? "WaterExpress", encW, encH, encD, htmlItems);
            if (!string.IsNullOrEmpty(viewerPath) && openBrowser)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = viewerPath,
                        UseShellExecute = true
                    });
                }
                catch { }
            }

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "3D Isometric Page {0} (Scale 1:{1:F0}) | Cabinet {2:F0}x{3:F0}x{4:F0}mm | NSX100F 105x161x86mm | iC60N 85x54x73mm | Interactive 3D HTML: {5}",
                pg.Name ?? "", pageScale, encW, encH, encD, viewerPath);

            EplanPanelLayout.DrawText(pg, summary, 52.0 * pageScale, 28.0 * pageScale, 1.9 * pageScale);

            var res = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "pageName", pg.Name ?? "" },
                { "focusPageName", pg.Name ?? "" },
                { "scale", "1 : " + pageScale.ToString("F0", CultureInfo.InvariantCulture) },
                { "enclosureDimensionsMm", string.Format(CultureInfo.InvariantCulture, "{0:F0}x{1:F0}x{2:F0}", encW, encH, encD) },
                { "placedDevicesCount", rows.Count },
                { "viewerHtmlPath", viewerPath },
                { "summary", summary }
            };
            EplanSafety.AppendAudit("generate_3d_panel_layout", elkPath, res, true);
            return res;
        }

        private static PointD Iso(double ox, double oy, double x, double y, double z)
        {
            double px = ox + (x * 0.94) - (z * 0.65);
            double py = oy + y + (x * 0.18) - (z * 0.42);
            return new PointD(px, py);
        }

        private static void DrawIsoLine(Page pg, double ox, double oy, double x1, double y1, double z1, double x2, double y2, double z2, double w, short col)
        {
            PointD p1 = Iso(ox, oy, x1, y1, z1);
            PointD p2 = Iso(ox, oy, x2, y2, z2);
            Line l = new Line();
            l.Create(pg, p1, p2);
            EplanPanelLayout.ApplyPen(l, w, 0, col);
        }

        private static void DrawIsoPoly(Page pg, PointD[] pts, short fillCol, double edgeW, short edgeCol)
        {
            if (fillCol > 0)
            {
                try
                {
                    PolyLine pl = new PolyLine();
                    pl.Create(pg);
                    for (int i = 0; i < pts.Length; i++)
                    {
                        PointD pt = pts[i];
                        pl.SetPointAt(i, ref pt);
                    }
                    pl.Closed = true;
                    pl.IsSurfaceFilled = true;
                    EplanPanelLayout.ApplyPen(pl, 0.13, 0, fillCol);
                }
                catch { }
            }

            for (int i = 0; i < pts.Length; i++)
            {
                Line edge = new Line();
                edge.Create(pg, pts[i], pts[(i + 1) % pts.Length]);
                EplanPanelLayout.ApplyPen(edge, edgeW, 0, edgeCol);
            }
        }

        private static void DrawIsoBox(
            Page pg, double ox, double oy, double x, double y, double z, double w, double h, double d,
            short frontFill, short topFill, short sideFill)
        {
            double x1 = x + w, y1 = y + h, z1 = z + d;

            // Back-to-Front faces visible from Front-Top-Right camera (+Z, +Y, +X):
            // 1. Top Face (y = y1)
            DrawIsoPoly(pg, new[]
            {
                Iso(ox, oy, x,  y1, z1),
                Iso(ox, oy, x1, y1, z1),
                Iso(ox, oy, x1, y1, z),
                Iso(ox, oy, x,  y1, z)
            }, topFill, 0.25, EplanPanelLayout.ColorBlack);

            // 2. Right Side Face (x = x1)
            DrawIsoPoly(pg, new[]
            {
                Iso(ox, oy, x1, y,  z1),
                Iso(ox, oy, x1, y,  z),
                Iso(ox, oy, x1, y1, z),
                Iso(ox, oy, x1, y1, z1)
            }, sideFill, 0.25, EplanPanelLayout.ColorBlack);

            // 3. Front Face (z = z1)
            DrawIsoPoly(pg, new[]
            {
                Iso(ox, oy, x,  y,  z1),
                Iso(ox, oy, x1, y,  z1),
                Iso(ox, oy, x1, y1, z1),
                Iso(ox, oy, x,  y1, z1)
            }, frontFill, 0.30, EplanPanelLayout.ColorBlack);
        }

        private static void Draw3DMccbBox(
            Page pg, double ox, double oy, double x, double y, double z, double w, double h, double d,
            string tag, string partNr, short[] ryb, double pageScale)
        {
            // Main Molded Body (105 x 161 x 86 mm)
            DrawIsoBox(pg, ox, oy, x, y, z, w, h, d, EplanPanelLayout.ColorWhite, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey);

            // Front Escutcheon + Protruding 3D Rotary Handle (+20mm depth forward!)
            DrawIsoBox(pg, ox, oy, x + 22, y + 48, z + d, w - 44, h - 96, 10, EplanPanelLayout.ColorWhite, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey);
            DrawIsoBox(pg, ox, oy, x + (w / 2.0) - 8, y + (h / 2.0) - 18, z + d + 10, 16, 36, 14, EplanPanelLayout.ColorRed, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey);

            // Pole Dividers & Terminal Lugs
            double pw = w / 3.0;
            for (int i = 0; i < 3; i++)
            {
                double px = x + (i + 0.5) * pw;
                DrawIsoLine(pg, ox, oy, px - 5, y + h - 8, z + d, px + 5, y + h - 8, z + d, 0.35, ryb[i]);
                DrawIsoLine(pg, ox, oy, px - 5, y + 8, z + d, px + 5, y + 8, z + d, 0.35, ryb[i]);
            }

            PointD lblPt = Iso(ox, oy, x + w + 12, y + (h / 2.0), z + d * 0.5);
            EplanPanelLayout.DrawText(pg, tag + " NSX100F\n105x161x86mm", lblPt.X, lblPt.Y, 1.5 * pageScale);
        }

        private static void Draw3DMcbBox(
            Page pg, double ox, double oy, double x, double y, double z, double w, double h, double d,
            string tag, string rating, double pageScale)
        {
            // 3D iC60N Body (85 x 54 x 73 mm)
            DrawIsoBox(pg, ox, oy, x, y, z, w, h, d, EplanPanelLayout.ColorWhite, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey);

            // Horizontal 3-Pole Grooves on Front Face (z + d)
            double poleH = h / 3.0;
            DrawIsoLine(pg, ox, oy, x, y + poleH, z + d, x + w, y + poleH, z + d, 0.18, EplanPanelLayout.ColorBlack);
            DrawIsoLine(pg, ox, oy, x, y + 2 * poleH, z + d, x + w, y + 2 * poleH, z + d, 0.18, EplanPanelLayout.ColorBlack);

            // Protruding 3D Toggle Handle across 3 poles (+14mm forward!)
            DrawIsoBox(pg, ox, oy, x + (w / 2.0) - 6, y + 5, z + d, 12, h - 10, 14, EplanPanelLayout.ColorWhite, EplanPanelLayout.ColorGrey, EplanPanelLayout.ColorGrey);

            PointD lblPt = Iso(ox, oy, x, y + h + 10, z + d);
            EplanPanelLayout.DrawText(pg, tag + " (" + rating + ")", lblPt.X, lblPt.Y, 1.45 * pageScale);
        }

        private static void DrawIsoSideCables(
            Page pg, double ox, double oy, double startX, double y, double bH, double ductX, double z, short[] ryb)
        {
            double poleH = bH / 3.0;
            for (int pIdx = 0; pIdx < 3; pIdx++)
            {
                double py = (y + bH) - (pIdx + 0.5) * poleH;
                double dropX = ductX + (pIdx - 1) * 2.2;
                DrawIsoLine(pg, ox, oy, startX, py, z, dropX, py, z, 0.30, ryb[pIdx]);
                DrawIsoLine(pg, ox, oy, dropX, py, z, dropX, -22, z, 0.30, ryb[pIdx]);
            }
        }

        private static void DrawIsoDim(
            Page pg, double ox, double oy, double x1, double y1, double z1, double x2, double y2, double z2,
            string label, double pageScale)
        {
            PointD p1 = Iso(ox, oy, x1, y1, z1);
            PointD p2 = Iso(ox, oy, x2, y2, z2);
            Line l = new Line();
            l.Create(pg, p1, p2);
            EplanPanelLayout.ApplyPen(l, 0.18, 0, EplanPanelLayout.ColorBlack);
            EplanPanelLayout.DrawText(pg, label, (p1.X + p2.X) / 2.0 - (10.0 * pageScale), (p1.Y + p2.Y) / 2.0 + (2.0 * pageScale), 1.8 * pageScale);
        }

        private static void Draw3DScheduleTable(
            Page pg, double tx, double topY, double tableW, List<EplanPanelLayout.PanelDevice> rows,
            double encW, double encH, double encD, double pageScale)
        {
            double rowH = 12.0 * pageScale;
            double totalH = rowH * (rows.Count + 1);
            double bottomY = Math.Max(44.0 * pageScale, topY - totalH);

            EplanPanelLayout.DrawText(pg, "3D REAL-WORLD DIMENSIONS (W x H x D mm)", tx, topY + (8.0 * pageScale), 2.5 * pageScale);
            DrawRectSimple(pg, tx, bottomY, tx + tableW, topY, 0.35);

            double[] colFracs = { 0.08, 0.12, 0.28, 0.20, 0.32 };
            string[] headers = { "#", "TAG", "SCHNEIDER MODEL", "PART NO.", "REAL 3D (W x H x D)" };

            double curColX = tx;
            for (int c = 0; c < colFracs.Length; c++)
            {
                EplanPanelLayout.DrawText(pg, headers[c], curColX + (1.6 * pageScale), topY - (7.5 * pageScale), 1.7 * pageScale);
                curColX += tableW * colFracs[c];
                if (c < colFracs.Length - 1)
                {
                    Line v = new Line();
                    v.Create(pg, new PointD(curColX, bottomY), new PointD(curColX, topY));
                    EplanPanelLayout.ApplyPen(v, 0.18, 0, 0);
                }
            }
            Line hHdr = new Line();
            hHdr.Create(pg, new PointD(tx, topY - rowH), new PointD(tx + tableW, topY - rowH));
            EplanPanelLayout.ApplyPen(hHdr, 0.30, 0, 0);

            for (int r = 0; r < rows.Count; r++)
            {
                double ryTop = topY - (r + 1) * rowH;
                double ryBot = ryTop - rowH;
                if (ryBot < bottomY - 1.0) break;

                Line hl = new Line();
                hl.Create(pg, new PointD(tx, ryBot), new PointD(tx + tableW, ryBot));
                EplanPanelLayout.ApplyPen(hl, 0.18, 0, 0);

                var dev = rows[r];
                string dims = string.Format(CultureInfo.InvariantCulture, "{0:F0} x {1:F0} x {2:F0} mm", dev.WidthMm, dev.HeightMm, dev.DepthMm > 0 ? dev.DepthMm : 73);
                string[] vals =
                {
                    (r + 1).ToString(CultureInfo.InvariantCulture),
                    dev.Tag,
                    string.IsNullOrEmpty(dev.ModelName) ? "-" : dev.ModelName,
                    string.IsNullOrEmpty(dev.PartNr) ? "-" : dev.PartNr,
                    dims
                };

                double cx = tx;
                for (int c = 0; c < vals.Length; c++)
                {
                    string v = vals[c];
                    if (v.Length > 26) v = v.Substring(0, 25) + ".";
                    EplanPanelLayout.DrawText(pg, v, cx + (1.6 * pageScale), ryBot + (3.6 * pageScale), 1.6 * pageScale);
                    cx += tableW * colFracs[c];
                }
            }

            double ny = bottomY - (14.0 * pageScale);
            EplanPanelLayout.DrawText(pg, string.Format(CultureInfo.InvariantCulture, "- Cabinet: {0:F0}(W) x {1:F0}(H) x {2:F0}(D) mm | Backplate at Z=18mm", encW, encH, encD), tx, ny, 1.6 * pageScale);
            EplanPanelLayout.DrawText(pg, "- Copper Busbars: Cu 20x5mm at Z=34mm | Z-Staggered R/Y/B Stabs (Z=36/44/52mm)", tx, ny - (8.0 * pageScale), 1.6 * pageScale);
            EplanPanelLayout.DrawText(pg, "- Interactive 360-deg 3D HTML Model exported to Desktop\\AI_Engineer_EPLAN_Exports", tx, ny - (16.0 * pageScale), 1.6 * pageScale);
        }

        private static void DrawRectSimple(Page pg, double x1, double y1, double x2, double y2, double w)
        {
            Rectangle r = new Rectangle();
            r.Create(pg);
            r.SetArea(new PointD(x1, y1), new PointD(x2, y2));
            EplanPanelLayout.ApplyPen(r, w, 0, 0);
        }

        private static string WriteInteractive3DViewerHtml(
            string projectName, double encW, double encH, double encD, List<IsoBoxSpec> items)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string dir = Path.Combine(desktop, "AI_Engineer_EPLAN_Exports", string.IsNullOrWhiteSpace(projectName) ? "Panel3D" : projectName);
            Directory.CreateDirectory(dir);
            string filePath = Path.Combine(dir, (string.IsNullOrWhiteSpace(projectName) ? "Panel" : projectName) + "_Panel_3D.html");

            var boxesJson = new StringBuilder("[");
            // Enclosure walls + Backplate
            var allBoxes = new List<IsoBoxSpec>
            {
                new IsoBoxSpec { Tag="Cabinet Back", Model="Spacial Enclosure", PartNr="600x800x250", X=0, Y=0, Z=0, W=encW, H=encH, D=8, Kind="cab", ColorHex="#94a3b8" },
                new IsoBoxSpec { Tag="Cabinet Left", Model="Left Wall", PartNr="D=250mm", X=0, Y=0, Z=8, W=8, H=encH, D=encD-8, Kind="cab", ColorHex="#cbd5e1" },
                new IsoBoxSpec { Tag="Cabinet Bottom", Model="Gland Floor", PartNr="Bottom Entry", X=8, Y=0, Z=8, W=encW-16, H=8, D=encD-8, Kind="cab", ColorHex="#cbd5e1" },
                new IsoBoxSpec { Tag="Backplate", Model="Mounting Plate", PartNr="550x750x8", X=25, Y=25, Z=10, W=encW-50, H=encH-50, D=8, Kind="plate", ColorHex="#e2e8f0" }
            };
            allBoxes.AddRange(items);

            for (int i = 0; i < allBoxes.Count; i++)
            {
                var b = allBoxes[i];
                if (i > 0) boxesJson.Append(",");
                boxesJson.AppendFormat(CultureInfo.InvariantCulture,
                    "{{\"tag\":\"{0}\",\"model\":\"{1}\",\"part\":\"{2}\",\"x\":{3:F1},\"y\":{4:F1},\"z\":{5:F1},\"w\":{6:F1},\"h\":{7:F1},\"d\":{8:F1},\"kind\":\"{9}\",\"col\":\"{10}\"}}",
                    EscapeJs(b.Tag), EscapeJs(b.Model), EscapeJs(b.PartNr),
                    b.X - encW / 2.0, b.Y - encH / 2.0, b.Z - encD / 2.0,
                    b.W, b.H, b.D, b.Kind, b.ColorHex);
            }
            boxesJson.Append("]");

            string html = @"<!DOCTYPE html>
<html lang='en'>
<head>
<meta charset='utf-8'>
<title>" + EscapeJs(projectName) + @" — Interactive 3D Panel Model</title>
<style>
  body { margin:0; background:#0f172a; color:#e2e8f0; font-family:'Segoe UI',sans-serif; overflow:hidden; }
  #hud { position:fixed; top:14px; left:14px; background:rgba(15,23,42,0.88); border:1px solid #334155; border-radius:10px; padding:12px 16px; max-width:340px; }
  #hud h2 { margin:0 0 6px 0; font-size:15px; color:#38bdf8; }
  #hud p { margin:4px 0; font-size:12px; color:#cbd5e1; }
  .btns { margin-top:8px; display:flex; gap:6px; flex-wrap:wrap; }
  button { background:#1e293b; color:#f8fafc; border:1px solid #475569; border-radius:6px; padding:5px 10px; cursor:pointer; font-size:11px; }
  button:hover { background:#0284c7; }
  #list { position:fixed; right:14px; top:14px; background:rgba(15,23,42,0.88); border:1px solid #334155; border-radius:10px; padding:12px; max-height:85vh; overflow:auto; font-size:11px; }
  .item { padding:4px 0; border-bottom:1px solid #1e293b; }
  canvas { display:block; width:100vw; height:100vh; cursor:grab; }
</style>
</head>
<body>
<canvas id='c'></canvas>
<div id='hud'>
  <h2>" + EscapeJs(projectName) + @" — True-Scale 3D Panel</h2>
  <p><b>Enclosure:</b> " + encW.ToString("F0", CultureInfo.InvariantCulture) + @" x " + encH.ToString("F0", CultureInfo.InvariantCulture) + @" x " + encD.ToString("F0", CultureInfo.InvariantCulture) + @" mm</p>
  <p><b>Main MCCB (-Q0):</b> NSX100F LV429634 (105x161x86mm)</p>
  <p><b>Branches (-Q1..-Q4):</b> iC60N A9F74316 (85x54x73mm)</p>
  <p><b>Busbars:</b> Cu 20x5mm R-Y-B | Drag to Rotate 360°, Wheel to Zoom</p>
  <div class='btns'>
    <button onclick='setView(-0.45,0.28)'>Isometric 3D</button>
    <button onclick='setView(0,0)'>Front</button>
    <button onclick='setView(-1.4,0.05)'>Side (Depth)</button>
    <button onclick='showCab=!showCab;draw()'>Toggle Enclosure</button>
  </div>
</div>
<div id='list'><b>Components (W x H x D mm)</b><div id='rows'></div></div>
<script>
const BOXES = " + boxesJson.ToString() + @";
const c = document.getElementById('c'), ctx = c.getContext('2d');
let yaw = -0.48, pitch = 0.26, zoom = 0.72, showCab = true, drag = false, lx = 0, ly = 0;

document.getElementById('rows').innerHTML = BOXES.filter(b => b.kind !== 'cab' && b.kind !== 'plate')
  .map(b => `<div class='item'><b style='color:#38bdf8'>${b.tag}</b> ${b.part || b.model}<br><span style='color:#94a3b8'>${b.w} x ${b.h} x ${b.d} mm</span></div>`).join('');

function setView(y, p) { yaw = y; pitch = p; draw(); }
function resize() { c.width = innerWidth; c.height = innerHeight; draw(); }
addEventListener('resize', resize);
c.onmousedown = e => { drag = true; lx = e.clientX; ly = e.clientY; };
onmouseup = () => drag = false;
onmousemove = e => { if (!drag) return; yaw += (e.clientX - lx) * 0.008; pitch = Math.max(-1.2, Math.min(1.2, pitch + (e.clientY - ly) * 0.008)); lx = e.clientX; ly = e.clientY; draw(); };
c.onwheel = e => { zoom = Math.max(0.25, Math.min(2.5, zoom * (e.deltaY < 0 ? 1.1 : 0.9))); draw(); };

function rot(x, y, z) {
  const cy = Math.cos(yaw), sy = Math.sin(yaw), cp = Math.cos(pitch), sp = Math.sin(pitch);
  const x1 = x * cy - z * sy, z1 = x * sy + z * cy;
  const y2 = y * cp - z1 * sp, z2 = y * sp + z1 * cp;
  const f = 1400 / (1400 - z2);
  return { x: c.width / 2 + x1 * zoom * f, y: c.height / 2 - y2 * zoom * f, z: z2 };
}

function shade(hex, k) {
  let n = parseInt(hex.slice(1), 16);
  let r = Math.min(255, Math.floor(((n >> 16) & 255) * k));
  let g = Math.min(255, Math.floor(((n >> 8) & 255) * k));
  let b = Math.min(255, Math.floor((n & 255) * k));
  return `rgb(${r},${g},${b})`;
}

function draw() {
  ctx.clearRect(0, 0, c.width, c.height);
  const faces = [];
  for (const b of BOXES) {
    if (!showCab && b.kind === 'cab') continue;
    const x0 = b.x, x1 = b.x + b.w, y0 = b.y, y1 = b.y + b.h, z0 = b.z, z1 = b.z + b.d;
    const pts = [
      [x0,y0,z0],[x1,y0,z0],[x1,y1,z0],[x0,y1,z0],
      [x0,y0,z1],[x1,y0,z1],[x1,y1,z1],[x0,y1,z1]
    ].map(p => rot(p[0], p[1], p[2]));
    const quads = [
      { idx:[4,5,6,7], k:1.0 },
      { idx:[1,0,3,2], k:0.65 },
      { idx:[5,1,2,6], k:0.82 },
      { idx:[0,4,7,3], k:0.75 },
      { idx:[7,6,2,3], k:0.92 },
      { idx:[0,1,5,4], k:0.60 }
    ];
    for (const q of quads) {
      const p = q.idx.map(i => pts[i]);
      const cross = (p[1].x - p[0].x) * (p[2].y - p[0].y) - (p[1].y - p[0].y) * (p[2].x - p[0].x);
      if (cross >= 0) continue;
      const depth = p.reduce((s, v) => s + v.z, 0) / 4;
      faces.push({ p, depth, fill: shade(b.col, q.k), tag: q.k === 1.0 && (b.kind === 'mccb' || b.kind === 'mcb') ? b.tag : '' });
    }
  }
  faces.sort((a, b) => a.depth - b.depth);
  for (const f of faces) {
    ctx.beginPath();
    ctx.moveTo(f.p[0].x, f.p[0].y);
    for (let i = 1; i < 4; i++) ctx.lineTo(f.p[i].x, f.p[i].y);
    ctx.closePath();
    ctx.fillStyle = f.fill;
    ctx.fill();
    ctx.strokeStyle = '#0f172a';
    ctx.lineWidth = 1;
    ctx.stroke();
    if (f.tag) {
      const cx = f.p.reduce((s, v) => s + v.x, 0) / 4, cy = f.p.reduce((s, v) => s + v.y, 0) / 4;
      ctx.fillStyle = '#0f172a'; ctx.font = 'bold 12px Segoe UI'; ctx.textAlign = 'center';
      ctx.fillText(f.tag, cx, cy + 4);
    }
  }
}
resize();
</script>
</body>
</html>";
            File.WriteAllText(filePath, html, Encoding.UTF8);
            return filePath;
        }

        private static string EscapeJs(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("'", "\\'");
        }
    }
}
