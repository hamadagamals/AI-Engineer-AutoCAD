using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Eplan.EplApi.Base;
using Eplan.EplApi.DataModel;
using Eplan.EplApi.DataModel.Graphics;
using Eplan.EplApi.DataModel.MasterData;
using Eplan.EplApi.HEServices;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Transactional EPLAN DataModel mutator with automatic pre-write backups and audit logging.
    /// </summary>
    internal static class EplanMutator
    {
        public static Dictionary<string, object> UpdateProjectProperties(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            var changed = new Dictionary<string, string>();

            SetIfProvided(args, "description", val => { p.Properties.PROJ_BACKUP_DESCRIPTION.Set(val); changed["description"] = val; });
            SetIfProvided(args, "title", val => { p.Properties.PROJ_BACKUP_DESCRIPTION.Set(val); changed["description"] = val; });
            SetIfProvided(args, "drawingNumber", val => { p.Properties.PROJ_DRAWINGNUMBER.Set(val); changed["drawingNumber"] = val; });
            SetIfProvided(args, "commission", val => { p.Properties.PROJ_COMMISSION.Set(val); changed["commission"] = val; });
            SetIfProvided(args, "companyName", val => { p.Properties.PROJ_COMPANYNAME.Set(val); changed["companyName"] = val; });
            SetIfProvided(args, "creator", val => { p.Properties.PROJ_CREATOR.Set(val); changed["creator"] = val; });
            SetIfProvided(args, "responsible", val => { p.Properties.PROJ_RESPONSIBLEFORPROJECT.Set(val); changed["responsible"] = val; });
            SetIfProvided(args, "customerName", val => { p.Properties.PROJ_CUSTOMERNAME1.Set(val); changed["customerName"] = val; });
            SetIfProvided(args, "location", val => { p.Properties.PROJ_LOCATION.Set(val); changed["location"] = val; });
            SetIfProvided(args, "installationName", val => { p.Properties.PROJ_INSTALLATIONNAME.Set(val); changed["installationName"] = val; });
            SetIfProvided(args, "projectType", val => { p.Properties.PROJ_TYPE.Set(val); changed["projectType"] = val; });
            SetIfProvided(args, "make", val => { p.Properties.PROJ_MAKE.Set(val); changed["make"] = val; });

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "updatedFieldsCount", changed.Count },
                { "updatedFields", changed }
            };
            EplanSafety.AppendAudit("update_project_properties", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> CreateOrUpdatePage(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageName = EplanSafety.GetArgString(args, "pageName", "").Trim();
            string counter = EplanSafety.GetArgString(args, "counter", "").Trim();
            string plant = EplanSafety.GetArgString(args, "plant", "").Trim();
            string location = EplanSafety.GetArgString(args, "location", "").Trim();
            string title = EplanSafety.GetArgString(args, "title", "").Trim();
            string plotFrame = EplanSafety.GetArgString(args, "plotFrame", "").Trim();
            string scale = EplanSafety.GetArgString(args, "scale", "").Trim();
            string pageTypeStr = EplanSafety.GetArgString(args, "pageType", "Circuit").Trim();
            double gridSize = EplanSafety.GetArgDouble(args, "gridSize", 0.0);

            if (string.IsNullOrEmpty(pageName) && string.IsNullOrEmpty(counter))
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", "Provide either pageName or counter." } };
            }

            Page page = EplanInspector.FindPageExact(p, pageName, counter, plant, location);
            bool created = false;

            if (page == null)
            {
                DocumentTypeManager.DocumentType docType = ParseDocumentType(pageTypeStr);
                var ppl = new PagePropertyList();
                if (!string.IsNullOrEmpty(plant)) ppl.DESIGNATION_PLANT.Set(plant.TrimStart('='));
                if (!string.IsNullOrEmpty(location)) ppl.DESIGNATION_LOCATION.Set(location.TrimStart('+'));

                if (!string.IsNullOrEmpty(counter))
                {
                    ppl.PAGE_COUNTER.Set(counter);
                }
                else
                {
                    ppl.PAGE_NAME.Set(pageName);
                }

                page = new Page(p, docType, ppl);
                created = true;
            }

            if (!string.IsNullOrEmpty(title))
            {
                page.Properties.PAGE_NOMINATIOMN.Set(title);
            }
            if (!string.IsNullOrEmpty(plotFrame))
            {
                string resolvedFrame = ResolvePlotFrameName(plotFrame);
                page.Properties.PAGE_FORMPLOT.Set(resolvedFrame);
            }
            if (!string.IsNullOrEmpty(scale))
            {
                page.Properties.PAGE_SCALE_RELATION.Set(scale);
            }
            if (gridSize > 0.1 && gridSize <= 50.0)
            {
                page.GridSize = gridSize;
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "created", created },
                { "backupDir", backupDir },
                { "pageName", page.Name ?? "" },
                { "pageType", page.PageType.ToString() },
                { "title", EplanSafety.SafeProp(page.Properties.PAGE_NOMINATIOMN) },
                { "plotFrame", EplanSafety.SafeProp(page.Properties.PAGE_FORMPLOT) },
                { "gridSize", page.GridSize }
            };
            EplanSafety.AppendAudit("create_or_update_page", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> InsertWindowMacro(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageQuery = EplanSafety.GetArgString(args, "pageName", "").Trim();
            string macroQuery = EplanSafety.GetArgString(args, "macroPath", "").Trim();
            int variant = EplanSafety.GetArgInt(args, "variant", 0);
            double x = EplanSafety.GetArgDouble(args, "x", 80.0);
            double y = EplanSafety.GetArgDouble(args, "y", 180.0);
            string repTypeStr = EplanSafety.GetArgString(args, "repType", "MultiLine").Trim();
            string deviceTag = EplanSafety.GetArgString(args, "deviceTag", "").Trim();
            string partNr = EplanSafety.GetArgString(args, "partNr", "").Trim();
            string typeNotation = EplanSafety.GetArgString(args, "typeNotation", "").Trim();
            string techChar = EplanSafety.GetArgString(args, "techChar", "").Trim();
            string funcText = EplanSafety.GetArgString(args, "funcText", "").Trim();

            Page pg = EplanInspector.FindPage(p, pageQuery);
            if (pg == null)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Target page not found: " + pageQuery } };

            string resolvedMacro = ResolveMacroPath(macroQuery);
            if (string.IsNullOrEmpty(resolvedMacro) || !File.Exists(resolvedMacro))
                return new Dictionary<string, object> { { "ok", false }, { "error", "Macro file (.ema) not found: " + macroQuery } };

            WindowMacro.Enums.RepresentationType repType = ParseRepType(repTypeStr);
            using (var wm = new WindowMacro())
            {
                wm.Open(resolvedMacro, p);
                if (!wm.ExistVariant(repType, variant))
                {
                    WindowMacro.Enums.RepresentationType[] availTypes = wm.RepresentationTypes;
                    if (availTypes != null && availTypes.Length > 0)
                    {
                        if (!availTypes.Contains(repType))
                        {
                            if (availTypes.Contains(WindowMacro.Enums.RepresentationType.MultiLine)) repType = WindowMacro.Enums.RepresentationType.MultiLine;
                            else if (availTypes.Contains(WindowMacro.Enums.RepresentationType.SingleLine)) repType = WindowMacro.Enums.RepresentationType.SingleLine;
                            else if (availTypes.Contains(WindowMacro.Enums.RepresentationType.Overview)) repType = WindowMacro.Enums.RepresentationType.Overview;
                            else repType = availTypes[0];
                        }
                        int[] vars = wm.GetVariants(repType);
                        if (vars != null && vars.Length > 0 && !vars.Contains(variant))
                        {
                            variant = vars[0];
                        }
                    }
                }
            }

            StorableObject[] inserted;
            using (var ins = new Insert())
            {
                inserted = ins.WindowMacro(
                    resolvedMacro,
                    repType,
                    variant,
                    pg,
                    new PointD(x, y),
                    Insert.MoveKind.Absolute,
                    WindowMacro.Enums.NumerationMode.Number
                );
            }

            var insertedTags = new List<string>();
            if (inserted != null)
            {
                bool appliedOverride = false;
                foreach (StorableObject obj in inserted)
                {
                    Function fn = obj as Function;
                    if (fn == null) continue;

                    if (fn.IsMainFunction && !appliedOverride)
                    {
                        if (!string.IsNullOrEmpty(deviceTag)) SetFunctionTag(fn, deviceTag);
                        ApplyFunctionMetadata(fn, partNr, typeNotation, techChar, "", "", funcText);
                        appliedOverride = true;
                    }
                    if (!string.IsNullOrEmpty(fn.VisibleName))
                        insertedTags.Add(fn.VisibleName);
                }
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "page", pg.Name ?? "" },
                { "macroPath", resolvedMacro },
                { "x", x },
                { "y", y },
                { "insertedObjectsCount", inserted != null ? inserted.Length : 0 },
                { "insertedDeviceTags", insertedTags.Distinct().ToList() }
            };
            EplanSafety.AppendAudit("insert_window_macro", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> AssignDeviceModel(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string deviceTag = EplanSafety.GetArgString(args, "deviceTag", "").Trim();
            string pageFilter = EplanSafety.GetArgString(args, "pageName", "").Trim();
            string newDeviceTag = EplanSafety.GetArgString(args, "newDeviceTag", "").Trim();
            string partNr = EplanSafety.GetArgString(args, "partNr", "").Trim();
            string typeNotation = EplanSafety.GetArgString(args, "typeNotation", "").Trim();
            string techChar = EplanSafety.GetArgString(args, "techChar", "").Trim();
            string power = EplanSafety.GetArgString(args, "power", "").Trim();
            string coilVoltage = EplanSafety.GetArgString(args, "coilVoltage", "").Trim();
            string funcText = EplanSafety.GetArgString(args, "funcText", "").Trim();

            if (string.IsNullOrEmpty(deviceTag))
                return new Dictionary<string, object> { { "ok", false }, { "error", "deviceTag is required." } };

            var targets = new List<Function>();
            string stripped = deviceTag.TrimStart('-', '+', '=');

            foreach (Page pg in p.Pages)
            {
                if (!string.IsNullOrEmpty(pageFilter) &&
                    !string.Equals(pg.Name, pageFilter, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(EplanSafety.SafeProp(pg.Properties.PAGE_COUNTER), pageFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (Function f in pg.Functions)
                {
                    string vis = (f.VisibleName ?? "").Trim();
                    if (string.Equals(vis, deviceTag, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(vis.TrimStart('-', '+', '='), stripped, StringComparison.OrdinalIgnoreCase))
                    {
                        targets.Add(f);
                    }
                }
            }

            if (targets.Count == 0)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Device not found: " + deviceTag } };

            int updatedCount = 0;

            foreach (Function fn in targets)
            {
                if (!string.IsNullOrEmpty(newDeviceTag))
                    fn.VisibleName = newDeviceTag;

                if (fn.IsMainFunction || targets.Count == 1)
                {
                    ApplyFunctionMetadata(fn, partNr, typeNotation, techChar, power, coilVoltage, funcText);
                }
                updatedCount++;
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "deviceTag", string.IsNullOrEmpty(newDeviceTag) ? deviceTag : newDeviceTag },
                { "updatedOccurrences", updatedCount },
                { "partNr", partNr },
                { "typeNotation", typeNotation }
            };
            EplanSafety.AppendAudit("assign_device_model", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> DrawAnnotations(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageQuery = EplanSafety.GetArgString(args, "pageName", "").Trim();
            string boxTitle = EplanSafety.GetArgString(args, "title", "AI-Engineer Schedule / Notes").Trim();
            double x = EplanSafety.GetArgDouble(args, "x", 20.0);
            double y = EplanSafety.GetArgDouble(args, "y", 250.0);
            double width = EplanSafety.GetArgDouble(args, "width", 140.0);
            double rowHeight = EplanSafety.GetArgDouble(args, "rowHeight", 10.0);
            double textHeight = EplanSafety.GetArgDouble(args, "textHeight", 3.2);

            Page pg = EplanInspector.FindPage(p, pageQuery);
            if (pg == null)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Target page not found: " + pageQuery } };

            var rows = new List<string>();
            if (args.ContainsKey("rows") && args["rows"] is IEnumerable)
            {
                foreach (object item in (IEnumerable)args["rows"])
                {
                    string s = Convert.ToString(item);
                    if (!string.IsNullOrWhiteSpace(s)) rows.Add(s.Trim());
                }
            }

            int totalRows = 1 + rows.Count;
            double totalHeight = totalRows * rowHeight;

            Rectangle frame = new Rectangle();
            frame.Create(pg);
            frame.SetArea(new PointD(x, y - totalHeight), new PointD(x + width, y));

            Text headerTxt = new Text();
            headerTxt.Create(pg, boxTitle, textHeight + 0.6);
            headerTxt.Location = new PointD(x + 3.0, y - (rowHeight * 0.7));

            for (int i = 0; i < rows.Count; i++)
            {
                double lineY = y - ((i + 1) * rowHeight);
                Line sep = new Line();
                sep.Create(pg, new PointD(x, lineY), new PointD(x + width, lineY));

                Text rowTxt = new Text();
                rowTxt.Create(pg, rows[i], textHeight);
                rowTxt.Location = new PointD(x + 3.0, lineY - (rowHeight * 0.7));
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "page", pg.Name ?? "" },
                { "title", boxTitle },
                { "rowsDrawn", rows.Count }
            };
            EplanSafety.AppendAudit("draw_annotations", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> GenerateReports(Project p, string elkPath, string backupDir)
        {
            using (var rep = new Reports())
            {
                rep.GenerateProject(p);
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "projectName", p.ProjectName ?? "" },
                { "pagesTotalAfterReports", p.Pages.Length }
            };
            EplanSafety.AppendAudit("generate_reports", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> RenumberPages(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            int startNumber = EplanSafety.GetArgInt(args, "startNumber", 1);
            int step = Math.Max(1, EplanSafety.GetArgInt(args, "step", 1));
            bool fillGaps = EplanSafety.GetArgBool(args, "fillGaps", true);
            string filterType = EplanSafety.GetArgString(args, "filterType", "").Trim();

            var targetPages = p.Pages.Where(pg =>
                string.IsNullOrEmpty(filterType) ||
                pg.PageType.ToString().IndexOf(filterType, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();

            if (targetPages.Length == 0)
                return new Dictionary<string, object> { { "ok", false }, { "error", "No matching pages found to renumber." } };

            using (var rn = new Renumber())
            {
                rn.Pages(targetPages, fillGaps, startNumber, step, true, false, Renumber.Enums.SubPages.Retain);
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "renumberedCount", targetPages.Length },
                { "startNumber", startNumber },
                { "step", step }
            };
            EplanSafety.AppendAudit("renumber_pages", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> RenumberDevices(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            int startNumber = EplanSafety.GetArgInt(args, "startNumber", 1);
            int step = Math.Max(1, EplanSafety.GetArgInt(args, "step", 1));
            int digits = Math.Max(1, EplanSafety.GetArgInt(args, "digits", 1));
            string format = EplanSafety.GetArgString(args, "format", "").Trim();

            using (var rn = new Renumber())
            {
                rn.DeviceTags(p, format, startNumber, "", step, digits);
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "startNumber", startNumber },
                { "step", step },
                { "digits", digits }
            };
            EplanSafety.AppendAudit("renumber_devices", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> ApplyPlaceHolder(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageQuery = EplanSafety.GetArgString(args, "pageName", "").Trim();
            string phName = EplanSafety.GetArgString(args, "placeHolderName", "").Trim();
            string recordName = EplanSafety.GetArgString(args, "recordName", "AI_Custom").Trim();

            Page pg = EplanInspector.FindPage(p, pageQuery);
            if (pg == null)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Page not found: " + pageQuery } };

            PlaceHolder targetPh = null;
            if (pg.AllGraphicalPlacements != null)
            {
                foreach (Placement pl in pg.AllGraphicalPlacements)
                {
                    PlaceHolder ph = pl as PlaceHolder;
                    if (ph == null) continue;
                    if (string.IsNullOrEmpty(phName) ||
                        string.Equals(ph.Name, phName, StringComparison.OrdinalIgnoreCase))
                    {
                        targetPh = ph;
                        break;
                    }
                }
            }

            if (targetPh == null)
                return new Dictionary<string, object> { { "ok", false }, { "error", "No PlaceHolder found on page: " + pg.Name } };

            var valuesMap = args.ContainsKey("values") && args["values"] is Dictionary<string, object>
                ? (Dictionary<string, object>)args["values"]
                : null;

            if (valuesMap != null && valuesMap.Count > 0)
            {
                if (targetPh.FindRecord(recordName) < 0)
                    targetPh.AddRecord(recordName);
                foreach (var kv in valuesMap)
                {
                    targetPh.set_Value(recordName, kv.Key, Convert.ToString(kv.Value) ?? "");
                }
            }

            targetPh.ApplyRecord(recordName, true);

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "page", pg.Name ?? "" },
                { "placeHolderName", targetPh.Name ?? "" },
                { "recordApplied", recordName }
            };
            EplanSafety.AppendAudit("apply_placeholder", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> PlaceSymbolAndWire(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageQuery = EplanSafety.GetArgString(args, "pageName", "").Trim();
            string libName = EplanSafety.GetArgString(args, "libraryName", "IEC_symbol").Trim();
            string symName = EplanSafety.GetArgString(args, "symbolName", "").Trim();
            int variantIdx = Math.Max(0, EplanSafety.GetArgInt(args, "variant", 0));
            double x = EplanSafety.GetArgDouble(args, "x", 80.0);
            double y = EplanSafety.GetArgDouble(args, "y", 180.0);
            string deviceTag = EplanSafety.GetArgString(args, "deviceTag", "").Trim();
            string partNr = EplanSafety.GetArgString(args, "partNr", "").Trim();
            string techChar = EplanSafety.GetArgString(args, "techChar", "").Trim();
            string funcText = EplanSafety.GetArgString(args, "funcText", "").Trim();
            string connectToTag = EplanSafety.GetArgString(args, "connectToDeviceTag", "").Trim();

            Page pg = EplanInspector.FindPage(p, pageQuery);
            if (pg == null)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Page not found: " + pageQuery } };
            if (string.IsNullOrEmpty(symName))
                return new Dictionary<string, object> { { "ok", false }, { "error", "symbolName is required." } };

            var lib = new SymbolLibrary(p, libName);
            if (!lib.IsValid)
                return new Dictionary<string, object> { { "ok", false }, { "error", "SymbolLibrary not found in project: " + libName } };

            Symbol sym = new Symbol(lib, symName);
            if (!sym.IsValid || sym.Variants == null || sym.Variants.Length == 0)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Symbol not found: " + symName + " in " + libName } };

            SymbolVariant sv = sym.Variants[Math.Min(variantIdx, sym.Variants.Length - 1)];
            Function fn = new Function();
            fn.Create(pg, sv);
            fn.Location = new PointD(x, y);

            if (!string.IsNullOrEmpty(deviceTag)) SetFunctionTag(fn, deviceTag);
            ApplyFunctionMetadata(fn, partNr, "", techChar, "", "", funcText);

            int wiredCount = 0;
            if (!string.IsNullOrEmpty(connectToTag))
            {
                string stripped = connectToTag.TrimStart('-', '+', '=');
                Function targetFn = pg.Functions.FirstOrDefault(f =>
                    string.Equals(f.VisibleName, connectToTag, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals((f.VisibleName ?? "").TrimStart('-', '+', '='), stripped, StringComparison.OrdinalIgnoreCase));
                if (targetFn != null)
                {
                    using (var cs = new ConnectionService())
                    {
                        var srcList = new System.Collections.ArrayList { fn };
                        var dstList = new System.Collections.ArrayList { targetFn };
                        Connection[] conns = cs.InterconnectDevices(srcList, dstList);
                        wiredCount = conns != null ? conns.Length : 0;
                    }
                }
            }

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "page", pg.Name ?? "" },
                { "library", libName },
                { "symbolName", symName },
                { "deviceTag", fn.VisibleName ?? "" },
                { "x", x },
                { "y", y },
                { "partNr", partNr },
                { "wiredConnectionsCreated", wiredCount }
            };
            EplanSafety.AppendAudit("place_symbol_and_wire", elkPath, result, true);
            return result;
        }

        public static Dictionary<string, object> CreateNewProject(
            ProjectManager pm, Dictionary<string, object> args)
        {
            string projName = EplanSafety.GetArgString(args, "projectName", "New_EPLAN_Project").Trim();
            projName = SanitizeFileName(projName);
            string folder = EplanSafety.GetArgString(args, "projectFolder", "").Trim();
            if (string.IsNullOrEmpty(folder))
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                folder = Path.Combine(docs, "EPLAN_Projects");
            }
            Directory.CreateDirectory(folder);

            string elkPath = Path.Combine(folder, projName + ".elk");
            if (File.Exists(elkPath))
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "Project already exists at: " + elkPath }
                };
            }

            string template = ResolveTemplatePath(EplanSafety.GetArgString(args, "templatePath", ""));
            if (string.IsNullOrEmpty(template) || !File.Exists(template))
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "EPLAN project template (.zw9) not found." }
                };
            }

            Project p = null;
            try
            {
                p = pm.CreateProject(elkPath, template);
                ApplyProjectPropsFromArgs(p, args);

                bool createCover = EplanSafety.GetArgBool(args, "createCoverPage", true);
                if (createCover)
                {
                    Page cover = p.Pages.FirstOrDefault(pg => pg.PageType == DocumentTypeManager.DocumentType.TitlePage);
                    if (cover == null)
                    {
                        string coverCounter = EplanInspector.FindPageExact(p, "", "1", "", "") == null
                            ? "1"
                            : GetNextFreeCircuitCounter(p).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var ppl = new PagePropertyList();
                        ppl.PAGE_COUNTER.Set(coverCounter);
                        cover = new Page(p, DocumentTypeManager.DocumentType.TitlePage, ppl);
                    }
                    string coverTitle = EplanSafety.GetArgString(args, "coverTitle", EplanSafety.GetArgString(args, "description", projName));
                    cover.Properties.PAGE_NOMINATIOMN.Set(coverTitle);
                    string pf = EplanSafety.GetArgString(args, "plotFrame", "FN1_001");
                    if (!string.IsNullOrEmpty(pf))
                        cover.Properties.PAGE_FORMPLOT.Set(Path.GetFileNameWithoutExtension(pf));
                }

                string excelPath = EplanSafety.GetArgString(args, "filePath", "").Trim();
                Dictionary<string, object> importRes = null;
                if (!string.IsNullOrEmpty(excelPath) && File.Exists(excelPath))
                {
                    importRes = ImportComponentsFromExcel(p, elkPath, "", args);
                }

                string firstPg = p.Pages.Length > 0 ? (p.Pages[0].Name ?? "") : "";
                var result = new Dictionary<string, object>
                {
                    { "ok", true },
                    { "elkPath", elkPath },
                    { "projectName", p.ProjectName ?? projName },
                    { "templateUsed", template },
                    { "pagesTotal", p.Pages.Length },
                    { "focusPageName", firstPg }
                };
                if (importRes != null)
                {
                    foreach (var kv in importRes)
                    {
                        if (kv.Key != "ok") result[kv.Key] = kv.Value;
                    }
                    result["pagesTotal"] = p.Pages.Length;
                }
                EplanSafety.AppendAudit("create_project", elkPath, result, true);
                return result;
            }
            finally
            {
                if (p != null)
                {
                    try { p.Close(); } catch { }
                    try { p.Dispose(); } catch { }
                }
            }
        }

        public static Dictionary<string, object> ImportComponentsFromExcel(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string filePath = EplanSafety.GetArgString(args, "filePath", "").Trim();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return new Dictionary<string, object> { { "ok", false }, { "error", "Excel/CSV file not found: " + filePath } };

            bool placeOnSchematics = EplanSafety.GetArgBool(args, "placeOnSchematics", true);
            string plotFrame = EplanSafety.GetArgString(args, "plotFrame", "FN1_001").Trim();

            var rows = EplanEngineering.ReadComponentTableRows(filePath);
            if (rows.Count == 0)
                return new Dictionary<string, object> { { "ok", false }, { "error", "No component rows found in: " + filePath } };

            var lib = new SymbolLibrary(p, "IEC_symbol");
            bool libValid = lib.IsValid;
            int deviceListAdded = 0;
            int placedCount = 0;
            int pagesCreated = 0;
            var importedItems = new List<Dictionary<string, object>>();
            var scheduleRows = new List<string>();
            var pageMap = new Dictionary<string, Page>(StringComparer.OrdinalIgnoreCase);
            var perPageCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            int autoCounter = 1;
            int maxColsPerPage = 6;
            int nextPageNum = GetNextFreeCircuitCounter(p);

            using (var ds = new DeviceService())
            {
                foreach (var row in rows)
                {
                    string tag = PickCol(row, "Tag", "DeviceTag", "DT", "Symbol", "الرمز", "التاج");
                    string partNr = PickCol(row, "PartNr", "Model", "PartNumber", "OrderNumber", "الموديل", "رقم القطعة");
                    string desc = PickCol(row, "Description", "Desc", "Name", "FunctionText", "الوصف", "الاسم");
                    string cat = PickCol(row, "Category", "Type", "النوع");
                    string power = PickCol(row, "Power", "PowerKw", "KW", "القدرة");
                    string volt = PickCol(row, "Voltage", "CoilVoltage", "الجهد");
                    string pageGroup = PickCol(row, "Page", "Sheet", "الصفحة");
                    string qtyStr = PickCol(row, "Qty", "Quantity", "الكمية");

                    if (string.IsNullOrEmpty(tag))
                    {
                        string prefix = InferPrefix(cat, desc);
                        tag = prefix + (autoCounter++);
                    }
                    if (!tag.StartsWith("-") && !tag.StartsWith("+") && !tag.StartsWith("="))
                    {
                        tag = "-" + tag;
                    }

                    if (!string.IsNullOrEmpty(partNr))
                    {
                        try
                        {
                            DeviceListEntry dle = ds.CreateDeviceListItem(p, partNr);
                            if (dle != null && !string.IsNullOrEmpty(desc))
                            {
                                try { dle.Properties.DEVICELISTENTRY_DESCRIPTION.Set(desc); } catch { }
                            }
                            deviceListAdded++;
                        }
                        catch { }
                    }

                    string assignedPageName = "";
                    if (placeOnSchematics && libValid)
                    {
                        string groupKey = string.IsNullOrEmpty(pageGroup)
                            ? ("AUTO_" + (placedCount / maxColsPerPage + 1))
                            : pageGroup;

                        Page targetPg;
                        if (!pageMap.TryGetValue(groupKey, out targetPg))
                        {
                            targetPg = EplanInspector.FindPageExact(p, groupKey, groupKey, "", "");
                            if (targetPg == null)
                            {
                                string cStr = nextPageNum.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                while (EplanInspector.FindPageExact(p, "", cStr, "", "") != null)
                                {
                                    nextPageNum++;
                                    cStr = nextPageNum.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                }
                                var ppl = new PagePropertyList();
                                ppl.PAGE_COUNTER.Set(cStr);
                                targetPg = new Page(p, DocumentTypeManager.DocumentType.Circuit, ppl);
                                targetPg.Properties.PAGE_NOMINATIOMN.Set(string.IsNullOrEmpty(pageGroup)
                                    ? ("Components Schematic - Sheet " + cStr)
                                    : pageGroup);
                                if (!string.IsNullOrEmpty(plotFrame))
                                    targetPg.Properties.PAGE_FORMPLOT.Set(Path.GetFileNameWithoutExtension(plotFrame));
                                targetPg.GridSize = 4.0;
                                pagesCreated++;
                                nextPageNum++;
                            }
                            pageMap[groupKey] = targetPg;
                            perPageCount[groupKey] = 0;
                        }

                        int slot = perPageCount[groupKey];
                        perPageCount[groupKey] = slot + 1;
                        double px = 48.0 + (slot % maxColsPerPage) * 44.0;
                        double py = 188.0 - (slot / maxColsPerPage) * 56.0;

                        Symbol sym = FindBestSymbol(lib, tag, cat);
                        if (sym != null && sym.Variants != null && sym.Variants.Length > 0)
                        {
                            Function fn = new Function();
                            fn.Create(targetPg, sym.Variants[0]);
                            fn.Location = new PointD(px, py);
                            SetFunctionTag(fn, tag);
                            string tech = string.Join(" ", new[] { power, volt }.Where(s => !string.IsNullOrEmpty(s)).ToArray());
                            ApplyFunctionMetadata(fn, partNr, partNr, tech, power, volt, desc);
                            placedCount++;
                            assignedPageName = targetPg.Name ?? "";
                        }
                    }

                    string lineSummary = tag
                        + (string.IsNullOrEmpty(partNr) ? "" : " | " + partNr)
                        + (string.IsNullOrEmpty(power) ? "" : " | " + power)
                        + (string.IsNullOrEmpty(desc) ? "" : " | " + desc)
                        + (string.IsNullOrEmpty(qtyStr) ? "" : " (Qty: " + qtyStr + ")");
                    scheduleRows.Add(lineSummary);

                    importedItems.Add(new Dictionary<string, object>
                    {
                        { "deviceTag", tag },
                        { "partNr", partNr },
                        { "description", desc },
                        { "power", power },
                        { "voltage", volt },
                        { "page", assignedPageName }
                    });
                }
            }

            if (pageMap.Count > 0 && scheduleRows.Count > 0)
            {
                Page firstPg = pageMap.Values.First();
                var annArgs = new Dictionary<string, object>
                {
                    { "pageName", firstPg.Name },
                    { "title", "Imported Components List (" + importedItems.Count + ")" },
                    { "rows", scheduleRows.Take(14).ToList() },
                    { "x", 24.0 },
                    { "y", 118.0 },
                    { "width", 220.0 },
                    { "rowHeight", 6.5 },
                    { "textHeight", 2.5 }
                };
                DrawAnnotations(p, elkPath, backupDir, annArgs);
            }

            var res = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "elkPath", elkPath },
                { "rowsRead", rows.Count },
                { "deviceListEntriesCreated", deviceListAdded },
                { "componentsPlacedOnSchematics", placedCount },
                { "pagesCreated", pagesCreated },
                { "components", importedItems.Take(50).ToList() }
            };
            EplanSafety.AppendAudit("import_components_from_excel", elkPath, res, true);
            return res;
        }

        public static Dictionary<string, object> DrawSingleLineDiagram(
            Project p, string elkPath, string backupDir, Dictionary<string, object> args)
        {
            string pageName = EplanSafety.GetArgString(args, "pageName", "").Trim();
            string counter = EplanSafety.GetArgString(args, "counter", "").Trim();
            string panelName = EplanSafety.GetArgString(args, "panelName", "MDB-01").Trim();
            string title = EplanSafety.GetArgString(args, "title", "Single Line Diagram - " + panelName).Trim();
            string plotFrame = EplanSafety.GetArgString(args, "plotFrame", "FN1_001").Trim();
            string supplyVoltage = EplanSafety.GetArgString(args, "supplyVoltage", "3x400V / 230V 50Hz").Trim();
            string mainTag = EplanSafety.GetArgString(args, "mainBreakerTag", "-Q0").Trim();
            string mainRating = EplanSafety.GetArgString(args, "mainBreakerRating", "40A").Trim();
            string mainPart = EplanSafety.GetArgString(args, "mainBreakerPartNr", "").Trim();
            string mainCable = EplanSafety.GetArgString(args, "mainCableSpec", "4x10mm2 Cu").Trim();

            int defaultBranches = Math.Max(1, Math.Min(12, EplanSafety.GetArgInt(args, "branchCount", 4)));
            string defaultBranchRating = EplanSafety.GetArgString(args, "branchRating", "16A").Trim();
            string defaultBranchPart = EplanSafety.GetArgString(args, "branchPartNr", "").Trim();
            string defaultBranchCable = EplanSafety.GetArgString(args, "branchCableSpec", "3x2.5mm2 Cu").Trim();

            var branchList = new List<Dictionary<string, string>>();
            if (args != null && args.ContainsKey("branches") && args["branches"] is IEnumerable)
            {
                int idx = 1;
                foreach (object item in (IEnumerable)args["branches"])
                {
                    var bm = item as Dictionary<string, object>;
                    if (bm == null) continue;
                    branchList.Add(new Dictionary<string, string>
                    {
                        { "tag", EplanSafety.GetArgString(bm, "tag", "-Q" + idx) },
                        { "rating", EplanSafety.GetArgString(bm, "rating", defaultBranchRating) },
                        { "partNr", EplanSafety.GetArgString(bm, "partNr", defaultBranchPart) },
                        { "cableSpec", EplanSafety.GetArgString(bm, "cableSpec", defaultBranchCable) },
                        { "loadName", EplanSafety.GetArgString(bm, "loadName", "Circuit " + idx) }
                    });
                    idx++;
                }
            }
            if (branchList.Count == 0)
            {
                for (int i = 1; i <= defaultBranches; i++)
                {
                    branchList.Add(new Dictionary<string, string>
                    {
                        { "tag", "-Q" + i },
                        { "rating", defaultBranchRating },
                        { "partNr", defaultBranchPart },
                        { "cableSpec", defaultBranchCable },
                        { "loadName", "Feeder " + i }
                    });
                }
            }

            Page pg = EplanInspector.FindPageExact(p, pageName, counter, "", "");
            bool created = false;
            if (pg == null)
            {
                string targetCounter = !string.IsNullOrEmpty(counter)
                    ? counter
                    : GetNextFreeCircuitCounter(p).ToString(System.Globalization.CultureInfo.InvariantCulture);
                while (EplanInspector.FindPageExact(p, "", targetCounter, "", "") != null)
                {
                    int cNum;
                    targetCounter = int.TryParse(targetCounter, out cNum)
                        ? (cNum + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : targetCounter + "_SLD";
                }
                var ppl = new PagePropertyList();
                ppl.PAGE_COUNTER.Set(targetCounter);
                pg = new Page(p, DocumentTypeManager.DocumentType.CircuitSingleLine, ppl);
                created = true;
            }
            pg.Properties.PAGE_NOMINATIOMN.Set(title);
            if (!string.IsNullOrEmpty(plotFrame))
                pg.Properties.PAGE_FORMPLOT.Set(Path.GetFileNameWithoutExtension(plotFrame));
            pg.GridSize = 4.0;

            SymbolLibrary sldLib = new SymbolLibrary(p, "IEC_single_symbol");
            if (!sldLib.IsValid) sldLib = new SymbolLibrary(p, "IEC_symbol");
            Symbol mainSym = sldLib.IsValid ? FindSingleLineBreakerSymbol(sldLib) : null;

            double count = branchList.Count;
            double colSpacing = count <= 4 ? 44.0 : count <= 8 ? 32.0 : 24.0;
            double busCenterX = 160.0;
            double totalSpan = Math.Max(64.0, (count - 1) * colSpacing);
            double busStartX = busCenterX - (totalSpan / 2.0) - 16.0;
            double busEndX = busCenterX + (totalSpan / 2.0) + 16.0;
            double busY = 180.0;

            // Header & Supply
            Text hdrTxt = new Text();
            hdrTxt.Create(pg, panelName + " — SINGLE LINE DIAGRAM (" + supplyVoltage + ")", 3.5);
            hdrTxt.Location = new PointD(busStartX, 256.0);

            Text supTxt = new Text();
            supTxt.Create(pg, "INCOMING: " + mainCable + " | " + supplyVoltage, 2.5);
            supTxt.Location = new PointD(busCenterX + 4.0, 244.0);

            // Incoming vertical line -> Main Breaker -> Busbar
            Line incLine = new Line();
            incLine.Create(pg, new PointD(busCenterX, 248.0), new PointD(busCenterX, 232.0));

            int placedDevices = 0;
            if (!mainTag.StartsWith("-")) mainTag = "-" + mainTag;
            if (mainSym != null && mainSym.Variants != null && mainSym.Variants.Length > 0)
            {
                Function mainFn = new Function();
                mainFn.Create(pg, mainSym.Variants[0]);
                mainFn.Location = new PointD(busCenterX, 224.0);
                SetFunctionTag(mainFn, mainTag);
                ApplyFunctionMetadata(mainFn, mainPart, mainPart, mainRating, "", "", panelName + " Main Incomer");
                placedDevices++;
            }
            Text mainLbl = new Text();
            mainLbl.Create(pg, mainTag + " (" + mainRating + ")", 2.8);
            mainLbl.Location = new PointD(busCenterX + 8.0, 224.0);

            Line mainToBus = new Line();
            mainToBus.Create(pg, new PointD(busCenterX, 216.0), new PointD(busCenterX, busY));

            // Panel boundary rectangle
            Rectangle panelBox = new Rectangle();
            panelBox.Create(pg);
            panelBox.SetArea(new PointD(busStartX - 10.0, 120.0), new PointD(busEndX + 10.0, 238.0));

            // Horizontal Main Busbar
            Line busbar = new Line();
            busbar.Create(pg, new PointD(busStartX, busY), new PointD(busEndX, busY));

            Text busTxt = new Text();
            busTxt.Create(pg, "MAIN BUSBAR " + mainRating + " (" + supplyVoltage + ")", 2.5);
            busTxt.Location = new PointD(busStartX, busY + 4.0);

            // Branch feeders
            double firstBranchX = busCenterX - (totalSpan / 2.0);
            for (int i = 0; i < branchList.Count; i++)
            {
                var br = branchList[i];
                double bx = branchList.Count == 1 ? busCenterX : (firstBranchX + i * colSpacing);
                string bTag = br["tag"];
                if (!bTag.StartsWith("-")) bTag = "-" + bTag;
                string bRating = br["rating"];
                string bPart = br["partNr"];
                string bCable = br["cableSpec"];
                string bLoad = br["loadName"];

                Line drop = new Line();
                drop.Create(pg, new PointD(bx, busY), new PointD(bx, 156.0));

                if (mainSym != null && mainSym.Variants != null && mainSym.Variants.Length > 0)
                {
                    Function bFn = new Function();
                    bFn.Create(pg, mainSym.Variants[0]);
                    bFn.Location = new PointD(bx, 148.0);
                    SetFunctionTag(bFn, bTag);
                    ApplyFunctionMetadata(bFn, bPart, bPart, bRating, "", "", bLoad);
                    placedDevices++;
                }

                Line outgoing = new Line();
                outgoing.Create(pg, new PointD(bx, 140.0), new PointD(bx, 96.0));

                Text bTagTxt = new Text();
                bTagTxt.Create(pg, bTag + "\n" + bRating, 2.5);
                bTagTxt.Location = new PointD(bx + 4.0, 148.0);

                Text bLoadTxt = new Text();
                bLoadTxt.Create(pg, bLoad + "\n" + bCable, 2.2);
                bLoadTxt.Location = new PointD(bx - 6.0, 86.0);
            }

            var res = new Dictionary<string, object>
            {
                { "ok", true },
                { "backupDir", backupDir },
                { "created", created },
                { "pageName", pg.Name ?? "" },
                { "focusPageName", pg.Name ?? "" },
                { "panelName", panelName },
                { "mainBreaker", mainTag + " (" + mainRating + ")" },
                { "branchesCount", branchList.Count },
                { "placedDevicesCount", placedDevices }
            };
            EplanSafety.AppendAudit("draw_single_line_diagram", elkPath, res, true);
            return res;
        }

        private static Symbol FindSingleLineBreakerSymbol(SymbolLibrary lib)
        {
            foreach (string name in new[] { "QL3_1", "QL4", "QL3", "Q1", "Q3" })
            {
                try
                {
                    Symbol s = new Symbol(lib, name);
                    if (s.IsValid && s.Variants != null && s.Variants.Length > 0) return s;
                }
                catch { }
            }
            return FindBestSymbol(lib, "-Q1", "Breaker");
        }

        private static void ApplyProjectPropsFromArgs(Project p, Dictionary<string, object> args)
        {
            SetIfProvided(args, "description", val => p.Properties.PROJ_BACKUP_DESCRIPTION.Set(val));
            SetIfProvided(args, "title", val => p.Properties.PROJ_BACKUP_DESCRIPTION.Set(val));
            SetIfProvided(args, "drawingNumber", val => p.Properties.PROJ_DRAWINGNUMBER.Set(val));
            SetIfProvided(args, "commission", val => p.Properties.PROJ_COMMISSION.Set(val));
            SetIfProvided(args, "companyName", val => p.Properties.PROJ_COMPANYNAME.Set(val));
            SetIfProvided(args, "creator", val => p.Properties.PROJ_CREATOR.Set(val));
            SetIfProvided(args, "responsible", val => p.Properties.PROJ_RESPONSIBLEFORPROJECT.Set(val));
            SetIfProvided(args, "customerName", val => p.Properties.PROJ_CUSTOMERNAME1.Set(val));
            SetIfProvided(args, "location", val => p.Properties.PROJ_LOCATION.Set(val));
            SetIfProvided(args, "installationName", val => p.Properties.PROJ_INSTALLATIONNAME.Set(val));
        }

        private static string PickCol(Dictionary<string, string> row, params string[] keys)
        {
            foreach (string k in keys)
            {
                if (row.ContainsKey(k) && !string.IsNullOrWhiteSpace(row[k]))
                    return row[k].Trim();
            }
            foreach (var kv in row)
            {
                foreach (string k in keys)
                {
                    if (kv.Key.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0 && !string.IsNullOrWhiteSpace(kv.Value))
                        return kv.Value.Trim();
                }
            }
            return "";
        }

        private static string InferPrefix(string cat, string desc)
        {
            string s = ((cat ?? "") + " " + (desc ?? "")).ToLowerInvariant();
            if (s.Contains("motor") || s.Contains("محرك") || s.Contains("موتور")) return "-M";
            if (s.Contains("breaker") || s.Contains("mccb") || s.Contains("mcb") || s.Contains("قاطع")) return "-Q";
            if (s.Contains("contactor") || s.Contains("relay") || s.Contains("كونتاكتور")) return "-K";
            if (s.Contains("fuse") || s.Contains("overload") || s.Contains("فيوز") || s.Contains("أوفرلود")) return "-F";
            if (s.Contains("trans") || s.Contains("psu") || s.Contains("محول") || s.Contains("باور")) return "-T";
            if (s.Contains("term") || s.Contains("روزت")) return "-X";
            return "-K";
        }

        private static Symbol FindBestSymbol(SymbolLibrary lib, string tag, string category)
        {
            string up = (tag + " " + category).ToUpperInvariant();
            string[] candidates;
            if (up.Contains("-Q") || up.Contains("BREAKER") || up.Contains("MCCB") || up.Contains("MCB"))
                candidates = new[] { "Q1", "Q3", "Q", "S1", "F1" };
            else if (up.Contains("-K") || up.Contains("CONTACTOR") || up.Contains("RELAY"))
                candidates = new[] { "K", "K1", "C1", "Q1" };
            else if (up.Contains("-F") || up.Contains("FUSE") || up.Contains("OVERLOAD"))
                candidates = new[] { "F1", "F", "Q1" };
            else if (up.Contains("-M") || up.Contains("MOTOR"))
                candidates = new[] { "M3", "M1", "M" };
            else if (up.Contains("-T") || up.Contains("TRANS"))
                candidates = new[] { "T1", "T", "G1" };
            else if (up.Contains("-X") || up.Contains("TERM"))
                candidates = new[] { "X", "X1" };
            else
                candidates = new[] { "Q1", "K", "F1" };

            foreach (string c in candidates)
            {
                try
                {
                    Symbol sym = new Symbol(lib, c);
                    if (sym.IsValid && sym.Variants != null && sym.Variants.Length > 0) return sym;
                }
                catch { }
            }

            if (lib.Symbols != null)
            {
                foreach (Symbol sym in lib.Symbols)
                {
                    if (sym.IsValid && sym.Variants != null && sym.Variants.Length > 0) return sym;
                }
            }
            return null;
        }

        private static int GetNextFreeCircuitCounter(Project p)
        {
            int max = 0;
            foreach (Page pg in p.Pages)
            {
                int n;
                if (int.TryParse(EplanSafety.SafeProp(() => pg.Properties.PAGE_COUNTER), out n) && n > max)
                    max = n;
            }
            return max + 1;
        }

        private static string ResolveTemplatePath(string query)
        {
            if (!string.IsNullOrWhiteSpace(query) && File.Exists(query)) return query;
            string root = @"C:\Users\Public\EPLAN\Data\Templates";
            if (!Directory.Exists(root)) return "";

            if (!string.IsNullOrWhiteSpace(query))
            {
                string match = Directory.EnumerateFiles(root, "*.zw9", SearchOption.AllDirectories)
                    .FirstOrDefault(f => f.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                if (!string.IsNullOrEmpty(match)) return match;
            }

            string preferred = Path.Combine(root, @"Company name\IEC_bas001.zw9");
            if (File.Exists(preferred)) return preferred;
            return Directory.EnumerateFiles(root, "*.zw9", SearchOption.AllDirectories).FirstOrDefault() ?? "";
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return string.IsNullOrWhiteSpace(name) ? "New_EPLAN_Project" : name;
        }

        private static void SetFunctionTag(Function fn, string tag)
        {
            if (fn == null || string.IsNullOrWhiteSpace(tag)) return;
            string clean = tag.Trim();
            try
            {
                string cur = (fn.Name ?? "").Trim();
                if (cur == "=+" || cur.EndsWith("+") || cur.EndsWith("="))
                    fn.Name = cur + (clean.StartsWith("-") ? clean : "-" + clean);
                else if (string.IsNullOrEmpty(cur) || cur == "=")
                    fn.Name = clean;
            }
            catch { }
            try { fn.VisibleName = clean; } catch { }
        }

        private static void ApplyFunctionMetadata(
            Function fn,
            string partNr,
            string typeNotation,
            string techChar,
            string power,
            string coilVoltage,
            string funcText)
        {
            if (!string.IsNullOrEmpty(partNr))
            {
                try
                {
                    bool alreadyExists = fn.ArticleReferences != null &&
                        fn.ArticleReferences.Any(a => string.Equals(a.PartNr, partNr, StringComparison.OrdinalIgnoreCase));
                    if (!alreadyExists && fn.CanHaveArticleData)
                    {
                        fn.AddArticleReference(partNr, "1", 1);
                    }
                }
                catch { }
            }
            TrySetProp(() => fn.Properties.FUNC_TYPENOTATION.Set(typeNotation), typeNotation);
            TrySetProp(() => fn.Properties.FUNC_TECHNICAL_CHARACTERISTIC.Set(techChar), techChar);
            TrySetProp(() => fn.Properties.FUNC_CONTACTORPOWER.Set(power), power);
            TrySetProp(() => fn.Properties.FUNC_COILVOLTAGE.Set(coilVoltage), coilVoltage);
            TrySetProp(() => fn.Properties.FUNC_TEXT.Set(funcText), funcText);
        }

        private static void TrySetProp(Action setter, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            try { setter(); } catch { }
        }

        private static void SetIfProvided(Dictionary<string, object> args, string key, Action<string> setter)
        {
            if (args != null && args.ContainsKey(key) && args[key] != null)
            {
                string val = Convert.ToString(args[key]);
                if (val != null) setter(val);
            }
        }

        private static DocumentTypeManager.DocumentType ParseDocumentType(string raw)
        {
            DocumentTypeManager.DocumentType dt;
            if (Enum.TryParse(raw, true, out dt)) return dt;
            string low = (raw ?? "").ToLowerInvariant();
            if (low.Contains("cover") || low.Contains("title")) return DocumentTypeManager.DocumentType.TitlePage;
            if (low.Contains("single") || low.Contains("sld")) return DocumentTypeManager.DocumentType.CircuitSingleLine;
            if (low.Contains("panel") || low.Contains("layout")) return DocumentTypeManager.DocumentType.PanelLayout;
            if (low.Contains("terminal")) return DocumentTypeManager.DocumentType.TerminalDiagram;
            if (low.Contains("toc") || low.Contains("content")) return DocumentTypeManager.DocumentType.TableOfContents;
            return DocumentTypeManager.DocumentType.Circuit;
        }

        private static WindowMacro.Enums.RepresentationType ParseRepType(string raw)
        {
            WindowMacro.Enums.RepresentationType rt;
            if (Enum.TryParse(raw, true, out rt)) return rt;
            return WindowMacro.Enums.RepresentationType.MultiLine;
        }

        private static string ResolvePlotFrameName(string plotFrame)
        {
            if (File.Exists(plotFrame)) return Path.GetFileNameWithoutExtension(plotFrame);
            return Path.GetFileNameWithoutExtension(plotFrame);
        }

        private static string ResolveMacroPath(string macroQuery)
        {
            if (string.IsNullOrWhiteSpace(macroQuery)) return "";
            if (File.Exists(macroQuery)) return macroQuery;

            string root = @"C:\Users\Public\EPLAN\Data\Macros";
            if (!Directory.Exists(root)) return "";

            string targetName = Path.GetFileName(macroQuery);
            return Directory.EnumerateFiles(root, "*.ema", SearchOption.AllDirectories)
                .FirstOrDefault(f =>
                    string.Equals(Path.GetFileName(f), targetName, StringComparison.OrdinalIgnoreCase) ||
                    f.IndexOf(macroQuery, StringComparison.OrdinalIgnoreCase) >= 0) ?? "";
        }
    }
}
