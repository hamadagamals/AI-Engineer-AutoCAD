using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Eplan.EplApi.Base;
using Eplan.EplApi.DataModel;
using Eplan.EplApi.DataModel.Graphics;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Generates realistic 1:5 full-scale 2D Panel Mounting Layouts inside EPLAN
    /// supporting Bottom-Incomer MCCB + RYB Colored Copper Busbars + Direct Busbar-Mounted L/R Breakers
    /// with Bottom Cable Entry/Exit as well as multi-row DIN Layouts.
    /// </summary>
    internal static class EplanPanelLayout
    {
        // EPLAN Standard ColorIds verified against Eplan.EplApi.DataModel.Graphics.Color:
        // 0 = Black/Layer, 1 = Red (255,0,0), 2 = Yellow (255,255,0), 3 = Green (0,255,0), 4 = Cyan (0,255,255), 5 = Blue (0,0,255)
        internal const short ColorBlack = 0;
        internal const short ColorRed = 1;
        internal const short ColorYellow = 2;
        internal const short ColorGreen = 3;
        internal const short ColorCyan = 4;
        internal const short ColorBlue = 5;
        internal const short ColorWhite = 7;
        internal const short ColorGrey = 9;

        public static Dictionary<string, object> Generate2DPanelLayout(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageName = EplanSafety.GetArgString(args, "pageName", "PANEL-01").Trim();
            string counter = EplanSafety.GetArgString(args, "counter", "").Trim();
            string title = EplanSafety.GetArgString(args, "title", "2D Panel Mounting Layout — RYB Busbar Mounted (AI-Engineer)").Trim();
            string plotFrame = EplanSafety.GetArgString(args, "plotFrame", "FN1_001").Trim();
            string layoutStyle = EplanSafety.GetArgString(args, "layoutStyle", "auto").Trim().ToLowerInvariant();
            string mountingMode = EplanSafety.GetArgString(args, "mountingMode", "busbar").Trim().ToLowerInvariant();
            string busbarColors = EplanSafety.GetArgString(args, "busbarColors", "RYB").Trim().ToUpperInvariant();
            bool autoAssignParts = EplanSafety.GetArgBool(args, "autoAssignParts", true);
            double sparePct = Math.Max(0.0, Math.Min(50.0, EplanSafety.GetArgDouble(args, "sparePct", 20.0)));

            var devices = CollectPanelDevices(p, autoAssignParts);
            if (devices.Count == 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "No main schematic devices found in project to place on panel layout." }
                };
            }

            PanelDevice mainDev = PickMainBreaker(devices);
            var branchDevs = devices.Where(d => !object.ReferenceEquals(d, mainDev)).ToList();
            bool useBottomSplit = layoutStyle == "bottom_incomer_split" ||
                (layoutStyle == "auto" && mainDev != null && branchDevs.Count >= 2 && branchDevs.Count <= 8);
            bool useBusbarMount = useBottomSplit && mountingMode != "din" && mountingMode != "omega";
            bool colorRyb = !busbarColors.Contains("NONE") && !busbarColors.Contains("MONO");

            bool hasCustomW = args != null && args.ContainsKey("enclosureWidthMm");
            bool hasCustomH = args != null && args.ContainsKey("enclosureHeightMm");
            double enclosureW = hasCustomW
                ? Math.Max(400.0, EplanSafety.GetArgDouble(args, "enclosureWidthMm", 600.0))
                : (useBottomSplit ? ComputeSuitableSplitWidth(branchDevs, useBusbarMount) : 800.0);
            double enclosureH = hasCustomH
                ? Math.Max(400.0, EplanSafety.GetArgDouble(args, "enclosureHeightMm", 800.0))
                : (useBottomSplit ? ComputeSuitableSplitHeight(branchDevs, useBusbarMount) : 1000.0);

            Page pg = PrepareLayoutPage(p, pageName, counter, title, plotFrame);
            double paperW = pg.PlotFrame != null && pg.PlotFrame.Size.X > 100 ? pg.PlotFrame.Size.X : 420.0;
            double paperH = pg.PlotFrame != null && pg.PlotFrame.Size.Y > 100 ? pg.PlotFrame.Size.Y : 297.0;
            double pageScale = ComputePageScale(paperW, paperH, enclosureW, enclosureH);
            try { pg.Properties.PAGE_SCALE.Set(pageScale); } catch { }
            pg.GridSize = pageScale;

            double sheetW = paperW * pageScale;
            double originX = 48.0 * pageScale;
            double originY = 44.0 * pageScale;

            List<PlacedScheduleRow> placedRows;
            int railsUsed;
            double totalWidthUsedMm;
            bool overflow;

            if (useBottomSplit)
            {
                DrawBottomIncomerSplitLayout(
                    pg, originX, originY, enclosureW, enclosureH, pageScale,
                    mainDev, branchDevs, useBusbarMount, colorRyb,
                    out placedRows, out railsUsed, out totalWidthUsedMm, out overflow);
            }
            else
            {
                DrawDinRowsLayout(
                    pg, originX, originY, enclosureW, enclosureH, sparePct, pageScale,
                    devices, out placedRows, out railsUsed, out totalWidthUsedMm, out overflow);
            }

            double tableX = originX + enclosureW + (16.0 * pageScale);
            double maxTableW = sheetW - tableX - (10.0 * pageScale);
            if (maxTableW >= 550.0)
            {
                DrawScheduleTable(pg, tableX, originY + enclosureH, maxTableW, placedRows,
                    useBottomSplit, useBusbarMount, colorRyb, enclosureW, enclosureH, pageScale);
            }

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "Scale 1:{0:F0} | Enclosure {1:F0}x{2:F0}mm | {3} | Cu Busbars: {4} | Placed {5}/{6} | Entry: Bottom",
                pageScale, enclosureW, enclosureH,
                useBottomSplit ? (useBusbarMount ? "Busbar-Mounted (No Omega DIN)" : "Split DIN Rails") : "DIN Rows",
                colorRyb ? "RYB (Red/Yellow/Blue) + N + PE" : "3P+N+PE",
                placedRows.Count, devices.Count);

            DrawText(pg, summary, originX, originY - (14.0 * pageScale), 2.1 * pageScale);

            var res = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "pageName", pg.Name ?? "" },
                { "focusPageName", pg.Name ?? "" },
                { "layoutStyle", useBottomSplit ? "bottom_incomer_split" : "din_rows" },
                { "mountingMode", useBusbarMount ? "busbar_pan" : "din_rail" },
                { "busbarColors", colorRyb ? "RYB" : "MONO" },
                { "scale", "1 : " + pageScale.ToString("F0", CultureInfo.InvariantCulture) },
                { "enclosureWidthMm", enclosureW },
                { "enclosureHeightMm", enclosureH },
                { "totalDevicesInProject", devices.Count },
                { "placedDevicesCount", placedRows.Count },
                { "railsOrBusbarZones", railsUsed },
                { "totalWidthMm", Math.Round(totalWidthUsedMm, 1) },
                { "capacityOverflow", overflow },
                { "summary", summary }
            };
            EplanSafety.AppendAudit("generate_2d_panel_layout", elkPath, res, true);
            return res;
        }

        internal static Page PrepareLayoutPage(
            Project p, string pageName, string counter, string title, string plotFrame)
        {
            Page pg = EplanInspector.FindPageExact(p, pageName, counter, "", "");
            if (pg == null)
            {
                var ppl = new PagePropertyList();
                if (!string.IsNullOrEmpty(counter)) ppl.PAGE_COUNTER.Set(counter);
                else ppl.PAGE_NAME.Set(pageName);
                pg = new Page(p, DocumentTypeManager.DocumentType.PanelLayout, ppl);
            }
            else if (pg.AllGraphicalPlacements != null)
            {
                foreach (var gp in pg.AllGraphicalPlacements.ToArray())
                {
                    try { gp.Remove(); } catch { }
                }
            }

            pg.Properties.PAGE_NOMINATIOMN.Set(title);
            if (!string.IsNullOrEmpty(plotFrame))
                pg.Properties.PAGE_FORMPLOT.Set(System.IO.Path.GetFileNameWithoutExtension(plotFrame));
            return pg;
        }

        internal static double ComputePageScale(double paperW, double paperH, double encW, double encH)
        {
            double pageScale = (encH <= 1100.0 && encW <= 1150.0) ? 5.0 : 10.0;
            if (paperH * pageScale < encH + 340.0 || paperW * pageScale < encW + 600.0)
            {
                pageScale = Math.Max(pageScale, Math.Ceiling(Math.Max((encH + 380.0) / paperH, (encW + 700.0) / paperW)));
            }
            return pageScale;
        }

        internal static double ComputeSuitableSplitWidth(List<PanelDevice> branches, bool useBusbarMount)
        {
            if (useBusbarMount)
            {
                // Side-by-side pan mounted horizontally (85mm deep) L/R of central RYB busbars + cableways
                return 600.0;
            }
            int perSideMaxCols = Math.Max(2, (int)Math.Ceiling(branches.Count / 2.0));
            double wingWidth = perSideMaxCols * 54.0 + (perSideMaxCols - 1) * 14.0 + 40.0;
            double total = Math.Max(600.0, (2.0 * wingWidth) + 150.0 + 110.0);
            return Math.Ceiling(total / 50.0) * 50.0;
        }

        internal static double ComputeSuitableSplitHeight(List<PanelDevice> branches, bool useBusbarMount)
        {
            if (useBusbarMount)
            {
                int maxPerSide = Math.Max(2, (int)Math.Ceiling(branches.Count / 2.0));
                return maxPerSide <= 2 ? 800.0 : (700.0 + maxPerSide * 100.0);
            }
            return branches.Count <= 4 ? 800.0 : 950.0;
        }

        private static void DrawBottomIncomerSplitLayout(
            Page pg, double ox, double oy, double encW, double encH, double pageScale,
            PanelDevice mainDev, List<PanelDevice> branches, bool useBusbarMount, bool colorRyb,
            out List<PlacedScheduleRow> placedRows, out int railsUsed, out double totalWidthUsedMm, out bool overflow)
        {
            placedRows = new List<PlacedScheduleRow>();
            railsUsed = 2;
            totalWidthUsedMm = mainDev.WidthMm + branches.Sum(b => b.WidthMm);
            overflow = false;

            string sub = useBusbarMount
                ? "BOTTOM MCCB + RYB Cu BUSBARS (BUSBAR-MOUNTED)"
                : "MAIN MCCB + Cu BUSBARS + BOTTOM ENTRY";
            DrawEnclosureBase(pg, ox, oy, encW, encH, sub, pageScale);

            double cx = ox + (encW / 2.0);
            double mainX = cx - (mainDev.WidthMm / 2.0);
            double mainBotY = oy + 115.0;
            double mainCenterY = mainBotY + (mainDev.HeightMm / 2.0);
            double mainTopY = mainBotY + mainDev.HeightMm;

            short[] phaseColors = colorRyb
                ? new[] { ColorRed, ColorYellow, ColorBlue }
                : new[] { ColorBlack, ColorBlack, ColorBlack };
            string[] phaseNames = { "L1 (R)", "L2 (Y)", "L3 (B)" };

            // 1. Bottom Gland Plate & RYB Incoming Cable entering -Q0 bottom terminals
            DrawRect(pg, ox + 38.0, oy - 6.0, ox + encW - 38.0, oy + 10.0, 0.25, 0, ColorBlack);
            DrawRect(pg, cx - 24.0, oy - 10.0, cx + 24.0, oy + 14.0, 0.35, 0, ColorBlack);
            DrawText(pg, "GL-IN", cx - 14.0, oy - (5.0 * pageScale), 1.4 * pageScale);

            double polePitch = mainDev.WidthMm / 3.0;
            for (int pIdx = 0; pIdx < 3; pIdx++)
            {
                double xGland = cx + (pIdx - 1) * 10.0;
                double xTerm = cx + (pIdx - 1) * polePitch;
                short cId = phaseColors[pIdx];
                DrawLine(pg, xGland, oy - 28.0, xGland, oy + 20.0, 0.45, 0, cId);
                DrawLine(pg, xGland, oy + 20.0, xTerm, oy + 52.0, 0.45, 0, cId);
                DrawLine(pg, xTerm, oy + 52.0, xTerm, mainBotY, 0.45, 0, cId);
            }
            DrawLine(pg, cx - 8.0, oy + 22.0, cx, oy + 34.0, 0.30, 0, ColorBlack);
            DrawLine(pg, cx + 8.0, oy + 22.0, cx, oy + 34.0, 0.30, 0, ColorBlack);
            DrawText(pg, "INCOMING 4x10mm2 Cu (BOTTOM)", cx - 54.0, oy - (10.0 * pageScale), 1.6 * pageScale);

            // 2. Colored PE (Green) & N (Blue/Cyan) Copper Bars at Bottom
            DrawAuxCopperBar(pg, ox + 40.0, oy + 52.0, 120.0, "PE BAR (Cu)", colorRyb ? ColorGreen : ColorBlack, pageScale);
            DrawAuxCopperBar(pg, ox + encW - 160.0, oy + 52.0, 120.0, "N BAR (Cu)", colorRyb ? ColorCyan : ColorBlack, pageScale);

            // 3. Main MCCB (-Q0) at Bottom Center
            DrawComponent2D(pg, mainDev, mainX, mainCenterY, pageScale, false, false);
            DrawText(pg, mainDev.Tag + " (MAIN)\n" + mainDev.PartNr + "\n" + mainDev.Detail,
                cx + (mainDev.WidthMm / 2.0) + 10.0, mainCenterY + 12.0, 1.8 * pageScale);

            placedRows.Add(new PlacedScheduleRow
            {
                Index = 1,
                Device = mainDev,
                MountPos = "Bottom Center (MCCB)"
            });

            // 4. Central Vertical RYB Copper Busbar Stack rising from -Q0
            double busTopY = oy + encH - 55.0;
            double[] busXs = { cx - 24.0, cx, cx + 24.0 };
            for (int i = 0; i < 3; i++)
            {
                double xMainTerm = cx + (i - 1) * polePitch;
                double jogY = mainTopY + 18.0;
                short cId = phaseColors[i];

                DrawLine(pg, xMainTerm, mainTopY, xMainTerm, jogY, 0.45, 0, cId);
                DrawLine(pg, xMainTerm, jogY, busXs[i], jogY + 14.0, 0.45, 0, cId);
                DrawColoredCopperBar(pg, busXs[i] - 3.0, jogY + 14.0, busXs[i] + 3.0, busTopY, cId);
                DrawText(pg, colorRyb ? phaseNames[i].Substring(0, 2) : ("L" + (i + 1)), busXs[i] - 4.0, busTopY + 6.0, 1.5 * pageScale);
            }

            // Insulated Busbar Support Cleats
            DrawRect(pg, cx - 36.0, mainTopY + 52.0, cx + 36.0, mainTopY + 64.0, 0.25, 0, ColorBlack);
            DrawRect(pg, cx - 36.0, busTopY - 22.0, cx + 36.0, busTopY - 10.0, 0.25, 0, ColorBlack);
            DrawText(pg, colorRyb ? "Cu BUSBARS R-Y-B (20x5mm)" : "Cu BUSBAR 3x(20x5mm)", cx - 64.0, busTopY + 20.0, 1.6 * pageScale);

            // 5. Split Branches Left & Right
            int leftCount = (int)Math.Ceiling(branches.Count / 2.0);
            var leftBranches = branches.Take(leftCount).ToList();
            var rightBranches = branches.Skip(leftCount).ToList();

            if (useBusbarMount)
            {
                // Direct Pan / Busbar-Mounted Breakers (NO Omega DIN rail):
                // Horizontal orientation facing the central RYB busbars, bolted directly via R/Y/B copper stabs!
                double topSlotY = oy + encH - 165.0;
                double slotStepY = 125.0;

                for (int i = 0; i < leftBranches.Count; i++)
                {
                    var dev = leftBranches[i];
                    double bCenterY = topSlotY - (i * slotStepY);
                    if (bCenterY - 40.0 < mainTopY + 65.0) { overflow = true; break; }

                    // Horizontal breaker dimensions: Depth/Height (85mm) horizontally x Width (54mm) vertically
                    double bW = dev.HeightMm; // 85mm wide
                    double bH = dev.WidthMm;  // 54mm tall (3 poles L1, L2, L3 vertically!)
                    double bx = cx - 44.0 - bW;

                    DrawDirectBusbarMcb(pg, dev, bx, bCenterY, bW, bH, true, phaseColors, pageScale);
                    DrawSideCopperStabs(pg, busXs, bx + bW, bCenterY, bH, true, phaseColors);

                    double ductX = ox + 42.0 + (i * 14.0);
                    DrawOutgoingSideCableToBottom(pg, bx, bCenterY, bH, ductX, oy, dev.Tag, phaseColors, pageScale);

                    placedRows.Add(new PlacedScheduleRow
                    {
                        Index = placedRows.Count + 1,
                        Device = dev,
                        MountPos = "Left Busbar-" + (i + 1)
                    });
                }

                for (int i = 0; i < rightBranches.Count; i++)
                {
                    var dev = rightBranches[i];
                    double bCenterY = topSlotY - (i * slotStepY);
                    if (bCenterY - 40.0 < mainTopY + 65.0) { overflow = true; break; }

                    double bW = dev.HeightMm; // 85mm wide
                    double bH = dev.WidthMm;  // 54mm tall
                    double bx = cx + 44.0;

                    DrawDirectBusbarMcb(pg, dev, bx, bCenterY, bW, bH, false, phaseColors, pageScale);
                    DrawSideCopperStabs(pg, busXs, bx, bCenterY, bH, false, phaseColors);

                    double ductX = ox + encW - 56.0 + (i * 14.0);
                    DrawOutgoingSideCableToBottom(pg, bx + bW, bCenterY, bH, ductX, oy, dev.Tag, phaseColors, pageScale);

                    placedRows.Add(new PlacedScheduleRow
                    {
                        Index = placedRows.Count + 1,
                        Device = dev,
                        MountPos = "Right Busbar-" + (i + 1)
                    });
                }
            }
            else
            {
                // Fallback DIN Rail Split Layout with RYB overhead busbar bridge
                double dinCenterY = oy + encH - 220.0;
                double[] busHorizY = { dinCenterY + 84.0, dinCenterY + 100.0, dinCenterY + 116.0 };

                double leftRailStart = ox + 78.0;
                double leftRailEnd = cx - 44.0;
                DrawDinRail(pg, leftRailStart, leftRailEnd, dinCenterY, 1, pageScale, true);

                double curLeftX = leftRailStart + 18.0;
                for (int i = 0; i < leftBranches.Count; i++)
                {
                    var dev = leftBranches[i];
                    if (curLeftX + dev.WidthMm > leftRailEnd - 10.0) { overflow = true; break; }
                    DrawComponent2D(pg, dev, curLeftX, dinCenterY, pageScale, true, false);
                    DrawCopperBusbarTapToMcb(pg, busXs, busHorizY, curLeftX, dev.WidthMm, dinCenterY + (dev.HeightMm / 2.0), phaseColors);

                    double ductX = ox + 42.0 + (i * 12.0);
                    DrawOutgoingCableToBottom(pg, curLeftX + (dev.WidthMm / 2.0), dinCenterY - (dev.HeightMm / 2.0),
                        oy + 455.0 - (i * 18.0), ductX, oy, dev.Tag, pageScale);

                    placedRows.Add(new PlacedScheduleRow { Index = placedRows.Count + 1, Device = dev, MountPos = "Left DIN-1" });
                    curLeftX += dev.WidthMm + 14.0;
                }

                double rightRailStart = cx + 44.0;
                double rightRailEnd = ox + encW - 78.0;
                DrawDinRail(pg, rightRailStart, rightRailEnd, dinCenterY, 2, pageScale, false);

                double curRightX = rightRailStart + 16.0;
                for (int i = 0; i < rightBranches.Count; i++)
                {
                    var dev = rightBranches[i];
                    if (curRightX + dev.WidthMm > rightRailEnd - 10.0) { overflow = true; break; }
                    DrawComponent2D(pg, dev, curRightX, dinCenterY, pageScale, true, false);
                    DrawCopperBusbarTapToMcb(pg, busXs, busHorizY, curRightX, dev.WidthMm, dinCenterY + (dev.HeightMm / 2.0), phaseColors);

                    double ductX = ox + encW - 54.0 + (i * 12.0);
                    DrawOutgoingCableToBottom(pg, curRightX + (dev.WidthMm / 2.0), dinCenterY - (dev.HeightMm / 2.0),
                        oy + 437.0 + (i * 18.0), ductX, oy, dev.Tag, pageScale);

                    placedRows.Add(new PlacedScheduleRow { Index = placedRows.Count + 1, Device = dev, MountPos = "Right DIN-2" });
                    curRightX += dev.WidthMm + 14.0;
                }
            }
        }

        private static void DrawDirectBusbarMcb(
            Page pg, PanelDevice dev, double x, double centerY, double w, double h,
            bool busbarOnRight, short[] phaseColors, double pageScale)
        {
            double y1 = centerY - (h / 2.0);
            double y2 = centerY + (h / 2.0);
            DrawRect(pg, x, y1, x + w, y2, 0.35, 0, ColorBlack);

            int poles = Math.Max(1, Math.Min(3, (int)Math.Round(h / 18.0)));
            double poleH = h / poles;
            double cx = x + (w / 2.0);

            for (int pIdx = 0; pIdx < poles; pIdx++)
            {
                // Top pole = L1 (Red), Middle = L2 (Yellow), Bottom = L3 (Blue)
                double pyTop = y2 - pIdx * poleH;
                double pyBot = pyTop - poleH;
                double pyMid = (pyTop + pyBot) / 2.0;

                if (pIdx > 0) DrawLine(pg, x, pyTop, x + w, pyTop, 0.18, 0, ColorBlack);

                // Inner busbar bolt terminal & outer cable terminal screw
                DrawCircle(pg, x + w - 9.0, pyMid, 3.3, 0.18, busbarOnRight ? phaseColors[pIdx] : ColorBlack);
                DrawCircle(pg, x + 9.0, pyMid, 3.3, 0.18, busbarOnRight ? ColorBlack : phaseColors[pIdx]);
                DrawLine(pg, x + 18.0, pyBot + 2.0, x + 18.0, pyTop - 2.0, 0.13, 0, ColorBlack);
                DrawLine(pg, x + w - 18.0, pyBot + 2.0, x + w - 18.0, pyTop - 2.0, 0.13, 0, ColorBlack);
            }

            // Center vertical Toggle Handle bar across all 3 horizontal poles
            DrawRect(pg, cx - 6.0, y1 + 3.0, cx + 6.0, y2 - 3.0, 0.25, 0, ColorBlack);
            DrawRect(pg, cx - 14.0, y2 - 12.0, cx - 8.0, y2 - 5.0, 0.18, 0, ColorBlack);

            // Crisp Tag & Model label directly above breaker
            string lbl = dev.Tag + " (" + dev.Detail + ") " + dev.PartNr;
            DrawText(pg, lbl, x, y2 + (2.0 * pageScale), 1.6 * pageScale);
        }

        private static void DrawSideCopperStabs(
            Page pg, double[] busXs, double breakerEdgeX, double centerY, double bH,
            bool isLeftSide, short[] phaseColors)
        {
            double poleH = bH / 3.0;
            for (int pIdx = 0; pIdx < 3; pIdx++)
            {
                double pyMid = (centerY + bH / 2.0) - (pIdx + 0.5) * poleH;
                double srcX = busXs[pIdx];
                short cId = phaseColors[pIdx];
                double x1 = Math.Min(srcX, breakerEdgeX);
                double x2 = Math.Max(srcX, breakerEdgeX);

                // Solid colored copper stab link directly from central RYB busbar into breaker terminal!
                DrawColoredCopperBar(pg, x1, pyMid - 2.2, x2, pyMid + 2.2, cId);
                DrawCircle(pg, srcX, pyMid, 3.5, 0.25, ColorBlack); // Bolt junction on main busbar
            }
        }

        private static void DrawOutgoingSideCableToBottom(
            Page pg, double outerEdgeX, double centerY, double bH, double ductX, double glandY,
            string tag, short[] phaseColors, double pageScale)
        {
            double poleH = bH / 3.0;
            for (int pIdx = 0; pIdx < 3; pIdx++)
            {
                double pyMid = (centerY + bH / 2.0) - (pIdx + 0.5) * poleH;
                double dropX = ductX + (pIdx - 1) * 2.2;
                short cId = phaseColors[pIdx];
                DrawLine(pg, outerEdgeX, pyMid, dropX, pyMid, 0.28, 0, cId);
                DrawLine(pg, dropX, pyMid, dropX, glandY - 22.0, 0.28, 0, cId);
            }

            // Bottom gland & downward exit arrow
            DrawRect(pg, ductX - 5.0, glandY - 7.0, ductX + 5.0, glandY + 8.0, 0.25, 0, ColorBlack);
            DrawLine(pg, ductX - 4.0, glandY - 12.0, ductX, glandY - 22.0, 0.25, 0, ColorBlack);
            DrawLine(pg, ductX + 4.0, glandY - 12.0, ductX, glandY - 22.0, 0.25, 0, ColorBlack);
            DrawText(pg, tag, ductX - 5.0, glandY - (7.0 * pageScale), 1.3 * pageScale);
        }

        private static void DrawCopperBusbarTapToMcb(
            Page pg, double[] busXs, double[] busHorizY,
            double devX, double devW, double devTopY, short[] phaseColors)
        {
            double poleW = devW / 3.0;
            for (int pIdx = 0; pIdx < 3; pIdx++)
            {
                double targetX = devX + (pIdx + 0.5) * poleW;
                double srcBusX = busXs[pIdx];
                double yBar = busHorizY[pIdx];
                short cId = phaseColors[pIdx];

                double xFrom = Math.Min(srcBusX, targetX);
                double xTo = Math.Max(srcBusX, targetX);
                DrawColoredCopperBar(pg, xFrom, yBar - 1.5, xTo, yBar + 1.5, cId);
                DrawCircle(pg, srcBusX, yBar, 3.2, 0.25, ColorBlack);
                DrawColoredCopperBar(pg, targetX - 1.5, devTopY, targetX + 1.5, yBar, cId);
                DrawCircle(pg, targetX, yBar, 2.5, 0.20, ColorBlack);
            }
        }

        private static void DrawOutgoingCableToBottom(
            Page pg, double startX, double startY, double turnY, double ductX, double glandY, string tag, double pageScale)
        {
            DrawLine(pg, startX, startY, startX, turnY, 0.28, 0, ColorBlack);
            DrawLine(pg, startX, turnY, ductX, turnY, 0.28, 0, ColorBlack);
            DrawLine(pg, ductX, turnY, ductX, glandY - 22.0, 0.28, 0, ColorBlack);

            DrawRect(pg, ductX - 5.0, glandY - 7.0, ductX + 5.0, glandY + 8.0, 0.25, 0, ColorBlack);
            DrawLine(pg, ductX - 4.0, glandY - 12.0, ductX, glandY - 22.0, 0.25, 0, ColorBlack);
            DrawLine(pg, ductX + 4.0, glandY - 12.0, ductX, glandY - 22.0, 0.25, 0, ColorBlack);
            DrawText(pg, tag, ductX - 5.0, glandY - (7.0 * pageScale), 1.3 * pageScale);
        }

        private static void DrawAuxCopperBar(Page pg, double x, double y, double width, string label, short colorId, double pageScale)
        {
            DrawColoredCopperBar(pg, x, y, x + width, y + 16.0, colorId);
            for (int i = 0; i < 6; i++)
            {
                double sx = x + 12.0 + i * ((width - 24.0) / 5.0);
                DrawCircle(pg, sx, y + 8.0, 3.0, 0.18, ColorBlack);
            }
            DrawText(pg, label, x + 6.0, y + 20.0, 1.5 * pageScale);
        }

        private static void DrawColoredCopperBar(Page pg, double x1, double y1, double x2, double y2, short colorId)
        {
            if (colorId > 0)
            {
                Rectangle fill = new Rectangle();
                fill.Create(pg);
                fill.SetArea(new PointD(x1, y1), new PointD(x2, y2));
                try { fill.IsSurfaceFilled = true; } catch { }
                ApplyPen(fill, 0.18, 0, colorId);
            }
            // Crisp black outer outline so Yellow and Cyan remain sharp on white background
            DrawRect(pg, x1, y1, x2, y2, 0.20, 0, ColorBlack);
        }

        private static void DrawDinRowsLayout(
            Page pg, double ox, double oy, double encW, double encH, double sparePct, double pageScale,
            List<PanelDevice> devices,
            out List<PlacedScheduleRow> placedRows, out int railsUsed, out double totalWidthUsedMm, out bool overflow)
        {
            DrawEnclosureBase(pg, ox, oy, encW, encH, "DIN RAIL MOUNTING LAYOUT", pageScale);

            DrawWireDuct(pg, ox + 38.0, oy + 38.0, 40.0, encH - 76.0);
            DrawWireDuct(pg, ox + encW - 78.0, oy + 38.0, 40.0, encH - 76.0);
            DrawWireDuct(pg, ox + 78.0, oy + encH - 78.0, encW - 156.0, 40.0);
            DrawWireDuct(pg, ox + 78.0, oy + 38.0, encW - 156.0, 40.0);

            double ductSideInset = 85.0;
            double railStartX = ox + ductSideInset;
            double railEndX = ox + encW - ductSideInset;
            double railSpan = Math.Max(150.0, railEndX - railStartX);
            double padX = 16.0;
            double effectiveMaxX = railStartX + padX + ((railSpan - 2.0 * padX) * (1.0 - sparePct / 100.0));

            double rowStepMm = 230.0;
            double curY = oy + encH - 185.0;
            double curX = railStartX + padX;
            railsUsed = 1;
            totalWidthUsedMm = 0;
            overflow = false;
            placedRows = new List<PlacedScheduleRow>();

            DrawDinRail(pg, railStartX, railEndX, curY, railsUsed, pageScale, false);

            foreach (PanelDevice dev in devices)
            {
                if (curX + dev.WidthMm > effectiveMaxX)
                {
                    DrawWireDuct(pg, railStartX, curY - (rowStepMm / 2.0) - 18.0, railSpan, 36.0);
                    railsUsed++;
                    curY -= rowStepMm;
                    curX = railStartX + padX;
                    if (curY - 110.0 < oy + 80.0) { overflow = true; break; }
                    DrawDinRail(pg, railStartX, railEndX, curY, railsUsed, pageScale, false);
                }

                DrawComponent2D(pg, dev, curX, curY, pageScale, true, false);
                placedRows.Add(new PlacedScheduleRow { Index = placedRows.Count + 1, Device = dev, MountPos = "DIN-" + railsUsed });

                curX += dev.WidthMm + 14.0;
                totalWidthUsedMm += dev.WidthMm;
            }
        }

        private static void DrawEnclosureBase(
            Page pg, double ox, double oy, double encW, double encH, string subtitle, double pageScale)
        {
            DrawText(pg,
                string.Format(CultureInfo.InvariantCulture, "ENCLOSURE {0:F0} x {1:F0} mm — {2}", encW, encH, subtitle),
                ox, oy + encH + (18.0 * pageScale), 2.9 * pageScale);

            DrawRect(pg, ox, oy, ox + encW, oy + encH, 0.50, 0, ColorBlack);
            DrawRect(pg, ox + 15.0, oy + 15.0, ox + encW - 15.0, oy + encH - 15.0, 0.25, 0, ColorBlack);
            DrawRect(pg, ox + 28.0, oy + 28.0, ox + encW - 28.0, oy + encH - 28.0, 0.18, 1, ColorBlack);

            double m = 38.0;
            DrawCircle(pg, ox + m, oy + m, 5.5, 0.25, ColorBlack);
            DrawCircle(pg, ox + encW - m, oy + m, 5.5, 0.25, ColorBlack);
            DrawCircle(pg, ox + m, oy + encH - m, 5.5, 0.25, ColorBlack);
            DrawCircle(pg, ox + encW - m, oy + encH - m, 5.5, 0.25, ColorBlack);

            double topDimY = oy + encH + (7.0 * pageScale);
            DrawLine(pg, ox, oy + encH + 6.0, ox, topDimY + 8.0, 0.18, 0, ColorBlack);
            DrawLine(pg, ox + encW, oy + encH + 6.0, ox + encW, topDimY + 8.0, 0.18, 0, ColorBlack);
            DrawLine(pg, ox, topDimY, ox + encW, topDimY, 0.18, 0, ColorBlack);
            DrawText(pg, string.Format(CultureInfo.InvariantCulture, "W = {0:F0} mm", encW),
                ox + (encW / 2.0) - (14.0 * pageScale), topDimY + (2.0 * pageScale), 2.2 * pageScale);

            double leftDimX = ox - (7.0 * pageScale);
            DrawLine(pg, ox - 6.0, oy, leftDimX - 8.0, oy, 0.18, 0, ColorBlack);
            DrawLine(pg, ox - 6.0, oy + encH, leftDimX - 8.0, oy + encH, 0.18, 0, ColorBlack);
            DrawLine(pg, leftDimX, oy, leftDimX, oy + encH, 0.18, 0, ColorBlack);
            DrawText(pg, string.Format(CultureInfo.InvariantCulture, "H={0:F0}mm", encH),
                leftDimX - (19.0 * pageScale), oy + (encH / 2.0), 2.2 * pageScale);
        }

        private static void DrawWireDuct(Page pg, double x, double y, double w, double h)
        {
            DrawRect(pg, x, y, x + w, y + h, 0.18, 1, ColorBlack);
            if (w > h)
            {
                DrawLine(pg, x, y + h * 0.25, x + w, y + h * 0.25, 0.13, 1, ColorBlack);
                DrawLine(pg, x, y + h * 0.75, x + w, y + h * 0.75, 0.13, 1, ColorBlack);
            }
            else
            {
                DrawLine(pg, x + w * 0.25, y, x + w * 0.25, y + h, 0.13, 1, ColorBlack);
                DrawLine(pg, x + w * 0.75, y, x + w * 0.75, y + h, 0.13, 1, ColorBlack);
            }
        }

        private static void DrawDinRail(Page pg, double rx1, double rx2, double centerY, int railIdx, double pageScale, bool labelLeft)
        {
            double halfH = 17.5;
            double lip = 5.0;
            DrawRect(pg, rx1, centerY - halfH, rx2, centerY + halfH, 0.25, 0, ColorBlack);
            DrawLine(pg, rx1, centerY - halfH + lip, rx2, centerY - halfH + lip, 0.18, 0, ColorBlack);
            DrawLine(pg, rx1, centerY + halfH - lip, rx2, centerY + halfH - lip, 0.18, 0, ColorBlack);

            DrawRect(pg, rx1 + 2.0, centerY - 21.0, rx1 + 10.0, centerY + 21.0, 0.25, 0, ColorBlack);
            DrawRect(pg, rx2 - 10.0, centerY - 21.0, rx2 - 2.0, centerY + 21.0, 0.25, 0, ColorBlack);

            double lblX = labelLeft ? (rx1 + 2.0) : (rx2 - 48.0);
            DrawText(pg, "DIN-" + railIdx, lblX, centerY - 34.0, 1.7 * pageScale);
        }

        private static void DrawComponent2D(Page pg, PanelDevice dev, double x, double centerY, double pageScale, bool drawLabels, bool horizontal)
        {
            double y1 = centerY - (dev.HeightMm / 2.0);
            double y2 = centerY + (dev.HeightMm / 2.0);
            double x2 = x + dev.WidthMm;

            DrawRect(pg, x, y1, x2, y2, 0.35, 0, ColorBlack);

            switch (dev.Kind)
            {
                case DeviceKind.Mccb:
                    DrawMccbFootprint(pg, x, y1, dev.WidthMm, dev.HeightMm, pageScale);
                    break;
                case DeviceKind.Mcb:
                    DrawMcbFootprint(pg, x, y1, dev.WidthMm, dev.HeightMm);
                    break;
                case DeviceKind.Contactor:
                    DrawContactorFootprint(pg, x, y1, dev.WidthMm, dev.HeightMm, pageScale);
                    break;
                default:
                    DrawGenericFootprint(pg, x, y1, dev.WidthMm, dev.HeightMm);
                    break;
            }

            if (drawLabels)
            {
                DrawText(pg, dev.Tag, x + 2.0, y1 - (4.5 * pageScale), 1.8 * pageScale);
                string sub = !string.IsNullOrEmpty(dev.Detail) ? dev.Detail : dev.PartNr;
                if (!string.IsNullOrEmpty(sub))
                {
                    if (sub.Length > 10) sub = sub.Substring(0, 10);
                    DrawText(pg, sub, x + 2.0, y1 - (8.8 * pageScale), 1.4 * pageScale);
                }
            }
        }

        private static void DrawMccbFootprint(Page pg, double x, double y1, double w, double h, double pageScale)
        {
            double poleW = w / 3.0;
            double termH = Math.Min(20.0, h * 0.14);
            short[] poleCols = { ColorRed, ColorYellow, ColorBlue };
            for (int i = 0; i < 3; i++)
            {
                double px = x + i * poleW;
                DrawRect(pg, px + 3.0, y1 + h - termH - 4.0, px + poleW - 3.0, y1 + h - 4.0, 0.18, 0, ColorBlack);
                DrawCircle(pg, px + poleW / 2.0, y1 + h - (termH / 2.0) - 4.0, 4.2, 0.22, poleCols[i]);

                DrawRect(pg, px + 3.0, y1 + 4.0, px + poleW - 3.0, y1 + termH + 4.0, 0.18, 0, ColorBlack);
                DrawCircle(pg, px + poleW / 2.0, y1 + (termH / 2.0) + 4.0, 4.2, 0.22, poleCols[i]);
            }

            double cx = x + w / 2.0;
            double cy = y1 + h / 2.0;
            DrawRect(pg, x + 8.0, y1 + termH + 10.0, x + w - 8.0, y1 + h - termH - 10.0, 0.25, 0, ColorBlack);

            double boxR = Math.Min(w, h) * 0.22;
            DrawRect(pg, cx - boxR, cy - boxR, cx + boxR, cy + boxR, 0.25, 0, ColorBlack);
            DrawCircle(pg, cx, cy, boxR * 0.65, 0.18, ColorBlack);
            DrawRect(pg, cx - boxR * 0.55, cy - 4.5, cx + boxR * 0.55, cy + 4.5, 0.25, 0, ColorBlack);
            DrawCircle(pg, x + w - 16.0, cy - boxR + 6.0, 3.2, 0.18, ColorRed);
            DrawText(pg, "NSX100F", x + 10.0, cy + boxR + 7.0, 1.5 * pageScale);
        }

        private static void DrawMcbFootprint(Page pg, double x, double y1, double w, double h)
        {
            int poles = Math.Max(1, Math.Min(4, (int)Math.Round(w / 18.0)));
            double poleW = w / poles;
            double cy = y1 + h / 2.0;

            for (int i = 0; i < poles; i++)
            {
                double px = x + i * poleW;
                if (i > 0) DrawLine(pg, px, y1, px, y1 + h, 0.18, 0, ColorBlack);
                DrawCircle(pg, px + poleW / 2.0, y1 + h - 9.0, 3.5, 0.18, ColorBlack);
                DrawCircle(pg, px + poleW / 2.0, y1 + 9.0, 3.5, 0.18, ColorBlack);
                DrawLine(pg, px + 3.0, y1 + h - 18.0, px + poleW - 3.0, y1 + h - 18.0, 0.13, 0, ColorBlack);
                DrawLine(pg, px + 3.0, y1 + 18.0, px + poleW - 3.0, y1 + 18.0, 0.13, 0, ColorBlack);
            }

            DrawRect(pg, x + 3.0, cy - 6.0, x + w - 3.0, cy + 6.0, 0.25, 0, ColorBlack);
            DrawRect(pg, x + 5.0, cy + 10.0, x + 13.0, cy + 16.0, 0.18, 0, ColorBlack);
            DrawRect(pg, (x + w / 2.0) - 4.0, y1 - 3.0, (x + w / 2.0) + 4.0, y1 + 2.0, 0.18, 0, ColorBlack);
        }

        private static void DrawContactorFootprint(Page pg, double x, double y1, double w, double h, double pageScale)
        {
            double cy = y1 + h / 2.0;
            double colW = w / 4.0;
            for (int i = 0; i < 4; i++)
            {
                double cx = x + (i + 0.5) * colW;
                DrawCircle(pg, cx, y1 + h - 8.5, 3.0, 0.18, ColorBlack);
                DrawCircle(pg, cx, y1 + 8.5, 3.0, 0.18, ColorBlack);
            }
            DrawLine(pg, x + 2.0, y1 + h - 17.0, x + w - 2.0, y1 + h - 17.0, 0.18, 0, ColorBlack);
            DrawLine(pg, x + 2.0, y1 + 17.0, x + w - 2.0, y1 + 17.0, 0.18, 0, ColorBlack);

            DrawRect(pg, x + 6.0, cy - 12.0, x + w - 6.0, cy + 12.0, 0.25, 0, ColorBlack);
            DrawRect(pg, (x + w / 2.0) - 6.0, cy - 4.0, (x + w / 2.0) + 6.0, cy + 4.0, 0.18, 0, ColorBlack);
            DrawText(pg, "KM", x + 8.0, cy + 15.0, 1.4 * pageScale);
        }

        private static void DrawGenericFootprint(Page pg, double x, double y1, double w, double h)
        {
            DrawRect(pg, x + 4.0, y1 + 4.0, x + w - 4.0, y1 + h - 4.0, 0.18, 0, ColorBlack);
            DrawCircle(pg, x + w * 0.3, y1 + h - 8.0, 2.8, 0.18, ColorBlack);
            DrawCircle(pg, x + w * 0.7, y1 + h - 8.0, 2.8, 0.18, ColorBlack);
            DrawCircle(pg, x + w * 0.3, y1 + 8.0, 2.8, 0.18, ColorBlack);
            DrawCircle(pg, x + w * 0.7, y1 + 8.0, 2.8, 0.18, ColorBlack);
        }

        private static void DrawScheduleTable(
            Page pg, double tx, double topY, double tableW, List<PlacedScheduleRow> rows,
            bool isBottomSplit, bool useBusbarMount, bool colorRyb, double encW, double encH, double pageScale)
        {
            double rowH = 12.0 * pageScale;
            double totalH = rowH * (rows.Count + 1);
            double bottomY = Math.Max(44.0 * pageScale, topY - totalH);

            DrawText(pg, "PANEL EQUIPMENT & BILL OF MATERIALS", tx, topY + (8.0 * pageScale), 2.8 * pageScale);
            DrawRect(pg, tx, bottomY, tx + tableW, topY, 0.35, 0, ColorBlack);

            double[] colFracs = { 0.06, 0.11, 0.11, 0.25, 0.18, 0.13, 0.16 };
            string[] headers = { "#", "TAG", "TYPE", "SCHNEIDER MODEL", "PART NO.", "W x H", "MOUNTING" };

            double curColX = tx;
            for (int c = 0; c < colFracs.Length; c++)
            {
                DrawText(pg, headers[c], curColX + (1.6 * pageScale), topY - (7.5 * pageScale), 1.8 * pageScale);
                curColX += tableW * colFracs[c];
                if (c < colFracs.Length - 1)
                    DrawLine(pg, curColX, bottomY, curColX, topY, 0.18, 0, ColorBlack);
            }
            DrawLine(pg, tx, topY - rowH, tx + tableW, topY - rowH, 0.30, 0, ColorBlack);

            for (int r = 0; r < rows.Count; r++)
            {
                double ryTop = topY - (r + 1) * rowH;
                double ryBot = ryTop - rowH;
                if (ryBot < bottomY - 1.0) break;

                DrawLine(pg, tx, ryBot, tx + tableW, ryBot, 0.18, 0, ColorBlack);
                var item = rows[r];
                string kindTxt = item.Device.Kind.ToString().ToUpperInvariant();
                string sizeTxt = string.Format(CultureInfo.InvariantCulture, "{0:F0}x{1:F0}", item.Device.WidthMm, item.Device.HeightMm);
                string modelTxt = !string.IsNullOrEmpty(item.Device.ModelName) ? item.Device.ModelName : item.Device.Detail;
                string[] vals =
                {
                    item.Index.ToString(CultureInfo.InvariantCulture),
                    item.Device.Tag,
                    kindTxt,
                    string.IsNullOrEmpty(modelTxt) ? "-" : modelTxt,
                    string.IsNullOrEmpty(item.Device.PartNr) ? "-" : item.Device.PartNr,
                    sizeTxt,
                    item.MountPos
                };

                double cx = tx;
                for (int c = 0; c < vals.Length; c++)
                {
                    string v = vals[c];
                    int cap = c == 3 ? 25 : 17;
                    if (v.Length > cap) v = v.Substring(0, cap - 1) + ".";
                    DrawText(pg, v, cx + (1.6 * pageScale), ryBot + (3.6 * pageScale), 1.6 * pageScale);
                    cx += tableW * colFracs[c];
                }
            }

            if (isBottomSplit)
            {
                double noteY = bottomY - (14.0 * pageScale);
                DrawText(pg, "PANEL ARCHITECTURE & COLOR LEGEND (R-Y-B):", tx, noteY, 2.1 * pageScale);
                DrawText(pg, string.Format(CultureInfo.InvariantCulture,
                    "- Enclosure: {0:F0} x {1:F0} x 250 mm (Schneider Spacial NSYCRN86250) | Mounting: {2}",
                    encW, encH, useBusbarMount ? "Direct Busbar Pan (No Omega DIN Rail)" : "DIN Rail Split"),
                    tx, noteY - (8.0 * pageScale), 1.6 * pageScale);
                DrawText(pg, "- Main Incomer: -Q0 ComPact NSX100F TM40D 3P (Part: LV429634) Bottom Center | Bottom Entry",
                    tx, noteY - (15.0 * pageScale), 1.6 * pageScale);
                DrawText(pg, "- Branch Breakers: 2x Left (-Q1,-Q2) + 2x Right (-Q3,-Q4) Acti9 iC60N 3P C16A (A9F74316) | Bottom Exit",
                    tx, noteY - (22.0 * pageScale), 1.6 * pageScale);

                if (colorRyb)
                {
                    double legY = noteY - (33.0 * pageScale);
                    DrawColoredCopperBar(pg, tx, legY, tx + 24.0, legY + 10.0, ColorRed);
                    DrawText(pg, "L1 = RED", tx + 30.0, legY + 1.0, 1.5 * pageScale);

                    DrawColoredCopperBar(pg, tx + 135.0, legY, tx + 159.0, legY + 10.0, ColorYellow);
                    DrawText(pg, "L2 = YELLOW", tx + 165.0, legY + 1.0, 1.5 * pageScale);

                    DrawColoredCopperBar(pg, tx + 295.0, legY, tx + 319.0, legY + 10.0, ColorBlue);
                    DrawText(pg, "L3 = BLUE", tx + 325.0, legY + 1.0, 1.5 * pageScale);

                    DrawColoredCopperBar(pg, tx + 435.0, legY, tx + 459.0, legY + 10.0, ColorCyan);
                    DrawText(pg, "N = CYAN", tx + 465.0, legY + 1.0, 1.5 * pageScale);

                    DrawColoredCopperBar(pg, tx + 575.0, legY, tx + 599.0, legY + 10.0, ColorGreen);
                    DrawText(pg, "PE = GREEN", tx + 605.0, legY + 1.0, 1.5 * pageScale);
                }
            }
        }

        private static void DrawRect(Page pg, double x1, double y1, double x2, double y2, double lineWidth, short styleId, short colorId)
        {
            Rectangle r = new Rectangle();
            r.Create(pg);
            r.SetArea(new PointD(x1, y1), new PointD(x2, y2));
            ApplyPen(r, lineWidth, styleId, colorId);
        }

        internal static void DrawLine(Page pg, double x1, double y1, double x2, double y2, double lineWidth, short styleId, short colorId)
        {
            Line l = new Line();
            l.Create(pg, new PointD(x1, y1), new PointD(x2, y2));
            ApplyPen(l, lineWidth, styleId, colorId);
        }

        private static void DrawCircle(Page pg, double cx, double cy, double radius, double lineWidth, short colorId)
        {
            Arc a = new Arc();
            a.Create(pg);
            a.SetCircle(new PointD(cx, cy), radius);
            ApplyPen(a, lineWidth, 0, colorId);
        }

        internal static void DrawText(Page pg, string content, double x, double y, double height)
        {
            Text t = new Text();
            t.Create(pg, content ?? "", height);
            t.Location = new PointD(x, y);
        }

        internal static void ApplyPen(GraphicalPlacement gp, double width, short styleId, short colorId)
        {
            try
            {
                Pen p = new Pen();
                p.Width = width;
                if (styleId > 0) p.StyleId = styleId;
                if (colorId > 0) p.ColorId = colorId;
                gp.Pen = p;
            }
            catch { }
        }

        internal static PanelDevice PickMainBreaker(List<PanelDevice> devices)
        {
            return devices.FirstOrDefault(d =>
                d.Kind == DeviceKind.Mccb ||
                string.Equals(d.Tag, "-Q0", StringComparison.OrdinalIgnoreCase) ||
                (d.Detail ?? "").IndexOf("Main", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal static List<PanelDevice> CollectPanelDevices(Project p, bool autoAssignParts)
        {
            var list = new List<PanelDevice>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Page pg in p.Pages)
            {
                string pt = pg.PageType.ToString();
                if (pt != "Circuit" && pt != "CircuitSingleLine") continue;

                foreach (Function f in pg.Functions)
                {
                    if (!f.IsMainFunction) continue;
                    string tag = EplanInspector.GetEffectiveDeviceTag(f);
                    if (string.IsNullOrEmpty(tag) || !seen.Add(tag)) continue;

                    string part = "";
                    if (f.ArticleReferences != null && f.ArticleReferences.Length > 0)
                        part = f.ArticleReferences[0].PartNr ?? "";
                    string typeNot = EplanSafety.SafeProp(() => f.Properties.FUNC_TYPENOTATION);
                    string techChar = EplanSafety.SafeProp(() => f.Properties.FUNC_TECHNICAL_CHARACTERISTIC);
                    string funcTxt = EplanSafety.SafeProp(() => f.Properties.FUNC_TEXT);

                    double w;
                    double h;
                    double d;
                    DeviceKind kind;
                    string defaultPart;
                    string defaultModel;
                    EstimateSpecs(tag, part, typeNot, techChar, funcTxt,
                        out w, out h, out d, out kind, out defaultPart, out defaultModel);

                    if (autoAssignParts && string.IsNullOrWhiteSpace(part) && !string.IsNullOrEmpty(defaultPart))
                    {
                        part = defaultPart;
                        typeNot = string.IsNullOrWhiteSpace(typeNot) ? defaultModel : typeNot;
                        try
                        {
                            if (f.CanHaveArticleData) f.AddArticleReference(part, "1", 1);
                            f.Properties.FUNC_TYPENOTATION.Set(typeNot);
                        }
                        catch { }
                    }
                    else if (string.IsNullOrEmpty(part) && !string.IsNullOrEmpty(typeNot))
                    {
                        part = typeNot;
                    }

                    list.Add(new PanelDevice
                    {
                        Tag = tag,
                        PartNr = part,
                        ModelName = !string.IsNullOrEmpty(typeNot) ? typeNot : defaultModel,
                        Detail = !string.IsNullOrEmpty(techChar) ? techChar : funcTxt,
                        WidthMm = w,
                        HeightMm = h,
                        DepthMm = d,
                        Kind = kind
                    });
                }
            }

            return list.OrderBy(d => d.Tag, StringComparer.OrdinalIgnoreCase).Take(80).ToList();
        }

        private static void EstimateSpecs(
            string tag, string partNr, string typeNot, string techChar, string funcTxt,
            out double widthMm, out double heightMm, out double depthMm, out DeviceKind kind,
            out string defaultPart, out string defaultModel)
        {
            string upTag = (tag ?? "").ToUpperInvariant();
            string upInfo = ((partNr ?? "") + " " + (typeNot ?? "") + " " + (techChar ?? "") + " " + (funcTxt ?? "")).ToUpperInvariant();

            if (upInfo.Contains("NSX") || upInfo.Contains("MCCB") || upTag == "-Q0" ||
                upInfo.Contains("INCOMER") || upInfo.Contains("MAIN") ||
                upInfo.Contains("250A") || upInfo.Contains("160A") || upInfo.Contains("100A") || upInfo.Contains("63A"))
            {
                widthMm = 105;
                heightMm = 161;
                depthMm = 86;
                kind = DeviceKind.Mccb;
                if (upInfo.Contains("4P"))
                {
                    widthMm = 140;
                    defaultPart = "LV429640";
                    defaultModel = "ComPact NSX100F TM40D 4P";
                }
                else
                {
                    defaultPart = "LV429634";
                    defaultModel = "ComPact NSX100F TM40D 3P";
                }
            }
            else if (upTag.Contains("-Q") || upTag.Contains("-QM"))
            {
                if (upInfo.Contains("1P"))
                {
                    widthMm = 18;
                    defaultPart = "A9F74116";
                    defaultModel = "Acti9 iC60N 1P C16A";
                }
                else if (upInfo.Contains("2P"))
                {
                    widthMm = 36;
                    defaultPart = "A9F74216";
                    defaultModel = "Acti9 iC60N 2P C16A";
                }
                else
                {
                    widthMm = 54;
                    defaultPart = "A9F74316";
                    defaultModel = "Acti9 iC60N 3P C16A";
                }
                heightMm = 85;
                depthMm = 73;
                kind = DeviceKind.Mcb;
            }
            else if (upTag.Contains("-K") || upTag.Contains("-KM"))
            {
                widthMm = 45;
                heightMm = 85;
                depthMm = 90;
                kind = DeviceKind.Contactor;
                defaultPart = "LC1D18M7";
                defaultModel = "TeSys D Contactor 18A";
            }
            else if (upTag.Contains("-T") || upTag.Contains("-G"))
            {
                widthMm = 90;
                heightMm = 110;
                depthMm = 100;
                kind = DeviceKind.Generic;
                defaultPart = "ABL8RPS24050";
                defaultModel = "Phaseo PSU 24VDC 5A";
            }
            else if (upTag.Contains("-F"))
            {
                widthMm = 18;
                heightMm = 80;
                depthMm = 73;
                kind = DeviceKind.Mcb;
                defaultPart = "A9F74106";
                defaultModel = "Acti9 iC60N 1P C6A";
            }
            else
            {
                widthMm = 45;
                heightMm = 80;
                depthMm = 75;
                kind = DeviceKind.Generic;
                defaultPart = "";
                defaultModel = "";
            }
        }

        internal enum DeviceKind
        {
            Mccb,
            Mcb,
            Contactor,
            Generic
        }

        internal sealed class PanelDevice
        {
            public string Tag;
            public string PartNr;
            public string ModelName;
            public string Detail;
            public double WidthMm;
            public double HeightMm;
            public double DepthMm;
            public DeviceKind Kind;
        }

        private sealed class PlacedScheduleRow
        {
            public int Index;
            public PanelDevice Device;
            public string MountPos;
        }
    }
}
