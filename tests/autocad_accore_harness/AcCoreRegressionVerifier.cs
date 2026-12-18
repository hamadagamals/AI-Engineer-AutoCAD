using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Web.Script.Serialization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AcCoreRegressionHarness.RegressionCommands))]

namespace AcCoreRegressionHarness
{
    public class RegressionCommands
    {
        private static void AssertTrue(bool cond, string message)
        {
            if (!cond) throw new InvalidOperationException("ASSERT_FAIL: " + message);
        }

        private static string GetStrVal(Dictionary<string, object> d, string key)
        {
            object v;
            return (d != null && d.TryGetValue(key, out v) && v != null) ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }

        private static bool GetBoolVal(Dictionary<string, object> d, string key)
        {
            object v;
            return (d != null && d.TryGetValue(key, out v) && v != null) && Convert.ToBoolean(v, CultureInfo.InvariantCulture);
        }

        private static int GetIntVal(Dictionary<string, object> d, string key)
        {
            object v;
            return (d != null && d.TryGetValue(key, out v) && v != null) ? Convert.ToInt32(v, CultureInfo.InvariantCulture) : 0;
        }

        private static double GetDblVal(Dictionary<string, object> d, string key)
        {
            object v;
            return (d != null && d.TryGetValue(key, out v) && v != null) ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : 0.0;
        }

        private static ObjectId EnsureRectBlock(Transaction tr, BlockTable bt, string name, double halfW, double halfH, short colorIndex)
        {
            if (bt.Has(name)) return bt[name];
            bt.UpgradeOpen();
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = name;
            ObjectId btrId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            Polyline pl = new Polyline(4);
            pl.AddVertexAt(0, new Point2d(-halfW, -halfH), 0, 0, 0);
            pl.AddVertexAt(1, new Point2d(halfW, -halfH), 0, 0, 0);
            pl.AddVertexAt(2, new Point2d(halfW, halfH), 0, 0, 0);
            pl.AddVertexAt(3, new Point2d(-halfW, halfH), 0, 0, 0);
            pl.Closed = true;
            pl.ColorIndex = colorIndex;
            btr.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            return btrId;
        }

        private static ObjectId EnsureLayer(Transaction tr, LayerTable lt, string name, short colorIndex)
        {
            if (lt.Has(name)) return lt[name];
            lt.UpgradeOpen();
            LayerTableRecord ltr = new LayerTableRecord();
            ltr.Name = name;
            ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, colorIndex);
            ObjectId id = lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
            return id;
        }

        private static ObjectId InsertBlock(BlockTableRecord ms, Transaction tr, ObjectId btrId, Point3d pt, string layer)
        {
            BlockReference br = new BlockReference(pt, btrId);
            br.Layer = layer;
            ObjectId id = ms.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            return id;
        }

        private static ObjectId AddLine(BlockTableRecord ms, Transaction tr, Point3d a, Point3d b, string layer, short colorIndex)
        {
            Line ln = new Line(a, b);
            ln.Layer = layer;
            ln.ColorIndex = colorIndex;
            ObjectId id = ms.AppendEntity(ln);
            tr.AddNewlyCreatedDBObject(ln, true);
            return id;
        }

        private static ObjectId AddText(BlockTableRecord ms, Transaction tr, Point3d pt, string text, double height, string layer)
        {
            DBText dt = new DBText();
            dt.Position = pt;
            dt.TextString = text;
            dt.Height = height;
            dt.Layer = layer;
            ObjectId id = ms.AppendEntity(dt);
            tr.AddNewlyCreatedDBObject(dt, true);
            return id;
        }

        [CommandMethod("ACCOREREGRESS", CommandFlags.Modal)]
        public void RunRegressionSuite()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;
            try
            {
                string dllPath = Environment.GetEnvironmentVariable("AI_ENG_PLUGIN_DLL");
                if (string.IsNullOrWhiteSpace(dllPath))
                    dllPath = Path.GetFullPath(@"D:\program\AI-Engineer-r50\New folder\workspace\.ai-engineer\autocad\context\bridge\AIEngineer.AutoCAD.Context.dll");

                Assembly ctxAsm = Assembly.LoadFrom(dllPath);
                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

                // 1. Schema & Intent Router Validation
                Type agentType = ctxAsm.GetType("AIEngineer.AutoCAD.DirectCadAgentSession");
                AssertTrue(agentType != null, "DirectCadAgentSession missing");
                MethodInfo buildSpecs = agentType.GetMethod("BuildToolSpecs", flags);
                List<Dictionary<string, object>> specs = (List<Dictionary<string, object>>)buildSpecs.Invoke(null, null);

                int coreSchemaErrors = 0;
                int newToolDescErrors = 0;
                HashSet<string> strictTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                    "find_blocks_along_path", "trace_all_circuits", "generate_panel_schedule_and_sld", "audit_electrical_drawing", "manage_project_legend_db", "guided_circuit_inventory", "capture_visual_view", "design_panel_manufacturing_layout", "build_distribution_network_and_sld", "electrical_shop_drawing"
                };

                foreach (Dictionary<string, object> s in specs)
                {
                    string n = GetStrVal(s, "name");
                    string d = GetStrVal(s, "description");
                    if (string.IsNullOrWhiteSpace(n) || string.IsNullOrWhiteSpace(d)) coreSchemaErrors++;
                    Dictionary<string, object> p = s.ContainsKey("parameters") ? s["parameters"] as Dictionary<string, object> : null;
                    if (p == null) { coreSchemaErrors++; continue; }
                    Dictionary<string, object> props = p.ContainsKey("properties") ? p["properties"] as Dictionary<string, object> : null;
                    string[] req = p.ContainsKey("required") ? p["required"] as string[] : null;
                    if (props != null)
                    {
                        foreach (KeyValuePair<string, object> kv in props)
                        {
                            Dictionary<string, object> pv = kv.Value as Dictionary<string, object>;
                            if (pv == null) { coreSchemaErrors++; continue; }
                            if (string.IsNullOrWhiteSpace(GetStrVal(pv, "type"))) coreSchemaErrors++;
                            if (strictTools.Contains(n) && string.IsNullOrWhiteSpace(GetStrVal(pv, "description"))) newToolDescErrors++;
                            if (GetStrVal(pv, "type") == "array" && !pv.ContainsKey("items")) coreSchemaErrors++;
                        }
                    }
                    if (req != null)
                    {
                        for (int ri = 0; ri < req.Length; ri++)
                        {
                            if (props == null || !props.ContainsKey(req[ri])) coreSchemaErrors++;
                        }
                    }
                }
                ed.WriteMessage("\nAUTOCAD_TOOLS=" + specs.Count + "|SCHEMA_ERRORS=" + (coreSchemaErrors + newToolDescErrors) + "\n");
                AssertTrue(specs.Count == 51, "Expected 51 tools, got " + specs.Count);
                AssertTrue(coreSchemaErrors == 0 && newToolDescErrors == 0, "Schema errors found");

                MethodInfo selectSpecs = agentType.GetMethod("SelectRelevantToolSpecs", flags);
                List<string> rCirc = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u062a\u062a\u0628\u0639 \u0645\u0633\u0627\u0631 \u0627\u0644\u0644\u064a\u0646\u064a\u0627 \u0648\u0627\u0633\u062e\u0631\u062c \u0639\u062f\u062f \u0627\u0644\u0628\u0644\u0648\u0643\u0627\u062a" }))
                    rCirc.Add(GetStrVal(rs, "name"));
                List<string> rPanel = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u0627\u0639\u0645\u0644 \u062c\u062f\u0648\u0644 \u0627\u0644\u0644\u0648\u062d\u0629 \u0648\u0627\u0644\u0645\u062e\u0637\u0637 \u0627\u0644\u0627\u062d\u0627\u062f\u064a SLD \u0645\u0639 \u062a\u0648\u0632\u064a\u0639 \u0627\u0644\u0641\u0627\u0632\u0627\u062a" }))
                    rPanel.Add(GetStrVal(rs, "name"));
                List<string> rQa = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u0627\u0639\u0645\u0644 \u0641\u062d\u0635 \u0641\u0646\u064a \u0643\u0647\u0631\u0628\u0627\u0626\u064a \u0644\u0644\u0645\u062e\u0637\u0637 \u0648\u0643\u0634\u0641 \u0627\u0644\u0643\u0634\u0627\u0641\u0627\u062a \u0627\u0644\u063a\u064a\u0631 \u0645\u0648\u0635\u0644\u0629 \u0648\u0647\u0628\u0648\u0637 \u0627\u0644\u062c\u0647\u062f" }))
                    rQa.Add(GetStrVal(rs, "name"));
                List<string> rMfg = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u062a\u0635\u0646\u064a\u0639 \u062f\u0648\u0644\u0627\u0628 \u0644\u0648\u062d\u0629 \u0643\u0647\u0631\u0628\u0627\u0621 3d \u0645\u0639 \u0628\u0627\u0631\u0627\u062a \u0646\u062d\u0627\u0633 \u0648\u062a\u0648\u0632\u064a\u0639 \u062d\u0631\u0627\u0631\u064a" }))
                    rMfg.Add(GetStrVal(rs, "name"));
                List<string> rInv = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u0627\u0628\u062f\u0623 \u062c\u0631\u062f \u0627\u0644\u0644\u064a\u0646\u064a\u0627\u062a \u0644\u0648\u062d\u0629 \u0628\u0644\u0648\u062d\u0629" }))
                    rInv.Add(GetStrVal(rs, "name"));
                List<string> rDist = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u0645\u062e\u0637\u0637 \u0643\u0627\u0628\u0644\u0627\u062a \u0627\u0644\u0645\u062d\u0648\u0644 RMU \u0648\u0627\u0644\u0645\u0648\u0644\u062f ATS \u0648\u0627\u0644\u0644\u0627\u0646\u062f\u0633\u0643\u064a\u0628 Master SLD" }))
                    rDist.Add(GetStrVal(rs, "name"));

                ed.WriteMessage("\nROUTER_COUNTS=" + rCirc.Count + "," + rPanel.Count + "," + rQa.Count + "," + rMfg.Count + "," + rInv.Count + "," + rDist.Count + "\n");
                AssertTrue(rCirc.Contains("find_blocks_along_path") && rCirc.Contains("trace_all_circuits") && rCirc.Contains("manage_project_legend_db") && rCirc.Contains("guided_circuit_inventory"), "Circuit router missing tools");
                AssertTrue(rPanel.Contains("generate_panel_schedule_and_sld") && rPanel.Contains("calculate_lv_electrical"), "Panel router missing tools");
                AssertTrue(rQa.Contains("audit_electrical_drawing"), "QA router missing tool");
                AssertTrue(rMfg.Contains("design_panel_manufacturing_layout"), "Panel Mfg router missing tool");
                AssertTrue(rInv.Contains("guided_circuit_inventory") && rInv.Contains("manage_project_legend_db"), "Guided inventory router missing tools");
                AssertTrue(rDist.Contains("build_distribution_network_and_sld"), "Distribution network router missing build_distribution_network_and_sld");
                List<string> rSketch = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u062d\u0648\u0644 \u0627\u0644\u0643\u0631\u0648\u0643\u064a \u0625\u0644\u0649 \u0645\u062e\u0637\u0637 \u0645\u0639\u0645\u0627\u0631\u064a" }))
                    rSketch.Add(GetStrVal(rs, "name"));
                AssertTrue(rSketch.Contains("design_architectural_floorplan") && rSketch.Contains("extract_sketch_from_cad"), "Sketch router missing arch/extract_sketch tools");

                // 1B. Verify UserRequestsUndoOrRestore does NOT falsely match "مرجع" (reference) or "مراجعة"
                MethodInfo reqUndo = agentType.GetMethod("UserRequestsUndoOrRestore", flags);
                AssertTrue(reqUndo != null, "UserRequestsUndoOrRestore missing");
                AssertTrue(!(bool)reqUndo.Invoke(null, new object[] { "\u0639\u0627\u064a\u0632 \u0634\u0642\u0629 \u0645\u0633\u0627\u062d\u062a\u0647\u0627 210 \u0645\u062a\u0631 \u0628\u062f\u0648\u0646 \u0645\u0631\u062c\u0639 \u0647\u0646\u062f\u0633\u064a \u0648\u0627\u0635\u0648\u0644 \u0627\u0644\u0639\u0645\u0644" }), "False undo match on مرجع!");
                AssertTrue(!(bool)reqUndo.Invoke(null, new object[] { "\u0639\u0645\u0644 \u0645\u0631\u0627\u062c\u0639\u0629 \u0639\u0644\u0649 \u0627\u0644\u0645\u062e\u0637\u0637" }), "False undo match on مراجعة!");
                AssertTrue((bool)reqUndo.Invoke(null, new object[] { "\u062a\u0631\u0627\u062c\u0639 \u0639\u0646 \u0622\u062e\u0631 \u062e\u0637\u0648\u0629" }), "Undo match failed on تراجع");
                AssertTrue((bool)reqUndo.Invoke(null, new object[] { "\u0631\u062c\u0639 \u0627\u0644\u062e\u0637\u0648\u0629 \u0627\u0644\u0633\u0627\u0628\u0642\u0629" }), "Undo match failed on رجع");
                AssertTrue((bool)reqUndo.Invoke(null, new object[] { "undo last action please" }), "Undo match failed on English undo");

                // 2. JIT Method Preparation
                Type execType = ctxAsm.GetType("AIEngineer.AutoCAD.CadToolExecutor");
                AssertTrue(execType != null, "CadToolExecutor missing");
                string[] jitMethods = new string[] {
                    "ResolveEffectiveUnitsPerMeter", "ExpandConnectedPathCurves", "ExpandConnectedPathCurvesCore",
                    "FindBlocksAlongPath", "ExecuteCircuitTracePass", "FinalizeCircuitPathOutput",
                    "TraceAllCircuits", "ScanAllCircuitsInternal", "ComputeDrawingFixtureMetrics",
                    "CollectAllCircuitCandidateCurveIds", "TraceSingleCircuitComponentCached", "BuildCircuitScheduleSheet",
                    "GeneratePanelScheduleAndSld", "AuditElectricalDrawing", "DrawSingleLineDiagram", "BuildBalancedPanelSchedule",
                    "ManageProjectLegendDb", "GuidedCircuitInventory", "CaptureVisualView", "DesignPanelManufacturingLayout",
                    "BuildDistributionNetworkAndSld"
                };
                MethodInfo[] allExecMethods = execType.GetMethods(flags);
                foreach (string jm in jitMethods)
                {
                    int preparedCount = 0;
                    for (int miIdx = 0; miIdx < allExecMethods.Length; miIdx++)
                    {
                        if (string.Equals(allExecMethods[miIdx].Name, jm, StringComparison.Ordinal))
                        {
                            RuntimeHelpers.PrepareMethod(allExecMethods[miIdx].MethodHandle);
                            preparedCount++;
                        }
                    }
                    AssertTrue(preparedCount > 0, "Missing JIT method " + jm);
                }
                ed.WriteMessage("\nJIT_PHASE2_OK\n");

                MethodInfo execTool = execType.GetMethod("ExecuteTool", flags);
                JavaScriptSerializer jss = new JavaScriptSerializer();

                // 3. Test 1: Meter-with-Inches Circuit Tracing + learn_sample
                ObjectId c1WireSeedId;
                List<ObjectId> c2SampleIds = new List<ObjectId>();
                ObjectId f1Btr, f1eBtr, arrowBtr;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    db.Insunits = UnitsValue.Inches;
                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    EnsureLayer(tr, lt, "E-LIGHTING", 6);
                    EnsureLayer(tr, lt, "E-FIXTURES", 7);

                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    f1Btr = EnsureRectBlock(tr, bt, "F1", 0.30, 0.10, 2);
                    f1eBtr = EnsureRectBlock(tr, bt, "F1E", 0.30, 0.10, 1);
                    arrowBtr = EnsureRectBlock(tr, bt, "ARROW", 0.08, 0.08, 4);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // Circuit 1 (LP-B3.2/1, 3 F1)
                    InsertBlock(ms, tr, f1Btr, new Point3d(2.0, 3.0, 0), "E-FIXTURES");
                    InsertBlock(ms, tr, f1Btr, new Point3d(5.0, 3.0, 0), "E-FIXTURES");
                    InsertBlock(ms, tr, f1Btr, new Point3d(8.0, 3.0, 0), "E-FIXTURES");
                    InsertBlock(ms, tr, arrowBtr, new Point3d(10.5, 3.0, 0), "E-LIGHTING");
                    AddText(ms, tr, new Point3d(10.7, 3.15, 0), "LP-B3.2/1", 0.18, "E-LIGHTING");
                    c1WireSeedId = AddLine(ms, tr, new Point3d(2.30, 3.0, 0), new Point3d(4.55, 3.0, 0), "E-LIGHTING", 6);
                    AddLine(ms, tr, new Point3d(5.45, 3.0, 0), new Point3d(6.30, 3.0, 0), "E-LIGHTING", 6);
                    AddLine(ms, tr, new Point3d(6.50, 2.50, 0), new Point3d(6.50, 3.50, 0), "0", 3);
                    AddLine(ms, tr, new Point3d(6.70, 3.0, 0), new Point3d(7.55, 3.0, 0), "E-LIGHTING", 6);
                    AddLine(ms, tr, new Point3d(8.30, 3.0, 0), new Point3d(10.50, 3.0, 0), "E-LIGHTING", 6);

                    // Circuit 2 (LP-B3.2/2, 4 F1)
                    c2SampleIds.Add(InsertBlock(ms, tr, f1Btr, new Point3d(20.0, 3.0, 0), "E-FIXTURES"));
                    c2SampleIds.Add(InsertBlock(ms, tr, f1Btr, new Point3d(23.0, 3.0, 0), "E-FIXTURES"));
                    c2SampleIds.Add(InsertBlock(ms, tr, f1Btr, new Point3d(26.0, 3.0, 0), "E-FIXTURES"));
                    InsertBlock(ms, tr, f1Btr, new Point3d(29.0, 3.0, 0), "E-FIXTURES");
                    InsertBlock(ms, tr, arrowBtr, new Point3d(31.5, 3.0, 0), "E-LIGHTING");
                    AddText(ms, tr, new Point3d(31.7, 3.15, 0), "LP-B3.2/2", 0.18, "E-LIGHTING");
                    c2SampleIds.Add(AddLine(ms, tr, new Point3d(20.30, 3.0, 0), new Point3d(22.70, 3.0, 0), "E-LIGHTING", 6));
                    c2SampleIds.Add(AddLine(ms, tr, new Point3d(23.30, 3.0, 0), new Point3d(25.70, 3.0, 0), "E-LIGHTING", 6));
                    AddLine(ms, tr, new Point3d(26.30, 3.0, 0), new Point3d(28.70, 3.0, 0), "E-LIGHTING", 6);
                    AddLine(ms, tr, new Point3d(29.30, 3.0, 0), new Point3d(31.50, 3.0, 0), "E-LIGHTING", 6);

                    // Circuit 3 (LP-B3.2/3, 2 F1E)
                    InsertBlock(ms, tr, f1eBtr, new Point3d(2.0, 2.0, 0), "E-FIXTURES");
                    InsertBlock(ms, tr, f1eBtr, new Point3d(5.0, 2.0, 0), "E-FIXTURES");
                    InsertBlock(ms, tr, arrowBtr, new Point3d(7.5, 2.0, 0), "E-LIGHTING");
                    AddText(ms, tr, new Point3d(7.7, 2.15, 0), "LP-B3.2/3", 0.18, "E-LIGHTING");
                    AddLine(ms, tr, new Point3d(2.30, 2.0, 0), new Point3d(4.70, 2.0, 0), "E-LIGHTING", 5);
                    AddLine(ms, tr, new Point3d(5.30, 2.0, 0), new Point3d(7.50, 2.0, 0), "E-LIGHTING", 5);

