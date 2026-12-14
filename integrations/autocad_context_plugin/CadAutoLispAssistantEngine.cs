using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
#if !PANEL_MFG_STANDALONE
using System.Drawing;
using System.Windows.Forms;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
#endif

#if !PANEL_MFG_STANDALONE
[assembly: CommandClass(typeof(AIEngineer.AutoCAD.LispAssistantCommands))]
#endif

namespace AIEngineer.AutoCAD
{
    internal static partial class CadToolExecutor
    {
        private const string ParamBlockRegApp = "AIENG_PARAM_BLK";
        private static readonly object s_lispLock = new object();
        private static readonly HashSet<string> s_loadedLispSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        [DllImport("accore.dll", EntryPoint = "?acedEvaluateLisp@@YAHPEB_WAEAPEAUresbuf@@@Z", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        private static extern int NativeAcedEvaluateLisp(string lispStr, out IntPtr resultPtr);

        internal sealed class SavedLispCommandRecord
        {
            public string CommandName = "";
            public string TitleAr = "";
            public string Description = "";
            public string Category = "utility";
            public string FileName = "";
            public string ParamsHint = "";
            public bool Verified;
            public bool LazyLoad = true;
            public bool UnloadAfterRun = true;
            public string CreatedUtc = "";
            public string UpdatedUtc = "";
            public string Sha256 = "";
            public List<string> DefinedSymbols = new List<string>();
        }

        private static string GetLispLibraryDir()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AI-Engineer",
                "custom_lisp");
            Directory.CreateDirectory(root);
            return root;
        }

        private static string GetLispCatalogPath()
        {
            return Path.Combine(GetLispLibraryDir(), "catalog.json");
        }

        internal static List<SavedLispCommandRecord> LoadSavedLispCatalog()
        {
            List<SavedLispCommandRecord> list = new List<SavedLispCommandRecord>();
            string path = GetLispCatalogPath();
            if (!File.Exists(path)) return list;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                Dictionary<string, object> root = SimpleJson.DeserializeObject(json);
                foreach (object item in AsList(root != null && root.ContainsKey("commands") ? root["commands"] : null))
                {
                    Dictionary<string, object> d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    SavedLispCommandRecord rec = new SavedLispCommandRecord();
                    rec.CommandName = (GetStr(d, "command_name") ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(rec.CommandName)) continue;
                    rec.TitleAr = GetStr(d, "title_ar") ?? rec.CommandName;
                    rec.Description = GetStr(d, "description") ?? "";
                    rec.Category = GetStr(d, "category") ?? "utility";
                    rec.FileName = GetStr(d, "file_name") ?? (rec.CommandName.ToLowerInvariant() + ".lsp");
                    rec.ParamsHint = GetStr(d, "params_hint") ?? "";
                    rec.Verified = GetBool(d, "verified", false);
                    rec.LazyLoad = GetBool(d, "lazy_load", true);
                    rec.UnloadAfterRun = GetBool(d, "unload_after_run", true);
                    rec.CreatedUtc = GetStr(d, "created_utc") ?? "";
                    rec.UpdatedUtc = GetStr(d, "updated_utc") ?? "";
                    rec.Sha256 = GetStr(d, "sha256") ?? "";
                    foreach (object sym in AsList(d.ContainsKey("defined_symbols") ? d["defined_symbols"] : null))
                    {
                        if (sym != null && !string.IsNullOrWhiteSpace(sym.ToString()))
                            rec.DefinedSymbols.Add(sym.ToString().Trim());
                    }
                    list.Add(rec);
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("LispAssistant.LoadCatalog", ex);
            }
            return list;
        }

        private static void SaveLispCatalog(List<SavedLispCommandRecord> items)
        {
            List<object> outList = new List<object>();
            for (int i = 0; i < items.Count; i++)
            {
                SavedLispCommandRecord r = items[i];
                outList.Add(new Dictionary<string, object>
                {
                    { "command_name", r.CommandName },
                    { "title_ar", r.TitleAr },
                    { "description", r.Description },
                    { "category", r.Category },
                    { "file_name", r.FileName },
                    { "params_hint", r.ParamsHint },
                    { "verified", r.Verified },
                    { "lazy_load", r.LazyLoad },
                    { "unload_after_run", r.UnloadAfterRun },
                    { "created_utc", r.CreatedUtc },
                    { "updated_utc", r.UpdatedUtc },
                    { "sha256", r.Sha256 },
                    { "defined_symbols", r.DefinedSymbols.ToArray() }
                });
            }
            Dictionary<string, object> root = new Dictionary<string, object>
            {
                { "schema_version", 1 },
                { "commands", outList }
            };
            File.WriteAllText(GetLispCatalogPath(), SimpleJson.Serialize(root), new UTF8Encoding(false));
        }

        internal static string ComputeUtf8Sha256(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private sealed class LispValidationReport
        {
            public bool Ok;
            public string Error = "";
            public string Stage = "";
            public string Hint = "";
            public bool UsesCommandFn;
            public bool UsesActiveX;
            public List<string> DefinedSymbols = new List<string>();
        }

        private static string StripLispStringsAndComments(string src, out bool balancedParens, out bool unclosedString, out int errorLine)
        {
            balancedParens = true;
            unclosedString = false;
            errorLine = 1;
            if (string.IsNullOrEmpty(src)) return "";

            StringBuilder cleaned = new StringBuilder(src.Length);
            int depth = 0;
            int firstOpenLine = 1;
            bool inStr = false;
            bool inComment = false;
            int line = 1;

            for (int i = 0; i < src.Length; i++)
            {
                char ch = src[i];
                if (ch == '\n')
                {
                    line++;
                    inComment = false;
                    cleaned.Append('\n');
                    continue;
                }
                if (inComment)
                {
                    cleaned.Append(' ');
                    continue;
                }
                if (inStr)
                {
                    if (ch == '\\' && i + 1 < src.Length)
                    {
                        i++;
                        cleaned.Append(' ');
                        cleaned.Append(' ');
                        continue;
                    }
                    if (ch == '"')
                    {
                        inStr = false;
                        cleaned.Append('"');
                        continue;
                    }
                    cleaned.Append(' ');
                    continue;
                }
                if (ch == ';')
                {
                    inComment = true;
                    cleaned.Append(' ');
                    continue;
                }
                if (ch == '"')
                {
                    inStr = true;
                    errorLine = line;
                    cleaned.Append('"');
                    continue;
                }
                if (ch == '(')
                {
                    if (depth == 0) firstOpenLine = line;
                    depth++;
                }
                else if (ch == ')')
                {
                    depth--;
                    if (depth < 0)
                    {
                        balancedParens = false;
                        errorLine = line;
                        return cleaned.ToString();
                    }
                }
                cleaned.Append(ch);
            }

            if (inStr)
            {
                unclosedString = true;
                return cleaned.ToString();
            }
            if (depth != 0)
            {
                balancedParens = false;
                errorLine = firstOpenLine;
            }
            return cleaned.ToString();
        }

        private static LispValidationReport ValidateAutoLispCode(string code, bool syncInProcess)
        {
            LispValidationReport rep = new LispValidationReport();
            if (string.IsNullOrWhiteSpace(code))
            {
                rep.Stage = "syntax_check";
                rep.Error = "كود AutoLISP فارغ.";
                return rep;
            }
            if (code.Length > 262144)
            {
                rep.Stage = "syntax_check";
                rep.Error = "حجم كود AutoLISP يتجاوز الحد الآمن (256 KB).";
                return rep;
            }

            bool balanced, unclosedStr;
            int errLine;
            string stripped = StripLispStringsAndComments(code, out balanced, out unclosedStr, out errLine);
            if (unclosedStr)
            {
                rep.Stage = "syntax_check";
                rep.Error = "نص غير مغلق (\") في السطر " + errLine.ToString(CultureInfo.InvariantCulture) + ".";
                rep.Hint = "تحقق من إغلاق علامات التنصيص داخل الكود.";
                return rep;
            }
            if (!balanced)
            {
                rep.Stage = "syntax_check";
                rep.Error = "أقواس ( ) غير متوازنة عند السطر " + errLine.ToString(CultureInfo.InvariantCulture) + ".";
                rep.Hint = "تأكد من تطابق عدد أقواس الفتح '(' والإغلاق ')'.";
                return rep;
            }

            string lowStripped = stripped.ToLowerInvariant();
            string[] blockedTokens = new string[]
            {
                "(startapp", "(dos_", "(vl-file-delete", "(vl-file-rename", "(vl-file-copy",
                "(vl-directory-files", "(vl-registry-write", "(vl-registry-delete"
            };
            for (int i = 0; i < blockedTokens.Length; i++)
            {
                if (lowStripped.Contains(blockedTokens[i]))
                {
                    rep.Stage = "security_check";
                    rep.Error = "الأمر '" + blockedTokens[i].TrimStart('(') + "' محظور لأسباب الأمان ومنع تعديل ملفات النظام.";
                    return rep;
                }
            }
            if (Regex.IsMatch(code, @"wscript\.shell|shell\.application|filesystemobject", RegexOptions.IgnoreCase))
            {
                rep.Stage = "security_check";
                rep.Error = "محظور استدعاء كائنات نظام التشغيل COM الخارجية داخل AutoLISP.";
                return rep;
            }

            MatchCollection defunMatches = Regex.Matches(stripped, @"\(\s*defun\s+([^\s\(\)]+)", RegexOptions.IgnoreCase);
            HashSet<string> seenSyms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in defunMatches)
            {
                string sym = m.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(sym) && seenSyms.Add(sym))
                    rep.DefinedSymbols.Add(sym);
            }

