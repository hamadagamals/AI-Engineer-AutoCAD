using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Eplan.EplApi.DataModel;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Deterministic IEC 60364 / SBC 401 electrical calculations, Excel/CSV BOM exporter, and specs reader.
    /// </summary>
    internal static class EplanEngineering
    {
        private static readonly int[] StandardBreakers = { 6, 10, 16, 20, 25, 32, 40, 50, 63, 80, 100, 125, 160, 200, 250, 315, 400, 630 };

        private sealed class CableSpec
        {
            public readonly double SizeMm2;
            public readonly double BaseAmpacityA;
            public readonly double ResistanceOhmPerKm;
            public readonly double ReactanceOhmPerKm;
            public CableSpec(double s, double a, double r, double x)
            {
                SizeMm2 = s; BaseAmpacityA = a; ResistanceOhmPerKm = r; ReactanceOhmPerKm = x;
            }
        }

        private static readonly CableSpec[] CopperXlpeTable =
        {
            new CableSpec(1.5, 22, 14.8, 0.115),
            new CableSpec(2.5, 30, 8.91, 0.105),
            new CableSpec(4.0, 40, 5.57, 0.098),
            new CableSpec(6.0, 51, 3.71, 0.092),
            new CableSpec(10.0, 70, 2.24, 0.086),
            new CableSpec(16.0, 94, 1.41, 0.081),
            new CableSpec(25.0, 119, 0.89, 0.078),
            new CableSpec(35.0, 148, 0.64, 0.075),
            new CableSpec(50.0, 180, 0.47, 0.073),
            new CableSpec(70.0, 232, 0.32, 0.071),
            new CableSpec(95.0, 282, 0.23, 0.070),
            new CableSpec(120.0, 328, 0.185, 0.069),
            new CableSpec(150.0, 379, 0.149, 0.068),
            new CableSpec(185.0, 434, 0.120, 0.068),
            new CableSpec(240.0, 514, 0.092, 0.067)
        };

        public static Dictionary<string, object> CalculateFeederSizing(Dictionary<string, object> args)
        {
            double powerKw = EplanSafety.GetArgDouble(args, "powerKw", 0.0);
            double currentA = EplanSafety.GetArgDouble(args, "currentA", 0.0);
            int phases = EplanSafety.GetArgInt(args, "phases", 3) == 1 ? 1 : 3;
            double voltageV = EplanSafety.GetArgDouble(args, "voltageV", phases == 3 ? 400.0 : 230.0);
            double pf = Math.Max(0.5, Math.Min(1.0, EplanSafety.GetArgDouble(args, "powerFactor", 0.85)));
            string loadType = EplanSafety.GetArgString(args, "loadType", "motor").Trim().ToLowerInvariant();
            double efficiency = EplanSafety.GetArgDouble(args, "efficiency", loadType == "motor" ? 0.90 : 1.0);
            double lengthM = Math.Max(1.0, EplanSafety.GetArgDouble(args, "lengthM", 25.0));
            double maxVdPct = Math.Max(0.5, Math.Min(10.0, EplanSafety.GetArgDouble(args, "maxVoltageDropPct", 3.0)));
            double ambientC = EplanSafety.GetArgDouble(args, "ambientTempC", 40.0);
            int grouping = Math.Max(1, EplanSafety.GetArgInt(args, "groupingCount", 1));

            double ib = currentA;
            if (ib <= 0 && powerKw > 0)
            {
                double denom = phases == 3
                    ? (Math.Sqrt(3.0) * voltageV * pf * efficiency)
                    : (voltageV * pf * efficiency);
                ib = (powerKw * 1000.0) / Math.Max(1.0, denom);
            }
            if (ib <= 0)
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", "Provide powerKw or currentA > 0." } };
            }

            double kt = ambientC <= 30 ? 1.0 : ambientC <= 35 ? 0.96 : ambientC <= 40 ? 0.91 : ambientC <= 45 ? 0.87 : 0.82;
            double kg = grouping == 1 ? 1.0 : grouping == 2 ? 0.88 : grouping == 3 ? 0.82 : 0.75;
            double totalDerating = kt * kg;

            double minBreakerCurrent = loadType == "motor" ? ib * 1.25 : ib * 1.15;
            int chosenIn = StandardBreakers[StandardBreakers.Length - 1];
            foreach (int b in StandardBreakers)
            {
                if (b >= minBreakerCurrent) { chosenIn = b; break; }
            }

            double sinPhi = Math.Sqrt(Math.Max(0.0, 1.0 - pf * pf));
            double factor = phases == 3 ? Math.Sqrt(3.0) : 2.0;

            CableSpec chosenCable = CopperXlpeTable[CopperXlpeTable.Length - 1];
            double chosenIz = chosenCable.BaseAmpacityA * totalDerating;
            double chosenVdV = 0;
            double chosenVdPct = 0;

            foreach (CableSpec c in CopperXlpeTable)
            {
                double iz = c.BaseAmpacityA * totalDerating;
                double vdV = factor * ib * (lengthM / 1000.0) * (c.ResistanceOhmPerKm * pf + c.ReactanceOhmPerKm * sinPhi);
                double vdPct = (vdV / voltageV) * 100.0;
                if (iz >= chosenIn && vdPct <= maxVdPct)
                {
                    chosenCable = c;
                    chosenIz = iz;
                    chosenVdV = vdV;
                    chosenVdPct = vdPct;
                    break;
                }
                chosenCable = c;
                chosenIz = iz;
                chosenVdV = vdV;
                chosenVdPct = vdPct;
            }

            double peSize = chosenCable.SizeMm2 <= 16.0 ? chosenCable.SizeMm2
                : chosenCable.SizeMm2 <= 35.0 ? 16.0
                : Math.Round(chosenCable.SizeMm2 / 2.0, 0);

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "Ib={0:F1}A | Breaker={1}A | Cable={2}mm2 Cu XLPE (PE {3}mm2) | Vdrop={4:F2}%",
                ib, chosenIn, chosenCable.SizeMm2, peSize, chosenVdPct);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "inputs", new Dictionary<string, object>
                    {
                        { "powerKw", powerKw },
                        { "phases", phases },
                        { "voltageV", voltageV },
                        { "powerFactor", pf },
                        { "lengthM", lengthM },
                        { "ambientTempC", ambientC },
                        { "groupingCount", grouping },
                        { "loadType", loadType }
                    }
                },
                { "designCurrentA", Math.Round(ib, 2) },
                { "deratingFactor", Math.Round(totalDerating, 3) },
                { "recommendedBreakerA", chosenIn },
                { "recommendedCableMm2", chosenCable.SizeMm2 },
                { "recommendedPeMm2", peSize },
                { "deratedAmpacityA", Math.Round(chosenIz, 1) },
                { "voltageDropV", Math.Round(chosenVdV, 2) },
                { "voltageDropPct", Math.Round(chosenVdPct, 2) },
                { "voltageDropCompliant", chosenVdPct <= maxVdPct },
                { "recommendedOverloadMinA", Math.Round(ib * 0.9, 1) },
                { "recommendedOverloadMaxA", Math.Round(ib * 1.15, 1) },
                { "summary", summary }
            };
        }

        public static Dictionary<string, object> CalculateShortCircuitAndLoadBalance(
            Project p, Dictionary<string, object> args)
        {
            double txKva = Math.Max(50.0, EplanSafety.GetArgDouble(args, "transformerKva", 1000.0));
            double ukPct = Math.Max(2.0, EplanSafety.GetArgDouble(args, "ukPct", 6.0));
            double voltageV = EplanSafety.GetArgDouble(args, "voltageV", 400.0);
            double cableMm2 = EplanSafety.GetArgDouble(args, "cableSizeMm2", 50.0);
            double lengthM = Math.Max(0.0, EplanSafety.GetArgDouble(args, "cableLengthM", 20.0));

            double zBaseTx = (voltageV * voltageV) / (txKva * 1000.0) * (ukPct / 100.0);
            CableSpec spec = CopperXlpeTable.FirstOrDefault(c => Math.Abs(c.SizeMm2 - cableMm2) < 0.01) ?? CopperXlpeTable[8];
            double rCable = spec.ResistanceOhmPerKm * (lengthM / 1000.0);
            double xCable = spec.ReactanceOhmPerKm * (lengthM / 1000.0);
            double rTotal = zBaseTx * 0.2 + rCable;
            double xTotal = zBaseTx * 0.98 + xCable;
            double zTotal = Math.Sqrt(rTotal * rTotal + xTotal * xTotal);
            double ik3Ka = (1.05 * voltageV) / (Math.Sqrt(3.0) * Math.Max(0.0001, zTotal)) / 1000.0;

            double l1Kw = 0, l2Kw = 0, l3Kw = 0, threePhaseKw = 0;
            int parsedLoads = 0;

            if (p != null)
            {
                foreach (Page pg in p.Pages)
                {
                    foreach (Function f in pg.Functions)
                    {
                        if (!f.IsMainFunction) continue;
                        string raw = EplanSafety.SafeProp(() => f.Properties.FUNC_CONTACTORPOWER) + " " +
                                     EplanSafety.SafeProp(() => f.Properties.FUNC_TECHNICAL_CHARACTERISTIC) + " " +
                                     EplanSafety.SafeProp(() => f.Properties.FUNC_TEXT);
                        Match m = Regex.Match(raw, @"(\d+(?:\.\d+)?)\s*kW", RegexOptions.IgnoreCase);
                        if (!m.Success) continue;
                        double kw;
                        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out kw)) continue;
                        parsedLoads++;

                        string up = raw.ToUpperInvariant();
                        if (up.Contains("L1") && !up.Contains("L2")) l1Kw += kw;
                        else if (up.Contains("L2") && !up.Contains("L1")) l2Kw += kw;
                        else if (up.Contains("L3") && !up.Contains("L1")) l3Kw += kw;
                        else threePhaseKw += kw;
                    }
                }
            }

            double perPhase3P = threePhaseKw / 3.0;
            double p1 = l1Kw + perPhase3P, p2 = l2Kw + perPhase3P, p3 = l3Kw + perPhase3P;
            double avg = (p1 + p2 + p3) / 3.0;
            double maxDev = Math.Max(Math.Abs(p1 - avg), Math.Max(Math.Abs(p2 - avg), Math.Abs(p3 - avg)));
            double unbalancePct = avg > 0.001 ? (maxDev / avg) * 100.0 : 0.0;

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "transformerKva", txKva },
                { "ukPct", ukPct },
                { "ik3SymmetricalKa", Math.Round(ik3Ka, 2) },
                { "recommendedBreakerIcuKa", ik3Ka <= 10 ? 10 : ik3Ka <= 16 ? 16 : ik3Ka <= 25 ? 25 : ik3Ka <= 36 ? 36 : 50 },
                { "parsedProjectLoadsCount", parsedLoads },
                { "phaseL1Kw", Math.Round(p1, 2) },
                { "phaseL2Kw", Math.Round(p2, 2) },
                { "phaseL3Kw", Math.Round(p3, 2) },
                { "unbalancePct", Math.Round(unbalancePct, 1) }
            };
        }

        public static Dictionary<string, object> ExportBomCsv(
            Project p, string elkPath, Dictionary<string, object> args)
        {
            var bom = EplanInspector.CalculateBom(p);
            var pagesInfo = EplanInspector.ListPages(p, "", 500);

            string outDir = EplanSafety.GetArgString(args, "outputDir", "").Trim();
            if (string.IsNullOrEmpty(outDir))
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                outDir = Path.Combine(desktop, "AI_Engineer_EPLAN_Exports", p.ProjectName ?? "Project");
            }
            Directory.CreateDirectory(outDir);

            string bomPath = Path.Combine(outDir, (p.ProjectName ?? "EPLAN") + "_BOM.csv");
            string pagesPath = Path.Combine(outDir, (p.ProjectName ?? "EPLAN") + "_Pages.csv");

            var bomSb = new StringBuilder();
            bomSb.AppendLine("PartNr,Variant,TypeNotation,Description,Quantity,DeviceTags,Pages");
            var items = bom["items"] as List<Dictionary<string, object>>;
            if (items != null)
            {
                foreach (var it in items)
                {
                    bomSb.AppendLine(string.Join(",", new[]
                    {
                        CsvCell(it["partNr"]),
                        CsvCell(it["variantNr"]),
                        CsvCell(it["typeNotation"]),
                        CsvCell(it["description"]),
                        CsvCell(it["quantity"]),
                        CsvCell(string.Join(" | ", ((List<string>)it["devices"]).ToArray())),
                        CsvCell(string.Join(" | ", ((List<string>)it["pages"]).ToArray()))
                    }));
                }
            }
            File.WriteAllText(bomPath, bomSb.ToString(), new UTF8Encoding(true));

            var pgSb = new StringBuilder();
            pgSb.AppendLine("PageName,PageType,Title,PlotFrame,GridSize,FunctionsCount");
            var pgList = pagesInfo["pages"] as List<Dictionary<string, object>>;
            if (pgList != null)
            {
                foreach (var pg in pgList)
                {
                    pgSb.AppendLine(string.Join(",", new[]
                    {
                        CsvCell(pg["name"]),
                        CsvCell(pg["pageType"]),
                        CsvCell(pg["title"]),
                        CsvCell(pg["plotFrame"]),
                        CsvCell(pg["gridSize"]),
                        CsvCell(pg["functionsCount"])
                    }));
                }
            }
            File.WriteAllText(pagesPath, pgSb.ToString(), new UTF8Encoding(true));

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "bomCsvPath", bomPath },
                { "pagesCsvPath", pagesPath },
                { "uniquePartsCount", bom["uniquePartsCount"] },
                { "totalQuantity", bom["totalQuantity"] }
            };
        }

        public static Dictionary<string, object> ReadProjectSpecsFile(Dictionary<string, object> args)
        {
            string filePath = EplanSafety.GetArgString(args, "filePath", "").Trim();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return new Dictionary<string, object> { { "ok", false }, { "error", "Specs file not found: " + filePath } };

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".xlsx")
            {
                return ReadXlsxFirstSheet(filePath);
            }

            string[] lines = File.ReadAllLines(filePath, Encoding.UTF8);
            var bounded = lines.Take(150).ToList();
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "filePath", filePath },
                { "format", ext.TrimStart('.') },
                { "totalLines", lines.Length },
                { "returnedLines", bounded.Count },
                { "lines", bounded }
            };
        }

        /// <summary>
        /// Parses an Excel (.xlsx) or CSV file into normalized row dictionaries using the first row as headers.
        /// </summary>
        public static List<Dictionary<string, string>> ReadComponentTableRows(string filePath)
        {
            var rawRows = new List<List<string>>();
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".xlsx")
            {
                var xlsx = ReadXlsxFirstSheet(filePath);
                if (!EplanSafety.GetArgBool(xlsx, "ok", false)) return new List<Dictionary<string, string>>();
                var xRows = xlsx["rows"] as List<List<string>>;
                if (xRows != null) rawRows = xRows;
            }
            else
            {
                foreach (string line in File.ReadAllLines(filePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    rawRows.Add(ParseCsvLine(line));
                    if (rawRows.Count >= 300) break;
                }
            }

            if (rawRows.Count < 2) return new List<Dictionary<string, string>>();

            List<string> headers = rawRows[0].Select(h => (h ?? "").Trim()).ToList();
            var result = new List<Dictionary<string, string>>();
            for (int r = 1; r < rawRows.Count; r++)
            {
                var cells = rawRows[r];
                bool anyNonEmpty = false;
                var rowDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < headers.Count; c++)
                {
                    string hdr = headers[c];
                    if (string.IsNullOrEmpty(hdr)) hdr = "Col" + (c + 1);
                    string val = c < cells.Count ? (cells[c] ?? "").Trim() : "";
                    if (!string.IsNullOrEmpty(val)) anyNonEmpty = true;
                    rowDict[hdr] = val;
                }
                if (anyNonEmpty) result.Add(rowDict);
            }
            return result;
        }

        private static List<string> ParseCsvLine(string line)
        {
            var cells = new List<string>();
            var cur = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        cur.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else if ((c == ',' || c == ';') && !inQuotes)
                {
                    cells.Add(cur.ToString());
                    cur.Length = 0;
                }
                else
                {
                    cur.Append(c);
                }
            }
            cells.Add(cur.ToString());
            return cells;
        }

        private static Dictionary<string, object> ReadXlsxFirstSheet(string path)
        {
            var rows = new List<List<string>>();
            using (ZipArchive zip = ZipFile.OpenRead(path))
            {
                var sharedStrings = new List<string>();
                ZipArchiveEntry ssEntry = zip.GetEntry("xl/sharedStrings.xml");
                if (ssEntry != null)
                {
                    var doc = new XmlDocument();
                    using (Stream s = ssEntry.Open()) doc.Load(s);
                    XmlNodeList siNodes = doc.GetElementsByTagName("si");
                    foreach (XmlNode si in siNodes) sharedStrings.Add(si.InnerText ?? "");
                }

                ZipArchiveEntry sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml");
                if (sheetEntry == null)
                    return new Dictionary<string, object> { { "ok", false }, { "error", "xl/worksheets/sheet1.xml not found in workbook." } };

                var sheetDoc = new XmlDocument();
                using (Stream s = sheetEntry.Open()) sheetDoc.Load(s);
                XmlNodeList rowNodes = sheetDoc.GetElementsByTagName("row");
                foreach (XmlNode rNode in rowNodes)
                {
                    var rowCells = new List<string>();
                    foreach (XmlNode cNode in rNode.ChildNodes)
                    {
                        if (cNode.LocalName != "c") continue;
                        string typeAttr = cNode.Attributes != null && cNode.Attributes["t"] != null ? cNode.Attributes["t"].Value : "";
                        string vText = "";
                        foreach (XmlNode child in cNode.ChildNodes)
                        {
                            if (child.LocalName == "v" || child.LocalName == "is")
                            {
                                vText = child.InnerText ?? "";
                                break;
                            }
                        }
                        if (typeAttr == "s")
                        {
                            int idx;
                            if (int.TryParse(vText, out idx) && idx >= 0 && idx < sharedStrings.Count)
                                vText = sharedStrings[idx];
                        }
                        rowCells.Add(vText);
                    }
                    rows.Add(rowCells);
                    if (rows.Count >= 150) break;
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "filePath", path },
                { "format", "xlsx" },
                { "rowsCount", rows.Count },
                { "rows", rows }
            };
        }

        private static string CsvCell(object val)
        {
            string s = Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
            if (s.Contains(",") || s.Contains("\"") || s.Contains("\n") || s.Contains("\r"))
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
    }
}