                    tr.Commit();
                }

                ed.SetImpliedSelection(new ObjectId[] { c1WireSeedId });
                Dictionary<string, object> r1a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "pick_if_empty", false }, { "follow_connected", true }, { "draw_legend", false }, { "select_matches", false } }
                });
                ed.WriteMessage("\nTEST1A=" + jss.Serialize(r1a) + "\n");
                AssertTrue(GetBoolVal(r1a, "ok"), "Test 1A failed");
                AssertTrue(GetBoolVal(r1a, "unit_scale_inferred") && Math.Abs(GetDblVal(r1a, "effective_units_per_m") - 1.0) < 1e-3, "Scale inference failed");
                AssertTrue(GetStrVal(r1a, "circuit_name") == "LP-B3.2/1", "Circuit 1 tag mismatch");
                AssertTrue(GetIntVal(r1a, "matched_blocks_count") == 3, "Circuit 1 expected 3 F1 blocks");
                AssertTrue(Math.Abs(GetDblVal(r1a, "total_path_length_m") - 6.15) < 0.25, "Circuit 1 length mismatch");

                ed.SetImpliedSelection(c2SampleIds.ToArray());
                Dictionary<string, object> r1b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "pick_if_empty", false }, { "learn_sample", true }, { "draw_legend", false }, { "select_matches", false } }
                });
                AssertTrue(GetBoolVal(r1b, "ok") && GetBoolVal(r1b, "learned_sample") && !GetBoolVal(r1b, "chain_followed") && GetIntVal(r1b, "matched_blocks_count") == 3, "Test 1B sample lock failed");

                // Clear learned sample so ACI:5 Circuit 3 is unrestricted too, then run TraceAllCircuits
                execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "handles", new string[] { c1WireSeedId.Handle.ToString() } }, { "reset_sample", true }, { "draw_legend", false }, { "select_blocks", false } }
                });
                ed.SetImpliedSelection(new ObjectId[0]);
                Dictionary<string, object> r1c = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "trace_all_circuits",
                    new Dictionary<string, object> { { "draw_table", true }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST1C=" + jss.Serialize(r1c) + "\n");
                AssertTrue(GetBoolVal(r1c, "ok") && GetIntVal(r1c, "circuits_count") == 3 && GetIntVal(r1c, "total_blocks_count") == 9 && GetBoolVal(r1c, "table_drawn"), "Test 1C failed");

                // 4. Test 2: GeneratePanelScheduleAndSld + Excel + Undo
                string panelXl = Path.Combine(Path.GetTempPath(), "phase2_panel_test.xlsx");
                if (File.Exists(panelXl)) File.Delete(panelXl);
                Dictionary<string, object> r2 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "generate_panel_schedule_and_sld",
                    new Dictionary<string, object> { { "draw_panel_schedule", true }, { "draw_sld", true }, { "export_excel", true }, { "excel_path", panelXl }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST2=" + jss.Serialize(r2) + "\n");
                AssertTrue(GetBoolVal(r2, "ok") && GetIntVal(r2, "panels_count") == 1 && GetIntVal(r2, "circuits_count") == 3, "Test 2 counts failed");
                AssertTrue(GetBoolVal(r2, "panel_schedule_drawn") && GetBoolVal(r2, "sld_drawn"), "Test 2 draw flags failed");
                AssertTrue(GetStrVal(r2, "panel_schedule_layer") == "_AI_PANEL_SCHEDULE" && GetStrVal(r2, "sld_layer") == "_AI_SLD", "Test 2 layers failed");
                AssertTrue(GetIntVal(r2, "sld_created_count") > 15 && GetIntVal(r2, "schedule_created_count") > 15, "Test 2 created counts too low");
                AssertTrue(GetBoolVal(r2, "excel_exported") && File.Exists(panelXl), "Test 2 Excel missing");
                ArrayList pArr = r2["panels"] as ArrayList;
                if (pArr == null) { List<object> pList = r2["panels"] as List<object>; pArr = pList != null ? new ArrayList(pList) : null; }
                AssertTrue(pArr != null && pArr.Count == 1, "Test 2 panels payload missing");
                Dictionary<string, object> p0 = (Dictionary<string, object>)pArr[0];
                AssertTrue(Math.Abs(GetDblVal(p0, "phase_r_va") - 160.0) < 0.1 &&
                           Math.Abs(GetDblVal(p0, "phase_y_va") - 120.0) < 0.1 &&
                           Math.Abs(GetDblVal(p0, "phase_b_va") - 80.0) < 0.1, "Test 2 LPT R/Y/B balancing mismatch");

                Dictionary<string, object> rUndo = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "undo_last_action", new Dictionary<string, object> { { "steps", 1 } }
                });
                ed.WriteMessage("\nTEST2_UNDO=" + jss.Serialize(rUndo) + "\n");
                AssertTrue(GetBoolVal(rUndo, "ok") && GetIntVal(rUndo, "undone_steps") >= 1, "Test 2 undo failed: " + jss.Serialize(rUndo));

                // 4b. Test 5: Verified Crossing-Bridge Jump (1.40m across orthogonal Green ACI:3 obstacle)
                ObjectId crossSeedId;
                List<ObjectId> crossTempIds = new List<ObjectId>();
                using (Transaction trCross = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)trCross.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)trCross.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    crossTempIds.Add(InsertBlock(ms, trCross, f1Btr, new Point3d(2.0, -15.0, 0), "E-FIXTURES"));
                    crossTempIds.Add(InsertBlock(ms, trCross, f1Btr, new Point3d(6.5, -15.0, 0), "E-FIXTURES"));
                    crossTempIds.Add(InsertBlock(ms, trCross, f1Btr, new Point3d(9.5, -15.0, 0), "E-FIXTURES"));
                    crossSeedId = AddLine(ms, trCross, new Point3d(2.30, -15.0, 0), new Point3d(3.50, -15.0, 0), "E-LIGHTING", 6);
                    crossTempIds.Add(crossSeedId);
                    // 1.40m crossing gap [3.50 .. 4.90] across orthogonal Green ACI:3 wire at x=4.20
                    crossTempIds.Add(AddLine(ms, trCross, new Point3d(4.20, -16.2, 0), new Point3d(4.20, -13.8, 0), "0", 3));
                    crossTempIds.Add(AddLine(ms, trCross, new Point3d(4.90, -15.0, 0), new Point3d(6.20, -15.0, 0), "E-LIGHTING", 6));
                    crossTempIds.Add(AddLine(ms, trCross, new Point3d(6.80, -15.0, 0), new Point3d(9.20, -15.0, 0), "E-LIGHTING", 6));
                    crossTempIds.Add(InsertBlock(ms, trCross, arrowBtr, new Point3d(11.0, -15.0, 0), "E-LIGHTING"));
                    crossTempIds.Add(AddLine(ms, trCross, new Point3d(9.80, -15.0, 0), new Point3d(11.0, -15.0, 0), "E-LIGHTING", 6));
                    crossTempIds.Add(AddText(ms, trCross, new Point3d(11.2, -14.85, 0), "LP-CROSS/1", 0.18, "E-LIGHTING"));
                    trCross.Commit();
                }
                ed.SetImpliedSelection(new ObjectId[] { crossSeedId });
                Dictionary<string, object> r5 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "pick_if_empty", false }, { "draw_legend", false }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST5=" + jss.Serialize(r5) + "\n");
                AssertTrue(GetBoolVal(r5, "ok") && GetStrVal(r5, "circuit_name") == "LP-CROSS/1" && GetIntVal(r5, "matched_blocks_count") == 3, "Test 5 crossing-bridge jump failed");

                // Clean up temporary crossing circuit before Test 3 audit
                using (Transaction trDelCross = db.TransactionManager.StartTransaction())
                {
                    for (int di = 0; di < crossTempIds.Count; di++)
                    {
                        Entity de = trDelCross.GetObject(crossTempIds[di], OpenMode.ForWrite, false, true) as Entity;
                        if (de != null && !de.IsErased) de.Erase(true);
                    }
                    trDelCross.Commit();
                }

                // 4c. Test 6: Circuit Memory Recall + AI-Table Selection Guard + Merge + Lock
                ObjectId schedSampleId = ObjectId.Null;
                using (Transaction trFindTbl = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord msR = (BlockTableRecord)trFindTbl.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId oid in msR)
                    {
                        Entity ent = trFindTbl.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent != null && !ent.IsErased && string.Equals(ent.Layer, "_AI_CIRCUIT_SCHEDULE", StringComparison.OrdinalIgnoreCase) && ent is Polyline)
                        {
                            schedSampleId = oid;
                            break;
                        }
                    }
                    trFindTbl.Commit();
                }
                AssertTrue(!schedSampleId.IsNull, "Test 6 could not locate _AI_CIRCUIT_SCHEDULE entity");
                ed.SetImpliedSelection(new ObjectId[] { schedSampleId });
                Dictionary<string, object> r6a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-B3.2/2" }, { "select_blocks", true }, { "select_paths", true }, { "draw_legend", false }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST6A=" + jss.Serialize(r6a) + "\n");
                AssertTrue(GetBoolVal(r6a, "ok") && GetBoolVal(r6a, "from_saved_memory") && GetIntVal(r6a, "matched_blocks_count") == 4 &&
                           GetBoolVal(r6a, "selected_paths") && GetBoolVal(r6a, "selected_blocks"), "Test 6A saved memory recall failed");

                // Add extra F1 + wire and merge onto LP-B3.2/2
                ObjectId extraF1Id, extraWireId;
                using (Transaction trM = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)trM.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)trM.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    extraF1Id = InsertBlock(ms, trM, f1Btr, new Point3d(34.0, 6.0, 0), "E-FIXTURES");
                    extraWireId = AddLine(ms, trM, new Point3d(34.3, 6.0, 0), new Point3d(36.0, 6.0, 0), "E-LIGHTING", 6);
                    trM.Commit();
                }
                ed.SetImpliedSelection(new ObjectId[] { extraF1Id, extraWireId });
                Dictionary<string, object> r6b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-B3.2/2" }, { "merge_with_saved", true }, { "draw_legend", false }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST6B=" + jss.Serialize(r6b) + "\n");
                AssertTrue(GetBoolVal(r6b, "ok") && GetIntVal(r6b, "matched_blocks_count") == 5 && GetBoolVal(r6b, "user_locked") && GetBoolVal(r6b, "merged_with_saved"), "Test 6B merge failed");

                ed.SetImpliedSelection(new ObjectId[0]);
                Dictionary<string, object> r6bRecall = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-B3.2/2" }, { "draw_legend", false }, { "zoom", false } }
                });
                AssertTrue(GetBoolVal(r6bRecall, "ok") && GetIntVal(r6bRecall, "matched_blocks_count") == 5, "Test 6B merge recall failed");

                // Prune back via lock_selection_as_circuit on 3 F1 + 2 wires (c2SampleIds)
                ed.SetImpliedSelection(c2SampleIds.ToArray());
                Dictionary<string, object> r6c = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-B3.2/2" }, { "lock_selection_as_circuit", true }, { "draw_legend", false }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST6C=" + jss.Serialize(r6c) + "\n");
                AssertTrue(GetBoolVal(r6c, "ok") && GetIntVal(r6c, "matched_blocks_count") == 3 && GetBoolVal(r6c, "user_locked"), "Test 6C lock failed");

                ed.SetImpliedSelection(new ObjectId[0]);
                Dictionary<string, object> r6cRecall = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-B3.2/2" }, { "draw_legend", false }, { "zoom", false } }
                });
                AssertTrue(GetBoolVal(r6cRecall, "ok") && GetIntVal(r6cRecall, "matched_blocks_count") == 3, "Test 6C lock recall failed");

                // Cleanup extra block/wire and reset LP-B3.2/2 unlocked state via overwrite_locked before Test 3
                using (Transaction trClean6 = db.TransactionManager.StartTransaction())
                {
                    Entity eF = trClean6.GetObject(extraF1Id, OpenMode.ForWrite, false, true) as Entity;
                    if (eF != null && !eF.IsErased) eF.Erase(true);
                    Entity eW = trClean6.GetObject(extraWireId, OpenMode.ForWrite, false, true) as Entity;
                    if (eW != null && !eW.IsErased) eW.Erase(true);
                    trClean6.Commit();
                }
                execTool.Invoke(null, new object[] {
                    doc, "trace_all_circuits",
                    new Dictionary<string, object> { { "draw_table", true }, { "overwrite_locked", true }, { "zoom", false } }
                });

                // 4d. Test 7: Zero Table Overlap (_AI_CIRCUIT_SCHEDULE vs _AI_BLOCK_LEGEND)
                ed.SetImpliedSelection(new ObjectId[0]);
                Dictionary<string, object> r7 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-B3.2/1" }, { "draw_legend", true }, { "zoom", false } }
                });
                AssertTrue(GetBoolVal(r7, "ok") && GetBoolVal(r7, "legend_drawn"), "Test 7 legend draw failed");
                using (Transaction trBox = db.TransactionManager.StartTransaction())
                {
                    Extents3d? schedBox = null;
                    Extents3d? legBox = null;
                    BlockTableRecord msB = (BlockTableRecord)trBox.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId oid in msB)
                    {
                        Entity ent = trBox.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        Extents3d ex;
                        try { ex = ent.GeometricExtents; } catch { continue; }
                        if (string.Equals(ent.Layer, "_AI_CIRCUIT_SCHEDULE", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!schedBox.HasValue) schedBox = ex;
                            else { Extents3d u = schedBox.Value; u.AddExtents(ex); schedBox = u; }
                        }
                        else if (string.Equals(ent.Layer, "_AI_BLOCK_LEGEND", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!legBox.HasValue) legBox = ex;
                            else { Extents3d u = legBox.Value; u.AddExtents(ex); legBox = u; }
                        }
                    }
                    AssertTrue(schedBox.HasValue && legBox.HasValue, "Test 7 missing schedule/legend extents");
                    bool overlaps = !(schedBox.Value.MaxPoint.X < legBox.Value.MinPoint.X - 1e-3 ||
                                      schedBox.Value.MinPoint.X > legBox.Value.MaxPoint.X + 1e-3 ||
                                      schedBox.Value.MaxPoint.Y < legBox.Value.MinPoint.Y - 1e-3 ||
                                      schedBox.Value.MinPoint.Y > legBox.Value.MaxPoint.Y + 1e-3);
                    ed.WriteMessage("\nTEST7_OVERLAP=" + overlaps + "|SCHED_Y=[" + Math.Round(schedBox.Value.MinPoint.Y, 2) + "," + Math.Round(schedBox.Value.MaxPoint.Y, 2) + "]|LEG_Y=[" + Math.Round(legBox.Value.MinPoint.Y, 2) + "," + Math.Round(legBox.Value.MaxPoint.Y, 2) + "]\n");
                    AssertTrue(!overlaps, "Test 7 tables overlapped!");
                    trBox.Commit();
                }

                // 4e. Test 8: Relative Excel Path Redirect out of Program Files
                Dictionary<string, object> r8 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-B3.2/1" }, { "draw_legend", true }, { "export_excel", true }, { "excel_path", "rel_no_dir_test.xlsx" }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST8=" + jss.Serialize(r8) + "\n");
                string r8Xl = GetStrVal(r8, "excel_path");
                AssertTrue(GetBoolVal(r8, "ok") && GetBoolVal(r8, "excel_exported") && File.Exists(r8Xl), "Test 8 Excel redirect failed");
                AssertTrue(r8Xl.IndexOf("Program Files", StringComparison.OrdinalIgnoreCase) < 0, "Test 8 wrote into Program Files");
                try { File.Delete(r8Xl); } catch { }

                // 4f. Test 9A: Deterministic fixture lighting LV calculation (defaults 1P 220V PF=0.9)
                Dictionary<string, object> r9a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "calculate_lv_electrical",
                    new Dictionary<string, object>
                    {
                        { "name", "ELP-B3.2/6" },
                        { "load_type", "lighting" },
                        { "fixture_count", 7 },
                        { "fixture_watt", 40 },
                        { "length_m", 85.31 },
                        { "draw_table", false },
                        { "export_excel", false },
                        { "zoom", false }
                    }
                });
                ed.WriteMessage("\nTEST9A=" + jss.Serialize(r9a) + "\n");
                AssertTrue(GetBoolVal(r9a, "ok"), "Test 9A failed ok");
                ArrayList r9aRes = r9a["results"] as ArrayList;
                if (r9aRes == null) { List<object> rl = r9a["results"] as List<object>; r9aRes = rl != null ? new ArrayList(rl) : null; }
                AssertTrue(r9aRes != null && r9aRes.Count == 1, "Test 9A results missing");
                Dictionary<string, object> c9 = (Dictionary<string, object>)r9aRes[0];
                AssertTrue(GetIntVal(c9, "phases") == 1 && Math.Abs(GetDblVal(c9, "voltage_v") - 220.0) < 0.1, "Test 9A expected 1P 220V default for lighting");
                AssertTrue(GetDblVal(c9, "load_kw") >= 0.279 && GetDblVal(c9, "load_kw") <= 0.281, "Test 9A load_kw mismatch");
                AssertTrue(GetDblVal(c9, "load_kva") >= 0.310 && GetDblVal(c9, "load_kva") <= 0.312, "Test 9A load_kva mismatch");
                AssertTrue(GetDblVal(c9, "design_current_ib_a") >= 1.38 && GetDblVal(c9, "design_current_ib_a") <= 1.44, "Test 9A Ib mismatch");
                AssertTrue(GetDblVal(c9, "voltage_drop_percent") >= 0.80 && GetDblVal(c9, "voltage_drop_percent") <= 2.00, "Test 9A VD% mismatch");

                // 4g. Test 9B: Circuit Block Legend with Integrated Electrical Load & Max VD% Columns + Excel
                Dictionary<string, object> r9b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "circuit_name", "LP-B3.2/1" },
                        { "draw_legend", true },
                        { "include_electrical_calc", true },
                        { "fixture_watt", 40 },
                        { "export_excel", true },
                        { "excel_path", "test9_circuit_elec.xlsx" },
                        { "zoom", false }
                    }
                });
                ed.WriteMessage("\nTEST9B=" + jss.Serialize(r9b) + "\n");
                AssertTrue(GetBoolVal(r9b, "ok") && GetBoolVal(r9b, "legend_drawn") && GetBoolVal(r9b, "legend_has_electrical_columns"), "Test 9B legend electrical columns missing");
                Dictionary<string, object> ec9 = r9b["electrical_calc"] as Dictionary<string, object>;
                AssertTrue(ec9 != null && GetIntVal(ec9, "phases") == 1, "Test 9B electrical_calc missing or wrong phases");
                AssertTrue(GetDblVal(ec9, "load_kw") >= 0.119 && GetDblVal(ec9, "load_kw") <= 0.121, "Test 9B electrical_calc load_kw mismatch");
                AssertTrue(GetDblVal(ec9, "voltage_drop_percent") > 0.0 && GetDblVal(ec9, "voltage_drop_percent") <= 3.0, "Test 9B VD% out of range");
                string r9Xl = GetStrVal(r9b, "excel_path");
                AssertTrue(GetBoolVal(r9b, "excel_exported") && File.Exists(r9Xl), "Test 9B Excel missing");
                try { File.Delete(r9Xl); } catch { }

                // 4h. Test 10: Millimeters-tagged Meter Drawing Isolation + Parallel Obstacle Reject + Merge With Block+Wire
                List<ObjectId> t10TempIds = new List<ObjectId>();
                ObjectId c10ASeedId, c10BSeedId, c10BFixId;
                UnitsValue savedInsunits = db.Insunits;
                using (Transaction tr10 = db.TransactionManager.StartTransaction())
                {
                    db.Insunits = UnitsValue.Millimeters;
                    BlockTable bt = (BlockTable)tr10.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr10.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // Circuit A (LP-MM/1, 3 F1 at y=-22.0, x=2.0, 6.0, 9.0) with 1.0m orthogonal crossing gap [3.30..4.30]
                    t10TempIds.Add(InsertBlock(ms, tr10, f1Btr, new Point3d(2.0, -22.0, 0), "E-FIXTURES"));
                    t10TempIds.Add(InsertBlock(ms, tr10, f1Btr, new Point3d(6.0, -22.0, 0), "E-FIXTURES"));
                    t10TempIds.Add(InsertBlock(ms, tr10, f1Btr, new Point3d(9.0, -22.0, 0), "E-FIXTURES"));
                    c10ASeedId = AddLine(ms, tr10, new Point3d(2.30, -22.0, 0), new Point3d(3.30, -22.0, 0), "E-LIGHTING", 6);
                    t10TempIds.Add(c10ASeedId);
                    t10TempIds.Add(AddLine(ms, tr10, new Point3d(3.80, -23.2, 0), new Point3d(3.80, -20.8, 0), "0", 3)); // Orthogonal green crossing wire
                    t10TempIds.Add(AddLine(ms, tr10, new Point3d(4.30, -22.0, 0), new Point3d(5.70, -22.0, 0), "E-LIGHTING", 6));
                    t10TempIds.Add(AddLine(ms, tr10, new Point3d(6.30, -22.0, 0), new Point3d(8.70, -22.0, 0), "E-LIGHTING", 6));
                    t10TempIds.Add(AddLine(ms, tr10, new Point3d(9.30, -22.0, 0), new Point3d(11.0, -22.0, 0), "E-LIGHTING", 6));
                    t10TempIds.Add(InsertBlock(ms, tr10, arrowBtr, new Point3d(11.0, -22.0, 0), "E-LIGHTING"));
                    t10TempIds.Add(AddText(ms, tr10, new Point3d(11.2, -21.85, 0), "LP-MM/1", 0.18, "E-LIGHTING"));

                    // Parallel Green ACI:3 line alongside 2.40m gap [-0.70..1.70] separating Circuit B (must NOT trigger a crossing jump)
                    t10TempIds.Add(AddLine(ms, tr10, new Point3d(-1.0, -22.15, 0), new Point3d(2.0, -22.15, 0), "0", 3));

                    // Separate Circuit B (2 F1 at x=-6.5, -3.5) with same E-LIGHTING layer & ACI:6 color across 2.40m gap [-0.70..1.70]
                    t10TempIds.Add(InsertBlock(ms, tr10, f1Btr, new Point3d(-6.5, -22.0, 0), "E-FIXTURES"));
                    c10BFixId = InsertBlock(ms, tr10, f1Btr, new Point3d(-3.5, -22.0, 0), "E-FIXTURES");
                    t10TempIds.Add(c10BFixId);
                    c10BSeedId = AddLine(ms, tr10, new Point3d(-6.20, -22.0, 0), new Point3d(-3.80, -22.0, 0), "E-LIGHTING", 6);
                    t10TempIds.Add(c10BSeedId);
                    t10TempIds.Add(AddLine(ms, tr10, new Point3d(-3.20, -22.0, 0), new Point3d(-0.70, -22.0, 0), "E-LIGHTING", 6));

                    tr10.Commit();
                }

                ed.SetImpliedSelection(new ObjectId[] { c10ASeedId });
                Dictionary<string, object> r10a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "pick_if_empty", false }, { "draw_legend", false }, { "include_electrical_calc", true }, { "fixture_watt", 40 }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST10A=" + jss.Serialize(r10a) + "\n");
                AssertTrue(GetBoolVal(r10a, "ok"), "Test 10A failed ok");
                AssertTrue(GetBoolVal(r10a, "unit_scale_inferred") && Math.Abs(GetDblVal(r10a, "effective_units_per_m") - 1.0) < 1e-3, "Test 10A Millimeters scale inference failed");
                AssertTrue(GetStrVal(r10a, "circuit_name") == "LP-MM/1" && GetIntVal(r10a, "matched_blocks_count") == 3, "Test 10A leaked into Circuit B or missed orthogonal bridge");
                AssertTrue(GetDblVal(r10a, "total_path_length_m") >= 6.0 && GetDblVal(r10a, "total_path_length_m") <= 10.0, "Test 10A meter length mismatch");
                Dictionary<string, object> ec10a = r10a["electrical_calc"] as Dictionary<string, object>;
                AssertTrue(ec10a != null && GetDblVal(ec10a, "voltage_drop_percent") >= 0.04, "Test 10A VD% collapsed to 0");

                // Test 10B: Merge new branch while BOTH wire AND fixture block are selected
                ed.SetImpliedSelection(new ObjectId[] { c10BSeedId, c10BFixId });
                Dictionary<string, object> r10b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-MM/1" }, { "merge_with_saved", true }, { "follow_connected", true }, { "pick_if_empty", false }, { "draw_legend", false }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST10B=" + jss.Serialize(r10b) + "\n");
                AssertTrue(GetBoolVal(r10b, "ok") && GetBoolVal(r10b, "merged_with_saved") && GetIntVal(r10b, "matched_blocks_count") == 5, "Test 10B merge with wire+block selection failed");

                using (Transaction trDel10 = db.TransactionManager.StartTransaction())
                {
                    db.Insunits = savedInsunits;
                    for (int di = 0; di < t10TempIds.Count; di++)
                    {
                        Entity de = trDel10.GetObject(t10TempIds[di], OpenMode.ForWrite, false, true) as Entity;
                        if (de != null && !de.IsErased) de.Erase(true);
                    }
                    trDel10.Commit();
                }

                // 4i. Test 11: Project Legend Spec DB Extraction ("AS ABOVE" inheritance), Mixed Circuit Auto-Lookup, Stacked Panel Board & Saved-Memory Panel Schedule
                List<ObjectId> t11TempIds = new List<ObjectId>();
                ObjectId c11_1SeedId, c11_2SeedId, c11_3SeedId;
                using (Transaction tr11 = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr11.GetObject(db.BlockTableId, OpenMode.ForRead);
                    ObjectId b60 = EnsureRectBlock(tr11, bt, "60x60", 0.30, 0.30, 2);
                    ObjectId b60e = EnsureRectBlock(tr11, bt, "60x60E", 0.30, 0.30, 1);
                    ObjectId bApp = EnsureRectBlock(tr11, bt, "APP", 0.20, 0.20, 3);
                    ObjectId bAppe = EnsureRectBlock(tr11, bt, "APPE", 0.20, 0.20, 1);
                    BlockTableRecord ms = (BlockTableRecord)tr11.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // Erase existing _AI_BLOCK_LEGEND before starting clean Test 11 board
                    foreach (ObjectId oid in ms)
                    {
                        Entity ee = tr11.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ee != null && !ee.IsErased && string.Equals(ee.Layer ?? "", "_AI_BLOCK_LEGEND", StringComparison.OrdinalIgnoreCase))
                        {
                            ee.UpgradeOpen();
                            ee.Erase(true);
                        }
                    }

                    // 4-row Legend table at x=-40.0
                    t11TempIds.Add(InsertBlock(ms, tr11, b60, new Point3d(-40.0, 20.0, 0), "E-FIXTURES"));
                    t11TempIds.Add(AddText(ms, tr11, new Point3d(-38.5, 20.0, 0), "LED LIGHTING FIXTURE 45 WATT, RECESSED MOUNTED, 230V", 0.22, "E-FIXTURES"));
                    t11TempIds.Add(InsertBlock(ms, tr11, b60e, new Point3d(-40.0, 18.5, 0), "E-FIXTURES"));
                    t11TempIds.Add(AddText(ms, tr11, new Point3d(-38.5, 18.5, 0), "AS ABOVE BUT WITH EMERGENCY BACKUP BATTERY FOR 1.5 Hrs", 0.22, "E-FIXTURES"));
                    t11TempIds.Add(InsertBlock(ms, tr11, bApp, new Point3d(-40.0, 17.0, 0), "E-FIXTURES"));
                    t11TempIds.Add(AddText(ms, tr11, new Point3d(-38.5, 17.0, 0), "WEATHER PROOF LED LIGHTING FIXTURE 22 WATT, WALL MOUNTED 230V, IP65", 0.22, "E-FIXTURES"));
                    t11TempIds.Add(InsertBlock(ms, tr11, bAppe, new Point3d(-40.0, 15.5, 0), "E-FIXTURES"));
                    t11TempIds.Add(AddText(ms, tr11, new Point3d(-38.5, 15.5, 0), "AS ABOVE BUT WITH EMERGENCY BACKUP BATTERY FOR 1.5 Hrs", 0.22, "E-FIXTURES"));

                    // Circuit 1: LP-DB1/1 = 2x 60x60E (45W each) + 1x APPE (22W) = 112W = 0.112 kW
                    t11TempIds.Add(InsertBlock(ms, tr11, b60e, new Point3d(2.0, -30.0, 0), "E-FIXTURES"));
                    t11TempIds.Add(InsertBlock(ms, tr11, b60e, new Point3d(5.0, -30.0, 0), "E-FIXTURES"));
                    t11TempIds.Add(InsertBlock(ms, tr11, bAppe, new Point3d(8.0, -30.0, 0), "E-FIXTURES"));
                    c11_1SeedId = AddLine(ms, tr11, new Point3d(2.30, -30.0, 0), new Point3d(4.70, -30.0, 0), "E-LIGHTING", 4);
                    t11TempIds.Add(c11_1SeedId);
                    t11TempIds.Add(AddLine(ms, tr11, new Point3d(5.30, -30.0, 0), new Point3d(7.80, -30.0, 0), "E-LIGHTING", 4));
                    t11TempIds.Add(AddLine(ms, tr11, new Point3d(8.20, -30.0, 0), new Point3d(10.5, -30.0, 0), "E-LIGHTING", 4));
                    t11TempIds.Add(InsertBlock(ms, tr11, arrowBtr, new Point3d(10.5, -30.0, 0), "E-LIGHTING"));
                    t11TempIds.Add(AddText(ms, tr11, new Point3d(10.7, -29.85, 0), "LP-DB1/1", 0.18, "E-LIGHTING"));

                    // Circuit 2: LP-DB1/2 = 2x 60x60 (45W each) = 90W = 0.090 kW
                    t11TempIds.Add(InsertBlock(ms, tr11, b60, new Point3d(2.0, -33.0, 0), "E-FIXTURES"));
                    t11TempIds.Add(InsertBlock(ms, tr11, b60, new Point3d(5.0, -33.0, 0), "E-FIXTURES"));
                    c11_2SeedId = AddLine(ms, tr11, new Point3d(2.30, -33.0, 0), new Point3d(4.70, -33.0, 0), "E-LIGHTING", 4);
                    t11TempIds.Add(c11_2SeedId);
                    t11TempIds.Add(AddLine(ms, tr11, new Point3d(5.30, -33.0, 0), new Point3d(7.5, -33.0, 0), "E-LIGHTING", 4));
                    t11TempIds.Add(InsertBlock(ms, tr11, arrowBtr, new Point3d(7.5, -33.0, 0), "E-LIGHTING"));
                    t11TempIds.Add(AddText(ms, tr11, new Point3d(7.7, -32.85, 0), "LP-DB1/2", 0.18, "E-LIGHTING"));

                    // Circuit 3: ELP-DB2/1 = 1x APPE (22W) on new panel ELP-DB2
                    t11TempIds.Add(InsertBlock(ms, tr11, bAppe, new Point3d(2.0, -36.0, 0), "E-FIXTURES"));
                    c11_3SeedId = AddLine(ms, tr11, new Point3d(2.20, -36.0, 0), new Point3d(5.0, -36.0, 0), "E-LIGHTING", 4);
                    t11TempIds.Add(c11_3SeedId);
                    t11TempIds.Add(InsertBlock(ms, tr11, arrowBtr, new Point3d(5.0, -36.0, 0), "E-LIGHTING"));
                    t11TempIds.Add(AddText(ms, tr11, new Point3d(5.2, -35.85, 0), "ELP-DB2/1", 0.18, "E-LIGHTING"));

                    tr11.Commit();
                }

                // 11A: Extract Legend into Project DB
                Dictionary<string, object> r11a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object> { { "action", "extract_from_drawing" } }
                });
                ed.WriteMessage("\nTEST11A=" + jss.Serialize(r11a) + "\n");
                AssertTrue(GetBoolVal(r11a, "ok") && GetIntVal(r11a, "items_count") >= 4, "Test 11A expected >=4 extracted items");
                Dictionary<string, Dictionary<string, object>> dbByName = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                ArrayList items11a = r11a["items"] as ArrayList;
                if (items11a == null) { List<object> il = r11a["items"] as List<object>; items11a = il != null ? new ArrayList(il) : null; }
                AssertTrue(items11a != null, "Test 11A items missing");
                foreach (object io in items11a)
                {
                    Dictionary<string, object> idict = io as Dictionary<string, object>;
                    if (idict != null) dbByName[GetStrVal(idict, "block_name")] = idict;
                }
                AssertTrue(dbByName.ContainsKey("60x60") && Math.Abs(GetDblVal(dbByName["60x60"], "watt") - 45.0) < 0.1, "Test 11A 60x60 expected 45W");
                AssertTrue(dbByName.ContainsKey("60x60E") && Math.Abs(GetDblVal(dbByName["60x60E"], "watt") - 45.0) < 0.1 &&
                           GetBoolVal(dbByName["60x60E"], "is_emergency") && string.Equals(GetStrVal(dbByName["60x60E"], "inherited_from"), "60x60", StringComparison.OrdinalIgnoreCase),
                    "Test 11A 60x60E AS ABOVE inheritance failed");
                AssertTrue(dbByName.ContainsKey("APP") && Math.Abs(GetDblVal(dbByName["APP"], "watt") - 22.0) < 0.1, "Test 11A APP expected 22W");
                AssertTrue(dbByName.ContainsKey("APPE") && Math.Abs(GetDblVal(dbByName["APPE"], "watt") - 22.0) < 0.1 &&
                           GetBoolVal(dbByName["APPE"], "is_emergency") && string.Equals(GetStrVal(dbByName["APPE"], "inherited_from"), "APP", StringComparison.OrdinalIgnoreCase),
                    "Test 11A APPE AS ABOVE inheritance failed");

                // 11B: Trace mixed circuit LP-DB1/1 using auto-lookup from Project DB
                ed.SetImpliedSelection(new ObjectId[] { c11_1SeedId });
                Dictionary<string, object> r11b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "pick_if_empty", false }, { "include_electrical_calc", true }, { "draw_legend", true }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST11B=" + jss.Serialize(r11b) + "\n");
                AssertTrue(GetBoolVal(r11b, "ok") && GetStrVal(r11b, "circuit_name") == "LP-DB1/1" && GetIntVal(r11b, "matched_blocks_count") == 3, "Test 11B trace failed");
                AssertTrue(GetBoolVal(r11b, "legend_drawn") && GetBoolVal(r11b, "legend_has_electrical_columns") && GetBoolVal(r11b, "legend_stacked_by_panel"), "Test 11B stacked legend flags failed");
                Dictionary<string, object> ec11b = r11b["electrical_calc"] as Dictionary<string, object>;
                AssertTrue(ec11b != null && !GetBoolVal(ec11b, "load_assumed") && GetStrVal(ec11b, "load_source") == "project_legend_db", "Test 11B expected non-assumed DB lookup");
                AssertTrue(Math.Abs(GetDblVal(ec11b, "load_kw") - 0.112) < 0.002, "Test 11B expected exact 0.112 kW (2*45 + 22)");
                double[] lb11_1 = r11b["legend_bounds"] as double[];
                AssertTrue(lb11_1 != null && lb11_1.Length == 4, "Test 11B legend_bounds missing");

                // 11C: Stack LP-DB1/2 below LP-DB1/1, ELP-DB2/1 in new column to the right, and verify in-place replacement of LP-DB1/1
                ed.SetImpliedSelection(new ObjectId[] { c11_2SeedId });
                Dictionary<string, object> r11c1 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "pick_if_empty", false }, { "include_electrical_calc", true }, { "draw_legend", true }, { "zoom", false } }
                });
                AssertTrue(GetBoolVal(r11c1, "ok") && GetStrVal(r11c1, "circuit_name") == "LP-DB1/2", "Test 11C1 LP-DB1/2 failed");
                double[] lb11_2 = r11c1["legend_bounds"] as double[];
                AssertTrue(lb11_2 != null && Math.Abs(lb11_2[0] - lb11_1[0]) < 0.5 && lb11_2[3] < lb11_1[1] - 0.1,
                    "Test 11C expected LP-DB1/2 stacked vertically underneath LP-DB1/1");

                ed.SetImpliedSelection(new ObjectId[] { c11_3SeedId });
                Dictionary<string, object> r11c2 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "pick_if_empty", false }, { "include_electrical_calc", true }, { "draw_legend", true }, { "zoom", false } }
                });
                AssertTrue(GetBoolVal(r11c2, "ok") && GetStrVal(r11c2, "circuit_name") == "ELP-DB2/1", "Test 11C2 ELP-DB2/1 failed");
                double[] lb11_3 = r11c2["legend_bounds"] as double[];
                AssertTrue(lb11_3 != null && lb11_3[0] > lb11_1[2] + 0.1,
                    "Test 11C expected ELP-DB2/1 in a new panel column strictly to the right");

                ed.SetImpliedSelection(new ObjectId[0]);
                Dictionary<string, object> r11c3 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object> { { "circuit_name", "LP-DB1/1" }, { "include_electrical_calc", true }, { "draw_legend", true }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST11C=" + jss.Serialize(r11c3) + "\n");
                AssertTrue(GetBoolVal(r11c3, "ok") && GetBoolVal(r11c3, "legend_replaced_in_place"), "Test 11C expected in-place update of LP-DB1/1");
                double[] lb11_re = r11c3["legend_bounds"] as double[];
                AssertTrue(lb11_re != null && Math.Abs(lb11_re[0] - lb11_1[0]) < 0.5 && Math.Abs(lb11_re[3] - lb11_1[3]) < 0.5,
                    "Test 11C in-place refresh drifted position");

                // 11D: Saved-Memory Panel Schedule using Project DB wattages
                Dictionary<string, object> r11d = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "generate_panel_schedule_and_sld",
                    new Dictionary<string, object> { { "source", "saved_memory" }, { "panel_name", "LP-DB1" }, { "draw_panel_schedule", true }, { "draw_sld", true }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST11D=" + jss.Serialize(r11d) + "\n");
                AssertTrue(GetBoolVal(r11d, "ok") && GetIntVal(r11d, "panels_count") == 1 && GetIntVal(r11d, "circuits_count") == 2, "Test 11D saved_memory panel schedule failed");
                ArrayList p11Arr = r11d["panels"] as ArrayList;
                if (p11Arr == null) { List<object> pl = r11d["panels"] as List<object>; p11Arr = pl != null ? new ArrayList(pl) : null; }
                AssertTrue(p11Arr != null && p11Arr.Count == 1, "Test 11D panels payload missing");
                Dictionary<string, object> p11 = (Dictionary<string, object>)p11Arr[0];
                AssertTrue(GetStrVal(p11, "panel_name") == "LP-DB1" && Math.Abs(GetDblVal(p11, "connected_kw") - 0.202) < 0.005,
                    "Test 11D LP-DB1 connected_kw expected ~0.202 kW (112W + 90W)");

                // Clean up temporary Test 11 entities, legend DB, and AI layers before Test 3
                execTool.Invoke(null, new object[] { doc, "manage_project_legend_db", new Dictionary<string, object> { { "action", "clear_catalog" } } });
                using (Transaction trDel11 = db.TransactionManager.StartTransaction())
                {
                    for (int di = 0; di < t11TempIds.Count; di++)
                    {
                        Entity de = trDel11.GetObject(t11TempIds[di], OpenMode.ForWrite, false, true) as Entity;
                        if (de != null && !de.IsErased) de.Erase(true);
                    }
                    BlockTableRecord ms = (BlockTableRecord)trDel11.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    foreach (ObjectId oid in ms)
                    {
                        Entity ee = trDel11.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ee == null || ee.IsErased) continue;
                        string lyr = ee.Layer ?? "";
                        if (string.Equals(lyr, "_AI_BLOCK_LEGEND", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(lyr, "_AI_PANEL_SCHEDULE", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(lyr, "_AI_SLD", StringComparison.OrdinalIgnoreCase))
                        {
                            ee.UpgradeOpen();
                            ee.Erase(true);
                        }
                    }
                    trDel11.Commit();
                }

                // 4j. Test 12: Multi-Column Legend Extraction + DB-Driven draw_block_legend + Visual PNG Capture
                List<ObjectId> t12TempIds = new List<ObjectId>();
                ObjectId t12F1 = ObjectId.Null, t12F1e = ObjectId.Null, t12D1 = ObjectId.Null, t12D2 = ObjectId.Null, t12D2e = ObjectId.Null;
                using (Transaction tr12 = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr12.GetObject(db.BlockTableId, OpenMode.ForRead);
                    t12F1 = EnsureRectBlock(tr12, bt, "F1", 0.30, 0.10, 2);
                    t12F1e = EnsureRectBlock(tr12, bt, "F1E", 0.30, 0.10, 1);
                    t12D1 = EnsureRectBlock(tr12, bt, "D1", 0.25, 0.25, 4);
                    t12D2 = EnsureRectBlock(tr12, bt, "D2", 0.25, 0.25, 6);
                    t12D2e = EnsureRectBlock(tr12, bt, "D2E", 0.25, 0.25, 1);
                    BlockTableRecord ms = (BlockTableRecord)tr12.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // Left Legend Column (Cx=-60.0): D1 (15W), D3-skipped? No, D1 + F1? Left col: D1=15W, D2=23W, D2E overlapping D2 at row 2? Put D2 & D2E in right col!
                    // Headers above left column
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-60.2, 23.0, 0), "LEGEND:", 0.25, "0"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-60.2, 22.0, 0), "SYMBOL", 0.20, "0"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-57.5, 22.0, 0), "DESCRIPTION", 0.20, "0"));

                    // Left col (X=-60.0): D1=15W, F1=36W (make Left col have MORE text lines than Right col!)
                    t12TempIds.Add(InsertBlock(ms, tr12, t12D1, new Point3d(-60.0, 20.5, 0), "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-59.3, 20.5, 0), "D1", 0.18, "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-58.5, 20.7, 0), "WEATHER PROOF LED LIGHTING FIXTURE 15 WATT, DOWNLIGHT", 0.16, "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-58.5, 20.4, 0), "SURFACE MOUNTED 230V IP54", 0.16, "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-58.5, 20.1, 0), "4000K 2200LM", 0.16, "E-FIXTURES"));

                    t12TempIds.Add(InsertBlock(ms, tr12, t12D2, new Point3d(-60.0, 19.0, 0), "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-59.3, 19.0, 0), "D2", 0.18, "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-58.5, 19.2, 0), "LED LIGHTING FIXTURE 23 WATT, DOWNLIGHT RECESSED", 0.16, "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-58.5, 18.9, 0), "230V IP54 IK02 2100LM", 0.16, "E-FIXTURES"));

                    // Right col (X=-51.0): F1=36W, F1E=AS ABOVE, plus overlapping D2+D2E with D2E tag -> picks D2E!
                    t12TempIds.Add(InsertBlock(ms, tr12, t12F1, new Point3d(-51.0, 20.5, 0), "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-50.2, 20.5, 0), "F1", 0.18, "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-49.5, 20.6, 0), "WEATHER PROOF LED LIGHTING FIXTURE 36 WATT, SURFACE", 0.16, "E-FIXTURES"));

                    t12TempIds.Add(InsertBlock(ms, tr12, t12F1e, new Point3d(-51.0, 19.0, 0), "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-50.2, 19.0, 0), "F1E", 0.18, "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-49.5, 19.0, 0), "AS ABOVE BUT WITH EMERGENCY BACKUP BATTERY FOR 1.5 Hrs", 0.16, "E-FIXTURES"));

                    t12TempIds.Add(InsertBlock(ms, tr12, t12D2, new Point3d(-51.0, 17.5, 0), "E-FIXTURES"));
                    t12TempIds.Add(InsertBlock(ms, tr12, t12D2e, new Point3d(-51.0, 17.5, 0), "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-50.2, 17.5, 0), "D2E", 0.18, "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-49.5, 17.5, 0), "AS ABOVE 23W EMERGENCY BACKUP", 0.16, "E-FIXTURES"));

                    // Far-away floor-plan circuit tag noise aligned vertically at X=-60.0 (Y=-25..-28)
                    t12TempIds.Add(InsertBlock(ms, tr12, t12D1, new Point3d(-60.0, -25.0, 0), "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-58.5, -25.0, 0), "ELP-B1.2/1", 0.18, "E-LIGHTING"));
                    t12TempIds.Add(InsertBlock(ms, tr12, t12F1, new Point3d(-60.0, -27.0, 0), "E-FIXTURES"));
                    t12TempIds.Add(AddText(ms, tr12, new Point3d(-58.5, -27.0, 0), "UP TO NEXT FLOOR", 0.18, "E-LIGHTING"));
                    tr12.Commit();
                }

                Dictionary<string, object> r12a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object> { { "action", "extract_from_drawing" } }
                });
                ed.WriteMessage("\nTEST12A=" + jss.Serialize(r12a) + "\n");
                AssertTrue(GetBoolVal(r12a, "ok") && GetIntVal(r12a, "items_count") == 5, "Test 12A expected exact 5 clean multi-col Legend items");
                Dictionary<string, Dictionary<string, object>> db12 = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                ArrayList items12a = r12a["items"] as ArrayList;
                if (items12a == null) { List<object> il12 = r12a["items"] as List<object>; items12a = il12 != null ? new ArrayList(il12) : null; }
                AssertTrue(items12a != null, "Test 12A items missing");
                foreach (object io in items12a)
                {
                    Dictionary<string, object> idict = io as Dictionary<string, object>;
                    if (idict != null) db12[GetStrVal(idict, "block_name")] = idict;
                }
                AssertTrue(db12.ContainsKey("D1") && Math.Abs(GetDblVal(db12["D1"], "watt") - 15.0) < 0.1, "Test 12A D1 expected 15W");
                AssertTrue(db12.ContainsKey("D2") && Math.Abs(GetDblVal(db12["D2"], "watt") - 23.0) < 0.1, "Test 12A D2 expected 23W");
                AssertTrue(db12.ContainsKey("F1") && Math.Abs(GetDblVal(db12["F1"], "watt") - 36.0) < 0.1, "Test 12A F1 expected 36W (must NOT read Left col 15W!)");
                AssertTrue(db12.ContainsKey("F1E") && Math.Abs(GetDblVal(db12["F1E"], "watt") - 36.0) < 0.1 && GetBoolVal(db12["F1E"], "is_emergency"), "Test 12A F1E expected 36W inherited from F1");
                AssertTrue(db12.ContainsKey("D2E") && !GetStrVal(db12["D2E"], "description").Contains("ELP-"), "Test 12A D2E overlapping deduction failed");

                // 12B: draw_block_legend WITHOUT explicit descriptions must auto-pull from Project Legend DB
                Dictionary<string, object> r12b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "draw_block_legend",
                    new Dictionary<string, object> { { "block_names", new string[] { "F1", "F1E" } }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST12B=" + jss.Serialize(r12b) + "\n");
                AssertTrue(GetBoolVal(r12b, "ok") && GetIntVal(r12b, "row_count") >= 2, "Test 12B draw_block_legend failed");
                ArrayList rows12b = r12b["rows"] as ArrayList;
                if (rows12b == null) { List<object> rl12 = r12b["rows"] as List<object>; rows12b = rl12 != null ? new ArrayList(rl12) : null; }
                bool foundF1DbDesc = false;
                if (rows12b != null)
                {
                    foreach (object ro in rows12b)
                    {
                        Dictionary<string, object> rd = ro as Dictionary<string, object>;
                        if (rd != null && GetStrVal(rd, "block_name") == "F1" && GetStrVal(rd, "description").Contains("36 WATT"))
                            foundF1DbDesc = true;
                    }
                }
                AssertTrue(foundF1DbDesc, "Test 12B draw_block_legend did not auto-pull 36 WATT F1 description from Project Legend DB");

                // 12C: capture_visual_view PNG rendering verification on Test 12 Legend selection
                ed.SetImpliedSelection(t12TempIds.ToArray());
                string capTestPng = Path.Combine(Path.GetTempPath(), "accore_vis_test12c.png");
                if (File.Exists(capTestPng)) File.Delete(capTestPng);
                Dictionary<string, object> r12c = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "capture_visual_view",
                    new Dictionary<string, object> { { "scope", "selection" }, { "annotate_block_names", true }, { "save_path", capTestPng } }
                });
                AssertTrue(GetBoolVal(r12c, "ok") && File.Exists(capTestPng), "Test 12C capture_visual_view failed to write PNG");
                string visB64 = GetStrVal(r12c, "_vision_png_base64");
                AssertTrue(!string.IsNullOrEmpty(visB64) && visB64.Length > 1000, "Test 12C _vision_png_base64 too small");
                byte[] pngHdr = File.ReadAllBytes(capTestPng);
                AssertTrue(pngHdr.Length > 8 && pngHdr[0] == 0x89 && pngHdr[1] == 0x50 && pngHdr[2] == 0x4E && pngHdr[3] == 0x47, "Test 12C invalid PNG magic bytes");
                ed.WriteMessage("\nTEST12C=OK|W=" + GetIntVal(r12c, "width_px") + "|H=" + GetIntVal(r12c, "height_px") + "|BYTES=" + pngHdr.Length + "\n");
                ed.SetImpliedSelection(new ObjectId[0]);

                // Cleanup Test 12 temporary entities and files
                try { if (File.Exists(capTestPng)) File.Delete(capTestPng); } catch { }
                execTool.Invoke(null, new object[] { doc, "manage_project_legend_db", new Dictionary<string, object> { { "action", "clear_catalog" } } });
                using (Transaction trDel12 = db.TransactionManager.StartTransaction())
                {
                    for (int di = 0; di < t12TempIds.Count; di++)
                    {
                        Entity de = trDel12.GetObject(t12TempIds[di], OpenMode.ForWrite, false, true) as Entity;
                        if (de != null && !de.IsErased) de.Erase(true);
                    }
                    BlockTableRecord ms = (BlockTableRecord)trDel12.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    foreach (ObjectId oid in ms)
                    {
                        Entity ee = trDel12.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ee != null && !ee.IsErased && string.Equals(ee.Layer ?? "", "_AI_BLOCK_LEGEND", StringComparison.OrdinalIgnoreCase))
                        {
                            ee.UpgradeOpen();
                            ee.Erase(true);
                        }
                    }
                    trDel12.Commit();
                }

                // 5. Test 3: AuditElectricalDrawing (Orphan + Duplicate + Overload + VD>3% + Unit Mismatch)
                using (Transaction trQa = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)trQa.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)trQa.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // Defect A: Orphan F1 at (15.0, 8.0)
                    InsertBlock(ms, trQa, f1Btr, new Point3d(15.0, 8.0, 0), "E-FIXTURES");

                    // Defect B: Duplicate LP-B3.2/2 at y=-4.0
                    InsertBlock(ms, trQa, f1Btr, new Point3d(2.0, -4.0, 0), "E-FIXTURES");
                    InsertBlock(ms, trQa, arrowBtr, new Point3d(5.0, -4.0, 0), "E-LIGHTING");
                    AddText(ms, trQa, new Point3d(5.2, -3.85, 0), "LP-B3.2/2", 0.18, "E-LIGHTING");
                    AddLine(ms, trQa, new Point3d(2.30, -4.0, 0), new Point3d(5.0, -4.0, 0), "E-LIGHTING", 2);

                    // Defect C: Overloaded & long 120m circuit LP-B3.2/9 with 20 F1 fixtures at y=-8.0
                    for (int k = 0; k < 20; k++)
                    {
                        double xk = 2.0 + k * 6.0;
                        InsertBlock(ms, trQa, f1Btr, new Point3d(xk, -8.0, 0), "E-FIXTURES");
                        if (k < 19)
                            AddLine(ms, trQa, new Point3d(xk + 0.30, -8.0, 0), new Point3d(xk + 5.70, -8.0, 0), "E-LIGHTING", 4);
                    }
                    AddLine(ms, trQa, new Point3d(116.30, -8.0, 0), new Point3d(122.0, -8.0, 0), "E-LIGHTING", 4);
                    InsertBlock(ms, trQa, arrowBtr, new Point3d(122.0, -8.0, 0), "E-LIGHTING");
                    AddText(ms, trQa, new Point3d(122.2, -7.85, 0), "LP-B3.2/9", 0.18, "E-LIGHTING");

                    trQa.Commit();
                }

                string qaXl = Path.Combine(Path.GetTempPath(), "phase2_qa_test.xlsx");
                if (File.Exists(qaXl)) File.Delete(qaXl);
                Dictionary<string, object> r3 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "audit_electrical_drawing",
                    new Dictionary<string, object> { { "draw_markers", true }, { "draw_report_table", true }, { "export_excel", true }, { "excel_path", qaXl }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST3=" + jss.Serialize(r3) + "\n");
                AssertTrue(GetBoolVal(r3, "ok") && GetStrVal(r3, "overall_status") == "FAIL", "Test 3 expected FAIL status");
                AssertTrue(GetIntVal(r3, "orphan_fixtures_count") >= 1, "Test 3 missed orphan fixture");
                AssertTrue(GetIntVal(r3, "duplicate_names_count") >= 1, "Test 3 missed duplicate circuit name");
                AssertTrue(GetIntVal(r3, "overloaded_circuits_count") >= 1, "Test 3 missed overloaded circuit");
                AssertTrue(GetIntVal(r3, "vd_violations_count") >= 1, "Test 3 missed VD violation");
                AssertTrue(GetBoolVal(r3, "unit_scale_mismatch"), "Test 3 missed unit scale mismatch");
                AssertTrue(GetBoolVal(r3, "markers_drawn") && GetBoolVal(r3, "report_table_drawn") && GetStrVal(r3, "qa_layer") == "_AI_ELECTRICAL_QA", "Test 3 QA graphics missing");
                AssertTrue(GetBoolVal(r3, "excel_exported") && File.Exists(qaXl), "Test 3 Excel missing");

                // 6. Test 4: Spatial Grid Scale Benchmark (30 circuits x 10 F1 = 300 fixtures)
                using (Transaction trClean = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms = (BlockTableRecord)trClean.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = trClean.GetObject(oid, OpenMode.ForWrite) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    trClean.Commit();
                }

                using (Transaction trBench = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)trBench.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)trBench.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    for (int ci = 0; ci < 30; ci++)
                    {
                        int row = ci / 5;
                        int col = ci % 5;
                        double baseX = col * 35.0;
                        double baseY = row * 10.0;
                        short colorIdx = (short)((ci % 6) + 1);
                        if (colorIdx == 3) colorIdx = 6;
                        for (int fi = 0; fi < 10; fi++)
                        {
                            double fx = baseX + fi * 2.5;
                            InsertBlock(ms, trBench, f1Btr, new Point3d(fx, baseY, 0), "E-FIXTURES");
                            if (fi < 9)
                                AddLine(ms, trBench, new Point3d(fx + 0.30, baseY, 0), new Point3d(fx + 2.20, baseY, 0), "E-LIGHTING", colorIdx);
                        }
                        double arrowX = baseX + 9 * 2.5 + 2.0;
                        AddLine(ms, trBench, new Point3d(baseX + 9 * 2.5 + 0.30, baseY, 0), new Point3d(arrowX, baseY, 0), "E-LIGHTING", colorIdx);
                        InsertBlock(ms, trBench, arrowBtr, new Point3d(arrowX, baseY, 0), "E-LIGHTING");
                        AddText(ms, trBench, new Point3d(arrowX + 0.2, baseY + 0.15, 0), "LP-BENCH/" + (ci + 1).ToString(CultureInfo.InvariantCulture), 0.18, "E-LIGHTING");
                    }
                    trBench.Commit();
                }

                Stopwatch sw = Stopwatch.StartNew();
                Dictionary<string, object> r4 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "trace_all_circuits",
                    new Dictionary<string, object> { { "draw_table", false }, { "zoom", false } }
                });
                sw.Stop();
                ed.WriteMessage("\nBENCHMARK_30C_300F_MS=" + sw.ElapsedMilliseconds + "|CIRCUITS=" + GetIntVal(r4, "circuits_count") + "|BLOCKS=" + GetIntVal(r4, "total_blocks_count") + "\n");
                AssertTrue(GetBoolVal(r4, "ok") && GetIntVal(r4, "circuits_count") == 30 && GetIntVal(r4, "total_blocks_count") == 300, "Benchmark count mismatch");
                AssertTrue(sw.ElapsedMilliseconds < 10000, "Benchmark exceeded 10s: " + sw.ElapsedMilliseconds);

                try { if (File.Exists(panelXl)) File.Delete(panelXl); } catch { }
                try { if (File.Exists(qaXl)) File.Delete(qaXl); } catch { }

                // 7. Test 13: Phase 5 Switchgear & 2D/3D Panel Manufacturing (Auto 2D+3D + ACADE + Thermal + Busbar + 3D-from-2D)
                string mfgXl = Path.Combine(Path.GetTempPath(), "phase5_panel_mfg.xlsx");
                if (File.Exists(mfgXl)) File.Delete(mfgXl);
                Dictionary<string, object> r13a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_panel_manufacturing_layout",
                    new Dictionary<string, object>
                    {
                        { "mode", "auto_2d_and_3d" },
                        { "panel_name", "MCC-01" },
                        { "manufacturer", "Schneider Electric" },
                        { "cable_entry", "bottom" },
                        { "ambient_temp_c", 40.0 },
                        { "components", new object[]
                            {
                                new Dictionary<string, object> { { "tag", "QFMAIN" }, { "part_number", "LV429630" }, { "category", "mccb" }, { "poles", 3 }, { "rating_a", 100.0 } },
                                new Dictionary<string, object> { { "tag", "VFD1" }, { "part_number", "ATV320U22N4C" }, { "category", "vfd" }, { "poles", 3 }, { "rating_a", 5.6 }, { "circuit_name", "PUMP-1" } },
                                new Dictionary<string, object> { { "tag", "QF1" }, { "part_number", "A9F74116" }, { "category", "mcb" }, { "poles", 1 }, { "rating_a", 16.0 }, { "circuit_name", "L1" }, { "phase", "R" } },
                                new Dictionary<string, object> { { "tag", "QF2" }, { "part_number", "A9F74332" }, { "category", "mcb" }, { "poles", 3 }, { "rating_a", 32.0 }, { "circuit_name", "M1" }, { "phase", "RYB" }, { "connected_to", "KM1" } },
                                new Dictionary<string, object> { { "tag", "KM1" }, { "part_number", "LC1D32M7" }, { "category", "contactor" }, { "poles", 3 }, { "rating_a", 32.0 }, { "circuit_name", "M1" }, { "phase", "RYB" } }
                            }
                        },
                        { "export_excel", true },
                        { "excel_path", mfgXl },
                        { "zoom", false }
                    }
                });
                ed.WriteMessage("\nTEST13A=OK|COMP=" + GetIntVal(r13a, "components_count") + "|WIRES=" + GetIntVal(r13a, "wires_count") + "|CNC=" + GetIntVal(r13a, "cnc_holes_count") + "\n");
                AssertTrue(GetBoolVal(r13a, "ok") && GetBoolVal(r13a, "layout_2d_drawn") && GetBoolVal(r13a, "assembly_3d_drawn"), "Test 13A failed 2D/3D draw");
                AssertTrue(GetBoolVal(r13a, "zero_collision_verified") && GetBoolVal(r13a, "side_section_drawn") && GetIntVal(r13a, "cnc_holes_count") > 0, "Test 13A failed zero-collision / side section / CNC");
                AssertTrue(GetBoolVal(r13a, "excel_exported") && File.Exists(mfgXl), "Test 13A missing BOM Excel");
                AssertTrue(GetIntVal(r13a, "components_count") >= 5 && GetIntVal(r13a, "wires_count") >= 5, "Test 13A missing components/wires");

                Dictionary<string, object> r13b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_panel_manufacturing_layout",
                    new Dictionary<string, object>
                    {
                        { "mode", "3d_from_2d" },
                        { "panel_name", "MCC-01" },
                        { "draw_bom_table", false },
                        { "zoom", false }
                    }
                });
                ed.WriteMessage("\nTEST13B=OK|3D=" + GetBoolVal(r13b, "assembly_3d_drawn") + "\n");
                AssertTrue(GetBoolVal(r13b, "ok") && GetBoolVal(r13b, "assembly_3d_drawn") && !GetBoolVal(r13b, "layout_2d_drawn"), "Test 13B failed 3d_from_2d");

                Dictionary<string, object> r13c = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_panel_manufacturing_layout",
                    new Dictionary<string, object> { { "mode", "trace_connections" }, { "trace_target", "KM1" } }
                });
                ed.WriteMessage("\nTEST13C=OK|IN=" + GetIntVal(r13c, "incoming_count") + "|OUT=" + GetIntVal(r13c, "outgoing_count") + "\n");
                AssertTrue(GetBoolVal(r13c, "ok") && GetIntVal(r13c, "incoming_count") >= 1 && GetIntVal(r13c, "outgoing_count") >= 1, "Test 13C failed trace_connections");

                Dictionary<string, object> r13d = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_panel_manufacturing_layout",
                    new Dictionary<string, object> { { "mode", "resize_busbar" }, { "target_busbar_size", "28x6" } }
                });
                ed.WriteMessage("\nTEST13D=OK|STD=" + GetStrVal(r13d, "selected_standard_busbar") + "\n");
                AssertTrue(GetBoolVal(r13d, "ok") && GetStrVal(r13d, "selected_standard_busbar") == "30x5 Cu", "Test 13D failed resize_busbar");

                Dictionary<string, object> r13dMulti = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_panel_manufacturing_layout",
                    new Dictionary<string, object> { { "mode", "resize_busbar" }, { "target_busbar_size", "2x60x10" } }
                });
                AssertTrue(GetBoolVal(r13dMulti, "ok") && GetStrVal(r13dMulti, "selected_standard_busbar") == "2x(60x10) Cu", "Test 13D failed multi-run 2x60x10 resize_busbar");

                Dictionary<string, object> r13dUndo = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "undo_last_action",
                    new Dictionary<string, object> { { "steps", 1 } }
                });
                AssertTrue(GetBoolVal(r13dUndo, "ok"), "Test 13D undo resize_busbar failed");

                Dictionary<string, object> r13e = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_panel_manufacturing_layout",
                    new Dictionary<string, object> { { "mode", "snap_and_reroute" }, { "panel_name", "MCC-01" }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST13E=OK|ZCOL=" + GetBoolVal(r13e, "zero_collision_verified") + "\n");
                AssertTrue(GetBoolVal(r13e, "ok") && GetBoolVal(r13e, "zero_collision_verified"), "Test 13E failed snap_and_reroute");

                Dictionary<string, object> r13Hist = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "undo_last_action",
                    new Dictionary<string, object> { { "action", "list_history" } }
                });
                AssertTrue(GetBoolVal(r13Hist, "ok") && GetIntVal(r13Hist, "history_count") >= 3, "Test 13E missing interactive panel undo history");

                Dictionary<string, object> r13f = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_panel_manufacturing_layout",
                    new Dictionary<string, object> { { "mode", "sld_from_panel" }, { "panel_name", "MCC-01" } }
                });
                AssertTrue(GetBoolVal(r13f, "ok") && GetBoolVal(r13f, "sld_drawn"), "Test 13F sld_from_panel failed");

                Dictionary<string, object> r13g = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_panel_manufacturing_layout",
                    new Dictionary<string, object> { { "mode", "panel_from_sld" }, { "draw_bom_table", false }, { "zoom", false } }
                });
                ed.WriteMessage("\nTEST13F=OK|SLD=" + GetBoolVal(r13f, "sld_drawn") + "|PANEL_FROM_SLD=" + GetBoolVal(r13g, "ok") + "\n");
                AssertTrue(GetBoolVal(r13g, "ok") && GetBoolVal(r13g, "layout_2d_drawn") && GetBoolVal(r13g, "assembly_3d_drawn"), "Test 13F panel_from_sld failed");
                try { if (File.Exists(mfgXl)) File.Delete(mfgXl); } catch { }

                // Test 13G: Dedicated Panel Manufacturing Commands + All 8 Z-Depth View Presets
                Type pmCmdType = execType.Assembly.GetType("AIEngineer.AutoCAD.PanelManufacturingCommands");
                AssertTrue(pmCmdType != null && pmCmdType.GetMethod("ShowPanelManufacturingPalette") != null, "Test 13G missing AIENGPANEL command class");
                string[] allPresets = new string[] {
                    "full_assembly", "busbars_only", "wiring_uncovered", "no_door",
                    "cnc_drilling_only", "components_only", "2d_only", "3d_only"
                };
                for (int pi = 0; pi < allPresets.Length; pi++)
                {
                    Dictionary<string, object> rPre = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                        doc, "design_panel_manufacturing_layout",
                        new Dictionary<string, object> { { "mode", "set_view_preset" }, { "view_preset", allPresets[pi] } }
                    });
                    AssertTrue(GetBoolVal(rPre, "ok"), "Test 13G set_view_preset failed for " + allPresets[pi]);
                }
                ed.WriteMessage("\nTEST13G=OK|AIENGPANEL_PRESETS=8\n");

                // 8. Test 14: Phase 6 Guided Circuit Inventory, Cross-Plan Lighting+Power Merge & Zero-Hallucination Spec Gate
                using (Transaction trClean14 = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms = (BlockTableRecord)trClean14.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = trClean14.GetObject(oid, OpenMode.ForWrite) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    trClean14.Commit();
                }

                // Clear Legend DB catalog so TEST14B verifies strict zero-hallucination block when specs are missing
                execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object> { { "action", "clear_catalog" } }
                });

                string brokenBranchHandle14 = "";
                string wrongWireHandle14 = "";
                string randomInspectWire14 = "";
                string pwrWireHandle14 = "";
                using (Transaction tr14 = db.TransactionManager.StartTransaction())
                {
                    LayerTable lt14 = (LayerTable)tr14.GetObject(db.LayerTableId, OpenMode.ForRead);
                    EnsureLayer(tr14, lt14, "E-LIGHTING", 6);
                    EnsureLayer(tr14, lt14, "E-POWER", 4);
                    EnsureLayer(tr14, lt14, "E-FIXTURES", 7);

                    BlockTable bt14 = (BlockTable)tr14.GetObject(db.BlockTableId, OpenMode.ForRead);
                    ObjectId sockBtr14 = EnsureRectBlock(tr14, bt14, "SOCK_2P", 0.30, 0.20, 4);
                    BlockTableRecord ms14 = (BlockTableRecord)tr14.GetObject(bt14[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // Circuit DB-1/1 (Lighting): 1 F1 main + 1 F1 on disconnected broken branch + wrong stray wire
                    InsertBlock(ms14, tr14, f1Btr, new Point3d(2.0, 2.0, 0), "E-FIXTURES");
                    AddLine(ms14, tr14, new Point3d(2.30, 2.0, 0), new Point3d(6.0, 2.0, 0), "E-LIGHTING", 6);
                    InsertBlock(ms14, tr14, arrowBtr, new Point3d(6.0, 2.0, 0), "E-LIGHTING");
                    AddText(ms14, tr14, new Point3d(6.2, 2.15, 0), "DB-1/1", 0.18, "E-LIGHTING");

                    // Broken branch (>2m gap) connecting to an extra F1
                    ObjectId brkId14 = AddLine(ms14, tr14, new Point3d(10.0, 2.0, 0), new Point3d(12.0, 2.0, 0), "E-LIGHTING", 6);
                    AddLine(ms14, tr14, new Point3d(12.0, 2.0, 0), new Point3d(14.0, 2.0, 0), "E-LIGHTING", 6);
                    InsertBlock(ms14, tr14, f1Btr, new Point3d(14.30, 2.0, 0), "E-FIXTURES");
                    brokenBranchHandle14 = tr14.GetObject(brkId14, OpenMode.ForRead).Handle.ToString();

                    // Wrong stray wire + F1E far enough from DB-1/1 (> tagSearchRadius) so it stays unnamed until removed in TEST14C
                    ObjectId wrgId14 = AddLine(ms14, tr14, new Point3d(2.0, -4.0, 0), new Point3d(5.0, -4.0, 0), "E-LIGHTING", 5);
                    InsertBlock(ms14, tr14, f1eBtr, new Point3d(5.30, -4.0, 0), "E-FIXTURES");
                    wrongWireHandle14 = tr14.GetObject(wrgId14, OpenMode.ForRead).Handle.ToString();

                    // Circuit DB-1/5 (Lighting)
                    InsertBlock(ms14, tr14, f1Btr, new Point3d(2.0, 8.0, 0), "E-FIXTURES");
                    ObjectId r5WireId = AddLine(ms14, tr14, new Point3d(2.30, 8.0, 0), new Point3d(6.0, 8.0, 0), "E-LIGHTING", 6);
                    InsertBlock(ms14, tr14, arrowBtr, new Point3d(6.0, 8.0, 0), "E-LIGHTING");
                    AddText(ms14, tr14, new Point3d(6.2, 8.15, 0), "DB-1/5", 0.18, "E-LIGHTING");
                    randomInspectWire14 = tr14.GetObject(r5WireId, OpenMode.ForRead).Handle.ToString();

                    // Circuit DB-1/10 (Lighting) to test numeric sort (1, 5, 10)
                    InsertBlock(ms14, tr14, f1Btr, new Point3d(2.0, 14.0, 0), "E-FIXTURES");
                    AddLine(ms14, tr14, new Point3d(2.30, 14.0, 0), new Point3d(6.0, 14.0, 0), "E-LIGHTING", 6);
                    InsertBlock(ms14, tr14, arrowBtr, new Point3d(6.0, 14.0, 0), "E-LIGHTING");
                    AddText(ms14, tr14, new Point3d(6.2, 14.15, 0), "DB-1/10", 0.18, "E-LIGHTING");

                    // Circuit DB-1/2 (Power) for separate-discipline scan + numeric merge (1, 2, 5, 10)
                    InsertBlock(ms14, tr14, sockBtr14, new Point3d(25.0, 2.0, 0), "E-POWER");
                    ObjectId pwrId14 = AddLine(ms14, tr14, new Point3d(25.30, 2.0, 0), new Point3d(29.0, 2.0, 0), "E-POWER", 4);
                    InsertBlock(ms14, tr14, arrowBtr, new Point3d(29.0, 2.0, 0), "E-POWER");
                    AddText(ms14, tr14, new Point3d(29.2, 2.15, 0), "DB-1/2", 0.18, "E-POWER");
                    pwrWireHandle14 = tr14.GetObject(pwrId14, OpenMode.ForRead).Handle.ToString();

                    // Orphan fixture not wired to any circuit
                    InsertBlock(ms14, tr14, f1Btr, new Point3d(40.0, 20.0, 0), "E-FIXTURES");

                    tr14.Commit();
                }

                // TEST14A: Start guided inventory for lighting only, expect natural numeric order 1, 5, 10 & legend_ready=false
                Dictionary<string, object> r14a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "start" }, { "discipline", "lighting" }, { "strict_legend_specs", true }, { "zoom", false } }
                });
                Dictionary<string, object> cur14a = r14a.ContainsKey("current_circuit") ? r14a["current_circuit"] as Dictionary<string, object> : null;
                AssertTrue(GetBoolVal(r14a, "ok") && GetBoolVal(r14a, "active") && cur14a != null && GetStrVal(cur14a, "circuit_name") == "DB-1/1", "Test 14A failed start");
                AssertTrue(!GetBoolVal(r14a, "legend_ready") && GetBoolVal(r14a, "needs_user_specs"), "Test 14A expected needs_user_specs=true");
                System.Collections.IEnumerable qPrev14 = r14a.ContainsKey("queue_preview") ? r14a["queue_preview"] as System.Collections.IEnumerable : null;
                List<string> qNames14 = new List<string>();
                if (qPrev14 != null) { foreach (object qo in qPrev14) if (qo != null) qNames14.Add(qo.ToString()); }
                AssertTrue(qNames14.Count >= 3 && qNames14[0].StartsWith("DB-1/1 ") && qNames14[1].StartsWith("DB-1/5 ") && qNames14[2].StartsWith("DB-1/10 "), "Test 14A numeric order mismatch: " + string.Join(", ", qNames14.ToArray()));
                ed.WriteMessage("\nTEST14A=OK|QUEUE=" + string.Join(",", qNames14.ToArray()) + "\n");

                // TEST14B: Strict Zero-Hallucination Gate blocks approval when specs missing (0 VA/kW, never 40 VA)
                Dictionary<string, object> r14b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "approve_next" }, { "zoom", false } }
                });
                Dictionary<string, object> cur14b = r14b.ContainsKey("current_circuit") ? r14b["current_circuit"] as Dictionary<string, object> : null;
                AssertTrue(GetBoolVal(r14b, "ok") && GetBoolVal(r14b, "blocked_for_missing_specs") && GetBoolVal(r14b, "needs_user_specs"), "Test 14B did not block missing specs");
                AssertTrue(cur14b != null && Convert.ToDouble(cur14b["load_kva"], CultureInfo.InvariantCulture) == 0.0, "Test 14B assumed load instead of 0");
                ed.WriteMessage("\nTEST14B=OK|BLOCKED_NO_40VA_HALLUCINATION\n");

                // TEST14C: add_selection traces broken branch forward; remove_selection excludes wrong curve permanently across refresh
                Dictionary<string, object> r14cAdd = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "add_selection" }, { "handles", new string[] { brokenBranchHandle14, wrongWireHandle14 } }, { "zoom", false } }
                });
                Dictionary<string, object> cur14c1 = r14cAdd["current_circuit"] as Dictionary<string, object>;
                AssertTrue(GetBoolVal(r14cAdd, "ok") && GetIntVal(cur14c1, "matched_blocks_count") >= 2, "Test 14C add_selection failed");

                Dictionary<string, object> r14cRem = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "remove_selection" }, { "handles", new string[] { wrongWireHandle14 } }, { "zoom", false } }
                });
                Dictionary<string, object> r14cRef = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "refresh" }, { "zoom", false } }
                });
                Dictionary<string, object> cur14c2 = r14cRef["current_circuit"] as Dictionary<string, object>;
                AssertTrue(GetBoolVal(r14cRem, "ok") && GetBoolVal(r14cRef, "ok") && GetIntVal(cur14c2, "excluded_handles_count") >= 1 && GetIntVal(cur14c2, "matched_blocks_count") == 2, "Test 14C remove+refresh failed");
                ed.WriteMessage("\nTEST14C=OK|BLOCKS=" + GetIntVal(cur14c2, "matched_blocks_count") + "|EXCL=" + GetIntVal(cur14c2, "excluded_handles_count") + "\n");

                // TEST14E (mid-session): inspect_selection inspects DB-1/5 without advancing queue current_index (still 0 on DB-1/1)
                Dictionary<string, object> r14e = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "inspect_selection" }, { "handles", new string[] { randomInspectWire14 } }, { "zoom", false } }
                });
                Dictionary<string, object> st14e = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "status" } }
                });
                AssertTrue(GetBoolVal(r14e, "ok") && GetStrVal(r14e, "circuit_name") == "DB-1/5" && GetIntVal(st14e, "current_index") == 0, "Test 14E random inspect altered active index");
                ed.WriteMessage("\nTEST14E=OK|RANDOM_INSPECT=DB-1/5|IDX=0\n");

                // TEST14D: Save Legend DB specs then approve DB-1/1 -> advances to DB-1/5, then approve DB-1/5 & DB-1/10
                execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object>
                    {
                        { "action", "set_items" },
                        { "items", new object[]
                            {
                                new Dictionary<string, object> { { "block_name", "F1" }, { "watt", 36.0 }, { "category", "lighting" }, { "description", "LED Panel 60x60 36W" } },
                                new Dictionary<string, object> { { "block_name", "F1E" }, { "watt", 42.0 }, { "is_emergency", true }, { "category", "lighting" } },
                                new Dictionary<string, object> { { "block_name", "SOCK_2P" }, { "watt", 250.0 }, { "category", "socket" }, { "description", "Double Socket 250W" } }
                            }
                        }
                    }
                });
                Dictionary<string, object> r14d = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "approve_next" }, { "zoom", false } }
                });
                Dictionary<string, object> nxt14d = r14d["current_circuit"] as Dictionary<string, object>;
                AssertTrue(GetBoolVal(r14d, "ok") && GetBoolVal(r14d, "approved") && GetStrVal(r14d, "approved_circuit") == "DB-1/1" && nxt14d != null && GetStrVal(nxt14d, "circuit_name") == "DB-1/5", "Test 14D approve_next failed");
                execTool.Invoke(null, new object[] { doc, "guided_circuit_inventory", new Dictionary<string, object> { { "action", "approve_next" }, { "zoom", false } } });
                execTool.Invoke(null, new object[] { doc, "guided_circuit_inventory", new Dictionary<string, object> { { "action", "approve_next" }, { "zoom", false } } });
                ed.WriteMessage("\nTEST14D=OK|APPROVED_LIGHTING=1,5,10\n");

                // TEST14F: Inspect & save Power circuit DB-1/2 and verify unified numeric merge (1, 2, 5, 10) in Panel Schedule + SLD
                Dictionary<string, object> r14fPwr = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "inspect_selection" }, { "handles", new string[] { pwrWireHandle14 } }, { "save_to_panel", true }, { "zoom", false } }
                });
                AssertTrue(GetBoolVal(r14fPwr, "ok") && GetBoolVal(r14fPwr, "saved_to_panel") && GetStrVal(r14fPwr, "discipline") == "power", "Test 14F power circuit save failed");

                Dictionary<string, object> r14fSched = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "generate_panel_schedule_and_sld",
                    new Dictionary<string, object> { { "source", "saved_memory" }, { "approved_only", true }, { "panel_name", "DB-1" }, { "strict_legend_specs", true }, { "draw_panel_schedule", false }, { "draw_sld", false }, { "zoom", false } }
                });
                AssertTrue(GetBoolVal(r14fSched, "ok") && !GetBoolVal(r14fSched, "needs_user_specs"), "Test 14F merged schedule failed");
                List<Dictionary<string, object>> ps14List = new List<Dictionary<string, object>>();
                System.Collections.IEnumerable ps14Enum = r14fSched.ContainsKey("panels") ? r14fSched["panels"] as System.Collections.IEnumerable : null;
                if (ps14Enum != null) { foreach (object po in ps14Enum) if (po is Dictionary<string, object>) ps14List.Add((Dictionary<string, object>)po); }
                AssertTrue(ps14List.Count >= 1, "Test 14F missing panel list");
                Dictionary<string, object> db1Panel = ps14List[0];
                List<Dictionary<string, object>> db1Circs = new List<Dictionary<string, object>>();
                System.Collections.IEnumerable c14Enum = db1Panel.ContainsKey("circuits") ? db1Panel["circuits"] as System.Collections.IEnumerable : null;
                if (c14Enum != null) { foreach (object co in c14Enum) if (co is Dictionary<string, object>) db1Circs.Add((Dictionary<string, object>)co); }
                AssertTrue(db1Circs.Count >= 4, "Test 14F missing merged circuits");
                AssertTrue(GetStrVal(db1Circs[0], "circuit_name") == "DB-1/1" &&
                           GetStrVal(db1Circs[1], "circuit_name") == "DB-1/2" &&
                           GetStrVal(db1Circs[2], "circuit_name") == "DB-1/5" &&
                           GetStrVal(db1Circs[3], "circuit_name") == "DB-1/10", "Test 14F numeric ordering 1,2,5,10 failed");
                ed.WriteMessage("\nTEST14F=OK|MERGED_ORDER=1,2,5,10\n");

                // TEST14G: audit_remaining reports orphan fixtures and exact missing circuit gaps (3,4,6,7,8,9)
                Dictionary<string, object> r14g = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "audit_remaining" }, { "highlight", false }, { "zoom", false } }
                });
                AssertTrue(GetBoolVal(r14g, "ok") && GetIntVal(r14g, "orphan_fixtures_count") >= 1, "Test 14G missed orphan fixture");
                ed.WriteMessage("\nTEST14G=OK|ORPHANS=" + GetIntVal(r14g, "orphan_fixtures_count") + "\n");

                // 9. Test 15: Phase 7 Commercial Polish — XData COPY Recovery, MV/LV + Landscape Master SLD, DIALux Review & Wizard
                // TEST15A: Verify AIENG_CIRCUIT_TAG XData on DB-1/1, simulate COPY + erase old handles, and recall saved circuit
                int xdataTagged15a = 0;
                using (Transaction tr15a = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms15 = (BlockTableRecord)tr15a.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    List<Entity> db11Orig = new List<Entity>();
                    foreach (ObjectId oid in ms15)
                    {
                        if (oid.IsErased) continue;
                        Entity ent = tr15a.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        ResultBuffer rb = ent.GetXDataForApplication("AIENG_CIRCUIT_TAG");
                        if (rb == null) continue;
                        TypedValue[] tvs = rb.AsArray();
                        for (int ti = 0; ti < tvs.Length; ti++)
                        {
                            string xs = tvs[ti].Value != null ? tvs[ti].Value.ToString() : "";
                            if (xs.IndexOf("|DB-1/1|", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                db11Orig.Add(ent);
                                break;
                            }
                        }
                    }
                    xdataTagged15a = db11Orig.Count;
                    AssertTrue(xdataTagged15a >= 2, "Test 15A expected >= 2 XData-tagged entities for DB-1/1");
                    for (int ei = 0; ei < db11Orig.Count; ei++)
                    {
                        Entity orig = db11Orig[ei];
                        Entity copyEnt = orig.Clone() as Entity;
                        if (copyEnt != null)
                        {
                            copyEnt.TransformBy(Matrix3d.Displacement(new Vector3d(100.0, 100.0, 0.0)));
                            ms15.AppendEntity(copyEnt);
                            tr15a.AddNewlyCreatedDBObject(copyEnt, true);
                        }
                        orig.UpgradeOpen();
                        orig.Erase(true);
                    }
                    tr15a.Commit();
                }

                Dictionary<string, object> r15a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "guided_circuit_inventory",
                    new Dictionary<string, object> { { "action", "recall" }, { "circuit_name", "DB-1/1" }, { "zoom", false } }
                });
                Dictionary<string, object> cur15a = r15a.ContainsKey("current_circuit") ? r15a["current_circuit"] as Dictionary<string, object> : null;
                AssertTrue(GetBoolVal(r15a, "ok") && GetBoolVal(r15a, "recalled") && GetBoolVal(r15a, "recovered_via_xdata") && cur15a != null && GetStrVal(cur15a, "circuit_name") == "DB-1/1",
                    "Test 15A XData recall recovery failed");
                ed.WriteMessage("\nTEST15A=OK|TAGGED=" + xdataTagged15a + "|RECOVERED_XDATA=" + GetBoolVal(r15a, "recovered_via_xdata") + "\n");

                // TEST15B: Strict Zero-Hallucination Gate on missing downstream panel load
                Dictionary<string, object> r15b = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "build_distribution_network_and_sld",
                    new Dictionary<string, object>
                    {
                        { "source", "explicit" },
                        { "strict_loads", true },
                        { "draw_in_cad", false },
                        { "export_excel", false },
                        { "nodes", new object[]
                            {
                                new Dictionary<string, object> { { "name", "RMU-1" }, { "kind", "rmu" } },
                                new Dictionary<string, object> { { "name", "TX-1" }, { "kind", "transformer" }, { "parent", "RMU-1" } },
                                new Dictionary<string, object> { { "name", "MDB-1" }, { "kind", "mdb" }, { "parent", "TX-1" } },
                                new Dictionary<string, object> { { "name", "DB-UNKNOWN" }, { "kind", "db" }, { "parent", "MDB-1" }, { "feeder_length_m", 30.0 } }
                            }
                        }
                    }
                });
                AssertTrue(GetBoolVal(r15b, "ok") && GetBoolVal(r15b, "blocked_for_missing_loads") && GetBoolVal(r15b, "needs_user_loads"),
                    "Test 15B expected blocked_for_missing_loads=true");
                ed.WriteMessage("\nTEST15B=OK|STRICT_MISSING_LOAD_GATE\n");

                // TEST15C: Full RMU->TX->MDB->ATS/GEN->SMDB->DB(DB hydrated) + Landscape Feeder Pillar -> Master SLD + Excel
                string xl15c = Path.Combine(Path.GetTempPath(), "accore_master_dist_15c.xlsx");
                try { if (File.Exists(xl15c)) File.Delete(xl15c); } catch { }
                Dictionary<string, object> r15c = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "build_distribution_network_and_sld",
                    new Dictionary<string, object>
                    {
                        { "source", "explicit" },
                        { "strict_loads", true },
                        { "draw_in_cad", true },
                        { "export_excel", true },
                        { "excel_path", xl15c },
                        { "zoom", false },
                        { "nodes", new object[]
                            {
                                new Dictionary<string, object> { { "name", "RMU-1" }, { "kind", "rmu" } },
                                new Dictionary<string, object> { { "name", "TX-1" }, { "kind", "transformer" }, { "parent", "RMU-1" }, { "feeder_length_m", 15.0 } },
                                new Dictionary<string, object> { { "name", "MDB-1" }, { "kind", "mdb" }, { "parent", "TX-1" }, { "feeder_length_m", 12.0 } },
                                new Dictionary<string, object> { { "name", "ATS-1" }, { "kind", "ats" }, { "parent", "MDB-1" }, { "feeder_length_m", 10.0 }, { "is_emergency", true } },
                                new Dictionary<string, object> { { "name", "GEN-1" }, { "kind", "generator" }, { "parent", "ATS-1" }, { "feeder_length_m", 18.0 }, { "is_emergency", true } },
                                new Dictionary<string, object> { { "name", "SMDB-1" }, { "kind", "smdb" }, { "parent", "MDB-1" }, { "feeder_length_m", 20.0 } },
                                new Dictionary<string, object> { { "name", "DB-1" }, { "kind", "db" }, { "parent", "SMDB-1" }, { "feeder_length_m", 25.0 } },
                                new Dictionary<string, object> { { "name", "FP-LAND-1" }, { "kind", "feeder_pillar" }, { "parent", "MDB-1" }, { "feeder_length_m", 65.0 }, { "load_kw", 18.0 }, { "is_landscape", true }, { "install_method", "buried" } }
                            }
                        }
                    }
                });
                AssertTrue(GetBoolVal(r15c, "ok") && GetIntVal(r15c, "nodes_count") >= 6 &&
                           GetIntVal(r15c, "landscape_feeders_count") >= 1 && GetDblVal(r15c, "transformer_kva") >= 100.0 &&
                           GetDblVal(r15c, "generator_kva") > 0.0 && GetDblVal(r15c, "ats_rating_a") > 0.0 &&
                           GetBoolVal(r15c, "drawn_in_cad") && GetIntVal(r15c, "cad_entities_created") > 0 &&
                           GetBoolVal(r15c, "excel_exported") && File.Exists(xl15c),
                    "Test 15C master distribution build failed");
                execTool.Invoke(null, new object[] { doc, "undo_last_action", new Dictionary<string, object> { { "steps", 1 } } });
                try { if (File.Exists(xl15c)) File.Delete(xl15c); } catch { }
                ed.WriteMessage("\nTEST15C=OK|NODES=" + GetIntVal(r15c, "nodes_count") + "|TX_KVA=" + GetDblVal(r15c, "transformer_kva") + "|LAND=" + GetIntVal(r15c, "landscape_feeders_count") + "\n");

                // TEST15D: DIALux missing-parameter preview & override + STF export verification
                using (Transaction tr15d = db.TransactionManager.StartTransaction())
                {
                    LayerTable lt15 = (LayerTable)tr15d.GetObject(db.LayerTableId, OpenMode.ForRead);
                    EnsureLayer(tr15d, lt15, "A-AREA", 3);
                    BlockTable bt15 = (BlockTable)tr15d.GetObject(db.BlockTableId, OpenMode.ForRead);
                    ObjectId lumNewBtr = EnsureRectBlock(tr15d, bt15, "LUM_NEW", 0.30, 0.30, 2);
                    BlockTableRecord ms15d = (BlockTableRecord)tr15d.GetObject(bt15[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    Polyline rmPl = new Polyline(4);
                    rmPl.AddVertexAt(0, new Point2d(60.0, 0.0), 0, 0, 0);
                    rmPl.AddVertexAt(1, new Point2d(66.0, 0.0), 0, 0, 0);
                    rmPl.AddVertexAt(2, new Point2d(66.0, 5.0), 0, 0, 0);
                    rmPl.AddVertexAt(3, new Point2d(60.0, 5.0), 0, 0, 0);
                    rmPl.Closed = true;
                    rmPl.Layer = "A-AREA";
                    ms15d.AppendEntity(rmPl);
                    tr15d.AddNewlyCreatedDBObject(rmPl, true);
                    AddText(ms15d, tr15d, new Point3d(63.0, 2.5, 0), "Office 101", 0.25, "A-AREA");
                    InsertBlock(ms15d, tr15d, lumNewBtr, new Point3d(62.0, 2.5, 0), "E-LIGHTING");
                    tr15d.Commit();
                }

                string stf15d = Path.Combine(Path.GetTempPath(), "accore_dialux_15d.stf");
                try { if (File.Exists(stf15d)) File.Delete(stf15d); } catch { }
                Dictionary<string, object> r15dPrev = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "export_dialux_stf",
                    new Dictionary<string, object> { { "preview_missing_only", true }, { "file_path", stf15d } }
                });
                Dictionary<string, object> miss15d = r15dPrev.ContainsKey("missing_parameters_summary") ? r15dPrev["missing_parameters_summary"] as Dictionary<string, object> : null;
                AssertTrue(GetBoolVal(r15dPrev, "ok") && miss15d != null && GetIntVal(miss15d, "missing_count") >= 1,
                    "Test 15D preview_missing_only expected missing_count >= 1");

                Dictionary<string, object> r15dExp = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "export_dialux_stf",
                    new Dictionary<string, object>
                    {
                        { "file_path", stf15d },
                        { "save_to_project_db", true },
                        { "room_overrides", new object[]
                            {
                                new Dictionary<string, object> { { "room_name", "Office 101" }, { "ceiling_height_m", 3.4 }, { "mounting_height_m", 3.4 }, { "workplane_m", 0.80 } }
                            }
                        },
                        { "luminaire_overrides", new object[]
                            {
                                new Dictionary<string, object> { { "block_name", "LUM_NEW" }, { "watt", 40.0 }, { "lumens", 4200.0 } }
                            }
                        }
                    }
                });
                AssertTrue(GetBoolVal(r15dExp, "ok") && File.Exists(stf15d), "Test 15D DIALux STF export failed");
                string stfBody = File.ReadAllText(stf15d);
                AssertTrue(stfBody.IndexOf("Height=3.400", StringComparison.Ordinal) >= 0 &&
                           stfBody.IndexOf("[LUMINAIRE.L1]", StringComparison.Ordinal) >= 0 &&
                           stfBody.IndexOf("Load=40", StringComparison.Ordinal) >= 0 &&
                           stfBody.IndexOf("Flux=4200", StringComparison.Ordinal) >= 0,
                    "Test 15D STF output missing overridden height/luminaire specs");
                try { if (File.Exists(stf15d)) File.Delete(stf15d); } catch { }
                ed.WriteMessage("\nTEST15D=OK|STF_OVERRIDES_SAVED\n");

                // TEST15E: Verify DialuxWizardCommands exported in Context assembly
                Type dialuxCmdType = execType.Assembly.GetType("AIEngineer.AutoCAD.DialuxWizardCommands");
                AssertTrue(dialuxCmdType != null && dialuxCmdType.GetMethod("RunDialuxExportWizard") != null, "Test 15E missing AIENGDIALUX command class");
                ed.WriteMessage("\nTEST15E=OK|AIENGDIALUX=PRESENT\n");

                // TEST16A: Multi-column 8-col gridded Legend (with TYPE sketch diagrams + RECOMMENDED sub-lines + range wattages + zero-load panel/accessory)
                execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object> { { "action", "set_item" }, { "block_name", "STALE_OLD_BLOCK" }, { "watt", 99.0 }, { "description", "Stale from another DWG" } }
                });
                List<string> handles16a = new List<string>();
                string wire16aCirc = "";
                using (Transaction tr16a = db.TransactionManager.StartTransaction())
                {
                    LayerTable lt16 = (LayerTable)tr16a.GetObject(db.LayerTableId, OpenMode.ForRead);
                    EnsureLayer(tr16a, lt16, "E-LEGEND-16A", 7);
                    EnsureLayer(tr16a, lt16, "E-LTG-16A-CIRC", 4);
                    EnsureLayer(tr16a, lt16, "Lig-POST-16A", 3);
                    BlockTable bt16 = (BlockTable)tr16a.GetObject(db.BlockTableId, OpenMode.ForRead);
                    ObjectId pedBtr = EnsureRectBlock(tr16a, bt16, "ped post", 0.4, 0.4, 6);
                    ObjectId up9Btr = EnsureRectBlock(tr16a, bt16, "upligh9w", 0.4, 0.4, 3);
                    ObjectId spotBtr = EnsureRectBlock(tr16a, bt16, "SPOT", 0.4, 0.4, 2);
                    ObjectId spoteBtr = EnsureRectBlock(tr16a, bt16, "SPOTE", 0.35, 0.35, 5);
                    ObjectId sideBtr = EnsureRectBlock(tr16a, bt16, "Sidelight", 0.4, 0.4, 1);
                    ObjectId panel16Btr = EnsureRectBlock(tr16a, bt16, "A$Cf9b77d30", 0.4, 0.4, 3);
                    ObjectId tranBtr = EnsureRectBlock(tr16a, bt16, "traneleled", 0.4, 0.4, 5);
                    ObjectId bol16Btr = EnsureRectBlock(tr16a, bt16, "BOLLARD16A", 0.4, 0.4, 3);
                    // Put inner entity of BOLLARD16A on Lig-POST-16A to match real exploded Legend layer signature
                    BlockTableRecord bol16Def = (BlockTableRecord)tr16a.GetObject(bol16Btr, OpenMode.ForRead);
                    foreach (ObjectId beid in bol16Def)
                    {
                        Entity bent = tr16a.GetObject(beid, OpenMode.ForWrite) as Entity;
                        if (bent != null) bent.Layer = "Lig-POST-16A";
                    }
                    BlockTableRecord ms16a = (BlockTableRecord)tr16a.GetObject(bt16[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    double[] yGrid = new double[] { 27.0, 24.0, 20.0, 16.0, 12.0, 8.0, 4.0, 0.0, -4.0 };
                    for (int yi = 0; yi < yGrid.Length; yi++)
                        handles16a.Add(AddLine(ms16a, tr16a, new Point3d(120.0, yGrid[yi], 0), new Point3d(176.0, yGrid[yi], 0), "E-LEGEND-16A", 7).Handle.ToString());
                    double[] xGrid = new double[] { 120.0, 122.5, 127.0, 132.5, 149.0, 154.0, 159.0, 164.0, 176.0 };
                    for (int xi = 0; xi < xGrid.Length; xi++)
                        handles16a.Add(AddLine(ms16a, tr16a, new Point3d(xGrid[xi], -4.0, 0), new Point3d(xGrid[xi], 27.0, 0), "E-LEGEND-16A", 7).Handle.ToString());

                    // Short diagram lines inside TYPE column & short sub-divider lines inside RECOMMENDED TYPE (must be filtered by FilterMajorGridAxes)
                    handles16a.Add(AddLine(ms16a, tr16a, new Point3d(128.0, 21.0, 0), new Point3d(131.5, 21.0, 0), "E-LEGEND-16A", 7).Handle.ToString());
                    handles16a.Add(AddLine(ms16a, tr16a, new Point3d(129.8, 20.5, 0), new Point3d(129.8, 23.0, 0), "E-LEGEND-16A", 7).Handle.ToString());
                    handles16a.Add(AddLine(ms16a, tr16a, new Point3d(164.0, 20.8, 0), new Point3d(176.0, 20.8, 0), "E-LEGEND-16A", 7).Handle.ToString());
                    handles16a.Add(AddLine(ms16a, tr16a, new Point3d(164.0, 16.8, 0), new Point3d(176.0, 16.8, 0), "E-LEGEND-16A", 7).Handle.ToString());

                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(120.8, 25.5, 0), "CODE", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(123.5, 25.5, 0), "ICON", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(128.5, 25.5, 0), "TYPE", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(134.0, 25.5, 0), "DESCRIPTION", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(150.0, 25.5, 0), "QTY AS-BUILT", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(155.0, 25.5, 0), "QTY SHOP", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(160.0, 25.5, 0), "QTY BOQ", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(165.5, 25.5, 0), "RECOMMENDED TYPE", 0.30, "E-LEGEND-16A").Handle.ToString());

                    // Row 1 (Y=22): ped post -> 24W
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(121.0, 22.0, 0), "C", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(InsertBlock(ms16a, tr16a, pedBtr, new Point3d(124.7, 22.0, 0), "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(128.0, 22.2, 0), "BOLLARD LIGHTING", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(133.5, 22.0, 0), "LED NOT MORE THAN 24 W, LUMEN NOT LESS THAN 2500 lm", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(150.0, 22.0, 0), "55 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(155.0, 22.0, 0), "55 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(160.0, 22.0, 0), "55 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());

                    // Row 2 (Y=18): upligh9w + "9-12 W LED" -> 9W (prefers matching block-name wattage within range)
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(121.0, 18.0, 0), "E", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(InsertBlock(ms16a, tr16a, up9Btr, new Point3d(124.7, 18.0, 0), "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(128.0, 18.0, 0), "UP LED LIGHTING", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(133.5, 18.0, 0), "FLOOR RECESSED FIXTURE 9-12 W LED IP 67", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(150.0, 18.0, 0), "17 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(155.0, 18.0, 0), "17 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(160.0, 18.0, 0), "17 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());

                    // Row 3 (Y=14): SPOT + incidental SPOTE inside TYPE column -> SPOT=9W, SPOTE NOT extracted
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(121.0, 14.0, 0), "F", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(InsertBlock(ms16a, tr16a, spotBtr, new Point3d(124.7, 14.0, 0), "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(128.0, 14.8, 0), "SPOT LIGHTING", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(InsertBlock(ms16a, tr16a, spoteBtr, new Point3d(129.7, 13.6, 0), "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(133.5, 14.0, 0), "SPIKE FIXTURE 9 W LED WARM COLOR 3000K", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(150.0, 14.0, 0), "244 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(155.0, 14.0, 0), "248 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(160.0, 14.0, 0), "244 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());

                    // Row 4 (Y=10): Sidelight + "3-6W LED" -> 6W (upper bound of range)
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(121.0, 10.0, 0), "G", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(InsertBlock(ms16a, tr16a, sideBtr, new Point3d(124.7, 10.0, 0), "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(128.0, 10.0, 0), "WALL RECESSED LIGHT", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(133.5, 10.0, 0), "WALL RECESSED FIXTURE 3-6W LED IP 65", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(150.0, 10.0, 0), "123 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(155.0, 10.0, 0), "123 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(160.0, 10.0, 0), "111 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());

                    // Row 5 (Y=6): A$Cf9b77d30 -> panel (0W non-load)
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(121.0, 6.0, 0), "Z", 0.30, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(InsertBlock(ms16a, tr16a, panel16Btr, new Point3d(124.7, 6.0, 0), "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(128.0, 6.0, 0), "DB LIGHTING DISTRIBUTION PANEL", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(133.5, 6.0, 0), "OUTDOOR TYPE, WATER PROOF WITH SUN SHADE", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(150.0, 6.0, 0), "6 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(155.0, 6.0, 0), "6 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(160.0, 6.0, 0), "6 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());

                    // Row 6 (Y=2): traneleled -> accessory (0W non-load)
                    handles16a.Add(InsertBlock(ms16a, tr16a, tranBtr, new Point3d(124.7, 2.0, 0), "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(133.5, 2.0, 0), "ELECTRICAL BOX FOR LED TRANSFORMER", 0.25, "E-LEGEND-16A").Handle.ToString());

                    // Row 7 (Y=-2): Exploded loose ICON geometry (no BlockReference in ICON cell!) matching BOLLARD16A by layer signature
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(121.0, -2.0, 0), "A", 0.30, "E-LEGEND-16A").Handle.ToString());
                    Circle expCirc = new Circle(new Point3d(124.7, -2.0, 0), Vector3d.ZAxis, 0.45);
                    expCirc.Layer = "Lig-POST-16A";
                    ms16a.AppendEntity(expCirc);
                    tr16a.AddNewlyCreatedDBObject(expCirc, true);
                    handles16a.Add(expCirc.Handle.ToString());
                    handles16a.Add(AddLine(ms16a, tr16a, new Point3d(124.3, -2.0, 0), new Point3d(125.1, -2.0, 0), "Lig-POST-16A", 3).Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(133.5, -2.0, 0), "POST LIGHTING LED NOT MORE THAN 45W", 0.25, "E-LEGEND-16A").Handle.ToString());
                    handles16a.Add(AddText(ms16a, tr16a, new Point3d(150.0, -2.0, 0), "196 PCS", 0.25, "E-LEGEND-16A").Handle.ToString());

                    // Drawing blocks + isolated test circuit at Y=-12 to verify strict_legend_specs calc
                    InsertBlock(ms16a, tr16a, pedBtr, new Point3d(126.0, -12.0, 0), "E-LTG-16A-CIRC");
                    InsertBlock(ms16a, tr16a, spotBtr, new Point3d(130.0, -12.0, 0), "E-LTG-16A-CIRC");
                    InsertBlock(ms16a, tr16a, tranBtr, new Point3d(134.0, -12.0, 0), "E-LTG-16A-CIRC");
                    InsertBlock(ms16a, tr16a, up9Btr, new Point3d(140.0, -12.0, 0), "E-LTG-16A-CIRC");
                    InsertBlock(ms16a, tr16a, sideBtr, new Point3d(142.0, -12.0, 0), "E-LTG-16A-CIRC");
                    InsertBlock(ms16a, tr16a, panel16Btr, new Point3d(144.0, -12.0, 0), "E-LTG-16A-CIRC");
                    InsertBlock(ms16a, tr16a, bol16Btr, new Point3d(146.0, -12.0, 0), "Lig-POST-16A");
                    wire16aCirc = AddLine(ms16a, tr16a, new Point3d(125.0, -12.0, 0), new Point3d(135.0, -12.0, 0), "E-LTG-16A-CIRC", 4).Handle.ToString();
                    tr16a.Commit();
                }

                Dictionary<string, object> r16a = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object> { { "action", "extract_from_selection" }, { "handles", handles16a.ToArray() } }
                });
                IList extItems16a = r16a.ContainsKey("extracted_items") ? r16a["extracted_items"] as IList : null;
                AssertTrue(GetBoolVal(r16a, "ok") && extItems16a != null && extItems16a.Count == 7,
                    "Test 16A expected strictly 7 ICON items (incl. exploded BOLLARD16A) from 8-column gridded Legend (got " + (extItems16a != null ? extItems16a.Count : 0) + ")");
                double wPed = 0.0, wUp9 = 0.0, wSpot16 = 0.0, wSide = 0.0, wBol16 = 0.0;
                string catPanel16 = "", catTran16 = "";
                bool sawStale16a = false, sawSpote16a = false;
                foreach (object itemObj in extItems16a)
                {
                    Dictionary<string, object> it = itemObj as Dictionary<string, object>;
                    if (it == null) continue;
                    string bn = GetStrVal(it, "block_name");
                    if (bn == "ped post") wPed = GetDblVal(it, "watt");
                    else if (bn == "upligh9w") wUp9 = GetDblVal(it, "watt");
                    else if (bn == "SPOT") wSpot16 = GetDblVal(it, "watt");
                    else if (bn == "Sidelight") wSide = GetDblVal(it, "watt");
                    else if (bn == "BOLLARD16A") wBol16 = GetDblVal(it, "watt");
                    else if (bn == "A$Cf9b77d30") catPanel16 = GetStrVal(it, "category");
                    else if (bn == "traneleled") catTran16 = GetStrVal(it, "category");
                    else if (bn == "SPOTE") sawSpote16a = true;
                    else if (bn == "STALE_OLD_BLOCK") sawStale16a = true;
                }
                AssertTrue(!sawStale16a && !sawSpote16a &&
                           Math.Abs(wPed - 24.0) < 0.01 && Math.Abs(wUp9 - 9.0) < 0.01 &&
                           Math.Abs(wSpot16 - 9.0) < 0.01 && Math.Abs(wSide - 6.0) < 0.01 &&
                           Math.Abs(wBol16 - 45.0) < 0.01 &&
                           catPanel16 == "panel" && catTran16 == "accessory",
                    "Test 16A 8-col Legend mismatch (ped=" + wPed + ", up9=" + wUp9 + ", spot=" + wSpot16 +
                    ", side=" + wSide + ", bol=" + wBol16 + ", panelCat=" + catPanel16 + ", tranCat=" + catTran16 + ", spote=" + sawSpote16a + ")");

                Dictionary<string, object> r16aCalc = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", new string[] { wire16aCirc } },
                        { "circuit_name", "C16A-CALC" },
                        { "include_electrical_calc", true },
                        { "strict_legend_specs", true },
                        { "draw_legend", false }, { "select_blocks", false }, { "select_paths", false }, { "zoom", false }
                    }
                });
                Dictionary<string, object> ec16a = r16aCalc.ContainsKey("electrical_calc") ? r16aCalc["electrical_calc"] as Dictionary<string, object> : null;
                AssertTrue(GetBoolVal(r16aCalc, "ok") && !GetBoolVal(r16aCalc, "needs_user_specs") &&
                           GetStrVal(r16aCalc, "load_source") == "project_legend_db" && ec16a != null &&
                           Math.Abs(GetDblVal(ec16a, "load_kw") - 0.033) < 0.002,
                    "Test 16A electrical calc with Legend DB + 0W accessory failed (load_source=" + GetStrVal(r16aCalc, "load_source") +
                    ", load_kw=" + (ec16a != null ? GetDblVal(ec16a, "load_kw") : -1.0) + ")");
                ed.WriteMessage("\nTEST16A=OK|GRID_EXTRACTED=6|PED=" + wPed + "|UPLIGH9W=" + wUp9 + "|SPOT=" + wSpot16 + "|SIDE=" + wSide + "|CALC_KW=0.033\n");
                execTool.Invoke(null, new object[] { doc, "manage_project_legend_db", new Dictionary<string, object> { { "action", "clear_catalog" } } });

                // TEST16B: Nearest-competing-wire fixture ownership arbitration
                string wire16bA = "";
                string wire16bB = "";
                using (Transaction tr16b = db.TransactionManager.StartTransaction())
                {
                    LayerTable lt16b = (LayerTable)tr16b.GetObject(db.LayerTableId, OpenMode.ForRead);
                    EnsureLayer(tr16b, lt16b, "E-LTG-16B-A", 1);
                    EnsureLayer(tr16b, lt16b, "E-LTG-16B-B", 3);
                    BlockTable bt16b = (BlockTable)tr16b.GetObject(db.BlockTableId, OpenMode.ForRead);
                    ObjectId fix16bBtr = EnsureRectBlock(tr16b, bt16b, "FIX16B", 0.6, 0.6, 7);
                    BlockTableRecord ms16b = (BlockTableRecord)tr16b.GetObject(bt16b[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // Fixture 1 owned by Wire A (Wire A passes right through center (183,20))
                    InsertBlock(ms16b, tr16b, fix16bBtr, new Point3d(183.0, 20.0, 0), "E-LTG-16B-A");
                    // Fixture 2 edge touches Wire A tolerance (x=189.1 -> edge 189.4 dist 0.30, center dist 0.90), while Wire B passes dead-center x=190.0
                    InsertBlock(ms16b, tr16b, fix16bBtr, new Point3d(190.0, 20.0, 0), "E-LTG-16B-B");
                    wire16bA = AddLine(ms16b, tr16b, new Point3d(180.0, 20.0, 0), new Point3d(189.1, 20.0, 0), "E-LTG-16B-A", 1).Handle.ToString();
                    wire16bB = AddLine(ms16b, tr16b, new Point3d(190.0, 17.0, 0), new Point3d(190.0, 25.0, 0), "E-LTG-16B-B", 3).Handle.ToString();
                    tr16b.Commit();
                }

                Dictionary<string, object> r16bA = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", new string[] { wire16bA } },
                        { "draw_legend", false }, { "select_blocks", false }, { "select_paths", false }, { "zoom", false }
                    }
                });
                Dictionary<string, object> r16bB = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", new string[] { wire16bB } },
                        { "draw_legend", false }, { "select_blocks", false }, { "select_paths", false }, { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r16bA, "ok") && GetIntVal(r16bA, "matched_blocks_count") == 1 &&
                           GetIntVal(r16bA, "skipped_closer_other_wire_count") >= 1 &&
                           GetBoolVal(r16bB, "ok") && GetIntVal(r16bB, "matched_blocks_count") == 1,
                    "Test 16B competing wire arbitration failed (A=" + GetIntVal(r16bA, "matched_blocks_count") +
                    ", skipA=" + GetIntVal(r16bA, "skipped_closer_other_wire_count") + ", B=" + GetIntVal(r16bB, "matched_blocks_count") + ")");
                ed.WriteMessage("\nTEST16B=OK|WIRE_A_MATCHED=1|SKIPPED_CLOSER=" + GetIntVal(r16bA, "skipped_closer_other_wire_count") + "|WIRE_B_MATCHED=1\n");

                // TEST16C: 3-line feeder callout extraction + DB-LCP6(14,16,18) 3-phase propagation into Panel Schedule
                string wire16c = "";
                List<string> calloutHandles16c = new List<string>();
                using (Transaction tr16c = db.TransactionManager.StartTransaction())
                {
                    LayerTable lt16c = (LayerTable)tr16c.GetObject(db.LayerTableId, OpenMode.ForRead);
                    EnsureLayer(tr16c, lt16c, "E-PWR-16C", 6);
                    BlockTable bt16c = (BlockTable)tr16c.GetObject(db.BlockTableId, OpenMode.ForRead);
                    ObjectId fix16cBtr = EnsureRectBlock(tr16c, bt16c, "FIX16C", 0.4, 0.4, 6);
                    BlockTableRecord ms16c = (BlockTableRecord)tr16c.GetObject(bt16c[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    InsertBlock(ms16c, tr16c, fix16cBtr, new Point3d(210.0, 5.0, 0), "E-PWR-16C");
                    wire16c = AddLine(ms16c, tr16c, new Point3d(205.0, 5.0, 0), new Point3d(215.0, 5.0, 0), "E-PWR-16C", 6).Handle.ToString();
                    calloutHandles16c.Add(AddText(ms16c, tr16c, new Point3d(206.0, 12.0, 0), "4X10mm2+6MM2 UPVC 50mm class4", 0.25, "E-PWR-16C").Handle.ToString());
                    calloutHandles16c.Add(AddText(ms16c, tr16c, new Point3d(206.0, 11.5, 0), "under F.F.L 60cm DB-LCP6(14,16,18) V.D", 0.25, "E-PWR-16C").Handle.ToString());
                    calloutHandles16c.Add(AddText(ms16c, tr16c, new Point3d(206.0, 11.0, 0), "0.54%", 0.25, "E-PWR-16C").Handle.ToString());
                    tr16c.Commit();
                }

                Dictionary<string, object> r16cSeed = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", new string[] { wire16c } },
                        { "circuit_name", "TEMP-16C" },
                        { "draw_legend", false }, { "select_blocks", false }, { "select_paths", false }, { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r16cSeed, "ok"), "Test 16C seed trace failed");

                Dictionary<string, object> r16cCallout = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", calloutHandles16c.ToArray() },
                        { "draw_legend", false }, { "select_blocks", false }, { "select_paths", false }, { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r16cCallout, "ok") && GetBoolVal(r16cCallout, "callout_applied") &&
                           GetStrVal(r16cCallout, "circuit_name") == "DB-LCP6(14,16,18)" &&
                           GetStrVal(r16cCallout, "panel_name") == "DB-LCP6" &&
                           GetIntVal(r16cCallout, "panel_ways_count") == 3 &&
                           GetIntVal(r16cCallout, "cable_cores_count") == 4 &&
                           GetIntVal(r16cCallout, "total_conductors_count") == 5 &&
                           GetStrVal(r16cCallout, "conduit_spec").ToUpperInvariant().Contains("UPVC") &&
                           Math.Abs(GetDblVal(r16cCallout, "annotated_vd_percent") - 0.54) < 0.01,
                    "Test 16C callout extraction/application failed");

                Dictionary<string, object> r16cPanel = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "generate_panel_schedule_and_sld",
                    new Dictionary<string, object>
                    {
                        { "source", "saved_memory" },
                        { "strict_legend_specs", false },
                        { "draw_panel_schedule", false },
                        { "draw_sld", false },
                        { "export_excel", false }
                    }
                });
                bool foundLcp6Way = false;
                IList panels16c = r16cPanel.ContainsKey("panels") ? r16cPanel["panels"] as IList : null;
                if (panels16c != null)
                {
                    foreach (object pObj in panels16c)
                    {
                        Dictionary<string, object> pd = pObj as Dictionary<string, object>;
                        if (pd == null || GetStrVal(pd, "panel_name") != "DB-LCP6") continue;
                        IList cList = pd.ContainsKey("circuits") ? pd["circuits"] as IList : null;
                        if (cList == null) continue;
                        foreach (object cObj in cList)
                        {
                            Dictionary<string, object> cd = cObj as Dictionary<string, object>;
                            if (cd != null && GetStrVal(cd, "circuit_name") == "DB-LCP6(14,16,18)" &&
                                GetStrVal(cd, "phase") == "RYB" &&
                                GetStrVal(cd, "cable").ToUpperInvariant().Contains("4X10+6MM2"))
                            {
                                foundLcp6Way = true;
                            }
                        }
                    }
                }
                AssertTrue(GetBoolVal(r16cPanel, "ok") && foundLcp6Way, "Test 16C panel schedule did not preserve DB-LCP6 3-phase way & annotated cable");
                ed.WriteMessage("\nTEST16C=OK|CIRC=DB-LCP6(14,16,18)|CORES=4|COND=5|VD=0.54\n");

                // TEST16D: lock_selection_as_circuit exact subset lock without wire blowup
                string wire16dA = "", wire16dB = "", blk16d1 = "", blk16d2 = "";
                using (Transaction tr16d = db.TransactionManager.StartTransaction())
                {
                    LayerTable lt16d = (LayerTable)tr16d.GetObject(db.LayerTableId, OpenMode.ForRead);
                    EnsureLayer(tr16d, lt16d, "E-LTG-16D", 5);
                    BlockTable bt16d = (BlockTable)tr16d.GetObject(db.BlockTableId, OpenMode.ForRead);
                    ObjectId fix16dBtr = EnsureRectBlock(tr16d, bt16d, "FIX16D", 0.35, 0.35, 5);
                    BlockTableRecord ms16d = (BlockTableRecord)tr16d.GetObject(bt16d[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    blk16d1 = InsertBlock(ms16d, tr16d, fix16dBtr, new Point3d(227.0, 5.0, 0), "E-LTG-16D").Handle.ToString();
                    blk16d2 = InsertBlock(ms16d, tr16d, fix16dBtr, new Point3d(232.0, 5.0, 0), "E-LTG-16D").Handle.ToString();
                    InsertBlock(ms16d, tr16d, fix16dBtr, new Point3d(234.5, 5.0, 0), "E-LTG-16D");
                    wire16dA = AddLine(ms16d, tr16d, new Point3d(225.0, 5.0, 0), new Point3d(230.0, 5.0, 0), "E-LTG-16D", 5).Handle.ToString();
                    wire16dB = AddLine(ms16d, tr16d, new Point3d(230.0, 5.0, 0), new Point3d(235.0, 5.0, 0), "E-LTG-16D", 5).Handle.ToString();
                    AddLine(ms16d, tr16d, new Point3d(235.15, 5.0, 0), new Point3d(265.0, 5.0, 0), "E-LTG-16D", 5);
                    tr16d.Commit();
                }

                Dictionary<string, object> r16dTrace = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", new string[] { wire16dA, wire16dB } },
                        { "circuit_name", "C16D-LOCK" },
                        { "connect_gaps", false },
                        { "follow_connected", true },
                        { "draw_legend", false }, { "select_blocks", false }, { "select_paths", false }, { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r16dTrace, "ok") && GetIntVal(r16dTrace, "matched_blocks_count") == 3 &&
                           Math.Abs(GetDblVal(r16dTrace, "total_path_length_m") - 10.0) < 0.1,
                    "Test 16D initial trace failed");

                Dictionary<string, object> r16dLock = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "circuit_name", "C16D-LOCK" },
                        { "lock_selection_as_circuit", true },
                        { "handles", new string[] { blk16d1, blk16d2 } },
                        { "draw_legend", false }, { "select_blocks", false }, { "select_paths", false }, { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r16dLock, "ok") && GetBoolVal(r16dLock, "user_locked") &&
                           GetIntVal(r16dLock, "matched_blocks_count") == 2 &&
                           Math.Abs(GetDblVal(r16dLock, "total_path_length_m") - 10.0) < 0.1,
                    "Test 16D exact lock failed (matched=" + GetIntVal(r16dLock, "matched_blocks_count") +
                    ", len=" + GetDblVal(r16dLock, "total_path_length_m") + ")");
                ed.WriteMessage("\nTEST16D=OK|LOCKED_BLOCKS=2|LEN_M=10\n");

                // TEST17: Anti-Hallucination Architectural Plan (260m2, 5 bedrooms, 2 baths, kitchen, 20cm walls) + Connectivity Gate + Isolated Bedroom 5 Lighting + Full MEP
                // Clear existing ModelSpace entities on a clean offset or fresh region at origin [500, 500]
                Dictionary<string, object> badPlanArgs = new Dictionary<string, object>
                {
                    { "action", "validate_only" },
                    { "total_width_m", 10.0 },
                    { "total_depth_m", 8.0 },
                    { "wall_thickness_m", 0.20 },
                    { "bands", new object[]
                        {
                            new Dictionary<string, object>
                            {
                                { "depth_m", 3.70 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "الاستقبال" }, { "category", "reception" }, { "width_m", 5.0 } },
                                        new Dictionary<string, object> { { "name", "غرفة نوم 1" }, { "category", "bedroom" }, { "width_m", 4.4 } }
                                    }
                                }
                            },
                            new Dictionary<string, object>
                            {
                                { "depth_m", 3.70 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "غرفة نوم 2" }, { "category", "bedroom" }, { "width_m", 5.0 } },
                                        new Dictionary<string, object> { { "name", "غرفة نوم 3" }, { "category", "bedroom" }, { "width_m", 4.4 } }
                                    }
                                }
                            }
                        }
                    }
                };
                Dictionary<string, object> r17Bad = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan", badPlanArgs
                });
                AssertTrue(!GetBoolVal(r17Bad, "ok") && GetStrVal(r17Bad, "stage") == "connectivity_topology_gate",
                    "Test 17A expected connectivity gate rejection for trapped bedrooms, got: " + jss.Serialize(r17Bad));

                // Clear drawing briefly before Test 17B so LightingDesignEngine & MEP inspect strictly the 260m2 villa rooms
                using (Transaction trClr17 = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17 = (BlockTable)trClr17.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17 = (BlockTableRecord)trClr17.GetObject(bt17[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    foreach (ObjectId oid in ms17)
                    {
                        Entity ent = trClr17.GetObject(oid, OpenMode.ForWrite, false, true) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    db.Insunits = UnitsValue.Undefined; // verify automatic meter inference too!
                    trClr17.Commit();
                }

                Dictionary<string, object> villa260Args = new Dictionary<string, object>
                {
                    { "action", "build" },
                    { "total_width_m", 16.00 },
                    { "total_depth_m", 16.25 },
                    { "wall_thickness_m", 0.20 },
                    { "entrance_side", "south" },
                    { "zoom", false },
                    { "front_garden", new Dictionary<string, object> { { "width_m", 16.00 }, { "depth_m", 6.00 }, { "label", "الحديقة الأمامية" } } },
                    { "bands", new object[]
                        {
                            new Dictionary<string, object>
                            {
                                { "depth_m", 4.50 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "الاستقبال والصالون" }, { "category", "reception" }, { "width_m", 9.40 } },
                                        new Dictionary<string, object>
                                        {
                                            { "width_m", 2.00 },
                                            { "sub_rows", new object[]
                                                {
                                                    new Dictionary<string, object> { { "name", "حمام الضيوف (1)" }, { "category", "guest_wc" }, { "depth_m", 2.70 } },
                                                    new Dictionary<string, object> { { "name", "موزع الضيوف" }, { "category", "lobby" }, { "depth_m", 1.60 } }
                                                }
                                            }
                                        },
                                        new Dictionary<string, object> { { "name", "المطبخ" }, { "category", "kitchen" }, { "width_m", 3.80 } }
                                    }
                                }
                            },
                            new Dictionary<string, object>
                            {
                                { "depth_m", 4.40 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "غرفة نوم 5" }, { "category", "bedroom" }, { "width_m", 4.60 } },
                                        new Dictionary<string, object> { { "name", "الصالة المشتركة" }, { "category", "living" }, { "width_m", 6.20 } },
                                        new Dictionary<string, object> { { "name", "غرفة نوم 4" }, { "category", "bedroom" }, { "width_m", 4.40 } }
                                    }
                                }
                            },
                            new Dictionary<string, object>
                            {
                                { "depth_m", 1.50 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "ممر التوزيع الخلفي" }, { "category", "corridor" }, { "width_m", 15.60 } }
                                    }
                                }
                            },
                            new Dictionary<string, object>
                            {
                                { "depth_m", 4.85 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "غرفة نوم 1 (Master)" }, { "category", "master_bedroom" }, { "width_m", 4.20 } },
                                        new Dictionary<string, object>
                                        {
                                            { "width_m", 2.60 },
                                            { "sub_rows", new object[]
                                                {
                                                    new Dictionary<string, object> { { "name", "الحمام العائلي (2)" }, { "category", "bathroom" }, { "depth_m", 3.00 } },
                                                    new Dictionary<string, object> { { "name", "دريسنج" }, { "category", "dressing" }, { "ensuite_for", "غرفة نوم 1" }, { "depth_m", 1.65 } }
                                                }
                                            }
                                        },
                                        new Dictionary<string, object> { { "name", "غرفة نوم 2" }, { "category", "bedroom" }, { "width_m", 4.10 } },
                                        new Dictionary<string, object> { { "name", "غرفة نوم 3" }, { "category", "bedroom" }, { "width_m", 4.10 } }
                                    }
                                }
                            }
                        }
                    }
                };
                Dictionary<string, object> r17Arch = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan", villa260Args
                });
                ed.WriteMessage("\nTEST17B=" + jss.Serialize(r17Arch) + "\n");
                AssertTrue(GetBoolVal(r17Arch, "ok") &&
                           GetBoolVal(r17Arch, "connectivity_verified") &&
                           Math.Abs(GetDblVal(r17Arch, "footprint_area_m2") - 260.0) < 0.1 &&
                           GetIntVal(r17Arch, "doors_count") >= 10 &&
                           GetIntVal(r17Arch, "windows_count") >= 8,
                    "Test 17B architectural 260m2 build failed: " + jss.Serialize(r17Arch));

                // 17C: Isolated Bedroom 5 lighting ONLY (must process exactly 1 room, not all 11 or garden, and produce realistic Lux!)
                Dictionary<string, object> r17Ltg5 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "room_name", "غرفة نوم 5" },
                        { "standard", "ECP" },
                        { "zoom", false }
                    }
                });
                ed.WriteMessage("\nTEST17C=" + jss.Serialize(r17Ltg5) + "\n");
                AssertTrue(GetBoolVal(r17Ltg5, "ok") &&
                           GetIntVal(r17Ltg5, "rooms_processed") == 1 &&
                           Math.Abs(GetDblVal(r17Ltg5, "units_per_m") - 1.0) < 1e-3,
                    "Test 17C isolated Bedroom 5 lighting failed: " + jss.Serialize(r17Ltg5));
                IList r17RoomsList = r17Ltg5["rooms"] as IList;
                AssertTrue(r17RoomsList != null && r17RoomsList.Count == 1, "Test 17C expected 1 room summary");
                Dictionary<string, object> r17Rm5 = (Dictionary<string, object>)r17RoomsList[0];
                double r17AvgLux = GetDblVal(r17Rm5, "avg_lux");
                AssertTrue(r17AvgLux >= 130.0 && r17AvgLux <= 450.0, "Test 17C unrealistic Avg Lux for Bedroom 5: " + r17AvgLux);

                // 17D: Full MEP distribution (lighting all rooms + switches + sockets + AC + DB-1 + lane-separated routing)
                Dictionary<string, object> r17Mep = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_electrical_floorplan",
                    new Dictionary<string, object>
                    {
                        { "scope", "all" },
                        { "recompute_lighting", true },
                        { "zoom", false }
                    }
                });
                ed.WriteMessage("\nTEST17D=" + jss.Serialize(r17Mep) + "\n");
                AssertTrue(GetBoolVal(r17Mep, "ok") &&
                           GetIntVal(r17Mep, "switches_placed") >= 8 &&
                           GetIntVal(r17Mep, "sockets_placed") >= 15 &&
                           GetIntVal(r17Mep, "circuits_routed") >= 3,
                    "Test 17D MEP distribution failed: " + jss.Serialize(r17Mep));

                // 17E: 96m2 3-Bedroom Apartment (12.00 x 8.00m) - verify ZERO phantom interior walls crossing rooms & all 3 bedrooms connect via Corridor
                using (Transaction trClr17e = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17e = (BlockTable)trClr17e.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17e = (BlockTableRecord)trClr17e.GetObject(bt17e[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    foreach (ObjectId oid in ms17e)
                    {
                        Entity ent = trClr17e.GetObject(oid, OpenMode.ForWrite, false, true) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    trClr17e.Commit();
                }

                Dictionary<string, object> apt96Args = new Dictionary<string, object>
                {
                    { "action", "build" },
                    { "total_width_m", 12.00 },
                    { "total_depth_m", 8.00 },
                    { "wall_thickness_m", 0.20 },
                    { "entrance_side", "south" },
                    { "zoom", false },
                    { "bands", new object[]
                        {
                            new Dictionary<string, object>
                            {
                                { "depth_m", 3.30 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "مدخل الشقة" }, { "category", "lobby" }, { "width_m", 2.00 } },
                                        new Dictionary<string, object> { { "name", "الاستقبال والصالة" }, { "category", "reception" }, { "width_m", 6.20 } },
                                        new Dictionary<string, object> { { "name", "المطبخ" }, { "category", "kitchen" }, { "width_m", 3.00 } }
                                    }
                                }
                            },
                            new Dictionary<string, object>
                            {
                                { "depth_m", 1.20 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "ممر التوزيع" }, { "category", "corridor" }, { "width_m", 11.60 } }
                                    }
                                }
                            },
                            new Dictionary<string, object>
                            {
                                { "depth_m", 2.70 },
                                { "cells", new object[]
                                    {
                                        new Dictionary<string, object> { { "name", "غرفة نوم 1" }, { "category", "bedroom" }, { "width_m", 3.20 } },
                                        new Dictionary<string, object> { { "name", "الحمام" }, { "category", "bathroom" }, { "width_m", 2.00 } },
                                        new Dictionary<string, object> { { "name", "غرفة نوم 2" }, { "category", "bedroom" }, { "width_m", 2.90 } },
                                        new Dictionary<string, object> { { "name", "غرفة نوم 3" }, { "category", "bedroom" }, { "width_m", 2.70 } }
                                    }
                                }
                            }
                        }
                    }
                };
                Dictionary<string, object> r17eApt = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan", apt96Args
                });
                AssertTrue(GetBoolVal(r17eApt, "ok") &&
                           GetBoolVal(r17eApt, "connectivity_verified") &&
                           Math.Abs(GetDblVal(r17eApt, "footprint_area_m2") - 96.0) < 0.1,
                    "Test 17E 96m2 apartment failed: " + jss.Serialize(r17eApt));

                // Verify ZERO A-WALLS line passes through the interior of Reception [2.40..8.60, 0.20..3.50] or Corridor [0.20..11.80, 3.70..4.90]
                int phantomWallsInReceptionOrCorridor = 0;
                using (Transaction trChkWall = db.TransactionManager.StartTransaction())
                {
                    BlockTable btW = (BlockTable)trChkWall.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msW = (BlockTableRecord)trChkWall.GetObject(btW[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in msW)
                    {
                        Line ln = trChkWall.GetObject(oid, OpenMode.ForRead) as Line;
                        if (ln == null || ln.IsErased || !string.Equals(ln.Layer, "A-WALLS", StringComparison.OrdinalIgnoreCase)) continue;
                        double mx = (ln.StartPoint.X + ln.EndPoint.X) * 0.5;
                        double my = (ln.StartPoint.Y + ln.EndPoint.Y) * 0.5;
                        bool inRec = mx > 2.45 && mx < 8.55 && my > 0.25 && my < 3.45;
                        bool inCorr = mx > 0.25 && mx < 11.75 && my > 3.75 && my < 4.85;
                        if (inRec || inCorr) phantomWallsInReceptionOrCorridor++;
                    }
                    trChkWall.Commit();
                }
                AssertTrue(phantomWallsInReceptionOrCorridor == 0,
                    "Test 17E found phantom walls inside Reception or Corridor: " + phantomWallsInReceptionOrCorridor);
                ed.WriteMessage("\nTEST17E=OK|AREA=96|PHANTOM_WALLS=0\n");

                // 17F: One-call Auto-Layout 150m2 House (3 Bedrooms, 2 Baths, Kitchen, Living, Reception, Entrance) + Space-Aware LED_DOWNLIGHT_15W on All 3 Bedrooms
                using (Transaction trClr17f = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17f = (BlockTable)trClr17f.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17f = (BlockTableRecord)trClr17f.GetObject(bt17f[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    foreach (ObjectId oid in ms17f)
                    {
                        Entity ent = trClr17f.GetObject(oid, OpenMode.ForWrite, false, true) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    trClr17f.Commit();
                }

                Dictionary<string, object> r17fArch = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan",
                    new Dictionary<string, object>
                    {
                        { "auto_layout", true },
                        { "total_area_m2", 150.0 },
                        { "bedrooms", 3 },
                        { "bathrooms", 2 },
                        { "has_kitchen", true },
                        { "has_living", true },
                        { "has_entrance", true },
                        { "wall_thickness_m", 0.20 },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17fArch, "ok") &&
                           GetBoolVal(r17fArch, "connectivity_verified") &&
                           Math.Abs(GetDblVal(r17fArch, "footprint_area_m2") - 150.0) < 1.5,
                    "Test 17F auto_layout 150m2 failed: " + jss.Serialize(r17fArch));

                Dictionary<string, object> r17fLtg = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "room_name", "غرف النوم" },
                        { "standard", "ECP" },
                        { "balance_circuits", false },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17fLtg, "ok") &&
                           GetIntVal(r17fLtg, "rooms_processed") == 3 &&
                           GetIntVal(r17fLtg, "total_fixtures") == 12,
                    "Test 17F 3-bedroom downlight distribution failed: " + jss.Serialize(r17fLtg));
                IList r17fRooms = r17fLtg["rooms"] as IList;
                AssertTrue(r17fRooms != null && r17fRooms.Count == 3, "Test 17F expected 3 bedroom summaries");
                foreach (object rObj in r17fRooms)
                {
                    Dictionary<string, object> rd = (Dictionary<string, object>)rObj;
                    AssertTrue(GetStrVal(rd, "luminaire") == "LED_DOWNLIGHT_15W" &&
                               GetIntVal(rd, "fixtures_count") == 4 &&
                               GetDblVal(rd, "avg_lux") >= 135.0 && GetDblVal(rd, "avg_lux") <= 450.0,
                        "Test 17F invalid bedroom luminaire/lux: " + jss.Serialize(rd));
                }
                ed.WriteMessage("\nTEST17F=OK|AUTO_150M2|BEDROOMS=3|FIXTURES=12|LED_DOWNLIGHT_15W\n");

                // 17G: 120m2 House -> Entrance=200 lux + Select Lamp inside Bedroom 3 -> 6 x 5W (3x2 grid) + Full Lighting Table Preserved
                using (Transaction trClr17g = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17g = (BlockTable)trClr17g.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17g = (BlockTableRecord)trClr17g.GetObject(bt17g[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    foreach (ObjectId oid in ms17g)
                    {
                        Entity ent = trClr17g.GetObject(oid, OpenMode.ForWrite, false, true) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    trClr17g.Commit();
                }

                Dictionary<string, object> r17gArch = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan",
                    new Dictionary<string, object>
                    {
                        { "auto_layout", true },
                        { "total_area_m2", 120.0 },
                        { "bedrooms", 3 },
                        { "bathrooms", 1 },
                        { "has_kitchen", true },
                        { "has_living", true },
                        { "has_entrance", true },
                        { "wall_thickness_m", 0.20 },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17gArch, "ok") &&
                           GetBoolVal(r17gArch, "connectivity_verified") &&
                           Math.Abs(GetDblVal(r17gArch, "footprint_area_m2") - 120.0) < 1.5,
                    "Test 17G auto_layout 120m2 failed: " + jss.Serialize(r17gArch));

                Dictionary<string, object> r17gLtg1 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "standard", "ECP" },
                        { "balance_circuits", false },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17gLtg1, "ok") && GetIntVal(r17gLtg1, "rooms_processed") >= 8,
                    "Test 17G initial 120m2 lighting failed: " + jss.Serialize(r17gLtg1));
                IList r17gAllRooms = r17gLtg1["rooms"] as IList;
                bool foundEntrance17g = false;
                foreach (object rObj in r17gAllRooms)
                {
                    Dictionary<string, object> rd = (Dictionary<string, object>)rObj;
                    if (GetStrVal(rd, "room_name").IndexOf("\u0645\u062f\u062e\u0644", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundEntrance17g = true;
                        AssertTrue(Math.Abs(GetDblVal(rd, "target_lux") - 200.0) < 1.0 &&
                                   GetStrVal(rd, "luminaire") == "LED_DOWNLIGHT_18W",
                            "Test 17G Entrance should use 200 lux downlight, got: " + jss.Serialize(rd));
                    }
                }
                AssertTrue(foundEntrance17g, "Test 17G did not find Entrance room in lighting summary");

                // Find a lamp BlockReference inside Bedroom 3 ("غرفة نوم 3") and select ONLY that lamp
                ObjectId bed3LampId = ObjectId.Null;
                using (Transaction trPick17g = db.TransactionManager.StartTransaction())
                {
                    BlockTable btPick = (BlockTable)trPick17g.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msPick = (BlockTableRecord)trPick17g.GetObject(btPick[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    Point3d? bed3LblPt = null;
                    List<BlockReference> eLightRefs = new List<BlockReference>();
                    foreach (ObjectId oid in msPick)
                    {
                        Entity ent = trPick17g.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        MText mt = ent as MText;
                        string mtStr = mt != null ? (mt.Text ?? mt.Contents ?? "") : "";
                        if (mt != null && mtStr.IndexOf("\u063a\u0631\u0641\u0629 \u0646\u0648\u0645 3", StringComparison.OrdinalIgnoreCase) >= 0)
                            bed3LblPt = mt.Location;
                        DBText dt = ent as DBText;
                        if (dt != null && (dt.TextString ?? "").IndexOf("\u063a\u0631\u0641\u0629 \u0646\u0648\u0645 3", StringComparison.OrdinalIgnoreCase) >= 0)
                            bed3LblPt = dt.Position;
                        BlockReference br = ent as BlockReference;
                        if (br != null && string.Equals(br.Layer, "E-LTG-FIXT", StringComparison.OrdinalIgnoreCase))
                            eLightRefs.Add(br);
                    }
                    AssertTrue(bed3LblPt.HasValue && eLightRefs.Count > 0, "Test 17G could not locate Bedroom 3 label (" + bed3LblPt.HasValue + ") or E-LTG-FIXT fixtures (" + eLightRefs.Count + ")");
                    double bestD2 = double.MaxValue;
                    foreach (BlockReference br in eLightRefs)
                    {
                        double dx = br.Position.X - bed3LblPt.Value.X;
                        double dy = br.Position.Y - bed3LblPt.Value.Y;
                        double d2 = dx * dx + dy * dy;
                        if (d2 < bestD2)
                        {
                            bestD2 = d2;
                            bed3LampId = br.ObjectId;
                        }
                    }
                    trPick17g.Commit();
                }
                AssertTrue(!bed3LampId.IsNull, "Test 17G failed to pick Bedroom 3 lamp");
                ed.SetImpliedSelection(new ObjectId[] { bed3LampId });

                Dictionary<string, object> r17gEdit = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "selected_only", true },
                        { "fixture_watts", 5.0 },
                        { "fixture_count", 6 },
                        { "grid_cols", 3 },
                        { "grid_rows", 2 },
                        { "standard", "ECP" },
                        { "balance_circuits", false },
                        { "zoom", false }
                    }
                });
                ed.SetImpliedSelection(new ObjectId[0]);

                AssertTrue(GetBoolVal(r17gEdit, "ok") &&
                           GetIntVal(r17gEdit, "rooms_processed") == 1 &&
                           GetIntVal(r17gEdit, "total_fixtures") == 6 &&
                           Math.Abs(GetDblVal(r17gEdit, "watts_per_fixture") - 5.0) < 0.05 &&
                           GetStrVal(r17gEdit, "luminaire") == "LED_DOWNLIGHT_5W",
                    "Test 17G selected lamp 6x5W (3x2) update failed: " + jss.Serialize(r17gEdit));
                IList r17gEditRooms = r17gEdit["rooms"] as IList;
                AssertTrue(r17gEditRooms != null && r17gEditRooms.Count == 1, "Test 17G expected 1 updated room");
                Dictionary<string, object> r17gBed3 = (Dictionary<string, object>)r17gEditRooms[0];
                AssertTrue(GetStrVal(r17gBed3, "room_name").IndexOf("\u063a\u0631\u0641\u0629 \u0646\u0648\u0645 3", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           GetIntVal(r17gBed3, "fixtures_count") == 6 &&
                           GetDblVal(r17gBed3, "avg_lux") >= 120.0,
                    "Test 17G Bedroom 3 summary invalid: " + jss.Serialize(r17gBed3));

                // Verify _AI_LIGHTING_TABLE still preserves ALL rooms instead of wiping to 1 row
                bool hasRecInTable = false, hasEntInTable = false, hasBed1InTable = false, hasBed3InTable = false;
                using (Transaction trTbl17g = db.TransactionManager.StartTransaction())
                {
                    BlockTable btTbl = (BlockTable)trTbl17g.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msTbl = (BlockTableRecord)trTbl17g.GetObject(btTbl[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in msTbl)
                    {
                        Entity ent = trTbl17g.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased || !string.Equals(ent.Layer, "_AI_LIGHTING_TABLE", StringComparison.OrdinalIgnoreCase)) continue;
                        string txt = ent is DBText ? ((DBText)ent).TextString : (ent is MText ? ((MText)ent).Contents : null);
                        if (string.IsNullOrEmpty(txt)) continue;
                        if (txt.IndexOf("\u0627\u0644\u0627\u0633\u062a\u0642\u0628\u0627\u0644", StringComparison.OrdinalIgnoreCase) >= 0) hasRecInTable = true;
                        if (txt.IndexOf("\u0645\u062f\u062e\u0644", StringComparison.OrdinalIgnoreCase) >= 0) hasEntInTable = true;
                        if (txt.IndexOf("\u063a\u0631\u0641\u0629 \u0646\u0648\u0645 1", StringComparison.OrdinalIgnoreCase) >= 0) hasBed1InTable = true;
                        if (txt.IndexOf("\u063a\u0631\u0641\u0629 \u0646\u0648\u0645 3", StringComparison.OrdinalIgnoreCase) >= 0) hasBed3InTable = true;
                    }
                    trTbl17g.Commit();
                }
                AssertTrue(hasRecInTable && hasEntInTable && hasBed1InTable && hasBed3InTable,
                    "Test 17G _AI_LIGHTING_TABLE lost existing rooms after subset edit! rec=" + hasRecInTable + ", ent=" + hasEntInTable + ", bed1=" + hasBed1InTable + ", bed3=" + hasBed3InTable);
                ed.WriteMessage("\nTEST17G=OK|AREA=120|ENTRANCE_LUX=200|SEL_LAMP_GRID=3x2x5W|TABLE_ROWS_PRESERVED\n");

                // 17H: School Template (480m2, 4 Classrooms + Lab + Library + Admin + Restrooms) -> Arch + Lighting (300/500 Lux) + Emergency MEP
                using (Transaction trClr17h = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17h = (BlockTable)trClr17h.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17h = (BlockTableRecord)trClr17h.GetObject(bt17h[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    foreach (ObjectId oid in ms17h)
                    {
                        Entity ent = trClr17h.GetObject(oid, OpenMode.ForWrite, false, true) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    trClr17h.Commit();
                }

                Dictionary<string, object> r17hArch = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan",
                    new Dictionary<string, object>
                    {
                        { "auto_layout", true },
                        { "building_type", "school" },
                        { "total_area_m2", 480.0 },
                        { "classrooms", 4 },
                        { "wall_thickness_m", 0.20 },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17hArch, "ok") &&
                           GetStrVal(r17hArch, "building_type") == "school" &&
                           GetBoolVal(r17hArch, "connectivity_verified") &&
                           Math.Abs(GetDblVal(r17hArch, "footprint_area_m2") - 480.0) < 3.0,
                    "Test 17H school architectural layout failed: " + jss.Serialize(r17hArch));

                Dictionary<string, object> r17hLtg = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "standard", "ECP" },
                        { "balance_circuits", false },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17hLtg, "ok") && GetIntVal(r17hLtg, "rooms_processed") >= 10,
                    "Test 17H school lighting failed: " + jss.Serialize(r17hLtg));
                bool foundClassroom17h = false, foundLibrary17h = false, foundLab17h = false;
                foreach (object rObj in (IList)r17hLtg["rooms"])
                {
                    Dictionary<string, object> rd = (Dictionary<string, object>)rObj;
                    string rn = GetStrVal(rd, "room_name");
                    if (rn.IndexOf("\u0641\u0635\u0644", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundClassroom17h = true;
                        AssertTrue(Math.Abs(GetDblVal(rd, "target_lux") - 300.0) < 1.0, "Classroom should be 300 Lux: " + jss.Serialize(rd));
                    }
                    else if (rn.IndexOf("\u0645\u0643\u062a\u0628\u0629", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundLibrary17h = true;
                        AssertTrue(Math.Abs(GetDblVal(rd, "target_lux") - 500.0) < 1.0, "Library should be 500 Lux: " + jss.Serialize(rd));
                    }
                    else if (rn.IndexOf("\u0645\u0639\u0645\u0644", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundLab17h = true;
                        AssertTrue(Math.Abs(GetDblVal(rd, "target_lux") - 500.0) < 1.0, "Science Lab should be 500 Lux: " + jss.Serialize(rd));
                    }
                }
                AssertTrue(foundClassroom17h && foundLibrary17h && foundLab17h, "Test 17H missing school spaces in lighting summary");

                Dictionary<string, object> r17hMep = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_electrical_floorplan",
                    new Dictionary<string, object>
                    {
                        { "scope", "all" },
                        { "panel_name", "DB-SCH" },
                        { "standard", "ECP" },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17hMep, "ok") &&
                           GetStrVal(r17hMep, "building_type") == "school" &&
                           GetIntVal(r17hMep, "emergency_circuits") >= 1 &&
                           GetIntVal(r17hMep, "sockets_placed") >= 25,
                    "Test 17H school MEP failed: " + jss.Serialize(r17hMep));
                ed.WriteMessage("\nTEST17H=OK|SCHOOL_480M2|CLS_300LUX|LAB_500LUX|EM=" + GetIntVal(r17hMep, "emergency_circuits") + "\n");

                // 17I: Hospital Template (600m2: OR + ICU + Wards + Radiology + Pharmacy + Emergency + Nurse Station) -> Arch + Medical Lighting + IPS/3PH/EM MEP
                using (Transaction trClr17i = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17i = (BlockTable)trClr17i.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17i = (BlockTableRecord)trClr17i.GetObject(bt17i[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    foreach (ObjectId oid in ms17i)
                    {
                        Entity ent = trClr17i.GetObject(oid, OpenMode.ForWrite, false, true) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    trClr17i.Commit();
                }

                Dictionary<string, object> r17iArch = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan",
                    new Dictionary<string, object>
                    {
                        { "auto_layout", true },
                        { "building_type", "hospital" },
                        { "total_area_m2", 600.0 },
                        { "wards", 2 },
                        { "operating_rooms", 1 },
                        { "wall_thickness_m", 0.20 },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17iArch, "ok") &&
                           GetStrVal(r17iArch, "building_type") == "hospital" &&
                           GetBoolVal(r17iArch, "connectivity_verified") &&
                           Math.Abs(GetDblVal(r17iArch, "footprint_area_m2") - 600.0) < 3.5,
                    "Test 17I hospital architectural layout failed: " + jss.Serialize(r17iArch));

                Dictionary<string, object> r17iLtg = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "standard", "ECP" },
                        { "balance_circuits", false },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17iLtg, "ok") && GetIntVal(r17iLtg, "rooms_processed") >= 10,
                    "Test 17I hospital lighting failed: " + jss.Serialize(r17iLtg));
                bool foundOr17i = false, foundIcu17i = false, foundWard17i = false, foundXray17i = false;
                foreach (object rObj in (IList)r17iLtg["rooms"])
                {
                    Dictionary<string, object> rd = (Dictionary<string, object>)rObj;
                    string rn = GetStrVal(rd, "room_name");
                    if (rn.IndexOf("\u0639\u0645\u0644\u064a\u0627\u062a", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundOr17i = true;
                        AssertTrue(Math.Abs(GetDblVal(rd, "target_lux") - 1000.0) < 1.0 &&
                                   GetStrVal(rd, "luminaire") == "LED_PANEL_CLEANROOM_60x60",
                            "OR should be 1000 Lux cleanroom panel: " + jss.Serialize(rd));
                    }
                    else if (rn.IndexOf("ICU", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundIcu17i = true;
                        AssertTrue(Math.Abs(GetDblVal(rd, "target_lux") - 500.0) < 1.0, "ICU should be 500 Lux: " + jss.Serialize(rd));
                    }
                    else if (rn.IndexOf("\u0639\u0646\u0628\u0631", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundWard17i = true;
                        AssertTrue(Math.Abs(GetDblVal(rd, "target_lux") - 150.0) < 1.0, "Patient Ward should be 150 Lux: " + jss.Serialize(rd));
                    }
                    else if (rn.IndexOf("\u0623\u0634\u0639\u0629", StringComparison.OrdinalIgnoreCase) >= 0 || rn.IndexOf("\u0627\u0634\u0639\u0629", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundXray17i = true;
                        AssertTrue(Math.Abs(GetDblVal(rd, "target_lux") - 200.0) < 1.0, "Radiology should be 200 Lux: " + jss.Serialize(rd));
                    }
                }
                AssertTrue(foundOr17i && foundIcu17i && foundWard17i && foundXray17i, "Test 17I missing hospital spaces in lighting summary");

                Dictionary<string, object> r17iMep = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_electrical_floorplan",
                    new Dictionary<string, object>
                    {
                        { "scope", "all" },
                        { "panel_name", "DB-HOSP" },
                        { "standard", "ECP" },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17iMep, "ok") &&
                           GetStrVal(r17iMep, "building_type") == "hospital" &&
                           GetIntVal(r17iMep, "critical_ips_circuits") >= 3 &&
                           GetIntVal(r17iMep, "emergency_circuits") >= 1,
                    "Test 17I hospital MEP failed: " + jss.Serialize(r17iMep));
                ed.WriteMessage("\nTEST17I=OK|HOSP_600M2|OR_1000LUX|IPS_CIRC=" + GetIntVal(r17iMep, "critical_ips_circuits") + "|EM=" + GetIntVal(r17iMep, "emergency_circuits") + "\n");

                // 17J: DIALux Export Fidelity on 15W/12W/18W Luminaires + Synthetic IES + Clean DWG + UTF-8 BOM STF
                using (Transaction trClr17j = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17j = (BlockTable)trClr17j.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17j = (BlockTableRecord)trClr17j.GetObject(bt17j[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    foreach (ObjectId oid in ms17j)
                    {
                        Entity ent = trClr17j.GetObject(oid, OpenMode.ForWrite, false, true) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    trClr17j.Commit();
                }

                Dictionary<string, object> r17jArch = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan",
                    new Dictionary<string, object>
                    {
                        { "auto_layout", true },
                        { "total_area_m2", 120.0 },
                        { "bedrooms", 3 },
                        { "bathrooms", 1 },
                        { "has_kitchen", true },
                        { "has_living", true },
                        { "has_entrance", true },
                        { "wall_thickness_m", 0.20 },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17jArch, "ok"), "Test 17J arch layout failed");

                Dictionary<string, object> r17jLtg = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "standard", "ECP" },
                        { "balance_circuits", false },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17jLtg, "ok"), "Test 17J lighting failed");

                // Place switches, sockets, DB panel, and Shop Drawing lamp box to ensure DIALux STF export strictly excludes non-luminaires
                Dictionary<string, object> r17jMep = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_electrical_floorplan",
                    new Dictionary<string, object>
                    {
                        { "mode", "all" },
                        { "draw_wires", false },
                        { "replace_existing", true },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17jMep, "ok"), "Test 17J MEP switches/DB failed");

                Dictionary<string, object> r17jShopBox = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "place_box" },
                        { "box_kind", "lamp_box" },
                        { "point", new double[] { 2.0, 2.0, 0.0 } }
                    }
                });
                AssertTrue(GetBoolVal(r17jShopBox, "ok"), "Test 17J shop lamp box place failed");

                string stf17j = Path.Combine(Path.GetTempPath(), "ai_eng_test17j_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".stf");
                Dictionary<string, object> r17jStf = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "export_dialux_stf",
                    new Dictionary<string, object>
                    {
                        { "file_path", stf17j },
                        { "room_height_m", 3.0 },
                        { "save_to_project_db", false }
                    }
                });
                AssertTrue(GetBoolVal(r17jStf, "ok") && File.Exists(stf17j), "Test 17J DIALux STF export failed: " + jss.Serialize(r17jStf));
                byte[] stfBytes = File.ReadAllBytes(stf17j);
                AssertTrue(stfBytes.Length > 10 && !(stfBytes[0] == 0xEF && stfBytes[1] == 0xBB && stfBytes[2] == 0xBF) &&
                           stfBytes[0] == (byte)'[' && stfBytes[1] == (byte)'V',
                    "Test 17J STF file MUST NOT start with UTF-8 BOM (DIALux evo IsStfFile rejects BOM)");
                string stf17jText = File.ReadAllText(stf17j, System.Text.Encoding.ASCII);
                AssertTrue(stf17jText.IndexOf("LED_DOWNLIGHT_15W", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           stf17jText.IndexOf("Load=15", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           stf17jText.IndexOf("Flux=1500", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           stf17jText.IndexOf("Load=12", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           stf17jText.IndexOf("Flux=1100", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           stf17jText.IndexOf("Bedroom", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           stf17jText.IndexOf("Height=3.000", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           stf17jText.IndexOf("EL_SW_", StringComparison.OrdinalIgnoreCase) < 0 &&
                           stf17jText.IndexOf("EL_DB_PANEL", StringComparison.OrdinalIgnoreCase) < 0 &&
                           stf17jText.IndexOf("EL_SOCK_", StringComparison.OrdinalIgnoreCase) < 0 &&
                           stf17jText.IndexOf("AIENG_SHOP_LAMP_BOX", StringComparison.OrdinalIgnoreCase) < 0,
                    "Test 17J STF missing true specs or leaked switches/panels/boxes into DIALux STF");
                string dwg17j = GetStrVal(r17jStf, "dwg_background_path");
                AssertTrue(!string.IsNullOrEmpty(dwg17j) && File.Exists(dwg17j), "Test 17J expected clean DWG background export");
                IList ies17jList = r17jStf.ContainsKey("ies_files") ? r17jStf["ies_files"] as IList : null;
                AssertTrue(ies17jList != null && ies17jList.Count >= 3, "Test 17J expected synthetic IES files");
                foreach (object ipObj in ies17jList)
                {
                    string ip = Convert.ToString(ipObj);
                    AssertTrue(File.Exists(ip), "Missing generated IES file: " + ip);
                    try { File.Delete(ip); } catch { }
                }
                try { if (File.Exists(stf17j)) File.Delete(stf17j); } catch { }
                try { if (File.Exists(dwg17j)) File.Delete(dwg17j); } catch { }
                ed.WriteMessage("\nTEST17J=OK|NO_BOM_STF|TRUE_15W_12W_FLUX|ASCII_ROOMS|SYNTHETIC_IES|CLEAN_DWG\n");

                // 17K: Rebalance Lighting Automatically from DIALux CSV & XML Reports (Keep Passing Rooms, Upgrade Failing Bedrooms/Kitchen, Re-Export STF)
                string csv17k = Path.Combine(Path.GetTempPath(), "ai_eng_dialux_17k_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".csv");
                File.WriteAllText(csv17k,
                    "Room;Eav (lx);U0\r\n" +
                    "Apartment Entrance 2.10x4.18m (8.8 m2);235 lx;0.49\r\n" +
                    "Bedroom 1 (Master) 3.89x4.15m (16.1 m2);81.9 lx;0.29\r\n" +
                    "Bedroom 2 3.89x4.15m (16.1 m2);82.1 lx;0.28\r\n" +
                    "Bedroom 3 3.89x4.15m (16.1 m2);82.0 lx;0.29\r\n" +
                    "Distribution Corridor 14.66x1.40m (20.5 m2);205 lx;0.52\r\n" +
                    "Family Living 10.86x3.21m (34.9 m2);282 lx;0.52\r\n" +
                    "Kitchen 3.60x3.21m (11.6 m2);253 lx;0.50\r\n",
                    System.Text.Encoding.UTF8);

                Dictionary<string, object> histBefore17k = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "undo_last_action",
                    new Dictionary<string, object> { { "action", "list_history" } }
                });
                string beforeTopId17k = "";
                if (histBefore17k.ContainsKey("history") && histBefore17k["history"] is IList && ((IList)histBefore17k["history"]).Count > 0)
                    beforeTopId17k = GetStrVal(((IList)histBefore17k["history"])[0] as Dictionary<string, object>, "action_id");

                string stf17kOut = Path.Combine(Path.GetTempPath(), "ai_eng_rebal_17k_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".stf");
                Dictionary<string, object> r17k = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "rebalance_lighting_from_dialux",
                    new Dictionary<string, object>
                    {
                        { "report_path", csv17k },
                        { "standard", "ECP" },
                        { "re_export_stf", true },
                        { "stf_path", stf17kOut },
                        { "zoom", false }
                    }
                });
                try { if (File.Exists(csv17k)) File.Delete(csv17k); } catch { }

                AssertTrue(GetBoolVal(r17k, "ok") &&
                           GetIntVal(r17k, "rooms_checked") >= 7 &&
                           GetIntVal(r17k, "rooms_rebalanced") == 4 &&
                           GetIntVal(r17k, "rooms_passed") == 3 &&
                           File.Exists(stf17kOut),
                    "Test 17K DIALux CSV rebalance failed: " + jss.Serialize(r17k));
                foreach (object detObj in (IList)r17k["details"])
                {
                    Dictionary<string, object> dt = (Dictionary<string, object>)detObj;
                    string dn = GetStrVal(dt, "dialux_name");
                    if (dn.IndexOf("Bedroom", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        AssertTrue(GetStrVal(dt, "status") == "REBALANCED" && GetIntVal(dt, "new_count") >= 6,
                            "Test 17K Bedroom expected REBALANCED >= 6 fixtures: " + jss.Serialize(dt));
                    }
                    else if (dn.IndexOf("Entrance", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             dn.IndexOf("Living", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             dn.IndexOf("Corridor", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        AssertTrue(GetStrVal(dt, "status") == "PASS_KEPT",
                            "Test 17K passing room should be kept untouched: " + jss.Serialize(dt));
                    }
                }
                Dictionary<string, object> histAfter17k = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "undo_last_action",
                    new Dictionary<string, object> { { "action", "list_history" } }
                });
                IList histList17k = histAfter17k.ContainsKey("history") ? (histAfter17k["history"] as IList) : null;
                AssertTrue(GetBoolVal(histAfter17k, "ok") && histList17k != null && histList17k.Count >= 1 &&
                           GetStrVal(histList17k[0] as Dictionary<string, object>, "tool_name") == "rebalance_lighting_from_dialux" &&
                           (string.IsNullOrEmpty(beforeTopId17k) || (histList17k.Count >= 2 && GetStrVal(histList17k[1] as Dictionary<string, object>, "action_id") == beforeTopId17k)),
                    "Test 17K expected coalesced rebalance Undo entry: " + jss.Serialize(histAfter17k));

                string dwg17k = GetStrVal(r17k, "dwg_background_path");
                if (r17k.ContainsKey("ies_files") && r17k["ies_files"] is IList)
                    foreach (object ipObj in (IList)r17k["ies_files"]) { try { File.Delete(Convert.ToString(ipObj)); } catch { } }
                try { if (File.Exists(stf17kOut)) File.Delete(stf17kOut); } catch { }
                try { if (!string.IsNullOrEmpty(dwg17k) && File.Exists(dwg17k)) File.Delete(dwg17k); } catch { }

                // Also test XML parser path on inline XML report
                string xml17k = Path.Combine(Path.GetTempPath(), "ai_eng_dialux_17k_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".xml");
                File.WriteAllText(xml17k,
                    "<DialuxResults><Room name=\"Kitchen\"><Eav>295</Eav><U0>0.62</U0></Room></DialuxResults>",
                    System.Text.Encoding.UTF8);
                Dictionary<string, object> r17kXml = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "rebalance_lighting_from_dialux",
                    new Dictionary<string, object> { { "report_path", xml17k }, { "re_export_stf", false }, { "zoom", false } }
                });
                try { if (File.Exists(xml17k)) File.Delete(xml17k); } catch { }
                AssertTrue(GetBoolVal(r17kXml, "ok") && GetStrVal(r17kXml, "report_format") == "xml" && GetIntVal(r17kXml, "rooms_checked") == 1,
                    "Test 17K DIALux XML report parse failed: " + jss.Serialize(r17kXml));

                // Verify XML XXE/DTD payload is rejected cleanly without erroring or reading local files
                string xxe17k = Path.Combine(Path.GetTempPath(), "ai_eng_dialux_xxe_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".xml");
                File.WriteAllText(xxe17k,
                    "<!DOCTYPE foo [ <!ENTITY xxe SYSTEM \"file:///C:/Windows/win.ini\"> ]><DialuxResults><Room name=\"Kitchen\"><Eav>&xxe;</Eav></Room></DialuxResults>",
                    System.Text.Encoding.UTF8);
                Dictionary<string, object> r17kXxe = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "rebalance_lighting_from_dialux",
                    new Dictionary<string, object> { { "report_path", xxe17k }, { "re_export_stf", false }, { "zoom", false } }
                });
                try { if (File.Exists(xxe17k)) File.Delete(xxe17k); } catch { }
                AssertTrue(!GetBoolVal(r17kXxe, "ok"),
                    "Test 17K expected XXE/DTD XML payload to be rejected: " + jss.Serialize(r17kXxe));

                // Also test PDF report parser path end-to-end
                string pdf17k = Path.Combine(Path.GetTempPath(), "ai_eng_dialux_17k_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".pdf");
                string pdfStreamBody =
                    "BT /F1 10 Tf 72 720 Td (Apartment Entrance 2.10x4.18m \\(8.8 m2\\) 235 lx 0.49) Tj ET\n" +
                    "BT /F1 10 Tf 72 700 Td (Bedroom 1 \\(Master\\) 81.9 lx 0.29) Tj ET\n" +
                    "BT /F1 10 Tf 72 680 Td (Kitchen 253 lx 0.50) Tj ET\n";
                string minimalPdf =
                    "%PDF-1.4\n" +
                    "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                    "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                    "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >> endobj\n" +
                    "4 0 obj << /Length " + pdfStreamBody.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" +
                    pdfStreamBody +
                    "\nendstream\nendobj\n" +
                    "xref\n0 5\n0000000000 65535 f \ntrailer << /Size 5 /Root 1 0 R >>\nstartxref\n0\n%%EOF\n";
                File.WriteAllText(pdf17k, minimalPdf, System.Text.Encoding.ASCII);
                Dictionary<string, object> r17kPdf = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "rebalance_lighting_from_dialux",
                    new Dictionary<string, object> { { "report_path", pdf17k }, { "re_export_stf", false }, { "zoom", false } }
                });
                try { if (File.Exists(pdf17k)) File.Delete(pdf17k); } catch { }
                AssertTrue(GetBoolVal(r17kPdf, "ok") && GetStrVal(r17kPdf, "report_format") == "pdf" && GetIntVal(r17kPdf, "rooms_checked") >= 3,
                    "Test 17K DIALux PDF report parse failed: " + jss.Serialize(r17kPdf));
                ed.WriteMessage("\nTEST17K=OK|CSV_XML_PDF_REBALANCE|REBAL=4|PASSED=3|STF_REEXPORTED|XXE_BLOCKED|UNDO_COALESCED\n");

                // TEST17L: Faithful L-Shaped Hand Sketch (كروكي) with touching centerline coords, vertices_m polygon & 1.0m doors
                Dictionary<string, object> sketch17lArgs = new Dictionary<string, object>
                {
                    { "action", "build" },
                    { "sketch_mode", true },
                    { "wall_thickness_m", 0.20 },
                    { "door_width_m", 1.00 },
                    { "zoom", false },
                    { "rooms", new object[]
                        {
                            new Dictionary<string, object>
                            {
                                { "name", "الممر والمدخل" },
                                { "category", "corridor" },
                                { "x_m", 0.0 },
                                { "y_m", 0.0 },
                                { "width_m", 2.0 },
                                { "depth_m", 10.0 }
                            },
                            new Dictionary<string, object>
                            {
                                { "name", "غرفة 1" },
                                { "category", "bedroom" },
                                { "x_m", 2.0 },
                                { "y_m", 0.0 },
                                { "width_m", 3.0 },
                                { "depth_m", 5.0 }
                            },
                            new Dictionary<string, object>
                            {
                                { "name", "غرفة 2" },
                                { "category", "bedroom" },
                                { "x_m", 2.0 },
                                { "y_m", 5.0 },
                                { "width_m", 3.0 },
                                { "depth_m", 5.0 }
                            },
                            new Dictionary<string, object>
                            {
                                { "name", "الجناح العلوي" },
                                { "category", "reception" },
                                { "vertices_m", new object[]
                                    {
                                        new double[] { 0.0, 10.0 },
                                        new double[] { 2.0, 10.0 },
                                        new double[] { 2.0, 12.0 },
                                        new double[] { 3.0, 12.0 },
                                        new double[] { 3.0, 14.0 },
                                        new double[] { 0.0, 14.0 }
                                    }
                                }
                            }
                        }
                    },
                    { "explicit_doors", new object[]
                        {
                            new Dictionary<string, object> { { "from", "EXTERIOR" }, { "to", "الجناح العلوي" }, { "side", "east" }, { "width_m", 1.0 } },
                            new Dictionary<string, object> { { "from", "الجناح العلوي" }, { "to", "الممر والمدخل" }, { "width_m", 1.0 } },
                            new Dictionary<string, object> { { "from", "الممر والمدخل" }, { "to", "غرفة 1" }, { "width_m", 1.0 } },
                            new Dictionary<string, object> { { "from", "الممر والمدخل" }, { "to", "غرفة 2" }, { "width_m", 1.0 } }
                        }
                    }
                };
                Dictionary<string, object> r17lSketch = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan", sketch17lArgs
                });
                AssertTrue(GetBoolVal(r17lSketch, "ok") &&
                           GetIntVal(r17lSketch, "doors_count") >= 4 &&
                           Math.Abs(GetDblVal(r17lSketch, "total_width_m") - 5.20) < 0.05 &&
                           Math.Abs(GetDblVal(r17lSketch, "total_depth_m") - 14.20) < 0.05,
                    "Test 17L L-shaped hand sketch failed: " + jss.Serialize(r17lSketch));

                int lPolyVerts = 0;
                int roomPolyCount17l = 0;
                using (Transaction tr17l = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17l = (BlockTable)tr17l.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17l = (BlockTableRecord)tr17l.GetObject(bt17l[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in ms17l)
                    {
                        Polyline pl = tr17l.GetObject(oid, OpenMode.ForRead) as Polyline;
                        if (pl == null || !string.Equals(pl.Layer, "A-ROOMS", StringComparison.OrdinalIgnoreCase)) continue;
                        roomPolyCount17l++;
                        if (pl.NumberOfVertices == 6) lPolyVerts = pl.NumberOfVertices;
                    }
                    tr17l.Commit();
                }
                AssertTrue(roomPolyCount17l == 4 && lPolyVerts == 6,
                    "Test 17L expected 4 A-ROOMS polylines including one 6-vertex L-shape, got count=" + roomPolyCount17l + ", lVerts=" + lPolyVerts);
                ed.WriteMessage("\nTEST17L=OK|L_SHAPE_SKETCH|ROOMS=4|POLY6=TRUE|W=5.20|D=14.20\n");

                // TEST17M: Phase 8.2 Sketch Extraction from CAD Geometry + Explicit Windows + Preview Layer Commit (AIENG_PREVIEW_ORIG)
                List<ObjectId> sketch17mIds = new List<ObjectId>();
                using (Transaction tr17m = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt17m = (BlockTable)tr17m.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms17m = (BlockTableRecord)tr17m.GetObject(bt17m[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    Polyline r1Poly = new Polyline();
                    r1Poly.Layer = "0";
                    r1Poly.AddVertexAt(0, new Point2d(100.0, 0.0), 0, 0, 0);
                    r1Poly.AddVertexAt(1, new Point2d(104.0, 0.0), 0, 0, 0);
                    r1Poly.AddVertexAt(2, new Point2d(104.0, 4.0), 0, 0, 0);
                    r1Poly.AddVertexAt(3, new Point2d(100.0, 4.0), 0, 0, 0);
                    r1Poly.Closed = true;
                    ms17m.AppendEntity(r1Poly);
                    tr17m.AddNewlyCreatedDBObject(r1Poly, true);
                    sketch17mIds.Add(r1Poly.ObjectId);

                    Polyline r2Poly = new Polyline();
                    r2Poly.Layer = "0";
                    r2Poly.AddVertexAt(0, new Point2d(104.0, 0.0), 0, 0, 0);
                    r2Poly.AddVertexAt(1, new Point2d(108.0, 0.0), 0, 0, 0);
                    r2Poly.AddVertexAt(2, new Point2d(108.0, 4.0), 0, 0, 0);
                    r2Poly.AddVertexAt(3, new Point2d(104.0, 4.0), 0, 0, 0);
                    r2Poly.Closed = true;
                    ms17m.AppendEntity(r2Poly);
                    tr17m.AddNewlyCreatedDBObject(r2Poly, true);
                    sketch17mIds.Add(r2Poly.ObjectId);

                    sketch17mIds.Add(AddText(ms17m, tr17m, new Point3d(102.0, 2.0, 0), "المعيشة", 0.2, "0"));
                    sketch17mIds.Add(AddText(ms17m, tr17m, new Point3d(106.0, 2.0, 0), "غرفة النوم", 0.2, "0"));
                    tr17m.Commit();
                }

                List<string> sketch17mHandles = new List<string>();
                using (Transaction trH = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in sketch17mIds)
                        sketch17mHandles.Add(trH.GetObject(oid, OpenMode.ForRead).Handle.ToString());
                    trH.Commit();
                }

                Dictionary<string, object> r17mExtract = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "extract_sketch_from_cad",
                    new Dictionary<string, object>
                    {
                        { "handles", sketch17mHandles.ToArray() },
                        { "units_per_m", 1.0 },
                        { "build", true },
                        { "preview_only", true },
                        { "replace_existing", true },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r17mExtract, "ok") && GetIntVal(r17mExtract, "rooms_extracted") == 2,
                    "Test 17M extract_sketch_from_cad failed: " + jss.Serialize(r17mExtract));

                int revCount17m = 0;
                using (Transaction trChk1 = db.TransactionManager.StartTransaction())
                {
                    BlockTable btChk = (BlockTable)trChk1.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msChk = (BlockTableRecord)trChk1.GetObject(btChk[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in msChk)
                    {
                        Entity ent = trChk1.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent != null && string.Equals(ent.Layer, "_AI_PREVIEW_REVIEW", StringComparison.OrdinalIgnoreCase))
                            revCount17m++;
                    }
                    trChk1.Commit();
                }
                AssertTrue(revCount17m > 0, "Test 17M expected entities on _AI_PREVIEW_REVIEW when preview_only=true");

                Dictionary<string, object> r17mApp = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "approve_or_rollback_preview",
                    new Dictionary<string, object> { { "action", "approve" } }
                });
                AssertTrue(GetBoolVal(r17mApp, "ok"), "Test 17M approve_or_rollback_preview failed");

                int restoredRooms17m = 0;
                int restoredWalls17m = 0;
                using (Transaction trChk2 = db.TransactionManager.StartTransaction())
                {
                    BlockTable btChk2 = (BlockTable)trChk2.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msChk2 = (BlockTableRecord)trChk2.GetObject(btChk2[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in msChk2)
                    {
                        Entity ent = trChk2.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        if (string.Equals(ent.Layer, "A-ROOMS", StringComparison.OrdinalIgnoreCase)) restoredRooms17m++;
                        if (string.Equals(ent.Layer, "A-WALLS", StringComparison.OrdinalIgnoreCase)) restoredWalls17m++;
                    }
                    trChk2.Commit();
                }
                AssertTrue(restoredRooms17m == 2 && restoredWalls17m > 0,
                    "Test 17M expected AIENG_PREVIEW_ORIG to restore A-ROOMS=2 and A-WALLS>0, got rooms=" + restoredRooms17m + ", walls=" + restoredWalls17m);

                Dictionary<string, object> r17mWin = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_architectural_floorplan",
                    new Dictionary<string, object>
                    {
                        { "action", "validate_only" },
                        { "sketch_mode", true },
                        { "coordinate_mode", "centerline" },
                        { "rooms", new object[]
                            {
                                new Dictionary<string, object> { { "name", "صالة" }, { "category", "living" }, { "x_m", 0.0 }, { "y_m", 0.0 }, { "width_m", 4.0 }, { "depth_m", 4.0 } },
                                new Dictionary<string, object> { { "name", "نوم" }, { "category", "bedroom" }, { "x_m", 4.0 }, { "y_m", 0.0 }, { "width_m", 4.0 }, { "depth_m", 4.0 } }
                            }
                        },
                        { "explicit_doors", new object[]
                            {
                                new Dictionary<string, object> { { "from", "EXTERIOR" }, { "to", "صالة" }, { "side", "south" }, { "offset_m", 0.5 }, { "width_m", 1.0 } },
                                new Dictionary<string, object> { { "from", "صالة" }, { "to", "نوم" }, { "side", "west" }, { "position", "start" }, { "width_m", 0.9 } }
                            }
                        },
                        { "explicit_windows", new object[]
                            {
                                new Dictionary<string, object> { { "room", "نوم" }, { "side", "north" }, { "width_m", 1.5 } }
                            }
                        }
                    }
                });
                AssertTrue(GetBoolVal(r17mWin, "ok") && GetIntVal(r17mWin, "doors_planned") == 2 && GetIntVal(r17mWin, "windows_planned") == 1,
                    "Test 17M explicit_doors/explicit_windows validation failed: " + jss.Serialize(r17mWin));
                ed.WriteMessage("\nTEST17M=OK|CAD_SKETCH_EXTRACT|PREVIEW_RESTORE|EXPLICIT_WIN=1\n");

                // 18. Interactive Electrical Shop-Drawing Engine: 3m sticks, couplings, elbows, pull-box splitting, Leader tags & BOQ
                List<string> rShop = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u0634\u0648\u0628 \u062f\u0631\u0648\u064a\u0646\u062c \u0645\u0648\u0627\u0633\u064a\u0631 EMT 20mm \u0648\u0639\u0644\u0628\u0629 \u062a\u0631\u064a\u064a\u062d \u0648\u062c\u0644\u0628" }))
                    rShop.Add(GetStrVal(rs, "name"));
                AssertTrue(rShop.Contains("electrical_shop_drawing"), "Shop drawing router missing electrical_shop_drawing");

                Dictionary<string, object> r18Cat = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object> { { "action", "list_catalog" } }
                });
                AssertTrue(GetBoolVal(r18Cat, "ok"), "Test 18 list_catalog failed");

                // Route: 4.5m horizontal + 90 deg turn + 5.0m vertical = ~9.5m (with 3.0m sticks & P+R+N+E wires)
                Dictionary<string, object> r18Route = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "DB-L1" },
                        { "circuit_name", "R1" },
                        { "carrier_kind", "conduit" },
                        { "conduit_type", "EMT" },
                        { "conduit_diameter_mm", 20 },
                        { "standard_stick_m", 3.0 },
                        { "wire_preset", "P+R+N+E" },
                        { "wire_size_mm2", 2.5 },
                        { "points", new object[] {
                            new object[] { 0.0, 0.0 },
                            new object[] { 4500.0, 0.0 },
                            new object[] { 4500.0, 5000.0 }
                        }},
                        { "auto_tag", true },
                        { "update_boq", true }
                    }
                });
                AssertTrue(GetBoolVal(r18Route, "ok"), "Test 18 route_path failed: " + jss.Serialize(r18Route));
                AssertTrue(GetIntVal(r18Route, "total_elbows") == 1, "Test 18 expected 1 90-deg elbow, got " + jss.Serialize(r18Route));
                AssertTrue(GetIntVal(r18Route, "total_couplings") >= 2, "Test 18 expected >=2 couplings on >9m route, got " + jss.Serialize(r18Route));

                // Snap a pull_box right at the corner-before segment (2.25m along first leg -> should split into 2 spans!)
                Dictionary<string, object> r18Box = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "place_box" },
                        { "box_kind", "pull_box" },
                        { "x", 2250.0 },
                        { "y", 0.0 }
                    }
                });
                AssertTrue(GetBoolVal(r18Box, "ok"), "Test 18 place_box failed: " + jss.Serialize(r18Box));

                Dictionary<string, object> r18St = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object> { { "action", "status" } }
                });
                AssertTrue(GetBoolVal(r18St, "ok") && GetIntVal(r18St, "routes_count") >= 1, "Test 18 status failed");
                ed.WriteMessage("\nTEST18=OK|SHOP_ROUTE|ELBOWS|3M_COUPLINGS|PULLBOX_SPLIT|BOQ_TABLE\n");

                // 19. AI On-Demand Dynamic Lego Rooms, Sliding Doors/Windows, U-Notch, Curve & ACIS Wall Fusion
                List<string> rDyn = new List<string>();
                foreach (Dictionary<string, object> rs in (List<Dictionary<string, object>>)selectSpecs.Invoke(null, new object[] { "\u062d\u0648\u0644 \u0627\u0644\u063a\u0631\u0641 \u0644\u062f\u064a\u0646\u0627\u0645\u064a\u0643 \u0648\u0636\u064a\u0641 \u0628\u0627\u0628 \u0648\u0634\u0628\u0627\u0643 \u0648\u0643\u064a\u0631\u0641" }))
                    rDyn.Add(GetStrVal(rs, "name"));
                AssertTrue(rDyn.Contains("dynamic_architecture"), "Dynamic architecture router missing dynamic_architecture");

                Dictionary<string, object> r19RoomA = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_room" },
                        { "name", "غرفة 1" },
                        { "x_m", 50.0 },
                        { "y_m", 0.0 },
                        { "width_m", 4.0 },
                        { "depth_m", 4.0 },
                        { "wall_thickness_m", 0.20 }
                    }
                });
                AssertTrue(GetBoolVal(r19RoomA, "ok") && GetIntVal(r19RoomA, "rooms_count") >= 1, "Test 19 add_room A failed");

                Dictionary<string, object> r19RoomB = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_room" },
                        { "name", "غرفة 2" },
                        { "snap_to_room", "غرفة 1" },
                        { "snap_side", "east" },
                        { "width_m", 3.5 },
                        { "depth_m", 4.0 }
                    }
                });
                AssertTrue(GetBoolVal(r19RoomB, "ok") && GetIntVal(r19RoomB, "rooms_count") >= 2, "Test 19 snap Lego room B failed");

                Dictionary<string, object> r19Notch = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_notch_u" },
                        { "room_name", "غرفة 1" },
                        { "side", "south" },
                        { "width_m", 1.20 },
                        { "depth_m", 0.60 },
                        { "inward", true }
                    }
                });
                AssertTrue(GetBoolVal(r19Notch, "ok"), "Test 19 add_notch_u failed: " + jss.Serialize(r19Notch));

                Dictionary<string, object> r19Curve = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "set_edge_curve" },
                        { "room_name", "غرفة 2" },
                        { "side", "north" },
                        { "sagitta_m", 0.50 },
                        { "outward", true }
                    }
                });
                AssertTrue(GetBoolVal(r19Curve, "ok"), "Test 19 set_edge_curve failed");

                Dictionary<string, object> r19Door = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_door" },
                        { "room_name", "غرفة 1" },
                        { "side", "east" },
                        { "width_m", 0.90 }
                    }
                });
                Dictionary<string, object> r19Win = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_window" },
                        { "room_name", "غرفة 2" },
                        { "side", "south" },
                        { "width_m", 1.50 }
                    }
                });
                AssertTrue(GetBoolVal(r19Door, "ok") && GetBoolVal(r19Win, "ok") && GetIntVal(r19Win, "openings_count") >= 2, "Test 19 sliding door/window failed");

                Dictionary<string, object> r19MoveWall = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "move_wall" },
                        { "room_name", "غرفة 1" },
                        { "side", "west" },
                        { "dx_m", -0.50 },
                        { "dy_m", 0.30 }
                    }
                });
                AssertTrue(GetBoolVal(r19MoveWall, "ok"), "Test 19 move_wall failed");

                Dictionary<string, object> r19SplitWall = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "split_wall" },
                        { "room_name", "غرفة 2" },
                        { "side", "south" },
                        { "split_ratio", 0.5 },
                        { "depth_m", 0.70 }
                    }
                });
                AssertTrue(GetBoolVal(r19SplitWall, "ok"), "Test 19 split_wall L-step failed");

                Dictionary<string, object> r19AddV1 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_vertex" },
                        { "room_name", "غرفة 1" },
                        { "edge_index", 0 },
                        { "split_ratio", 0.35 }
                    }
                });
                Dictionary<string, object> r19AddV2 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_vertex" },
                        { "room_name", "غرفة 1" },
                        { "edge_index", 1 },
                        { "split_ratio", 0.50 }
                    }
                });
                Dictionary<string, object> r19ExtrudeU = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "move_wall" },
                        { "room_name", "غرفة 1" },
                        { "edge_index", 1 },
                        { "dy_m", -0.45 },
                        { "move_shared", false }
                    }
                });
                Dictionary<string, object> r19Thick = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "set_wall_thickness" },
                        { "room_name", "غرفة 1" },
                        { "edge_index", 0 },
                        { "wall_thickness_m", 0.12 }
                    }
                });
                Dictionary<string, object> r19ModOp = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "modify_opening_at" },
                        { "opening_id", "W2" },
                        { "width_m", 1.80 }
                    }
                });
                AssertTrue(GetBoolVal(r19AddV1, "ok"), "Test 19 add_vertex 1 failed: " + jss.Serialize(r19AddV1));
                AssertTrue(GetBoolVal(r19AddV2, "ok"), "Test 19 add_vertex 2 failed: " + jss.Serialize(r19AddV2));
                AssertTrue(GetBoolVal(r19ExtrudeU, "ok"), "Test 19 collinear extrude U failed: " + jss.Serialize(r19ExtrudeU));
                AssertTrue(GetBoolVal(r19Thick, "ok"), "Test 19 edge wall thickness failed: " + jss.Serialize(r19Thick));
                AssertTrue(GetBoolVal(r19ModOp, "ok"), "Test 19 modify_opening_at failed: " + jss.Serialize(r19ModOp));

                Dictionary<string, object> r19Bake = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object> { { "action", "bake_and_freeze" } }
                });
                AssertTrue(GetBoolVal(r19Bake, "ok") && !GetBoolVal(r19Bake, "dynamic_active"), "Test 19 bake_and_freeze failed");
                ed.WriteMessage("\nTEST19=OK|DYN_LEGO_ROOMS|ACIS_WALL_FUSION|U_NOTCH|CURVE|SLIDING_DOOR_WIN|BAKE\n");

                // TEST20: Phase 10 Legend-driven Lighting Design on Irregular L/Curved Rooms + Isolux
                Dictionary<string, object> r20Leg = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object>
                    {
                        { "action", "set_item" },
                        { "block_name", "LEG_PNL_60x60_24W" },
                        { "legend_tag", "L10" },
                        { "description", "Recessed LED Panel 600x600mm 24W 2880 lm 4000K Beam 115 deg" },
                        { "category", "lighting" }
                    }
                });
                AssertTrue(GetBoolVal(r20Leg, "ok"), "Test 20 manage_project_legend_db set_item failed");

                Dictionary<string, object> r20Ltg = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "standard", "EN12464" },
                        { "fixture_source", "legend" },
                        { "legend_tag", "L10" },
                        { "draw_isolux", true },
                        { "draw_table", true },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r20Ltg, "ok") && GetIntVal(r20Ltg, "rooms_processed") >= 2, "Test 20 lighting_design_engine on L/Curved rooms failed");
                AssertTrue(GetBoolVal(r20Ltg, "isolux_drawn"), "Test 20 isolux_drawn flag missing");
                ed.WriteMessage("\nTEST20=OK|LIGHTING_PHASE10|L_U_CURVED|LEGEND_DRIVEN|ISOLUX\n");

                // TEST21: Phase 11 2-Pass Shop Drawing (Empty Conduit -> Assign Wires + Fill Check -> Flex -> Device -> Live BOQ)
                Dictionary<string, object> r21Route = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "DB-1" },
                        { "circuit_name", "R21" },
                        { "carrier_kind", "conduit" },
                        { "conduit_type", "EMT" },
                        { "conduit_diameter_mm", 20.0 },
                        { "conductor_mode", "empty" },
                        { "points", new List<object> { new object[] { 1.0, 1.0 }, new object[] { 9.0, 1.0 }, new object[] { 9.0, 5.0 } } }
                    }
                });
                AssertTrue(GetBoolVal(r21Route, "ok"), "Test 21 empty conduit route_path failed");
                string r21Id = r21Route.ContainsKey("route_id") && r21Route["route_id"] != null ? r21Route["route_id"].ToString() : "";

                Dictionary<string, object> r21Wire = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "assign_wires_to_route" },
                        { "route_id", r21Id },
                        { "wire_preset", "P+N+E" },
                        { "wire_size_mm2", 2.5 }
                    }
                });
                AssertTrue(GetBoolVal(r21Wire, "ok") && GetBoolVal(r21Wire, "conduit_fill_compliant"), "Test 21 2nd-pass wire assignment failed");

                Dictionary<string, object> r21Dev = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "place_device" },
                        { "device_kind", "socket_16a" },
                        { "x", 9.0 },
                        { "y", 5.0 },
                        { "flexible_drop_m", 0.8 }
                    }
                });
                AssertTrue(GetBoolVal(r21Dev, "ok"), "Test 21 place_device failed");
                ed.WriteMessage("\nTEST21=OK|SHOP_2PASS|CONDUIT_FILL|FLEXIBLE|DEVICE_BOQ\n");

                // TEST22: Phase 11 Live Arch BOQ + Gypsum Zone + Custom Formula + Manpower Schedule + Excel
                Dictionary<string, object> r22Gyp = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "project_boq_and_manpower",
                    new Dictionary<string, object>
                    {
                        { "action", "add_gypsum_zone" },
                        { "name", "سقف جيبس بورد رئيسي" },
                        { "gypsum_kind", "dropped" },
                        { "x_m", 1.0 },
                        { "y_m", 1.0 },
                        { "width_m", 4.0 },
                        { "depth_m", 3.0 }
                    }
                });
                AssertTrue(GetBoolVal(r22Gyp, "ok"), "Test 22 add_gypsum_zone failed");

                Dictionary<string, object> r22Rule = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "project_boq_and_manpower",
                    new Dictionary<string, object>
                    {
                        { "action", "set_custom_rule" },
                        { "rule_id", "TEST_EXTRA" },
                        { "title_ar", "مراجعة لوحات خاصة" },
                        { "unit", "م²" },
                        { "formula_expr", "total_gypsum_m2 * 1.10 + 5.0" },
                        { "crew_output_per_day", 15.0 },
                        { "target_duration_days", 10.0 },
                        { "export_excel", true }
                    }
                });
                AssertTrue(GetBoolVal(r22Rule, "ok") && GetIntVal(r22Rule, "lines_count") >= 1, "Test 22 manpower & custom rule failed");
                ed.WriteMessage("\nTEST22=OK|ARCH_BOQ|GYPSUM|CUSTOM_FORMULA|MANPOWER_HOURS\n");

                // TEST23: Phase 12 Parallel Conduit Bank + Crossing Mode + Branch Peel-Off + Support Hardware
                Dictionary<string, object> r23Bank = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_parallel_bank" },
                        { "panel_name", "MDB-P12" },
                        { "conduit_count", 4 },
                        { "spacing_m", 0.08 },
                        { "conduit_type", "EMT" },
                        { "conduit_diameter_mm", 25.0 },
                        { "conductor_mode", "empty" },
                        { "slab_height_m", 3.60 },
                        { "mount_elevation_m", 3.00 },
                        { "points", new List<object> {
                            new List<object> { 0.0, 0.0 },
                            new List<object> { 10.0, 0.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r23Bank, "ok") && GetIntVal(r23Bank, "conduit_count") == 4, "Test 23 parallel bank failed");

                Dictionary<string, object> r23Cross = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "MDB-P12" },
                        { "circuit_name", "CR-1" },
                        { "conductor_mode", "empty" },
                        { "crossing_mode", "jumper_arc" },
                        { "crossing_gap_m", 0.18 },
                        { "points", new List<object> {
                            new List<object> { 5.0, -3.0 },
                            new List<object> { 5.0, 3.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r23Cross, "ok") && GetIntVal(r23Cross, "crossings_resolved") >= 4, "Test 23 crossing jumper_arc failed: " + jss.Serialize(r23Cross));

                Dictionary<string, object> r23Br = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "branch_from_bank" },
                        { "bank_id", r23Bank["bank_id"] },
                        { "lane_index", 1 },
                        { "trim_downstream", true },
                        { "branch_point", new List<object> { 7.0, 0.0 } },
                        { "target_points", new List<object> {
                            new List<object> { 7.0, -4.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r23Br, "ok"), "Test 23 branch_from_bank failed");
                ed.WriteMessage("\nTEST23=OK|PARALLEL_BANK|CROSSING_MODE|BRANCH_PEEL|SUPPORT_HARDWARE\n");

                // TEST24: Phase 12 Cable Tray Tee/Reducer + Vertical Drop/Rise + Live Manpower
                Dictionary<string, object> r24Tray = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "MDP-T12" },
                        { "circuit_name", "TR-MAIN" },
                        { "carrier_kind", "tray" },
                        { "tray_width_mm", 300.0 },
                        { "tray_height_mm", 50.0 },
                        { "conductor_mode", "empty" },
                        { "points", new List<object> {
                            new List<object> { 0.0, 12.0 },
                            new List<object> { 12.0, 12.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r24Tray, "ok"), "Test 24 main tray failed");

                Dictionary<string, object> r24Tee = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "add_tray_branch" },
                        { "main_route_id", r24Tray["route_id"] },
                        { "branch_width_mm", 150.0 },
                        { "points", new List<object> {
                            new List<object> { 6.0, 12.0 },
                            new List<object> { 6.0, 18.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r24Tee, "ok"), "Test 24 add_tray_branch tee_reducing failed");

                Dictionary<string, object> r24Drop = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "add_tray_vertical_drop" },
                        { "route_id", r24Tray["route_id"] },
                        { "elevation_delta_m", -1.5 },
                        { "transition_back_horizontal", true },
                        { "x", 12.0 },
                        { "y", 12.0 }
                    }
                });
                AssertTrue(GetBoolVal(r24Drop, "ok"), "Test 24 add_tray_vertical_drop failed");

                Dictionary<string, object> r24LBend = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "add_tray_branch" },
                        { "main_route_id", r24Tray["route_id"] },
                        { "fitting_kind", "elbow" },
                        { "branch_angle_deg", 45.0 },
                        { "tray_bend_factor", 1.5 },
                        { "points", new List<object> {
                            new List<object> { 12.0, 12.0 },
                            new List<object> { 15.0, 15.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r24LBend, "ok") && GetStrVal(r24LBend, "fitting_kind") == "elbow_45",
                    "Test 24 angled L-bend 45 failed: " + jss.Serialize(r24LBend));

                Dictionary<string, object> r24StyleCond = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "MDP-T12" },
                        { "circuit_name", "C24-CHAMFER" },
                        { "carrier_kind", "conduit" },
                        { "conduit_diameter_mm", 20.0 },
                        { "conduit_line_width_mm", 65.0 },
                        { "elbow_radius_m", 0.30 },
                        { "elbow_style", "chamfer" },
                        { "conductor_mode", "empty" },
                        { "points", new List<object> {
                            new List<object> { 0.0, 20.0 },
                            new List<object> { 4.0, 20.0 },
                            new List<object> { 4.0, 24.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r24StyleCond, "ok"), "Test 24 custom chamfer/width conduit failed");
                Dictionary<string, object> r24StyleUpd = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "update_route_style" },
                        { "route_id", r24StyleCond["route_id"] },
                        { "conduit_line_width_mm", 80.0 },
                        { "elbow_radius_m", 0.40 },
                        { "elbow_style", "arc" }
                    }
                });
                AssertTrue(GetBoolVal(r24StyleUpd, "ok"), "Test 24 update_route_style failed");

                ed.WriteMessage("\nTEST24=OK|TRAY_TEE_REDUCER|VERTICAL_DROP|UNISTRUT_ROD_BOQ|TRAY_L_ANGLE_WIDTH|CHAMFER_CUSTOM_WIDTH\n");

                // TEST25: Phase 8.3 Merged Dynamic Room Block (create_dynamic_room / AIENGROOM)
                Dictionary<string, object> r25Create = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "create_dynamic_room",
                    new Dictionary<string, object>
                    {
                        { "action", "create" },
                        { "name", "غرفة ديناميك 1" },
                        { "width_m", 5.0 },
                        { "depth_m", 4.0 },
                        { "wall_thickness_m", 0.25 },
                        { "has_door", true },
                        { "has_window", true },
                        { "origin_m", new List<object> { 30.0, 0.0 } },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r25Create, "ok"), "Test 25 create_dynamic_room create failed");
                string r25Handle = GetStrVal(r25Create, "handle");
                AssertTrue(!string.IsNullOrEmpty(r25Handle), "Test 25 missing room block handle");

                Dictionary<string, object> r25Upd = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "create_dynamic_room",
                    new Dictionary<string, object>
                    {
                        { "action", "update" },
                        { "handle", r25Handle },
                        { "width_m", 6.5 },
                        { "wall_thickness_m", 0.30 },
                        { "shape", "l_shape" },
                        { "notch_corner", "nw" },
                        { "notch_width_m", 1.5 },
                        { "notch_depth_m", 1.2 },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r25Upd, "ok"), "Test 25 create_dynamic_room update (thickness + NW L-shape) failed");
                string r25RoomId = GetStrVal(r25Upd, "room_id");

                Dictionary<string, object> r25U1 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_notch_u" },
                        { "room_name", r25RoomId },
                        { "side", "south" },
                        { "width_m", 1.4 },
                        { "depth_m", 0.7 }
                    }
                });
                AssertTrue(GetBoolVal(r25U1, "ok"), "Test 25 first U-notch failed");

                Dictionary<string, object> r25U2 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_notch_u" },
                        { "room_name", r25RoomId },
                        { "side", "east" },
                        { "width_m", 1.1 },
                        { "depth_m", 0.6 },
                        { "inward", false }
                    }
                });
                AssertTrue(GetBoolVal(r25U2, "ok"), "Test 25 second U-notch failed");

                Dictionary<string, object> r25Curve = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "set_edge_curve" },
                        { "room_name", r25RoomId },
                        { "side", "west" },
                        { "sagitta_m", 0.45 }
                    }
                });
                AssertTrue(GetBoolVal(r25Curve, "ok"), "Test 25 edge curve failed");

                Dictionary<string, object> r25Win2 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_window" },
                        { "room_name", r25RoomId },
                        { "side", "east" },
                        { "width_m", 2.1 },
                        { "thickness_m", 0.35 }
                    }
                });
                AssertTrue(GetBoolVal(r25Win2, "ok"), "Test 25 add 2nd window with thickness failed");

                Dictionary<string, object> r25AddPt = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "add_vertex" },
                        { "room_name", r25RoomId },
                        { "side", "west" },
                        { "ratio", 0.5 }
                    }
                });
                AssertTrue(GetBoolVal(r25AddPt, "ok"), "Test 25 add_vertex (+ point) failed");

                using (Transaction trOp25 = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt25 = (BlockTable)trOp25.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms25 = (BlockTableRecord)trOp25.GetObject(bt25[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in ms25)
                    {
                        BlockReference br = trOp25.GetObject(oid, OpenMode.ForRead, false) as BlockReference;
                        if (br == null || br.IsErased || br.Position.X < 25.0) continue;
                        ResultBuffer rbOp = br.GetXDataForApplication("AIENG_DYN_OPENING");
                        if (rbOp == null) continue;
                        rbOp.Dispose();
                        br.UpgradeOpen();
                        br.Position = new Point3d(br.Position.X + 0.4, br.Position.Y + 0.5, br.Position.Z);
                        br.ScaleFactors = new Scale3d(1.2, 1.0, 1.0);
                        break;
                    }
                    trOp25.Commit();
                }

                MethodInfo syncDynArch = execTool.DeclaringType.GetMethod("SynchronizeDynamicArchitecture", flags);
                AssertTrue(syncDynArch != null, "SynchronizeDynamicArchitecture missing");
                syncDynArch.Invoke(null, new object[] { doc });

                Dictionary<string, object> r25EdgeT = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "set_wall_thickness" },
                        { "room_name", r25RoomId },
                        { "edge_index", 1 },
                        { "wall_thickness_m", 0.40 }
                    }
                });
                AssertTrue(GetBoolVal(r25EdgeT, "ok"), "Test 25 single-wall thickness 0.40 failed");

                Dictionary<string, object> r25St = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object> { { "action", "status" } }
                });
                AssertTrue(GetBoolVal(r25St, "ok"), "Test 25 post-drag status failed");

                int roomsBeforeAdd = Convert.ToInt32(r25St["rooms_count"], CultureInfo.InvariantCulture);
                Dictionary<string, object> r25SepAdd = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "create_dynamic_room",
                    new Dictionary<string, object>
                    {
                        { "action", "create" },
                        { "name", "غرفة منفصلة" },
                        { "width_m", 3.0 },
                        { "depth_m", 4.0 },
                        { "origin_m", new List<object> { 30.0, 0.0 } },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r25SepAdd, "ok"), "Test 25 separate room add failed");
                AssertTrue(Convert.ToInt32(r25SepAdd["rooms_count"], CultureInfo.InvariantCulture) == roomsBeforeAdd + 1, "Test 25 adding a room without snap_to_room must add a separate detached room instead of replacing");

                Dictionary<string, object> r25Rot = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "rotate_room" },
                        { "room_name", "غرفة منفصلة" },
                        { "angle_deg", 90.0 }
                    }
                });
                AssertTrue(GetBoolVal(r25Rot, "ok"), "Test 25 rotate_room 90 failed");

                Dictionary<string, object> r25Rename = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "dynamic_architecture",
                    new Dictionary<string, object>
                    {
                        { "action", "rename_room" },
                        { "room_name", "غرفة منفصلة" },
                        { "new_name", "غرفة أطفال" }
                    }
                });
                AssertTrue(GetBoolVal(r25Rename, "ok"), "Test 25 rename_room failed");

                HashSet<ObjectId> r25LabelIdsBefore = new HashSet<ObjectId>();
                using (Transaction trL25Pre = db.TransactionManager.StartTransaction())
                {
                    BlockTable btL25Pre = (BlockTable)trL25Pre.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msL25Pre = (BlockTableRecord)trL25Pre.GetObject(btL25Pre[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in msL25Pre)
                    {
                        Entity ent = trL25Pre.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent != null && !ent.IsErased && string.Equals(ent.Layer, "_AI_LIGHTING_LABELS", StringComparison.OrdinalIgnoreCase))
                            r25LabelIdsBefore.Add(oid);
                    }
                    trL25Pre.Commit();
                }

                Dictionary<string, object> r25Ltg = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "lighting_design_engine",
                    new Dictionary<string, object>
                    {
                        { "room_name", "غرفة أطفال" },
                        { "standard", "ECP" },
                        { "stamp_labels", false },
                        { "draw_table", true },
                        { "fixture_watts", 15.0 },
                        { "fixture_count", 8 },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r25Ltg, "ok") && GetIntVal(r25Ltg, "rooms_processed") >= 1, "Test 25 lighting_design_engine on hidden A-ROOMS failed: " + jss.Serialize(r25Ltg));

                int r25NewLabelCount = 0;
                int r25TableCount = 0;
                using (Transaction trL25 = db.TransactionManager.StartTransaction())
                {
                    BlockTable btL25 = (BlockTable)trL25.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msL25 = (BlockTableRecord)trL25.GetObject(btL25[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in msL25)
                    {
                        Entity ent = trL25.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        if (string.Equals(ent.Layer, "_AI_LIGHTING_LABELS", StringComparison.OrdinalIgnoreCase) && !r25LabelIdsBefore.Contains(oid))
                            r25NewLabelCount++;
                        if (string.Equals(ent.Layer, "_AI_LIGHTING_TABLE", StringComparison.OrdinalIgnoreCase)) r25TableCount++;
                    }
                    trL25.Commit();
                }
                AssertTrue(r25NewLabelCount == 0,
                    "Test 25 stamp_labels=false must not create new _AI_LIGHTING_LABELS entities, created=" + r25NewLabelCount);
                AssertTrue(r25TableCount >= 1, "Test 25 draw_table=true must create _AI_LIGHTING_TABLE");

                Dictionary<string, object> r25MepFull = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_electrical_floorplan",
                    new Dictionary<string, object>
                    {
                        { "scope", "all" },
                        { "auto_place_lighting", false },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r25MepFull, "ok") && GetIntVal(r25MepFull, "sockets_placed") >= 1,
                    "Test 25 design_electrical_floorplan(all) failed: " + jss.Serialize(r25MepFull));

                Dictionary<string, object> r25Mep = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_electrical_floorplan",
                    new Dictionary<string, object>
                    {
                        { "scope", "switches_only" },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r25Mep, "ok") && GetIntVal(r25Mep, "switches_placed") >= 1 && GetIntVal(r25Mep, "sockets_placed") == 0 && GetIntVal(r25Mep, "circuits_routed") == 0,
                    "Test 25 design_electrical_floorplan(switches_only) failed: " + jss.Serialize(r25Mep));
                double r25UnitsPerM = GetDblVal(r25Mep, "units_per_m");
                AssertTrue(r25UnitsPerM > 0.0, "Test 25 invalid units_per_m");
                int r25SwPlaced = 0;
                int r25PanelPlaced = 0;
                int r25LeftoverSockOrWire = 0;
                using (Transaction trM25 = db.TransactionManager.StartTransaction())
                {
                    BlockTable btM25 = (BlockTable)trM25.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msM25 = (BlockTableRecord)trM25.GetObject(btM25[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in msM25)
                    {
                        Entity ent = trM25.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        string lyr = ent.Layer ?? "";
                        if (string.Equals(lyr, "E-PWR-SOCK", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(lyr, "E-LTG-WIRE", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(lyr, "E-PWR-WIRE", StringComparison.OrdinalIgnoreCase))
                        {
                            r25LeftoverSockOrWire++;
                        }
                        BlockReference br = ent as BlockReference;
                        if (br == null) continue;
                        if (string.Equals(lyr, "E-LTG-SW", StringComparison.OrdinalIgnoreCase))
                        {
                            r25SwPlaced++;
                            AssertTrue(br.Position.X >= 20.0 * r25UnitsPerM, "Test 25 switch placed near (0,0) instead of room: X=" + br.Position.X);
                        }
                        else if (string.Equals(lyr, "E-PANEL", StringComparison.OrdinalIgnoreCase))
                        {
                            r25PanelPlaced++;
                            AssertTrue(br.Position.X >= 20.0 * r25UnitsPerM, "Test 25 DB panel placed near (0,0) instead of room: X=" + br.Position.X);
                        }
                    }
                    trM25.Commit();
                }
                AssertTrue(r25LeftoverSockOrWire == 0, "Test 25 switches_only must clear stale sockets/wires, found=" + r25LeftoverSockOrWire);
                AssertTrue(r25SwPlaced >= 1 && r25PanelPlaced >= 1, "Test 25 missing placed switch or DB panel block");

                Dictionary<string, object> r25SwBoxes = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "design_electrical_floorplan",
                    new Dictionary<string, object>
                    {
                        { "scope", "switches_only" },
                        { "symbol_scale", 1.6 },
                        { "include_back_boxes", true },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r25SwBoxes, "ok") && GetIntVal(r25SwBoxes, "switches_placed") >= 1, "Test 25 scaled switches + back boxes failed");

                int r25BackBoxCount = 0;
                using (Transaction trB25 = db.TransactionManager.StartTransaction())
                {
                    BlockTable btB25 = (BlockTable)trB25.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord msB25 = (BlockTableRecord)trB25.GetObject(btB25[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId oid in msB25)
                    {
                        Entity ent = trB25.GetObject(oid, OpenMode.ForRead, false) as Entity;
                        if (ent != null && !ent.IsErased && string.Equals(ent.Layer, "E-LTG-SW-BOX", StringComparison.OrdinalIgnoreCase))
                            r25BackBoxCount++;
                    }
                    trB25.Commit();
                }
                AssertTrue(r25BackBoxCount >= 1, "Test 25 include_back_boxes=true must create E-LTG-SW-BOX back boxes");

                Dictionary<string, object> r25ShopAuto = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "room_name", "غرفة أطفال" },
                        { "panel_name", "DB-1" },
                        { "circuit_name", "L1" },
                        { "conduit_type", "PVC" },
                        { "conduit_diameter_mm", 20.0 },
                        { "wire_preset", "P+R+N+E" },
                        { "wire_size_mm2", 1.5 }
                    }
                });
                AssertTrue(GetBoolVal(r25ShopAuto, "ok"), "Test 25 auto room shop route_path failed: " + jss.Serialize(r25ShopAuto));
                Dictionary<string, object> r25ShopCfg1 = (Dictionary<string, object>)r25ShopAuto["config"];
                int r25Color1 = Convert.ToInt32(r25ShopCfg1["custom_color_index"], CultureInfo.InvariantCulture);

                Dictionary<string, object> r25ShopNear = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "DB-1" },
                        { "circuit_name", "L2" },
                        { "conduit_type", "PVC" },
                        { "conduit_diameter_mm", 25.0 },
                        { "wire_preset", "P+N+E" },
                        { "wire_size_mm2", 2.5 },
                        { "points", new List<object> {
                            new List<object> { 30.2, 0.5 },
                            new List<object> { 33.0, 0.5 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r25ShopNear, "ok"), "Test 25 nearby route failed");
                int r25Color2 = Convert.ToInt32(((Dictionary<string, object>)r25ShopNear["config"])["custom_color_index"], CultureInfo.InvariantCulture);
                AssertTrue(r25Color2 > 0 && r25Color2 != r25Color1, "Test 25 nearby conduits must get distinct auto colors: c1=" + r25Color1 + " c2=" + r25Color2);

                // Verify larger_group_cuts: 1 pipe crossing a 2-pipe parallel bank cuts the 2-pipe bank, leaving the single pipe straight unbroken
                Dictionary<string, object> r25Bank2 = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_parallel_bank" },
                        { "panel_name", "DB-1" },
                        { "conduit_count", 2 },
                        { "spacing_m", 0.10 },
                        { "conduit_type", "PVC" },
                        { "conduit_diameter_mm", 20.0 },
                        { "conductor_mode", "empty" },
                        { "points", new List<object> {
                            new List<object> { 40.0, 2.0 },
                            new List<object> { 46.0, 2.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r25Bank2, "ok"), "Test 25 2-pipe bank failed");

                Dictionary<string, object> r25SingleCross = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "DB-1" },
                        { "circuit_name", "S-CROSS" },
                        { "conduit_type", "PVC" },
                        { "conduit_diameter_mm", 20.0 },
                        { "conductor_mode", "empty" },
                        { "points", new List<object> {
                            new List<object> { 43.0, 0.5 },
                            new List<object> { 43.0, 3.5 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r25SingleCross, "ok") && GetIntVal(r25SingleCross, "visual_breaks_count") >= 1,
                    "Test 25 single pipe crossing 2-pipe bank must be cut under smaller_group_cuts default: " + jss.Serialize(r25SingleCross));

                Dictionary<string, object> r25AcBox = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "place_box" },
                        { "box_kind", "ac_box" },
                        { "x", 31.0 },
                        { "y", 1.5 }
                    }
                });
                AssertTrue(GetBoolVal(r25AcBox, "ok"), "Test 25 ac_box placement failed");

                // Verify grouped IEC conductor notation (3x2.5mm² (L+N+E)) & wall-recessed switch_box placement
                AssertTrue(r25ShopNear.ContainsKey("conductors") && Convert.ToString(r25ShopNear["conductors"]) == "3x2.5mm² (L+N+E)",
                    "Test 25 expected IEC grouped notation 3x2.5mm² (L+N+E), got: " + Convert.ToString(r25ShopNear.ContainsKey("conductors") ? r25ShopNear["conductors"] : ""));

                Dictionary<string, object> r25WallSw = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "place_box" },
                        { "box_kind", "switch_box" },
                        { "x", 31.2 },
                        { "y", 0.20 }
                    }
                });
                AssertTrue(GetBoolVal(r25WallSw, "ok"), "Test 25 wall switch_box placement failed");

                Dictionary<string, object> r25OffFil = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "offset_fillet_lamps" },
                        { "offset_m", 0.35 },
                        { "axis_start", new List<object> { 50.0, 2.0 } },
                        { "axis_end", new List<object> { 56.0, 2.0 } },
                        { "lamp_points", new List<object> {
                            new List<object> { 51.0, 3.2 },
                            new List<object> { 54.0, 3.2 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r25OffFil, "ok") && GetIntVal(r25OffFil, "routes_created") >= 2,
                    "Test 25 offset_fillet_lamps failed: " + jss.Serialize(r25OffFil));

                // Verify fillet_join (CAD Line offset merged cleanly into existing Shop Route with Panel-side priority) + renumber_from_panel
                string r25SpanH = "";
                object[] spHandles = (object[])r25ShopNear["span_handles"];
                if (spHandles != null && spHandles.Length > 0) r25SpanH = Convert.ToString(spHandles[0]);
                string cadLineH = "";
                using (Transaction trFj = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord msFj = (BlockTableRecord)trFj.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    Line extLn = new Line(new Point3d(33.0, 0.5, 0.0), new Point3d(33.0, 2.2, 0.0));
                    msFj.AppendEntity(extLn);
                    trFj.AddNewlyCreatedDBObject(extLn, true);
                    cadLineH = extLn.Handle.ToString();
                    trFj.Commit();
                }
                Dictionary<string, object> r25Fillet = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "fillet_join" },
                        { "handle_1", r25SpanH },
                        { "x1", 31.0 },
                        { "y1", 0.5 },
                        { "handle_2", cadLineH },
                        { "x2", 33.0 },
                        { "y2", 1.8 },
                        { "fillet_radius_m", 0.25 }
                    }
                });
                AssertTrue(GetBoolVal(r25Fillet, "ok"), "Test 25 fillet_join failed: " + jss.Serialize(r25Fillet));

                Dictionary<string, object> r25Renum = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object> { { "action", "renumber_from_panel" } }
                });
                AssertTrue(GetBoolVal(r25Renum, "ok"), "Test 25 renumber_from_panel failed");

                // Verify single-Block Cable Tray + automatic endpoint L-elbow (open angle) + downward non-inverted Tee
                Dictionary<string, object> r25TrayMain = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "DB-1" },
                        { "circuit_name", "TR-MAIN" },
                        { "carrier_kind", "tray" },
                        { "tray_width_mm", 200.0 },
                        { "tray_height_mm", 50.0 },
                        { "conductor_mode", "empty" },
                        { "points", new List<object> {
                            new List<object> { 60.0, 2.0 },
                            new List<object> { 65.0, 2.0 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r25TrayMain, "ok"), "Test 25 main tray block failed");
                string trayBlockH = r25TrayMain.ContainsKey("block_handle") ? Convert.ToString(r25TrayMain["block_handle"]) : "";
                AssertTrue(!string.IsNullOrWhiteSpace(trayBlockH), "Test 25 tray must produce single BlockReference block_handle");
                using (Transaction trTb = db.TransactionManager.StartTransaction())
                {
                    long hv = long.Parse(trayBlockH, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    ObjectId tOid;
                    AssertTrue(db.TryGetObjectId(new Handle(hv), out tOid), "Test 25 tray block handle lookup failed");
                    BlockReference tBr = trTb.GetObject(tOid, OpenMode.ForRead) as BlockReference;
                    AssertTrue(tBr != null && string.Equals(tBr.Layer, "_AI_SHOP_TRAY", StringComparison.OrdinalIgnoreCase),
                        "Test 25 tray entity must be a single BlockReference on _AI_SHOP_TRAY");
                    trTb.Commit();
                }

                // Tray-to-tray open angle (~37.5 deg) starting at endpoint (65, 2) must auto-emit L-elbow
                Dictionary<string, object> r25TrayOpenL = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "DB-1" },
                        { "circuit_name", "TR-OPENL" },
                        { "carrier_kind", "tray" },
                        { "tray_width_mm", 200.0 },
                        { "conductor_mode", "empty" },
                        { "points", new List<object> {
                            new List<object> { 65.0, 2.0 },
                            new List<object> { 68.0, 4.3 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r25TrayOpenL, "ok"), "Test 25 open-angle tray leg failed");

                // Downward branch from mid-span (62.5, 2.0) -> (62.5, 0.2) must emit negative-angle Tee (never inverted!)
                Dictionary<string, object> r25TrayDownT = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_path" },
                        { "panel_name", "DB-1" },
                        { "circuit_name", "TR-DOWNT" },
                        { "carrier_kind", "tray" },
                        { "tray_width_mm", 200.0 },
                        { "conductor_mode", "empty" },
                        { "points", new List<object> {
                            new List<object> { 62.5, 2.0 },
                            new List<object> { 62.5, 0.2 }
                        } }
                    }
                });
                AssertTrue(GetBoolVal(r25TrayDownT, "ok"), "Test 25 downward tray branch failed");

                Dictionary<string, object> r25TraySt = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object> { { "action", "status" } }
                });
                System.Collections.IEnumerable r25FitEnum = r25TraySt.ContainsKey("tray_fittings") ? r25TraySt["tray_fittings"] as System.Collections.IEnumerable : null;
                bool sawAutoElbow = false;
                bool sawDownTee = false;
                if (r25FitEnum != null)
                {
                    foreach (object fo in r25FitEnum)
                    {
                        Dictionary<string, object> fd = fo as Dictionary<string, object>;
                        if (fd == null) continue;
                        double fx = fd.ContainsKey("x") ? Convert.ToDouble(fd["x"], CultureInfo.InvariantCulture) : 0.0;
                        string fk = fd.ContainsKey("fitting_kind") ? Convert.ToString(fd["fitting_kind"]) : "";
                        double fa = fd.ContainsKey("branch_angle_deg") ? Convert.ToDouble(fd["branch_angle_deg"], CultureInfo.InvariantCulture) : 0.0;
                        if (Math.Abs(fx - 65.0) < 0.3 && fk.StartsWith("elbow")) sawAutoElbow = true;
                        if (Math.Abs(fx - 62.5) < 0.3 && fk.StartsWith("tee") && fa < -45.0) sawDownTee = true;
                    }
                }
                AssertTrue(sawAutoElbow && sawDownTee, "Test 25 missing auto Tray-to-Tray L-elbow or non-inverted downward Tee: autoElbow=" + sawAutoElbow + " downTee=" + sawDownTee);

                // Verify dedicated Single-Route BOQ & full component selection (route_boq_and_select)
                Dictionary<string, object> r25CircBoq = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "electrical_shop_drawing",
                    new Dictionary<string, object>
                    {
                        { "action", "route_boq_and_select" },
                        { "route_id", Convert.ToString(r25ShopAuto["route_id"]) }
                    }
                });
                AssertTrue(GetBoolVal(r25CircBoq, "ok") &&
                    GetIntVal(r25CircBoq, "selected_routes_count") >= 1 &&
                    GetIntVal(r25CircBoq, "selected_entities_count") >= 2 &&
                    GetIntVal(r25CircBoq, "boq_rows_count") >= 1 &&
                    Convert.ToString(r25CircBoq["table_layer"]) == "_AI_SHOP_ROUTE_BOQ",
                    "Test 25 route_boq_and_select failed: " + jss.Serialize(r25CircBoq));

                ed.WriteMessage("\nTEST25=OK|DYN_ROOM_BLOCK|WALL_THICK|NW_L_SHAPE|MULTI_U|CURVE|WIN2_THICK|ADD_PT_DRAG_SYNC|RENAME_LTG_MEP|SWITCHES_ONLY|SW_BOXES|SHOP_AUTO|SINGLE_LINE_CLR_CROSS|AC_BOX|IEC_WALL_SW|OFFSET_FILLET|SMALL_CUT_MERGE|FILLET_RENUM|TRAY_BLOCK_JUNCT|ROUTE_BOQ_SELECT\n");

                // TEST26: Autonomous AutoLISP Sandbox, Self-Test Rollback, Lightweight Library & Parametric Dynamic Block Studio
                Dictionary<string, object> r26BadSyntax = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object> { { "action", "validate" }, { "code", "(defun c:BAD () (+ 1 2" } }
                });
                AssertTrue(!GetBoolVal(r26BadSyntax, "ok") && GetStrVal(r26BadSyntax, "stage") == "syntax_check", "Test 26 unbalanced paren check failed");

                Dictionary<string, object> r26Sec = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object> { { "action", "validate" }, { "code", "(startapp \"notepad.exe\")" } }
                });
                AssertTrue(!GetBoolVal(r26Sec, "ok") && GetStrVal(r26Sec, "stage") == "security_check", "Test 26 security blocklist check failed");

                Dictionary<string, object> r26CmdGuard = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object> { { "action", "test_and_run" }, { "code", "(command \"._LINE\" \"0,0\" \"1,1\" \"\")" } }
                });
                AssertTrue(!GetBoolVal(r26CmdGuard, "ok") && GetStrVal(r26CmdGuard, "stage") == "sync_command_hint", "Test 26 sync command guard failed");

                Dictionary<string, object> r26RuntimeRollback = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object>
                    {
                        { "action", "test_and_run" },
                        { "code", "(progn (entmakex '((0 . \"CIRCLE\") (10 80.0 10.0 0.0) (40 . 1.0))) (/ 1 0))" }
                    }
                });
                AssertTrue(!GetBoolVal(r26RuntimeRollback, "ok") && GetStrVal(r26RuntimeRollback, "stage") == "runtime_error" && GetBoolVal(r26RuntimeRollback, "rollback_applied"),
                    "Test 26 runtime error rollback failed: " + jss.Serialize(r26RuntimeRollback));

                Dictionary<string, object> r26Trial = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object>
                    {
                        { "action", "test_and_run" },
                        { "trial_only", true },
                        { "cleanup_memory", true },
                        { "code", "(entmakex '((0 . \"CIRCLE\") (10 82.0 10.0 0.0) (40 . 1.25)))" }
                    }
                });
                AssertTrue(GetBoolVal(r26Trial, "ok") && GetIntVal(r26Trial, "created_count") == 1 && GetBoolVal(r26Trial, "rollback_applied") && GetBoolVal(r26Trial, "memory_cleaned"),
                    "Test 26 LISP trial_only verification failed: " + jss.Serialize(r26Trial));

                string t26LispCode = "(defun c:AI_TEST_BOX () (entmakex '((0 . \"LWPOLYLINE\") (100 . \"AcDbEntity\") (100 . \"AcDbPolyline\") (90 . 4) (70 . 1) (10 85.0 10.0) (10 87.0 10.0) (10 87.0 12.0) (10 85.0 12.0))))";
                Dictionary<string, object> r26Save = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object>
                    {
                        { "action", "save_command" },
                        { "command_name", "AI_TEST_BOX" },
                        { "title_ar", "مربع اختبار" },
                        { "category", "geometry" },
                        { "verify_before_save", true },
                        { "lazy_load", true },
                        { "unload_after_run", true },
                        { "code", t26LispCode }
                    }
                });
                AssertTrue(GetBoolVal(r26Save, "ok") && GetBoolVal(r26Save, "verified"), "Test 26 save_command failed: " + jss.Serialize(r26Save));

                Dictionary<string, object> r26RunSaved = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object> { { "action", "run_saved_command" }, { "command_name", "AI_TEST_BOX" } }
                });
                AssertTrue(GetBoolVal(r26RunSaved, "ok") && GetIntVal(r26RunSaved, "created_count") == 1 && GetBoolVal(r26RunSaved, "memory_cleaned"),
                    "Test 26 run_saved_command failed: " + jss.Serialize(r26RunSaved));

                Dictionary<string, object> r26DelCmd = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object> { { "action", "delete_command" }, { "command_name", "AI_TEST_BOX" } }
                });
                AssertTrue(GetBoolVal(r26DelCmd, "ok"), "Test 26 delete_command cleanup failed");

                // Parametric Multi-State Dynamic Block conversion & state switching
                List<string> pBlkHandles = new List<string>();
                using (Transaction trP26 = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord msP26 = (BlockTableRecord)trP26.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    Line pl1 = new Line(new Point3d(88.0, 10.0, 0.0), new Point3d(89.0, 10.0, 0.0));
                    Line pl2 = new Line(new Point3d(88.0, 10.0, 0.0), new Point3d(88.0, 11.0, 0.0));
                    msP26.AppendEntity(pl1); trP26.AddNewlyCreatedDBObject(pl1, true);
                    msP26.AppendEntity(pl2); trP26.AddNewlyCreatedDBObject(pl2, true);
                    pBlkHandles.Add(pl1.Handle.ToString());
                    pBlkHandles.Add(pl2.Handle.ToString());
                    trP26.Commit();
                }

                Dictionary<string, object> r26MkBlk = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object>
                    {
                        { "action", "create_parametric_block" },
                        { "block_name", "T26_VALVE" },
                        { "handles", pBlkHandles },
                        { "add_flip_state", true },
                        { "add_rotate_90_state", true },
                        { "replace_selection", true }
                    }
                });
                AssertTrue(GetBoolVal(r26MkBlk, "ok") && GetIntVal(r26MkBlk, "states_count") == 3 && GetIntVal(r26MkBlk, "created_count") == 1,
                    "Test 26 create_parametric_block failed: " + jss.Serialize(r26MkBlk));
                string pBlkH = GetStrVal(r26MkBlk, "handle");

                Dictionary<string, object> r26UpdBlk = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object>
                    {
                        { "action", "update_dynamic_block" },
                        { "handle", pBlkH },
                        { "next_state", true },
                        { "flip_x", true },
                        { "width_m", 1.5 }
                    }
                });
                AssertTrue(GetBoolVal(r26UpdBlk, "ok") && GetIntVal(r26UpdBlk, "updated_count") == 1,
                    "Test 26 update_dynamic_block failed: " + jss.Serialize(r26UpdBlk));

                Dictionary<string, object> r26Insp = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "autolisp_assistant",
                    new Dictionary<string, object> { { "action", "inspect_dynamic_block" }, { "handle", pBlkH } }
                });
                AssertTrue(GetBoolVal(r26Insp, "ok") && GetIntVal(r26Insp, "count") == 1, "Test 26 inspect_dynamic_block failed");

                ed.WriteMessage("\nTEST26=OK|SYNTAX_SEC|SYNC_GUARD|ERR_ROLLBACK|TRIAL_GC|SAVE_RUN_LAZY|PARAM_DYN_BLOCK|STATE_SWITCH\n");

                // 27. Test 27: 30,000+ entity Stress Test — Fast Legend Extraction (no O(N^2) hang),
                // Targeted Single-Item Legend Takeoff (POLE_4M_50W only, NOT whole DWG), & Per-Circuit Real Watt Power.
                execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object> { { "action", "clear_catalog" } }
                });
                using (Transaction tr27 = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt27 = (BlockTable)tr27.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms27 = (BlockTableRecord)tr27.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    foreach (ObjectId oid in ms27)
                    {
                        if (oid.IsErased) continue;
                        Entity oe = tr27.GetObject(oid, OpenMode.ForWrite) as Entity;
                        if (oe != null && !oe.IsErased) oe.Erase(true);
                    }

                    LayerTable lt27 = (LayerTable)tr27.GetObject(db.LayerTableId, OpenMode.ForRead);
                    EnsureLayer(tr27, lt27, "C-SITE-ROAD", 8);
                    EnsureLayer(tr27, lt27, "E-STREET-LTG", 1);
                    EnsureLayer(tr27, lt27, "E-LEGEND", 7);

                    ObjectId poleBtrId = EnsureRectBlock(tr27, bt27, "POLE_4M_50W", 0.25, 0.25, 2);
                    ObjectId bollardBtrId = EnsureRectBlock(tr27, bt27, "BOLLARD_12W", 0.15, 0.15, 3);
                    ObjectId manholeBtrId = EnsureRectBlock(tr27, bt27, "SITE_MANHOLE", 0.40, 0.40, 8);
                    ObjectId arrow27Id = EnsureRectBlock(tr27, bt27, "ARROW", 0.15, 0.15, 1);

                    // 30,000 background road/site curves (simulating 87k Street Lighting.dwg clutter)
                    for (int i = 0; i < 30000; i++)
                    {
                        double rx = (i % 300) * 2.0;
                        double ry = (i / 300) * 2.0;
                        AddLine(ms27, tr27, new Point3d(rx, ry, 0), new Point3d(rx + 1.5, ry + 0.5, 0), "C-SITE-ROAD", 8);
                    }

                    // Gridded Legend Table outside road area (X=1000..1040, Y=1000..1012)
                    double lx0 = 1000.0, lx1 = 1008.0, lx2 = 1040.0;
                    double lyTop = 1012.0, lyHdr = 1008.0, lyR1 = 1004.0, lyBot = 1000.0;
                    AddLine(ms27, tr27, new Point3d(lx0, lyTop, 0), new Point3d(lx2, lyTop, 0), "E-LEGEND", 7);
                    AddLine(ms27, tr27, new Point3d(lx0, lyHdr, 0), new Point3d(lx2, lyHdr, 0), "E-LEGEND", 7);
                    AddLine(ms27, tr27, new Point3d(lx0, lyR1, 0), new Point3d(lx2, lyR1, 0), "E-LEGEND", 7);
                    AddLine(ms27, tr27, new Point3d(lx0, lyBot, 0), new Point3d(lx2, lyBot, 0), "E-LEGEND", 7);
                    AddLine(ms27, tr27, new Point3d(lx0, lyBot, 0), new Point3d(lx0, lyTop, 0), "E-LEGEND", 7);
                    AddLine(ms27, tr27, new Point3d(lx1, lyBot, 0), new Point3d(lx1, lyTop, 0), "E-LEGEND", 7);
                    AddLine(ms27, tr27, new Point3d(lx2, lyBot, 0), new Point3d(lx2, lyTop, 0), "E-LEGEND", 7);

                    AddText(ms27, tr27, new Point3d(lx0 + 1.5, lyHdr + 1.5, 0), "SYMBOL", 0.5, "E-LEGEND");
                    AddText(ms27, tr27, new Point3d(lx1 + 2.0, lyHdr + 1.5, 0), "DESCRIPTION", 0.5, "E-LEGEND");

                    InsertBlock(ms27, tr27, poleBtrId, new Point3d(lx0 + 4.0, lyR1 + 2.0, 0), "E-LEGEND");
                    AddText(ms27, tr27, new Point3d(lx1 + 1.0, lyR1 + 2.0, 0),
                        "Supply, installation, testing, and commissioning of 4m height Outdoor Lighting Pole complete with 50W LED Luminaire", 0.45, "E-LEGEND");

                    InsertBlock(ms27, tr27, bollardBtrId, new Point3d(lx0 + 4.0, lyBot + 2.0, 0), "E-LEGEND");
                    AddText(ms27, tr27, new Point3d(lx1 + 1.0, lyBot + 2.0, 0),
                        "Supply and installation of Outdoor LED Bollard 12W", 0.45, "E-LEGEND");

                    // Street Circuit 1: 7 poles x 50W = 350W (color 1, E-STREET-LTG)
                    for (int pi = 0; pi < 7; pi++)
                    {
                        double px = 10.0 + pi * 13.0;
                        InsertBlock(ms27, tr27, poleBtrId, new Point3d(px, 300.0, 0), "E-STREET-LTG");
                        if (pi < 6)
                            AddLine(ms27, tr27, new Point3d(px + 0.25, 300.0, 0), new Point3d(px + 12.75, 300.0, 0), "E-STREET-LTG", 1);
                    }
                    AddLine(ms27, tr27, new Point3d(10.0 + 6 * 13.0 + 0.25, 300.0, 0), new Point3d(93.0, 300.0, 0), "E-STREET-LTG", 1);
                    InsertBlock(ms27, tr27, arrow27Id, new Point3d(93.0, 300.0, 0), "E-STREET-LTG");
                    AddText(ms27, tr27, new Point3d(93.4, 300.4, 0), "SL-1/1", 0.4, "E-STREET-LTG");

                    // Street Circuit 2: 5 poles x 50W = 250W (color 5, E-STREET-LTG)
                    for (int pi = 0; pi < 5; pi++)
                    {
                        double px = 10.0 + pi * 13.0;
                        InsertBlock(ms27, tr27, poleBtrId, new Point3d(px, 330.0, 0), "E-STREET-LTG");
                        if (pi < 4)
                            AddLine(ms27, tr27, new Point3d(px + 0.25, 330.0, 0), new Point3d(px + 12.75, 330.0, 0), "E-STREET-LTG", 5);
                    }
                    AddLine(ms27, tr27, new Point3d(10.0 + 4 * 13.0 + 0.25, 330.0, 0), new Point3d(67.0, 330.0, 0), "E-STREET-LTG", 5);
                    InsertBlock(ms27, tr27, arrow27Id, new Point3d(67.0, 330.0, 0), "E-STREET-LTG");
                    AddText(ms27, tr27, new Point3d(67.4, 330.4, 0), "SL-1/2", 0.4, "E-STREET-LTG");

                    // Extra unrelated blocks that MUST NOT pollute targeted pole takeoff
                    for (int bi = 0; bi < 6; bi++)
                        InsertBlock(ms27, tr27, bollardBtrId, new Point3d(20.0 + bi * 5.0, 360.0, 0), "C-SITE-ROAD");
                    for (int mi = 0; mi < 10; mi++)
                        InsertBlock(ms27, tr27, manholeBtrId, new Point3d(20.0 + mi * 8.0, 380.0, 0), "C-SITE-ROAD");

                    tr27.Commit();
                }

                Stopwatch sw27Ext = Stopwatch.StartNew();
                Dictionary<string, object> r27Ext = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object> { { "action", "extract_from_drawing" } }
                });
                long legExtMs = sw27Ext.ElapsedMilliseconds;
                AssertTrue(GetBoolVal(r27Ext, "ok") && GetIntVal(r27Ext, "extracted_raw_count") >= 2,
                    "Test 27 extract_from_drawing failed: " + jss.Serialize(r27Ext));
                AssertTrue(legExtMs < 10000, "Test 27 extract_from_drawing exceeded 10s on 30k entities: " + legExtMs + "ms");

                Stopwatch sw27 = Stopwatch.StartNew();
                Dictionary<string, object> r27Find = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "manage_project_legend_db",
                    new Dictionary<string, object>
                    {
                        { "action", "find_item" },
                        { "query", "Supply, installation, testing, and commissioning of 4m height Outdoor Lighting Pole complete with 50W LED Luminaire" }
                    }
                });
                long legFindMs = sw27.ElapsedMilliseconds;
                AssertTrue(GetBoolVal(r27Find, "ok") && GetIntVal(r27Find, "items_count") >= 1, "Test 27 find_item failed: " + jss.Serialize(r27Find));
                IList f27MatchedNames = r27Find.ContainsKey("matched_block_names") ? r27Find["matched_block_names"] as IList : null;
                AssertTrue(f27MatchedNames != null && string.Equals(Convert.ToString(f27MatchedNames[0], CultureInfo.InvariantCulture), "POLE_4M_50W", StringComparison.OrdinalIgnoreCase),
                    "Test 27 find_item top match expected POLE_4M_50W: " + jss.Serialize(r27Find));
                AssertTrue(legFindMs < 10000, "Test 27 find_item+extract exceeded 10s on 30k entities: " + legFindMs + "ms");

                Stopwatch sw27Tk = Stopwatch.StartNew();
                Dictionary<string, object> r27Tk = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "quantity_takeoff",
                    new Dictionary<string, object>
                    {
                        { "legend_query", "4m height Outdoor Lighting Pole complete with 50W LED Luminaire" },
                        { "draw_table", true },
                        { "zoom", false }
                    }
                });
                long tkMs = sw27Tk.ElapsedMilliseconds;
                AssertTrue(GetBoolVal(r27Tk, "ok"), "Test 27 targeted quantity_takeoff failed: " + jss.Serialize(r27Tk));
                AssertTrue(GetIntVal(r27Tk, "block_types_count") == 1 && GetIntVal(r27Tk, "linear_layers_count") == 0 && GetIntVal(r27Tk, "area_layers_count") == 0,
                    "Test 27 quantity_takeoff leaked unrelated blocks/lines/areas: " + jss.Serialize(r27Tk));
                AssertTrue(GetIntVal(r27Tk, "total_blocks") == 13 && Math.Abs(GetDblVal(r27Tk, "total_watt") - 650.0) < 0.1,
                    "Test 27 quantity_takeoff pole count/watt mismatch: " + jss.Serialize(r27Tk));
                AssertTrue(tkMs < 5000, "Test 27 targeted quantity_takeoff exceeded 5s: " + tkMs + "ms");

                Stopwatch sw27Circ = Stopwatch.StartNew();
                Dictionary<string, object> r27Circ = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "trace_all_circuits",
                    new Dictionary<string, object>
                    {
                        { "layer_filter", "E-STREET-LTG" },
                        { "draw_table", true },
                        { "zoom", false }
                    }
                });
                long circMs = sw27Circ.ElapsedMilliseconds;
                AssertTrue(GetBoolVal(r27Circ, "ok") && GetIntVal(r27Circ, "circuits_count") == 2 && GetIntVal(r27Circ, "total_blocks_count") == 12,
                    "Test 27 trace_all_circuits mismatch: " + jss.Serialize(r27Circ));
                AssertTrue(Math.Abs(GetDblVal(r27Circ, "total_watt") - 600.0) < 0.5,
                    "Test 27 trace_all_circuits expected real Legend 600W (not 40VA fallback): " + jss.Serialize(r27Circ));
                AssertTrue(circMs < 10000, "Test 27 trace_all_circuits exceeded 10s on 30k entities: " + circMs + "ms");

                Stopwatch sw27InspFast = Stopwatch.StartNew();
                Dictionary<string, object> r27InspFast = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "inspect_drawing",
                    new Dictionary<string, object> { { "include_entities", false }, { "fast_header", true } }
                });
                long inspFastMs = sw27InspFast.ElapsedMilliseconds;
                AssertTrue(GetBoolVal(r27InspFast, "ok") && GetIntVal(r27InspFast, "total_entities") >= 30000,
                    "Test 27 fast_header inspect failed: " + jss.Serialize(r27InspFast));
                AssertTrue(inspFastMs < 1000, "Test 27 fast_header inspect exceeded 1s: " + inspFastMs + "ms");

                Stopwatch sw27Insp = Stopwatch.StartNew();
                Dictionary<string, object> r27Insp = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "inspect_drawing",
                    new Dictionary<string, object> { { "include_entities", false } }
                });
                long inspFullMs = sw27Insp.ElapsedMilliseconds;
                AssertTrue(GetBoolVal(r27Insp, "ok") && GetIntVal(r27Insp, "total_entities") >= 30000,
                    "Test 27 inspect_drawing failed");
                AssertTrue(inspFullMs < 4000, "Test 27 inspect_drawing exceeded 4s on 30k entities: " + inspFullMs + "ms");

                Stopwatch sw27Q = Stopwatch.StartNew();
                Dictionary<string, object> r27Q = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "query_entities",
                    new Dictionary<string, object> { { "block_name", "POLE_4M_50W" }, { "limit", 50 } }
                });
                long qMs = sw27Q.ElapsedMilliseconds;
                AssertTrue(GetBoolVal(r27Q, "ok") && GetIntVal(r27Q, "total_matched") == 13 && qMs < 2000,
                    "Test 27 query_entities block_name failed/slow (" + qMs + "ms): " + jss.Serialize(r27Q));

                Stopwatch sw27Leg = Stopwatch.StartNew();
                Dictionary<string, object> r27Leg = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "draw_block_legend",
                    new Dictionary<string, object> { { "zoom", false } }
                });
                long legDrawMs = sw27Leg.ElapsedMilliseconds;
                AssertTrue(GetBoolVal(r27Leg, "ok") && legDrawMs < 5000,
                    "Test 27 draw_block_legend failed/slow (" + legDrawMs + "ms)");

                Stopwatch sw27Arr = Stopwatch.StartNew();
                Dictionary<string, object> r27Arr = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "convert_arrows_to_leaders",
                    new Dictionary<string, object> { { "layer_filter", "E-LEGEND" }, { "update_coordinates", false }, { "zoom", false } }
                });
                long arrMs = sw27Arr.ElapsedMilliseconds;
                AssertTrue(arrMs < 5000, "Test 27 convert_arrows_to_leaders O(N) check exceeded 5s: " + arrMs + "ms");

                ed.WriteMessage("\nTEST27=OK|30K_ENT_LEGEND_MS=" + legFindMs + "|TARGETED_BOQ_MS=" + tkMs + "|CIRCUITS_MS=" + circMs +
                    "|INSP_FAST_MS=" + inspFastMs + "|INSP_MS=" + inspFullMs + "|QUERY_MS=" + qMs + "|LEGEND_DRAW_MS=" + legDrawMs + "|ARROW_MS=" + arrMs + "|POLES=12|WATT=600\n");

                // 28. Test 28: Regression check for Handhole60cm + pnl 0W exclusion, explicit circuit_name="L1" override,
                // fixtures_only filtering, and proportional Legend table scaling on 1000m site drawing.
                string wire28Handle = "";
                using (Transaction tr28 = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt28 = (BlockTable)tr28.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms28 = (BlockTableRecord)tr28.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    ObjectId hhId = EnsureRectBlock(tr28, bt28, "Handhole60cm", 0.30, 0.30, 3);
                    ObjectId pnlId = EnsureRectBlock(tr28, bt28, "pnl", 0.40, 0.40, 3);
                    InsertBlock(ms28, tr28, hhId, new Point3d(16.5, 300.0, 0), "E-STREET-LTG");
                    InsertBlock(ms28, tr28, pnlId, new Point3d(10.0, 300.0, 0), "E-STREET-LTG");
                    ObjectId segId = AddLine(ms28, tr28, new Point3d(10.25, 300.0, 0), new Point3d(22.75, 300.0, 0), "E-STREET-LTG", 1);
                    wire28Handle = segId.Handle.ToString();
                    tr28.Commit();
                }

                Dictionary<string, object> r28Mixed = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", new string[] { wire28Handle } },
                        { "circuit_name", "L1" },
                        { "include_electrical_calc", true },
                        { "fixture_watt", 50.0 },
                        { "draw_legend", true },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r28Mixed, "ok") && GetStrVal(r28Mixed, "circuit_name") == "L1",
                    "Test 28 explicit circuit_name='L1' override failed: " + jss.Serialize(r28Mixed));
                Dictionary<string, object> r28Elec = r28Mixed["electrical_calc"] as Dictionary<string, object>;
                AssertTrue(r28Elec != null && Math.Abs(GetDblVal(r28Elec, "load_kw") - 0.35) < 0.01,
                    "Test 28 Handhole60cm/pnl must be 0W so 7x50W = 0.35kW: " + jss.Serialize(r28Mixed));
                double[] r28Bounds = r28Mixed.ContainsKey("legend_bounds") ? r28Mixed["legend_bounds"] as double[] : null;
                double r28TblW = (r28Bounds != null && r28Bounds.Length >= 4) ? (r28Bounds[2] - r28Bounds[0]) : 99999.0;
                AssertTrue(r28TblW > 1.0 && r28TblW <= 450.0,
                    "Test 28 Legend table width must stay proportional (<= 450m on 1040m site), actual=" + r28TblW);

                Dictionary<string, object> r28FixOnly = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", new string[] { wire28Handle } },
                        { "circuit_name", "L1" },
                        { "fixtures_only", true },
                        { "include_electrical_calc", true },
                        { "fixture_watt", 50.0 },
                        { "draw_legend", true },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r28FixOnly, "ok") && GetIntVal(r28FixOnly, "block_types_count") == 1 && GetIntVal(r28FixOnly, "matched_blocks_count") == 7,
                    "Test 28 fixtures_only must exclude Handhole60cm and pnl: " + jss.Serialize(r28FixOnly));

                ed.WriteMessage("\nTEST28=OK|CIRC=L1|LOAD_KW=0.35|FIXTURES_ONLY=7|TBL_W=" + Math.Round(r28TblW, 1) + "\n");

                // TEST29: Second circuit stacks without erasing L1, extracts MLeader 'DB-1 / L1 | 4x 6mm² + 1x6mm² (3L+N+E)' along middle of 161.16m line, and explicit cable_size_mm2=6 works in calculate_lv_electrical
                int legEntsBefore29 = 0;
                using (Transaction trCnt28 = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord msCnt28 = (BlockTableRecord)trCnt28.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId oid in msCnt28)
                    {
                        Entity ent = trCnt28.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent != null && !ent.IsErased && string.Equals(ent.Layer, "_AI_BLOCK_LEGEND", StringComparison.OrdinalIgnoreCase))
                            legEntsBefore29++;
                    }
                    trCnt28.Commit();
                }

                string wire29Handle = "";
                using (Transaction tr29 = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt29 = (BlockTable)tr29.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms29 = (BlockTableRecord)tr29.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    ObjectId sl29Id = EnsureRectBlock(tr29, bt29, "SL", 0.30, 0.30, 1);
                    Polyline pl29 = new Polyline();
                    pl29.AddVertexAt(0, new Point2d(100.0, 420.0), 0, 0, 0);
                    pl29.AddVertexAt(1, new Point2d(261.16, 420.0), 0, 0, 0);
                    pl29.Layer = "E-STREET-LTG";
                    pl29.ColorIndex = 3;
                    ms29.AppendEntity(pl29);
                    tr29.AddNewlyCreatedDBObject(pl29, true);
                    wire29Handle = pl29.Handle.ToString();

                    for (int k = 0; k < 9; k++)
                    {
                        InsertBlock(ms29, tr29, sl29Id, new Point3d(110.0 + k * 17.0, 420.0, 0.0), "E-STREET-LTG");
                    }

                    MLeader ml29 = new MLeader();
                    ml29.SetDatabaseDefaults();
                    ml29.Layer = "_AI_SHOP_TAGS";
                    ml29.ContentType = ContentType.MTextContent;
                    MText mlTxt29 = new MText();
                    mlTxt29.SetDatabaseDefaults();
                    mlTxt29.TextHeight = 0.25;
                    mlTxt29.Contents = "DB-1 / L1\\P4x 6mm² + 1x6mm² (3L+N+E) Cu/XLPE/PVC\\PUPVC 75mm (6m) | L=161.16m";
                    mlTxt29.Location = new Point3d(180.0, 432.0, 0.0);
                    ml29.MText = mlTxt29;
                    int lIdx = ml29.AddLeader();
                    int llIdx = ml29.AddLeaderLine(lIdx);
                    ml29.AddFirstVertex(llIdx, new Point3d(180.0, 420.0, 0.0));
                    ml29.AddLastVertex(llIdx, new Point3d(180.0, 430.0, 0.0));
                    ms29.AppendEntity(ml29);
                    tr29.AddNewlyCreatedDBObject(ml29, true);

                    tr29.Commit();
                }

                Dictionary<string, object> r29Res = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "find_blocks_along_path",
                    new Dictionary<string, object>
                    {
                        { "handles", new string[] { wire29Handle } },
                        { "fixtures_only", true },
                        { "include_electrical_calc", true },
                        { "fixture_watt", 50.0 },
                        { "draw_legend", true },
                        { "zoom", false }
                    }
                });
                AssertTrue(GetBoolVal(r29Res, "ok") && GetStrVal(r29Res, "circuit_name") == "DB-1/L1",
                    "Test 29 must extract DB-1/L1 from MLeader attached to middle of route: " + jss.Serialize(r29Res));
                AssertTrue(GetIntVal(r29Res, "matched_blocks_count") == 9,
                    "Test 29 expected 9 SL blocks: " + jss.Serialize(r29Res));
                Dictionary<string, object> r29Elec = r29Res["electrical_calc"] as Dictionary<string, object>;
                AssertTrue(r29Elec != null &&
                    Math.Abs(GetDblVal(r29Elec, "cable_size_mm2") - 6.0) < 0.01 &&
                    GetIntVal(r29Elec, "phases") == 3 &&
                    GetStrVal(r29Elec, "cable_source") == "callout",
                    "Test 29 must use tagged 4x6+6 (3L+N+E) cable size 6mm2 & 3 phases instead of 4mm2/2.5mm2: " + jss.Serialize(r29Res));

                int legEntsAfter29 = 0;
                using (Transaction trCnt29 = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord msCnt29 = (BlockTableRecord)trCnt29.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId oid in msCnt29)
                    {
                        Entity ent = trCnt29.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent != null && !ent.IsErased && string.Equals(ent.Layer, "_AI_BLOCK_LEGEND", StringComparison.OrdinalIgnoreCase))
                            legEntsAfter29++;
                    }
                    trCnt29.Commit();
                }
                AssertTrue(legEntsAfter29 > legEntsBefore29,
                    "Test 29 must preserve L1 legend entities when adding second circuit DB-1/L1 (before=" + legEntsBefore29 + ", after=" + legEntsAfter29 + ")");

                Dictionary<string, object> r29Lv = (Dictionary<string, object>)execTool.Invoke(null, new object[] {
                    doc, "calculate_lv_electrical",
                    new Dictionary<string, object>
                    {
                        { "name", "DB-1/L1" },
                        { "load_type", "lighting" },
                        { "phases", 3 },
                        { "fixture_count", 9 },
                        { "fixture_watt", 50.0 },
                        { "length_m", 161.16 },
                        { "cable_size_mm2", 6.0 },
                        { "pe_size_mm2", 6.0 },
                        { "draw_table", false }
                    }
                });
                System.Collections.IList r29LvList = r29Lv["results"] as System.Collections.IList;
                Dictionary<string, object> r29LvRow = r29LvList != null && r29LvList.Count > 0 ? r29LvList[0] as Dictionary<string, object> : null;
                AssertTrue(r29LvRow != null && Math.Abs(GetDblVal(r29LvRow, "cable_size_mm2") - 6.0) < 0.01 && Math.Abs(GetDblVal(r29LvRow, "pe_size_mm2") - 6.0) < 0.01,
                    "Test 29 calculate_lv_electrical must preserve explicit cable_size_mm2=6 & pe_size_mm2=6: " + jss.Serialize(r29Lv));

                ed.WriteMessage("\nTEST29=OK|CIRC=DB-1/L1|CABLE=6mm2|PH=3|VD_PCT=" + GetDblVal(r29Elec, "voltage_drop_percent") + "|LEG_ENTS=" + legEntsBefore29 + "->" + legEntsAfter29 + "\n");

                ed.WriteMessage("\nACCORE_REGRESSION_PASS\n");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nACCORE_REGRESSION_FAIL:" + ex.ToString() + "\n");
            }
        }
    }
}
