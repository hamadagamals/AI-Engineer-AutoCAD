using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace AIEngineer.Eplan.Plugin
{
    internal sealed class StagedPlanStep
    {
        public string Tool = "";
        public Dictionary<string, object> Args = new Dictionary<string, object>();
    }

    internal sealed class EplanAgentReply
    {
        public string Text = "";
        public List<string> ExecutedTools = new List<string>();
        public List<StagedPlanStep> StagedSteps = new List<StagedPlanStep>();
        public bool MutatedProject;
        public bool GuardTriggered;
        public string CreatedElkPath = "";
        public string FocusPageName = "";
    }

    /// <summary>
    /// Multi-LLM BYOK tool-calling agent (Gemini / Claude / OpenAI) grounded in live EPLAN DataModel tools.
    /// </summary>
    internal sealed class DirectEplanAgent
    {
        private const int MaxToolIterations = 12;
        private static readonly HttpClient Http = CreateHttpClient();
        private readonly object _historyLock = new object();
        private readonly List<Dictionary<string, string>> _history = new List<Dictionary<string, string>>();

        private static HttpClient CreateHttpClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; } catch { }
            try { ServicePointManager.Expect100Continue = false; } catch { }
            return new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        }

        public void ClearHistory()
        {
            lock (_historyLock) { _history.Clear(); }
        }

        public async Task<EplanAgentReply> SendAsync(
            EplanDirectAiConfig cfg,
            string provider,
            string model,
            string elkPath,
            string userMessage,
            bool isArabic,
            bool confirmBeforeWrite,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> executeTool)
        {
            if (cfg == null) cfg = EplanDirectAiConfig.Load();
            string normProv = (provider ?? cfg.Provider ?? EplanDirectAiConfig.ProviderGemini).Trim().ToLowerInvariant();
            string apiKey = cfg.GetApiKey(normProv);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new InvalidOperationException(isArabic
                    ? "مفتاح API غير مضبوط لـ " + normProv + ". اضغط [API Settings] لإدخاله."
                    : "API key is missing for " + normProv + ". Open [API Settings] to configure it.");
            }

            string useModel = string.IsNullOrWhiteSpace(model) ? cfg.GetModel(normProv) : model.Trim();
            string sysPrompt = BuildSystemPrompt(elkPath, isArabic, confirmBeforeWrite);
            var executedTools = new List<string>();
            var stagedSteps = new List<StagedPlanStep>();
            bool mutated = false;
            string currentElk = elkPath;
            string focusPage = "";

            Func<string, Dictionary<string, object>, Dictionary<string, object>> wrappedExec = (toolName, toolArgs) =>
            {
                if (confirmBeforeWrite && IsMutatingTool(toolName))
                {
                    stagedSteps.Add(new StagedPlanStep
                    {
                        Tool = toolName,
                        Args = toolArgs ?? new Dictionary<string, object>()
                    });
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "stagedForApproval", true },
                        { "tool", toolName },
                        { "message", isArabic
                            ? "تم تجهيز الخطوة في خطة المعاينة بانتظار موافقة المهندس (تمام / Approve)."
                            : "Staged in preview plan awaiting engineer approval." }
                    };
                }
                var toolRes = executeTool(toolName, toolArgs);
                string maybeNewElk = EplanSafety.GetArgString(toolRes, "elkPath", "");
                if (!string.IsNullOrWhiteSpace(maybeNewElk) && EplanSafety.GetArgBool(toolRes, "ok", false))
                {
                    currentElk = maybeNewElk;
                }
                string fp = EplanSafety.GetArgString(toolRes, "focusPageName", "");
                if (string.IsNullOrEmpty(fp)) fp = EplanSafety.GetArgString(toolRes, "pageName", "");
                if (string.IsNullOrEmpty(fp)) fp = EplanSafety.GetArgString(toolRes, "page", "");
                if (!string.IsNullOrEmpty(fp) && EplanSafety.GetArgBool(toolRes, "ok", false))
                {
                    focusPage = fp;
                }
                return toolRes;
            };

            List<Dictionary<string, string>> histCopy;
            lock (_historyLock)
            {
                histCopy = new List<Dictionary<string, string>>(_history);
            }

            string finalText;
            if (normProv == EplanDirectAiConfig.ProviderGemini)
                finalText = await RunGeminiLoopAsync(apiKey, useModel, sysPrompt, histCopy, userMessage, wrappedExec, executedTools, m => { if (m && !confirmBeforeWrite) mutated = true; }).ConfigureAwait(false);
            else if (normProv == EplanDirectAiConfig.ProviderClaude)
                finalText = await RunClaudeLoopAsync(apiKey, useModel, sysPrompt, histCopy, userMessage, wrappedExec, executedTools, m => { if (m && !confirmBeforeWrite) mutated = true; }).ConfigureAwait(false);
            else
                finalText = await RunOpenAILoopAsync(apiKey, useModel, cfg.OpenAIBaseUrl, sysPrompt, histCopy, userMessage, wrappedExec, executedTools, m => { if (m && !confirmBeforeWrite) mutated = true; }).ConfigureAwait(false);

            bool guard = DetectUngroundedClaim(finalText, executedTools);
            if (guard)
            {
                finalText = isArabic
                    ? "[تنبيه أمان] تم منع رد غير موثق لأن النموذج ادّعى تنفيذ تعديل في EPLAN بدون استدعاء أي أداة فعلية."
                    : "[Safety Guard] Blocked an ungrounded response claiming EPLAN changes without executing any real tool.";
            }
            else if (!string.IsNullOrWhiteSpace(finalText))
            {
                lock (_historyLock)
                {
                    _history.Add(new Dictionary<string, string> { { "role", "user" }, { "text", userMessage } });
                    _history.Add(new Dictionary<string, string> { { "role", "assistant" }, { "text", finalText } });
                    if (_history.Count > 24) _history.RemoveRange(0, _history.Count - 24);
                }
            }

            return new EplanAgentReply
            {
                Text = finalText ?? "",
                ExecutedTools = executedTools,
                StagedSteps = stagedSteps,
                MutatedProject = mutated,
                GuardTriggered = guard,
                CreatedElkPath = !string.Equals(currentElk, elkPath, StringComparison.OrdinalIgnoreCase) ? currentElk : "",
                FocusPageName = focusPage
            };
        }

        internal static bool IsMutatingTool(string name)
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            return n == "update_project_properties" || n == "create_or_update_page" ||
                   n == "insert_window_macro" || n == "assign_device_model" ||
                   n == "draw_annotations" || n == "generate_reports" ||
                   n == "renumber_pages" || n == "renumber_devices" ||
                   n == "apply_placeholder" || n == "place_symbol_and_wire" ||
                   n == "generate_2d_panel_layout" || n == "generate_3d_panel_layout" ||
                   n == "create_project" || n == "import_components_from_excel" ||
                   n == "create_project_from_excel" || n == "draw_single_line_diagram";
        }

        private static bool DetectUngroundedClaim(string text, List<string> tools)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            for (int i = 0; i < tools.Count; i++)
                if (IsMutatingTool(tools[i])) return false;

            string low = text.ToLowerInvariant();
            string[] claims = {
                "تم رسم", "تم إنشاء الصفحة", "تم تعديل خصائص", "تم إدراج الماكرو", "تم تعيين الموديل",
                "تم توليد التقارير", "i created the page", "i inserted the macro", "i updated the project properties"
            };
            for (int i = 0; i < claims.Length; i++)
                if (low.Contains(claims[i])) return true;
            return false;
        }

        private static string BuildSystemPrompt(string elkPath, bool isArabic, bool confirmBeforeWrite)
        {
            return (isArabic
                ? "أنت المساعد الهندسي الخبير داخل EPLAN Electric P8 2022 (AI-Engineer Copilot).\n"
                : "You are the expert electrical engineering copilot inside EPLAN Electric P8 2022 (AI-Engineer).\n")
                + "Active EPLAN project file: " + (string.IsNullOrWhiteSpace(elkPath) ? "(not selected yet)" : elkPath) + "\n"
                + "Preview/Approval gate: " + (confirmBeforeWrite ? "ENABLED (mutating tools stage a preview plan until engineer approves)." : "DIRECT APPLY (with automatic backup).") + "\n"
                + "Rules:\n"
                + "1. ALWAYS inspect real EPLAN project data with tools before answering about pages, devices, BOM, auxiliary contacts, or wiring.\n"
                + "2. If the user explicitly asks to create a NEW project ('مشروع جديد' / 'create new project'), call create_project (do not just edit the old open project unless asked).\n"
                + "3. Never invent device tags, part numbers, page names, or engineering values. Use deterministic calculation tools (calculate_feeder_sizing, calculate_short_circuit_and_load_balance) for all engineering math.\n"
                + "4. When a mutating tool returns stagedForApproval=true, present the exact staged plan clearly and invite the engineer to click [Approve] or reply 'تمام'.\n"
                + "5. Use list_macros_and_frames or list_symbols to discover real macros, symbols, and plot frames on disk before inserting.\n"
                + "6. Keep answers concise, engineering-accurate, and in the user's language (" + (isArabic ? "Arabic" : "English") + ").";
        }

        private static List<Dictionary<string, object>> GetToolSchemas()
        {
            return new List<Dictionary<string, object>>
            {
                MakeTool("inspect_project", "Read active EPLAN project properties (title, drawing number, customer, creator, company), page counts by type, and device summary.",
                    new Dictionary<string, object>(), new string[0]),
                MakeTool("list_pages", "List pages in the active EPLAN project with pageType, title, plotFrame, gridSize, and function counts.",
                    new Dictionary<string, object>
                    {
                        { "filterType", Prop("string", "Optional page type filter e.g. Circuit, TitlePage, PanelLayout") },
                        { "limit", Prop("integer", "Maximum pages to return (default 100)") }
                    }, new string[0]),
                MakeTool("inspect_page", "Inspect a specific EPLAN page: all placed devices, locations (X,Y), part numbers, technical characteristics, connections count, and text labels.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Exact page name or page counter e.g. '1' or '=A1+S1/1'") }
                    }, new[] { "pageName" }),
                MakeTool("trace_device_and_aux", "Trace a device tag (e.g. -Q1, -K1, -M1) across the entire project: find main function, all auxiliary contacts (NO/NC/coil), pages, coordinates, and whether connections are wired.",
                    new Dictionary<string, object>
                    {
                        { "deviceTag", Prop("string", "Device tag such as -Q1 or -K1") }
                    }, new[] { "deviceTag" }),
                MakeTool("calculate_bom", "Calculate Bill of Materials grouped by PartNr and TypeNotation across the project, plus list main devices missing a PartNr.",
                    new Dictionary<string, object>(), new string[0]),
                MakeTool("audit_project", "Audit the project for engineering issues: missing part numbers, unconnected schematic symbols, missing page titles or plot frames, unnamed devices.",
                    new Dictionary<string, object>
                    {
                        { "runEplanCheck", Prop("boolean", "Also invoke EPLAN Check.VerifyProject") }
                    }, new string[0]),
                MakeTool("list_macros_and_frames", "List available .ema/.emp macros, .fn1 plot frames, and .zw9 templates installed in EPLAN Data folders.",
                    new Dictionary<string, object>
                    {
                        { "filter", Prop("string", "Optional keyword filter e.g. ABB, Siemens, FN1, Motor") },
                        { "limit", Prop("integer", "Max items per category (default 40)") }
                    }, new string[0]),
                MakeTool("update_project_properties", "Update EPLAN project properties (Title/Cover/Title-Block fields). Automatically backs up project first.",
                    new Dictionary<string, object>
                    {
                        { "title", Prop("string", "Project title (PROJ_NAME)") },
                        { "drawingNumber", Prop("string", "Drawing number (PROJ_DRAWINGNUMBER)") },
                        { "commission", Prop("string", "Commission / Project reference") },
                        { "companyName", Prop("string", "Company name") },
                        { "creator", Prop("string", "Creator / Engineer name") },
                        { "responsible", Prop("string", "Responsible engineer") },
                        { "customerName", Prop("string", "Customer name") },
                        { "location", Prop("string", "Project location") },
                        { "installationName", Prop("string", "Installation name") }
                    }, new string[0]),
                MakeTool("create_or_update_page", "Create a new EPLAN page or update an existing page's title, PlotFrame, gridSize, or scale. Backs up project first.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Full page name e.g. '=A1+S1/10' or '10'") },
                        { "counter", Prop("string", "Page number counter e.g. '10'") },
                        { "plant", Prop("string", "Optional plant designation e.g. 'A1'") },
                        { "location", Prop("string", "Optional location designation e.g. 'S1'") },
                        { "pageType", Prop("string", "Circuit, CircuitSingleLine, TitlePage, PanelLayout, TerminalDiagram, TableOfContents") },
                        { "title", Prop("string", "Page description/title (PAGE_NOMINATIOMN)") },
                        { "plotFrame", Prop("string", "Plot frame name e.g. FN1_001") },
                        { "gridSize", Prop("number", "Grid spacing in mm e.g. 4.0") },
                        { "scale", Prop("string", "Page scale e.g. '1:1'") }
                    }, new string[0]),
                MakeTool("insert_window_macro", "Insert a real .ema WindowMacro onto a page at coordinates (x,y) and optionally set main deviceTag, partNr, and technical text.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Target page name or counter") },
                        { "macroPath", Prop("string", "Macro file path or partial name from list_macros_and_frames") },
                        { "variant", Prop("integer", "Macro variant index (default 0)") },
                        { "x", Prop("number", "X coordinate in mm (default 80)") },
                        { "y", Prop("number", "Y coordinate in mm (default 180)") },
                        { "deviceTag", Prop("string", "Optional override for main device tag e.g. -K1") },
                        { "partNr", Prop("string", "Optional Part Number / model e.g. LC1D18") },
                        { "typeNotation", Prop("string", "Optional Type notation") },
                        { "techChar", Prop("string", "Optional technical characteristic e.g. '15 kW 400V AC-3'") },
                        { "funcText", Prop("string", "Optional function description text") }
                    }, new[] { "pageName", "macroPath" }),
                MakeTool("assign_device_model", "Assign or update Part Number / Model, TypeNotation, TechChar, Power, CoilVoltage, or rename an existing device tag.",
                    new Dictionary<string, object>
                    {
                        { "deviceTag", Prop("string", "Existing device tag e.g. -Q1 or -K1") },
                        { "pageName", Prop("string", "Optional page scope") },
                        { "newDeviceTag", Prop("string", "Optional new device tag") },
                        { "partNr", Prop("string", "Part number / model e.g. NSX100F or LC1D18") },
                        { "typeNotation", Prop("string", "Type notation") },
                        { "techChar", Prop("string", "Technical characteristic") },
                        { "power", Prop("string", "Power rating e.g. 15 kW") },
                        { "coilVoltage", Prop("string", "Coil voltage e.g. 24V DC or 230V AC") },
                        { "funcText", Prop("string", "Function text") }
                    }, new[] { "deviceTag" }),
                MakeTool("draw_annotations", "Draw an organized table/notes box with title and rows (Rectangle, Lines, Texts) on an EPLAN page.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Target page name or counter") },
                        { "title", Prop("string", "Header title for the box/table") },
                        { "rows", PropArray("string", "Lines/rows to display inside the table") },
                        { "x", Prop("number", "Top-left X in mm (default 20)") },
                        { "y", Prop("number", "Top-left Y in mm (default 250)") },
                        { "width", Prop("number", "Width in mm (default 140)") }
                    }, new[] { "pageName", "title" }),
                MakeTool("generate_reports", "Run EPLAN Reports.GenerateProject to refresh project reports (BOM, TOC, Terminal diagrams, etc.).",
                    new Dictionary<string, object>(), new string[0]),
                MakeTool("list_symbols", "List available schematic symbols in the project's symbol libraries (e.g. IEC_symbol) matching a keyword.",
                    new Dictionary<string, object>
                    {
                        { "libraryName", Prop("string", "Optional library name e.g. IEC_symbol") },
                        { "filter", Prop("string", "Keyword filter e.g. Q, K, M, contactor") },
                        { "limit", Prop("integer", "Max symbols to return") }
                    }, new string[0]),
                MakeTool("inspect_placeholders", "Inspect PlaceHolder objects on a page, their variables and available record sets.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Page name or counter") }
                    }, new[] { "pageName" }),
                MakeTool("renumber_pages", "Renumber pages cleanly across the project or by page type.",
                    new Dictionary<string, object>
                    {
                        { "startNumber", Prop("integer", "Starting page number (default 1)") },
                        { "step", Prop("integer", "Increment step (default 1)") },
                        { "fillGaps", Prop("boolean", "Fill gaps in numbering (default true)") },
                        { "filterType", Prop("string", "Optional pageType filter") }
                    }, new string[0]),
                MakeTool("renumber_devices", "Renumber device tags across the project cleanly.",
                    new Dictionary<string, object>
                    {
                        { "startNumber", Prop("integer", "Starting number (default 1)") },
                        { "step", Prop("integer", "Increment step (default 1)") },
                        { "digits", Prop("integer", "Number of digits (default 1)") },
                        { "format", Prop("string", "Optional format scheme") }
                    }, new string[0]),
                MakeTool("apply_placeholder", "Apply or create a PlaceHolder value record on a page to update circuit parameters.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Target page name or counter") },
                        { "placeHolderName", Prop("string", "Optional PlaceHolder name") },
                        { "recordName", Prop("string", "Record name to apply or create") },
                        { "values", new Dictionary<string, object> { { "type", "object" }, { "description", "Optional variable->value pairs" } } }
                    }, new[] { "pageName", "recordName" }),
                MakeTool("place_symbol_and_wire", "Place an individual schematic symbol from a SymbolLibrary onto a page at (x,y) and optionally interconnect it to an existing device.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Target page name or counter") },
                        { "libraryName", Prop("string", "Symbol library name e.g. IEC_symbol") },
                        { "symbolName", Prop("string", "Exact symbol name from list_symbols") },
                        { "variant", Prop("integer", "Variant index (default 0)") },
                        { "x", Prop("number", "X coordinate in mm") },
                        { "y", Prop("number", "Y coordinate in mm") },
                        { "deviceTag", Prop("string", "Device tag e.g. -Q2") },
                        { "partNr", Prop("string", "Optional PartNr") },
                        { "techChar", Prop("string", "Optional technical characteristic") },
                        { "funcText", Prop("string", "Optional description text") },
                        { "connectToDeviceTag", Prop("string", "Optional existing device tag on the same page to interconnect") }
                    }, new[] { "pageName", "symbolName" }),
                MakeTool("calculate_feeder_sizing", "Deterministic IEC 60364 / SBC 401 calculation for design current, breaker rating, copper XLPE cable size, PE conductor, voltage drop, and overload range.",
                    new Dictionary<string, object>
                    {
                        { "powerKw", Prop("number", "Load power in kW") },
                        { "currentA", Prop("number", "Optional direct current in A") },
                        { "phases", Prop("integer", "3 or 1 (default 3)") },
                        { "voltageV", Prop("number", "Line voltage (400 or 230)") },
                        { "powerFactor", Prop("number", "Power factor (default 0.85)") },
                        { "lengthM", Prop("number", "Cable run length in meters") },
                        { "maxVoltageDropPct", Prop("number", "Max allowed voltage drop % (default 3.0)") },
                        { "ambientTempC", Prop("number", "Ambient temperature C (default 40)") },
                        { "groupingCount", Prop("integer", "Grouped circuits count (default 1)") },
                        { "loadType", Prop("string", "motor or feeder") }
                    }, new string[0]),
                MakeTool("calculate_short_circuit_and_load_balance", "Deterministic 3-phase short-circuit Ik3 (kA) and L1/L2/L3 phase load balance analysis across the project.",
                    new Dictionary<string, object>
                    {
                        { "transformerKva", Prop("number", "Upstream transformer kVA (default 1000)") },
                        { "ukPct", Prop("number", "Transformer impedance % (default 6.0)") },
                        { "voltageV", Prop("number", "System voltage V (default 400)") },
                        { "cableSizeMm2", Prop("number", "Main feeder size mm2 (default 50)") },
                        { "cableLengthM", Prop("number", "Main feeder length m (default 20)") }
                    }, new string[0]),
                MakeTool("export_bom_csv", "Export structured UTF-8-BOM CSV files for Bill of Materials and Page Schedule ready for Microsoft Excel.",
                    new Dictionary<string, object>
                    {
                        { "outputDir", Prop("string", "Optional destination folder (defaults to Desktop/AI_Engineer_EPLAN_Exports)") }
                    }, new string[0]),
                MakeTool("read_specs_file", "Read a project specification or load schedule file (.xlsx, .csv, .txt, .json) for review and application.",
                    new Dictionary<string, object>
                    {
                        { "filePath", Prop("string", "Absolute path to the spec file") }
                    }, new[] { "filePath" }),
                MakeTool("generate_2d_panel_layout", "Generate an organized 2D Panel Mounting Layout page (Enclosure, Bottom MCCB + RYB Colored Copper Busbar Distribution + Direct Busbar-Mounted or DIN L/R Split Branches, and Equipment BOM Schedule).",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Target PanelLayout page name (default PANEL-01)") },
                        { "counter", Prop("string", "Optional numeric page counter") },
                        { "title", Prop("string", "Page title") },
                        { "plotFrame", Prop("string", "Plot frame name e.g. FN1_001") },
                        { "layoutStyle", Prop("string", "auto (default), bottom_incomer_split (Bottom MCCB + Cu Busbars + L/R branches + Bottom Cables), or din_rows") },
                        { "mountingMode", Prop("string", "busbar (default: direct busbar-mounted / no Omega DIN rail) or din (Omega DIN rail mounting)") },
                        { "busbarColors", Prop("string", "RYB (default: Red L1, Yellow L2, Blue L3, Cyan N, Green PE) or MONO") },
                        { "autoAssignParts", Prop("boolean", "Auto-assign matching Schneider Electric models/PartNrs when missing (default true)") },
                        { "enclosureWidthMm", Prop("number", "Optional enclosure width in mm (auto-sized if omitted)") },
                        { "enclosureHeightMm", Prop("number", "Optional enclosure height in mm (auto-sized if omitted)") },
                        { "sparePct", Prop("number", "Target spare rail % (default 20)") }
                    }, new string[0]),
                MakeTool("generate_3d_panel_layout", "Generate a true-scale 3D Isometric Panel View page (/901) inside EPLAN with real WxHxD millimeter extrusion (600x800x250mm enclosure, NSX100F 105x161x86mm, iC60N 85x54x73mm, Z-staggered RYB copper busbars) plus an interactive 360-degree HTML5 3D viewer.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Target PanelLayout 3D page name (default PANEL-3D)") },
                        { "counter", Prop("string", "Numeric page counter (default 901)") },
                        { "title", Prop("string", "Page title") },
                        { "plotFrame", Prop("string", "Plot frame name e.g. FN1_001") },
                        { "enclosureWidthMm", Prop("number", "Optional enclosure width in mm (auto-sized if omitted)") },
                        { "enclosureHeightMm", Prop("number", "Optional enclosure height in mm (auto-sized if omitted)") },
                        { "enclosureDepthMm", Prop("number", "Enclosure depth in mm (default 250)") },
                        { "openViewer", Prop("boolean", "Open interactive 360-degree 3D HTML viewer in browser (default true)") }
                    }, new string[0]),
                MakeTool("create_project", "Create a brand new EPLAN Electric P8 project (.elk) from an IEC template, set project properties, and create Cover page.",
                    new Dictionary<string, object>
                    {
                        { "projectName", Prop("string", "New project name without .elk") },
                        { "projectFolder", Prop("string", "Optional destination folder (defaults to Documents/EPLAN_Projects)") },
                        { "templatePath", Prop("string", "Optional .zw9 template path or keyword e.g. IEC_bas003") },
                        { "description", Prop("string", "Project description/title") },
                        { "drawingNumber", Prop("string", "Drawing number") },
                        { "customerName", Prop("string", "Customer name") },
                        { "companyName", Prop("string", "Company name") },
                        { "creator", Prop("string", "Engineer name") },
                        { "createCoverPage", Prop("boolean", "Create TitlePage cover sheet (default true)") }
                    }, new[] { "projectName" }),
                MakeTool("import_components_from_excel", "Import components from an Excel (.xlsx) or CSV file into the active EPLAN project: creates Device List items, creates Schematic pages, places IEC symbols with PartNr/Power/Description, and draws a summary table.",
                    new Dictionary<string, object>
                    {
                        { "filePath", Prop("string", "Absolute path to the .xlsx or .csv components file") },
                        { "placeOnSchematics", Prop("boolean", "Also create schematic pages and place symbols (default true)") },
                        { "plotFrame", Prop("string", "Plot frame name e.g. FN1_001") }
                    }, new[] { "filePath" }),
                MakeTool("create_project_from_excel", "Create a brand new EPLAN project (.elk) AND automatically import/place all components from an Excel (.xlsx) or CSV file in one step.",
                    new Dictionary<string, object>
                    {
                        { "projectName", Prop("string", "New project name without .elk") },
                        { "filePath", Prop("string", "Absolute path to the .xlsx or .csv components file") },
                        { "projectFolder", Prop("string", "Optional destination folder") },
                        { "description", Prop("string", "Project description") },
                        { "customerName", Prop("string", "Customer name") },
                        { "creator", Prop("string", "Engineer name") },
                        { "placeOnSchematics", Prop("boolean", "Place symbols on schematic pages (default true)") }
                    }, new[] { "projectName", "filePath" }),
                MakeTool("draw_single_line_diagram", "Draw a complete distribution panel Single Line Diagram (SLD) on a CircuitSingleLine page with Main Incomer Breaker, Main Busbar, Panel Enclosure, and Branch Feeders/Breakers with ratings, cables, and load labels.",
                    new Dictionary<string, object>
                    {
                        { "pageName", Prop("string", "Optional existing SLD page name") },
                        { "counter", Prop("string", "Optional page number counter") },
                        { "panelName", Prop("string", "Distribution panel name e.g. MDB-01") },
                        { "title", Prop("string", "Page title") },
                        { "supplyVoltage", Prop("string", "Supply voltage e.g. '3x400V / 230V 50Hz'") },
                        { "mainBreakerTag", Prop("string", "Main breaker tag (default -Q0)") },
                        { "mainBreakerRating", Prop("string", "Main breaker rating e.g. '40A'") },
                        { "mainBreakerPartNr", Prop("string", "Optional main breaker model/part number") },
                        { "mainCableSpec", Prop("string", "Incoming cable spec e.g. '4x10mm2 Cu'") },
                        { "branchCount", Prop("integer", "Number of branch breakers if branches array is not passed (e.g. 4)") },
                        { "branchRating", Prop("string", "Default branch breaker rating e.g. '16A'") },
                        { "branchPartNr", Prop("string", "Optional default branch breaker model") },
                        { "branchCableSpec", Prop("string", "Default branch cable spec e.g. '3x2.5mm2 Cu'") }
                    }, new string[0])
            };
        }

        private static Dictionary<string, object> Prop(string type, string desc)
        {
            return new Dictionary<string, object> { { "type", type }, { "description", desc } };
        }

        private static Dictionary<string, object> PropArray(string itemType, string desc)
        {
            return new Dictionary<string, object>
            {
                { "type", "array" },
                { "description", desc },
                { "items", new Dictionary<string, object> { { "type", itemType } } }
            };
        }

        private static Dictionary<string, object> MakeTool(
            string name, string desc, Dictionary<string, object> props, string[] required)
        {
            return new Dictionary<string, object>
            {
                { "name", name },
                { "description", desc },
                { "parameters", new Dictionary<string, object>
                    {
                        { "type", "object" },
                        { "properties", props },
                        { "required", required }
                    }
                }
            };
        }

        private async Task<string> RunGeminiLoopAsync(
            string apiKey, string model, string sysPrompt, List<Dictionary<string, string>> history,
            string userMessage, Func<string, Dictionary<string, object>, Dictionary<string, object>> executeTool,
            List<string> executedTools, Action<bool> onMutated)
        {
            var contents = new List<object>();
            foreach (var h in history)
            {
                contents.Add(new Dictionary<string, object>
                {
                    { "role", h["role"] == "assistant" ? "model" : "user" },
                    { "parts", new[] { new Dictionary<string, object> { { "text", h["text"] } } } }
                });
            }
            contents.Add(new Dictionary<string, object>
            {
                { "role", "user" },
                { "parts", new[] { new Dictionary<string, object> { { "text", userMessage } } } }
            });

            var toolsPayload = new[] { new Dictionary<string, object> { { "functionDeclarations", GetToolSchemas() } } };
            var models = new List<string>();
            string[] cands = { model, "gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-3-flash-preview", "gemini-3.1-flash-lite", "gemini-flash-latest", "gemini-flash-lite-latest" };
            for (int c = 0; c < cands.Length; c++)
            {
                string cm = (cands[c] ?? "").Trim();
                if (string.IsNullOrEmpty(cm)) continue;
                if (string.Equals(cm, "gemini-2.0-flash", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cm, "gemini-3.5-flash", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cm, "gemini-3.5-flash-lite", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cm, "gemini-3.6-flash", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!models.Contains(cm)) models.Add(cm);
            }

            string activeModel = models[0];
            int modelIdx = 0;

            for (int iter = 0; iter < MaxToolIterations; iter++)
            {
                var body = new Dictionary<string, object>
                {
                    { "systemInstruction", new Dictionary<string, object> { { "parts", new[] { new Dictionary<string, object> { { "text", sysPrompt } } } } } },
                    { "contents", contents },
                    { "tools", toolsPayload }
                };

                Dictionary<string, object> respMap = null;
                while (modelIdx < models.Count)
                {
                    activeModel = models[modelIdx];
                    string url = "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(activeModel) + ":generateContent?key=" + Uri.EscapeDataString(apiKey);
                    try
                    {
                        respMap = PostJsonAsync(url, body, null).GetAwaiter().GetResult();
                        break;
                    }
                    catch (InvalidOperationException ex)
                    {
                        if (ex.Message.Contains("HTTP 429") || ex.Message.Contains("HTTP 404"))
                        {
                            modelIdx++;
                            if (modelIdx >= models.Count) throw;
                        }
                        else
                        {
                            throw;
                        }
                    }
                }
                var candidates = respMap["candidates"] as object[];
                if (candidates == null || candidates.Length == 0) return "";
                var c0 = candidates[0] as Dictionary<string, object>;
                var content = c0["content"] as Dictionary<string, object>;
                var parts = content["parts"] as object[];
                contents.Add(content);

                var functionResponses = new List<object>();
                var textParts = new List<string>();

                foreach (object partObj in parts)
                {
                    var part = partObj as Dictionary<string, object>;
                    if (part == null) continue;
                    if (part.ContainsKey("text") && part["text"] != null)
                        textParts.Add(Convert.ToString(part["text"]));

                    if (part.ContainsKey("functionCall"))
                    {
                        var fc = part["functionCall"] as Dictionary<string, object>;
                        string fnName = Convert.ToString(fc["name"]);
                        var fnArgs = fc.ContainsKey("args") && fc["args"] is Dictionary<string, object>
                            ? (Dictionary<string, object>)fc["args"]
                            : new Dictionary<string, object>();

                        var toolResult = executeTool(fnName, fnArgs);
                        executedTools.Add(fnName);
                        if (IsMutatingTool(fnName) && EplanSafety.GetArgBool(toolResult, "ok", false))
                            onMutated(true);

                        functionResponses.Add(new Dictionary<string, object>
                        {
                            { "functionResponse", new Dictionary<string, object>
                                {
                                    { "name", fnName },
                                    { "response", toolResult }
                                }
                            }
                        });
                    }
                }

                if (functionResponses.Count == 0)
                    return string.Join("\n", textParts);

                contents.Add(new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "parts", functionResponses }
                });
            }
            return "Reached maximum tool iterations.";
        }

        private async Task<string> RunClaudeLoopAsync(
            string apiKey, string model, string sysPrompt, List<Dictionary<string, string>> history,
            string userMessage, Func<string, Dictionary<string, object>, Dictionary<string, object>> executeTool,
            List<string> executedTools, Action<bool> onMutated)
        {
            var messages = new List<object>();
            foreach (var h in history)
                messages.Add(new Dictionary<string, object> { { "role", h["role"] }, { "content", h["text"] } });
            messages.Add(new Dictionary<string, object> { { "role", "user" }, { "content", userMessage } });

            var claudeTools = new List<object>();
            foreach (var s in GetToolSchemas())
            {
                claudeTools.Add(new Dictionary<string, object>
                {
                    { "name", s["name"] },
                    { "description", s["description"] },
                    { "input_schema", s["parameters"] }
                });
            }

            var headers = new Dictionary<string, string>
            {
                { "x-api-key", apiKey },
                { "anthropic-version", "2023-06-01" }
            };

            for (int iter = 0; iter < MaxToolIterations; iter++)
            {
                var body = new Dictionary<string, object>
                {
                    { "model", model },
                    { "max_tokens", 2048 },
                    { "system", sysPrompt },
                    { "messages", messages },
                    { "tools", claudeTools }
                };

                var resp = await PostJsonAsync("https://api.anthropic.com/v1/messages", body, headers).ConfigureAwait(false);
                var contentArr = resp["content"] as object[];
                messages.Add(new Dictionary<string, object> { { "role", "assistant" }, { "content", contentArr } });

                var toolResults = new List<object>();
                var texts = new List<string>();
                foreach (object itemObj in contentArr)
                {
                    var item = itemObj as Dictionary<string, object>;
                    if (item == null) continue;
                    string type = Convert.ToString(item["type"]);
                    if (type == "text") texts.Add(Convert.ToString(item["text"]));
                    else if (type == "tool_use")
                    {
                        string id = Convert.ToString(item["id"]);
                        string fnName = Convert.ToString(item["name"]);
                        var fnArgs = item.ContainsKey("input") && item["input"] is Dictionary<string, object>
                            ? (Dictionary<string, object>)item["input"]
                            : new Dictionary<string, object>();

                        var res = executeTool(fnName, fnArgs);
                        executedTools.Add(fnName);
                        if (IsMutatingTool(fnName) && EplanSafety.GetArgBool(res, "ok", false))
                            onMutated(true);

                        toolResults.Add(new Dictionary<string, object>
                        {
                            { "type", "tool_result" },
                            { "tool_use_id", id },
                            { "content", SimpleJson.Serialize(res) }
                        });
                    }
                }

                if (toolResults.Count == 0) return string.Join("\n", texts);
                messages.Add(new Dictionary<string, object> { { "role", "user" }, { "content", toolResults } });
            }
            return "Reached maximum tool iterations.";
        }

        private async Task<string> RunOpenAILoopAsync(
            string apiKey, string model, string baseUrl, string sysPrompt, List<Dictionary<string, string>> history,
            string userMessage, Func<string, Dictionary<string, object>, Dictionary<string, object>> executeTool,
            List<string> executedTools, Action<bool> onMutated)
        {
            var messages = new List<object>
            {
                new Dictionary<string, object> { { "role", "system" }, { "content", sysPrompt } }
            };
            foreach (var h in history)
                messages.Add(new Dictionary<string, object> { { "role", h["role"] }, { "content", h["text"] } });
            messages.Add(new Dictionary<string, object> { { "role", "user" }, { "content", userMessage } });

            var oaTools = new List<object>();
            foreach (var s in GetToolSchemas())
            {
                oaTools.Add(new Dictionary<string, object>
                {
                    { "type", "function" },
                    { "function", s }
                });
            }

            string endpoint = (string.IsNullOrWhiteSpace(baseUrl) ? "https://api.openai.com/v1" : baseUrl.TrimEnd('/')) + "/chat/completions";
            var headers = new Dictionary<string, string> { { "Authorization", "Bearer " + apiKey } };

            for (int iter = 0; iter < MaxToolIterations; iter++)
            {
                var body = new Dictionary<string, object>
                {
                    { "model", model },
                    { "messages", messages },
                    { "tools", oaTools }
                };

                var resp = await PostJsonAsync(endpoint, body, headers).ConfigureAwait(false);
                var choices = resp["choices"] as object[];
                var choice0 = choices[0] as Dictionary<string, object>;
                var msg = choice0["message"] as Dictionary<string, object>;
                messages.Add(msg);

                var toolCalls = msg.ContainsKey("tool_calls") ? msg["tool_calls"] as object[] : null;
                if (toolCalls == null || toolCalls.Length == 0)
                    return msg.ContainsKey("content") && msg["content"] != null ? Convert.ToString(msg["content"]) : "";

                foreach (object tcObj in toolCalls)
                {
                    var tc = tcObj as Dictionary<string, object>;
                    string id = Convert.ToString(tc["id"]);
                    var fn = tc["function"] as Dictionary<string, object>;
                    string fnName = Convert.ToString(fn["name"]);
                    string rawArgs = fn.ContainsKey("arguments") && fn["arguments"] != null ? Convert.ToString(fn["arguments"]) : "{}";
                    var fnArgs = SimpleJson.DeserializeObject(rawArgs) ?? new Dictionary<string, object>();

                    var res = executeTool(fnName, fnArgs);
                    executedTools.Add(fnName);
                    if (IsMutatingTool(fnName) && EplanSafety.GetArgBool(res, "ok", false))
                        onMutated(true);

                    messages.Add(new Dictionary<string, object>
                    {
                        { "role", "tool" },
                        { "tool_call_id", id },
                        { "content", SimpleJson.Serialize(res) }
                    });
                }
            }
            return "Reached maximum tool iterations.";
        }

        private static async Task<Dictionary<string, object>> PostJsonAsync(
            string url, object payload, Dictionary<string, string> extraHeaders)
        {
            string json = SimpleJson.Serialize(payload);
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (extraHeaders != null)
                {
                    foreach (var kv in extraHeaders)
                        req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                }
                using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        throw new InvalidOperationException("LLM API HTTP " + (int)resp.StatusCode + ": " + body);
                    }
                    return SimpleJson.DeserializeObject(body) ?? new Dictionary<string, object>();
                }
            }
        }
    }
}