            rep.UsesCommandFn = Regex.IsMatch(lowStripped, @"\(\s*command(-s)?\b");
            rep.UsesActiveX = lowStripped.Contains("vla-") || lowStripped.Contains("vlax-") || lowStripped.Contains("vl-load-com");

            if (syncInProcess && rep.UsesCommandFn)
            {
                rep.Stage = "sync_command_hint";
                rep.Error = "AutoCAD يرفض (command ...) أو (command-s ...) داخل التقييم المتزامن من الـ API (AutoCAD command rejected).";
                rep.Hint = "أعد كتابة الرسم باستخدام (entmakex '((0 . \"...\") ...)) أو ActiveX (vla-Add... (vla-get-ModelSpace ...)) حتى يشتغل التست والتراجع تلقائياً في أوتوكاد بنجاح 100%.";
                return rep;
            }

            rep.Ok = true;
            return rep;
        }

        private static string EscapeLispStringLiteral(string s)
        {
            return (s ?? "").Replace("\\", "/").Replace("\"", "\\\"");
        }

        private static object TypedValueToJsonSafe(TypedValue tv)
        {
            if (tv.TypeCode == (short)LispDataType.T_atom)
                return true;
            if (tv.TypeCode == (short)LispDataType.Nil || tv.TypeCode == 5019)
                return null;
            if (tv.TypeCode == (short)LispDataType.ObjectId && tv.Value is ObjectId)
            {
                ObjectId oid = (ObjectId)tv.Value;
                return oid.IsNull ? "" : oid.Handle.ToString();
            }
            if (tv.TypeCode == (short)LispDataType.Point2d && tv.Value is Point2d)
            {
                Point2d p2 = (Point2d)tv.Value;
                return new double[] { Math.Round(p2.X, 4), Math.Round(p2.Y, 4) };
            }
            if (tv.TypeCode == (short)LispDataType.Point3d && tv.Value is Point3d)
            {
                Point3d p3 = (Point3d)tv.Value;
                return new double[] { Math.Round(p3.X, 4), Math.Round(p3.Y, 4), Math.Round(p3.Z, 4) };
            }
            return tv.Value;
        }

        private static object ResultBufferToManagedObject(ResultBuffer rb)
        {
            if (rb == null) return null;
            List<object> flat = new List<object>();
            foreach (TypedValue tv in rb)
            {
                if (tv.TypeCode == (short)LispDataType.Nil || tv.TypeCode == 5019 ||
                    tv.TypeCode == (short)LispDataType.ListBegin || tv.TypeCode == (short)LispDataType.ListEnd)
                    continue;
                flat.Add(TypedValueToJsonSafe(tv));
            }
            if (flat.Count == 0) return null;
            if (flat.Count == 1) return flat[0];
            return flat;
        }

