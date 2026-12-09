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
    /// supporting Bottom-Incomer MCCB + Central Copper Busbars + Symmetrical L/R Branch Breakers
    /// with Bottom Cable Entry/Exit as well as multi-row DIN Layouts.
    /// </summary>
    internal static class EplanPanelLayout
    {
        public static Dictionary<string, object> Generate2DPanelLayout(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageName = EplanSafety.GetArgString(args, "pageName", "PANEL-01").Trim();
            string counter = EplanSafety.GetArgString(args, "counter", "").Trim();
            string title = EplanSafety.GetArgString(args, "title", "2D Panel Mounting Layout (AI-Engineer)").Trim();
            string plotFrame = EplanSafety.GetArgString(args, "plotFrame", "FN1_001").Trim();
            string layoutStyle = EplanSafety.GetArgString(args, "layoutStyle", "auto").Trim().ToLowerInvariant();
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

            // Decide whether to render the Bottom-Incomer + Copper Busbar + Split L/R layout
            PanelDevice mainDev = PickMainBreaker(devices);
            var branchDevs = devices.Where(d => !object.ReferenceEquals(d, mainDev)).ToList();
            bool useBottomSplit = layoutStyle == "bottom_incomer_split" ||
                (layoutStyle == "auto" && mainDev != null && branchDevs.Count >= 2 && branchDevs.Count <= 8);

            bool hasCustomW = args != null && args.ContainsKey("enclosureWidthMm");
            bool hasCustomH = args != null && args.ContainsKey("enclosureHeightMm");
            double enclosureW = hasCustomW
                ? Math.Max(400.0, EplanSafety.GetArgDouble(args, "enclosureWidthMm", 600.0))
                : (useBottomSplit ? ComputeSuitableSplitWidth(branchDevs) : 800.0);
            double enclosureH = hasCustomH
                ? Math.Max(400.0, EplanSafety.GetArgDouble(args, "enclosureHeightMm", 800.0))
                : (useBottomSplit ? ComputeSuitableSplitHeight(branchDevs) : 1000.0);

            Page pg = PrepareLayoutPage(p, pageName, counter, title, plotFrame, enclosureW, enclosureH);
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
                    mainDev, branchDevs, out placedRows, out railsUsed, out totalWidthUsedMm, out overflow);
            }
            else
            {
                DrawDinRowsLayout(
                    pg, originX, originY, enclosureW, enclosureH, sparePct, pageScale,
                    devices, out placedRows, out railsUsed, out totalWidthUsedMm, out overflow);
            }

            // Equipment & Busbar Schedule Table on the right side of the A3 sheet
            double tableX = originX + enclosureW + (16.0 * pageScale);
            double maxTableW = sheetW - tableX - (10.0 * pageScale);
            if (maxTableW >= 550.0)
            {
                DrawScheduleTable(pg, tableX, originY + enclosureH, maxTableW, placedRows, useBottomSplit, enclosureW, enclosureH, pageScale);
            }

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "Scale 1:{0:F0} | Enclosure {1:F0}x{2:F0}mm ({3}) | Placed {4}/{5} devices | Cu Busbar: 3P+N+PE | Entry: Bottom",
                pageScale, enclosureW, enclosureH,
                useBottomSplit ? "Bottom MCCB + Cu Busbars + L/R Split" : "DIN Rows",
                placedRows.Count, devices.Count);

            DrawText(pg, summary, originX, originY - (14.0 * pageScale), 2.2 * pageScale);

            var res = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "pageName", pg.Name ?? "" },
                { "focusPageName", pg.Name ?? "" },
                { "layoutStyle", useBottomSplit ? "bottom_incomer_split" : "din_rows" },
                { "scale", "1 : " + pageScale.ToString("F0", CultureInfo.InvariantCulture) },
                { "enclosureWidthMm", enclosureW },
                { "enclosureHeightMm", enclosureH },
                { "totalDevicesInProject", devices.Count },
                { "placedDevicesCount", placedRows.Count },
                { "dinRailsUsed", railsUsed },
                { "totalDinWidthMm", Math.Round(totalWidthUsedMm, 1) },
                { "capacityOverflow", overflow },
                { "summary", summary }
            };
            EplanSafety.AppendAudit("generate_2d_panel_layout", elkPath, res, true);
            return res;
        }

        private static Page PrepareLayoutPage(
            Project p, string pageName, string counter, string title, string plotFrame, double encW, double encH)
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

        private static double ComputePageScale(double paperW, double paperH, double encW, double encH)
        {
            double pageScale = (encH <= 1100.0 && encW <= 1150.0) ? 5.0 : 10.0;
            if (paperH * pageScale < encH + 340.0 || paperW * pageScale < encW + 600.0)
            {
                pageScale = Math.Max(pageScale, Math.Ceiling(Math.Max((encH + 380.0) / paperH, (encW + 700.0) / paperW)));
            }
            return pageScale;
        }

        private static double ComputeSuitableSplitWidth(List<PanelDevice> branches)
        {
            int perSideMaxCols = Math.Max(2, (int)Math.Ceiling(branches.Count / 2.0));
            double wingWidth = perSideMaxCols * 54.0 + (perSideMaxCols - 1) * 14.0 + 40.0;
            double total = Math.Max(600.0, (2.0 * wingWidth) + 150.0 + 110.0);
            return Math.Ceiling(total / 50.0) * 50.0;
        }

        private static double ComputeSuitableSplitHeight(List<PanelDevice> branches)
        {
            return branches.Count <= 4 ? 800.0 : 950.0;
        }

        private static void DrawBottomIncomerSplitLayout(
            Page pg, double ox, double oy, double encW, double encH, double pageScale,
            PanelDevice mainDev, List<PanelDevice> branches,
            out List<PlacedScheduleRow> placedRows, out int railsUsed, out double totalWidthUsedMm, out bool overflow)
        {
            placedRows = new List<PlacedScheduleRow>();
            railsUsed = 2; // Left Wing DIN-1 + Right Wing DIN-2
            totalWidthUsedMm = mainDev.WidthMm + branches.Sum(b => b.WidthMm);
            overflow = false;

            DrawEnclosureBase(pg, ox, oy, encW, encH, "MAIN MDB + Cu BUSBARS + BOTTOM ENTRY", pageScale);

            double cx = ox + (encW / 2.0);
            double mainX = cx - (mainDev.WidthMm / 2.0);
            double mainBotY = oy + 115.0;
            double mainCenterY = mainBotY + (mainDev.HeightMm / 2.0);
            double mainTopY = mainBotY + mainDev.HeightMm;

            // 1. Bottom Gland Plate & Incoming Cable into -Q0 bottom terminals
            DrawRect(pg, ox + 38.0, oy - 6.0, ox + encW - 38.0, oy + 10.0, 0.25, 0);
            DrawRect(pg, cx - 22.0, oy - 10.0, cx + 22.0, oy + 14.0, 0.35, 0); // Main Gland
            DrawText(pg, "GL-IN", cx - 14.0, oy - (5.0 * pageScale), 1.4 * pageScale);

            double polePitch = mainDev.WidthMm / 3.0;
            for (int pIdx = -1; pIdx <= 1; pIdx++)
            {
                double xGland = cx + pIdx * 10.0;
                double xTerm = cx + pIdx * polePitch;
                DrawLine(pg, xGland, oy - 28.0, xGland, oy + 20.0, 0.30, 0);
                DrawLine(pg, xGland, oy + 20.0, xTerm, oy + 52.0, 0.30, 0);
                DrawLine(pg, xTerm, oy + 52.0, xTerm, mainBotY, 0.30, 0);
            }
            // Upward arrow chevron on incoming feeder
            DrawLine(pg, cx - 8.0, oy + 22.0, cx, oy + 34.0, 0.30, 0);
            DrawLine(pg, cx + 8.0, oy + 22.0, cx, oy + 34.0, 0.30, 0);
            DrawText(pg, "INCOMING 4x10mm2 Cu (BOTTOM)", cx - 52.0, oy - (10.0 * pageScale), 1.6 * pageScale);

            // 2. Copper PE & N Bars at Bottom-Left / Bottom-Right
            DrawAuxCopperBar(pg, ox + 40.0, oy + 52.0, 120.0, "PE BAR (Cu)", pageScale);
            DrawAuxCopperBar(pg, ox + encW - 160.0, oy + 52.0, 120.0, "N BAR (Cu)", pageScale);

            // 3. Main MCCB (-Q0) at Bottom Center
            DrawComponent2D(pg, mainDev, mainX, mainCenterY, pageScale, false);
            DrawText(pg, mainDev.Tag + " (MAIN)\n" + mainDev.PartNr + "\n" + mainDev.Detail,
                cx + (mainDev.WidthMm / 2.0) + 10.0, mainCenterY + 12.0, 1.8 * pageScale);

            placedRows.Add(new PlacedScheduleRow
            {
                Index = 1,
                Device = mainDev,
                MountPos = "Bottom Center"
            });

            // 4. Vertical 3-Phase Copper Busbars rising from top of -Q0 up the center spine
            double busTopY = oy + encH - 55.0;
            double[] busXs = { cx - 24.0, cx, cx + 24.0 };
            string[] phaseNames = { "L1", "L2", "L3" };

            for (int i = 0; i < 3; i++)
            {
                double xMainTerm = cx + (i - 1) * polePitch;
                double jogY = mainTopY + 18.0;
                DrawLine(pg, xMainTerm, mainTopY, xMainTerm, jogY, 0.35, 0);
                DrawLine(pg, xMainTerm, jogY, busXs[i], jogY + 14.0, 0.35, 0);
                // Double-line copper busbar strip (4mm wide front elevation)
                DrawRect(pg, busXs[i] - 2.0, jogY + 14.0, busXs[i] + 2.0, busTopY, 0.30, 0);
                DrawText(pg, phaseNames[i], busXs[i] - 4.0, busTopY + 6.0, 1.5 * pageScale);
            }

            // Busbar Insulated Support Cleats
            DrawRect(pg, cx - 34.0, mainTopY + 54.0, cx + 34.0, mainTopY + 66.0, 0.18, 1);
            DrawRect(pg, cx - 34.0, busTopY - 22.0, cx + 34.0, busTopY - 10.0, 0.18, 1);
            DrawText(pg, "Cu BUSBAR 3x(20x5mm)", cx - 54.0, busTopY + 20.0, 1.6 * pageScale);

            // 5. Split Branches: Left Wing (DIN-1) & Right Wing (DIN-2)
            int leftCount = (int)Math.Ceiling(branches.Count / 2.0);
            var leftBranches = branches.Take(leftCount).ToList();
            var rightBranches = branches.Skip(leftCount).ToList();

            double dinCenterY = oy + encH - 220.0;
            double[] busHorizY = { dinCenterY + 84.0, dinCenterY + 100.0, dinCenterY + 116.0 };

            // Left DIN Rail + Left Wing Breakers + Tap-offs + Bottom Outgoing Cables
            double leftRailStart = ox + 78.0;
            double leftRailEnd = cx - 44.0;
            DrawDinRail(pg, leftRailStart, leftRailEnd, dinCenterY, 1, pageScale, true);

            double curLeftX = leftRailStart + 18.0;
            for (int i = 0; i < leftBranches.Count; i++)
            {
                var dev = leftBranches[i];
                if (curLeftX + dev.WidthMm > leftRailEnd - 10.0) { overflow = true; break; }
                DrawComponent2D(pg, dev, curLeftX, dinCenterY, pageScale, true);
                DrawCopperBusbarTapToMcb(pg, busXs, busHorizY, curLeftX, dev.WidthMm, dinCenterY + (dev.HeightMm / 2.0), true);

                // Outgoing cable routed down Left Vertical Cableway to Bottom Gland
                double ductX = ox + 42.0 + (i * 12.0);
                DrawOutgoingCableToBottom(pg, curLeftX + (dev.WidthMm / 2.0), dinCenterY - (dev.HeightMm / 2.0),
                    oy + 455.0 - (i * 18.0), ductX, oy, dev.Tag, pageScale);

                placedRows.Add(new PlacedScheduleRow
                {
                    Index = placedRows.Count + 1,
                    Device = dev,
                    MountPos = "Left DIN-1"
                });
                curLeftX += dev.WidthMm + 14.0;
            }

            // Right DIN Rail + Right Wing Breakers + Tap-offs + Bottom Outgoing Cables
            double rightRailStart = cx + 44.0;
            double rightRailEnd = ox + encW - 78.0;
            DrawDinRail(pg, rightRailStart, rightRailEnd, dinCenterY, 2, pageScale, false);

            double curRightX = rightRailStart + 16.0;
            for (int i = 0; i < rightBranches.Count; i++)
            {
                var dev = rightBranches[i];
                if (curRightX + dev.WidthMm > rightRailEnd - 10.0) { overflow = true; break; }
                DrawComponent2D(pg, dev, curRightX, dinCenterY, pageScale, true);
                DrawCopperBusbarTapToMcb(pg, busXs, busHorizY, curRightX, dev.WidthMm, dinCenterY + (dev.HeightMm / 2.0), false);

                // Outgoing cable routed down Right Vertical Cableway to Bottom Gland
                double ductX = ox + encW - 54.0 + (i * 12.0);
                DrawOutgoingCableToBottom(pg, curRightX + (dev.WidthMm / 2.0), dinCenterY - (dev.HeightMm / 2.0),
                    oy + 437.0 + (i * 18.0), ductX, oy, dev.Tag, pageScale);

                placedRows.Add(new PlacedScheduleRow
                {
                    Index = placedRows.Count + 1,
                    Device = dev,
                    MountPos = "Right DIN-2"
                });
                curRightX += dev.WidthMm + 14.0;
            }
        }

        private static void DrawCopperBusbarTapToMcb(
            Page pg, double[] busXs, double[] busHorizY,
            double devX, double devW, double devTopY, bool isLeftSide)
        {
            double poleW = devW / 3.0;
            for (int pIdx = 0; pIdx < 3; pIdx++)
            {
                double targetX = devX + (pIdx + 0.5) * poleW;
                double srcBusX = busXs[pIdx];
                double yBar = busHorizY[pIdx];

                // Horizontal copper tap from main vertical busbar over the breaker pole
                double xFrom = Math.Min(srcBusX, targetX);
                double xTo = Math.Max(srcBusX, targetX);
                DrawRect(pg, xFrom, yBar - 1.5, xTo, yBar + 1.5, 0.25, 0);
                DrawCircle(pg, srcBusX, yBar, 3.2, 0.25); // Copper busbar bolt tap point

                // Vertical copper drop into MCB top terminal
                DrawRect(pg, targetX - 1.5, devTopY, targetX + 1.5, yBar, 0.25, 0);
                DrawCircle(pg, targetX, yBar, 2.5, 0.20);
            }
        }

        private static void DrawOutgoingCableToBottom(
            Page pg, double startX, double startY, double turnY, double ductX, double glandY, string tag, double pageScale)
        {
            DrawLine(pg, startX, startY, startX, turnY, 0.28, 0);
            DrawLine(pg, startX, turnY, ductX, turnY, 0.28, 0);
            DrawLine(pg, ductX, turnY, ductX, glandY - 22.0, 0.28, 0);

            // Cable gland on bottom wall + downward exit chevron
            DrawRect(pg, ductX - 5.0, glandY - 7.0, ductX + 5.0, glandY + 8.0, 0.25, 0);
            DrawLine(pg, ductX - 4.0, glandY - 12.0, ductX, glandY - 22.0, 0.25, 0);
            DrawLine(pg, ductX + 4.0, glandY - 12.0, ductX, glandY - 22.0, 0.25, 0);
            DrawText(pg, tag, ductX - 5.0, glandY - (7.0 * pageScale), 1.3 * pageScale);
        }

        private static void DrawAuxCopperBar(Page pg, double x, double y, double width, string label, double pageScale)
        {
            DrawRect(pg, x, y, x + width, y + 16.0, 0.30, 0);
            for (int i = 0; i < 6; i++)
            {
                double sx = x + 12.0 + i * ((width - 24.0) / 5.0);
                DrawCircle(pg, sx, y + 8.0, 3.0, 0.18);
            }
            DrawText(pg, label, x + 6.0, y + 20.0, 1.5 * pageScale);
        }

        private static void DrawDinRowsLayout(
            Page pg, double ox, double oy, double encW, double encH, double sparePct, double pageScale,
            List<PanelDevice> devices,
            out List<PlacedScheduleRow> placedRows, out int railsUsed, out double totalWidthUsedMm, out bool overflow)
        {
            DrawEnclosureBase(pg, ox, oy, encW, encH, "DIN RAIL MOUNTING LAYOUT", pageScale);

            // Side vertical cable trunking & top/bottom trunking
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
                    if (curY - 110.0 < oy + 80.0)
                    {
                        overflow = true;
                        break;
                    }
                    DrawDinRail(pg, railStartX, railEndX, curY, railsUsed, pageScale, false);
                }

                DrawComponent2D(pg, dev, curX, curY, pageScale, true);
                placedRows.Add(new PlacedScheduleRow
                {
                    Index = placedRows.Count + 1,
                    Device = dev,
                    MountPos = "DIN-" + railsUsed
                });

                curX += dev.WidthMm + 14.0;
                totalWidthUsedMm += dev.WidthMm;
            }
        }

        private static void DrawEnclosureBase(
            Page pg, double ox, double oy, double encW, double encH, string subtitle, double pageScale)
        {
            DrawText(pg,
                string.Format(CultureInfo.InvariantCulture, "ENCLOSURE {0:F0} x {1:F0} mm — {2}", encW, encH, subtitle),
                ox, oy + encH + (18.0 * pageScale), 3.1 * pageScale);

            DrawRect(pg, ox, oy, ox + encW, oy + encH, 0.50, 0);
            DrawRect(pg, ox + 15.0, oy + 15.0, ox + encW - 15.0, oy + encH - 15.0, 0.25, 0);
            DrawRect(pg, ox + 28.0, oy + 28.0, ox + encW - 28.0, oy + encH - 28.0, 0.18, 1);

            double m = 38.0;
            DrawCircle(pg, ox + m, oy + m, 5.5, 0.25);
            DrawCircle(pg, ox + encW - m, oy + m, 5.5, 0.25);
            DrawCircle(pg, ox + m, oy + encH - m, 5.5, 0.25);
            DrawCircle(pg, ox + encW - m, oy + encH - m, 5.5, 0.25);

            // Top Width & Left Height CAD Dimensions
            double topDimY = oy + encH + (7.0 * pageScale);
            DrawLine(pg, ox, oy + encH + 6.0, ox, topDimY + 8.0, 0.18, 0);
            DrawLine(pg, ox + encW, oy + encH + 6.0, ox + encW, topDimY + 8.0, 0.18, 0);
            DrawLine(pg, ox, topDimY, ox + encW, topDimY, 0.18, 0);
            DrawText(pg, string.Format(CultureInfo.InvariantCulture, "W = {0:F0} mm", encW),
                ox + (encW / 2.0) - (14.0 * pageScale), topDimY + (2.0 * pageScale), 2.2 * pageScale);

            double leftDimX = ox - (7.0 * pageScale);
            DrawLine(pg, ox - 6.0, oy, leftDimX - 8.0, oy, 0.18, 0);
            DrawLine(pg, ox - 6.0, oy + encH, leftDimX - 8.0, oy + encH, 0.18, 0);
            DrawLine(pg, leftDimX, oy, leftDimX, oy + encH, 0.18, 0);
            DrawText(pg, string.Format(CultureInfo.InvariantCulture, "H={0:F0}mm", encH),
                leftDimX - (19.0 * pageScale), oy + (encH / 2.0), 2.2 * pageScale);
        }

        private static void DrawWireDuct(Page pg, double x, double y, double w, double h)
        {
            DrawRect(pg, x, y, x + w, y + h, 0.18, 1);
            if (w > h)
            {
                DrawLine(pg, x, y + h * 0.25, x + w, y + h * 0.25, 0.13, 1);
                DrawLine(pg, x, y + h * 0.75, x + w, y + h * 0.75, 0.13, 1);
            }
            else
            {
                DrawLine(pg, x + w * 0.25, y, x + w * 0.25, y + h, 0.13, 1);
                DrawLine(pg, x + w * 0.75, y, x + w * 0.75, y + h, 0.13, 1);
            }
        }

        private static void DrawDinRail(Page pg, double rx1, double rx2, double centerY, int railIdx, double pageScale, bool labelLeft)
        {
            double halfH = 17.5;
            double lip = 5.0;
            DrawRect(pg, rx1, centerY - halfH, rx2, centerY + halfH, 0.25, 0);
            DrawLine(pg, rx1, centerY - halfH + lip, rx2, centerY - halfH + lip, 0.18, 0);
            DrawLine(pg, rx1, centerY + halfH - lip, rx2, centerY + halfH - lip, 0.18, 0);

            DrawRect(pg, rx1 + 2.0, centerY - 21.0, rx1 + 10.0, centerY + 21.0, 0.25, 0);
            DrawRect(pg, rx2 - 10.0, centerY - 21.0, rx2 - 2.0, centerY + 21.0, 0.25, 0);

            double lblX = labelLeft ? (rx1 + 2.0) : (rx2 - 48.0);
            DrawText(pg, "DIN-" + railIdx, lblX, centerY - 34.0, 1.7 * pageScale);
        }

        private static void DrawComponent2D(Page pg, PanelDevice dev, double x, double centerY, double pageScale, bool drawLabels)
        {
            double y1 = centerY - (dev.HeightMm / 2.0);
            double y2 = centerY + (dev.HeightMm / 2.0);
            double x2 = x + dev.WidthMm;

            DrawRect(pg, x, y1, x2, y2, 0.35, 0);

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
            for (int i = 0; i < 3; i++)
            {
                double px = x + i * poleW;
                DrawRect(pg, px + 3.0, y1 + h - termH - 4.0, px + poleW - 3.0, y1 + h - 4.0, 0.18, 0);
                DrawCircle(pg, px + poleW / 2.0, y1 + h - (termH / 2.0) - 4.0, 4.2, 0.18);

                DrawRect(pg, px + 3.0, y1 + 4.0, px + poleW - 3.0, y1 + termH + 4.0, 0.18, 0);
                DrawCircle(pg, px + poleW / 2.0, y1 + (termH / 2.0) + 4.0, 4.2, 0.18);
            }

            double cx = x + w / 2.0;
            double cy = y1 + h / 2.0;
            DrawRect(pg, x + 8.0, y1 + termH + 10.0, x + w - 8.0, y1 + h - termH - 10.0, 0.25, 0);

            double boxR = Math.Min(w, h) * 0.22;
            DrawRect(pg, cx - boxR, cy - boxR, cx + boxR, cy + boxR, 0.25, 0);
            DrawCircle(pg, cx, cy, boxR * 0.65, 0.18);
            DrawRect(pg, cx - boxR * 0.55, cy - 4.5, cx + boxR * 0.55, cy + 4.5, 0.25, 0);
            DrawCircle(pg, x + w - 16.0, cy - boxR + 6.0, 3.2, 0.18);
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
                if (i > 0) DrawLine(pg, px, y1, px, y1 + h, 0.18, 0);
                DrawCircle(pg, px + poleW / 2.0, y1 + h - 9.0, 3.5, 0.18);
                DrawCircle(pg, px + poleW / 2.0, y1 + 9.0, 3.5, 0.18);
                DrawLine(pg, px + 3.0, y1 + h - 18.0, px + poleW - 3.0, y1 + h - 18.0, 0.13, 0);
                DrawLine(pg, px + 3.0, y1 + 18.0, px + poleW - 3.0, y1 + 18.0, 0.13, 0);
            }

            DrawRect(pg, x + 3.0, cy - 6.0, x + w - 3.0, cy + 6.0, 0.25, 0);
            DrawRect(pg, x + 5.0, cy + 10.0, x + 13.0, cy + 16.0, 0.18, 0);
            DrawRect(pg, (x + w / 2.0) - 4.0, y1 - 3.0, (x + w / 2.0) + 4.0, y1 + 2.0, 0.18, 0);
        }

        private static void DrawContactorFootprint(Page pg, double x, double y1, double w, double h, double pageScale)
        {
            double cy = y1 + h / 2.0;
            double colW = w / 4.0;
            for (int i = 0; i < 4; i++)
            {
                double cx = x + (i + 0.5) * colW;
                DrawCircle(pg, cx, y1 + h - 8.5, 3.0, 0.18);
                DrawCircle(pg, cx, y1 + 8.5, 3.0, 0.18);
            }
            DrawLine(pg, x + 2.0, y1 + h - 17.0, x + w - 2.0, y1 + h - 17.0, 0.18, 0);
            DrawLine(pg, x + 2.0, y1 + 17.0, x + w - 2.0, y1 + 17.0, 0.18, 0);

            DrawRect(pg, x + 6.0, cy - 12.0, x + w - 6.0, cy + 12.0, 0.25, 0);
            DrawRect(pg, (x + w / 2.0) - 6.0, cy - 4.0, (x + w / 2.0) + 6.0, cy + 4.0, 0.18, 0);
            DrawText(pg, "KM", x + 8.0, cy + 15.0, 1.4 * pageScale);
        }

        private static void DrawGenericFootprint(Page pg, double x, double y1, double w, double h)
        {
            DrawRect(pg, x + 4.0, y1 + 4.0, x + w - 4.0, y1 + h - 4.0, 0.18, 0);
            DrawCircle(pg, x + w * 0.3, y1 + h - 8.0, 2.8, 0.18);
            DrawCircle(pg, x + w * 0.7, y1 + h - 8.0, 2.8, 0.18);
            DrawCircle(pg, x + w * 0.3, y1 + 8.0, 2.8, 0.18);
            DrawCircle(pg, x + w * 0.7, y1 + 8.0, 2.8, 0.18);
        }

        private static void DrawScheduleTable(
            Page pg, double tx, double topY, double tableW, List<PlacedScheduleRow> rows,
            bool isBottomSplit, double encW, double encH, double pageScale)
        {
            double rowH = 12.0 * pageScale;
            double totalH = rowH * (rows.Count + 1);
            double bottomY = Math.Max(44.0 * pageScale, topY - totalH);

            DrawText(pg, "PANEL EQUIPMENT & BILL OF MATERIALS", tx, topY + (8.0 * pageScale), 2.8 * pageScale);
            DrawRect(pg, tx, bottomY, tx + tableW, topY, 0.35, 0);

            double[] colFracs = { 0.06, 0.11, 0.12, 0.24, 0.19, 0.13, 0.15 };
            string[] headers = { "#", "TAG", "TYPE", "SCHNEIDER MODEL", "PART NO.", "W x H", "POSITION" };

            double curColX = tx;
            for (int c = 0; c < colFracs.Length; c++)
            {
                DrawText(pg, headers[c], curColX + (1.6 * pageScale), topY - (7.5 * pageScale), 1.8 * pageScale);
                curColX += tableW * colFracs[c];
                if (c < colFracs.Length - 1)
                    DrawLine(pg, curColX, bottomY, curColX, topY, 0.18, 0);
            }
            DrawLine(pg, tx, topY - rowH, tx + tableW, topY - rowH, 0.30, 0);

            for (int r = 0; r < rows.Count; r++)
            {
                double ryTop = topY - (r + 1) * rowH;
                double ryBot = ryTop - rowH;
                if (ryBot < bottomY - 1.0) break;

                DrawLine(pg, tx, ryBot, tx + tableW, ryBot, 0.18, 0);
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
                    int cap = c == 3 ? 25 : 16;
                    if (v.Length > cap) v = v.Substring(0, cap - 1) + ".";
                    DrawText(pg, v, cx + (1.6 * pageScale), ryBot + (3.6 * pageScale), 1.6 * pageScale);
                    cx += tableW * colFracs[c];
                }
            }

            if (isBottomSplit)
            {
                double noteY = bottomY - (14.0 * pageScale);
                DrawText(pg, "PANEL ARCHITECTURE & BUSBAR SPECIFICATION:", tx, noteY, 2.1 * pageScale);
                DrawText(pg, string.Format(CultureInfo.InvariantCulture,
                    "- Recommended Enclosure: {0:F0} x {1:F0} x 250 mm (e.g. Schneider Spacial NSYCRN86250 / PrismaSeT)", encW, encH),
                    tx, noteY - (8.0 * pageScale), 1.7 * pageScale);
                DrawText(pg, "- Main Incomer: -Q0 ComPact NSX100F TM40D 3P (Part: LV429634) mounted Bottom Center | Bottom Entry",
                    tx, noteY - (15.0 * pageScale), 1.7 * pageScale);
                DrawText(pg, "- Copper Busbars: 3P L1/L2/L3 Cu 20x5mm Vertical Riser + Horizontal Tap Bridges + Cu N & PE Bars",
                    tx, noteY - (22.0 * pageScale), 1.7 * pageScale);
                DrawText(pg, "- Branch Breakers: 2x Left (-Q1,-Q2) + 2x Right (-Q3,-Q4) Acti9 iC60N 3P C16A (Part: A9F74316) | Bottom Exit",
                    tx, noteY - (29.0 * pageScale), 1.7 * pageScale);
            }
        }

        private static void DrawRect(Page pg, double x1, double y1, double x2, double y2, double lineWidth, short styleId)
        {
            Rectangle r = new Rectangle();
            r.Create(pg);
            r.SetArea(new PointD(x1, y1), new PointD(x2, y2));
            ApplyPen(r, lineWidth, styleId);
        }

        private static void DrawLine(Page pg, double x1, double y1, double x2, double y2, double lineWidth, short styleId)
        {
            Line l = new Line();
            l.Create(pg, new PointD(x1, y1), new PointD(x2, y2));
            ApplyPen(l, lineWidth, styleId);
        }

        private static void DrawCircle(Page pg, double cx, double cy, double radius, double lineWidth)
        {
            Arc a = new Arc();
            a.Create(pg);
            a.SetCircle(new PointD(cx, cy), radius);
            ApplyPen(a, lineWidth, 0);
        }

        private static void DrawText(Page pg, string content, double x, double y, double height)
        {
            Text t = new Text();
            t.Create(pg, content ?? "", height);
            t.Location = new PointD(x, y);
        }

        private static void ApplyPen(GraphicalPlacement gp, double width, short styleId)
        {
            try
            {
                Pen p = new Pen();
                p.Width = width;
                if (styleId > 0) p.StyleId = styleId;
                gp.Pen = p;
            }
            catch { }
        }

        private static PanelDevice PickMainBreaker(List<PanelDevice> devices)
        {
            return devices.FirstOrDefault(d =>
                d.Kind == DeviceKind.Mccb ||
                string.Equals(d.Tag, "-Q0", StringComparison.OrdinalIgnoreCase) ||
                (d.Detail ?? "").IndexOf("Main", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static List<PanelDevice> CollectPanelDevices(Project p, bool autoAssignParts)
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
                    DeviceKind kind;
                    string defaultPart;
                    string defaultModel;
                    EstimateSpecs(tag, part, typeNot, techChar, funcTxt,
                        out w, out h, out kind, out defaultPart, out defaultModel);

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
                        Kind = kind
                    });
                }
            }

            return list.OrderBy(d => d.Tag, StringComparer.OrdinalIgnoreCase).Take(80).ToList();
        }

        private static void EstimateSpecs(
            string tag, string partNr, string typeNot, string techChar, string funcTxt,
            out double widthMm, out double heightMm, out DeviceKind kind,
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
                kind = DeviceKind.Mcb;
            }
            else if (upTag.Contains("-K") || upTag.Contains("-KM"))
            {
                widthMm = 45;
                heightMm = 85;
                kind = DeviceKind.Contactor;
                defaultPart = "LC1D18M7";
                defaultModel = "TeSys D Contactor 18A";
            }
            else if (upTag.Contains("-T") || upTag.Contains("-G"))
            {
                widthMm = 90;
                heightMm = 110;
                kind = DeviceKind.Generic;
                defaultPart = "ABL8RPS24050";
                defaultModel = "Phaseo PSU 24VDC 5A";
            }
            else if (upTag.Contains("-F"))
            {
                widthMm = 18;
                heightMm = 80;
                kind = DeviceKind.Mcb;
                defaultPart = "A9F74106";
                defaultModel = "Acti9 iC60N 1P C6A";
            }
            else
            {
                widthMm = 45;
                heightMm = 80;
                kind = DeviceKind.Generic;
                defaultPart = "";
                defaultModel = "";
            }
        }

        private enum DeviceKind
        {
            Mccb,
            Mcb,
            Contactor,
            Generic
        }

        private sealed class PanelDevice
        {
            public string Tag;
            public string PartNr;
            public string ModelName;
            public string Detail;
            public double WidthMm;
            public double HeightMm;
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
