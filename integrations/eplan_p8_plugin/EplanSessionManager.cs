using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Eplan.EplApi.DataModel;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Owns a dedicated STA thread for EPLAN P8 2022 EplApplication and DataModel operations,
    /// guaranteeing thread affinity, pre-open backups for mutations, and explicit Project.Close().
    /// </summary>
    internal sealed class EplanSessionManager : IDisposable
    {
        private readonly string _binPath;
        private readonly BlockingCollection<WorkItem> _queue = new BlockingCollection<WorkItem>();
        private global::Eplan.EplApi.System.EplApplication _app;
        private string _licenseName = "";
        private volatile bool _disposed;
        private volatile bool _serverMode;

        public EplanSessionManager(string binPath)
        {
            _binPath = binPath;
        }

        public string LicenseName
        {
            get { return _licenseName; }
        }

        /// <summary>
        /// Initializes EPLAN on the calling primary [STAThread] and processes all EPLAN operations on it.
        /// </summary>
        public void RunStaLoopOnCurrentThread()
        {
            _serverMode = true;
            if (_app == null)
            {
                _app = new global::Eplan.EplApi.System.EplApplication();
                _app.EplanBinFolder = _binPath;
                _app.QuietMode = global::Eplan.EplApi.System.EplApplication.QuietModes.ShowNoDialogs;
                _app.Init("", true, false);
                _licenseName = _app.License ?? "";
            }
            StaLoop();
        }

        public void EnsureInitialized()
        {
            var done = new ManualResetEventSlim(false);
            Exception initErr = null;
            _queue.Add(new WorkItem(() =>
            {
                try
                {
                    if (_app == null)
                    {
                        _app = new global::Eplan.EplApi.System.EplApplication();
                        _app.EplanBinFolder = _binPath;
                        _app.QuietMode = global::Eplan.EplApi.System.EplApplication.QuietModes.ShowNoDialogs;
                        _app.Init("", true, false);
                        _licenseName = _app.License ?? "";
                    }
                }
                catch (Exception ex)
                {
                    initErr = ex;
                }
                finally
                {
                    done.Set();
                }
            }));
            done.Wait();
            if (initErr != null) throw initErr;
        }

        public Dictionary<string, object> ExecuteOperation(
            string operation,
            string elkPath,
            Dictionary<string, object> args)
        {
            if (_disposed)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Session manager disposed." } };

            // If running directly on the primary STA thread (e.g. CLI mode), execute inline.
            if (!_queue.IsAddingCompleted && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA && _app == null)
            {
                return ExecuteOnStaThread(operation, elkPath, args ?? new Dictionary<string, object>());
            }

            Dictionary<string, object> result = null;
            var done = new ManualResetEventSlim(false);
            _queue.Add(new WorkItem(() =>
            {
                try
                {
                    result = ExecuteOnStaThread(operation, elkPath, args ?? new Dictionary<string, object>());
                }
                catch (Exception ex)
                {
                    result = new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "code", "EPLAN_STA_ERROR" },
                        { "error", ex.Message }
                    };
                }
                finally
                {
                    done.Set();
                }
            }));
            done.Wait();
            return result;
        }

        private void StaLoop()
        {
            while (!_disposed || _queue.Count > 0)
            {
                WorkItem item;
                if (_queue.TryTake(out item, 25))
                {
                    item.Action();
                }
                System.Windows.Forms.Application.DoEvents();
            }

            if (_app != null)
            {
                try { _app.Exit(); } catch { }
                _app = null;
            }
        }

        private static Dictionary<string, object> RunCreateProjectSubprocess(string op, Dictionary<string, object> args)
        {
            string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string tempFile = Path.Combine(Path.GetTempPath(), "ai_eplan_cp_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(tempFile, SimpleJson.Serialize(args ?? new Dictionary<string, object>()), new System.Text.UTF8Encoding(false));
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--op " + op + " --args-file \"" + tempFile + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8
                };
                using (var proc = System.Diagnostics.Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(120000))
                    {
                        try { proc.Kill(); } catch { }
                        return new Dictionary<string, object> { { "ok", false }, { "error", "create_project timed out after 120s." } };
                    }
                    string trimmed = (stdout ?? "").Trim();
                    if (!string.IsNullOrEmpty(trimmed))
                    {
                        var parsed = SimpleJson.DeserializeObject(trimmed);
                        if (parsed != null) return parsed;
                    }
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "error", string.IsNullOrWhiteSpace(stderr) ? "Subprocess exited with code " + proc.ExitCode : stderr }
                    };
                }
            }
            finally
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        }

        private Dictionary<string, object> CreateNewProjectInline(Dictionary<string, object> args)
        {
            if (_app == null)
            {
                _app = new global::Eplan.EplApi.System.EplApplication();
                _app.EplanBinFolder = _binPath;
                _app.QuietMode = global::Eplan.EplApi.System.EplApplication.QuietModes.ShowNoDialogs;
                _app.Init("", true, false);
                _licenseName = _app.License ?? "";
            }
            using (new LockingStep())
            using (var pm = new ProjectManager())
            {
                return EplanMutator.CreateNewProject(pm, args ?? new Dictionary<string, object>());
            }
        }

        private Dictionary<string, object> CreateNewProjectOnSta(Dictionary<string, object> args)
        {
            if (_disposed)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Session manager disposed." } };

            Dictionary<string, object> result = null;
            var done = new ManualResetEventSlim(false);
            _queue.Add(new WorkItem(() =>
            {
                try
                {
                    result = CreateNewProjectInline(args);
                }
                catch (Exception ex)
                {
                    result = new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
                }
                finally
                {
                    done.Set();
                }
            }));
            done.Wait();
            return result;
        }

        private Dictionary<string, object> ExecuteOnStaThread(
            string operation,
            string elkPath,
            Dictionary<string, object> args)
        {
            string op = (operation ?? "").Trim().ToLowerInvariant();
            if (op == "list_macros_and_frames")
            {
                return EplanInspector.ListMacrosAndFrames(
                    EplanSafety.GetArgString(args, "filter", ""),
                    EplanSafety.GetArgInt(args, "limit", 60));
            }
            if (op == "calculate_feeder_sizing")
            {
                return EplanEngineering.CalculateFeederSizing(args);
            }
            if (op == "read_specs_file")
            {
                return EplanEngineering.ReadProjectSpecsFile(args);
            }
            if (op == "rollback_last_mutation")
            {
                return EplanSafety.RestoreLatestBackup(elkPath);
            }
            if (op == "create_project" || op == "create_project_from_excel")
            {
                if (_serverMode)
                    return RunCreateProjectSubprocess(op, args);
                if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA && _app == null)
                    return CreateNewProjectInline(args);
                return CreateNewProjectOnSta(args);
            }

            if (string.IsNullOrWhiteSpace(elkPath) || !File.Exists(elkPath))
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "code", "PROJECT_NOT_FOUND" },
                    { "error", "EPLAN project file (.elk) not found: " + (elkPath ?? "(empty)") }
                };
            }

            if (_app == null)
            {
                _app = new global::Eplan.EplApi.System.EplApplication();
                _app.EplanBinFolder = _binPath;
                _app.QuietMode = global::Eplan.EplApi.System.EplApplication.QuietModes.ShowNoDialogs;
                _app.Init("", true, false);
                _licenseName = _app.License ?? "";
            }

            bool isMutation = IsMutatingOperation(op);
            string backupDir = "";
            if (isMutation)
            {
                backupDir = EplanSafety.BackupProject(elkPath);
            }

            Project p = null;
            try
            {
                using (new LockingStep())
                using (var pm = new ProjectManager())
                {
                    p = pm.OpenProject(elkPath);
                    Dictionary<string, object> res;
                    switch (op)
                    {
                        case "inspect_project":
                            res = EplanInspector.InspectProject(p);
                            break;
                        case "list_pages":
                            res = EplanInspector.ListPages(
                                p,
                                EplanSafety.GetArgString(args, "filterType", ""),
                                EplanSafety.GetArgInt(args, "limit", 100));
                            break;
                        case "inspect_page":
                            res = EplanInspector.InspectPage(p, EplanSafety.GetArgString(args, "pageName", ""));
                            break;
                        case "trace_device_and_aux":
                            res = EplanInspector.TraceDeviceAndAux(p, EplanSafety.GetArgString(args, "deviceTag", ""));
                            break;
                        case "calculate_bom":
                            res = EplanInspector.CalculateBom(p);
                            break;
                        case "audit_project":
                            res = EplanInspector.AuditProject(p, EplanSafety.GetArgBool(args, "runEplanCheck", false));
                            break;
                        case "update_project_properties":
                            res = EplanMutator.UpdateProjectProperties(p, elkPath, backupDir, args);
                            break;
                        case "create_or_update_page":
                            res = EplanMutator.CreateOrUpdatePage(p, elkPath, backupDir, args);
                            break;
                        case "insert_window_macro":
                            res = EplanMutator.InsertWindowMacro(p, elkPath, backupDir, args);
                            break;
                        case "assign_device_model":
                            res = EplanMutator.AssignDeviceModel(p, elkPath, backupDir, args);
                            break;
                        case "draw_annotations":
                            res = EplanMutator.DrawAnnotations(p, elkPath, backupDir, args);
                            break;
                        case "generate_reports":
                            res = EplanMutator.GenerateReports(p, elkPath, backupDir);
                            break;
                        case "list_symbols":
                            res = EplanInspector.ListSymbols(
                                p,
                                EplanSafety.GetArgString(args, "libraryName", ""),
                                EplanSafety.GetArgString(args, "filter", ""),
                                EplanSafety.GetArgInt(args, "limit", 60));
                            break;
                        case "inspect_placeholders":
                            res = EplanInspector.InspectPlaceHolders(p, EplanSafety.GetArgString(args, "pageName", ""));
                            break;
                        case "renumber_pages":
                            res = EplanMutator.RenumberPages(p, elkPath, backupDir, args);
                            break;
                        case "renumber_devices":
                            res = EplanMutator.RenumberDevices(p, elkPath, backupDir, args);
                            break;
                        case "apply_placeholder":
                            res = EplanMutator.ApplyPlaceHolder(p, elkPath, backupDir, args);
                            break;
                        case "place_symbol_and_wire":
                            res = EplanMutator.PlaceSymbolAndWire(p, elkPath, backupDir, args);
                            break;
                        case "calculate_short_circuit_and_load_balance":
                            res = EplanEngineering.CalculateShortCircuitAndLoadBalance(p, args);
                            break;
                        case "export_bom_csv":
                            res = EplanEngineering.ExportBomCsv(p, elkPath, args);
                            break;
                        case "generate_2d_panel_layout":
                            res = EplanPanelLayout.Generate2DPanelLayout(p, elkPath, backupDir, args);
                            break;
                        case "generate_3d_panel_layout":
                            res = EplanPanel3D.Generate3DPanelLayout(p, elkPath, backupDir, args);
                            break;
                        case "import_components_from_excel":
                            res = EplanMutator.ImportComponentsFromExcel(p, elkPath, backupDir, args);
                            break;
                        case "draw_single_line_diagram":
                            res = EplanMutator.DrawSingleLineDiagram(p, elkPath, backupDir, args);
                            break;
                        default:
                            res = new Dictionary<string, object>
                            {
                                { "ok", false },
                                { "code", "UNKNOWN_OPERATION" },
                                { "error", "Unknown EPLAN operation: " + operation }
                            };
                            break;
                    }
                    return res;
                }
            }
            catch (Exception ex)
            {
                string msg = ex.Message ?? ex.GetType().Name;
                bool isLocked = msg.IndexOf("lock", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                msg.IndexOf("exclusive", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                msg.IndexOf("in use", StringComparison.OrdinalIgnoreCase) >= 0;
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "code", isLocked ? "PROJECT_LOCKED_BY_GUI" : "EPLAN_API_ERROR" },
                    { "error", msg }
                };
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

        private static bool IsMutatingOperation(string op)
        {
            return op == "update_project_properties" || op == "create_or_update_page" ||
                   op == "insert_window_macro" || op == "assign_device_model" ||
                   op == "draw_annotations" || op == "generate_reports" ||
                   op == "renumber_pages" || op == "renumber_devices" ||
                   op == "apply_placeholder" || op == "place_symbol_and_wire" ||
                   op == "generate_2d_panel_layout" || op == "generate_3d_panel_layout" ||
                   op == "import_components_from_excel" || op == "draw_single_line_diagram";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _queue.CompleteAdding();
            if (_app != null)
            {
                try { _app.Exit(); } catch { }
                _app = null;
            }
        }

        private sealed class WorkItem
        {
            public readonly Action Action;
            public WorkItem(Action action) { Action = action; }
        }
    }
}
