using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Eplan.EplApi.DataModel;
using Eplan.EplApi.DataModel.Graphics;
using Eplan.EplApi.HEServices;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Read-only DataModel inspection, auxiliary-contact tracing, BOM calculation, and error auditing.
    /// </summary>
    internal static class EplanInspector
    {
        public static Dictionary<string, object> InspectProject(Project p)
        {
            var props = new Dictionary<string, object>
            {
                { "projectName", p.ProjectName ?? "" },
                { "fullPath", p.ProjectFullName ?? "" },
                { "title", EplanSafety.SafeProp(() => p.Properties.PROJ_NAME) },
                { "description", EplanSafety.SafeProp(() => p.Properties.PROJ_BACKUP_DESCRIPTION) },
                { "drawingNumber", EplanSafety.SafeProp(() => p.Properties.PROJ_DRAWINGNUMBER) },
                { "commission", EplanSafety.SafeProp(() => p.Properties.PROJ_COMMISSION) },
                { "companyName", EplanSafety.SafeProp(() => p.Properties.PROJ_COMPANYNAME) },
                { "creator", EplanSafety.SafeProp(() => p.Properties.PROJ_CREATOR) },
                { "responsible", EplanSafety.SafeProp(() => p.Properties.PROJ_RESPONSIBLEFORPROJECT) },
                { "customerName", EplanSafety.SafeProp(() => p.Properties.PROJ_CUSTOMERNAME1) },
                { "location", EplanSafety.SafeProp(() => p.Properties.PROJ_LOCATION) },
                { "installationName", EplanSafety.SafeProp(() => p.Properties.PROJ_INSTALLATIONNAME) },
                { "projectType", EplanSafety.SafeProp(() => p.Properties.PROJ_TYPE) },
                { "make", EplanSafety.SafeProp(() => p.Properties.PROJ_MAKE) }
            };

            var pagesByType = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int totalFunctions = 0;
            int mainFunctions = 0;
            int missingPartMain = 0;
            var uniqueParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Page pg in p.Pages)
            {
                string pt = pg.PageType.ToString();
                pagesByType[pt] = pagesByType.ContainsKey(pt) ? pagesByType[pt] + 1 : 1;

                foreach (Function f in pg.Functions)
                {
                    totalFunctions++;
                    if (f.IsMainFunction)
                    {
                        mainFunctions++;
                        if (f.ArticleReferences == null || f.ArticleReferences.Length == 0)
                            missingPartMain++;
                    }
                    if (f.ArticleReferences != null)
                    {
                        foreach (ArticleReference ar in f.ArticleReferences)
                        {
                            if (!string.IsNullOrWhiteSpace(ar.PartNr))
                                uniqueParts.Add(ar.PartNr.Trim());
                        }
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "properties", props },
                { "pagesTotal", p.Pages.Length },
                { "pagesByType", pagesByType },
                { "totalFunctions", totalFunctions },
                { "mainFunctions", mainFunctions },
                { "mainFunctionsMissingPart", missingPartMain },
                { "uniquePartNumbersCount", uniqueParts.Count }
            };
        }

        public static Dictionary<string, object> ListPages(Project p, string filterType = "", int limit = 100)
        {
            var list = new List<Dictionary<string, object>>();
            int cappedLimit = Math.Max(1, Math.Min(500, limit));

            foreach (Page pg in p.Pages)
            {
                string pt = pg.PageType.ToString();
                if (!string.IsNullOrWhiteSpace(filterType) &&
                    pt.IndexOf(filterType.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                list.Add(new Dictionary<string, object>
                {
                    { "name", pg.Name ?? "" },
                    { "pageType", pt },
                    { "title", EplanSafety.SafeProp(pg.Properties.PAGE_NOMINATIOMN) },
                    { "counter", EplanSafety.SafeProp(pg.Properties.PAGE_COUNTER) },
                    { "subCounter", EplanSafety.SafeProp(pg.Properties.PAGE_SUBCOUNTER) },
                    { "plotFrame", EplanSafety.SafeProp(pg.Properties.PAGE_FORMPLOT) },
                    { "scale", EplanSafety.SafeProp(pg.Properties.PAGE_SCALE_RELATION) },
                    { "gridSize", pg.GridSize },
                    { "functionsCount", pg.Functions.Length },
                    { "terminalStripsCount", pg.TerminalStrips.Length }
                });

                if (list.Count >= cappedLimit) break;
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "totalPagesInProject", p.Pages.Length },
                { "returnedCount", list.Count },
                { "pages", list }
            };
        }

        public static Page FindPageExact(Project p, string pageName, string counter, string plant, string location)
        {
            if (p == null) return null;
            if (!string.IsNullOrWhiteSpace(pageName))
            {
                Page byName = p.Pages.FirstOrDefault(pg =>
                    string.Equals(pg.Name, pageName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (byName != null) return byName;
            }
            if (!string.IsNullOrWhiteSpace(counter))
            {
                string c = counter.Trim();
                string pl = (plant ?? "").Trim().TrimStart('=');
                string loc = (location ?? "").Trim().TrimStart('+');
                return p.Pages.FirstOrDefault(pg =>
                    string.Equals(EplanSafety.SafeProp(() => pg.Properties.PAGE_COUNTER), c, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrEmpty(pl) || string.Equals(EplanSafety.SafeProp(() => pg.Properties.DESIGNATION_PLANT), pl, StringComparison.OrdinalIgnoreCase)) &&
                    (string.IsNullOrEmpty(loc) || string.Equals(EplanSafety.SafeProp(() => pg.Properties.DESIGNATION_LOCATION), loc, StringComparison.OrdinalIgnoreCase)));
            }
            return null;
        }

        public static Page FindPage(Project p, string pageQuery)
        {
            if (p == null || string.IsNullOrWhiteSpace(pageQuery)) return null;
            string q = pageQuery.Trim();

            Page exact = p.Pages.FirstOrDefault(pg =>
                string.Equals(pg.Name, q, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            Page byCounter = p.Pages.FirstOrDefault(pg =>
                string.Equals(EplanSafety.SafeProp(pg.Properties.PAGE_COUNTER), q, StringComparison.OrdinalIgnoreCase));
            if (byCounter != null) return byCounter;

            return p.Pages.FirstOrDefault(pg =>
                (pg.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                EplanSafety.SafeProp(pg.Properties.PAGE_NOMINATIOMN).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public static Dictionary<string, object> InspectPage(Project p, string pageQuery)
        {
            Page pg = FindPage(p, pageQuery);
            if (pg == null)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "Page not found: " + pageQuery }
                };
            }

            var funcs = new List<Dictionary<string, object>>();
            foreach (Function f in pg.Functions)
            {
                funcs.Add(SerializeFunction(f));
            }

            var texts = new List<Dictionary<string, object>>();
            if (pg.AllGraphicalPlacements != null)
            {
                foreach (Placement pl in pg.AllGraphicalPlacements)
                {
                    Text txt = pl as Text;
                    if (txt != null)
                    {
                        string content = "";
                        try { content = txt.Contents != null ? txt.Contents.GetStringToDisplay(global::Eplan.EplApi.Base.ISOCode.Language.L___) : ""; }
                        catch { content = ""; }
                        if (!string.IsNullOrWhiteSpace(content))
                        {
                            texts.Add(new Dictionary<string, object>
                            {
                                { "text", content.Trim() },
                                { "x", Math.Round(txt.Location.X, 2) },
                                { "y", Math.Round(txt.Location.Y, 2) }
                            });
                        }
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "page", new Dictionary<string, object>
                    {
                        { "name", pg.Name ?? "" },
                        { "pageType", pg.PageType.ToString() },
                        { "title", EplanSafety.SafeProp(pg.Properties.PAGE_NOMINATIOMN) },
                        { "plotFrame", EplanSafety.SafeProp(pg.Properties.PAGE_FORMPLOT) },
                        { "gridSize", pg.GridSize },
                        { "scale", EplanSafety.SafeProp(pg.Properties.PAGE_SCALE_RELATION) },
                        { "sizeX", Math.Round(pg.Size.X, 2) },
                        { "sizeY", Math.Round(pg.Size.Y, 2) },
                        { "plotFrameSizeX", pg.PlotFrame != null ? Math.Round(pg.PlotFrame.Size.X, 2) : 0 },
                        { "plotFrameSizeY", pg.PlotFrame != null ? Math.Round(pg.PlotFrame.Size.Y, 2) : 0 }
                    }
                },
                { "functionsCount", funcs.Count },
                { "functions", funcs },
                { "textsCount", texts.Count },
                { "texts", texts.Take(80).ToList() }
            };
        }

        public static Dictionary<string, object> TraceDeviceAndAux(Project p, string deviceTag)
        {
            if (string.IsNullOrWhiteSpace(deviceTag))
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", "deviceTag is required." } };
            }

            string q = deviceTag.Trim();
            string qStripped = q.TrimStart('-', '+', '=');

            var matches = new List<Function>();
            foreach (Page pg in p.Pages)
            {
                foreach (Function f in pg.Functions)
                {
                    string vis = (f.VisibleName ?? "").Trim();
                    string full = (f.Name ?? "").Trim();
                    if (MatchesTag(vis, q, qStripped) || MatchesTag(full, q, qStripped))
                    {
                        matches.Add(f);
                    }
                }
            }

            if (matches.Count == 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "No device or auxiliary contacts found matching tag: " + deviceTag }
                };
            }

            var mainEntries = new List<Dictionary<string, object>>();
            var auxEntries = new List<Dictionary<string, object>>();
            int unwiredCount = 0;
            bool hasPart = false;

            foreach (Function f in matches)
            {
                var dto = SerializeFunction(f);
                if (f.ArticleReferences != null && f.ArticleReferences.Length > 0) hasPart = true;
                if (f.Connections == null || f.Connections.Length == 0) unwiredCount++;

                if (f.IsMainFunction) mainEntries.Add(dto);
                else auxEntries.Add(dto);
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "query", deviceTag },
                { "totalOccurrences", matches.Count },
                { "mainFunctionsCount", mainEntries.Count },
                { "auxiliaryOrSubFunctionsCount", auxEntries.Count },
                { "unwiredOccurrencesCount", unwiredCount },
                { "hasAssignedPartNumber", hasPart },
                { "isFullyWired", unwiredCount == 0 },
                { "mainFunctions", mainEntries },
                { "auxiliaryAndSubFunctions", auxEntries }
            };
        }

        public static Dictionary<string, object> CalculateBom(Project p)
        {
            var grouped = new Dictionary<string, BomAccumulator>(StringComparer.OrdinalIgnoreCase);
            var missingParts = new List<Dictionary<string, object>>();

            foreach (Page pg in p.Pages)
            {
                foreach (Function f in pg.Functions)
                {
                    if (f.ArticleReferences == null || f.ArticleReferences.Length == 0)
                    {
                        string devTag = GetEffectiveDeviceTag(f);
                        if (f.IsMainFunction && !string.IsNullOrEmpty(devTag))
                        {
                            missingParts.Add(new Dictionary<string, object>
                            {
                                { "deviceTag", devTag },
                                { "page", pg.Name ?? "" },
                                { "category", f.FunctionCategory.ToString() }
                            });
                        }
                        continue;
                    }

                    foreach (ArticleReference ar in f.ArticleReferences)
                    {
                        string partNr = (ar.PartNr ?? "").Trim();
                        if (string.IsNullOrEmpty(partNr)) continue;
                        string key = partNr + "|" + (ar.VariantNr ?? "");
                        BomAccumulator acc;
                        if (!grouped.TryGetValue(key, out acc))
                        {
                            acc = new BomAccumulator
                            {
                                PartNr = partNr,
                                VariantNr = ar.VariantNr ?? "",
                                TypeNotation = EplanSafety.SafeProp(f.Properties.FUNC_TYPENOTATION),
                                Description = EplanSafety.SafeProp(f.Properties.FUNC_ARTICLE_DESCR1)
                            };
                            grouped[key] = acc;
                        }
                        acc.Quantity += (int)Math.Max(1, ar.Count);
                        if (!string.IsNullOrWhiteSpace(f.VisibleName)) acc.Devices.Add(f.VisibleName);
                        if (!string.IsNullOrWhiteSpace(pg.Name)) acc.Pages.Add(pg.Name);
                    }
                }
            }

            var items = grouped.Values
                .OrderByDescending(x => x.Quantity)
                .ThenBy(x => x.PartNr, StringComparer.OrdinalIgnoreCase)
                .Select(x => new Dictionary<string, object>
                {
                    { "partNr", x.PartNr },
                    { "variantNr", x.VariantNr },
                    { "typeNotation", x.TypeNotation },
                    { "description", x.Description },
                    { "quantity", x.Quantity },
                    { "devices", x.Devices.OrderBy(d => d).ToList() },
                    { "pages", x.Pages.OrderBy(pg => pg).ToList() }
                })
                .ToList();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "uniquePartsCount", items.Count },
                { "totalQuantity", items.Sum(i => Convert.ToInt32(i["quantity"])) },
                { "items", items },
                { "mainDevicesMissingPartCount", missingParts.Count },
                { "mainDevicesMissingPart", missingParts.Take(50).ToList() }
            };
        }

        public static Dictionary<string, object> AuditProject(Project p, bool runEplanCheck = false)
        {
            var issues = new List<Dictionary<string, object>>();

            foreach (Page pg in p.Pages)
            {
                string pageTitle = EplanSafety.SafeProp(pg.Properties.PAGE_NOMINATIOMN);
                string plotFrame = EplanSafety.SafeProp(pg.Properties.PAGE_FORMPLOT);
                string pt = pg.PageType.ToString();

                if (string.IsNullOrWhiteSpace(pageTitle))
                {
                    issues.Add(MakeIssue("WARNING", "MISSING_PAGE_TITLE", pg.Name ?? "", "", "Page has no description/title (PAGE_NOMINATIOMN)."));
                }
                if (string.IsNullOrWhiteSpace(plotFrame) && (pt == "Circuit" || pt == "CircuitSingleLine" || pt == "TitlePage"))
                {
                    issues.Add(MakeIssue("WARNING", "MISSING_PLOT_FRAME", pg.Name ?? "", "", "Page has no assigned Plot Frame (PAGE_FORMPLOT)."));
                }

                bool isSchematic = pt == "Circuit" || pt == "CircuitSingleLine";
                foreach (Function f in pg.Functions)
                {
                    string tag = GetEffectiveDeviceTag(f);
                    if (f.IsMainFunction && string.IsNullOrEmpty(tag))
                    {
                        issues.Add(MakeIssue("ERROR", "UNNAMED_MAIN_DEVICE", pg.Name ?? "", f.VisibleName ?? f.Name ?? "", "Main function has no Device Tag."));
                    }
                    if (f.IsMainFunction && !string.IsNullOrEmpty(tag) && (f.ArticleReferences == null || f.ArticleReferences.Length == 0) &&
                        string.IsNullOrWhiteSpace(EplanSafety.SafeProp(() => f.Properties.FUNC_TYPENOTATION)))
                    {
                        issues.Add(MakeIssue("WARNING", "MISSING_PART_NUMBER", pg.Name ?? "", tag, "Main device has no assigned Part Number / Model."));
                    }
                    if (isSchematic && f.IsPlaced && !string.IsNullOrEmpty(tag) && (f.Connections == null || f.Connections.Length == 0) && pt != "CircuitSingleLine")
                    {
                        issues.Add(MakeIssue("WARNING", "UNCONNECTED_SYMBOL", pg.Name ?? "", tag, "Placed schematic function has 0 electrical connections."));
                    }
                }
            }

            string eplanCheckNote = "Skipped";
            if (runEplanCheck)
            {
                try
                {
                    using (var chk = new Check())
                    {
                        chk.VerifyProject(p);
                    }
                    eplanCheckNote = "Executed Check.VerifyProject successfully";
                }
                catch (Exception ex)
                {
                    eplanCheckNote = "Check.VerifyProject error: " + ex.Message;
                }
            }

            int errorCount = issues.Count(i => (string)i["severity"] == "ERROR");
            int warningCount = issues.Count(i => (string)i["severity"] == "WARNING");

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "projectName", p.ProjectName ?? "" },
                { "totalIssues", issues.Count },
                { "errors", errorCount },
                { "warnings", warningCount },
                { "eplanVerifyCheck", eplanCheckNote },
                { "issues", issues.Take(120).ToList() }
            };
        }

        public static Dictionary<string, object> ListMacrosAndFrames(string filter = "", int limit = 60)
        {
            string macroRoot = @"C:\Users\Public\EPLAN\Data\Macros";
            string frameRoot = @"C:\Users\Public\EPLAN\Data\PlotFrames";
            string tmplRoot = @"C:\Users\Public\EPLAN\Data\Templates";

            string f = (filter ?? "").Trim();
            int cap = Math.Max(5, Math.Min(200, limit));

            var macros = FindFiles(macroRoot, new[] { ".ema", ".emp", ".ems" }, f, cap);
            var frames = FindFiles(frameRoot, new[] { ".fn1" }, f, cap);
            var templates = FindFiles(tmplRoot, new[] { ".zw9", ".ept" }, f, cap);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "macrosCount", macros.Count },
                { "macros", macros },
                { "plotFramesCount", frames.Count },
                { "plotFrames", frames },
                { "templatesCount", templates.Count },
                { "templates", templates }
            };
        }

        public static Dictionary<string, object> ListSymbols(Project p, string libraryName = "", string filter = "", int limit = 60)
        {
            var results = new List<Dictionary<string, object>>();
            int cap = Math.Max(5, Math.Min(200, limit));
            string libFilter = (libraryName ?? "").Trim();
            string kw = (filter ?? "").Trim();

            var libs = new List<global::Eplan.EplApi.DataModel.MasterData.SymbolLibrary>();
            if (!string.IsNullOrEmpty(libFilter))
            {
                try
                {
                    libs.Add(new global::Eplan.EplApi.DataModel.MasterData.SymbolLibrary(p, libFilter));
                }
                catch { }
            }
            else if (p.SymbolLibraries != null)
            {
                foreach (var sl in p.SymbolLibraries) libs.Add(sl);
            }

            foreach (var sl in libs)
            {
                if (sl == null || !sl.IsValid || sl.Symbols == null) continue;
                foreach (var sym in sl.Symbols)
                {
                    string sName = sym.Name ?? "";
                    string desc = EplanSafety.SafeProp(() => sym.Properties.SYMB_DESC);
                    if (!string.IsNullOrEmpty(kw) &&
                        sName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0 &&
                        desc.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    results.Add(new Dictionary<string, object>
                    {
                        { "library", sl.Name ?? "" },
                        { "symbolName", sName },
                        { "description", desc },
                        { "variantsCount", sym.Variants != null ? sym.Variants.Length : 0 }
                    });
                    if (results.Count >= cap) break;
                }
                if (results.Count >= cap) break;
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "count", results.Count },
                { "symbols", results }
            };
        }

        public static Dictionary<string, object> InspectPlaceHolders(Project p, string pageQuery)
        {
            Page pg = FindPage(p, pageQuery);
            if (pg == null)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Page not found: " + pageQuery } };

            var items = new List<Dictionary<string, object>>();
            if (pg.AllGraphicalPlacements != null)
            {
                foreach (Placement pl in pg.AllGraphicalPlacements)
                {
                    PlaceHolder ph = pl as PlaceHolder;
                    if (ph == null) continue;
                    var vars = new List<string>();
                    if (ph.VariableNames != null)
                    {
                        foreach (string v in ph.VariableNames) vars.Add(v);
                    }
                    var recs = new List<string>();
                    var recNames = ph.GetRecordNames();
                    if (recNames != null)
                    {
                        foreach (string r in recNames) recs.Add(r);
                    }
                    items.Add(new Dictionary<string, object>
                    {
                        { "name", ph.Name ?? "" },
                        { "recordsCount", ph.NumberOfRecords },
                        { "variables", vars },
                        { "records", recs }
                    });
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "page", pg.Name ?? "" },
                { "placeHoldersCount", items.Count },
                { "placeHolders", items }
            };
        }

        private static List<string> FindFiles(string root, string[] extensions, string filter, int cap)
        {
            var results = new List<string>();
            if (!Directory.Exists(root)) return results;

            foreach (string file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file);
                if (!extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!string.IsNullOrEmpty(filter) && file.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                results.Add(file);
                if (results.Count >= cap) break;
            }
            return results;
        }

        private static Dictionary<string, object> SerializeFunction(Function f)
        {
            var parts = new List<string>();
            if (f.ArticleReferences != null)
            {
                foreach (ArticleReference ar in f.ArticleReferences)
                {
                    if (!string.IsNullOrWhiteSpace(ar.PartNr))
                        parts.Add(ar.PartNr + (string.IsNullOrWhiteSpace(ar.VariantNr) ? "" : ":" + ar.VariantNr));
                }
            }

            return new Dictionary<string, object>
            {
                { "visibleName", f.VisibleName ?? "" },
                { "fullName", f.Name ?? "" },
                { "page", f.Page != null ? (f.Page.Name ?? "") : "" },
                { "isMainFunction", f.IsMainFunction },
                { "category", f.FunctionCategory.ToString() },
                { "x", Math.Round(f.Location.X, 2) },
                { "y", Math.Round(f.Location.Y, 2) },
                { "parts", parts },
                { "typeNotation", EplanSafety.SafeProp(() => f.Properties.FUNC_TYPENOTATION) },
                { "techChar", EplanSafety.SafeProp(() => f.Properties.FUNC_TECHNICAL_CHARACTERISTIC) },
                { "funcText", EplanSafety.SafeProp(() => f.Properties.FUNC_TEXT) },
                { "power", EplanSafety.SafeProp(() => f.Properties.FUNC_CONTACTORPOWER) },
                { "coilVoltage", EplanSafety.SafeProp(() => f.Properties.FUNC_COILVOLTAGE) },
                { "connectionsDesignations", EplanSafety.SafeProp(() => f.Properties.FUNC_ALLCONNECTIONDESIGNATIONS) },
                { "connectionsCount", f.Connections != null ? f.Connections.Length : 0 },
                { "crossReferencesCount", f.CrossReferencedObjectsAll != null ? f.CrossReferencedObjectsAll.Length : 0 }
            };
        }

        internal static string GetEffectiveDeviceTag(Function f)
        {
            if (f == null) return "";
            string vis = (f.VisibleName ?? "").Trim();
            if (!string.IsNullOrEmpty(vis) && vis != "=+" && vis != "=" && vis != "+") return vis;
            string nm = (f.Name ?? "").Trim();
            if (!string.IsNullOrEmpty(nm) && nm != "=+" && nm != "=" && nm != "+") return nm;
            return "";
        }

        private static bool MatchesTag(string candidate, string q, string qStripped)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            if (string.Equals(candidate, q, StringComparison.OrdinalIgnoreCase)) return true;
            if (candidate.EndsWith("-" + qStripped, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(candidate.TrimStart('-', '+', '='), qStripped, StringComparison.OrdinalIgnoreCase)) return true;
            return candidate.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Dictionary<string, object> MakeIssue(string severity, string code, string page, string device, string message)
        {
            return new Dictionary<string, object>
            {
                { "severity", severity },
                { "code", code },
                { "page", page },
                { "device", device },
                { "message", message }
            };
        }

        private sealed class BomAccumulator
        {
            public string PartNr;
            public string VariantNr;
            public string TypeNotation;
            public string Description;
            public int Quantity;
            public readonly HashSet<string> Devices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Pages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