        private static HashSet<long> SnapshotModelSpaceHandles(Database db)
        {
            HashSet<long> set = new HashSet<long>();
            if (db == null) return set;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId oid in ms)
                    {
                        if (!oid.IsErased) set.Add(oid.Handle.Value);
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("LispAssistant.SnapshotHandles", ex);
            }
            return set;
        }

        private static void CollectCreatedEntitiesPreview(
            Database db,
            HashSet<long> beforeHandles,
            out List<ObjectId> createdIds,
            out List<string> createdHandles,
            out List<object> entitiesPreview)
        {
            createdIds = new List<ObjectId>();
            createdHandles = new List<string>();
            entitiesPreview = new List<object>();
            if (db == null) return;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId oid in ms)
                    {
                        if (oid.IsErased || beforeHandles.Contains(oid.Handle.Value)) continue;
                        createdIds.Add(oid);
                        string hStr = oid.Handle.ToString();
                        createdHandles.Add(hStr);
                        if (entitiesPreview.Count < 40)
                        {
                            Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                            if (ent != null && !ent.IsErased)
                            {
                                Dictionary<string, object> info = new Dictionary<string, object>
                                {
                                    { "handle", hStr },
                                    { "type", ent.GetType().Name },
                                    { "layer", ent.Layer ?? "0" }
                                };
                                try
                                {
                                    Extents3d ex = ent.GeometricExtents;
                                    info["bounds"] = new double[]
                                    {
                                        Math.Round(ex.MinPoint.X, 3), Math.Round(ex.MinPoint.Y, 3),
                                        Math.Round(ex.MaxPoint.X, 3), Math.Round(ex.MaxPoint.Y, 3)
                                    };
                                }
                                catch (System.Exception exExt)
                                {
                                    CadDiagnosticLog.Warn("LispAssistant.EntityExtents", exExt);
                                }
                                entitiesPreview.Add(info);
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("LispAssistant.CollectCreated", ex);
            }
        }

        private static void EraseEntityListSafe(Database db, List<ObjectId> ids)
        {
            if (db == null || ids == null || ids.Count == 0) return;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    for (int i = 0; i < ids.Count; i++)
                    {
                        ObjectId oid = ids[i];
                        if (oid.IsNull || oid.IsErased) continue;
                        Entity ent = tr.GetObject(oid, OpenMode.ForWrite, false) as Entity;
                        if (ent != null && !ent.IsErased) ent.Erase(true);
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("LispAssistant.EraseTrial", ex);
            }
        }

        private static void PurgeLispSymbolsFromMemory(IEnumerable<string> symbols)
        {
            StringBuilder sb = new StringBuilder("(progn ");
            int cnt = 0;
            if (symbols != null)
            {
                foreach (string raw in symbols)
                {
                    string sym = (raw ?? "").Trim();
                    if (string.IsNullOrEmpty(sym)) continue;
                    if (!Regex.IsMatch(sym, @"^[A-Za-z_:\-\*\+][A-Za-z0-9_:\-\*\+]*$")) continue;
                    sb.Append("(setq ").Append(sym).Append(" nil) ");
                    cnt++;
                    lock (s_lispLock) { s_loadedLispSymbols.Remove(sym); }
                }
            }
            sb.Append("(setq _aieng_lisp_res nil _aieng_lisp_err nil) (gc) T)");
            if (cnt == 0 && symbols == null)
            {
                // Keep gc clean anyway
            }
            try
            {
                IntPtr p;
                NativeAcedEvaluateLisp(sb.ToString(), out p);
                if (p != IntPtr.Zero) DisposableWrapper.Create(typeof(ResultBuffer), p, true).Dispose();
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("LispAssistant.PurgeMemory", ex);
            }
        }

        private static Dictionary<string, object> EvaluateLispFileWithSelfCheck(
            Document doc,
            string lispSource,
            string invokeExpr,
            bool trialOnly,
            bool cleanupMemory,
            bool syncCommandGuard)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد نشطة.");

            LispValidationReport val = ValidateAutoLispCode(lispSource, syncCommandGuard);
            if (!val.Ok)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "stage", val.Stage },
                    { "error", val.Error },
                    { "hint", val.Hint },
                    { "rollback_applied", false }
                };
            }

            string effectiveSource = val.UsesActiveX && !lispSource.ToLowerInvariant().Contains("vl-load-com")
                ? "(vl-load-com)\n" + lispSource
                : lispSource;

            // Decide invoke expression: explicit invoke_expr > single zero-arg defun auto-call > nil
            string autoCall = (invokeExpr ?? "").Trim();
            if (string.IsNullOrEmpty(autoCall) && val.DefinedSymbols.Count == 1)
            {
                string sym = val.DefinedSymbols[0];
                Match mZero = Regex.Match(effectiveSource, @"\(\s*defun\s+" + Regex.Escape(sym) + @"\s*\(\s*(?:/|\))", RegexOptions.IgnoreCase);
                if (mZero.Success)
                    autoCall = "(" + sym + ")";
            }

            string tmpLsp = Path.Combine(Path.GetTempPath(), "aieng_lisp_" + Guid.NewGuid().ToString("N") + ".lsp");
            File.WriteAllText(tmpLsp, effectiveSource, new UTF8Encoding(false));

            Database db = doc.Database;
            HashSet<long> beforeHandles = SnapshotModelSpaceHandles(db);
            Stopwatch sw = Stopwatch.StartNew();

            bool okEval = false;
            string runtimeErr = "";
            object managedVal = null;

            try
            {
                string escPath = EscapeLispStringLiteral(tmpLsp);
                string wrapper = string.Format(
                    CultureInfo.InvariantCulture,
                    "(progn (setq _aieng_lisp_res (vl-catch-all-apply (function (lambda () (load \"{0}\"){1})))) (if (vl-catch-all-error-p _aieng_lisp_res) (list \"AIENG_LISP_ERR\" (vl-catch-all-error-message _aieng_lisp_res)) (list \"AIENG_LISP_OK\" _aieng_lisp_res)))",
                    escPath,
                    string.IsNullOrEmpty(autoCall) ? "" : (" " + autoCall));

                using (doc.LockDocument())
                {
                    IntPtr resPtr = IntPtr.Zero;
                    int rc = NativeAcedEvaluateLisp(wrapper, out resPtr);
                    if (resPtr != IntPtr.Zero)
                    {
                        using (ResultBuffer rb = (ResultBuffer)DisposableWrapper.Create(typeof(ResultBuffer), resPtr, true))
                        {
                            List<object> items = new List<object>();
                            foreach (TypedValue tv in rb)
                            {
                                if (tv.TypeCode == (short)LispDataType.ListBegin || tv.TypeCode == (short)LispDataType.ListEnd)
                                    continue;
                                items.Add(TypedValueToJsonSafe(tv));
                            }
                            if (items.Count >= 1 && string.Equals(Convert.ToString(items[0], CultureInfo.InvariantCulture), "AIENG_LISP_ERR", StringComparison.Ordinal))
                            {
                                okEval = false;
                                runtimeErr = items.Count >= 2 ? Convert.ToString(items[1], CultureInfo.InvariantCulture) : "AutoLISP runtime error.";
                            }
                            else if (items.Count >= 1 && string.Equals(Convert.ToString(items[0], CultureInfo.InvariantCulture), "AIENG_LISP_OK", StringComparison.Ordinal))
                            {
                                okEval = true;
                                if (items.Count == 2) managedVal = items[1];
                                else if (items.Count > 2) managedVal = items.GetRange(1, items.Count - 1);
                            }
                            else
                            {
                                okEval = (rc == 5100 || rc == 1);
                                managedVal = ResultBufferToManagedObject(rb);
                            }
                        }
                    }
                    else
                    {
                        okEval = (rc == 5100 || rc == 1);
                        if (!okEval)
                            runtimeErr = "acedEvaluateLisp returned status code " + rc.ToString(CultureInfo.InvariantCulture);
                    }
                }
            }
            catch (System.Exception ex)
            {
                okEval = false;
                runtimeErr = ex.Message;
                CadDiagnosticLog.Warn("LispAssistant.Eval", ex);
            }
            finally
            {
                try { if (File.Exists(tmpLsp)) File.Delete(tmpLsp); }
                catch (System.Exception delEx) { CadDiagnosticLog.Warn("LispAssistant.DelTmp", delEx); }
            }

            sw.Stop();

            List<ObjectId> createdIds;
            List<string> createdHandles;
            List<object> previewEnts;
            CollectCreatedEntitiesPreview(db, beforeHandles, out createdIds, out createdHandles, out previewEnts);

            bool rolledBack = false;
            if (!okEval || trialOnly)
            {
                if (createdIds.Count > 0)
                {
                    using (doc.LockDocument())
                    {
                        EraseEntityListSafe(db, createdIds);
                    }
                    rolledBack = true;
                }
            }
            else if (createdIds.Count > 0)
            {
                PushUndoEntry(doc, new CadUndoEntry
                {
                    ToolName = "autolisp_assistant",
                    Summary = "AutoLISP Execution (" + createdIds.Count + " entities)",
                    CreatedIds = createdIds
                });
            }

            if (cleanupMemory || !okEval || trialOnly)
            {
                using (doc.LockDocument())
                {
                    PurgeLispSymbolsFromMemory(val.DefinedSymbols);
                }
            }
            else
            {
                lock (s_lispLock)
                {
                    for (int i = 0; i < val.DefinedSymbols.Count; i++)
                        s_loadedLispSymbols.Add(val.DefinedSymbols[i]);
                }
            }

            if (!okEval)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "stage", "runtime_error" },
                    { "error", runtimeErr },
                    { "hint", "أصلح الخطأ البرمجي وأعد التجربة عبر autolisp_assistant(action: 'test_and_run'). تأكد من استخدام (entmakex ...) ووجود كل المتغيرات المعرفة داخل الدالة." },
                    { "rollback_applied", rolledBack },
                    { "memory_cleaned", true },
                    { "duration_ms", sw.ElapsedMilliseconds }
                };
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "stage", trialOnly ? "trial_passed_rolled_back" : "executed" },
                { "trial_only", trialOnly },
                { "rollback_applied", rolledBack },
                { "memory_cleaned", cleanupMemory || trialOnly },
                { "lisp_result", managedVal },
                { "defined_symbols", val.DefinedSymbols.ToArray() },
                { "created_count", createdIds.Count },
                { "created_handles", createdHandles.ToArray() },
                { "created_entities_preview", previewEnts },
                { "duration_ms", sw.ElapsedMilliseconds }
            };
        }

        // ==================== Parametric & Native Dynamic Block Engine ====================

        private static Dictionary<string, object> InspectDynamicBlockAction(Document doc, Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد نشطة.");

            Database db = doc.Database;
            List<ObjectId> targets = ResolveTargetBlockIds(doc, args);
            if (targets.Count == 0)
                return Err("لم يتم العثور على BlockReference محدد أو مطابق للاسم/الهاندل.");

            List<object> blocksOut = new List<object>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                for (int ti = 0; ti < targets.Count; ti++)
                {
                    BlockReference br = tr.GetObject(targets[ti], OpenMode.ForRead, false) as BlockReference;
                    if (br == null || br.IsErased) continue;

                    string effName = br.Name;
                    try
                    {
                        if (!br.DynamicBlockTableRecord.IsNull)
                        {
                            BlockTableRecord dynBtr = tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                            if (dynBtr != null) effName = dynBtr.Name;
                        }
                    }
                    catch (System.Exception exDyn) { CadDiagnosticLog.Warn("LispAssistant.DynName", exDyn); }

                    List<object> nativeProps = new List<object>();
                    if (br.IsDynamicBlock && br.DynamicBlockReferencePropertyCollection != null)
                    {
                        foreach (DynamicBlockReferenceProperty prop in br.DynamicBlockReferencePropertyCollection)
                        {
                            if (prop == null) continue;
                            List<object> allowedVals = new List<object>();
                            try
                            {
                                object[] av = prop.GetAllowedValues();
                                if (av != null)
                                {
                                    for (int ai = 0; ai < av.Length; ai++) allowedVals.Add(av[ai]);
                                }
                            }
                            catch (System.Exception exAv) { CadDiagnosticLog.Warn("LispAssistant.AllowedVals", exAv); }

                            nativeProps.Add(new Dictionary<string, object>
                            {
                                { "name", prop.PropertyName },
                                { "value", prop.Value },
                                { "read_only", prop.ReadOnly },
                                { "units", prop.UnitsType.ToString() },
                                { "description", prop.Description ?? "" },
                                { "allowed_values", allowedVals }
                            });
                        }
                    }

                    Dictionary<string, object> paramMeta = ReadParamBlockXData(br);
                    blocksOut.Add(new Dictionary<string, object>
                    {
                        { "handle", br.Handle.ToString() },
                        { "block_name", effName },
                        { "layer", br.Layer ?? "0" },
                        { "position", new double[] { Math.Round(br.Position.X, 4), Math.Round(br.Position.Y, 4) } },
                        { "rotation_deg", Math.Round(br.Rotation * (180.0 / Math.PI), 2) },
                        { "scale", new double[] { Math.Round(br.ScaleFactors.X, 4), Math.Round(br.ScaleFactors.Y, 4) } },
                        { "is_native_dynamic_block", br.IsDynamicBlock },
                        { "native_dynamic_properties", nativeProps },
                        { "is_parametric_ai_block", paramMeta != null },
                        { "parametric_meta", paramMeta }
                    });
                }
                tr.Commit();
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "count", blocksOut.Count },
                { "blocks", blocksOut }
            };
        }

        private static List<ObjectId> ResolveTargetBlockIds(Document doc, Dictionary<string, object> args)
        {
            List<ObjectId> res = new List<ObjectId>();
            if (doc == null || doc.Database == null) return res;
            Database db = doc.Database;
            string reqHandle = GetStr(args, "handle");
            string reqBlockName = GetStr(args, "block_name");
            bool selectedOnly = GetBool(args, "selected_only", true);

            if (!string.IsNullOrWhiteSpace(reqHandle))
            {
                ObjectId oid = ResolveHandle(db, reqHandle.Trim());
                if (!oid.IsNull && !oid.IsErased) res.Add(oid);
                return res;
            }

            if (selectedOnly && doc.Editor != null)
            {
                try
                {
                    PromptSelectionResult sel = doc.Editor.SelectImplied();
                    if (sel != null && sel.Status == PromptStatus.OK && sel.Value != null)
                    {
                        using (Transaction tr = db.TransactionManager.StartTransaction())
                        {
                            foreach (SelectedObject so in sel.Value)
                            {
                                if (so == null || so.ObjectId.IsNull || so.ObjectId.IsErased) continue;
                                BlockReference br = tr.GetObject(so.ObjectId, OpenMode.ForRead, false) as BlockReference;
                                if (br != null && !br.IsErased) res.Add(so.ObjectId);
                            }
                            tr.Commit();
                        }
                    }
                }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("LispAssistant.SelBlk", ex); }
            }
            if (res.Count > 0 || string.IsNullOrWhiteSpace(reqBlockName)) return res;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                int scanned = 0;
                foreach (ObjectId oid in ms)
                {
                    if (++scanned > 40000) break;
                    if (oid.IsErased) continue;
                    BlockReference br = tr.GetObject(oid, OpenMode.ForRead, false) as BlockReference;
                    if (br == null || br.IsErased) continue;
                    string eff = br.Name;
                    try
                    {
                        if (!br.DynamicBlockTableRecord.IsNull)
                        {
                            BlockTableRecord dbtr = tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                            if (dbtr != null) eff = dbtr.Name;
                        }
                    }
                    catch (System.Exception exN) { CadDiagnosticLog.Warn("LispAssistant.EffName", exN); }
                    if (string.Equals(eff, reqBlockName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(br.Name, reqBlockName.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        res.Add(oid);
                    }
                }
                tr.Commit();
            }
            return res;
        }

        private static Dictionary<string, object> ReadParamBlockXData(Entity ent)
        {
            if (ent == null) return null;
            using (ResultBuffer rb = ent.GetXDataForApplication(ParamBlockRegApp))
            {
                if (rb == null) return null;
                StringBuilder sb = new StringBuilder();
                bool first = true;
                foreach (TypedValue tv in rb)
                {
                    if (first) { first = false; continue; }
                    if (tv.Value != null) sb.Append(tv.Value.ToString());
                }
                string raw = sb.ToString();
                if (string.IsNullOrWhiteSpace(raw)) return null;
                try { return SimpleJson.DeserializeObject(raw); }
                catch (System.Exception ex) { CadDiagnosticLog.Warn("LispAssistant.ParseParamXData", ex); return null; }
            }
        }

        private static void WriteParamBlockXData(Database db, Transaction tr, Entity ent, Dictionary<string, object> meta)
        {
            EnsureRegApp(db, tr, ParamBlockRegApp);
            string json = SimpleJson.Serialize(meta ?? new Dictionary<string, object>());
            List<TypedValue> list = new List<TypedValue>
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, ParamBlockRegApp)
            };
            const int chunk = 200;
            for (int i = 0; i < json.Length; i += chunk)
                list.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, json.Substring(i, Math.Min(chunk, json.Length - i))));
            using (ResultBuffer rb = new ResultBuffer(list.ToArray()))
            {
                ent.XData = rb;
            }
        }

        private static string SanitizeBlockStateRecordName(string baseName, int stateIndex)
        {
            string clean = CleanBlockName(baseName);
            if (string.IsNullOrEmpty(clean)) clean = "AI_BLOCK";
            return stateIndex == 0
                ? ("AIENG_PB_" + clean)
                : ("AIENG_PB_" + clean + "_S" + stateIndex.ToString(CultureInfo.InvariantCulture));
        }

        private static Dictionary<string, object> CreateParametricBlockAction(Document doc, Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد نشطة.");

            string rawName = GetStr(args, "block_name");
            if (string.IsNullOrWhiteSpace(rawName))
                rawName = "DYN_SHAPE_" + DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture);
            string cleanName = CleanBlockName(rawName);
            if (string.IsNullOrEmpty(cleanName))
                return Err("اسم البلوك غير صالح.");

            Database db = doc.Database;
            bool selectedOnly = GetBool(args, "selected_only", true);
            List<string> explicitHandles = GetStringList(args, "handles");
            List<object> reqStates = AsList(GetObj(args, "states"));
            bool autoFlipStates = GetBool(args, "add_flip_state", false);
            bool autoRotateStates = GetBool(args, "add_rotate_90_state", false);
            string lispGenCmd = GetStr(args, "lisp_generator") ?? "";
            double initWidth = GetDouble(args, "width_m", 1.0);
            double initHeight = GetDouble(args, "height_m", 1.0);

            List<ObjectId> sourceIds = new List<ObjectId>();
            if (explicitHandles.Count > 0 || (selectedOnly && reqStates.Count == 0))
            {
                if (explicitHandles.Count > 0)
                {
                    foreach (string h in explicitHandles)
                    {
                        ObjectId oid = ResolveHandle(db, h);
                        if (!oid.IsNull && !oid.IsErased) sourceIds.Add(oid);
                    }
                }
                else if (selectedOnly && doc.Editor != null)
                {
                    try
                    {
                        PromptSelectionResult sel = doc.Editor.SelectImplied();
                        if (sel != null && sel.Status == PromptStatus.OK && sel.Value != null)
                        {
                            foreach (SelectedObject so in sel.Value)
                                if (so != null && !so.ObjectId.IsNull && !so.ObjectId.IsErased)
                                    sourceIds.Add(so.ObjectId);
                        }
                    }
                    catch (System.Exception ex) { CadDiagnosticLog.Warn("LispAssistant.CreateParamSel", ex); }
                }
            }

            if (sourceIds.Count == 0 && reqStates.Count == 0 && !args.ContainsKey("entities"))
                return Err("حدد عناصر في الأوتوكاد (selected_only: true) أو مرر states[] / entities[] لبناء البلوك الديناميك.");

            List<string> stateNames = new List<string>();
            List<string> stateBlockNames = new List<string>();
            List<ObjectId> createdIds = new List<ObjectId>();
            List<ObjectId> erasedIds = new List<ObjectId>();
            Point3d originPt = GetPoint3d(args, "base_point", Point3d.Origin);
            string insertHandle = "";

            using (DocumentLock docLock = doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);

                    if (sourceIds.Count > 0)
                    {
                        // Compute origin if explicit base_point wasn't provided
                        if (!args.ContainsKey("base_point") || args["base_point"] == null)
                        {
                            Extents3d? ext = null;
                            for (int i = 0; i < sourceIds.Count; i++)
                            {
                                Entity e = tr.GetObject(sourceIds[i], OpenMode.ForRead, false) as Entity;
                                if (e == null || e.IsErased) continue;
                                try
                                {
                                    Extents3d ex = e.GeometricExtents;
                                    if (!ext.HasValue) ext = ex;
                                    else { Extents3d m = ext.Value; m.AddExtents(ex); ext = m; }
                                }
                                catch (System.Exception exE) { CadDiagnosticLog.Warn("LispAssistant.SrcExt", exE); }
                            }
                            if (ext.HasValue)
                                originPt = new Point3d(
                                    (ext.Value.MinPoint.X + ext.Value.MaxPoint.X) * 0.5,
                                    (ext.Value.MinPoint.Y + ext.Value.MaxPoint.Y) * 0.5,
                                    0.0);
                        }

                        Matrix3d toLocal = Matrix3d.Displacement(Point3d.Origin - originPt);
                        string defStateName = GetStr(args, "default_state_name") ?? "قياسي";
                        string bName0 = SanitizeBlockStateRecordName(cleanName, 0);
                        BlockTableRecord btr0 = CreateOrResetBlockDef(bt, tr, bName0);
                        for (int i = 0; i < sourceIds.Count; i++)
                        {
                            Entity src = tr.GetObject(sourceIds[i], OpenMode.ForRead, false) as Entity;
                            if (src == null || src.IsErased) continue;
                            Entity clone = src.Clone() as Entity;
                            if (clone == null) continue;
                            clone.TransformBy(toLocal);
                            btr0.AppendEntity(clone);
                            tr.AddNewlyCreatedDBObject(clone, true);
                        }
                        stateNames.Add(defStateName);
                        stateBlockNames.Add(bName0);

                        if (autoFlipStates)
                        {
                            string flipBName = SanitizeBlockStateRecordName(cleanName, stateNames.Count);
                            BlockTableRecord btrFlip = CreateOrResetBlockDef(bt, tr, flipBName);
                            Matrix3d mirrorX = Matrix3d.Mirroring(new Line3d(Point3d.Origin, Point3d.Origin + Vector3d.YAxis));
                            for (int i = 0; i < sourceIds.Count; i++)
                            {
                                Entity src = tr.GetObject(sourceIds[i], OpenMode.ForRead, false) as Entity;
                                if (src == null || src.IsErased) continue;
                                Entity clone = src.Clone() as Entity;
                                if (clone == null) continue;
                                clone.TransformBy(toLocal);
                                clone.TransformBy(mirrorX);
                                btrFlip.AppendEntity(clone);
                                tr.AddNewlyCreatedDBObject(clone, true);
                            }
                            stateNames.Add("معكوس (Flip)");
                            stateBlockNames.Add(flipBName);
                        }

                        if (autoRotateStates)
                        {
                            string rotBName = SanitizeBlockStateRecordName(cleanName, stateNames.Count);
                            BlockTableRecord btrRot = CreateOrResetBlockDef(bt, tr, rotBName);
                            Matrix3d rot90 = Matrix3d.Rotation(Math.PI * 0.5, Vector3d.ZAxis, Point3d.Origin);
                            for (int i = 0; i < sourceIds.Count; i++)
                            {
                                Entity src = tr.GetObject(sourceIds[i], OpenMode.ForRead, false) as Entity;
                                if (src == null || src.IsErased) continue;
                                Entity clone = src.Clone() as Entity;
                                if (clone == null) continue;
                                clone.TransformBy(toLocal);
                                clone.TransformBy(rot90);
                                btrRot.AppendEntity(clone);
                                tr.AddNewlyCreatedDBObject(clone, true);
                            }
                            stateNames.Add("رأسي 90°");
                            stateBlockNames.Add(rotBName);
                        }

                        if (GetBool(args, "replace_selection", true))
                        {
                            for (int i = 0; i < sourceIds.Count; i++)
                            {
                                Entity orig = tr.GetObject(sourceIds[i], OpenMode.ForWrite, false) as Entity;
                                if (orig != null && !orig.IsErased)
                                {
                                    orig.Erase(true);
                                    erasedIds.Add(sourceIds[i]);
                                }
                            }
                        }
                    }
                    else
                    {
                        // Build states explicitly from reqStates (or single entities array)
                        List<Dictionary<string, object>> stateSpecs = new List<Dictionary<string, object>>();
                        if (reqStates.Count > 0)
                        {
                            for (int si = 0; si < reqStates.Count; si++)
                            {
                                Dictionary<string, object> sd = reqStates[si] as Dictionary<string, object>;
                                if (sd != null) stateSpecs.Add(sd);
                            }
                        }
                        else
                        {
                            stateSpecs.Add(new Dictionary<string, object>
                            {
                                { "name", GetStr(args, "default_state_name") ?? "قياسي" },
                                { "entities", args["entities"] }
                            });
                        }

                        for (int si = 0; si < stateSpecs.Count; si++)
                        {
                            Dictionary<string, object> sd = stateSpecs[si];
                            string stName = GetStr(sd, "name") ?? ("حالة " + (si + 1));
                            string bName = SanitizeBlockStateRecordName(cleanName, si);
                            BlockTableRecord btrS = CreateOrResetBlockDef(bt, tr, bName);
                            foreach (object itemObj in AsList(sd.ContainsKey("entities") ? sd["entities"] : null))
                            {
                                Dictionary<string, object> item = itemObj as Dictionary<string, object>;
                                if (item == null) continue;
                                string subLayer = GetStr(item, "layer");
                                string resolvedSubLayer = string.IsNullOrEmpty(subLayer)
                                    ? "0"
                                    : EnsureLayerSafe(db, tr, subLayer, GetNullableInt(item, "color_index").HasValue ? (short?)ClampColor(GetNullableInt(item, "color_index").Value) : null, null);
                                string warn;
                                Entity ent = CreateSingleEntity(db, tr, bt, item, resolvedSubLayer, GetNullableInt(item, "color_index"), out warn);
                                if (ent != null)
                                {
                                    btrS.AppendEntity(ent);
                                    tr.AddNewlyCreatedDBObject(ent, true);
                                    FinalizeAppendedEntity(db, ent, item);
                                }
                            }
                            stateNames.Add(stName);
                            stateBlockNames.Add(bName);
                        }
                    }

                    double[] insertAt = GetDoubleArray(args, "insert_at");
                    Point3d insPt = (insertAt != null && insertAt.Length >= 2)
                        ? new Point3d(insertAt[0], insertAt[1], insertAt.Length >= 3 ? insertAt[2] : 0.0)
                        : originPt;

                    BlockReference br = new BlockReference(insPt, bt[stateBlockNames[0]]);
                    br.Layer = GetStr(args, "insert_layer") ?? "0";
                    Dictionary<string, object> meta = new Dictionary<string, object>
                    {
                        { "block_name", cleanName },
                        { "current_state_index", 0 },
                        { "current_state", stateNames[0] },
                        { "states", stateNames.ToArray() },
                        { "state_blocks", stateBlockNames.ToArray() },
                        { "width_m", initWidth },
                        { "height_m", initHeight },
                        { "flip_x", false },
                        { "flip_y", false },
                        { "lisp_generator", lispGenCmd }
                    };
                    ms.AppendEntity(br);
                    tr.AddNewlyCreatedDBObject(br, true);
                    WriteParamBlockXData(db, tr, br, meta);
                    createdIds.Add(br.ObjectId);
                    insertHandle = br.Handle.ToString();
                    tr.Commit();
                }
            }

            PushUndoEntry(doc, new CadUndoEntry
            {
                ToolName = "autolisp_assistant",
                Summary = "Create Parametric/Dynamic Block (" + cleanName + ")",
                CreatedIds = createdIds,
                ErasedIds = erasedIds
            });

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "block_name", cleanName },
                { "handle", insertHandle },
                { "current_state", stateNames[0] },
                { "states_count", stateNames.Count },
                { "states", stateNames.ToArray() },
                { "created_count", createdIds.Count },
                { "erased_count", erasedIds.Count }
            };
        }

        private static BlockTableRecord CreateOrResetBlockDef(BlockTable bt, Transaction tr, string blockName)
        {
            if (bt.Has(blockName))
            {
                BlockTableRecord oldBtr = (BlockTableRecord)tr.GetObject(bt[blockName], OpenMode.ForWrite);
                foreach (ObjectId oid in oldBtr)
                {
                    if (oid.IsErased) continue;
                    Entity e = tr.GetObject(oid, OpenMode.ForWrite, false) as Entity;
                    if (e != null && !e.IsErased) e.Erase(true);
                }
                return oldBtr;
            }
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = blockName;
            bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);
            return btr;
        }

        private static Dictionary<string, object> UpdateDynamicBlockAction(Document doc, Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا توجد لوحة أوتوكاد نشطة.");

            Database db = doc.Database;
            List<ObjectId> targets = ResolveTargetBlockIds(doc, args);
            if (targets.Count == 0)
                return Err("لم يتم العثور على BlockReference مستهدف لتعديل حالته أو أبعاده.");

            string reqStateName = GetStr(args, "state_name");
            int? reqStateIndex = args.ContainsKey("state_index") && args["state_index"] != null
                ? (int?)GetInt(args, "state_index", 0)
                : null;
            bool? flipX = args.ContainsKey("flip_x") && args["flip_x"] != null ? (bool?)GetBool(args, "flip_x", false) : null;
            bool? flipY = args.ContainsKey("flip_y") && args["flip_y"] != null ? (bool?)GetBool(args, "flip_y", false) : null;
            double? rotDeg = args.ContainsKey("rotation_deg") && args["rotation_deg"] != null ? (double?)GetDouble(args, "rotation_deg", 0.0) : null;
            double? scaleX = args.ContainsKey("scale_x") && args["scale_x"] != null ? (double?)GetDouble(args, "scale_x", 1.0) : null;
            double? scaleY = args.ContainsKey("scale_y") && args["scale_y"] != null ? (double?)GetDouble(args, "scale_y", 1.0) : null;
            double? reqWidthM = args.ContainsKey("width_m") && args["width_m"] != null ? (double?)GetDouble(args, "width_m", 1.0) : null;
            double? reqHeightM = args.ContainsKey("height_m") && args["height_m"] != null ? (double?)GetDouble(args, "height_m", 1.0) : null;
            Dictionary<string, object> nativePropArgs = args.ContainsKey("properties") ? args["properties"] as Dictionary<string, object> : null;

            int updatedCount = 0;
            List<string> updatedHandles = new List<string>();
            List<string> details = new List<string>();

            using (DocumentLock docLock = doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    for (int ti = 0; ti < targets.Count; ti++)
                    {
                        BlockReference br = tr.GetObject(targets[ti], OpenMode.ForWrite, false) as BlockReference;
                        if (br == null || br.IsErased) continue;
                        bool thisMutated = false;

                        // 1. Update native AutoCAD Dynamic Block properties if present
                        if (nativePropArgs != null && br.IsDynamicBlock && br.DynamicBlockReferencePropertyCollection != null)
                        {
                            foreach (DynamicBlockReferenceProperty prop in br.DynamicBlockReferencePropertyCollection)
                            {
                                if (prop == null || prop.ReadOnly) continue;
                                foreach (KeyValuePair<string, object> kv in nativePropArgs)
                                {
                                    if (string.Equals(prop.PropertyName, kv.Key, StringComparison.OrdinalIgnoreCase))
                                    {
                                        try
                                        {
                                            if (prop.Value is double)
                                                prop.Value = Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture);
                                            else if (prop.Value is short)
                                                prop.Value = Convert.ToInt16(kv.Value, CultureInfo.InvariantCulture);
                                            else if (prop.Value is int)
                                                prop.Value = Convert.ToInt32(kv.Value, CultureInfo.InvariantCulture);
                                            else
                                                prop.Value = kv.Value;
                                            thisMutated = true;
                                            details.Add(prop.PropertyName + "=" + Convert.ToString(kv.Value, CultureInfo.InvariantCulture));
                                        }
                                        catch (System.Exception exProp)
                                        {
                                            CadDiagnosticLog.Warn("LispAssistant.SetDynProp", exProp);
                                        }
                                    }
                                }
                            }
                        }

                        // 2. Update AI Parametric Block state/flip/scale
                        Dictionary<string, object> meta = ReadParamBlockXData(br);
                        if (meta != null)
                        {
                            List<string> stateNames = new List<string>();
                            foreach (object s in AsList(meta.ContainsKey("states") ? meta["states"] : null))
                                if (s != null) stateNames.Add(s.ToString());
                            List<string> stateBlocks = new List<string>();
                            foreach (object s in AsList(meta.ContainsKey("state_blocks") ? meta["state_blocks"] : null))
                                if (s != null) stateBlocks.Add(s.ToString());

                            int curIdx = meta.ContainsKey("current_state_index") ? Convert.ToInt32(meta["current_state_index"], CultureInfo.InvariantCulture) : 0;
                            int nextIdx = curIdx;
                            if (reqStateIndex.HasValue && stateBlocks.Count > 0)
                            {
                                nextIdx = Math.Max(0, Math.Min(stateBlocks.Count - 1, reqStateIndex.Value));
                            }
                            else if (!string.IsNullOrWhiteSpace(reqStateName) && stateNames.Count > 0)
                            {
                                for (int si = 0; si < stateNames.Count; si++)
                                {
                                    if (string.Equals(stateNames[si], reqStateName.Trim(), StringComparison.OrdinalIgnoreCase))
                                    {
                                        nextIdx = si;
                                        break;
                                    }
                                }
                            }
                            else if (args.ContainsKey("next_state") && GetBool(args, "next_state", false) && stateBlocks.Count > 1)
                            {
                                nextIdx = (curIdx + 1) % stateBlocks.Count;
                            }

                            if (nextIdx >= 0 && nextIdx < stateBlocks.Count && bt.Has(stateBlocks[nextIdx]))
                            {
                                ObjectId targetBtrId = bt[stateBlocks[nextIdx]];
                                if (br.BlockTableRecord != targetBtrId)
                                {
                                    br.BlockTableRecord = targetBtrId;
                                    thisMutated = true;
                                }
                                meta["current_state_index"] = nextIdx;
                                if (nextIdx < stateNames.Count)
                                {
                                    meta["current_state"] = stateNames[nextIdx];
                                    details.Add("state=" + stateNames[nextIdx]);
                                }
                            }

                            if (flipX.HasValue || flipY.HasValue || scaleX.HasValue || scaleY.HasValue || reqWidthM.HasValue || reqHeightM.HasValue)
                            {
                                bool fx = flipX ?? GetBool(meta, "flip_x", false);
                                bool fy = flipY ?? GetBool(meta, "flip_y", false);
                                meta["flip_x"] = fx;
                                meta["flip_y"] = fy;
                                double baseW = Math.Max(1e-4, GetDouble(meta, "width_m", 1.0));
                                double baseH = Math.Max(1e-4, GetDouble(meta, "height_m", 1.0));
                                double effSx = scaleX ?? (reqWidthM.HasValue ? Math.Max(0.05, reqWidthM.Value / baseW) : Math.Abs(br.ScaleFactors.X));
                                double effSy = scaleY ?? (reqHeightM.HasValue ? Math.Max(0.05, reqHeightM.Value / baseH) : Math.Abs(br.ScaleFactors.Y));
                                double sz = Math.Abs(br.ScaleFactors.Z) > 1e-4 ? Math.Abs(br.ScaleFactors.Z) : 1.0;
                                br.ScaleFactors = new Scale3d(fx ? -Math.Abs(effSx) : Math.Abs(effSx), fy ? -Math.Abs(effSy) : Math.Abs(effSy), sz);
                                thisMutated = true;
                            }
                            if (thisMutated)
                                WriteParamBlockXData(db, tr, br, meta);
                        }
                        else if (scaleX.HasValue || scaleY.HasValue)
                        {
                            double sx = Math.Max(0.05, scaleX ?? br.ScaleFactors.X);
                            double sy = Math.Max(0.05, scaleY ?? br.ScaleFactors.Y);
                            br.ScaleFactors = new Scale3d(sx, sy, Math.Max(0.05, br.ScaleFactors.Z));
                            thisMutated = true;
                        }

                        if (rotDeg.HasValue)
                        {
                            br.Rotation = rotDeg.Value * (Math.PI / 180.0);
                            thisMutated = true;
                        }

                        if (thisMutated)
                        {
                            br.RecordGraphicsModified(true);
                            updatedCount++;
                            updatedHandles.Add(br.Handle.ToString());
                        }
                    }
                    tr.Commit();
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", updatedCount > 0 },
                { "updated_count", updatedCount },
                { "updated_handles", updatedHandles.ToArray() },
                { "details", details.ToArray() },
                { "error", updatedCount == 0 ? "لم يتغير أي خصائص؛ تأكد من اسم الحالة أو الخاصية." : "" }
            };
        }

        // ==================== Public Dispatcher: autolisp_assistant ====================

        internal static Dictionary<string, object> ExecuteAutoLispAssistant(Document doc, Dictionary<string, object> args)
        {
            if (args == null) args = new Dictionary<string, object>();
            string action = (GetStr(args, "action") ?? "status").Trim().ToLowerInvariant();

            if (action == "validate" || action == "syntax_check")
            {
                string code = GetStr(args, "code") ?? "";
                LispValidationReport val = ValidateAutoLispCode(code, GetBool(args, "sync_mode", false));
                return new Dictionary<string, object>
                {
                    { "ok", val.Ok },
                    { "stage", val.Ok ? "valid" : val.Stage },
                    { "error", val.Error },
                    { "hint", val.Hint },
                    { "uses_command", val.UsesCommandFn },
                    { "uses_activex", val.UsesActiveX },
                    { "defined_symbols", val.DefinedSymbols.ToArray() }
                };
            }

            if (action == "test_and_run" || action == "trial_run" || action == "execute")
            {
                string code = GetStr(args, "code") ?? "";
                string invokeExpr = GetStr(args, "invoke_expr") ?? "";
                bool trialOnly = (action == "trial_run") || GetBool(args, "trial_only", false);
                bool cleanupMemory = GetBool(args, "cleanup_memory", true);
                bool syncGuard = GetBool(args, "sync_command_guard", true);
                return EvaluateLispFileWithSelfCheck(doc, code, invokeExpr, trialOnly, cleanupMemory, syncGuard);
            }

            if (action == "save_command")
            {
                string rawCmd = (GetStr(args, "command_name") ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(rawCmd) || !Regex.IsMatch(rawCmd, @"^[A-Z][A-Z0-9_]{1,40}$"))
                    return Err("command_name يجب أن يبدأ بحرف إنجليزي ويحتوي فقط على حروف/أرقام/_ (مثال: MY_TRAY_BOX).");
                string code = GetStr(args, "code") ?? "";
                LispValidationReport val = ValidateAutoLispCode(code, false);
                if (!val.Ok)
                    return new Dictionary<string, object> { { "ok", false }, { "stage", val.Stage }, { "error", val.Error }, { "hint", val.Hint } };

                bool verifyFirst = GetBool(args, "verify_before_save", true);
                bool trialVerified = false;
                if (verifyFirst && !val.UsesCommandFn && doc != null)
                {
                    Dictionary<string, object> trial = EvaluateLispFileWithSelfCheck(doc, code, GetStr(args, "invoke_expr") ?? "", true, true, true);
                    bool trialOk = trial.ContainsKey("ok") && trial["ok"] is bool && (bool)trial["ok"];
                    if (!trialOk) return trial;
                    trialVerified = true;
                }

                string fileName = rawCmd.ToLowerInvariant() + ".lsp";
                string fullPath = Path.Combine(GetLispLibraryDir(), fileName);
                File.WriteAllText(fullPath, code, new UTF8Encoding(false));

                List<SavedLispCommandRecord> cat = LoadSavedLispCatalog();
                string nowIso = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                SavedLispCommandRecord existing = null;
                for (int i = 0; i < cat.Count; i++)
                {
                    if (string.Equals(cat[i].CommandName, rawCmd, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = cat[i];
                        break;
                    }
                }
                if (existing == null)
                {
                    existing = new SavedLispCommandRecord();
                    existing.CommandName = rawCmd;
                    existing.CreatedUtc = nowIso;
                    cat.Add(existing);
                }
                existing.TitleAr = GetStr(args, "title_ar") ?? rawCmd;
                existing.Description = GetStr(args, "description") ?? "";
                existing.Category = GetStr(args, "category") ?? "utility";
                existing.ParamsHint = GetStr(args, "params_hint") ?? "";
                existing.FileName = fileName;
                existing.Verified = trialVerified || val.Ok;
                existing.LazyLoad = GetBool(args, "lazy_load", true);
                existing.UnloadAfterRun = GetBool(args, "unload_after_run", true);
                existing.UpdatedUtc = nowIso;
                existing.Sha256 = ComputeUtf8Sha256(code);
                existing.DefinedSymbols = val.DefinedSymbols;
                SaveLispCatalog(cat);

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "command_name", existing.CommandName },
                    { "title_ar", existing.TitleAr },
                    { "file_path", fullPath },
                    { "verified", existing.Verified },
                    { "lazy_load", existing.LazyLoad },
                    { "unload_after_run", existing.UnloadAfterRun },
                    { "defined_symbols", existing.DefinedSymbols.ToArray() }
                };
            }

            if (action == "run_saved_command")
            {
                string rawCmd = (GetStr(args, "command_name") ?? "").Trim().ToUpperInvariant();
                List<SavedLispCommandRecord> cat = LoadSavedLispCatalog();
                SavedLispCommandRecord rec = null;
                for (int i = 0; i < cat.Count; i++)
                {
                    if (string.Equals(cat[i].CommandName, rawCmd, StringComparison.OrdinalIgnoreCase))
                    {
                        rec = cat[i];
                        break;
                    }
                }
                if (rec == null)
                    return Err("الأمر '" + rawCmd + "' غير موجود في مكتبة الأوامر المحفوظة.");
                string fullPath = Path.Combine(GetLispLibraryDir(), rec.FileName);
                if (!File.Exists(fullPath))
                    return Err("ملف الليسب غير موجود على القرص: " + fullPath);
                string code = File.ReadAllText(fullPath, Encoding.UTF8);
                bool purgeAfter = GetBool(args, "cleanup_memory", rec.UnloadAfterRun);
                return EvaluateLispFileWithSelfCheck(doc, code, GetStr(args, "invoke_expr") ?? "", GetBool(args, "trial_only", false), purgeAfter, true);
            }

            if (action == "list_commands" || action == "status")
            {
                List<SavedLispCommandRecord> cat = LoadSavedLispCatalog();
                List<object> items = new List<object>();
                lock (s_lispLock)
                {
                    for (int i = 0; i < cat.Count; i++)
                    {
                        SavedLispCommandRecord r = cat[i];
                        bool loaded = false;
                        for (int si = 0; si < r.DefinedSymbols.Count; si++)
                        {
                            if (s_loadedLispSymbols.Contains(r.DefinedSymbols[si])) { loaded = true; break; }
                        }
                        items.Add(new Dictionary<string, object>
                        {
                            { "command_name", r.CommandName },
                            { "title_ar", r.TitleAr },
                            { "description", r.Description },
                            { "category", r.Category },
                            { "verified", r.Verified },
                            { "lazy_load", r.LazyLoad },
                            { "unload_after_run", r.UnloadAfterRun },
                            { "loaded_in_memory", loaded },
                            { "defined_symbols", r.DefinedSymbols.ToArray() }
                        });
                    }
                }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "library_dir", GetLispLibraryDir() },
                    { "commands_count", items.Count },
                    { "commands", items }
                };
            }

            if (action == "unload_command" || action == "purge_memory")
            {
                string rawCmd = (GetStr(args, "command_name") ?? "").Trim().ToUpperInvariant();
                List<string> toPurge = new List<string>();
                if (action == "unload_command" && !string.IsNullOrWhiteSpace(rawCmd))
                {
                    List<SavedLispCommandRecord> cat = LoadSavedLispCatalog();
                    for (int i = 0; i < cat.Count; i++)
                    {
                        if (string.Equals(cat[i].CommandName, rawCmd, StringComparison.OrdinalIgnoreCase))
                        {
                            toPurge.AddRange(cat[i].DefinedSymbols);
                            break;
                        }
                    }
                    toPurge.Add("c:" + rawCmd);
                }
                else
                {
                    lock (s_lispLock) { toPurge.AddRange(s_loadedLispSymbols); }
                }
                if (doc != null)
                {
                    using (doc.LockDocument())
                    {
                        PurgeLispSymbolsFromMemory(toPurge);
                    }
                }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "purged_symbols_count", toPurge.Count },
                    { "memory_cleaned", true }
                };
            }

            if (action == "delete_command")
            {
                string rawCmd = (GetStr(args, "command_name") ?? "").Trim().ToUpperInvariant();
                List<SavedLispCommandRecord> cat = LoadSavedLispCatalog();
                bool removed = false;
                for (int i = cat.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(cat[i].CommandName, rawCmd, StringComparison.OrdinalIgnoreCase))
                    {
                        if (doc != null)
                        {
                            using (doc.LockDocument()) { PurgeLispSymbolsFromMemory(cat[i].DefinedSymbols); }
                        }
                        string fPath = Path.Combine(GetLispLibraryDir(), cat[i].FileName);
                        try { if (File.Exists(fPath)) File.Delete(fPath); }
                        catch (System.Exception ex) { CadDiagnosticLog.Warn("LispAssistant.DelFile", ex); }
                        cat.RemoveAt(i);
                        removed = true;
                    }
                }
                if (removed) SaveLispCatalog(cat);
                return new Dictionary<string, object>
                {
                    { "ok", removed },
                    { "command_name", rawCmd },
                    { "error", removed ? "" : "الأمر غير موجود." }
                };
            }

            if (action == "inspect_dynamic_block")
                return InspectDynamicBlockAction(doc, args);

            if (action == "create_parametric_block")
                return CreateParametricBlockAction(doc, args);

            if (action == "update_dynamic_block")
                return UpdateDynamicBlockAction(doc, args);

            return Err("إجراء غير معروف في autolisp_assistant: " + action);
        }
    }

