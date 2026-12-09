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
    /// Generates an organized 2D Panel Mounting Layout (Enclosure, DIN Rails, Wire Ducts, Component Envelopes)
    /// from the active EPLAN project's main devices.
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
            try { pg.Properties.PAGE_SCALE.Set(5.0); } catch { }

            // Draw scaled 2D layout onto EPLAN sheet coordinates (1:5 scale so 800x1000mm fits cleanly inside A3/A4 plotframe).
            double scale = 0.20;
            double originX = 40.0;
            double originY = 40.0;
            double drawW = enclosureW * scale;
            double drawH = enclosureH * scale;

            Rectangle encRect = new Rectangle();
            encRect.Create(pg);
            encRect.SetArea(new PointD(originX, originY), new PointD(originX + drawW, originY + drawH));

            Text encHdr = new Text();
            encHdr.Create(pg, string.Format(CultureInfo.InvariantCulture, "ENCLOSURE {0}x{1} mm (1:5)", enclosureW, enclosureH), 3.2);
            encHdr.Location = new PointD(originX + 2.0, originY + drawH + 3.0);

            double marginMm = 60.0;
            double railUsableW = enclosureW - (2 * marginMm);
            double effectiveMaxW = railUsableW * (1.0 - (sparePct / 100.0));
            double rowStepMm = 175.0;
            double curYFromTopMm = 110.0;
            double curXMm = marginMm;
            int railsUsed = 1;
            double totalWidthUsedMm = 0;
            int placedCount = 0;
            bool overflow = false;

            DrawDinRail(pg, originX, originY, enclosureH, marginMm, railUsableW, curYFromTopMm, scale, railsUsed);

            foreach (PanelDevice dev in devices)
            {
                if (curXMm + dev.WidthMm > marginMm + effectiveMaxW)
                {
                    railsUsed++;
                    curYFromTopMm += rowStepMm;
                    curXMm = marginMm;
                    if (curYFromTopMm + 100.0 > enclosureH)
                    {
                        overflow = true;
                        break;
                    }
                    DrawDinRail(pg, originX, originY, enclosureH, marginMm, railUsableW, curYFromTopMm, scale, railsUsed);
                }

                double compX1 = originX + curXMm * scale;
                double compX2 = originX + (curXMm + dev.WidthMm) * scale;
                double centerY = originY + (enclosureH - curYFromTopMm) * scale;
                double halfH = (dev.HeightMm * scale) / 2.0;

                Rectangle box = new Rectangle();
                box.Create(pg);
                box.SetArea(new PointD(compX1, centerY - halfH), new PointD(compX2, centerY + halfH));

                Text lbl = new Text();
                string infoLine = !string.IsNullOrEmpty(dev.PartNr) ? dev.PartNr : dev.Detail;
                string labelText = string.IsNullOrEmpty(infoLine) ? dev.Tag : (dev.Tag + "\n" + infoLine);
                lbl.Create(pg, labelText, 1.8);
                lbl.Location = new PointD(compX1 + 0.8, centerY);

                curXMm += dev.WidthMm + 10.0;
                totalWidthUsedMm += dev.WidthMm;
                placedCount++;
            }

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "Placed {0}/{1} devices on {2} DIN rails | Total Width: {3:F0} mm | Spare Target: {4:F0}%{5}",
                placedCount, devices.Count, railsUsed, totalWidthUsedMm, sparePct, overflow ? " | WARNING: ENCLOSURE FULL" : "");

            Text footer = new Text();
            footer.Create(pg, summary, 2.5);
            footer.Location = new PointD(originX, originY - 8.0);

            var res = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "created", created },
                { "pageName", pg.Name ?? "" },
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

        private static void DrawDinRail(
            Page pg, double originX, double originY, double encH,
            double marginMm, double railW, double yFromTopMm, double scale, int railIdx)
        {
            double ry = originY + (encH - yFromTopMm) * scale;
            double rx1 = originX + marginMm * scale;
            double rx2 = originX + (marginMm + railW) * scale;

            Line rail = new Line();
            rail.Create(pg, new PointD(rx1, ry), new PointD(rx2, ry));

            Text railTxt = new Text();
            railTxt.Create(pg, "DIN-" + railIdx, 2.0);
            railTxt.Location = new PointD(rx1 - 10.0, ry);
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
                    EstimateDimensions(tag, part, techChar, funcTxt, out w, out h);
                    list.Add(new PanelDevice
                    {
                        Tag = tag,
                        PartNr = part,
                        Detail = !string.IsNullOrEmpty(techChar) ? techChar : funcTxt,
                        WidthMm = w,
                        HeightMm = h
                    });
                }
            }

            return list.OrderBy(d => d.Tag, StringComparer.OrdinalIgnoreCase).Take(80).ToList();
        }

        private static void EstimateDimensions(
            string tag, string partNr, string techChar, string funcTxt,
            out double widthMm, out double heightMm)
        {
            string upTag = (tag ?? "").ToUpperInvariant();
            string upInfo = ((partNr ?? "") + " " + (techChar ?? "") + " " + (funcTxt ?? "")).ToUpperInvariant();

            if (upInfo.Contains("NSX") || upInfo.Contains("MCCB") || upInfo.Contains("250A") || upInfo.Contains("160A") || upInfo.Contains("100A"))
            {
                widthMm = 105;
                heightMm = 161;
            }
            else if (upTag.Contains("-Q") || upTag.Contains("-QM"))
            {
                widthMm = (upTag == "-Q0" || upInfo.Contains("MAIN") || upInfo.Contains("40A") || upInfo.Contains("63A")) ? 72 : 54;
                heightMm = 90;
            }
            else if (upTag.Contains("-K") || upTag.Contains("-KM")) { widthMm = 45; heightMm = 85; }
            else if (upTag.Contains("-T") || upTag.Contains("-G")) { widthMm = 90; heightMm = 110; }
            else if (upTag.Contains("-F")) { widthMm = 18; heightMm = 80; }
            else if (upTag.Contains("-X")) { widthMm = 12; heightMm = 60; }
            else { widthMm = 45; heightMm = 80; }
        }

        private sealed class PanelDevice
        {
            public string Tag;
            public string PartNr;
            public string Detail;
            public double WidthMm;
            public double HeightMm;
        }
    }
}
