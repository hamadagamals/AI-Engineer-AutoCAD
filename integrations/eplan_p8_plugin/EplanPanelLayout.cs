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
    /// Generates a full-scale (1:5 / 1:10 fitted) 2D Panel Mounting Layout inside EPLAN
    /// featuring Enclosure, Backplate, Wire Ducts, TS35 DIN Rails, Detailed Breaker/Contactor Footprints,
    /// Dimension Callouts, and Equipment Schedule Table.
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
            double enclosureW = Math.Max(400.0, EplanSafety.GetArgDouble(args, "enclosureWidthMm", 800.0));
            double enclosureH = Math.Max(400.0, EplanSafety.GetArgDouble(args, "enclosureHeightMm", 1000.0));
            double sparePct = Math.Max(0.0, Math.Min(50.0, EplanSafety.GetArgDouble(args, "sparePct", 20.0)));

            var devices = CollectPanelDevices(p);
            if (devices.Count == 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "No main schematic devices found in project to place on panel layout." }
                };
            }

            Page pg = EplanInspector.FindPageExact(p, pageName, counter, "", "");
            bool created = false;
            if (pg == null)
            {
                var ppl = new PagePropertyList();
                if (!string.IsNullOrEmpty(counter)) ppl.PAGE_COUNTER.Set(counter);
                else ppl.PAGE_NAME.Set(pageName);
                pg = new Page(p, DocumentTypeManager.DocumentType.PanelLayout, ppl);
                created = true;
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

            double paperW = pg.PlotFrame != null && pg.PlotFrame.Size.X > 100 ? pg.PlotFrame.Size.X : 420.0;
            double paperH = pg.PlotFrame != null && pg.PlotFrame.Size.Y > 100 ? pg.PlotFrame.Size.Y : 297.0;

            // Choose EPLAN page scale so 1 coordinate unit == 1 real mm without shrinking below frame bounds.
            double pageScale = (enclosureH <= 1100.0 && enclosureW <= 1150.0) ? 5.0 : 10.0;
            if (paperH * pageScale < enclosureH + 340.0 || paperW * pageScale < enclosureW + 600.0)
            {
                pageScale = Math.Max(pageScale, Math.Ceiling(Math.Max((enclosureH + 380.0) / paperH, (enclosureW + 700.0) / paperW)));
            }
            try { pg.Properties.PAGE_SCALE.Set(pageScale); } catch { }
            pg.GridSize = pageScale;

            // Safe drawing coordinates inside FN1_001 (1 unit = 1 real mm).
            double sheetW = paperW * pageScale;
            double originX = 48.0 * pageScale; // ~240 mm at 1:5 (keeps left H= dimension >=105 inside binding margin)
            double originY = 42.0 * pageScale; // ~210 mm at 1:5 (clears bottom title block + summary line)

            DrawEnclosureAndDucts(pg, originX, originY, enclosureW, enclosureH, pageScale);

            // Usable DIN rail area inside vertical wire ducts (35mm side margin + 40mm vertical duct + 10mm gap)
            double ductSideInset = 85.0;
            double railStartX = originX + ductSideInset;
            double railEndX = originX + enclosureW - ductSideInset;
            double railSpan = Math.Max(150.0, railEndX - railStartX);
            double padX = 16.0;
            double effectiveMaxX = railStartX + padX + ((railSpan - 2.0 * padX) * (1.0 - sparePct / 100.0));

            double rowStepMm = 230.0;
            double curY = originY + enclosureH - 185.0;
            double curX = railStartX + padX;
            int railsUsed = 1;
            double totalWidthUsedMm = 0;
            int placedCount = 0;
            bool overflow = false;

            DrawDinRail(pg, railStartX, railEndX, curY, railsUsed, pageScale);
            var placedRows = new List<PlacedScheduleRow>();

            foreach (PanelDevice dev in devices)
            {
                if (curX + dev.WidthMm > effectiveMaxX)
                {
                    // Draw horizontal intermediate wire duct halfway between current and next rail
                    DrawWireDuct(pg, railStartX, curY - (rowStepMm / 2.0) - 18.0, railSpan, 36.0, pageScale);

                    railsUsed++;
                    curY -= rowStepMm;
                    curX = railStartX + padX;
                    if (curY - 110.0 < originY + 80.0)
                    {
                        overflow = true;
                        break;
                    }
                    DrawDinRail(pg, railStartX, railEndX, curY, railsUsed, pageScale);
                }

                DrawComponent2D(pg, dev, curX, curY, pageScale);
                placedRows.Add(new PlacedScheduleRow
                {
                    Index = placedCount + 1,
                    Device = dev,
                    Rail = "DIN-" + railsUsed
                });

                curX += dev.WidthMm + 14.0;
                totalWidthUsedMm += dev.WidthMm;
                placedCount++;
            }

            // Equipment Schedule Table on right half of sheet
            double tableX = originX + enclosureW + (16.0 * pageScale);
            double maxTableW = sheetW - tableX - (10.0 * pageScale);
            if (maxTableW >= 550.0)
            {
                DrawScheduleTable(pg, tableX, originY + enclosureH, maxTableW, placedRows, pageScale);
            }

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "Scale 1:{0:F0} | Enclosure {1:F0}x{2:F0}mm | Placed {3}/{4} devices on {5} DIN rail(s) | Total DIN Width: {6:F0}mm | Spare Target: {7:F0}%{8}",
                pageScale, enclosureW, enclosureH, placedCount, devices.Count, railsUsed, totalWidthUsedMm, sparePct,
                overflow ? " | WARNING: ENCLOSURE FULL" : "");

            DrawText(pg, summary, originX, originY - (10.0 * pageScale), 2.3 * pageScale);

            var res = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "created", created },
                { "pageName", pg.Name ?? "" },
                { "focusPageName", pg.Name ?? "" },
                { "scale", "1 : " + pageScale.ToString("F0", CultureInfo.InvariantCulture) },
                { "enclosureWidthMm", enclosureW },
                { "enclosureHeightMm", enclosureH },
                { "totalDevicesInProject", devices.Count },
                { "placedDevicesCount", placedCount },
                { "dinRailsUsed", railsUsed },
                { "totalDinWidthMm", Math.Round(totalWidthUsedMm, 1) },
                { "capacityOverflow", overflow },
                { "summary", summary }
            };
            EplanSafety.AppendAudit("generate_2d_panel_layout", elkPath, res, true);
            return res;
        }

        private static void DrawEnclosureAndDucts(
            Page pg, double ox, double oy, double encW, double encH, double pageScale)
        {
            // Sheet Title & Cabinet Header
            DrawText(pg,
                string.Format(CultureInfo.InvariantCulture, "ENCLOSURE {0:F0} x {1:F0} mm (Scale 1:{2:F0})", encW, encH, pageScale),
                ox, oy + encH + (18.0 * pageScale), 3.4 * pageScale);

            // Outer Cabinet Frame
            DrawRect(pg, ox, oy, ox + encW, oy + encH, 0.50, 0);
            // Door / Flange Inner Step (15mm inset)
            DrawRect(pg, ox + 15.0, oy + 15.0, ox + encW - 15.0, oy + encH - 15.0, 0.25, 0);
            // Galvanized Mounting Plate / Backplate (30mm inset)
            DrawRect(pg, ox + 30.0, oy + 30.0, ox + encW - 30.0, oy + encH - 30.0, 0.18, 1);

            // 4 Mounting Plate Corner Studs
            double m = 42.0;
            DrawCircle(pg, ox + m, oy + m, 6.0, 0.25);
            DrawCircle(pg, ox + encW - m, oy + m, 6.0, 0.25);
            DrawCircle(pg, ox + m, oy + encH - m, 6.0, 0.25);
            DrawCircle(pg, ox + encW - m, oy + encH - m, 6.0, 0.25);

            // Vertical & Horizontal Slotted PVC Cable Trunking (40mm wide/tall)
            DrawWireDuct(pg, ox + 38.0, oy + 38.0, 40.0, encH - 76.0, pageScale);
            DrawWireDuct(pg, ox + encW - 78.0, oy + 38.0, 40.0, encH - 76.0, pageScale);
            DrawWireDuct(pg, ox + 78.0, oy + encH - 78.0, encW - 156.0, 40.0, pageScale);
            DrawWireDuct(pg, ox + 78.0, oy + 38.0, encW - 156.0, 40.0, pageScale);

            // CAD Width & Height Dimension Callouts
            double topDimY = oy + encH + (7.0 * pageScale);
            DrawLine(pg, ox, oy + encH + 6.0, ox, topDimY + 8.0, 0.18, 0);
            DrawLine(pg, ox + encW, oy + encH + 6.0, ox + encW, topDimY + 8.0, 0.18, 0);
            DrawLine(pg, ox, topDimY, ox + encW, topDimY, 0.18, 0);
            DrawText(pg, string.Format(CultureInfo.InvariantCulture, "W = {0:F0} mm", encW),
                ox + (encW / 2.0) - (14.0 * pageScale), topDimY + (2.0 * pageScale), 2.3 * pageScale);

            double leftDimX = ox - (7.0 * pageScale);
            DrawLine(pg, ox - 6.0, oy, leftDimX - 8.0, oy, 0.18, 0);
            DrawLine(pg, ox - 6.0, oy + encH, leftDimX - 8.0, oy + encH, 0.18, 0);
            DrawLine(pg, leftDimX, oy, leftDimX, oy + encH, 0.18, 0);
            DrawText(pg, string.Format(CultureInfo.InvariantCulture, "H={0:F0}mm", encH),
                leftDimX - (19.0 * pageScale), oy + (encH / 2.0), 2.3 * pageScale);
        }

        private static void DrawWireDuct(Page pg, double x, double y, double w, double h, double pageScale)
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

        private static void DrawDinRail(Page pg, double rx1, double rx2, double centerY, int railIdx, double pageScale)
        {
            double halfH = 17.5; // 35 mm TS35 standard DIN rail
            double lip = 5.0;
            DrawRect(pg, rx1, centerY - halfH, rx2, centerY + halfH, 0.25, 0);
            DrawLine(pg, rx1, centerY - halfH + lip, rx2, centerY - halfH + lip, 0.18, 0);
            DrawLine(pg, rx1, centerY + halfH - lip, rx2, centerY + halfH - lip, 0.18, 0);

            // End Clamps (EW35)
            DrawRect(pg, rx1 + 2.0, centerY - 22.0, rx1 + 11.0, centerY + 22.0, 0.25, 0);
            DrawRect(pg, rx2 - 11.0, centerY - 22.0, rx2 - 2.0, centerY + 22.0, 0.25, 0);

            DrawText(pg, "DIN-" + railIdx, rx2 - 58.0, centerY + 23.0, 1.9 * pageScale);
        }

        private static void DrawComponent2D(Page pg, PanelDevice dev, double x, double centerY, double pageScale)
        {
            double y1 = centerY - (dev.HeightMm / 2.0);
            double y2 = centerY + (dev.HeightMm / 2.0);
            double x2 = x + dev.WidthMm;

            // Main Component Body
            DrawRect(pg, x, y1, x2, y2, 0.35, 0);

            switch (dev.Kind)
            {
                case DeviceKind.Mccb:
                    DrawMccbFootprint(pg, x, y1, dev.WidthMm, dev.HeightMm, pageScale);
                    break;
                case DeviceKind.Mcb:
                    DrawMcbFootprint(pg, x, y1, dev.WidthMm, dev.HeightMm, pageScale);
                    break;
                case DeviceKind.Contactor:
                    DrawContactorFootprint(pg, x, y1, dev.WidthMm, dev.HeightMm, pageScale);
                    break;
                default:
                    DrawGenericFootprint(pg, x, y1, dev.WidthMm, dev.HeightMm);
                    break;
            }

            // Crisp Tag above top bezel & spec label inside/below
            DrawText(pg, dev.Tag, x + 3.0, y2 + 4.0, 2.2 * pageScale);
            string sub = !string.IsNullOrEmpty(dev.PartNr) ? dev.PartNr : dev.Detail;
            if (!string.IsNullOrEmpty(sub))
            {
                if (sub.Length > 12) sub = sub.Substring(0, 12);
                DrawText(pg, sub, x + 3.0, y1 - (4.5 * pageScale), 1.6 * pageScale);
            }
        }

        private static void DrawMccbFootprint(Page pg, double x, double y1, double w, double h, double pageScale)
        {
            double poleW = w / 3.0;
            // Top & Bottom 3-Pole Terminal Lugs + Screws
            double termH = Math.Min(20.0, h * 0.14);
            for (int i = 0; i < 3; i++)
            {
                double px = x + i * poleW;
                DrawRect(pg, px + 3.0, y1 + h - termH - 4.0, px + poleW - 3.0, y1 + h - 4.0, 0.18, 0);
                DrawCircle(pg, px + poleW / 2.0, y1 + h - (termH / 2.0) - 4.0, 4.2, 0.18);

                DrawRect(pg, px + 3.0, y1 + 4.0, px + poleW - 3.0, y1 + termH + 4.0, 0.18, 0);
                DrawCircle(pg, px + poleW / 2.0, y1 + (termH / 2.0) + 4.0, 4.2, 0.18);
            }

            // Molded Escutcheon Faceplate
            double cx = x + w / 2.0;
            double cy = y1 + h / 2.0;
            DrawRect(pg, x + 8.0, y1 + termH + 10.0, x + w - 8.0, y1 + h - termH - 10.0, 0.25, 0);

            // Compact NSX Style Rotary / Toggle Pocket + Handle Lever + Trip Pushbutton
            double boxR = Math.Min(w, h) * 0.22;
            DrawRect(pg, cx - boxR, cy - boxR, cx + boxR, cy + boxR, 0.25, 0);
            DrawCircle(pg, cx, cy, boxR * 0.65, 0.18);
            DrawRect(pg, cx - boxR * 0.55, cy - 4.5, cx + boxR * 0.55, cy + 4.5, 0.25, 0); // Handle bar
            DrawCircle(pg, x + w - 16.0, cy - boxR + 6.0, 3.2, 0.18); // Push-to-trip
            DrawText(pg, "MCCB", x + 10.0, cy + boxR + 6.0, 1.5 * pageScale);
        }

        private static void DrawMcbFootprint(Page pg, double x, double y1, double w, double h, double pageScale)
        {
            int poles = Math.Max(1, Math.Min(4, (int)Math.Round(w / 18.0)));
            double poleW = w / poles;
            double cy = y1 + h / 2.0;

            for (int i = 0; i < poles; i++)
            {
                double px = x + i * poleW;
                if (i > 0) DrawLine(pg, px, y1, px, y1 + h, 0.18, 0);

                // Top & bottom terminal cavities + screw heads
                DrawCircle(pg, px + poleW / 2.0, y1 + h - 9.0, 3.6, 0.18);
                DrawCircle(pg, px + poleW / 2.0, y1 + 9.0, 3.6, 0.18);
                DrawLine(pg, px + 3.0, y1 + h - 18.0, px + poleW - 3.0, y1 + h - 18.0, 0.13, 0);
                DrawLine(pg, px + 3.0, y1 + 18.0, px + poleW - 3.0, y1 + 18.0, 0.13, 0);
            }

            // Unified Toggle Handle Bar across all poles + status window + DIN latch
            DrawRect(pg, x + 3.0, cy - 6.0, x + w - 3.0, cy + 6.0, 0.25, 0);
            DrawRect(pg, x + 5.0, cy + 10.0, x + 13.0, cy + 16.0, 0.18, 0);
            DrawRect(pg, (x + w / 2.0) - 4.0, y1 - 3.0, (x + w / 2.0) + 4.0, y1 + 2.0, 0.18, 0);
        }

        private static void DrawContactorFootprint(Page pg, double x, double y1, double w, double h, double pageScale)
        {
            double cy = y1 + h / 2.0;
            // Top & Bottom 3 main poles + A1/A2 coil terminals
            double colW = w / 4.0;
            for (int i = 0; i < 4; i++)
            {
                double cx = x + (i + 0.5) * colW;
                DrawCircle(pg, cx, y1 + h - 8.5, 3.0, 0.18);
                DrawCircle(pg, cx, y1 + 8.5, 3.0, 0.18);
            }
            DrawLine(pg, x + 2.0, y1 + h - 17.0, x + w - 2.0, y1 + h - 17.0, 0.18, 0);
            DrawLine(pg, x + 2.0, y1 + 17.0, x + w - 2.0, y1 + 17.0, 0.18, 0);

            // Mechanical Indicator Flag + Front Nameplate Window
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
            Page pg, double tx, double topY, double tableW, List<PlacedScheduleRow> rows, double pageScale)
        {
            double rowH = 11.0 * pageScale;
            double totalH = rowH * (rows.Count + 2);
            double bottomY = Math.Max(42.0 * pageScale, topY - totalH);

            DrawText(pg, "PANEL EQUIPMENT SCHEDULE", tx, topY + (8.0 * pageScale), 3.0 * pageScale);

            // Outer Table Frame
            DrawRect(pg, tx, bottomY, tx + tableW, topY, 0.35, 0);

            double[] colFracs = { 0.08, 0.14, 0.16, 0.20, 0.22, 0.12, 0.08 };
            string[] headers = { "#", "TAG", "TYPE", "SPEC", "MODEL", "W x H", "RAIL" };

            // Column vertical dividers
            double curColX = tx;
            for (int c = 0; c < colFracs.Length; c++)
            {
                DrawText(pg, headers[c], curColX + (2.0 * pageScale), topY - (7.0 * pageScale), 1.9 * pageScale);
                curColX += tableW * colFracs[c];
                if (c < colFracs.Length - 1)
                    DrawLine(pg, curColX, bottomY, curColX, topY, 0.18, 0);
            }
            DrawLine(pg, tx, topY - rowH, tx + tableW, topY - rowH, 0.30, 0);

            for (int r = 0; r < rows.Count; r++)
            {
                double ryTop = topY - (r + 1) * rowH;
                double ryBot = ryTop - rowH;
                if (ryBot < bottomY) break;

                DrawLine(pg, tx, ryBot, tx + tableW, ryBot, 0.18, 0);
                var item = rows[r];
                string kindTxt = item.Device.Kind.ToString().ToUpperInvariant();
                string sizeTxt = string.Format(CultureInfo.InvariantCulture, "{0:F0}x{1:F0}", item.Device.WidthMm, item.Device.HeightMm);
                string[] vals =
                {
                    item.Index.ToString(CultureInfo.InvariantCulture),
                    item.Device.Tag,
                    kindTxt,
                    string.IsNullOrEmpty(item.Device.Detail) ? "-" : item.Device.Detail,
                    string.IsNullOrEmpty(item.Device.PartNr) ? "-" : item.Device.PartNr,
                    sizeTxt,
                    item.Rail
                };

                double cx = tx;
                for (int c = 0; c < vals.Length; c++)
                {
                    string v = vals[c];
                    if (v.Length > 16) v = v.Substring(0, 15) + ".";
                    DrawText(pg, v, cx + (1.8 * pageScale), ryBot + (3.2 * pageScale), 1.7 * pageScale);
                    cx += tableW * colFracs[c];
                }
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

        private static List<PanelDevice> CollectPanelDevices(Project p)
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
                    if (string.IsNullOrEmpty(part) && !string.IsNullOrEmpty(typeNot)) part = typeNot;

                    double w;
                    double h;
                    DeviceKind kind;
                    EstimateDimensions(tag, part, techChar, funcTxt, out w, out h, out kind);
                    list.Add(new PanelDevice
                    {
                        Tag = tag,
                        PartNr = part,
                        Detail = !string.IsNullOrEmpty(techChar) ? techChar : funcTxt,
                        WidthMm = w,
                        HeightMm = h,
                        Kind = kind
                    });
                }
            }

            return list.OrderBy(d => d.Tag, StringComparer.OrdinalIgnoreCase).Take(80).ToList();
        }

        private static void EstimateDimensions(
            string tag, string partNr, string techChar, string funcTxt,
            out double widthMm, out double heightMm, out DeviceKind kind)
        {
            string upTag = (tag ?? "").ToUpperInvariant();
            string upInfo = ((partNr ?? "") + " " + (techChar ?? "") + " " + (funcTxt ?? "")).ToUpperInvariant();

            if (upInfo.Contains("NSX") || upInfo.Contains("MCCB") || upTag == "-Q0" ||
                upInfo.Contains("INCOMER") || upInfo.Contains("MAIN") ||
                upInfo.Contains("250A") || upInfo.Contains("160A") || upInfo.Contains("100A") || upInfo.Contains("63A"))
            {
                widthMm = 105;
                heightMm = 161;
                kind = DeviceKind.Mccb;
            }
            else if (upTag.Contains("-Q") || upTag.Contains("-QM"))
            {
                widthMm = upInfo.Contains("1P") ? 18 : upInfo.Contains("2P") ? 36 : 54;
                heightMm = 90;
                kind = DeviceKind.Mcb;
            }
            else if (upTag.Contains("-K") || upTag.Contains("-KM"))
            {
                widthMm = 45;
                heightMm = 85;
                kind = DeviceKind.Contactor;
            }
            else if (upTag.Contains("-T") || upTag.Contains("-G"))
            {
                widthMm = 90;
                heightMm = 110;
                kind = DeviceKind.Generic;
            }
            else if (upTag.Contains("-F"))
            {
                widthMm = 18;
                heightMm = 80;
                kind = DeviceKind.Mcb;
            }
            else if (upTag.Contains("-X"))
            {
                widthMm = 12;
                heightMm = 60;
                kind = DeviceKind.Generic;
            }
            else
            {
                widthMm = 45;
                heightMm = 80;
                kind = DeviceKind.Generic;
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
            public string Detail;
            public double WidthMm;
            public double HeightMm;
            public DeviceKind Kind;
        }

        private sealed class PlacedScheduleRow
        {
            public int Index;
            public PanelDevice Device;
            public string Rail;
        }
    }
}