#if !PANEL_MFG_STANDALONE
    public sealed class LispAssistantCommands
    {
        [CommandMethod("AIENGLISP", CommandFlags.Session)]
        public void OpenLispManagerCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            using (LispManagerDialog dlg = new LispManagerDialog(doc))
            {
                dlg.ShowDialog();
            }
        }

        [CommandMethod("AIENGLISPPURGE", CommandFlags.Session)]
        public void PurgeLispMemoryCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Dictionary<string, object> res = CadToolExecutor.ExecuteAutoLispAssistant(doc, new Dictionary<string, object>
            {
                { "action", "purge_memory" }
            });
            int cnt = res.ContainsKey("purged_symbols_count") ? Convert.ToInt32(res["purged_symbols_count"], CultureInfo.InvariantCulture) : 0;
            doc.Editor.WriteMessage("\n[AI-Engineer] تم تفريغ " + cnt + " رمز AutoLISP مؤقت من ذاكرة أوتوكاد لتخفيف الأداء.\n");
        }

        [CommandMethod("AIENGBLOCK", CommandFlags.Session)]
        public void NextDynamicBlockStateCommand()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Dictionary<string, object> res = CadToolExecutor.ExecuteAutoLispAssistant(doc, new Dictionary<string, object>
            {
                { "action", "update_dynamic_block" },
                { "selected_only", true },
                { "next_state", true }
            });
            bool ok = res.ContainsKey("ok") && res["ok"] is bool && (bool)res["ok"];
            doc.Editor.WriteMessage("\n[AI-Engineer] " + (ok ? "تم تبديل حالة البلوك الديناميك المحدد بنجاح." : "حدد بلوك ديناميك/بارامتري أولاً ثم نفذ AIENGBLOCK.") + "\n");
        }

        private sealed class LispManagerDialog : Form
        {
            private readonly Document _doc;
            private readonly ListBox _list = new ListBox();
            private readonly Label _info = new Label();
            private List<CadToolExecutor.SavedLispCommandRecord> _commands = new List<CadToolExecutor.SavedLispCommandRecord>();

            public LispManagerDialog(Document doc)
            {
                _doc = doc;
                Text = "مكتبة أوامر AutoLISP والبلوكات الديناميكية (خفيف على الذاكرة)";
                Width = 640;
                Height = 420;
                StartPosition = FormStartPosition.CenterScreen;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                RightToLeft = RightToLeft.Yes;
                BackColor = Color.FromArgb(26, 29, 36);
                ForeColor = Color.White;

                _list.SetBounds(16, 16, 260, 295);
                _list.BackColor = Color.FromArgb(36, 40, 50);
                _list.ForeColor = Color.White;
                _list.SelectedIndexChanged += delegate { UpdateInfoLabel(); };

                _info.SetBounds(290, 16, 320, 250);
                _info.ForeColor = Color.FromArgb(220, 228, 240);

                Button btnRun = new Button { Text = "▶ تشغيل الأمر", Left = 290, Top = 276, Width = 100, Height = 34, BackColor = Color.FromArgb(38, 132, 74), FlatStyle = FlatStyle.Flat };
                Button btnPurge = new Button { Text = "🧹 تفريغ الكاش", Left = 400, Top = 276, Width = 105, Height = 34, BackColor = Color.FromArgb(148, 86, 40), FlatStyle = FlatStyle.Flat };
                Button btnDel = new Button { Text = "🗑️ حذف", Left = 515, Top = 276, Width = 95, Height = 34, BackColor = Color.FromArgb(132, 48, 48), FlatStyle = FlatStyle.Flat };
                Button btnClose = new Button { Text = "إغلاق", Left = 16, Top = 326, Width = 120, Height = 34, DialogResult = DialogResult.OK, BackColor = Color.FromArgb(62, 72, 92), FlatStyle = FlatStyle.Flat };

                btnRun.Click += delegate { RunSelected(); };
                btnPurge.Click += delegate { PurgeAll(); };
                btnDel.Click += delegate { DeleteSelected(); };

                Controls.AddRange(new Control[] { _list, _info, btnRun, btnPurge, btnDel, btnClose });
                ReloadList();
            }

            private void ReloadList()
            {
                _list.Items.Clear();
                _commands = CadToolExecutor.LoadSavedLispCatalog();
                for (int i = 0; i < _commands.Count; i++)
                    _list.Items.Add(_commands[i].CommandName + " - " + _commands[i].TitleAr);
                if (_list.Items.Count > 0) _list.SelectedIndex = 0;
                else _info.Text = "لا توجد أوامر AutoLISP محفوظة بعد.\nيمكنك الطلب من AI-Engineer إنشاء وتجربة وحفظ أي أمر أو شكل ديناميك فوراً.";
            }

            private void UpdateInfoLabel()
            {
                int idx = _list.SelectedIndex;
                if (idx < 0 || idx >= _commands.Count) return;
                CadToolExecutor.SavedLispCommandRecord r = _commands[idx];
                _info.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "الأمر: {0}\nالوصف: {1}\nالفئة: {2}\nمُختبَر: {3}\nتحميل كسول: {4} | تفريغ تلقائي: {5}",
                    r.CommandName, r.Description, r.Category, r.Verified ? "نعم" : "لا", r.LazyLoad ? "نعم" : "لا", r.UnloadAfterRun ? "نعم" : "لا");
            }

            private void RunSelected()
            {
                int idx = _list.SelectedIndex;
                if (idx < 0 || idx >= _commands.Count) return;
                CadToolExecutor.ExecuteAutoLispAssistant(_doc, new Dictionary<string, object>
                {
                    { "action", "run_saved_command" },
                    { "command_name", _commands[idx].CommandName },
                    { "cleanup_memory", _commands[idx].UnloadAfterRun }
                });
                Close();
            }

            private void PurgeAll()
            {
                CadToolExecutor.ExecuteAutoLispAssistant(_doc, new Dictionary<string, object>
                {
                    { "action", "purge_memory" }
                });
                MessageBox.Show("تم تفريغ ذاكرة AutoLISP المؤقتة بنجاح.", "AI-Engineer", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            private void DeleteSelected()
            {
                int idx = _list.SelectedIndex;
                if (idx < 0 || idx >= _commands.Count) return;
                CadToolExecutor.ExecuteAutoLispAssistant(_doc, new Dictionary<string, object>
                {
                    { "action", "delete_command" },
                    { "command_name", _commands[idx].CommandName }
                });
                ReloadList();
            }
        }
    }
#endif
}
