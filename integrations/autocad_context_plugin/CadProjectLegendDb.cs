using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace AIEngineer.AutoCAD
{
    internal static partial class CadToolExecutor
    {
        // ==================== Phase 3: Persistent Project Legend Spec Database ====================

        internal sealed class ProjectLegendSpecItem
        {
            public string BlockName = "";
            public string LegendTag = "";
            public string Description = "";
            public double? Watt;
            public double? Va;
            public double? VoltageV;
            public double? PowerFactor;
            public double? Lumens;
            public double? EfficacyLmW;
            public double? WidthM;
            public double? LengthM;
            public double? HeightM;
            public double? BeamAngleDeg;
            public int? CctKelvin;
            public int? Cri;
            public string IpRating = "";
            public string MountingType = "";
            public string IesPath = "";
            public bool IsEmergency;
            public string InheritedFrom = "";
            public string Category = "lighting";
            public string Source = "drawing_legend";
            public string UpdatedUtc = "";
        }

        private static readonly Dictionary<IntPtr, Dictionary<string, ProjectLegendSpecItem>> s_legendCatalogByDb =
            new Dictionary<IntPtr, Dictionary<string, ProjectLegendSpecItem>>();
        private static readonly HashSet<IntPtr> s_legendLoadedForDb =
            new HashSet<IntPtr>();
        private static readonly HashSet<IntPtr> s_legendAutoExtractedByDb =
            new HashSet<IntPtr>();
        private static readonly HashSet<IntPtr> s_legendSuppressAutoExtractByDb =
            new HashSet<IntPtr>();
        private static readonly Dictionary<IntPtr, DateTime> s_legendLoadedMtimeByDb =
            new Dictionary<IntPtr, DateTime>();
        private static readonly Dictionary<IntPtr, Dictionary<string, Dictionary<string, object>>> s_dialuxRoomPrefsByDb =
            new Dictionary<IntPtr, Dictionary<string, Dictionary<string, object>>>();

        private static Dictionary<string, object> LegendSpecToDict(ProjectLegendSpecItem item)
        {
            Dictionary<string, object> d = new Dictionary<string, object>
            {
                { "block_name", item.BlockName ?? "" },
                { "legend_tag", item.LegendTag ?? "" },
                { "description", item.Description ?? "" },
                { "watt", item.Watt.HasValue ? (object)Math.Round(item.Watt.Value, 2) : null },
                { "va", item.Va.HasValue ? (object)Math.Round(item.Va.Value, 2) : null },
                { "voltage_v", item.VoltageV.HasValue ? (object)Math.Round(item.VoltageV.Value, 1) : null },
                { "power_factor", item.PowerFactor.HasValue ? (object)Math.Round(item.PowerFactor.Value, 3) : null },
                { "lumens", item.Lumens.HasValue ? (object)Math.Round(item.Lumens.Value, 0) : null },
                { "efficacy_lm_w", item.EfficacyLmW.HasValue ? (object)Math.Round(item.EfficacyLmW.Value, 1) : null },
                { "width_m", item.WidthM.HasValue ? (object)Math.Round(item.WidthM.Value, 3) : null },
                { "length_m", item.LengthM.HasValue ? (object)Math.Round(item.LengthM.Value, 3) : null },
                { "height_m", item.HeightM.HasValue ? (object)Math.Round(item.HeightM.Value, 3) : null },
                { "beam_angle_deg", item.BeamAngleDeg.HasValue ? (object)Math.Round(item.BeamAngleDeg.Value, 1) : null },
                { "cct_kelvin", item.CctKelvin.HasValue ? (object)item.CctKelvin.Value : null },
                { "cri", item.Cri.HasValue ? (object)item.Cri.Value : null },
                { "ip_rating", item.IpRating ?? "" },
                { "mounting_type", item.MountingType ?? "" },
                { "ies_path", item.IesPath ?? "" },
                { "is_emergency", item.IsEmergency },
                { "inherited_from", item.InheritedFrom ?? "" },
                { "category", item.Category ?? "lighting" },
                { "source", item.Source ?? "drawing_legend" },
                { "updated_utc", item.UpdatedUtc ?? "" }
            };
            return d;
        }

        private static ProjectLegendSpecItem LegendSpecFromDict(string keyHint, Dictionary<string, object> d)
        {
            if (d == null) return null;
            string bn = GetStr(d, "block_name") ?? keyHint ?? "";
            if (string.IsNullOrWhiteSpace(bn)) return null;
            return new ProjectLegendSpecItem
            {
                BlockName = bn.Trim(),
                LegendTag = GetStr(d, "legend_tag") ?? "",
                Description = GetStr(d, "description") ?? "",
                Watt = GetNullableDouble(d, "watt"),
                Va = GetNullableDouble(d, "va"),
                VoltageV = GetNullableDouble(d, "voltage_v"),
                PowerFactor = GetNullableDouble(d, "power_factor"),
                Lumens = GetNullableDouble(d, "lumens"),
                EfficacyLmW = GetNullableDouble(d, "efficacy_lm_w"),
                WidthM = GetNullableDouble(d, "width_m"),
                LengthM = GetNullableDouble(d, "length_m"),
                HeightM = GetNullableDouble(d, "height_m"),
                BeamAngleDeg = GetNullableDouble(d, "beam_angle_deg"),
                CctKelvin = GetNullableInt(d, "cct_kelvin"),
                Cri = GetNullableInt(d, "cri"),
                IpRating = GetStr(d, "ip_rating") ?? "",
                MountingType = GetStr(d, "mounting_type") ?? "",
                IesPath = GetStr(d, "ies_path") ?? "",
                IsEmergency = GetBool(d, "is_emergency", false),
                InheritedFrom = GetStr(d, "inherited_from") ?? "",
                Category = !string.IsNullOrWhiteSpace(GetStr(d, "category")) ? GetStr(d, "category").Trim().ToLowerInvariant() : "lighting",
                Source = !string.IsNullOrWhiteSpace(GetStr(d, "source")) ? GetStr(d, "source").Trim() : "drawing_legend",
                UpdatedUtc = GetStr(d, "updated_utc") ?? ""
            };
        }

        private static ProjectLegendSpecItem CloneLegendSpec(ProjectLegendSpecItem s)
        {
            if (s == null) return null;
            return new ProjectLegendSpecItem
            {
                BlockName = s.BlockName ?? "",
                LegendTag = s.LegendTag ?? "",
                Description = s.Description ?? "",
                Watt = s.Watt,
                Va = s.Va,
                VoltageV = s.VoltageV,
                PowerFactor = s.PowerFactor,
                Lumens = s.Lumens,
                EfficacyLmW = s.EfficacyLmW,
                WidthM = s.WidthM,
                LengthM = s.LengthM,
                HeightM = s.HeightM,
                BeamAngleDeg = s.BeamAngleDeg,
                CctKelvin = s.CctKelvin,
                Cri = s.Cri,
                IpRating = s.IpRating ?? "",
                MountingType = s.MountingType ?? "",
                IesPath = s.IesPath ?? "",
                IsEmergency = s.IsEmergency,
                InheritedFrom = s.InheritedFrom ?? "",
                Category = s.Category ?? "lighting",
                Source = s.Source ?? "drawing_legend",
                UpdatedUtc = s.UpdatedUtc ?? ""
            };
        }

        private static bool IsProjectTempOrProtectedDir(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return true;
            try
            {
                string full = Path.GetFullPath(dirPath).TrimEnd('\\', '/') + "\\";
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrEmpty(pf) && full.StartsWith(pf.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrEmpty(pf86) && full.StartsWith(pf86.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrEmpty(win) && full.StartsWith(win.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                string tmp = Path.GetTempPath();
                if (!string.IsNullOrEmpty(tmp) && full.StartsWith(tmp.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { return true; }
            return false;
        }

        private static string ComputeShortPathHash(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes((text ?? "").ToLowerInvariant()));
                StringBuilder sb = new StringBuilder(8);
                for (int i = 0; i < 4 && i < h.Length; i++) sb.Append(h[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static void ResolveProjectDbPaths(
            Document doc,
            Database db,
            out string primaryPath,
            out string portableDwgMirrorPath,
            out string indexPath,
            out string dwgPathOut)
        {
            primaryPath = null;
            portableDwgMirrorPath = null;
            indexPath = null;
            dwgPathOut = "";
            try
            {
                string docPath = (db != null && !string.IsNullOrWhiteSpace(db.Filename))
                    ? db.Filename
                    : (doc != null ? doc.Name : "");
                if (string.IsNullOrWhiteSpace(docPath) || !Path.IsPathRooted(docPath) || !File.Exists(docPath) ||
                    !string.Equals(Path.GetExtension(docPath), ".dwg", StringComparison.OrdinalIgnoreCase))
                    return;

                string fullDoc = Path.GetFullPath(docPath);
                dwgPathOut = fullDoc;
                string dwgDir = Path.GetDirectoryName(fullDoc) ?? "";
                string folderName = Path.GetFileName(dwgDir.TrimEnd('\\', '/'));
                if (string.IsNullOrWhiteSpace(folderName))
                    folderName = Path.GetFileNameWithoutExtension(fullDoc);
                string slug = Regex.Replace(folderName ?? "project", @"[^A-Za-z0-9_\-]+", "_").Trim('_');
                if (string.IsNullOrWhiteSpace(slug)) slug = "project";
                if (slug.Length > 36) slug = slug.Substring(0, 36);

                string keyBasis = !string.IsNullOrEmpty(dwgDir) && !IsProjectTempOrProtectedDir(dwgDir) ? dwgDir : fullDoc;
                string hash = ComputeShortPathHash(keyBasis);

                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localApp))
                {
                    string rootDbDir = Path.Combine(Path.Combine(localApp, "AI-Engineer"), "project_db");
                    string projDir = Path.Combine(rootDbDir, slug + "_" + hash);
                    primaryPath = Path.Combine(projDir, "project_database.json");
                    indexPath = Path.Combine(rootDbDir, "projects_index.json");
                }

                if (!string.IsNullOrEmpty(dwgDir) && !IsProjectTempOrProtectedDir(dwgDir))
                    portableDwgMirrorPath = Path.Combine(dwgDir, ".ai-engineer-project-db.json");
            }
            catch (System.Exception __swallowed1) { CadDiagnosticLog.Warn("CadProjectLegendDb:L186", __swallowed1); }
        }

        private static void EnsureProjectLegendDbLoadedLocked(Document doc, Database db)
        {
            EnsureDocDestroyedHook();
            if (db == null || db.UnmanagedObject == IntPtr.Zero) return;
            IntPtr dbPtr = db.UnmanagedObject;

            string primaryPath, mirrorPath, indexPath, docPath;
            ResolveProjectDbPaths(doc, db, out primaryPath, out mirrorPath, out indexPath, out docPath);
            bool hasPrim = !string.IsNullOrEmpty(primaryPath) && File.Exists(primaryPath);
            bool hasMir = !string.IsNullOrEmpty(mirrorPath) && File.Exists(mirrorPath);
            string readPath = null;
            if (hasPrim && hasMir)
            {
                try
                {
                    DateTime pt = File.GetLastWriteTimeUtc(primaryPath);
                    DateTime mt = File.GetLastWriteTimeUtc(mirrorPath);
                    readPath = (mt > pt) ? mirrorPath : primaryPath;
                }
                catch { readPath = primaryPath; }
            }
            else if (hasPrim) readPath = primaryPath;
            else if (hasMir) readPath = mirrorPath;

            DateTime diskMtime = DateTime.MinValue;
            if (!string.IsNullOrEmpty(readPath))
            {
                try { diskMtime = File.GetLastWriteTimeUtc(readPath); } catch (System.Exception __swallowed2) { CadDiagnosticLog.Warn("CadProjectLegendDb:L216", __swallowed2); }
            }

            if (s_legendLoadedForDb.Contains(dbPtr))
            {
                if (string.IsNullOrEmpty(readPath)) return;
                DateTime prevMtime;
                if (s_legendLoadedMtimeByDb.TryGetValue(dbPtr, out prevMtime) && prevMtime == diskMtime)
                    return;
            }
            s_legendLoadedForDb.Add(dbPtr);
            if (!string.IsNullOrEmpty(readPath))
                s_legendLoadedMtimeByDb[dbPtr] = diskMtime;

            Dictionary<string, ProjectLegendSpecItem> cat;
            if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat))
            {
                cat = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);
                s_legendCatalogByDb[dbPtr] = cat;
            }

            try
            {
                if (string.IsNullOrEmpty(readPath)) return;

                string raw = File.ReadAllText(readPath, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.DeserializeObject(raw) as Dictionary<string, object>;
                if (root == null) return;

                Dictionary<string, object> legMap = root.ContainsKey("legend_catalog")
                    ? (root["legend_catalog"] as Dictionary<string, object>)
                    : null;
                if (legMap != null)
                {
                    foreach (KeyValuePair<string, object> kv in legMap)
                    {
                        Dictionary<string, object> ld = kv.Value as Dictionary<string, object>;
                        ProjectLegendSpecItem parsed = LegendSpecFromDict(kv.Key, ld);
                        if (parsed != null && !string.IsNullOrEmpty(parsed.BlockName))
                            cat[parsed.BlockName] = parsed;
                    }
                }

                // Import sibling-DWG circuits (e.g. Lighting.dwg + Power.dwg in same project folder)
                Dictionary<string, object> diskCircs = root.ContainsKey("circuits")
                    ? (root["circuits"] as Dictionary<string, object>)
                    : null;
                if (diskCircs != null)
                {
                    Dictionary<string, SavedCircuitRecord> bucket;
                    if (!s_savedCircuitsByDb.TryGetValue(dbPtr, out bucket))
                    {
                        bucket = new Dictionary<string, SavedCircuitRecord>(StringComparer.OrdinalIgnoreCase);
                        s_savedCircuitsByDb[dbPtr] = bucket;
                    }
                    foreach (KeyValuePair<string, object> kv in diskCircs)
                    {
                        SavedCircuitRecord rec = ParseSavedCircuitFromDict(kv.Key, kv.Value as Dictionary<string, object>);
                        if (rec == null) continue;
                        string normKey = NormalizeCircuitKey(rec.CircuitName);
                        if (string.IsNullOrEmpty(normKey)) continue;
                        SavedCircuitRecord existing;
                        if (!bucket.TryGetValue(normKey, out existing) || existing == null)
                        {
                            bucket[normKey] = rec;
                        }
                        else if (!IsRecordFromCurrentDrawing(doc, existing) && (rec.Approved || rec.UserLocked))
                        {
                            bucket[normKey] = rec;
                        }
                    }
                }

                Dictionary<string, object> dialuxRoomsRaw = root.ContainsKey("dialux_rooms")
                    ? (root["dialux_rooms"] as Dictionary<string, object>)
                    : null;
                if (dialuxRoomsRaw != null)
                {
                    Dictionary<string, Dictionary<string, object>> rMap;
                    if (!s_dialuxRoomPrefsByDb.TryGetValue(dbPtr, out rMap))
                    {
                        rMap = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                        s_dialuxRoomPrefsByDb[dbPtr] = rMap;
                    }
                    foreach (KeyValuePair<string, object> rkv in dialuxRoomsRaw)
                    {
                        Dictionary<string, object> rv = rkv.Value as Dictionary<string, object>;
                        if (rv == null || string.IsNullOrWhiteSpace(rkv.Key)) continue;
                        rMap[rkv.Key] = new Dictionary<string, object>(rv, StringComparer.OrdinalIgnoreCase);
                    }
                }

                Dictionary<string, object> boqManRaw = root.ContainsKey("boq_manpower_config")
                    ? (root["boq_manpower_config"] as Dictionary<string, object>)
                    : null;
                if (boqManRaw != null && !s_boqManpowerConfigByDb.ContainsKey(dbPtr))
                {
                    s_boqManpowerConfigByDb[dbPtr] = DictToBoqManpowerConfig(boqManRaw);
                }
            }
            catch (System.Exception __swallowed3) { CadDiagnosticLog.Warn("CadProjectLegendDb:L309", __swallowed3); }
        }

        private static void SaveProjectDatabaseToDiskLocked(Document doc, Database db)
        {
            try
            {
                if (db == null || db.UnmanagedObject == IntPtr.Zero) return;
                IntPtr dbPtr = db.UnmanagedObject;
                string primaryPath, mirrorPath, indexPath, docPath;
                ResolveProjectDbPaths(doc, db, out primaryPath, out mirrorPath, out indexPath, out docPath);
                if (string.IsNullOrEmpty(primaryPath) && string.IsNullOrEmpty(mirrorPath)) return;

                EnsureSidecarLoadedLocked(doc, db);
                EnsureProjectLegendDbLoadedLocked(doc, db);

                Dictionary<string, ProjectLegendSpecItem> cat;
                if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat))
                    cat = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);

                Dictionary<string, object> legSerialized = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, ProjectLegendSpecItem> kv in cat)
                {
                    if (kv.Value != null) legSerialized[kv.Value.BlockName] = LegendSpecToDict(kv.Value);
                }

                // Merge existing on-disk circuits from sibling DWGs before applying current-DWG records
                Dictionary<string, SavedCircuitRecord> mergedCircuits = new Dictionary<string, SavedCircuitRecord>(StringComparer.OrdinalIgnoreCase);
                JavaScriptSerializer readSer = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
                string existingDiskPath = (!string.IsNullOrEmpty(primaryPath) && File.Exists(primaryPath))
                    ? primaryPath
                    : ((!string.IsNullOrEmpty(mirrorPath) && File.Exists(mirrorPath)) ? mirrorPath : null);
                if (!string.IsNullOrEmpty(existingDiskPath))
                {
                    try
                    {
                        Dictionary<string, object> diskRoot = readSer.DeserializeObject(File.ReadAllText(existingDiskPath, Encoding.UTF8)) as Dictionary<string, object>;
                        Dictionary<string, object> diskCircs = (diskRoot != null && diskRoot.ContainsKey("circuits"))
                            ? (diskRoot["circuits"] as Dictionary<string, object>)
                            : null;
                        if (diskCircs != null)
                        {
                            foreach (KeyValuePair<string, object> kv in diskCircs)
                            {
                                SavedCircuitRecord dRec = ParseSavedCircuitFromDict(kv.Key, kv.Value as Dictionary<string, object>);
                                if (dRec == null) continue;
                                string nk = NormalizeCircuitKey(dRec.CircuitName);
                                if (!string.IsNullOrEmpty(nk)) mergedCircuits[nk] = dRec;
                            }
                        }
                    }
                    catch (System.Exception __swallowed4) { CadDiagnosticLog.Warn("CadProjectLegendDb:L360", __swallowed4); }
                }

                Dictionary<string, SavedCircuitRecord> circBucket;
                if (s_savedCircuitsByDb.TryGetValue(dbPtr, out circBucket) && circBucket != null)
                {
                    foreach (KeyValuePair<string, SavedCircuitRecord> kv in circBucket)
                    {
                        SavedCircuitRecord r = kv.Value;
                        if (r == null) continue;
                        string nk = NormalizeCircuitKey(r.CircuitName);
                        if (string.IsNullOrEmpty(nk)) nk = kv.Key;
                        SavedCircuitRecord diskRec;
                        if (mergedCircuits.TryGetValue(nk, out diskRec) && diskRec != null && !IsRecordFromCurrentDrawing(doc, diskRec))
                        {
                            if (!IsRecordFromCurrentDrawing(doc, r) || (!r.Approved && !r.UserLocked && (diskRec.Approved || diskRec.UserLocked)))
                                continue;
                        }
                        mergedCircuits[nk] = CloneSavedRecord(r);
                    }
                }

                List<KeyValuePair<string, SavedCircuitRecord>> sortedCircs = new List<KeyValuePair<string, SavedCircuitRecord>>(mergedCircuits);
                sortedCircs.Sort(delegate(KeyValuePair<string, SavedCircuitRecord> a, KeyValuePair<string, SavedCircuitRecord> b)
                {
                    return CompareCircuitKeysNatural(
                        a.Value != null ? a.Value.PanelName : "",
                        a.Value != null ? a.Value.CircuitName : a.Key,
                        b.Value != null ? b.Value.PanelName : "",
                        b.Value != null ? b.Value.CircuitName : b.Key);
                });

                Dictionary<string, object> circSerialized = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                for (int si = 0; si < sortedCircs.Count; si++)
                {
                    SavedCircuitRecord r = sortedCircs[si].Value;
                    if (r != null) circSerialized[sortedCircs[si].Key] = SavedCircuitToDict(r);
                }

                Dictionary<string, object> existingDiskDialuxRooms = null;
                Dictionary<string, object> existingDiskBoqManConfig = null;
                if (!string.IsNullOrEmpty(existingDiskPath))
                {
                    try
                    {
                        Dictionary<string, object> dr2 = readSer.DeserializeObject(File.ReadAllText(existingDiskPath, Encoding.UTF8)) as Dictionary<string, object>;
                        if (dr2 != null && dr2.ContainsKey("dialux_rooms"))
                            existingDiskDialuxRooms = dr2["dialux_rooms"] as Dictionary<string, object>;
                        if (dr2 != null && dr2.ContainsKey("boq_manpower_config"))
                            existingDiskBoqManConfig = dr2["boq_manpower_config"] as Dictionary<string, object>;
                    }
                    catch (System.Exception __swallowed5) { CadDiagnosticLog.Warn("CadProjectLegendDb:L408", __swallowed5); }
                }
                Dictionary<string, object> dialuxRoomsSerialized = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                if (existingDiskDialuxRooms != null)
                {
                    foreach (KeyValuePair<string, object> rkv in existingDiskDialuxRooms)
                    {
                        Dictionary<string, object> rv = rkv.Value as Dictionary<string, object>;
                        if (rv != null && !string.IsNullOrWhiteSpace(rkv.Key))
                            dialuxRoomsSerialized[rkv.Key] = new Dictionary<string, object>(rv, StringComparer.OrdinalIgnoreCase);
                    }
                }
                Dictionary<string, Dictionary<string, object>> memDialuxRooms;
                if (s_dialuxRoomPrefsByDb.TryGetValue(dbPtr, out memDialuxRooms) && memDialuxRooms != null)
                {
                    foreach (KeyValuePair<string, Dictionary<string, object>> mkv in memDialuxRooms)
                    {
                        if (mkv.Value != null && !string.IsNullOrWhiteSpace(mkv.Key))
                            dialuxRoomsSerialized[mkv.Key] = new Dictionary<string, object>(mkv.Value, StringComparer.OrdinalIgnoreCase);
                    }
                }

                Dictionary<string, object> boqManSerialized = existingDiskBoqManConfig;
                BoqManpowerProjectConfig memBoqMan;
                if (s_boqManpowerConfigByDb.TryGetValue(dbPtr, out memBoqMan) && memBoqMan != null)
                {
                    boqManSerialized = BoqManpowerConfigToDict(memBoqMan);
                }

                string dwgDir = !string.IsNullOrEmpty(docPath) ? (Path.GetDirectoryName(docPath) ?? "") : "";
                string utcNow = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                Dictionary<string, object> payload = new Dictionary<string, object>
                {
                    { "schema_version", 1 },
                    { "drawing_path", docPath },
                    { "drawing_name", !string.IsNullOrEmpty(docPath) ? Path.GetFileName(docPath) : "" },
                    { "project_dir", dwgDir },
                    { "updated_utc", utcNow },
                    { "legend_catalog", legSerialized },
                    { "circuits", circSerialized },
                    { "dialux_rooms", dialuxRoomsSerialized }
                };
                if (boqManSerialized != null)
                {
                    payload["boq_manpower_config"] = boqManSerialized;
                }

                JavaScriptSerializer ser = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
                string json = ser.Serialize(payload);

                if (!string.IsNullOrEmpty(primaryPath))
                {
                    string dir = Path.GetDirectoryName(primaryPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(primaryPath, json, Encoding.UTF8);
                }
                if (!string.IsNullOrEmpty(mirrorPath))
                {
                    try { File.WriteAllText(mirrorPath, json, Encoding.UTF8); } catch (System.Exception __swallowed6) { CadDiagnosticLog.Warn("CadProjectLegendDb:L455", __swallowed6); }
                }

                string mtimeTarget = (!string.IsNullOrEmpty(primaryPath) && File.Exists(primaryPath))
                    ? primaryPath
                    : ((!string.IsNullOrEmpty(mirrorPath) && File.Exists(mirrorPath)) ? mirrorPath : null);
                if (!string.IsNullOrEmpty(mtimeTarget))
                {
                    try { s_legendLoadedMtimeByDb[dbPtr] = File.GetLastWriteTimeUtc(mtimeTarget); } catch (System.Exception __swallowed7) { CadDiagnosticLog.Warn("CadProjectLegendDb:L463", __swallowed7); }
                }

                if (!string.IsNullOrEmpty(indexPath) && !string.IsNullOrEmpty(primaryPath))
                {
                    try
                    {
                        string idxDir = Path.GetDirectoryName(indexPath);
                        if (!string.IsNullOrEmpty(idxDir)) Directory.CreateDirectory(idxDir);
                        Dictionary<string, object> idxRoot = null;
                        if (File.Exists(indexPath))
                        {
                            try { idxRoot = ser.DeserializeObject(File.ReadAllText(indexPath, Encoding.UTF8)) as Dictionary<string, object>; }
                            catch (System.Exception __swallowed8) { CadDiagnosticLog.Warn("CadProjectLegendDb:L476", __swallowed8); }
                        }
                        if (idxRoot == null) idxRoot = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        string idxKey = !string.IsNullOrEmpty(dwgDir) ? dwgDir : docPath;
                        idxRoot[idxKey] = new Dictionary<string, object>
                        {
                            { "project_db_path", primaryPath },
                            { "portable_db_path", mirrorPath ?? "" },
                            { "last_drawing", docPath },
                            { "legend_count", legSerialized.Count },
                            { "circuits_count", circSerialized.Count },
                            { "updated_utc", utcNow }
                        };
                        File.WriteAllText(indexPath, ser.Serialize(idxRoot), Encoding.UTF8);
                    }
                    catch (System.Exception __swallowed9) { CadDiagnosticLog.Warn("CadProjectLegendDb:L491", __swallowed9); }
                }
            }
            catch (System.Exception __swallowed10) { CadDiagnosticLog.Warn("CadProjectLegendDb:L494", __swallowed10); }
        }

        private static bool TryGetProjectLegendSpec(Document doc, string blockName, out ProjectLegendSpecItem spec)
        {
            spec = null;
            if (doc == null || doc.Database == null || string.IsNullOrWhiteSpace(blockName)) return false;
            Database db = doc.Database;
            IntPtr dbPtr = db.UnmanagedObject;
            if (dbPtr == IntPtr.Zero) return false;
            string key = blockName.Trim();

            lock (s_lastCoordLock)
            {
                EnsureProjectLegendDbLoadedLocked(doc, db);
                Dictionary<string, ProjectLegendSpecItem> cat;
                if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat) || cat == null) return false;
                ProjectLegendSpecItem hit;
                if (cat.TryGetValue(key, out hit) && hit != null)
                {
                    spec = CloneLegendSpec(hit);
                    return true;
                }
                string norm = Regex.Replace(key.ToUpperInvariant(), @"[\s_\-]+", "");
                foreach (KeyValuePair<string, ProjectLegendSpecItem> kv in cat)
                {
                    if (kv.Value == null) continue;
                    string kNorm = Regex.Replace(kv.Key.ToUpperInvariant(), @"[\s_\-]+", "");
                    if (kNorm == norm)
                    {
                        spec = CloneLegendSpec(kv.Value);
                        return true;
                    }
                }
                return false;
            }
        }

        private static void ComputeCircuitLoadFromProjectDb(
            Document doc,
            Dictionary<string, int> countsByBlock,
            double? explicitFixtureWatt,
            double? explicitFixtureVa,
            double fallbackFixtureVa,
            double powerFactor,
            out double totalKw,
            out double totalKva,
            out bool loadAssumed,
            out string loadSource,
            out Dictionary<string, object> rowLoadByBlock,
            out List<string> missingCatalogBlocks,
            out Dictionary<string, object> specBreakdown)
        {
            ComputeCircuitLoadFromProjectDb(
                doc, countsByBlock, explicitFixtureWatt, explicitFixtureVa, fallbackFixtureVa, powerFactor, false,
                out totalKw, out totalKva, out loadAssumed, out loadSource,
                out rowLoadByBlock, out missingCatalogBlocks, out specBreakdown);
        }

        private static void ComputeCircuitLoadFromProjectDb(
            Document doc,
            Dictionary<string, int> countsByBlock,
            double? explicitFixtureWatt,
            double? explicitFixtureVa,
            double fallbackFixtureVa,
            double powerFactor,
            bool strictNoAssume,
            out double totalKw,
            out double totalKva,
            out bool loadAssumed,
            out string loadSource,
            out Dictionary<string, object> rowLoadByBlock,
            out List<string> missingCatalogBlocks,
            out Dictionary<string, object> specBreakdown)
        {
            totalKw = 0.0;
            totalKva = 0.0;
            loadAssumed = false;
            loadSource = strictNoAssume ? "pending_user_specs" : "default_40va_assumed";
            rowLoadByBlock = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            missingCatalogBlocks = new List<string>();
            specBreakdown = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

            double pf = Math.Max(0.4, Math.Min(1.0, powerFactor));
            double safeFallbackVa = Math.Max(1.0, fallbackFixtureVa);
            if (countsByBlock == null || countsByBlock.Count == 0) return;

            if (doc != null && countsByBlock.Count > 0)
            {
                List<string> neededKeys = new List<string>();
                foreach (KeyValuePair<string, int> kv in countsByBlock)
                {
                    if (kv.Value > 0 && !kv.Key.StartsWith("__", StringComparison.Ordinal))
                        neededKeys.Add(kv.Key);
                }
                if (neededKeys.Count > 0)
                    EnsureAutoDrawingLegendExtracted(doc, neededKeys);
            }

            if (explicitFixtureWatt.HasValue && explicitFixtureWatt.Value > 0)
            {
                loadSource = "explicit_watt";
                foreach (KeyValuePair<string, int> kv in countsByBlock)
                {
                    if (kv.Value <= 0 || kv.Key.StartsWith("__", StringComparison.Ordinal)) continue;
                    ProjectLegendSpecItem specExp = null;
                    if (doc != null) TryGetProjectLegendSpec(doc, kv.Key, out specExp);
                    bool isPanelCat = IsPanelDistributionBlockName(kv.Key) || (specExp != null && string.Equals(specExp.Category, "panel", StringComparison.OrdinalIgnoreCase));
                    bool isAccCat = IsNonLoadAccessoryBlockName(kv.Key) || (specExp != null && string.Equals(specExp.Category, "accessory", StringComparison.OrdinalIgnoreCase));
                    if (isPanelCat || isAccCat)
                    {
                        rowLoadByBlock[kv.Key] = "0 W (" + (isPanelCat ? "لوحة/توزيع" : "ملحق غير مستهلك") + ")";
                        specBreakdown[kv.Key] = new Dictionary<string, object>
                        {
                            { "qty", kv.Value },
                            { "unit_watt", 0.0 },
                            { "total_watt", 0.0 },
                            { "category", isPanelCat ? "panel" : "accessory" },
                            { "source", "excluded_non_load" }
                        };
                        continue;
                    }
                    double unitW = (specExp != null && specExp.Watt.HasValue && specExp.Watt.Value > 0)
                        ? specExp.Watt.Value
                        : explicitFixtureWatt.Value;
                    double w = kv.Value * unitW;
                    double kw = w / 1000.0;
                    double blkPf = (specExp != null && specExp.PowerFactor.HasValue && specExp.PowerFactor.Value >= 0.4 && specExp.PowerFactor.Value <= 1.0)
                        ? specExp.PowerFactor.Value
                        : pf;
                    double kva = kw / blkPf;
                    totalKw += kw;
                    totalKva += kva;
                    rowLoadByBlock[kv.Key] = Math.Round(w, 0).ToString(CultureInfo.InvariantCulture) + " W (" +
                        kv.Value.ToString(CultureInfo.InvariantCulture) + "x" +
                        Math.Round(unitW, 1).ToString("0.#", CultureInfo.InvariantCulture) + "W)";
                    specBreakdown[kv.Key] = new Dictionary<string, object>
                    {
                        { "qty", kv.Value },
                        { "unit_watt", Math.Round(unitW, 2) },
                        { "total_watt", Math.Round(w, 2) },
                        { "source", (specExp != null && specExp.Watt.HasValue && specExp.Watt.Value > 0) ? specExp.Source : "explicit_watt" }
                    };
                }
                return;
            }

            if (explicitFixtureVa.HasValue && explicitFixtureVa.Value > 0)
            {
                loadSource = "explicit_va";
                foreach (KeyValuePair<string, int> kv in countsByBlock)
                {
                    if (kv.Value <= 0 || kv.Key.StartsWith("__", StringComparison.Ordinal)) continue;
                    ProjectLegendSpecItem specExp = null;
                    if (doc != null) TryGetProjectLegendSpec(doc, kv.Key, out specExp);
                    bool isPanelCat = IsPanelDistributionBlockName(kv.Key) || (specExp != null && string.Equals(specExp.Category, "panel", StringComparison.OrdinalIgnoreCase));
                    bool isAccCat = IsNonLoadAccessoryBlockName(kv.Key) || (specExp != null && string.Equals(specExp.Category, "accessory", StringComparison.OrdinalIgnoreCase));
                    if (isPanelCat || isAccCat)
                    {
                        rowLoadByBlock[kv.Key] = "0 W (" + (isPanelCat ? "لوحة/توزيع" : "ملحق غير مستهلك") + ")";
                        specBreakdown[kv.Key] = new Dictionary<string, object>
                        {
                            { "qty", kv.Value },
                            { "unit_watt", 0.0 },
                            { "total_watt", 0.0 },
                            { "category", isPanelCat ? "panel" : "accessory" },
                            { "source", "excluded_non_load" }
                        };
                        continue;
                    }
                    if (specExp != null && specExp.Watt.HasValue && specExp.Watt.Value > 0)
                    {
                        double w = kv.Value * specExp.Watt.Value;
                        double kw = w / 1000.0;
                        double blkPf = (specExp.PowerFactor.HasValue && specExp.PowerFactor.Value >= 0.4 && specExp.PowerFactor.Value <= 1.0)
                            ? specExp.PowerFactor.Value
                            : pf;
                        double kva = kw / blkPf;
                        totalKw += kw;
                        totalKva += kva;
                        rowLoadByBlock[kv.Key] = Math.Round(w, 0).ToString(CultureInfo.InvariantCulture) + " W (" +
                            kv.Value.ToString(CultureInfo.InvariantCulture) + "x" +
                            Math.Round(specExp.Watt.Value, 1).ToString("0.#", CultureInfo.InvariantCulture) + "W)";
                        specBreakdown[kv.Key] = new Dictionary<string, object>
                        {
                            { "qty", kv.Value },
                            { "unit_watt", Math.Round(specExp.Watt.Value, 2) },
                            { "total_watt", Math.Round(w, 2) },
                            { "source", specExp.Source }
                        };
                        continue;
                    }
                    double va = kv.Value * explicitFixtureVa.Value;
                    double kva2 = va / 1000.0;
                    double kw2 = kva2 * pf;
                    totalKva += kva2;
                    totalKw += kw2;
                    rowLoadByBlock[kv.Key] = Math.Round(va, 0).ToString(CultureInfo.InvariantCulture) + " VA (" +
                        kv.Value.ToString(CultureInfo.InvariantCulture) + "x" +
                        Math.Round(explicitFixtureVa.Value, 1).ToString("0.#", CultureInfo.InvariantCulture) + "VA)";
                    specBreakdown[kv.Key] = new Dictionary<string, object>
                    {
                        { "qty", kv.Value },
                        { "unit_va", Math.Round(explicitFixtureVa.Value, 2) },
                        { "total_va", Math.Round(va, 2) },
                        { "source", "explicit_va" }
                    };
                }
                return;
            }

            bool matchedAny = false;
            foreach (KeyValuePair<string, int> kv in countsByBlock)
            {
                if (kv.Value <= 0 || kv.Key.StartsWith("__", StringComparison.Ordinal)) continue;
                if (IsPanelDistributionBlockName(kv.Key) || IsNonLoadAccessoryBlockName(kv.Key))
                {
                    bool isP = IsPanelDistributionBlockName(kv.Key);
                    matchedAny = true;
                    rowLoadByBlock[kv.Key] = "0 W (" + (isP ? "لوحة/توزيع" : "ملحق غير مستهلك") + ")";
                    specBreakdown[kv.Key] = new Dictionary<string, object>
                    {
                        { "qty", kv.Value },
                        { "unit_watt", 0.0 },
                        { "total_watt", 0.0 },
                        { "category", isP ? "panel" : "accessory" },
                        { "source", "excluded_non_load" }
                    };
                    continue;
                }
                ProjectLegendSpecItem spec;
                if (TryGetProjectLegendSpec(doc, kv.Key, out spec) && spec != null)
                {
                    if (spec.Watt.HasValue && spec.Watt.Value > 0)
                    {
                        matchedAny = true;
                        double w = kv.Value * spec.Watt.Value;
                        double kw = w / 1000.0;
                        double blkPf = (spec.PowerFactor.HasValue && spec.PowerFactor.Value >= 0.4 && spec.PowerFactor.Value <= 1.0)
                            ? spec.PowerFactor.Value
                            : pf;
                        double kva = kw / blkPf;
                        totalKw += kw;
                        totalKva += kva;
                        rowLoadByBlock[kv.Key] = Math.Round(w, 0).ToString(CultureInfo.InvariantCulture) + " W (" +
                            kv.Value.ToString(CultureInfo.InvariantCulture) + "x" +
                            Math.Round(spec.Watt.Value, 1).ToString("0.#", CultureInfo.InvariantCulture) + "W)";
                        specBreakdown[kv.Key] = new Dictionary<string, object>
                        {
                            { "qty", kv.Value },
                            { "unit_watt", Math.Round(spec.Watt.Value, 2) },
                            { "total_watt", Math.Round(w, 2) },
                            { "source", spec.Source },
                            { "inherited_from", spec.InheritedFrom ?? "" },
                            { "description", spec.Description ?? "" }
                        };
                        continue;
                    }
                    if (spec.Va.HasValue && spec.Va.Value > 0)
                    {
                        matchedAny = true;
                        double va = kv.Value * spec.Va.Value;
                        double kva = va / 1000.0;
                        double blkPf = (spec.PowerFactor.HasValue && spec.PowerFactor.Value >= 0.4 && spec.PowerFactor.Value <= 1.0)
                            ? spec.PowerFactor.Value
                            : pf;
                        double kw = kva * blkPf;
                        totalKva += kva;
                        totalKw += kw;
                        rowLoadByBlock[kv.Key] = Math.Round(va, 0).ToString(CultureInfo.InvariantCulture) + " VA (" +
                            kv.Value.ToString(CultureInfo.InvariantCulture) + "x" +
                            Math.Round(spec.Va.Value, 1).ToString("0.#", CultureInfo.InvariantCulture) + "VA)";
                        specBreakdown[kv.Key] = new Dictionary<string, object>
                        {
                            { "qty", kv.Value },
                            { "unit_va", Math.Round(spec.Va.Value, 2) },
                            { "total_va", Math.Round(va, 2) },
                            { "source", spec.Source },
                            { "inherited_from", spec.InheritedFrom ?? "" },
                            { "description", spec.Description ?? "" }
                        };
                        continue;
                    }
                    if (string.Equals(spec.Category, "panel", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(spec.Category, "accessory", StringComparison.OrdinalIgnoreCase))
                    {
                        matchedAny = true;
                        rowLoadByBlock[kv.Key] = "0 W (" + (string.Equals(spec.Category, "panel", StringComparison.OrdinalIgnoreCase) ? "لوحة/توزيع" : "ملحق غير مستهلك") + ")";
                        specBreakdown[kv.Key] = new Dictionary<string, object>
                        {
                            { "qty", kv.Value },
                            { "unit_watt", 0.0 },
                            { "total_watt", 0.0 },
                            { "category", spec.Category },
                            { "source", spec.Source },
                            { "description", spec.Description ?? "" }
                        };
                        continue;
                    }
                }

                if (!missingCatalogBlocks.Contains(kv.Key)) missingCatalogBlocks.Add(kv.Key);
                if (strictNoAssume)
                {
                    rowLoadByBlock[kv.Key] = "غير مسجل بالليجند (" + kv.Value.ToString(CultureInfo.InvariantCulture) + "x ? W)";
                    specBreakdown[kv.Key] = new Dictionary<string, object>
                    {
                        { "qty", kv.Value },
                        { "unit_va", 0.0 },
                        { "total_va", 0.0 },
                        { "missing_from_legend", true },
                        { "source", "pending_user_specs" }
                    };
                }
                else
                {
                    loadAssumed = true;
                    double fbVa = kv.Value * safeFallbackVa;
                    double fbKva = fbVa / 1000.0;
                    double fbKw = fbKva * pf;
                    totalKva += fbKva;
                    totalKw += fbKw;
                    rowLoadByBlock[kv.Key] = "~" + Math.Round(fbVa, 0).ToString(CultureInfo.InvariantCulture) + " VA (افتراضي)";
                    specBreakdown[kv.Key] = new Dictionary<string, object>
                    {
                        { "qty", kv.Value },
                        { "unit_va", Math.Round(safeFallbackVa, 2) },
                        { "total_va", Math.Round(fbVa, 2) },
                        { "source", "default_40va_assumed" }
                    };
                }
            }

            if (missingCatalogBlocks.Count == 0 && matchedAny)
                loadSource = "project_legend_db";
            else if (strictNoAssume && matchedAny)
                loadSource = "partial_pending_user_specs";
            else if (strictNoAssume)
                loadSource = "pending_user_specs";
            else if (matchedAny)
                loadSource = "partial_legend_db";
            else
                loadSource = "default_40va_assumed";
        }

        // ==================== Deterministic Legend Text Parser ====================

        private static bool IsAsAboveReferenceText(string desc)
        {
            if (string.IsNullOrWhiteSpace(desc)) return false;
            return Regex.IsMatch(desc, @"\b(AS\s+ABOVE|SAME\s+AS\s+ABOVE|DITTO)\b|مثله|نفس\s+السابق|كما\s+سبق|بالأعلى",
                RegexOptions.IgnoreCase);
        }

        private static bool IsCircuitTagOrFloorNoteNoise(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            string t = Regex.Replace(text.Trim(), @"\s+", " ");
            string u = t.ToUpperInvariant();
            if (u.Contains("UP TO NEXT FLOOR") || u.Contains("DOWN TO NEXT FLOOR") ||
                u.Contains("CORRIDORS AND PUBLIC AREAS LIGHTING CIRCUITS") ||
                u.Contains("CONTROLLED FROM PUSHBUTTONS LOCATED AT PANEL"))
                return true;
            if (Regex.IsMatch(t, @"^(?:[A-Z]{1,5}[-_][A-Z0-9.]+(?:/\d{1,3})?)(?:\s+[A-Z]{1,5}[-_][A-Z0-9.]+(?:/\d{1,3})?)*$", RegexOptions.IgnoreCase))
                return true;
            return false;
        }

        private static bool HasEngineeringSpecSignal(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string u = text.ToUpperInvariant();
            if (IsAsAboveReferenceText(u)) return true;
            return Regex.IsMatch(u,
                @"\b(WATTS?|KVA|KW|LED|FIXTURE|LIGHTING|DOWNLIGHT|BOLLARD|FLOOD|SPOT|RECESSED|SURFACE|SUSPENDED|PENDANT|HIGHBAY|WALL|WEATHER\s*PROOF|LUMINAIRE|LUMENS?|BEAM|CRI|SWITCH|SOCKET|OUTLET|RECEPTACLE|STREET|COLUMN|COLUMON|EMERGENCY|BACKUP|BATTERY|POLYCARBONATE|POLYSTYRENE)\b" +
                @"|\b\d+(?:[.,]\d+)?\s*(?:W|VA|LM|KLM|LUMENS?|K|V)\b|\bIP\s*\d{2}\b|\bIK\s*\d{2}\b" +
                @"|كشاف|لمبة|إنارة|انارة|وات|واط|لومن|طوارئ|بريزة|مفتاح");
        }

        private static bool IsLegendCodeTagToken(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            if (t.Length > 7 || t.IndexOf(' ') >= 0) return false;
            return Regex.IsMatch(t, @"^[A-Za-z][A-Za-z0-9,.\-/]{0,6}$");
        }

        private static string InferCategoryFromLegendText(string blockName, string desc)
        {
            string combined = ((blockName ?? "") + " " + (desc ?? "")).ToUpperInvariant();
            if (combined.Contains("SOCKET") || combined.Contains("OUTLET") || combined.Contains("RECEPTACLE") ||
                combined.Contains("DUPLEX") || combined.Contains("بريزة") || combined.Contains("برايز") ||
                combined.Contains("أفياش") || combined.Contains("فيش"))
                return "socket";
            if (combined.Contains("MOTOR") || combined.Contains("CHILLER") || combined.Contains("AHU") ||
                combined.Contains("FCU") || combined.Contains("FAN") || combined.Contains("PUMP") ||
                combined.Contains("HVAC") || combined.Contains("مضخة") || combined.Contains("مروحة") ||
                combined.Contains("تكييف") || combined.Contains("شيلر"))
                return "hvac";
            if (combined.Contains("PANEL") || combined.Contains("SWITCHBOARD") || combined.Contains("SMDB") ||
                combined.Contains("MDB") || combined.Contains("EMDB") || combined.Contains("DISTRIBUTION PANEL") ||
                combined.Contains("DB LIGHTING") || combined.Contains("DB-") || combined.Contains("لوحة"))
                return "panel";
            bool hasWattHint = Regex.IsMatch(combined, @"\b\d+(?:\.\d+)?\s*(?:WATTS?|W|KW|VA|KVA)\b");
            if (!hasWattHint &&
                (combined.Contains("MANHOLE") || combined.Contains("HANDHOLE") ||
                 combined.Contains("METAL POST") || combined.Contains("LIGHTING POLE") ||
                 combined.Contains("ELECTRICAL BOX") || combined.Contains("TRANSFORMER BOX") ||
                 combined.Contains("LED TRANSFORMER") || combined.Contains("LED DRIVER") ||
                 combined.Contains("JUNCTION BOX") || combined.Contains("PULL BOX") ||
                 combined.Contains("CABLE PHASE") || combined.Contains("VOLTAGE DROP") ||
                 combined.Contains("غرفة تفتيش") || combined.Contains("علبة")))
                return "accessory";
            return "lighting";
        }

        private static readonly Regex s_rxCompoundLumens = new Regex(
            @"(\d+)\s*[xX×\*]\s*(\d{1,3}(?:,\d{3})+|\d+(?:\.\d+)?)\s*(?!\s*/\s*(?:W|وات|واط))(?:LM(?=\b|[\s,;.)]|$)|LUMENS?(?=\b|[\s,;.)]|$)|لو?من(?!\s*/))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxKiloLumens = new Regex(
            @"(?:^|[\s,;(/:])(\d+(?:\.\d+)?)\s*KLM(?=\b|[\s,;.)]|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxSingleLumens = new Regex(
            @"(?:^|[\s,;(/:])(\d{1,3}(?:,\d{3})+|\d+(?:\.\d+)?)\s*(?:LM(?!\s*/)(?=\b|[\s,;.)]|$)|LUMENS?(?!\s*/)(?=\b|[\s,;.)]|$)|لو?من(?!\s*/))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxEfficacy = new Regex(
            @"(\d+(?:\.\d+)?)\s*(?:LM\s*/\s*W|لومن\s*/\s*وات)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxDimRect = new Regex(
            @"(?:^|[\s,;(/:-])(\d+(?:\.\d+)?)\s*[xX×\*]\s*(\d+(?:\.\d+)?)\s*(MM|CM|M|مم|سم|م)?(?=$|[\s,;./)])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxDimDia = new Regex(
            @"(?:Ø|DIA\.?|DIAMETER|D\s*=|قطر)\s*(\d+(?:\.\d+)?)\s*(MM|CM|M|مم|سم|م)?(?=$|[\s,;./)])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxCct = new Regex(
            @"(?:^|[\s,;(/:-])([2-8]\d{3})\s*K(?=\b|[\s,;./)]|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxCri = new Regex(
            @"(?:CRI|RA)\s*(?:>=|>|:|=)?\s*(\d{2,3})\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxIp = new Regex(
            @"\b(IP\s*\d{2})\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_rxBeam = new Regex(
            @"(?:BEAM(?:\s*ANGLE)?\s*[:=]?\s*(\d{2,3})\s*(?:°|DEG)?|(\d{2,3})\s*(?:°|DEG\b))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static double ConvertLegendLinearUnitToMeters(double rawA, double rawB, string unitToken, out double lenM, out double widM)
        {
            string u = (unitToken ?? "").Trim().ToLowerInvariant();
            double scale = 1.0;
            if (u == "mm" || u == "مم") scale = 0.001;
            else if (u == "cm" || u == "سم") scale = 0.01;
            else if (u == "m" || u == "م") scale = 1.0;
            else
            {
                double maxR = Math.Max(rawA, rawB);
                double minR = Math.Min(rawA, rawB);
                if (maxR >= 100.0) scale = 0.001;
                else if (minR >= 8.0 && maxR <= 250.0) scale = 0.01;
                else scale = 1.0;
            }
            double aM = rawA * scale;
            double bM = rawB * scale;
            lenM = Math.Max(aM, bM);
            widM = Math.Min(aM, bM);
            return scale;
        }

        internal static ProjectLegendSpecItem ParseSpecFromLegendDescription(string blockName, string description, string source)
        {
            string desc = (description ?? "").Trim();
            ProjectLegendSpecItem item = new ProjectLegendSpecItem
            {
                BlockName = (blockName ?? "").Trim(),
                Description = desc,
                Source = string.IsNullOrEmpty(source) ? "drawing_legend" : source,
                UpdatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            };

            item.IsEmergency = Regex.IsMatch(desc, @"\b(EMERGENCY|BACKUP|BATTERY|EXIT)\b|طوارئ|إخلاء|اخلاء", RegexOptions.IgnoreCase) ||
                (!string.IsNullOrEmpty(blockName) && Regex.IsMatch(blockName, @"([0-9]E$|^APPE$|E$)", RegexOptions.IgnoreCase) &&
                 desc.Length > 0 && desc.ToUpperInvariant().Contains("EMERGENCY"));

            // 1. Compound Wattage e.g. 2x18W, 4 x 18 WATT
            Match mComp = Regex.Match(desc, @"(\d+)\s*[xX×\*]\s*(\d+(?:\.\d+)?)\s*(?:WATTS?|W(?=\b|[\s,;./)]|$)|واط|وات)", RegexOptions.IgnoreCase);
            if (mComp.Success)
            {
                double cnt, unitW;
                if (double.TryParse(mComp.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out cnt) &&
                    double.TryParse(mComp.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out unitW) &&
                    cnt > 0 && unitW > 0)
                {
                    item.Watt = Math.Round(cnt * unitW, 2);
                }
            }

            // 1b. Wattage range e.g. "9-12 W LED", "3-6W", "10 to 15W"
            if (!item.Watt.HasValue)
            {
                Match mRange = Regex.Match(
                    desc,
                    @"(?:^|[\s,;(/:])(\d+(?:\.\d+)?)\s*(?:[-–~]|TO)\s*(\d+(?:\.\d+)?)\s*(?:WATTS?|W(?=\b|[\s,;./)]|$)|واط|وات)",
                    RegexOptions.IgnoreCase);
                if (mRange.Success)
                {
                    double rA, rB;
                    if (double.TryParse(mRange.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out rA) &&
                        double.TryParse(mRange.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out rB))
                    {
                        double lowW = Math.Min(rA, rB);
                        double highW = Math.Max(rA, rB);
                        if (highW > 0.0 && highW <= 50000.0)
                        {
                            double chosenW = highW;
                            if (!string.IsNullOrEmpty(item.BlockName))
                            {
                                Match mBlkInRange = Regex.Match(
                                    item.BlockName,
                                    @"(?:^|[A-Za-z_\-\s])(\d+(?:\.\d+)?)\s*W(?=$|[^A-Za-z])",
                                    RegexOptions.IgnoreCase);
                                double bwVal;
                                if (mBlkInRange.Success &&
                                    double.TryParse(mBlkInRange.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out bwVal) &&
                                    bwVal >= lowW - 1e-3 && bwVal <= highW + 1e-3)
                                {
                                    chosenW = bwVal;
                                }
                            }
                            item.Watt = Math.Round(chosenW, 2);
                        }
                    }
                }
            }

            // 2. kW
            if (!item.Watt.HasValue)
            {
                Match mKw = Regex.Match(desc, @"(\d+(?:\.\d+)?)\s*(?:KW(?=\b|[\s,;./)]|$)|كيلو\s*وات|كيلوواط)", RegexOptions.IgnoreCase);
                if (mKw.Success)
                {
                    double kwVal;
                    if (double.TryParse(mKw.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out kwVal) && kwVal > 0)
                        item.Watt = Math.Round(kwVal * 1000.0, 2);
                }
            }

            // 3. Single Wattage e.g. "45 WATT", "22W", "LED-12W", "36 وات"
            if (!item.Watt.HasValue)
            {
                Match mWatt = Regex.Match(desc, @"(?:^|[\s,;(/:]|(?<!\d)-)(\d+(?:\.\d+)?)\s*(?:WATTS?|W(?=\b|[\s,;./)]|$)|واط|وات)", RegexOptions.IgnoreCase);
                if (mWatt.Success)
                {
                    double wVal;
                    if (double.TryParse(mWatt.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out wVal) && wVal > 0)
                        item.Watt = Math.Round(wVal, 2);
                }
            }

            // 4. kVA / VA
            Match mKva = Regex.Match(desc, @"(?:^|[\s,;(/:])(\d+(?:\.\d+)?)\s*KVA(?=\b|[\s,;./)]|$)", RegexOptions.IgnoreCase);
            if (mKva.Success)
            {
                double kvaVal;
                if (double.TryParse(mKva.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out kvaVal) && kvaVal > 0)
                    item.Va = Math.Round(kvaVal * 1000.0, 2);
            }
            else
            {
                Match mVa = Regex.Match(desc, @"(?:^|[\s,;(/:])(\d+(?:\.\d+)?)\s*VA(?=\b|[\s,;./)]|$)", RegexOptions.IgnoreCase);
                if (mVa.Success)
                {
                    double vaVal;
                    if (double.TryParse(mVa.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out vaVal) && vaVal > 0)
                        item.Va = Math.Round(vaVal, 2);
                }
            }

            // 5. Voltage e.g. 220V / 230V / 380V / 220-240V
            Match mVRange = Regex.Match(desc, @"(?:^|[\s,;(/:])(220|230)\s*[-–~]\s*(240)\s*V(?=\b|[\s,;./)]|$)", RegexOptions.IgnoreCase);
            if (mVRange.Success)
            {
                item.VoltageV = 230.0;
            }
            else
            {
                Match mV = Regex.Match(desc, @"(?:^|[\s,;(/:])(220|230|240|380|400|415)\s*V(?=\b|[\s,;./)]|$)", RegexOptions.IgnoreCase);
                if (mV.Success)
                {
                    double vVal;
                    if (double.TryParse(mV.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out vVal))
                        item.VoltageV = vVal;
                }
            }

            // 6. Fallback: explicit numeric wattage embedded in fixture block name (e.g. upligh9w -> 9W, LED_18W -> 18W)
            if (!item.Watt.HasValue && !item.Va.HasValue && !string.IsNullOrEmpty(item.BlockName))
            {
                Match mBlkW = Regex.Match(item.BlockName, @"(?:^|[A-Za-z_\-])(\d+(?:\.\d+)?)\s*W(?=$|[^A-Za-z])", RegexOptions.IgnoreCase);
                if (mBlkW.Success)
                {
                    double bwVal;
                    if (double.TryParse(mBlkW.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out bwVal) &&
                        bwVal > 0.0 && bwVal <= 5000.0)
                    {
                        item.Watt = Math.Round(bwVal, 2);
                    }
                }
            }

            // 7. Luminous Flux (lm / klm / compound) & Luminous Efficacy (lm/W)
            string combinedText = (desc + " " + (item.BlockName ?? "")).Trim();
            Match mCompLm = s_rxCompoundLumens.Match(desc);
            if (mCompLm.Success)
            {
                double cnt, unitLm;
                if (double.TryParse(mCompLm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out cnt) &&
                    double.TryParse(mCompLm.Groups[2].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out unitLm) &&
                    cnt >= 1.0 && unitLm >= 50.0 && (cnt * unitLm) <= 250000.0)
                {
                    item.Lumens = Math.Round(cnt * unitLm, 0);
                }
            }
            if (!item.Lumens.HasValue)
            {
                Match mKlm = s_rxKiloLumens.Match(desc);
                double klmVal;
                if (mKlm.Success && double.TryParse(mKlm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out klmVal) &&
                    klmVal >= 0.05 && klmVal <= 250.0)
                {
                    item.Lumens = Math.Round(klmVal * 1000.0, 0);
                }
            }
            if (!item.Lumens.HasValue)
            {
                Match mLm = s_rxSingleLumens.Match(desc);
                double lmVal;
                if (mLm.Success && double.TryParse(mLm.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out lmVal) &&
                    lmVal >= 50.0 && lmVal <= 250000.0)
                {
                    item.Lumens = Math.Round(lmVal, 0);
                }
            }

            Match mEff = s_rxEfficacy.Match(desc);
            if (mEff.Success)
            {
                double effVal;
                if (double.TryParse(mEff.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out effVal) &&
                    effVal >= 30.0 && effVal <= 250.0)
                {
                    item.EfficacyLmW = Math.Round(effVal, 1);
                }
            }
            if (!item.Lumens.HasValue && item.Watt.HasValue && item.Watt.Value > 0.5 && item.EfficacyLmW.HasValue)
                item.Lumens = Math.Round(item.Watt.Value * item.EfficacyLmW.Value, 0);
            else if (item.Lumens.HasValue && item.Watt.HasValue && item.Watt.Value > 0.5 && !item.EfficacyLmW.HasValue)
                item.EfficacyLmW = Math.Round(item.Lumens.Value / item.Watt.Value, 1);

            // 8. Physical Dimensions (Rect WxL or Round Diameter)
            MatchCollection rectMatches = s_rxDimRect.Matches(combinedText);
            for (int mi = 0; mi < rectMatches.Count; mi++)
            {
                Match mr = rectMatches[mi];
                string tailAfter = combinedText.Substring(mr.Index + mr.Length);
                if (Regex.IsMatch(tailAfter, @"^\s*(?:WATTS?|W(?=\b|[\s,;./)]|$)|KW|VA|KVA|LM|LUMENS?|KLM|وات|واط|لومن)", RegexOptions.IgnoreCase))
                    continue;
                double dA, dB;
                if (!double.TryParse(mr.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dA) ||
                    !double.TryParse(mr.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dB))
                    continue;
                string uTok = mr.Groups[3].Value;
                if (string.IsNullOrWhiteSpace(uTok))
                {
                    // Without explicit unit (mm/cm/m), avoid misreading integer lamp counts unless >= 10 (cm/mm) or decimal meters
                    if (Math.Max(dA, dB) < 10.0 && mr.Groups[1].Value.IndexOf('.') < 0 && mr.Groups[2].Value.IndexOf('.') < 0)
                        continue;
                    if (Math.Max(dA, dB) < 2.5 && Math.Min(dA, dB) < 0.05) continue;
                }
                double lM, wM;
                ConvertLegendLinearUnitToMeters(dA, dB, uTok, out lM, out wM);
                if (wM >= 0.05 && wM <= 2.5 && lM >= 0.05 && lM <= 3.5)
                {
                    item.LengthM = Math.Round(lM, 3);
                    item.WidthM = Math.Round(wM, 3);
                    break;
                }
            }
            if (!item.WidthM.HasValue)
            {
                Match mDia = s_rxDimDia.Match(combinedText);
                double diaVal;
                if (mDia.Success && double.TryParse(mDia.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out diaVal))
                {
                    double lM, wM;
                    ConvertLegendLinearUnitToMeters(diaVal, diaVal, mDia.Groups[2].Value, out lM, out wM);
                    if (wM >= 0.05 && wM <= 1.8)
                    {
                        item.WidthM = Math.Round(wM, 3);
                        item.LengthM = Math.Round(wM, 3);
                    }
                }
            }

            // 9. CCT, CRI, IP, Beam Angle, Mounting Type
            Match mCct = s_rxCct.Match(combinedText);
            if (mCct.Success)
            {
                int cct;
                if (int.TryParse(mCct.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out cct) && cct >= 2000 && cct <= 8000)
                    item.CctKelvin = cct;
            }
            Match mCri = s_rxCri.Match(desc);
            if (mCri.Success)
            {
                int cri;
                if (int.TryParse(mCri.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out cri) && cri >= 50 && cri <= 100)
                    item.Cri = cri;
            }
            Match mIp = s_rxIp.Match(combinedText);
            if (mIp.Success)
                item.IpRating = Regex.Replace(mIp.Groups[1].Value.ToUpperInvariant(), @"\s+", "");

            Match mBeam = s_rxBeam.Match(combinedText);
            if (mBeam.Success)
            {
                string bStr = !string.IsNullOrEmpty(mBeam.Groups[1].Value) ? mBeam.Groups[1].Value : mBeam.Groups[2].Value;
                double bDeg;
                if (double.TryParse(bStr, NumberStyles.Float, CultureInfo.InvariantCulture, out bDeg) && bDeg >= 10.0 && bDeg <= 180.0)
                    item.BeamAngleDeg = Math.Round(bDeg, 1);
            }

            string descUp = combinedText.ToUpperInvariant();
            if (descUp.Contains("WEATHERPROOF") || descUp.Contains("WATERPROOF") || descUp.Contains("IP65") || descUp.Contains("ضد الماء"))
                item.MountingType = "Waterproof";
            else if (descUp.Contains("HIGHBAY") || descUp.Contains("HIGH BAY"))
                item.MountingType = "Highbay";
            else if (descUp.Contains("SUSPENDED") || descUp.Contains("PENDANT") || descUp.Contains("معلق"))
                item.MountingType = "Suspended";
            else if (descUp.Contains("SURFACE") || descUp.Contains("لطش") || descUp.Contains("بارز"))
                item.MountingType = "Surface";
            else if (descUp.Contains("WALL") || descUp.Contains("جداري") || descUp.Contains("أبليك"))
                item.MountingType = "Wall";
            else if (descUp.Contains("RECESSED") || descUp.Contains("غاطس") || descUp.Contains("ساقط"))
                item.MountingType = "Recessed";

            item.Category = InferCategoryFromLegendText(item.BlockName, desc);
            return item;
        }

        // ==================== Deterministic Drawing Legend Extractor ====================

        private sealed class LegendGridSegment
        {
            public double X1;
            public double Y1;
            public double X2;
            public double Y2;
            public bool IsHoriz;
            public double MinX { get { return Math.Min(X1, X2); } }
            public double MaxX { get { return Math.Max(X1, X2); } }
            public double MinY { get { return Math.Min(Y1, Y2); } }
            public double MaxY { get { return Math.Max(Y1, Y2); } }
            public double Length { get { return Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1)); } }
        }

        private sealed class LegendCandidateSymbol
        {
            public string BlockName;
            public double Cx;
            public double Cy;
            public double MinX;
            public double MinY;
            public double MaxX;
            public double MaxY;
            public double Span;
        }

        private sealed class LegendCandidateText
        {
            public string Text;
            public double Cx;
            public double Cy;
            public double MinX;
            public double MinY;
            public double MaxX;
            public double MaxY;
            public double Height;
        }

        private static string ExtractLegendEntityText(Entity ent)
        {
            if (ent == null || ent.IsErased) return "";
            if (ent is DBText) return (((DBText)ent).TextString ?? "").Trim();
            if (ent is MText)
            {
                MText mt = (MText)ent;
                string txt = !string.IsNullOrEmpty(mt.Text) ? mt.Text : (mt.Contents ?? "");
                txt = txt.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ");
                return Regex.Replace(txt, @"\s+", " ").Trim();
            }
            return "";
        }

        private static bool IsLegendContainerBlockName(string bn)
        {
            if (string.IsNullOrWhiteSpace(bn)) return false;
            string u = bn.Trim().ToUpperInvariant();
            return u.Contains("LEGEND") || u.Contains("SYMBOL") || u.Contains("KEY_PLAN") || u.Contains("KEYPLAN");
        }

        private static void CollectLegendGridSegmentsFromEntity(
            Entity ent,
            Matrix3d xform,
            List<LegendGridSegment> gridSegs)
        {
            if (ent == null || ent.IsErased || gridSegs == null) return;
            if (ent is Line)
            {
                Line ln = (Line)ent;
                Point3d p1 = ln.StartPoint.TransformBy(xform);
                Point3d p2 = ln.EndPoint.TransformBy(xform);
                double dx = Math.Abs(p2.X - p1.X);
                double dy = Math.Abs(p2.Y - p1.Y);
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len <= 1e-4) return;
                double angTol = Math.Max(1e-4, len * 0.03);
                if (dy <= angTol)
                    gridSegs.Add(new LegendGridSegment { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, IsHoriz = true });
                else if (dx <= angTol)
                    gridSegs.Add(new LegendGridSegment { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, IsHoriz = false });
            }
            else if (ent is Polyline)
            {
                Polyline pl = (Polyline)ent;
                int nv = pl.NumberOfVertices;
                if (nv < 2) return;
                int segCnt = pl.Closed ? nv : (nv - 1);
                for (int vi = 0; vi < segCnt; vi++)
                {
                    Point2d a2 = pl.GetPoint2dAt(vi);
                    Point2d b2 = pl.GetPoint2dAt((vi + 1) % nv);
                    Point3d p1 = new Point3d(a2.X, a2.Y, 0.0).TransformBy(xform);
                    Point3d p2 = new Point3d(b2.X, b2.Y, 0.0).TransformBy(xform);
                    double dx = Math.Abs(p2.X - p1.X);
                    double dy = Math.Abs(p2.Y - p1.Y);
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len <= 1e-4) continue;
                    double angTol = Math.Max(1e-4, len * 0.03);
                    if (dy <= angTol)
                        gridSegs.Add(new LegendGridSegment { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, IsHoriz = true });
                    else if (dx <= angTol)
                        gridSegs.Add(new LegendGridSegment { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, IsHoriz = false });
                }
            }
        }

        private sealed class LegendLooseIconEntity
        {
            public string Layer;
            public double Cx;
            public double Cy;
            public double Span;
            public bool IsRichShape;
        }

        private static bool IsGenericNonFixtureLayerName(string layer)
        {
            string l = (layer ?? "").Trim();
            if (string.IsNullOrEmpty(l)) return true;
            if (IsLegendOrHighlightLayer(l) || IsAiAnnotationLayer(l) || IsArchitecturalLayerName(l)) return true;
            string u = l.ToUpperInvariant();
            if (u == "0" || u == "DEFPOINTS" || u == "TABLE" || u == "TABLES" ||
                u == "TEXT" || u == "MTEXT" || u == "LEGEND" || u == "BORDER" ||
                u == "FRAME" || u == "TITLE" || u == "NOTES" || u == "DIM" || u == "DIMS")
                return true;
            return false;
        }

        private static void CollectBlockDefLayerSignatures(
            Transaction tr,
            BlockTable bt,
            BlockReference br,
            string blockName,
            Dictionary<string, HashSet<string>> blockLayerSigs,
            Dictionary<string, HashSet<string>> defLayerCache)
        {
            if (tr == null || br == null || string.IsNullOrEmpty(blockName) || blockLayerSigs == null) return;
            HashSet<string> sigs;
            if (!blockLayerSigs.TryGetValue(blockName, out sigs))
            {
                sigs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                blockLayerSigs[blockName] = sigs;
            }
            if (!IsGenericNonFixtureLayerName(br.Layer)) sigs.Add(br.Layer.Trim());

            HashSet<string> innerLyrs;
            if (!defLayerCache.TryGetValue(blockName, out innerLyrs))
            {
                innerLyrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    ObjectId defId = GetBlockDefinitionId(br);
                    if (defId.IsNull && bt != null && bt.Has(blockName)) defId = bt[blockName];
                    if (!defId.IsNull)
                    {
                        BlockTableRecord btr = tr.GetObject(defId, OpenMode.ForRead) as BlockTableRecord;
                        if (btr != null)
                        {
                            foreach (ObjectId eid in btr)
                            {
                                if (eid.IsErased) continue;
                                Entity ie = tr.GetObject(eid, OpenMode.ForRead) as Entity;
                                if (ie != null && !ie.IsErased && !IsGenericNonFixtureLayerName(ie.Layer))
                                    innerLyrs.Add(ie.Layer.Trim());
                            }
                        }
                    }
                }
                catch (System.Exception __swallowed11) { CadDiagnosticLog.Warn("CadProjectLegendDb:L1147", __swallowed11); }
                defLayerCache[blockName] = innerLyrs;
            }
            foreach (string il in innerLyrs) sigs.Add(il);
        }

        private static void CollectLegendPrimitivesRecursive(
            Transaction tr,
            BlockTableRecord btr,
            Matrix3d xform,
            int depth,
            bool visibleOnly,
            Dictionary<string, bool> hiddenMap,
            List<LegendCandidateSymbol> symbols,
            List<LegendCandidateText> texts,
            List<LegendGridSegment> gridSegs,
            List<LegendLooseIconEntity> looseIconEnts = null)
        {
            if (btr == null || depth > 3) return;
            foreach (ObjectId oid in btr)
            {
                if (oid.IsErased) continue;
                Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (IsLegendOrHighlightLayer(ent.Layer) || IsAiAnnotationLayer(ent.Layer)) continue;
                if (depth == 0 && visibleOnly && !IsEntityVisible(ent, hiddenMap)) continue;

                if (ent is Line || ent is Polyline)
                {
                    CollectLegendGridSegmentsFromEntity(ent, xform, gridSegs);
                    if (looseIconEnts != null && !IsGenericNonFixtureLayerName(ent.Layer))
                    {
                        try
                        {
                            Extents3d exL = ent.GeometricExtents;
                            if (IsFiniteBounds(exL))
                            {
                                Point3d pMinL = exL.MinPoint.TransformBy(xform);
                                Point3d pMaxL = exL.MaxPoint.TransformBy(xform);
                                double spL = Math.Max(Math.Abs(pMaxL.X - pMinL.X), Math.Abs(pMaxL.Y - pMinL.Y));
                                if (spL > 1e-4)
                                {
                                    looseIconEnts.Add(new LegendLooseIconEntity
                                    {
                                        Layer = ent.Layer.Trim(),
                                        Cx = (pMinL.X + pMaxL.X) * 0.5,
                                        Cy = (pMinL.Y + pMaxL.Y) * 0.5,
                                        Span = spL,
                                        IsRichShape = (ent is Polyline)
                                    });
                                }
                            }
                        }
                        catch (System.Exception __swallowed12) { CadDiagnosticLog.Warn("CadProjectLegendDb:L1200", __swallowed12); }
                    }
                    continue;
                }

                if (ent is Circle || ent is Arc || ent is Hatch)
                {
                    if (looseIconEnts != null && !IsGenericNonFixtureLayerName(ent.Layer))
                    {
                        try
                        {
                            Extents3d exC = ent.GeometricExtents;
                            if (IsFiniteBounds(exC))
                            {
                                Point3d pMinC = exC.MinPoint.TransformBy(xform);
                                Point3d pMaxC = exC.MaxPoint.TransformBy(xform);
                                double spC = Math.Max(Math.Abs(pMaxC.X - pMinC.X), Math.Abs(pMaxC.Y - pMinC.Y));
                                if (spC > 1e-4)
                                {
                                    looseIconEnts.Add(new LegendLooseIconEntity
                                    {
                                        Layer = ent.Layer.Trim(),
                                        Cx = (pMinC.X + pMaxC.X) * 0.5,
                                        Cy = (pMinC.Y + pMaxC.Y) * 0.5,
                                        Span = spC,
                                        IsRichShape = true
                                    });
                                }
                            }
                        }
                        catch (System.Exception __swallowed13) { CadDiagnosticLog.Warn("CadProjectLegendDb:L1230", __swallowed13); }
                    }
                    continue;
                }

                if (ent is DBText || ent is MText)
                {
                    string txt = ExtractLegendEntityText(ent);
                    if (string.IsNullOrWhiteSpace(txt)) continue;
                    Extents3d ex;
                    try { ex = ent.GeometricExtents; } catch { continue; }
                    if (!IsFiniteBounds(ex)) continue;
                    Point3d pMin = ex.MinPoint.TransformBy(xform);
                    Point3d pMax = ex.MaxPoint.TransformBy(xform);
                    double minX = Math.Min(pMin.X, pMax.X);
                    double minY = Math.Min(pMin.Y, pMax.Y);
                    double maxX = Math.Max(pMin.X, pMax.X);
                    double maxY = Math.Max(pMin.Y, pMax.Y);
                    double h = Math.Max(1e-3, maxY - minY);
                    if (ent is DBText) h = Math.Max(h, ((DBText)ent).Height);
                    else if (ent is MText) h = Math.Max(h, ((MText)ent).TextHeight);
                    texts.Add(new LegendCandidateText
                    {
                        Text = txt,
                        Cx = (minX + maxX) * 0.5,
                        Cy = (minY + maxY) * 0.5,
                        MinX = minX,
                        MinY = minY,
                        MaxX = maxX,
                        MaxY = maxY,
                        Height = h
                    });
                    continue;
                }

                BlockReference br = ent as BlockReference;
                if (br == null) continue;
                string bn = ResolveBlockName(tr, br);
                if (string.IsNullOrEmpty(bn) || IsSystemBlockName(bn) || IsCircuitTerminatorArrowBlock(bn)) continue;

                if (!IsAnonymousBlockName(bn) && !IsLegendContainerBlockName(bn))
                {
                    Extents3d ex;
                    try { ex = br.GeometricExtents; } catch { continue; }
                    if (!IsFiniteBounds(ex)) continue;
                    Point3d pMin = ex.MinPoint.TransformBy(xform);
                    Point3d pMax = ex.MaxPoint.TransformBy(xform);
                    double minX = Math.Min(pMin.X, pMax.X);
                    double minY = Math.Min(pMin.Y, pMax.Y);
                    double maxX = Math.Max(pMin.X, pMax.X);
                    double maxY = Math.Max(pMin.Y, pMax.Y);
                    double sp = Math.Max(maxX - minX, maxY - minY);
                    if (sp > 1e-4)
                    {
                        symbols.Add(new LegendCandidateSymbol
                        {
                            BlockName = bn,
                            Cx = (minX + maxX) * 0.5,
                            Cy = (minY + maxY) * 0.5,
                            MinX = minX,
                            MinY = minY,
                            MaxX = maxX,
                            MaxY = maxY,
                            Span = sp
                        });
                    }
                }
                else if (IsLegendContainerBlockName(bn) || (depth > 0 && IsAnonymousBlockName(bn)))
                {
                    ObjectId defId = GetBlockDefinitionId(br);
                    if (!defId.IsNull)
                    {
                        BlockTableRecord subBtr = tr.GetObject(defId, OpenMode.ForRead) as BlockTableRecord;
                        if (subBtr != null)
                        {
                            CollectLegendPrimitivesRecursive(
                                tr, subBtr, xform * br.BlockTransform, depth + 1,
                                false, hiddenMap, symbols, texts, gridSegs, looseIconEnts);
                        }
                    }
                }
            }
        }

        private static bool IsLegendQtyCellText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = Regex.Replace(text.Trim(), @"\s+", " ");
            if (Regex.IsMatch(t, @"^(?:\d+(?:\.\d+)?(?:\s*(?:PCS|PC|NO|NOS|EA|SET|SETS|UNIT|UNITS|NR|LOT|M|M/L|LM))?|M/L|N/?A|NIL|[\-–]+)$", RegexOptions.IgnoreCase))
                return true;
            return false;
        }

        private static bool IsLegendHeaderQtyText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string u = Regex.Replace(text.Trim().ToUpperInvariant(), @"[\s'’.:_\-]+", " ").Trim();
            return u == "QTY" || u == "Q TY" || u == "QUANTITY" || u == "COUNT" || u == "TOTAL" ||
                   u == "الكمية" || u == "العدد" || u.StartsWith("QTY ", StringComparison.Ordinal);
        }

        private static bool IsLegendHeaderTagText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string u = Regex.Replace(text.Trim().ToUpperInvariant(), @"[\s'’.:_\-]+", " ").Trim();
            return u == "TAG" || u == "CODE" || u == "MARK" || u == "REF" || u == "NO" || u == "ITEM" ||
                   u == "SR" || u == "SL" || u == "ID" || u == "الكود";
        }

        private static bool IsLegendHeaderSymbolText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string u = Regex.Replace(text.Trim().ToUpperInvariant(), @"[\s'’.:_\-]+", " ").Trim();
            return u == "ICON" || u == "ICONS" || u == "SYMBOL" || u == "SYMBOLS" || u == "SYM" ||
                   u == "الرمز" || u == "رمز" || u == "البلوك";
        }

        private static bool IsLegendHeaderDescText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string u = Regex.Replace(text.Trim().ToUpperInvariant(), @"[\s'’.:_\-]+", " ").Trim();
            return u == "DESCRIPTION" || u == "DESCRIPTIONS" || u == "SPEC" || u == "SPECIFICATION" ||
                   u == "SPECIFICATIONS" || u == "TYPE" || u == "FIXTURE TYPE" || u == "LIGHTING TYPE" ||
                   u == "الوصف" || u == "الوصف الهندسي" || u == "المواصفات" || u == "النوع";
        }

        private static bool IsLegendHeaderIgnoreText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string u = Regex.Replace(text.Trim().ToUpperInvariant(), @"[\s'’.:_\-]+", " ").Trim();
            if (u == "NOTES" || u == "NOTE" || u == "صورة" || u == "ملاحظات") return true;
            return u.Contains("RECOMMENDED") || u.Contains("PHOTO") || u.Contains("IMAGE") ||
                   u.Contains("PICTURE") || u.Contains("ILLUSTRATION") || u.Contains("CATALOG") ||
                   u.Contains("MANUFACTURER") || u.Contains("MAKE") || u.Contains("REMARKS");
        }

        private static List<double> FilterMajorGridAxes(
            List<LegendGridSegment> segs,
            bool horizontal,
            double axisTol,
            double totalSpan,
            double minCoverageRatio,
            bool descending)
        {
            List<LegendGridSegment> axisSegs = new List<LegendGridSegment>();
            for (int i = 0; i < segs.Count; i++)
            {
                if (segs[i].IsHoriz == horizontal) axisSegs.Add(segs[i]);
            }
            if (axisSegs.Count == 0) return new List<double>();

            axisSegs.Sort(delegate(LegendGridSegment a, LegendGridSegment b)
            {
                double va = horizontal ? (a.Y1 + a.Y2) * 0.5 : (a.X1 + a.X2) * 0.5;
                double vb = horizontal ? (b.Y1 + b.Y2) * 0.5 : (b.X1 + b.X2) * 0.5;
                return va.CompareTo(vb);
            });

            List<double> allAxes = new List<double>();
            List<double> majorAxes = new List<double>();
            double minCovered = Math.Max(0.0, totalSpan * minCoverageRatio);

            int idx = 0;
            while (idx < axisSegs.Count)
            {
                double curPos = horizontal ? (axisSegs[idx].Y1 + axisSegs[idx].Y2) * 0.5 : (axisSegs[idx].X1 + axisSegs[idx].X2) * 0.5;
                double sumPos = curPos;
                int cnt = 1;
                double lastPos = curPos;
                List<double[]> spans = new List<double[]>();
                spans.Add(horizontal
                    ? new double[] { axisSegs[idx].MinX, axisSegs[idx].MaxX }
                    : new double[] { axisSegs[idx].MinY, axisSegs[idx].MaxY });
                idx++;
                while (idx < axisSegs.Count)
                {
                    double p = horizontal ? (axisSegs[idx].Y1 + axisSegs[idx].Y2) * 0.5 : (axisSegs[idx].X1 + axisSegs[idx].X2) * 0.5;
                    if (p - lastPos <= axisTol)
                    {
                        sumPos += p;
                        cnt++;
                        lastPos = p;
                        spans.Add(horizontal
                            ? new double[] { axisSegs[idx].MinX, axisSegs[idx].MaxX }
                            : new double[] { axisSegs[idx].MinY, axisSegs[idx].MaxY });
                        idx++;
                    }
                    else
                    {
                        break;
                    }
                }

                double meanAxis = sumPos / cnt;
                allAxes.Add(meanAxis);

                spans.Sort(delegate(double[] a, double[] b) { return a[0].CompareTo(b[0]); });
                double covered = 0.0;
                double curS = spans[0][0];
                double curE = spans[0][1];
                for (int si = 1; si < spans.Count; si++)
                {
                    if (spans[si][0] <= curE + axisTol)
                    {
                        if (spans[si][1] > curE) curE = spans[si][1];
                    }
                    else
                    {
                        covered += Math.Max(0.0, curE - curS);
                        curS = spans[si][0];
                        curE = spans[si][1];
                    }
                }
                covered += Math.Max(0.0, curE - curS);

                if (covered >= minCovered)
                    majorAxes.Add(meanAxis);
            }

            List<double> chosen = majorAxes.Count >= 3 ? majorAxes : allAxes;
            if (descending)
                chosen.Sort(delegate(double a, double b) { return b.CompareTo(a); });
            else
                chosen.Sort();
            return chosen;
        }

        private static List<double> ClusterSortedAxisCoords(List<double> coords, double tol, bool descending)
        {
            List<double> result = new List<double>();
            if (coords == null || coords.Count == 0) return result;
            List<double> sorted = new List<double>(coords);
            sorted.Sort();
            double sum = sorted[0];
            int cnt = 1;
            double last = sorted[0];
            for (int i = 1; i < sorted.Count; i++)
            {
                if (sorted[i] - last <= tol)
                {
                    sum += sorted[i];
                    cnt++;
                }
                else
                {
                    result.Add(sum / cnt);
                    sum = sorted[i];
                    cnt = 1;
                }
                last = sorted[i];
            }
            result.Add(sum / cnt);
            if (descending)
                result.Sort(delegate(double a, double b) { return b.CompareTo(a); });
            return result;
        }

        private static int FindGridBandIndex(List<double> bounds, double val, double tol, bool descending)
        {
            if (bounds == null || bounds.Count < 2) return -1;
            int bestIdx = -1;
            double bestCenterDist = double.MaxValue;
            for (int i = 0; i < bounds.Count - 1; i++)
            {
                double hi = descending ? bounds[i] : bounds[i + 1];
                double lo = descending ? bounds[i + 1] : bounds[i];
                if (val <= hi + tol && val >= lo - tol)
                {
                    double centerDist = Math.Abs(val - (hi + lo) * 0.5);
                    if (centerDist < bestCenterDist)
                    {
                        bestCenterDist = centerDist;
                        bestIdx = i;
                    }
                }
            }
            return bestIdx;
        }

        private static List<ProjectLegendSpecItem> TryExtractGridTableLegend(
            List<LegendCandidateSymbol> symbols,
            List<LegendCandidateText> texts,
            List<LegendGridSegment> gridSegs,
            Dictionary<string, int> placedModelBlockFreq,
            List<LegendLooseIconEntity> looseIconEnts,
            Dictionary<string, HashSet<string>> blockLayerSigs,
            double medSpan,
            bool fromSelectionOnly,
            string srcTag,
            out HashSet<string> matchedGridBlocks)
        {
            matchedGridBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<ProjectLegendSpecItem> result = new List<ProjectLegendSpecItem>();
            if (symbols == null || symbols.Count == 0 || texts == null || texts.Count == 0 || gridSegs == null || gridSegs.Count < 6)
                return result;

            double minSegLen = Math.Max(1e-4, medSpan * 0.85);
            List<LegendGridSegment> validSegs = new List<LegendGridSegment>();
            for (int i = 0; i < gridSegs.Count; i++)
            {
                if (gridSegs[i].Length >= minSegLen) validSegs.Add(gridSegs[i]);
            }
            if (validSegs.Count < 6) return result;

            // Group touching/intersecting grid lines into connected table components in O(N) via SpatialGrid2D
            double connTol = Math.Max(1e-3, medSpan * 0.45);
            int nSeg = validSegs.Count;
            double gridCellSize = Math.Max(connTol * 4.0, Math.Max(1e-2, medSpan * 2.5));
            SpatialGrid2D<int> segGrid = new SpatialGrid2D<int>(gridCellSize);
            for (int i = 0; i < nSeg; i++)
            {
                LegendGridSegment s = validSegs[i];
                segGrid.Add(s.MinX, s.MinY, s.MaxX, s.MaxY, i);
            }

            bool[] vis = new bool[nSeg];
            List<List<LegendGridSegment>> clusters = new List<List<LegendGridSegment>>();
            List<int> candSegIndices = new List<int>(64);
            for (int i = 0; i < nSeg; i++)
            {
                if (vis[i]) continue;
                vis[i] = true;
                List<LegendGridSegment> comp = new List<LegendGridSegment> { validSegs[i] };
                Queue<int> q = new Queue<int>();
                q.Enqueue(i);
                while (q.Count > 0)
                {
                    int curIdx = q.Dequeue();
                    LegendGridSegment cs = validSegs[curIdx];
                    segGrid.Query(cs.MinX - connTol, cs.MinY - connTol, cs.MaxX + connTol, cs.MaxY + connTol, candSegIndices);
                    for (int ni = 0; ni < candSegIndices.Count; ni++)
                    {
                        int j = candSegIndices[ni];
                        if (vis[j]) continue;
                        LegendGridSegment os = validSegs[j];
                        if (os.MaxX + connTol < cs.MinX || os.MinX - connTol > cs.MaxX ||
                            os.MaxY + connTol < cs.MinY || os.MinY - connTol > cs.MaxY)
                            continue;
                        vis[j] = true;
                        comp.Add(os);
                        q.Enqueue(j);
                        if (comp.Count >= 6000) break;
                    }
                    if (comp.Count >= 6000) break;
                }
                if (comp.Count < 6000)
                    clusters.Add(comp);
            }

            double axisTol = Math.Max(1e-3, medSpan * 0.28);
            double cellPad = Math.Max(1e-3, medSpan * 0.22);
            Dictionary<string, ProjectLegendSpecItem> bestByBlock = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);

            for (int clIdx = 0; clIdx < clusters.Count; clIdx++)
            {
                List<LegendGridSegment> comp = clusters[clIdx];
                if (comp.Count < 6) continue;

                double compMinX = double.MaxValue, compMaxX = double.MinValue;
                double compMinY = double.MaxValue, compMaxY = double.MinValue;
                for (int si = 0; si < comp.Count; si++)
                {
                    if (comp[si].MinX < compMinX) compMinX = comp[si].MinX;
                    if (comp[si].MaxX > compMaxX) compMaxX = comp[si].MaxX;
                    if (comp[si].MinY < compMinY) compMinY = comp[si].MinY;
                    if (comp[si].MaxY > compMaxY) compMaxY = comp[si].MaxY;
                }
                double compW = Math.Max(1e-4, compMaxX - compMinX);
                double compH = Math.Max(1e-4, compMaxY - compMinY);

                List<double> rowYs = FilterMajorGridAxes(comp, true, axisTol, compW, 0.45, true);
                List<double> colXs = FilterMajorGridAxes(comp, false, axisTol, compH, 0.40, false);
                if (rowYs.Count < 3 || colXs.Count < 3) continue;

                int nRows = rowYs.Count - 1;
                int nCols = colXs.Count - 1;
                double gridMinX = colXs[0];
                double gridMaxX = colXs[colXs.Count - 1];
                double gridMinY = rowYs[rowYs.Count - 1];
                double gridMaxY = rowYs[0];

                List<LegendCandidateSymbol>[,] symCells = new List<LegendCandidateSymbol>[nRows, nCols];
                List<LegendCandidateText>[,] textCells = new List<LegendCandidateText>[nRows, nCols];
                Dictionary<string, int> legendBlockOccurrences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (int si = 0; si < symbols.Count; si++)
                {
                    LegendCandidateSymbol s = symbols[si];
                    if (s.Cx < gridMinX - cellPad || s.Cx > gridMaxX + cellPad ||
                        s.Cy < gridMinY - cellPad || s.Cy > gridMaxY + cellPad)
                        continue;
                    int r = FindGridBandIndex(rowYs, s.Cy, cellPad, true);
                    int c = FindGridBandIndex(colXs, s.Cx, cellPad, false);
                    if (r < 0 || c < 0) continue;
                    if (symCells[r, c] == null) symCells[r, c] = new List<LegendCandidateSymbol>();
                    symCells[r, c].Add(s);
                    int lc = 0;
                    legendBlockOccurrences.TryGetValue(s.BlockName, out lc);
                    legendBlockOccurrences[s.BlockName] = lc + 1;
                }

                for (int ti = 0; ti < texts.Count; ti++)
                {
                    LegendCandidateText tx = texts[ti];
                    if (tx.Cx < gridMinX - cellPad || tx.Cx > gridMaxX + cellPad ||
                        tx.Cy < gridMinY - cellPad || tx.Cy > gridMaxY + cellPad)
                        continue;
                    int r = FindGridBandIndex(rowYs, tx.Cy, cellPad, true);
                    int c = FindGridBandIndex(colXs, tx.Cx, cellPad, false);
                    if (r < 0 || c < 0) continue;
                    if (textCells[r, c] == null) textCells[r, c] = new List<LegendCandidateText>();
                    textCells[r, c].Add(tx);
                }

                int[] colSymCnt = new int[nCols];
                int[] colOutsidePlanCnt = new int[nCols];
                int[] colTextCellCnt = new int[nCols];
                int[] colQtyCellCnt = new int[nCols];
                int[] colTagCellCnt = new int[nCols];
                bool[] colHdrQty = new bool[nCols];
                bool[] colHdrTag = new bool[nCols];
                bool[] colHdrSym = new bool[nCols];
                bool[] colHdrDesc = new bool[nCols];
                bool[] colHdrIgnore = new bool[nCols];

                for (int c = 0; c < nCols; c++)
                {
                    for (int r = 0; r < nRows; r++)
                    {
                        List<LegendCandidateSymbol> sc = symCells[r, c];
                        if (sc != null && sc.Count > 0)
                        {
                            colSymCnt[c] += sc.Count;
                            if (placedModelBlockFreq != null)
                            {
                                for (int k = 0; k < sc.Count; k++)
                                {
                                    int modelCnt = 0;
                                    placedModelBlockFreq.TryGetValue(sc[k].BlockName, out modelCnt);
                                    int legCnt = 0;
                                    legendBlockOccurrences.TryGetValue(sc[k].BlockName, out legCnt);
                                    if (fromSelectionOnly ? modelCnt > 0 : modelCnt > legCnt)
                                        colOutsidePlanCnt[c]++;
                                }
                            }
                        }

                        List<LegendCandidateText> tc = textCells[r, c];
                        if (tc != null && tc.Count > 0)
                        {
                            tc.Sort(delegate(LegendCandidateText a, LegendCandidateText b)
                            {
                                if (Math.Abs(b.Cy - a.Cy) > Math.Min(a.Height, b.Height) * 0.45)
                                    return b.Cy.CompareTo(a.Cy);
                                return a.MinX.CompareTo(b.MinX);
                            });
                            List<string> cellLines = new List<string>(tc.Count);
                            for (int k = 0; k < tc.Count; k++) cellLines.Add(tc[k].Text);
                            string combinedCell = Regex.Replace(string.Join(" ", cellLines.ToArray()), @"\s+", " ").Trim();
                            if (string.IsNullOrWhiteSpace(combinedCell)) continue;

                            if (r <= 1 && IsLegendHeaderQtyText(combinedCell)) { colHdrQty[c] = true; continue; }
                            if (r <= 1 && IsLegendHeaderTagText(combinedCell)) { colHdrTag[c] = true; continue; }
                            if (r <= 1 && IsLegendHeaderSymbolText(combinedCell)) { colHdrSym[c] = true; continue; }
                            if (r <= 1 && IsLegendHeaderIgnoreText(combinedCell)) { colHdrIgnore[c] = true; continue; }
                            if (r <= 1 && IsLegendHeaderDescText(combinedCell)) { colHdrDesc[c] = true; continue; }

                            colTextCellCnt[c]++;
                            if (IsLegendQtyCellText(combinedCell)) colQtyCellCnt[c]++;
                            else if (IsLegendCodeTagToken(combinedCell) && combinedCell.Length <= 4) colTagCellCnt[c]++;
                        }
                    }
                }

                bool[] isQtyCol = new bool[nCols];
                bool[] isTagCol = new bool[nCols];
                for (int c = 0; c < nCols; c++)
                {
                    if (colHdrQty[c] || (colTextCellCnt[c] >= 2 && (double)colQtyCellCnt[c] / colTextCellCnt[c] >= 0.55))
                        isQtyCol[c] = true;
                    if (!isQtyCol[c] && (colHdrTag[c] || (colTextCellCnt[c] >= 2 && (double)colTagCellCnt[c] / colTextCellCnt[c] >= 0.60)))
                        isTagCol[c] = true;
                }

                bool anyOutsidePlanSym = false;
                bool anyHeaderSymCol = false;
                int maxSymInAnyCol = 0;
                for (int c = 0; c < nCols; c++)
                {
                    if (colOutsidePlanCnt[c] > 0 && !colHdrIgnore[c]) anyOutsidePlanSym = true;
                    if (colHdrSym[c] && colSymCnt[c] > 0) anyHeaderSymCol = true;
                    if (colSymCnt[c] > maxSymInAnyCol) maxSymInAnyCol = colSymCnt[c];
                }
                if (maxSymInAnyCol < 2 && !(fromSelectionOnly && maxSymInAnyCol >= 1)) continue;

                List<int> symCols = new List<int>();
                if (anyHeaderSymCol)
                {
                    for (int c = 0; c < nCols; c++)
                    {
                        if (colHdrSym[c] && colSymCnt[c] > 0) symCols.Add(c);
                    }
                }
                else
                {
                    int lastQtyCol = -1;
                    for (int c = nCols - 1; c >= 0; c--) { if (isQtyCol[c]) { lastQtyCol = c; break; } }
                    List<int> candSymCols = new List<int>();
                    for (int c = 0; c < nCols; c++)
                    {
                        if (colSymCnt[c] == 0 || isQtyCol[c] || isTagCol[c] || colHdrIgnore[c] || colHdrDesc[c]) continue;
                        if (candSymCols.Count > 0 && lastQtyCol >= 0 && c > lastQtyCol) continue;
                        if (anyOutsidePlanSym && colOutsidePlanCnt[c] == 0) continue;
                        if (colSymCnt[c] >= 2 || (fromSelectionOnly && colSymCnt[c] >= 1)) candSymCols.Add(c);
                    }
                    if (candSymCols.Count == 0)
                    {
                        for (int c = 0; c < nCols; c++)
                        {
                            if (colSymCnt[c] == 0 || colHdrIgnore[c]) continue;
                            if (candSymCols.Count > 0 && lastQtyCol >= 0 && c > lastQtyCol) continue;
                            if (colSymCnt[c] >= 2 || (fromSelectionOnly && colSymCnt[c] >= 1)) candSymCols.Add(c);
                        }
                    }
                    // Deduplicate adjacent symbol columns (e.g. ICON vs TYPE with incidental sketch block)
                    for (int ci = 0; ci < candSymCols.Count; ci++)
                    {
                        int cCur = candSymCols[ci];
                        if (symCols.Count > 0 && symCols[symCols.Count - 1] == cCur - 1)
                        {
                            int cPrev = symCols[symCols.Count - 1];
                            int scorePrev = colOutsidePlanCnt[cPrev] * 10 + colSymCnt[cPrev] * 3 - colTextCellCnt[cPrev];
                            int scoreCur = colOutsidePlanCnt[cCur] * 10 + colSymCnt[cCur] * 3 - colTextCellCnt[cCur];
                            if (scoreCur > scorePrev) symCols[symCols.Count - 1] = cCur;
                        }
                        else
                        {
                            symCols.Add(cCur);
                        }
                    }
                }
                if (symCols.Count == 0) continue;
                HashSet<int> symColsSet = new HashSet<int>(symCols);

                // Determine whether spec text lies right or left of each symbol column
                bool gridDescOnLeft = false;
                if (symCols.Count == 1)
                {
                    int sc0 = symCols[0];
                    int leftSpecChars = 0, rightSpecChars = 0;
                    for (int c = 0; c < nCols; c++)
                    {
                        if (c == sc0 || isQtyCol[c] || isTagCol[c]) continue;
                        for (int r = 0; r < nRows; r++)
                        {
                            if (textCells[r, c] == null) continue;
                            for (int k = 0; k < textCells[r, c].Count; k++)
                            {
                                string tt = textCells[r, c][k].Text;
                                if (c < sc0) leftSpecChars += tt.Length;
                                else rightSpecChars += tt.Length;
                            }
                        }
                    }
                    if (leftSpecChars > rightSpecChars * 1.2) gridDescOnLeft = true;
                }

                List<ProjectLegendSpecItem> clusterItems = new List<ProjectLegendSpecItem>();
                int clusterSpecRows = 0;
                int clusterWattRows = 0;

                for (int sci = 0; sci < symCols.Count; sci++)
                {
                    int symCol = symCols[sci];
                    int minSpanCol = gridDescOnLeft ? (sci > 0 ? symCols[sci - 1] + 1 : 0) : symCol + 1;
                    int maxSpanCol = gridDescOnLeft ? (symCol - 1) : (sci + 1 < symCols.Count ? symCols[sci + 1] - 1 : nCols - 1);
                    if (minSpanCol > maxSpanCol) continue;

                    ProjectLegendSpecItem lastGridSpec = null;
                    for (int r = 0; r < nRows; r++)
                    {
                        List<LegendCandidateSymbol> rowSyms = symCells[r, symCol];
                        if (rowSyms == null || rowSyms.Count == 0) continue;

                        // Prefer non-anonymous block actually placed in drawing if cell has multiple
                        LegendCandidateSymbol chosenSym = rowSyms[0];
                        for (int k = 0; k < rowSyms.Count; k++)
                        {
                            int mc = 0;
                            if (placedModelBlockFreq != null) placedModelBlockFreq.TryGetValue(rowSyms[k].BlockName, out mc);
                            int bestMc = 0;
                            if (placedModelBlockFreq != null) placedModelBlockFreq.TryGetValue(chosenSym.BlockName, out bestMc);
                            if (mc > bestMc) chosenSym = rowSyms[k];
                        }

                        string rowTag = "";
                        int tagColStart = gridDescOnLeft ? Math.Max(minSpanCol - 1, symCol + 1) : Math.Max(0, symCol - 1);
                        for (int tcIdx = Math.Max(0, symCol - 1); tcIdx <= Math.Min(nCols - 1, symCol + 1); tcIdx++)
                        {
                            if (!isTagCol[tcIdx] || textCells[r, tcIdx] == null) continue;
                            for (int k = 0; k < textCells[r, tcIdx].Count; k++)
                            {
                                string candT = textCells[r, tcIdx][k].Text.Trim();
                                if (!string.IsNullOrEmpty(candT)) { rowTag = candT; break; }
                            }
                            if (!string.IsNullOrEmpty(rowTag)) break;
                        }

                        List<string> descParts = new List<string>();
                        int cStart = gridDescOnLeft ? maxSpanCol : minSpanCol;
                        int cEnd = gridDescOnLeft ? minSpanCol : maxSpanCol;
                        int cStep = gridDescOnLeft ? -1 : 1;
                        for (int c = cStart; gridDescOnLeft ? (c >= cEnd) : (c <= cEnd); c += cStep)
                        {
                            if (isQtyCol[c]) break;
                            if (isTagCol[c] || colHdrIgnore[c] || symColsSet.Contains(c)) continue;
                            List<LegendCandidateText> tc = textCells[r, c];
                            if (tc == null || tc.Count == 0) continue;
                            for (int k = 0; k < tc.Count; k++)
                            {
                                string txtLine = tc[k].Text.Trim();
                                if (string.IsNullOrWhiteSpace(txtLine)) continue;
                                string tu = txtLine.ToUpperInvariant();
                                if (tu == "ICON" || tu == "TYPE" || tu == "SYMBOL" || tu == "SYMBOLS" ||
                                    tu == "DESCRIPTION" || tu == "TITLE" || tu == "SPECIFICATION" ||
                                    tu == "LEGEND" || tu == "RECOMMENDED TYPE")
                                    continue;
                                if (string.Equals(txtLine, chosenSym.BlockName, StringComparison.OrdinalIgnoreCase)) continue;
                                descParts.Add(txtLine);
                            }
                        }

                        string combinedDesc = Regex.Replace(string.Join(" ", descParts.ToArray()), @"\s+", " ").Trim();
                        if (string.IsNullOrWhiteSpace(combinedDesc)) continue;
                        if (!fromSelectionOnly && IsCircuitTagOrFloorNoteNoise(combinedDesc)) continue;

                        ProjectLegendSpecItem parsed = ParseSpecFromLegendDescription(chosenSym.BlockName, combinedDesc, srcTag);
                        parsed.LegendTag = rowTag;
                        if (IsAsAboveReferenceText(combinedDesc) && lastGridSpec != null)
                        {
                            InheritMissingSpecsFromPrevious(parsed, lastGridSpec);
                        }

                        if (parsed.Watt.HasValue || parsed.Va.HasValue)
                        {
                            lastGridSpec = parsed;
                            clusterWattRows++;
                            clusterSpecRows++;
                        }
                        else if (HasEngineeringSpecSignal(combinedDesc))
                        {
                            clusterSpecRows++;
                        }
                        clusterItems.Add(parsed);
                    }

                    // Pass 2: Exploded-icon rows (loose Hatch/Circle/Arc/Polyline/Line inside ICON cell matched to placed ModelSpace block by layer signature)
                    if (looseIconEnts != null && looseIconEnts.Count > 0 && blockLayerSigs != null && blockLayerSigs.Count > 0)
                    {
                        HashSet<string> pass1Matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        for (int ci = 0; ci < clusterItems.Count; ci++) pass1Matched.Add(clusterItems[ci].BlockName);
                        double colMinX = colXs[symCol];
                        double colMaxX = colXs[symCol + 1];
                        double symColWidth = Math.Max(1e-3, colMaxX - colMinX);

                        for (int r = 0; r < nRows; r++)
                        {
                            if (symCells[r, symCol] != null && symCells[r, symCol].Count > 0) continue;
                            if (r == 0 && (colHdrSym[symCol] || colHdrDesc[symCol] || anyHeaderSymCol)) continue;
                            double rowHiY = rowYs[r];
                            double rowLoY = rowYs[r + 1];
                            double rowH = Math.Max(1e-3, rowHiY - rowLoY);

                            Dictionary<string, int> layerCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                            Dictionary<string, bool> layerHasRich = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                            for (int li = 0; li < looseIconEnts.Count; li++)
                            {
                                LegendLooseIconEntity le = looseIconEnts[li];
                                if (le.Span > Math.Max(symColWidth, rowH) * 1.35) continue;
                                if (le.Cx < colMinX - cellPad || le.Cx > colMaxX + cellPad ||
                                    le.Cy < rowLoY - cellPad || le.Cy > rowHiY + cellPad)
                                    continue;
                                layerCounts[le.Layer] = layerCounts.ContainsKey(le.Layer) ? layerCounts[le.Layer] + 1 : 1;
                                if (le.IsRichShape) layerHasRich[le.Layer] = true;
                            }
                            if (layerCounts.Count == 0) continue;

                            string domLayer = null;
                            int domCnt = 0;
                            foreach (KeyValuePair<string, int> kv in layerCounts)
                            {
                                bool rich = layerHasRich.ContainsKey(kv.Key) && layerHasRich[kv.Key];
                                if (kv.Value < 2 && !rich) continue;
                                if (kv.Value > domCnt) { domCnt = kv.Value; domLayer = kv.Key; }
                            }
                            if (string.IsNullOrEmpty(domLayer)) continue;

                            string rowTag = "";
                            for (int tcIdx = Math.Max(0, symCol - 1); tcIdx <= Math.Min(nCols - 1, symCol + 1); tcIdx++)
                            {
                                if (!isTagCol[tcIdx] || textCells[r, tcIdx] == null) continue;
                                for (int k = 0; k < textCells[r, tcIdx].Count; k++)
                                {
                                    string candT = textCells[r, tcIdx][k].Text.Trim();
                                    if (!string.IsNullOrEmpty(candT)) { rowTag = candT; break; }
                                }
                                if (!string.IsNullOrEmpty(rowTag)) break;
                            }

                            int rowQty = 0;
                            List<string> descParts = new List<string>();
                            int cStart = gridDescOnLeft ? maxSpanCol : minSpanCol;
                            int cEnd = gridDescOnLeft ? minSpanCol : maxSpanCol;
                            int cStep = gridDescOnLeft ? -1 : 1;
                            for (int c = cStart; gridDescOnLeft ? (c >= cEnd) : (c <= cEnd); c += cStep)
                            {
                                if (isQtyCol[c])
                                {
                                    if (rowQty == 0 && textCells[r, c] != null)
                                    {
                                        for (int k = 0; k < textCells[r, c].Count; k++)
                                        {
                                            Match mQ = Regex.Match(textCells[r, c][k].Text.Trim(), @"^(\d+)\b");
                                            int qv;
                                            if (mQ.Success && int.TryParse(mQ.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out qv) && qv > 0)
                                            {
                                                rowQty = qv;
                                                break;
                                            }
                                        }
                                    }
                                    break;
                                }
                                if (isTagCol[c] || colHdrIgnore[c] || symColsSet.Contains(c)) continue;
                                List<LegendCandidateText> tc = textCells[r, c];
                                if (tc == null || tc.Count == 0) continue;
                                for (int k = 0; k < tc.Count; k++)
                                {
                                    string txtLine = tc[k].Text.Trim();
                                    if (string.IsNullOrWhiteSpace(txtLine)) continue;
                                    string tu = txtLine.ToUpperInvariant();
                                    if (tu == "ICON" || tu == "TYPE" || tu == "SYMBOL" || tu == "SYMBOLS" ||
                                        tu == "DESCRIPTION" || tu == "TITLE" || tu == "SPECIFICATION" ||
                                        tu == "LEGEND" || tu == "RECOMMENDED TYPE")
                                        continue;
                                    descParts.Add(txtLine);
                                }
                            }

                            string combinedDesc = Regex.Replace(string.Join(" ", descParts.ToArray()), @"\s+", " ").Trim();
                            if (string.IsNullOrWhiteSpace(combinedDesc) || !HasEngineeringSpecSignal(combinedDesc)) continue;
                            if (!fromSelectionOnly && IsCircuitTagOrFloorNoteNoise(combinedDesc)) continue;

                            string bestBn = null;
                            int bestScore = int.MinValue;
                            foreach (KeyValuePair<string, HashSet<string>> bkv in blockLayerSigs)
                            {
                                if (pass1Matched.Contains(bkv.Key) || matchedGridBlocks.Contains(bkv.Key)) continue;
                                if (!bkv.Value.Contains(domLayer)) continue;
                                int placedCnt = 0;
                                if (placedModelBlockFreq != null) placedModelBlockFreq.TryGetValue(bkv.Key, out placedCnt);
                                int sc = 100 + Math.Min(20, placedCnt / 5);
                                if (rowQty > 0 && placedCnt > 0 && Math.Abs(placedCnt - rowQty) <= Math.Max(2, (int)(rowQty * 0.05)))
                                    sc += 30;
                                if (sc > bestScore) { bestScore = sc; bestBn = bkv.Key; }
                            }
                            if (string.IsNullOrEmpty(bestBn)) continue;

                            ProjectLegendSpecItem parsed = ParseSpecFromLegendDescription(bestBn, combinedDesc, srcTag);
                            parsed.LegendTag = rowTag;
                            if (parsed.Watt.HasValue || parsed.Va.HasValue) clusterWattRows++;
                            clusterSpecRows++;
                            clusterItems.Add(parsed);
                            pass1Matched.Add(bestBn);
                        }
                    }
                }

                if (!fromSelectionOnly)
                {
                    if (clusterItems.Count < 2 || clusterSpecRows == 0) continue;
                }
                else
                {
                    if (clusterItems.Count == 0) continue;
                }

                for (int k = 0; k < clusterItems.Count; k++)
                {
                    ProjectLegendSpecItem item = clusterItems[k];
                    matchedGridBlocks.Add(item.BlockName);
                    ProjectLegendSpecItem prev;
                    if (!bestByBlock.TryGetValue(item.BlockName, out prev) ||
                        (!prev.Watt.HasValue && item.Watt.HasValue) ||
                        (item.Watt.HasValue == prev.Watt.HasValue && item.Description.Length > prev.Description.Length && (item.Watt.HasValue || item.Va.HasValue)))
                    {
                        bestByBlock[item.BlockName] = item;
                    }
                }
            }

            result.AddRange(bestByBlock.Values);
            return result;
        }

        private static bool IsLegendAnchorHintText(string txt)
        {
            if (string.IsNullOrWhiteSpace(txt)) return false;
            string low = txt.ToLowerInvariant();
            if (low.Contains("legend") || low.Contains("symbol") || low.Contains("description") ||
                low.Contains("luminaire") || low.Contains("schedule") || low.Contains("lighting") ||
                low.Contains("fixture") || low.Contains("supply") || low.Contains("install") ||
                low.Contains("outdoor") || low.Contains("pole") || low.Contains("remarks") ||
                low.Contains("الرموز") || low.Contains("دليل") || low.Contains("جدول") ||
                low.Contains("كشاف") || low.Contains("وصف") || low.Contains("عمود"))
                return true;
            if (Regex.IsMatch(low, @"\b\d+(?:\.\d+)?\s*(?:w|watt|va|kw|kva|lm|lumen|mm2|ip\d{2})\b", RegexOptions.IgnoreCase))
                return true;
            return false;
        }

        private static void AddOrMergeLegendAnchorBox(List<double[]> boxes, double minX, double minY, double maxX, double maxY)
        {
            if (boxes == null || double.IsNaN(minX) || double.IsNaN(minY) || double.IsNaN(maxX) || double.IsNaN(maxY))
                return;
            for (int i = 0; i < boxes.Count; i++)
            {
                double[] b = boxes[i];
                if (maxX >= b[0] && minX <= b[2] && maxY >= b[1] && minY <= b[3])
                {
                    if (minX < b[0]) b[0] = minX;
                    if (minY < b[1]) b[1] = minY;
                    if (maxX > b[2]) b[2] = maxX;
                    if (maxY > b[3]) b[3] = maxY;
                    return;
                }
            }
            if (boxes.Count < 48)
                boxes.Add(new double[] { minX, minY, maxX, maxY });
        }

        private static bool IsPointInsideAnyBox(double x, double y, List<double[]> boxes)
        {
            for (int i = 0; i < boxes.Count; i++)
            {
                double[] b = boxes[i];
                if (x >= b[0] && x <= b[2] && y >= b[1] && y <= b[3])
                    return true;
            }
            return false;
        }

        private static bool IsEntitySampleNearAnyBox(Entity ent, List<double[]> boxes)
        {
            if (ent == null || boxes == null || boxes.Count == 0) return false;
            Line ln = ent as Line;
            if (ln != null)
            {
                Point3d p0 = ln.StartPoint;
                Point3d p1 = ln.EndPoint;
                double minX = Math.Min(p0.X, p1.X), maxX = Math.Max(p0.X, p1.X);
                double minY = Math.Min(p0.Y, p1.Y), maxY = Math.Max(p0.Y, p1.Y);
                for (int i = 0; i < boxes.Count; i++)
                {
                    double[] b = boxes[i];
                    if (maxX >= b[0] && minX <= b[2] && maxY >= b[1] && minY <= b[3])
                        return true;
                }
                return false;
            }
            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                int vn = pl.NumberOfVertices;
                if (vn == 0) return false;
                Point2d p0 = pl.GetPoint2dAt(0);
                if (IsPointInsideAnyBox(p0.X, p0.Y, boxes)) return true;
                if (vn > 1)
                {
                    Point2d pLast = pl.GetPoint2dAt(vn - 1);
                    if (IsPointInsideAnyBox(pLast.X, pLast.Y, boxes)) return true;
                }
                return false;
            }
            Circle cir = ent as Circle;
            if (cir != null) return IsPointInsideAnyBox(cir.Center.X, cir.Center.Y, boxes);
            Arc arc = ent as Arc;
            if (arc != null) return IsPointInsideAnyBox(arc.Center.X, arc.Center.Y, boxes);
            try
            {
                Extents3d ex = ent.GeometricExtents;
                if (!IsFiniteBounds(ex)) return false;
                for (int i = 0; i < boxes.Count; i++)
                {
                    double[] b = boxes[i];
                    if (ex.MaxPoint.X >= b[0] && ex.MinPoint.X <= b[2] && ex.MaxPoint.Y >= b[1] && ex.MinPoint.Y <= b[3])
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static Dictionary<string, int> CountPlacedBlocksFast(Database db, bool visibleOnly)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (db == null) return counts;
            RXClass rxBlock = RXObject.GetClass(typeof(BlockReference));
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, bool> hiddenMap = visibleOnly ? BuildLayerHiddenMap(db, tr) : null;
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId mid in ms)
                {
                    if (mid.IsErased) continue;
                    RXClass oc = mid.ObjectClass;
                    if (oc == null || !oc.IsDerivedFrom(rxBlock)) continue;
                    BlockReference br = tr.GetObject(mid, OpenMode.ForRead) as BlockReference;
                    if (br == null || br.IsErased) continue;
                    if (IsLegendOrHighlightLayer(br.Layer) || IsAiAnnotationLayer(br.Layer)) continue;
                    if (visibleOnly && hiddenMap != null && !IsEntityVisible(br, hiddenMap)) continue;
                    string bn = ResolveBlockName(tr, br);
                    if (string.IsNullOrEmpty(bn) || IsAnonymousBlockName(bn) || IsSystemBlockName(bn)) continue;
                    int c = 0;
                    counts.TryGetValue(bn, out c);
                    counts[bn] = c + 1;
                }
                tr.Commit();
            }
            return counts;
        }

        private static List<ProjectLegendSpecItem> SearchProjectLegendCatalog(
            Document doc,
            Database db,
            string query,
            string categoryFilter,
            bool autoExtractIfEmpty)
        {
            List<ProjectLegendSpecItem> matches = new List<ProjectLegendSpecItem>();
            if (doc == null || db == null || string.IsNullOrWhiteSpace(query)) return matches;
            IntPtr dbPtr = db.UnmanagedObject;

            int existingCount = 0;
            lock (s_lastCoordLock)
            {
                EnsureProjectLegendDbLoadedLocked(doc, db);
                Dictionary<string, ProjectLegendSpecItem> cat;
                if (s_legendCatalogByDb.TryGetValue(dbPtr, out cat) && cat != null)
                    existingCount = cat.Count;
            }
            if (existingCount == 0 && autoExtractIfEmpty)
                EnsureAutoDrawingLegendExtracted(doc, null);

            string qTrim = query.Trim();
            string qLow = qTrim.ToLowerInvariant();
            string[] rawTokens = Regex.Split(qLow, @"[^a-z0-9\u0600-\u06FF\.]+");
            HashSet<string> stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "and", "or", "the", "of", "for", "with", "in", "on", "to", "a", "an",
                "supply", "installation", "testing", "commissioning", "complete",
                "توريد", "تركيب", "اختبار", "تشغيل", "مع", "من", "في", "على", "الى", "إلى", "كامل"
            };
            List<string> strongTokens = new List<string>();
            List<string> weakTokens = new List<string>();
            for (int i = 0; i < rawTokens.Length; i++)
            {
                string tk = (rawTokens[i] ?? "").Trim();
                if (tk.Length < 2 && !char.IsDigit(tk.Length > 0 ? tk[0] : ' ')) continue;
                if (stopWords.Contains(tk)) weakTokens.Add(tk);
                else if (!strongTokens.Contains(tk)) strongTokens.Add(tk);
            }
            if (strongTokens.Count == 0) strongTokens.AddRange(weakTokens);

            List<KeyValuePair<double, ProjectLegendSpecItem>> scored = new List<KeyValuePair<double, ProjectLegendSpecItem>>();
            lock (s_lastCoordLock)
            {
                Dictionary<string, ProjectLegendSpecItem> cat;
                if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat) || cat == null)
                    return matches;

                foreach (ProjectLegendSpecItem item in cat.Values)
                {
                    if (item == null) continue;
                    if (!string.IsNullOrWhiteSpace(categoryFilter) &&
                        !string.Equals(item.Category, categoryFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;

                    string hay = (
                        (item.BlockName ?? "") + " " +
                        (item.LegendTag ?? "") + " " +
                        (item.Description ?? "") + " " +
                        (item.Category ?? "") + " " +
                        (item.Watt.HasValue ? (item.Watt.Value.ToString("0.##", CultureInfo.InvariantCulture) + "w") : "") + " " +
                        (item.IpRating ?? "")
                    ).ToLowerInvariant();

                    double score = 0.0;
                    if (string.Equals(item.BlockName, qTrim, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(item.LegendTag, qTrim, StringComparison.OrdinalIgnoreCase))
                        score += 1000.0;
                    else if (!string.IsNullOrEmpty(item.Description) && item.Description.ToLowerInvariant().Contains(qLow))
                        score += 500.0;

                    int matchedStrong = 0;
                    for (int ti = 0; ti < strongTokens.Count; ti++)
                    {
                        string tk = strongTokens[ti];
                        if (hay.Contains(tk))
                        {
                            matchedStrong++;
                            score += Regex.IsMatch(tk, @"\d") ? 25.0 : 12.0;
                        }
                    }
                    int matchedWeak = 0;
                    for (int wi = 0; wi < weakTokens.Count; wi++)
                    {
                        if (hay.Contains(weakTokens[wi]))
                        {
                            matchedWeak++;
                            score += 3.0;
                        }
                    }

                    double ratio = strongTokens.Count > 0 ? ((double)matchedStrong / strongTokens.Count) : 0.0;
                    if (score >= 500.0 || (strongTokens.Count == 1 && matchedStrong == 1) ||
                        (strongTokens.Count >= 2 && matchedStrong >= Math.Max(2, (int)Math.Ceiling(strongTokens.Count * 0.45))))
                    {
                        score += ratio * 100.0 + matchedWeak;
                        scored.Add(new KeyValuePair<double, ProjectLegendSpecItem>(score, CloneLegendSpec(item)));
                    }
                }
            }

            scored.Sort(delegate(KeyValuePair<double, ProjectLegendSpecItem> a, KeyValuePair<double, ProjectLegendSpecItem> b)
            {
                int cmp = b.Key.CompareTo(a.Key);
                return cmp != 0 ? cmp : string.Compare(a.Value.BlockName, b.Value.BlockName, StringComparison.OrdinalIgnoreCase);
            });
            for (int i = 0; i < scored.Count; i++) matches.Add(scored[i].Value);
            return matches;
        }

        private static List<ProjectLegendSpecItem> ExtractLegendFromEntities(
            Document doc,
            Database db,
            bool fromSelectionOnly,
            bool visibleOnly,
            out int nativeTablesScanned,
            out int candidateSymbolsCount,
            out int candidateTextsCount,
            List<string> explicitHandles = null)
        {
            nativeTablesScanned = 0;
            candidateSymbolsCount = 0;
            candidateTextsCount = 0;
            List<ProjectLegendSpecItem> extracted = new List<ProjectLegendSpecItem>();
            string srcTag = fromSelectionOnly ? "selection_legend" : "drawing_legend";

            List<string> selHandles = fromSelectionOnly
                ? ((explicitHandles != null && explicitHandles.Count > 0) ? new List<string>(explicitHandles) : GetSelectedHandleStrings(doc))
                : new List<string>();
            if (fromSelectionOnly && selHandles.Count == 0) return extracted;

            List<LegendCandidateSymbol> symbols = new List<LegendCandidateSymbol>();
            List<LegendCandidateText> texts = new List<LegendCandidateText>();
            List<LegendGridSegment> gridSegs = new List<LegendGridSegment>();
            List<LegendLooseIconEntity> looseIconEnts = new List<LegendLooseIconEntity>();
            Dictionary<string, int> modelBlockFreq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, HashSet<string>> blockLayerSigs = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, HashSet<string>> defLayerCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> allKnownDrawingBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, bool> hiddenMap = BuildLayerHiddenMap(db, tr);
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                    if (btr != null && !btr.IsLayout && !IsAnonymousBlockName(btr.Name) && !IsSystemBlockName(btr.Name))
                        allKnownDrawingBlocks.Add(btr.Name);
                }

                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);

                List<Entity> scopeEnts = new List<Entity>();
                List<ObjectId> deferredCurveOrHatchIds = new List<ObjectId>();
                RXClass rxTable = RXObject.GetClass(typeof(Table));
                RXClass rxBlock = RXObject.GetClass(typeof(BlockReference));
                RXClass rxText = RXObject.GetClass(typeof(DBText));
                RXClass rxMText = RXObject.GetClass(typeof(MText));
                RXClass rxLine = RXObject.GetClass(typeof(Line));
                RXClass rxPoly = RXObject.GetClass(typeof(Polyline));
                RXClass rxCircle = RXObject.GetClass(typeof(Circle));
                RXClass rxArc = RXObject.GetClass(typeof(Arc));
                RXClass rxHatch = RXObject.GetClass(typeof(Hatch));

                if (fromSelectionOnly)
                {
                    foreach (string sh in selHandles)
                    {
                        ObjectId oid = ResolveHandle(db, sh);
                        if (oid.IsNull || oid.IsErased) continue;
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent != null && !ent.IsErased && !IsLegendOrHighlightLayer(ent.Layer) && !IsAiAnnotationLayer(ent.Layer))
                            scopeEnts.Add(ent);
                    }
                }
                else
                {
                    // Pass 1: Read only Tables, BlockReferences, and DBText/MText via RXClass pre-filtering.
                    // Defer Lines/Polylines/Circles/Arcs/Hatches so 80k+ site plans don't trigger GeometricExtents on every road segment.
                    foreach (ObjectId mid in ms)
                    {
                        if (mid.IsErased) continue;
                        RXClass oc = mid.ObjectClass;
                        if (oc != null && (oc.IsDerivedFrom(rxLine) || oc.IsDerivedFrom(rxPoly) || oc.IsDerivedFrom(rxCircle) || oc.IsDerivedFrom(rxArc) || oc.IsDerivedFrom(rxHatch)))
                        {
                            deferredCurveOrHatchIds.Add(mid);
                            continue;
                        }
                        if (oc == null || !(oc.IsDerivedFrom(rxTable) || oc.IsDerivedFrom(rxBlock) || oc.IsDerivedFrom(rxText) || oc.IsDerivedFrom(rxMText)))
                            continue;
                        Entity ent = tr.GetObject(mid, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased || IsLegendOrHighlightLayer(ent.Layer) || IsAiAnnotationLayer(ent.Layer)) continue;
                        if (visibleOnly && !IsEntityVisible(ent, hiddenMap)) continue;
                        scopeEnts.Add(ent);
                    }
                }

                // A. Check native AutoCAD Table entities first
                for (int i = 0; i < scopeEnts.Count; i++)
                {
                    Table tbl = scopeEnts[i] as Table;
                    if (tbl == null) continue;
                    nativeTablesScanned++;
                    int rows = tbl.Rows.Count;
                    int cols = tbl.Columns.Count;
                    ProjectLegendSpecItem lastTableSpec = null;
                    for (int r = 0; r < rows; r++)
                    {
                        string foundBlk = "";
                        List<string> cellTexts = new List<string>();
                        for (int c = 0; c < cols; c++)
                        {
                            try
                            {
                                ObjectId cellBlkId = tbl.Cells[r, c].BlockTableRecordId;
                                if (!cellBlkId.IsNull)
                                {
                                    BlockTableRecord cbtr = tr.GetObject(cellBlkId, OpenMode.ForRead) as BlockTableRecord;
                                    if (cbtr != null && !IsAnonymousBlockName(cbtr.Name) && !IsSystemBlockName(cbtr.Name))
                                        foundBlk = cbtr.Name;
                                }
                            }
                            catch (System.Exception __swallowed14) { CadDiagnosticLog.Warn("CadProjectLegendDb:L2127", __swallowed14); }
                            string ct = "";
                            try { ct = (tbl.Cells[r, c].TextString ?? "").Trim(); } catch (System.Exception __swallowed15) { CadDiagnosticLog.Warn("CadProjectLegendDb:L2129", __swallowed15); }
                            if (!string.IsNullOrWhiteSpace(ct)) cellTexts.Add(ct);
                        }
                        if (string.IsNullOrEmpty(foundBlk))
                        {
                            for (int cti = 0; cti < cellTexts.Count; cti++)
                            {
                                if (allKnownDrawingBlocks.Contains(cellTexts[cti]))
                                {
                                    foundBlk = cellTexts[cti];
                                    break;
                                }
                            }
                        }
                        if (!string.IsNullOrEmpty(foundBlk) && cellTexts.Count > 0)
                        {
                            List<string> descParts = new List<string>();
                            for (int cti = 0; cti < cellTexts.Count; cti++)
                            {
                                if (!string.Equals(cellTexts[cti], foundBlk, StringComparison.OrdinalIgnoreCase))
                                    descParts.Add(cellTexts[cti]);
                            }
                            string desc = string.Join(" ", descParts.ToArray()).Trim();
                            ProjectLegendSpecItem parsed = ParseSpecFromLegendDescription(foundBlk, desc, srcTag);
                            if (IsAsAboveReferenceText(desc) && lastTableSpec != null)
                            {
                                if (!parsed.Watt.HasValue && lastTableSpec.Watt.HasValue)
                                {
                                    parsed.Watt = lastTableSpec.Watt;
                                    parsed.InheritedFrom = lastTableSpec.BlockName;
                                }
                                if (!parsed.Va.HasValue && lastTableSpec.Va.HasValue)
                                {
                                    parsed.Va = lastTableSpec.Va;
                                    if (string.IsNullOrEmpty(parsed.InheritedFrom)) parsed.InheritedFrom = lastTableSpec.BlockName;
                                }
                                if (!parsed.VoltageV.HasValue && lastTableSpec.VoltageV.HasValue)
                                    parsed.VoltageV = lastTableSpec.VoltageV;
                                if (parsed.Category == "lighting" && !string.IsNullOrEmpty(lastTableSpec.Category))
                                    parsed.Category = lastTableSpec.Category;
                            }
                            if (parsed.Watt.HasValue || parsed.Va.HasValue) lastTableSpec = parsed;
                            extracted.Add(parsed);
                        }
                    }
                }

                // B. Collect symbols & texts first (from scopeEnts + selection geometry)
                List<double[]> legendAnchorBoxes = new List<double[]>();
                for (int i = 0; i < scopeEnts.Count; i++)
                {
                    Entity ent = scopeEnts[i];
                    if (ent is Line || ent is Polyline)
                    {
                        CollectLegendGridSegmentsFromEntity(ent, Matrix3d.Identity, gridSegs);
                        if (!IsGenericNonFixtureLayerName(ent.Layer))
                        {
                            try
                            {
                                Extents3d exL = ent.GeometricExtents;
                                if (IsFiniteBounds(exL))
                                {
                                    double spL = Math.Max(exL.MaxPoint.X - exL.MinPoint.X, exL.MaxPoint.Y - exL.MinPoint.Y);
                                    if (spL > 1e-4)
                                    {
                                        looseIconEnts.Add(new LegendLooseIconEntity
                                        {
                                            Layer = ent.Layer.Trim(),
                                            Cx = (exL.MinPoint.X + exL.MaxPoint.X) * 0.5,
                                            Cy = (exL.MinPoint.Y + exL.MaxPoint.Y) * 0.5,
                                            Span = spL,
                                            IsRichShape = (ent is Polyline)
                                        });
                                    }
                                }
                            }
                            catch (System.Exception __swallowed16) { CadDiagnosticLog.Warn("CadProjectLegendDb:L2204", __swallowed16); }
                        }
                        continue;
                    }
                    if (ent is Circle || ent is Arc || ent is Hatch)
                    {
                        if (!IsGenericNonFixtureLayerName(ent.Layer))
                        {
                            try
                            {
                                Extents3d exC = ent.GeometricExtents;
                                if (IsFiniteBounds(exC))
                                {
                                    double spC = Math.Max(exC.MaxPoint.X - exC.MinPoint.X, exC.MaxPoint.Y - exC.MinPoint.Y);
                                    if (spC > 1e-4)
                                    {
                                        looseIconEnts.Add(new LegendLooseIconEntity
                                        {
                                            Layer = ent.Layer.Trim(),
                                            Cx = (exC.MinPoint.X + exC.MaxPoint.X) * 0.5,
                                            Cy = (exC.MinPoint.Y + exC.MaxPoint.Y) * 0.5,
                                            Span = spC,
                                            IsRichShape = true
                                        });
                                    }
                                }
                            }
                            catch (System.Exception __swallowed17) { CadDiagnosticLog.Warn("CadProjectLegendDb:L2231", __swallowed17); }
                        }
                        continue;
                    }
                    if (ent is DBText || ent is MText)
                    {
                        string txt = ExtractLegendEntityText(ent);
                        if (string.IsNullOrWhiteSpace(txt)) continue;
                        Extents3d ex;
                        try { ex = ent.GeometricExtents; } catch { continue; }
                        if (!IsFiniteBounds(ex)) continue;
                        double h = Math.Max(1e-3, ex.MaxPoint.Y - ex.MinPoint.Y);
                        if (ent is DBText) h = Math.Max(h, ((DBText)ent).Height);
                        else if (ent is MText) h = Math.Max(h, ((MText)ent).TextHeight);
                        texts.Add(new LegendCandidateText
                        {
                            Text = txt,
                            Cx = (ex.MinPoint.X + ex.MaxPoint.X) * 0.5,
                            Cy = (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5,
                            MinX = ex.MinPoint.X,
                            MinY = ex.MinPoint.Y,
                            MaxX = ex.MaxPoint.X,
                            MaxY = ex.MaxPoint.Y,
                            Height = h
                        });
                        if (!fromSelectionOnly && IsLegendAnchorHintText(txt))
                        {
                            double tw = Math.Max(h * 5.0, ex.MaxPoint.X - ex.MinPoint.X);
                            double padX = Math.Max(tw * 6.0, h * 120.0);
                            double padY = Math.Max(tw * 4.0, h * 150.0);
                            AddOrMergeLegendAnchorBox(legendAnchorBoxes, ex.MinPoint.X - padX, ex.MinPoint.Y - padY, ex.MaxPoint.X + padX, ex.MaxPoint.Y + padY);
                        }
                    }
                    else if (ent is BlockReference)
                    {
                        BlockReference br = (BlockReference)ent;
                        string bn = ResolveBlockName(tr, br);
                        if (string.IsNullOrEmpty(bn) || IsSystemBlockName(bn) || IsCircuitTerminatorArrowBlock(bn)) continue;

                        if (IsLegendContainerBlockName(bn) || (fromSelectionOnly && IsAnonymousBlockName(bn)))
                        {
                            ObjectId defId = GetBlockDefinitionId(br);
                            if (!defId.IsNull)
                            {
                                BlockTableRecord subBtr = tr.GetObject(defId, OpenMode.ForRead) as BlockTableRecord;
                                if (subBtr != null)
                                    CollectLegendPrimitivesRecursive(tr, subBtr, br.BlockTransform, 1, false, hiddenMap, symbols, texts, gridSegs, looseIconEnts);
                            }
                        }
                        else if (!IsAnonymousBlockName(bn) && !IsPanelOrFrameBlockName(bn))
                        {
                            int curC = 0;
                            modelBlockFreq.TryGetValue(bn, out curC);
                            modelBlockFreq[bn] = curC + 1;
                            CollectBlockDefLayerSignatures(tr, bt, br, bn, blockLayerSigs, defLayerCache);

                            Extents3d ex;
                            try { ex = br.GeometricExtents; } catch { continue; }
                            if (!IsFiniteBounds(ex)) continue;
                            double sp = Math.Max(ex.MaxPoint.X - ex.MinPoint.X, ex.MaxPoint.Y - ex.MinPoint.Y);
                            if (sp <= 1e-4) continue;
                            symbols.Add(new LegendCandidateSymbol
                            {
                                BlockName = bn,
                                Cx = (ex.MinPoint.X + ex.MaxPoint.X) * 0.5,
                                Cy = (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5,
                                MinX = ex.MinPoint.X,
                                MinY = ex.MinPoint.Y,
                                MaxX = ex.MaxPoint.X,
                                MaxY = ex.MaxPoint.Y,
                                Span = sp
                            });
                        }
                    }
                }

                // Pass 2: On large full-drawing scans (>3,500 curves), only open Lines/Polylines/Circles/Arcs/Hatches
                // that fall inside detected Legend anchor ROIs (never calling GeometricExtents on 50k+ road/site lines).
                if (!fromSelectionOnly && deferredCurveOrHatchIds.Count > 0)
                {
                    bool filterByRoi = deferredCurveOrHatchIds.Count > 3500;
                    if (!filterByRoi || legendAnchorBoxes.Count > 0)
                    {
                        for (int di = 0; di < deferredCurveOrHatchIds.Count; di++)
                        {
                            ObjectId mid = deferredCurveOrHatchIds[di];
                            Entity ent = tr.GetObject(mid, OpenMode.ForRead) as Entity;
                            if (ent == null || ent.IsErased || IsLegendOrHighlightLayer(ent.Layer) || IsAiAnnotationLayer(ent.Layer)) continue;
                            if (visibleOnly && !IsEntityVisible(ent, hiddenMap)) continue;
                            if (filterByRoi && !IsEntitySampleNearAnyBox(ent, legendAnchorBoxes)) continue;

                            if (ent is Line || ent is Polyline)
                            {
                                if (gridSegs.Count < 15000)
                                    CollectLegendGridSegmentsFromEntity(ent, Matrix3d.Identity, gridSegs);
                                if (!IsGenericNonFixtureLayerName(ent.Layer) && looseIconEnts.Count < 12000)
                                {
                                    try
                                    {
                                        Extents3d exL = ent.GeometricExtents;
                                        if (IsFiniteBounds(exL))
                                        {
                                            double spL = Math.Max(exL.MaxPoint.X - exL.MinPoint.X, exL.MaxPoint.Y - exL.MinPoint.Y);
                                            if (spL > 1e-4)
                                            {
                                                looseIconEnts.Add(new LegendLooseIconEntity
                                                {
                                                    Layer = ent.Layer.Trim(),
                                                    Cx = (exL.MinPoint.X + exL.MaxPoint.X) * 0.5,
                                                    Cy = (exL.MinPoint.Y + exL.MaxPoint.Y) * 0.5,
                                                    Span = spL,
                                                    IsRichShape = (ent is Polyline)
                                                });
                                            }
                                        }
                                    }
                                    catch (System.Exception __swallowed16b) { CadDiagnosticLog.Warn("CadProjectLegendDb:L2204b", __swallowed16b); }
                                }
                            }
                            else if ((ent is Circle || ent is Arc || ent is Hatch) && !IsGenericNonFixtureLayerName(ent.Layer) && looseIconEnts.Count < 12000)
                            {
                                try
                                {
                                    Extents3d exC = ent.GeometricExtents;
                                    if (IsFiniteBounds(exC))
                                    {
                                        double spC = Math.Max(exC.MaxPoint.X - exC.MinPoint.X, exC.MaxPoint.Y - exC.MinPoint.Y);
                                        if (spC > 1e-4)
                                        {
                                            looseIconEnts.Add(new LegendLooseIconEntity
                                            {
                                                Layer = ent.Layer.Trim(),
                                                Cx = (exC.MinPoint.X + exC.MaxPoint.X) * 0.5,
                                                Cy = (exC.MinPoint.Y + exC.MaxPoint.Y) * 0.5,
                                                Span = spC,
                                                IsRichShape = true
                                            });
                                        }
                                    }
                                }
                                catch (System.Exception __swallowed17b) { CadDiagnosticLog.Warn("CadProjectLegendDb:L2231b", __swallowed17b); }
                            }
                        }
                    }
                }
                if (fromSelectionOnly)
                {
                    foreach (ObjectId mid in ms)
                    {
                        if (mid.IsErased) continue;
                        Entity mEnt = tr.GetObject(mid, OpenMode.ForRead) as Entity;
                        BlockReference mBr = mEnt as BlockReference;
                        if (mBr == null || mEnt.IsErased || IsLegendOrHighlightLayer(mEnt.Layer) || IsAiAnnotationLayer(mEnt.Layer)) continue;
                        string mbn = ResolveBlockName(tr, mBr);
                        if (string.IsNullOrEmpty(mbn) || IsAnonymousBlockName(mbn) || IsSystemBlockName(mbn) ||
                            IsPanelOrFrameBlockName(mbn) || IsCircuitTerminatorArrowBlock(mbn)) continue;
                        int curM = 0;
                        modelBlockFreq.TryGetValue(mbn, out curM);
                        modelBlockFreq[mbn] = curM + 1;
                        CollectBlockDefLayerSignatures(tr, bt, mBr, mbn, blockLayerSigs, defLayerCache);
                    }
                }
                tr.Commit();
            }

            candidateSymbolsCount = symbols.Count;
            candidateTextsCount = texts.Count;
            if (symbols.Count == 0 || texts.Count == 0) return extracted;

            // Compute median symbol span to normalize column X tolerance & row-band Y matching
            List<double> spans = new List<double>();
            for (int i = 0; i < symbols.Count; i++) spans.Add(symbols[i].Span);
            spans.Sort();
            double medSpan = spans[spans.Count / 2];
            double colXTol = Math.Max(1e-3, medSpan * 1.4);

            // A2. Grid-line aware multi-column Legend extractor (handles tag/symbol/title/spec/qty/photo grids cleanly)
            if (gridSegs.Count >= 6)
            {
                HashSet<string> gridMatchedNames;
                List<ProjectLegendSpecItem> gridExtracted = TryExtractGridTableLegend(
                    symbols, texts, gridSegs, modelBlockFreq, looseIconEnts, blockLayerSigs, medSpan, fromSelectionOnly, srcTag, out gridMatchedNames);
                // Re-pass placed ModelSpace frequencies only if grid extraction succeeded cleanly
                if (gridExtracted.Count >= 2 || (fromSelectionOnly && gridExtracted.Count >= 1))
                {
                    Dictionary<string, ProjectLegendSpecItem> gridMap = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);
                    for (int gi = 0; gi < extracted.Count; gi++)
                        gridMap[extracted[gi].BlockName] = extracted[gi];
                    for (int gi = 0; gi < gridExtracted.Count; gi++)
                    {
                        ProjectLegendSpecItem gItem = gridExtracted[gi];
                        ProjectLegendSpecItem prev;
                        if (!gridMap.TryGetValue(gItem.BlockName, out prev) ||
                            (!prev.Watt.HasValue && gItem.Watt.HasValue) ||
                            (gItem.Watt.HasValue == prev.Watt.HasValue && gItem.Description.Length > prev.Description.Length))
                        {
                            gridMap[gItem.BlockName] = gItem;
                        }
                    }
                    extracted = new List<ProjectLegendSpecItem>(gridMap.Values);
                    extracted.Sort(delegate(ProjectLegendSpecItem a, ProjectLegendSpecItem b)
                    {
                        return string.Compare(a.BlockName, b.BlockName, StringComparison.OrdinalIgnoreCase);
                    });
                    return extracted;
                }
            }

            // Detect Legend region headers & explicit SYMBOL <-> DESCRIPTION pairs
            List<Point2d> legendHeaderPts = new List<Point2d>();
            List<LegendCandidateText> symHdrs = new List<LegendCandidateText>();
            List<LegendCandidateText> descHdrs = new List<LegendCandidateText>();
            for (int i = 0; i < texts.Count; i++)
            {
                string raw = Regex.Replace(texts[i].Text ?? "", @"[%%UuOo:\.\-]+", " ").Trim();
                string tu = Regex.Replace(raw.ToUpperInvariant(), @"\s+", " ").Trim();
                if (tu == "SYMBOL" || tu == "SYMBOLS" || tu == "الرمز" || tu == "رمز")
                {
                    symHdrs.Add(texts[i]);
                    legendHeaderPts.Add(new Point2d(texts[i].Cx, texts[i].Cy));
                }
                else if (tu == "DESCRIPTION" || tu == "DESCRIPTIONS" || tu == "الوصف" || tu == "الوصف الهندسي")
                {
                    descHdrs.Add(texts[i]);
                    legendHeaderPts.Add(new Point2d(texts[i].Cx, texts[i].Cy));
                }
                else if (tu.Contains("LEGEND") || tu.Contains("جدول الرموز") ||
                         tu.Contains("مفاتيح") || tu.Contains("LUMINAIRE SCHEDULE"))
                {
                    legendHeaderPts.Add(new Point2d(texts[i].Cx, texts[i].Cy));
                }
            }

            List<LegendHeaderPair> headerPairs = new List<LegendHeaderPair>();
            for (int si = 0; si < symHdrs.Count; si++)
            {
                LegendCandidateText sh = symHdrs[si];
                LegendCandidateText bestDh = null;
                double bestDx = double.MaxValue;
                for (int di = 0; di < descHdrs.Count; di++)
                {
                    LegendCandidateText dh = descHdrs[di];
                    if (Math.Abs(dh.Cy - sh.Cy) > Math.Max(medSpan * 3.0, Math.Max(sh.Height, dh.Height) * 4.0)) continue;
                    double dx = Math.Abs(dh.Cx - sh.Cx);
                    if (dx < medSpan * 40.0 && dx < bestDx)
                    {
                        bestDx = dx;
                        bestDh = dh;
                    }
                }
                if (bestDh != null)
                {
                    headerPairs.Add(new LegendHeaderPair
                    {
                        SymHdr = sh,
                        DescHdr = bestDh,
                        DescOnLeft = (bestDh.Cx < sh.Cx)
                    });
                }
            }

            // Cluster symbols into vertical X buckets, keeping same-X Legend columns unified
            symbols.Sort(delegate(LegendCandidateSymbol a, LegendCandidateSymbol b)
            {
                int cx = a.Cx.CompareTo(b.Cx);
                return cx != 0 ? cx : b.Cy.CompareTo(a.Cy);
            });

            List<List<LegendCandidateSymbol>> xBuckets = new List<List<LegendCandidateSymbol>>();
            for (int i = 0; i < symbols.Count; i++)
            {
                LegendCandidateSymbol s = symbols[i];
                int bestBi = -1;
                double bestDx = double.MaxValue;
                for (int ci = xBuckets.Count - 1; ci >= 0; ci--)
                {
                    List<LegendCandidateSymbol> bucket = xBuckets[ci];
                    double dx = Math.Abs(s.Cx - bucket[0].Cx);
                    if (dx <= colXTol && dx < bestDx)
                    {
                        bestDx = dx;
                        bestBi = ci;
                    }
                }
                if (bestBi >= 0) xBuckets[bestBi].Add(s);
                else xBuckets.Add(new List<LegendCandidateSymbol> { s });
            }

            List<LegendColumnRun> runs = new List<LegendColumnRun>();
            for (int bi = 0; bi < xBuckets.Count; bi++)
            {
                List<LegendCandidateSymbol> bucket = xBuckets[bi];
                bucket.Sort(delegate(LegendCandidateSymbol a, LegendCandidateSymbol b) { return b.Cy.CompareTo(a.Cy); });
                if (bucket.Count == 0) continue;

                // Estimate tight local vertical step from positive gaps <= 6*medSpan
                List<double> tightGaps = new List<double>();
                for (int ri = 1; ri < bucket.Count; ri++)
                {
                    double dg = bucket[ri - 1].Cy - bucket[ri].Cy;
                    if (dg > medSpan * 0.3 && dg <= medSpan * 6.0) tightGaps.Add(dg);
                }
                double localStep = medSpan * 2.2;
                if (tightGaps.Count > 0)
                {
                    tightGaps.Sort();
                    localStep = tightGaps[tightGaps.Count / 2];
                }
                double splitGap = Math.Max(medSpan * 8.0, localStep * 4.5);

                List<List<LegendCandidateSymbol>> rawRuns = new List<List<LegendCandidateSymbol>>();
                List<LegendCandidateSymbol> curRun = new List<LegendCandidateSymbol> { bucket[0] };
                for (int ri = 1; ri < bucket.Count; ri++)
                {
                    double dg = bucket[ri - 1].Cy - bucket[ri].Cy;
                    if (dg > splitGap)
                    {
                        rawRuns.Add(curRun);
                        curRun = new List<LegendCandidateSymbol>();
                    }
                    curRun.Add(bucket[ri]);
                }
                if (curRun.Count > 0) rawRuns.Add(curRun);

                for (int rIdx = 0; rIdx < rawRuns.Count; rIdx++)
                {
                    List<LegendCandidateSymbol> rawSymList = rawRuns[rIdx];
                    double sumCx = 0.0, runMinX = double.MaxValue, runMaxX = double.MinValue;
                    double runMinY = double.MaxValue, runMaxY = double.MinValue;
                    for (int ri = 0; ri < rawSymList.Count; ri++)
                    {
                        sumCx += rawSymList[ri].Cx;
                        if (rawSymList[ri].MinX < runMinX) runMinX = rawSymList[ri].MinX;
                        if (rawSymList[ri].MaxX > runMaxX) runMaxX = rawSymList[ri].MaxX;
                        if (rawSymList[ri].MinY < runMinY) runMinY = rawSymList[ri].MinY;
                        if (rawSymList[ri].MaxY > runMaxY) runMaxY = rawSymList[ri].MaxY;
                    }
                    runs.Add(new LegendColumnRun
                    {
                        RawSymbols = rawSymList,
                        Rows = new List<LegendCandidateSymbol>(),
                        DistinctNamesCount = 0,
                        AvgCx = sumCx / rawSymList.Count,
                        MinX = runMinX,
                        MaxX = runMaxX,
                        MinY = runMinY,
                        MaxY = runMaxY,
                        TypRowStep = medSpan * 2.2
                    });
                }
            }

            // Merge contiguous Y-overlapping runs sharing almost identical X-axis (e.g. D1/D3 at 228446.69 and APP/DD at 228446.78)
            runs.Sort(delegate(LegendColumnRun a, LegendColumnRun b) { return a.AvgCx.CompareTo(b.AvgCx); });
            double mergeSameColXTol = Math.Max(colXTol * 1.35, medSpan * 1.8);
            double mergeGapY = Math.Max(medSpan * 8.0, medSpan * 2.2 * 4.5);
            List<LegendColumnRun> mergedRuns = new List<LegendColumnRun>();
            for (int ri = 0; ri < runs.Count; ri++)
            {
                LegendColumnRun cur = runs[ri];
                LegendColumnRun target = null;
                for (int mi = mergedRuns.Count - 1; mi >= 0; mi--)
                {
                    LegendColumnRun prev = mergedRuns[mi];
                    if (Math.Abs(cur.AvgCx - prev.AvgCx) <= mergeSameColXTol &&
                        !(cur.MaxY < prev.MinY - mergeGapY || cur.MinY > prev.MaxY + mergeGapY))
                    {
                        target = prev;
                        break;
                    }
                }
                if (target != null)
                {
                    target.RawSymbols.AddRange(cur.RawSymbols);
                    target.MinX = Math.Min(target.MinX, cur.MinX);
                    target.MaxX = Math.Max(target.MaxX, cur.MaxX);
                    target.MinY = Math.Min(target.MinY, cur.MinY);
                    target.MaxY = Math.Max(target.MaxY, cur.MaxY);
                    double sCx = 0.0;
                    for (int k = 0; k < target.RawSymbols.Count; k++) sCx += target.RawSymbols[k].Cx;
                    target.AvgCx = sCx / target.RawSymbols.Count;
                }
                else
                {
                    mergedRuns.Add(cur);
                }
            }

            // Finalize deduplicated rows & spacing on each merged vertical column run
            List<LegendColumnRun> finalRuns = new List<LegendColumnRun>();
            for (int ri = 0; ri < mergedRuns.Count; ri++)
            {
                LegendColumnRun run = mergedRuns[ri];
                List<LegendCandidateSymbol> rawSymList = run.RawSymbols;
                rawSymList.Sort(delegate(LegendCandidateSymbol a, LegendCandidateSymbol b) { return b.Cy.CompareTo(a.Cy); });

                List<List<LegendCandidateSymbol>> sameYGroups = new List<List<LegendCandidateSymbol>>();
                for (int si = 0; si < rawSymList.Count; si++)
                {
                    LegendCandidateSymbol sym = rawSymList[si];
                    if (sameYGroups.Count > 0 &&
                        Math.Abs(sameYGroups[sameYGroups.Count - 1][0].Cy - sym.Cy) <= medSpan * 0.30)
                    {
                        sameYGroups[sameYGroups.Count - 1].Add(sym);
                    }
                    else
                    {
                        sameYGroups.Add(new List<LegendCandidateSymbol> { sym });
                    }
                }

                List<LegendCandidateSymbol> rows = new List<LegendCandidateSymbol>();
                HashSet<string> distinctNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int gi = 0; gi < sameYGroups.Count; gi++)
                {
                    List<LegendCandidateSymbol> grp = sameYGroups[gi];
                    LegendCandidateSymbol chosen = grp[0];
                    if (grp.Count > 1)
                    {
                        LegendCandidateSymbol textMatched = null;
                        for (int ti = 0; ti < texts.Count && textMatched == null; ti++)
                        {
                            LegendCandidateText tx = texts[ti];
                            if (Math.Abs(tx.Cy - grp[0].Cy) > medSpan * 0.55) continue;
                            if (tx.Cx < grp[0].MinX - medSpan * 2.5 || tx.Cx > grp[0].MaxX + medSpan * 3.0) continue;
                            if (!IsLegendCodeTagToken(tx.Text)) continue;
                            for (int k = 0; k < grp.Count; k++)
                            {
                                if (string.Equals(grp[k].BlockName, tx.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                                {
                                    textMatched = grp[k];
                                    break;
                                }
                            }
                        }
                        if (textMatched != null)
                        {
                            chosen = textMatched;
                        }
                        else
                        {
                            for (int k = 0; k < grp.Count; k++)
                            {
                                if (!distinctNames.Contains(grp[k].BlockName))
                                {
                                    chosen = grp[k];
                                    break;
                                }
                            }
                        }
                    }
                    rows.Add(chosen);
                    distinctNames.Add(chosen.BlockName);
                }

                if (!fromSelectionOnly && (rows.Count < 2 || distinctNames.Count < 2))
                    continue;

                double sumCx = 0.0, rMinX = double.MaxValue, rMaxX = double.MinValue;
                double rMinY = double.MaxValue, rMaxY = double.MinValue;
                for (int si = 0; si < rows.Count; si++)
                {
                    sumCx += rows[si].Cx;
                    if (rows[si].MinX < rMinX) rMinX = rows[si].MinX;
                    if (rows[si].MaxX > rMaxX) rMaxX = rows[si].MaxX;
                    if (rows[si].MinY < rMinY) rMinY = rows[si].MinY;
                    if (rows[si].MaxY > rMaxY) rMaxY = rows[si].MaxY;
                }

                double typStep = medSpan * 2.2;
                if (rows.Count >= 2)
                {
                    List<double> gaps = new List<double>();
                    for (int si = 1; si < rows.Count; si++)
                    {
                        double dg = rows[si - 1].Cy - rows[si].Cy;
                        if (dg > medSpan * 0.3 && dg < medSpan * 15.0) gaps.Add(dg);
                    }
                    if (gaps.Count > 0)
                    {
                        gaps.Sort();
                        typStep = gaps[gaps.Count / 2];
                    }
                }

                run.Rows = rows;
                run.DistinctNamesCount = distinctNames.Count;
                run.AvgCx = sumCx / rows.Count;
                run.MinX = rMinX;
                run.MaxX = rMaxX;
                run.MinY = rMinY;
                run.MaxY = rMaxY;
                run.TypRowStep = typStep;
                finalRuns.Add(run);
            }
            runs = finalRuns;

            // Group side-by-side vertical runs overlapping in Y into unified LegendTableGroups
            runs.Sort(delegate(LegendColumnRun a, LegendColumnRun b) { return a.AvgCx.CompareTo(b.AvgCx); });
            List<LegendTableGroup> tableGroups = new List<LegendTableGroup>();
            bool[] runAssigned = new bool[runs.Count];
            for (int i = 0; i < runs.Count; i++)
            {
                if (runAssigned[i]) continue;
                LegendColumnRun seed = runs[i];
                LegendTableGroup grp = new LegendTableGroup();
                grp.Runs.Add(seed);
                runAssigned[i] = true;

                double gMinY = seed.MinY, gMaxY = seed.MaxY, gLastCx = seed.AvgCx, gTypStep = seed.TypRowStep;
                double yPad = Math.Max(medSpan * 6.0, gTypStep * 3.0);
                double maxColPitch = Math.Max(medSpan * 45.0, gTypStep * 25.0);

                for (int j = i + 1; j < runs.Count; j++)
                {
                    if (runAssigned[j]) continue;
                    LegendColumnRun cand = runs[j];
                    if (cand.AvgCx - gLastCx > maxColPitch) continue;
                    bool yOverlaps = !(cand.MaxY < gMinY - yPad || cand.MinY > gMaxY + yPad);
                    if (yOverlaps)
                    {
                        grp.Runs.Add(cand);
                        runAssigned[j] = true;
                        gMinY = Math.Min(gMinY, cand.MinY);
                        gMaxY = Math.Max(gMaxY, cand.MaxY);
                        gLastCx = cand.AvgCx;
                    }
                }
                grp.Runs.Sort(delegate(LegendColumnRun a, LegendColumnRun b) { return a.AvgCx.CompareTo(b.AvgCx); });

                double tMinX = double.MaxValue, tMaxX = double.MinValue, tMinY = double.MaxValue, tMaxY = double.MinValue, maxTyp = 0.0;
                for (int k = 0; k < grp.Runs.Count; k++)
                {
                    if (grp.Runs[k].MinX < tMinX) tMinX = grp.Runs[k].MinX;
                    if (grp.Runs[k].MaxX > tMaxX) tMaxX = grp.Runs[k].MaxX;
                    if (grp.Runs[k].MinY < tMinY) tMinY = grp.Runs[k].MinY;
                    if (grp.Runs[k].MaxY > tMaxY) tMaxY = grp.Runs[k].MaxY;
                    if (grp.Runs[k].TypRowStep > maxTyp) maxTyp = grp.Runs[k].TypRowStep;
                }
                grp.MinX = tMinX; grp.MaxX = tMaxX; grp.MinY = tMinY; grp.MaxY = tMaxY;
                grp.TypRowStep = Math.Max(medSpan * 1.5, maxTyp);

                // Check if any Legend header or SYMBOL/DESCRIPTION pair sits near this table group
                double hdrReachX = Math.Max((tMaxX - tMinX) + medSpan * 30.0, medSpan * 45.0);
                double hdrReachY = Math.Max((tMaxY - tMinY) * 0.65, medSpan * 18.0);
                for (int hi = 0; hi < legendHeaderPts.Count; hi++)
                {
                    Point2d hp = legendHeaderPts[hi];
                    if (hp.X >= tMinX - medSpan * 15.0 && hp.X <= tMaxX + hdrReachX &&
                        hp.Y >= tMinY - medSpan * 6.0 && hp.Y <= tMaxY + hdrReachY)
                    {
                        grp.NearHeader = true;
                        break;
                    }
                }
                for (int pi = 0; pi < headerPairs.Count; pi++)
                {
                    LegendHeaderPair hp = headerPairs[pi];
                    double hx = hp.SymHdr.Cx, hy = hp.SymHdr.Cy;
                    if (hx >= tMinX - medSpan * 15.0 && hx <= tMaxX + hdrReachX &&
                        hy >= tMinY - medSpan * 6.0 && hy <= tMaxY + hdrReachY)
                    {
                        grp.HeaderPair = hp;
                        grp.NearHeader = true;
                        break;
                    }
                }
                tableGroups.Add(grp);
            }

            // Decide unified reading direction per LegendTableGroup and extract bounded rows
            Dictionary<string, ProjectLegendSpecItem> bestByBlock = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);
            foreach (ProjectLegendSpecItem nt in extracted)
            {
                if (!string.IsNullOrEmpty(nt.BlockName)) bestByBlock[nt.BlockName] = nt;
            }

            List<LegendGroupExtraction> groupExtractions = new List<LegendGroupExtraction>();
            bool anyHeaderSpecTable = false;

            for (int gi = 0; gi < tableGroups.Count; gi++)
            {
                LegendTableGroup grp = tableGroups[gi];
                double typRowStep = grp.TypRowStep;
                double singleReachX = Math.Max(medSpan * 45.0, typRowStep * 25.0);
                double colReachX = singleReachX;
                if (grp.Runs.Count >= 2)
                {
                    double minPitch = double.MaxValue;
                    for (int ci = 1; ci < grp.Runs.Count; ci++)
                    {
                        double p = grp.Runs[ci].AvgCx - grp.Runs[ci - 1].AvgCx;
                        if (p > medSpan && p < minPitch) minPitch = p;
                    }
                    if (minPitch < double.MaxValue)
                        colReachX = Math.Max(minPitch * 1.15, Math.Max(medSpan * 15.0, typRowStep * 10.0));
                }

                // Determine reading direction: HeaderPair takes priority, otherwise bounded exterior-weighted voting
                bool descOnLeft = false;
                if (grp.HeaderPair != null)
                {
                    descOnLeft = grp.HeaderPair.DescOnLeft;
                }
                else
                {
                    double ltrScore = 0.0;
                    double rtlScore = 0.0;
                    for (int ci = 0; ci < grp.Runs.Count; ci++)
                    {
                        LegendColumnRun run = grp.Runs[ci];
                        double nextBoundaryX = (ci + 1 < grp.Runs.Count)
                            ? (grp.Runs[ci + 1].AvgCx - medSpan * 0.25)
                            : (run.AvgCx + colReachX);
                        double prevBoundaryX = (ci > 0)
                            ? (grp.Runs[ci - 1].AvgCx + medSpan * 0.25)
                            : (run.AvgCx - colReachX);
                        double bandY = Math.Max(medSpan * 1.1, run.TypRowStep * 0.55);

                        for (int ri = 0; ri < run.Rows.Count; ri++)
                        {
                            LegendCandidateSymbol sym = run.Rows[ri];
                            for (int ti = 0; ti < texts.Count; ti++)
                            {
                                LegendCandidateText tx = texts[ti];
                                if (Math.Abs(tx.Cy - sym.Cy) > bandY) continue;
                                if (tx.Text.Length < 4 || IsCircuitTagOrFloorNoteNoise(tx.Text)) continue;
                                double wt = HasEngineeringSpecSignal(tx.Text) ? 2.5 : 0.5;
                                if (tx.Cx > run.AvgCx + medSpan * 0.25 && tx.MinX >= run.AvgCx && tx.MinX < nextBoundaryX && tx.Cx <= run.AvgCx + colReachX)
                                {
                                    double extBonus = (ci == 0 && grp.Runs.Count > 1) ? 1.5 : (ci == grp.Runs.Count - 1 ? 2.0 : 1.0);
                                    ltrScore += wt * extBonus;
                                }
                                else if (tx.Cx < run.AvgCx - medSpan * 0.25 && tx.MaxX <= run.AvgCx && tx.MaxX > prevBoundaryX && tx.Cx >= run.AvgCx - colReachX)
                                {
                                    double extBonus = (ci == 0 ? 2.0 : 1.0);
                                    rtlScore += wt * extBonus;
                                }
                            }
                        }
                    }
                    descOnLeft = rtlScore > ltrScore;
                }

                List<ProjectLegendSpecItem> groupItems = new List<ProjectLegendSpecItem>();
                int specRowsCount = 0;
                int wattBearingCount = 0;

                for (int ci = 0; ci < grp.Runs.Count; ci++)
                {
                    LegendColumnRun run = grp.Runs[ci];
                    List<LegendCandidateSymbol> rows = run.Rows;
                    double nextBoundaryX = (ci + 1 < grp.Runs.Count)
                        ? (grp.Runs[ci + 1].AvgCx - medSpan * 0.25)
                        : (run.AvgCx + colReachX);
                    double prevBoundaryX = (ci > 0)
                        ? (grp.Runs[ci - 1].AvgCx + medSpan * 0.25)
                        : (run.AvgCx - colReachX);

                    // Detect main description column left/right anchor X so short Legend tags (e.g. D1, W3, F1) separate cleanly
                    List<double> longTextEdges = new List<double>();
                    for (int ri = 0; ri < rows.Count; ri++)
                    {
                        LegendCandidateSymbol sym = rows[ri];
                        double ubY = (ri > 0 && (rows[ri - 1].Cy - sym.Cy) <= run.TypRowStep * 2.2)
                            ? (rows[ri - 1].Cy + sym.Cy) * 0.5
                            : (sym.Cy + Math.Max(medSpan * 0.75, run.TypRowStep * 0.55));
                        double lbY = (ri + 1 < rows.Count && (sym.Cy - rows[ri + 1].Cy) <= run.TypRowStep * 2.2)
                            ? (sym.Cy + rows[ri + 1].Cy) * 0.5
                            : (sym.Cy - Math.Max(medSpan * 0.75, run.TypRowStep * 0.55));

                        for (int ti = 0; ti < texts.Count; ti++)
                        {
                            LegendCandidateText tx = texts[ti];
                            if (tx.Cy > ubY || tx.Cy < lbY) continue;
                            if (tx.Text.Length <= 7) continue;
                            if (descOnLeft)
                            {
                                if (tx.Cx < sym.Cx - medSpan * 0.10 && tx.MaxX > prevBoundaryX && tx.MaxX >= sym.Cx - colReachX)
                                    longTextEdges.Add(tx.MaxX);
                            }
                            else
                            {
                                if (tx.Cx > sym.Cx + medSpan * 0.10 && tx.MinX < nextBoundaryX && tx.MinX <= sym.Cx + colReachX)
                                    longTextEdges.Add(tx.MinX);
                            }
                        }
                    }
                    double? mainDescEdgeX = null;
                    if (longTextEdges.Count > 0)
                    {
                        longTextEdges.Sort();
                        mainDescEdgeX = longTextEdges[longTextEdges.Count / 2];
                    }

                    ProjectLegendSpecItem lastSpec = null;
                    double openEdgeBand = Math.Max(medSpan * 0.65, run.TypRowStep * 0.45);
                    for (int ri = 0; ri < rows.Count; ri++)
                    {
                        LegendCandidateSymbol sym = rows[ri];
                        double upperBoundY = (ri > 0 && (rows[ri - 1].Cy - sym.Cy) <= run.TypRowStep * 2.2)
                            ? (rows[ri - 1].Cy + sym.Cy) * 0.5
                            : (sym.Cy + openEdgeBand);
                        double lowerBoundY = (ri + 1 < rows.Count && (sym.Cy - rows[ri + 1].Cy) <= run.TypRowStep * 2.2)
                            ? (sym.Cy + rows[ri + 1].Cy) * 0.5
                            : (sym.Cy - openEdgeBand);

                        List<LegendCandidateText> descTexts = new List<LegendCandidateText>();
                        List<LegendCandidateText> tagTexts = new List<LegendCandidateText>();

                        for (int ti = 0; ti < texts.Count; ti++)
                        {
                            LegendCandidateText tx = texts[ti];
                            if (tx.Cy > upperBoundY || tx.Cy < lowerBoundY) continue;

                            if (descOnLeft)
                            {
                                if (tx.Cx > sym.Cx + medSpan * 0.15) continue;
                                if (ci > 0 && tx.MaxX <= prevBoundaryX) continue;
                                if (tx.MaxX < sym.MinX - colReachX) continue;
                            }
                            else
                            {
                                if (tx.Cx < sym.Cx - medSpan * 0.05) continue;
                                if (ci + 1 < grp.Runs.Count && tx.MinX >= nextBoundaryX) continue;
                                if (tx.MinX > sym.MaxX + colReachX) continue;
                                if (tx.Cx <= run.AvgCx + medSpan * 0.05 && tx.MinX < run.AvgCx) continue;
                            }

                            string tu = tx.Text.ToUpperInvariant();
                            if (tu == "SYMBOL" || tu == "SYMBOLS" || tu == "DESCRIPTION" || tu == "LEGEND" ||
                                tu == "الرمز" || tu == "الوصف" || tu.Contains("%%ULEGEND"))
                                continue;

                            bool isTag = IsLegendCodeTagToken(tx.Text) && mainDescEdgeX.HasValue &&
                                (descOnLeft ? (tx.MinX > mainDescEdgeX.Value + medSpan * 0.12)
                                            : (tx.MaxX <= mainDescEdgeX.Value + medSpan * 0.05));
                            if (isTag)
                                tagTexts.Add(tx);
                            else
                                descTexts.Add(tx);
                        }

                        if (descTexts.Count == 0 && tagTexts.Count == 0) continue;

                        descTexts.Sort(delegate(LegendCandidateText a, LegendCandidateText b)
                        {
                            if (Math.Abs(b.Cy - a.Cy) > Math.Min(a.Height, b.Height) * 0.45)
                                return b.Cy.CompareTo(a.Cy);
                            return a.MinX.CompareTo(b.MinX);
                        });
                        tagTexts.Sort(delegate(LegendCandidateText a, LegendCandidateText b) { return b.Cy.CompareTo(a.Cy); });

                        string rowLegendTag = "";
                        for (int tgi = 0; tgi < tagTexts.Count; tgi++)
                        {
                            string candTag = tagTexts[tgi].Text.Trim();
                            if (string.IsNullOrEmpty(rowLegendTag) ||
                                string.Equals(candTag, sym.BlockName, StringComparison.OrdinalIgnoreCase))
                            {
                                rowLegendTag = candTag;
                                if (string.Equals(candTag, sym.BlockName, StringComparison.OrdinalIgnoreCase)) break;
                            }
                        }

                        List<string> parts = new List<string>();
                        for (int pti = 0; pti < descTexts.Count; pti++)
                        {
                            string ptTxt = descTexts[pti].Text;
                            if (string.Equals(ptTxt, sym.BlockName, StringComparison.OrdinalIgnoreCase) && descTexts.Count > 1)
                                continue;
                            parts.Add(ptTxt);
                        }
                        string combinedDesc = Regex.Replace(string.Join(" ", parts.ToArray()), @"\s+", " ").Trim();
                        if (string.IsNullOrWhiteSpace(combinedDesc)) continue;
                        if (!fromSelectionOnly && IsCircuitTagOrFloorNoteNoise(combinedDesc)) continue;

                        ProjectLegendSpecItem parsed = ParseSpecFromLegendDescription(sym.BlockName, combinedDesc, srcTag);
                        parsed.LegendTag = rowLegendTag;

                        if (IsAsAboveReferenceText(combinedDesc) && lastSpec != null)
                        {
                            InheritMissingSpecsFromPrevious(parsed, lastSpec);
                        }

                        if (parsed.Watt.HasValue || parsed.Va.HasValue)
                        {
                            lastSpec = parsed;
                            wattBearingCount++;
                            specRowsCount++;
                        }
                        else if (HasEngineeringSpecSignal(combinedDesc))
                        {
                            specRowsCount++;
                        }
                        groupItems.Add(parsed);
                    }
                }

                if (!fromSelectionOnly)
                {
                    if (groupItems.Count < 2) continue;
                    if (specRowsCount == 0 && !grp.NearHeader) continue;
                    if (!grp.NearHeader && wattBearingCount < 2) continue;
                }

                if (grp.NearHeader && specRowsCount >= 2)
                    anyHeaderSpecTable = true;

                groupExtractions.Add(new LegendGroupExtraction
                {
                    NearHeader = grp.NearHeader,
                    SpecRowsCount = specRowsCount,
                    WattBearingCount = wattBearingCount,
                    Items = groupItems
                });
            }

            for (int gi = 0; gi < groupExtractions.Count; gi++)
            {
                LegendGroupExtraction gx = groupExtractions[gi];
                if (!fromSelectionOnly && anyHeaderSpecTable && !gx.NearHeader && gx.WattBearingCount < 4)
                    continue;

                for (int ri = 0; ri < gx.Items.Count; ri++)
                {
                    ProjectLegendSpecItem item = gx.Items[ri];
                    ProjectLegendSpecItem prev;
                    if (!bestByBlock.TryGetValue(item.BlockName, out prev) ||
                        (!prev.Watt.HasValue && item.Watt.HasValue) ||
                        (item.Watt.HasValue == prev.Watt.HasValue && item.Description.Length > prev.Description.Length && (item.Watt.HasValue || item.Va.HasValue)))
                    {
                        bestByBlock[item.BlockName] = item;
                    }
                }
            }

            extracted = new List<ProjectLegendSpecItem>(bestByBlock.Values);
            extracted.Sort(delegate(ProjectLegendSpecItem a, ProjectLegendSpecItem b)
            {
                return string.Compare(a.BlockName, b.BlockName, StringComparison.OrdinalIgnoreCase);
            });
            return extracted;
        }

        private sealed class LegendHeaderPair
        {
            public LegendCandidateText SymHdr;
            public LegendCandidateText DescHdr;
            public bool DescOnLeft;
        }

        private sealed class LegendColumnRun
        {
            public List<LegendCandidateSymbol> RawSymbols;
            public List<LegendCandidateSymbol> Rows;
            public int DistinctNamesCount;
            public double AvgCx;
            public double MinX;
            public double MaxX;
            public double MinY;
            public double MaxY;
            public double TypRowStep;
        }

        private sealed class LegendTableGroup
        {
            public List<LegendColumnRun> Runs = new List<LegendColumnRun>();
            public double MinX;
            public double MaxX;
            public double MinY;
            public double MaxY;
            public double TypRowStep;
            public bool NearHeader;
            public LegendHeaderPair HeaderPair;
        }

        private sealed class LegendGroupExtraction
        {
            public bool NearHeader;
            public int SpecRowsCount;
            public int WattBearingCount;
            public List<ProjectLegendSpecItem> Items;
        }

        private static void EnsureAutoDrawingLegendExtracted(Document doc, IEnumerable<string> neededBlocks)
        {
            if (doc == null || doc.Database == null || doc.Database.UnmanagedObject == IntPtr.Zero) return;
            Database db = doc.Database;
            IntPtr dbPtr = db.UnmanagedObject;

            lock (s_lastCoordLock)
            {
                EnsureProjectLegendDbLoadedLocked(doc, db);
                if (s_legendAutoExtractedByDb.Contains(dbPtr) || s_legendSuppressAutoExtractByDb.Contains(dbPtr))
                    return;

                Dictionary<string, ProjectLegendSpecItem> cat;
                s_legendCatalogByDb.TryGetValue(dbPtr, out cat);
                if (neededBlocks != null && cat != null && cat.Count > 0)
                {
                    bool allFound = true;
                    foreach (string bn in neededBlocks)
                    {
                        if (string.IsNullOrWhiteSpace(bn) || bn.StartsWith("__", StringComparison.Ordinal)) continue;
                        if (!cat.ContainsKey(bn.Trim())) { allFound = false; break; }
                    }
                    if (allFound) return;
                }
                EnsureDocDestroyedHook();
                s_legendAutoExtractedByDb.Add(dbPtr);
            }

            try
            {
                int nt, cs, ct;
                List<ProjectLegendSpecItem> found = ExtractLegendFromEntities(
                    doc, db, false, true, out nt, out cs, out ct, null);
                if (found != null && found.Count > 0)
                {
                    lock (s_lastCoordLock)
                    {
                        Dictionary<string, ProjectLegendSpecItem> cat;
                        if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat))
                        {
                            cat = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);
                            s_legendCatalogByDb[dbPtr] = cat;
                        }
                        List<string> staleKeys = new List<string>();
                        foreach (KeyValuePair<string, ProjectLegendSpecItem> kv in cat)
                        {
                            if (kv.Value != null &&
                                string.Equals(kv.Value.Source, "drawing_legend", StringComparison.OrdinalIgnoreCase))
                            {
                                staleKeys.Add(kv.Key);
                            }
                        }
                        for (int si = 0; si < staleKeys.Count; si++) cat.Remove(staleKeys[si]);

                        for (int i = 0; i < found.Count; i++)
                        {
                            ProjectLegendSpecItem f = found[i];
                            ProjectLegendSpecItem existing;
                            if (cat.TryGetValue(f.BlockName, out existing) && existing != null &&
                                string.Equals(existing.Source, "user_verified", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            cat[f.BlockName] = CloneLegendSpec(f);
                        }
                        SaveProjectDatabaseToDiskLocked(doc, db);
                    }
                }
            }
            catch (System.Exception __swallowed18) { CadDiagnosticLog.Warn("CadProjectLegendDb:L3121", __swallowed18); }
        }

        private static Dictionary<string, object> ManageProjectLegendDb(Document doc, Dictionary<string, object> args)
        {
            if (doc == null || doc.Database == null)
                return Err("لا يوجد ملف رسم نشط في أوتوكاد.");
            if (args == null) args = new Dictionary<string, object>();

            Database db = doc.Database;
            IntPtr dbPtr = db.UnmanagedObject;
            string action = (GetStr(args, "action") ?? "get_catalog").Trim().ToLowerInvariant();
            bool overwriteVerified = GetBool(args, "overwrite_verified", false);
            bool visibleOnly = GetBool(args, "visible_only", true);

            List<string> warnings = new List<string>();
            List<object> extractedItemDicts = new List<object>();
            int upsertedCount = 0;
            int skippedVerifiedCount = 0;
            int extractedRawCount = 0;
            int nativeTablesScanned = 0;
            int candSymbols = 0;
            int candTexts = 0;

            using (DocumentLock docLock = doc.LockDocument())
            {
                if (action == "clear_catalog")
                {
                    lock (s_lastCoordLock)
                    {
                        EnsureDocDestroyedHook();
                        EnsureProjectLegendDbLoadedLocked(doc, db);
                        s_legendCatalogByDb[dbPtr] = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);
                        s_legendSuppressAutoExtractByDb.Add(dbPtr);
                        s_legendAutoExtractedByDb.Remove(dbPtr);
                        SaveProjectDatabaseToDiskLocked(doc, db);
                    }
                }
                else if (action == "extract_from_drawing" || action == "extract_from_selection")
                {
                    bool fromSel = (action == "extract_from_selection");
                    lock (s_lastCoordLock)
                    {
                        EnsureDocDestroyedHook();
                        s_legendSuppressAutoExtractByDb.Remove(dbPtr);
                        s_legendAutoExtractedByDb.Add(dbPtr);
                    }
                    List<string> explicitHandles = GetStringList(args, "handles");
                    List<ProjectLegendSpecItem> found = ExtractLegendFromEntities(
                        doc, db, fromSel, visibleOnly,
                        out nativeTablesScanned, out candSymbols, out candTexts,
                        explicitHandles);
                    extractedRawCount = found.Count;

                    HashSet<string> placedInDwg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    HashSet<string> foundNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < found.Count; i++)
                    {
                        if (!string.IsNullOrWhiteSpace(found[i].BlockName))
                            foundNames.Add(found[i].BlockName.Trim());
                        extractedItemDicts.Add(LegendSpecToDict(found[i]));
                    }
                    if (fromSel && found.Count > 0)
                    {
                        try
                        {
                            RXClass rxBlkSel = RXObject.GetClass(typeof(BlockReference));
                            using (Transaction trBlk = db.TransactionManager.StartTransaction())
                            {
                                BlockTableRecord msBlk = (BlockTableRecord)trBlk.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                                foreach (ObjectId mid in msBlk)
                                {
                                    if (mid.IsErased) continue;
                                    RXClass oc = mid.ObjectClass;
                                    if (oc == null || !oc.IsDerivedFrom(rxBlkSel)) continue;
                                    BlockReference br = trBlk.GetObject(mid, OpenMode.ForRead) as BlockReference;
                                    if (br == null || IsLegendOrHighlightLayer(br.Layer) || IsAiAnnotationLayer(br.Layer)) continue;
                                    string bn = ResolveBlockName(trBlk, br);
                                    if (!string.IsNullOrEmpty(bn) && !IsAnonymousBlockName(bn) && !IsSystemBlockName(bn))
                                        placedInDwg.Add(bn);
                                }
                                trBlk.Commit();
                            }
                        }
                        catch (System.Exception __swallowed19) { CadDiagnosticLog.Warn("CadProjectLegendDb:L3203", __swallowed19); }
                    }

                    lock (s_lastCoordLock)
                    {
                        EnsureProjectLegendDbLoadedLocked(doc, db);
                        Dictionary<string, ProjectLegendSpecItem> cat;
                        if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat))
                        {
                            cat = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);
                            s_legendCatalogByDb[dbPtr] = cat;
                        }
                        if (!fromSel && found.Count > 0)
                        {
                            List<string> staleKeys = new List<string>();
                            foreach (KeyValuePair<string, ProjectLegendSpecItem> kv in cat)
                            {
                                if (kv.Value != null &&
                                    string.Equals(kv.Value.Source, "drawing_legend", StringComparison.OrdinalIgnoreCase))
                                {
                                    staleKeys.Add(kv.Key);
                                }
                            }
                            for (int si = 0; si < staleKeys.Count; si++) cat.Remove(staleKeys[si]);
                        }
                        else if (fromSel && found.Count > 0)
                        {
                            List<string> staleCrossKeys = new List<string>();
                            foreach (KeyValuePair<string, ProjectLegendSpecItem> kv in cat)
                            {
                                if (kv.Value == null) continue;
                                if (string.Equals(kv.Value.Source, "user_verified", StringComparison.OrdinalIgnoreCase)) continue;
                                if (!foundNames.Contains(kv.Key) &&
                                    ((found.Count >= 2 && string.Equals(kv.Value.Source, "drawing_legend", StringComparison.OrdinalIgnoreCase)) ||
                                     !placedInDwg.Contains(kv.Key)))
                                {
                                    staleCrossKeys.Add(kv.Key);
                                }
                            }
                            for (int si = 0; si < staleCrossKeys.Count; si++) cat.Remove(staleCrossKeys[si]);
                        }
                        for (int i = 0; i < found.Count; i++)
                        {
                            ProjectLegendSpecItem f = found[i];
                            ProjectLegendSpecItem existing;
                            if (cat.TryGetValue(f.BlockName, out existing) && existing != null &&
                                string.Equals(existing.Source, "user_verified", StringComparison.OrdinalIgnoreCase) &&
                                !overwriteVerified)
                            {
                                skippedVerifiedCount++;
                                continue;
                            }
                            cat[f.BlockName] = CloneLegendSpec(f);
                            upsertedCount++;
                        }
                        SaveProjectDatabaseToDiskLocked(doc, db);
                    }
                    if (found.Count == 0)
                    {
                        warnings.Add(fromSel
                            ? "لم يتم العثور على أزواج رموز ونصوص مواصفات داخل العناصر المحددة. حدد صفوف جدول الليجند (الرمز + الوصف) وأعد المحاولة أو أدخلها عبر set_item."
                            : "لم يتم اكتشاف جدول ليجند قياسي تلقائياً في المخطط. يمكنك تحديد جدول الليجند بالماوس واستدعاء extract_from_selection أو حفظ القيم مباشرة عبر set_item.");
                    }
                }
                else if (action == "set_item" || action == "set_items")
                {
                    List<Dictionary<string, object>> batch = new List<Dictionary<string, object>>();
                    if (action == "set_items")
                    {
                        foreach (object o in AsList(GetObj(args, "items")))
                        {
                            Dictionary<string, object> d = AsDict(o);
                            if (d != null) batch.Add(d);
                        }
                    }
                    else
                    {
                        batch.Add(args);
                    }
                    if (batch.Count == 0)
                        return Err("يرجى تمرير block_name أو مصفوفة items لحفظ مواصفات الكشافات.");

                    lock (s_lastCoordLock)
                    {
                        EnsureProjectLegendDbLoadedLocked(doc, db);
                        Dictionary<string, ProjectLegendSpecItem> cat;
                        if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat))
                        {
                            cat = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);
                            s_legendCatalogByDb[dbPtr] = cat;
                        }
                        for (int i = 0; i < batch.Count; i++)
                        {
                            Dictionary<string, object> d = batch[i];
                            string bn = (GetStr(d, "block_name") ?? GetStr(d, "name") ?? "").Trim();
                            if (string.IsNullOrEmpty(bn)) continue;
                            string desc = GetStr(d, "description") ?? "";
                            ProjectLegendSpecItem cur = ParseSpecFromLegendDescription(bn, desc, "user_verified");
                            double? wOpt = GetNullableDouble(d, "watt");
                            double? vaOpt = GetNullableDouble(d, "va");
                            double? vOpt = GetNullableDouble(d, "voltage_v");
                            double? pfOpt = GetNullableDouble(d, "power_factor");
                            double? lmOpt = GetNullableDouble(d, "lumens");
                            double? effOpt = GetNullableDouble(d, "efficacy_lm_w");
                            double? wmOpt = GetNullableDouble(d, "width_m");
                            double? lnmOpt = GetNullableDouble(d, "length_m");
                            double? hmOpt = GetNullableDouble(d, "height_m");
                            double? beamOpt = GetNullableDouble(d, "beam_angle_deg");
                            int? cctOpt = GetNullableInt(d, "cct_kelvin");
                            int? criOpt = GetNullableInt(d, "cri");
                            if (wOpt.HasValue && wOpt.Value > 0) cur.Watt = Math.Round(wOpt.Value, 2);
                            if (vaOpt.HasValue && vaOpt.Value > 0) cur.Va = Math.Round(vaOpt.Value, 2);
                            if (vOpt.HasValue && vOpt.Value > 0) cur.VoltageV = Math.Round(vOpt.Value, 1);
                            if (pfOpt.HasValue && pfOpt.Value >= 0.4 && pfOpt.Value <= 1.0) cur.PowerFactor = Math.Round(pfOpt.Value, 3);
                            if (lmOpt.HasValue && lmOpt.Value > 10.0) cur.Lumens = Math.Round(lmOpt.Value, 0);
                            if (effOpt.HasValue && effOpt.Value >= 20.0 && effOpt.Value <= 250.0) cur.EfficacyLmW = Math.Round(effOpt.Value, 1);
                            if (wmOpt.HasValue && wmOpt.Value > 0.02) cur.WidthM = Math.Round(wmOpt.Value, 3);
                            if (lnmOpt.HasValue && lnmOpt.Value > 0.02) cur.LengthM = Math.Round(lnmOpt.Value, 3);
                            if (hmOpt.HasValue && hmOpt.Value > 0.01) cur.HeightM = Math.Round(hmOpt.Value, 3);
                            if (beamOpt.HasValue && beamOpt.Value >= 10.0 && beamOpt.Value <= 180.0) cur.BeamAngleDeg = Math.Round(beamOpt.Value, 1);
                            if (cctOpt.HasValue && cctOpt.Value >= 2000 && cctOpt.Value <= 8000) cur.CctKelvin = cctOpt.Value;
                            if (criOpt.HasValue && criOpt.Value >= 50 && criOpt.Value <= 100) cur.Cri = criOpt.Value;
                            string ipStr = GetStr(d, "ip_rating");
                            if (!string.IsNullOrWhiteSpace(ipStr)) cur.IpRating = ipStr.Trim().ToUpperInvariant();
                            string mtStr = GetStr(d, "mounting_type");
                            if (!string.IsNullOrWhiteSpace(mtStr)) cur.MountingType = mtStr.Trim();
                            string iesStr = GetStr(d, "ies_path");
                            if (!string.IsNullOrWhiteSpace(iesStr)) cur.IesPath = iesStr.Trim();
                            if (!cur.Lumens.HasValue && cur.Watt.HasValue && cur.EfficacyLmW.HasValue)
                                cur.Lumens = Math.Round(cur.Watt.Value * cur.EfficacyLmW.Value, 0);
                            else if (cur.Lumens.HasValue && cur.Watt.HasValue && cur.Watt.Value > 0.5 && !cur.EfficacyLmW.HasValue)
                                cur.EfficacyLmW = Math.Round(cur.Lumens.Value / cur.Watt.Value, 1);
                            if (d.ContainsKey("is_emergency")) cur.IsEmergency = GetBool(d, "is_emergency", cur.IsEmergency);
                            string catStr = GetStr(d, "category");
                            if (!string.IsNullOrWhiteSpace(catStr)) cur.Category = catStr.Trim().ToLowerInvariant();
                            string srcStr = GetStr(d, "source");
                            if (!string.IsNullOrWhiteSpace(srcStr)) cur.Source = srcStr.Trim();
                            string tagStr = GetStr(d, "legend_tag");
                            if (!string.IsNullOrWhiteSpace(tagStr)) cur.LegendTag = tagStr.Trim();
                            cat[bn] = cur;
                            upsertedCount++;
                        }
                        SaveProjectDatabaseToDiskLocked(doc, db);
                    }
                }
                else if (action == "import_excel")
                {
                    string xlIn = GetStr(args, "excel_path");
                    if (string.IsNullOrWhiteSpace(xlIn) || !File.Exists(xlIn))
                        xlIn = ExcelTableInterop.BrowseOpenSpreadsheetPath(null);
                    if (string.IsNullOrWhiteSpace(xlIn) || !File.Exists(xlIn))
                        return Err("لم يتم العثور على ملف الإكسيل المطلوب استيراده.");

                    ExcelSheetData sheet = ExcelTableInterop.ReadSpreadsheet(xlIn, GetStr(args, "sheet_name"), 500, 12);
                    if (sheet == null || sheet.Rows == null || sheet.Rows.Count == 0)
                        return Err("ملف الإكسيل فارغ أو لا يحتوي على صفوف صالحة.");

                    int idxBlock = 0, idxDesc = 1, idxWatt = -1, idxVa = -1, idxCat = -1, idxLumens = -1, idxIp = -1, idxTag = -1;
                    for (int hi = 0; hi < sheet.Headers.Count; hi++)
                    {
                        string h = (sheet.Headers[hi] ?? "").Trim().ToLowerInvariant();
                        if (h.Contains("block") || h.Contains("البلوك")) idxBlock = hi;
                        else if (h.Contains("tag") || h.Contains("رمز")) idxTag = hi;
                        else if (h.Contains("desc") || h.Contains("وصف") || h.Contains("المواصفات")) idxDesc = hi;
                        else if (h.Contains("watt") || h.Contains("وات") || h.Contains("واط") || h == "w") idxWatt = hi;
                        else if (h.Contains("lumen") || h.Contains("لومن") || h.Contains("(lm)")) idxLumens = hi;
                        else if (h == "ip" || h.Contains("ip ")) idxIp = hi;
                        else if (h.Contains("va")) idxVa = hi;
                        else if (h.Contains("cat") || h.Contains("فئة") || h.Contains("نوع")) idxCat = hi;
                    }

                    lock (s_lastCoordLock)
                    {
                        EnsureProjectLegendDbLoadedLocked(doc, db);
                        Dictionary<string, ProjectLegendSpecItem> cat;
                        if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat))
                        {
                            cat = new Dictionary<string, ProjectLegendSpecItem>(StringComparer.OrdinalIgnoreCase);
                            s_legendCatalogByDb[dbPtr] = cat;
                        }
                        for (int ri = 0; ri < sheet.Rows.Count; ri++)
                        {
                            List<string> row = sheet.Rows[ri];
                            if (row == null || idxBlock >= row.Count) continue;
                            string bn = (row[idxBlock] ?? "").Trim();
                            if (string.IsNullOrEmpty(bn) || bn.StartsWith("الإجمالي", StringComparison.Ordinal)) continue;
                            string desc = (idxDesc >= 0 && idxDesc < row.Count) ? (row[idxDesc] ?? "").Trim() : "";
                            ProjectLegendSpecItem cur = ParseSpecFromLegendDescription(bn, desc, "excel_import");
                            double parsedNum;
                            if (idxWatt >= 0 && idxWatt < row.Count && double.TryParse((row[idxWatt] ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsedNum) && parsedNum > 0)
                                cur.Watt = Math.Round(parsedNum, 2);
                            if (idxLumens >= 0 && idxLumens < row.Count && double.TryParse((row[idxLumens] ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsedNum) && parsedNum > 10)
                                cur.Lumens = Math.Round(parsedNum, 0);
                            if (idxVa >= 0 && idxVa < row.Count && double.TryParse((row[idxVa] ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsedNum) && parsedNum > 0)
                                cur.Va = Math.Round(parsedNum, 2);
                            if (idxCat >= 0 && idxCat < row.Count && !string.IsNullOrWhiteSpace(row[idxCat]))
                                cur.Category = row[idxCat].Trim().ToLowerInvariant();
                            if (idxIp >= 0 && idxIp < row.Count && !string.IsNullOrWhiteSpace(row[idxIp]))
                                cur.IpRating = row[idxIp].Trim().ToUpperInvariant();
                            if (idxTag >= 0 && idxTag < row.Count && !string.IsNullOrWhiteSpace(row[idxTag]))
                                cur.LegendTag = row[idxTag].Trim();
                            cat[bn] = cur;
                            upsertedCount++;
                        }
                        SaveProjectDatabaseToDiskLocked(doc, db);
                    }
                }
            }

            string catFilter = (GetStr(args, "category") ?? "").Trim().ToLowerInvariant();
            string blkFilter = (GetStr(args, "block_name") ?? "").Trim();
            string queryFilter = (GetStr(args, "query") ?? GetStr(args, "description_query") ?? GetStr(args, "search") ?? "").Trim();
            bool isSearchAction = (action == "find_item" || action == "search" || !string.IsNullOrEmpty(queryFilter));

            List<ProjectLegendSpecItem> snapshot = new List<ProjectLegendSpecItem>();
            int verifiedCount = 0;
            int savedCircuitsCount = 0;
            string primaryPath, mirrorPath, indexPath, docPath;
            ResolveProjectDbPaths(doc, db, out primaryPath, out mirrorPath, out indexPath, out docPath);

            if (isSearchAction && !string.IsNullOrEmpty(queryFilter))
            {
                snapshot = SearchProjectLegendCatalog(doc, db, queryFilter, catFilter, true);
                if (!string.IsNullOrEmpty(blkFilter))
                {
                    snapshot.RemoveAll(delegate(ProjectLegendSpecItem it)
                    {
                        return it == null || (!string.Equals(it.BlockName, blkFilter, StringComparison.OrdinalIgnoreCase) && !MatchesPatternOrSubstring(it.BlockName, blkFilter));
                    });
                }
            }

            lock (s_lastCoordLock)
            {
                EnsureProjectLegendDbLoadedLocked(doc, db);
                EnsureSidecarLoadedLocked(doc, db);
                Dictionary<string, ProjectLegendSpecItem> cat;
                if (s_legendCatalogByDb.TryGetValue(dbPtr, out cat) && cat != null)
                {
                    foreach (ProjectLegendSpecItem item in cat.Values)
                    {
                        if (item == null) continue;
                        if (string.Equals(item.Source, "user_verified", StringComparison.OrdinalIgnoreCase)) verifiedCount++;
                        if (isSearchAction && !string.IsNullOrEmpty(queryFilter)) continue;
                        if (!string.IsNullOrEmpty(catFilter) && !string.Equals(item.Category, catFilter, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!string.IsNullOrEmpty(blkFilter) && !string.Equals(item.BlockName, blkFilter, StringComparison.OrdinalIgnoreCase) &&
                            !MatchesPatternOrSubstring(item.BlockName, blkFilter))
                            continue;
                        snapshot.Add(CloneLegendSpec(item));
                    }
                }
                Dictionary<string, SavedCircuitRecord> cb;
                if (s_savedCircuitsByDb.TryGetValue(dbPtr, out cb) && cb != null)
                    savedCircuitsCount = cb.Count;
            }

            if (!(isSearchAction && !string.IsNullOrEmpty(queryFilter)))
            {
                snapshot.Sort(delegate(ProjectLegendSpecItem a, ProjectLegendSpecItem b)
                {
                    return string.Compare(a.BlockName, b.BlockName, StringComparison.OrdinalIgnoreCase);
                });
            }

            Dictionary<string, int> placedCounts = null;
            if (isSearchAction || GetBool(args, "include_counts", false))
            {
                try { placedCounts = CountPlacedBlocksFast(db, visibleOnly); }
                catch (System.Exception __swallowedCnt) { CadDiagnosticLog.Warn("CadProjectLegendDb:CountPlaced", __swallowedCnt); }
            }

            List<string> missingWattBlocks = new List<string>();
            List<string> matchedBlockNames = new List<string>();
            List<object> itemDicts = new List<object>();
            for (int i = 0; i < snapshot.Count; i++)
            {
                Dictionary<string, object> dItem = LegendSpecToDict(snapshot[i]);
                matchedBlockNames.Add(snapshot[i].BlockName);
                if (placedCounts != null)
                {
                    int pc = 0;
                    placedCounts.TryGetValue(snapshot[i].BlockName, out pc);
                    dItem["placed_count"] = pc;
                    if (snapshot[i].Watt.HasValue && snapshot[i].Watt.Value > 0)
                        dItem["total_watt"] = Math.Round(pc * snapshot[i].Watt.Value, 2);
                    if (snapshot[i].Va.HasValue && snapshot[i].Va.Value > 0)
                        dItem["total_va"] = Math.Round(pc * snapshot[i].Va.Value, 2);
                }
                itemDicts.Add(dItem);
                if ((!snapshot[i].Watt.HasValue || snapshot[i].Watt.Value <= 0) &&
                    (!snapshot[i].Va.HasValue || snapshot[i].Va.Value <= 0))
                    missingWattBlocks.Add(snapshot[i].BlockName);
            }

            // Also report drawing fixture blocks that are not in the catalog yet when querying full catalog
            if (string.IsNullOrEmpty(blkFilter) && string.IsNullOrEmpty(catFilter) && !isSearchAction)
            {
                try
                {
                    HashSet<string> inCatalog = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < snapshot.Count; i++) inCatalog.Add(snapshot[i].BlockName);
                    Dictionary<string, int> dwgCounts = CountPlacedBlocksFast(db, false);
                    foreach (KeyValuePair<string, int> kv in dwgCounts)
                    {
                        if (kv.Value >= 2 && !inCatalog.Contains(kv.Key) && !missingWattBlocks.Contains(kv.Key) &&
                            !IsPanelOrFrameBlockName(kv.Key) && !IsCircuitTerminatorArrowBlock(kv.Key) && !IsPanelDistributionBlockName(kv.Key))
                            missingWattBlocks.Add(kv.Key);
                    }
                }
                catch (System.Exception __swallowed20) { CadDiagnosticLog.Warn("CadProjectLegendDb:L3458", __swallowed20); }
            }

            string excelOutPath = null;
            bool excelExported = false;
            if (action == "export_excel" || GetBool(args, "export_excel", false))
            {
                ExcelSheetData xl = new ExcelSheetData
                {
                    Title = "قاعدة بيانات مواصفات وقدرات بلوكات المشروع (Project Legend Database)",
                    SheetName = "Project_Legend_DB",
                    Headers = new List<string> { "م", "رمز الليجند", "اسم البلوك", "الفئة", "القدرة (W)", "اللّومن (lm)", "الأبعاد (m)", "CCT", "IP", "القدرة (VA)", "الجهد (V)", "طوارئ", "موروث من", "المصدر", "الوصف الهندسي" }
                };
                for (int i = 0; i < snapshot.Count; i++)
                {
                    ProjectLegendSpecItem s = snapshot[i];
                    string dimTxt = (s.WidthM.HasValue && s.LengthM.HasValue)
                        ? (s.LengthM.Value.ToString("0.00", CultureInfo.InvariantCulture) + "x" + s.WidthM.Value.ToString("0.00", CultureInfo.InvariantCulture))
                        : "";
                    xl.Rows.Add(new List<string>
                    {
                        (i + 1).ToString(CultureInfo.InvariantCulture),
                        s.LegendTag ?? "",
                        s.BlockName,
                        s.Category,
                        s.Watt.HasValue ? s.Watt.Value.ToString("0.##", CultureInfo.InvariantCulture) : "",
                        s.Lumens.HasValue ? s.Lumens.Value.ToString("0", CultureInfo.InvariantCulture) : "",
                        dimTxt,
                        s.CctKelvin.HasValue ? (s.CctKelvin.Value.ToString(CultureInfo.InvariantCulture) + "K") : "",
                        s.IpRating ?? "",
                        s.Va.HasValue ? s.Va.Value.ToString("0.##", CultureInfo.InvariantCulture) : "",
                        s.VoltageV.HasValue ? s.VoltageV.Value.ToString("0.#", CultureInfo.InvariantCulture) : "",
                        s.IsEmergency ? "نعم (Emergency)" : "لا",
                        s.InheritedFrom ?? "",
                        s.Source ?? "",
                        s.Description ?? ""
                    });
                }
                xl.FooterRow = new List<string>
                {
                    "الإجمالي", "", snapshot.Count.ToString(CultureInfo.InvariantCulture) + " بلوك", "", "", "", "", "", "", "", "", "", "", "", ""
                };
                string reqXl = GetStr(args, "excel_path") ?? ExcelTableInterop.ResolveDefaultExportPath(doc, "project_legend_db", ".xlsx");
                excelOutPath = ExcelTableInterop.WriteSpreadsheet(reqXl, xl);
                excelExported = true;
            }

            Dictionary<string, object> res = new Dictionary<string, object>
            {
                { "action", action },
                { "items_count", itemDicts.Count },
                { "total_catalog_count", itemDicts.Count },
                { "verified_count", verifiedCount },
                { "upserted_count", upsertedCount },
                { "extracted_raw_count", extractedRawCount },
                { "skipped_verified_count", skippedVerifiedCount },
                { "native_tables_scanned", nativeTablesScanned },
                { "candidate_symbols_scanned", candSymbols },
                { "candidate_texts_scanned", candTexts },
                { "missing_watt_blocks", missingWattBlocks },
                { "saved_circuits_count", savedCircuitsCount },
                { "project_db_path", primaryPath ?? "" },
                { "portable_db_path", mirrorPath ?? "" },
                { "projects_index_path", indexPath ?? "" },
                { "persisted_to_disk", !string.IsNullOrEmpty(primaryPath) || !string.IsNullOrEmpty(mirrorPath) },
                { "items", itemDicts }
            };
            if (extractedItemDicts.Count > 0 || action == "extract_from_drawing" || action == "extract_from_selection")
                res["extracted_items"] = extractedItemDicts;
            if (isSearchAction)
            {
                res["query"] = queryFilter;
                res["matched_block_names"] = matchedBlockNames;
            }
            if (excelExported)
            {
                res["excel_exported"] = true;
                res["excel_path"] = excelOutPath;
            }
            if (warnings.Count > 0) res["warnings"] = warnings;
            return Ok(res);
        }

        private static Dictionary<string, Dictionary<string, object>> GetSavedDialuxRoomPrefs(Document doc)
        {
            Dictionary<string, Dictionary<string, object>> result =
                new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            if (doc == null || doc.Database == null || doc.Database.UnmanagedObject == IntPtr.Zero)
                return result;

            IntPtr dbPtr = doc.Database.UnmanagedObject;
            lock (s_lastCoordLock)
            {
                EnsureDocDestroyedHook();
                EnsureProjectLegendDbLoadedLocked(doc, doc.Database);
                Dictionary<string, Dictionary<string, object>> stored;
                if (s_dialuxRoomPrefsByDb.TryGetValue(dbPtr, out stored) && stored != null)
                {
                    foreach (KeyValuePair<string, Dictionary<string, object>> kv in stored)
                    {
                        if (kv.Value != null)
                            result[kv.Key] = new Dictionary<string, object>(kv.Value, StringComparer.OrdinalIgnoreCase);
                    }
                }
            }
            return result;
        }

        private static void SaveDialuxRoomPrefs(
            Document doc,
            Dictionary<string, Dictionary<string, object>> prefs)
        {
            if (doc == null || doc.Database == null || doc.Database.UnmanagedObject == IntPtr.Zero || prefs == null)
                return;

            IntPtr dbPtr = doc.Database.UnmanagedObject;
            lock (s_lastCoordLock)
            {
                EnsureDocDestroyedHook();
                EnsureProjectLegendDbLoadedLocked(doc, doc.Database);
                Dictionary<string, Dictionary<string, object>> stored;
                if (!s_dialuxRoomPrefsByDb.TryGetValue(dbPtr, out stored) || stored == null)
                {
                    stored = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                    s_dialuxRoomPrefsByDb[dbPtr] = stored;
                }
                foreach (KeyValuePair<string, Dictionary<string, object>> kv in prefs)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                    stored[kv.Key.Trim()] = new Dictionary<string, object>(kv.Value, StringComparer.OrdinalIgnoreCase);
                }
                SaveProjectDatabaseToDiskLocked(doc, doc.Database);
            }
        }

        private static void InheritMissingSpecsFromPrevious(ProjectLegendSpecItem parsed, ProjectLegendSpecItem prev)
        {
            if (parsed == null || prev == null) return;
            if (!parsed.Watt.HasValue && prev.Watt.HasValue)
            {
                parsed.Watt = prev.Watt;
                parsed.InheritedFrom = prev.BlockName;
            }
            if (!parsed.Va.HasValue && prev.Va.HasValue)
            {
                parsed.Va = prev.Va;
                if (string.IsNullOrEmpty(parsed.InheritedFrom)) parsed.InheritedFrom = prev.BlockName;
            }
            if (!parsed.VoltageV.HasValue && prev.VoltageV.HasValue)
                parsed.VoltageV = prev.VoltageV;
            if (!parsed.Lumens.HasValue && prev.Lumens.HasValue)
                parsed.Lumens = prev.Lumens;
            if (!parsed.EfficacyLmW.HasValue && prev.EfficacyLmW.HasValue)
                parsed.EfficacyLmW = prev.EfficacyLmW;
            if (!parsed.WidthM.HasValue && prev.WidthM.HasValue)
                parsed.WidthM = prev.WidthM;
            if (!parsed.LengthM.HasValue && prev.LengthM.HasValue)
                parsed.LengthM = prev.LengthM;
            if (!parsed.BeamAngleDeg.HasValue && prev.BeamAngleDeg.HasValue)
                parsed.BeamAngleDeg = prev.BeamAngleDeg;
            if (!parsed.CctKelvin.HasValue && prev.CctKelvin.HasValue)
                parsed.CctKelvin = prev.CctKelvin;
            if (string.IsNullOrEmpty(parsed.IpRating) && !string.IsNullOrEmpty(prev.IpRating))
                parsed.IpRating = prev.IpRating;
            if (string.IsNullOrEmpty(parsed.MountingType) && !string.IsNullOrEmpty(prev.MountingType))
                parsed.MountingType = prev.MountingType;
            if (parsed.Category == "lighting" && !string.IsNullOrEmpty(prev.Category))
                parsed.Category = prev.Category;
        }

        private static void MeasureBlockDefDimensionsM(
            Transaction tr,
            BlockTable bt,
            string blockName,
            double unitsPerM,
            out double? widthM,
            out double? lengthM)
        {
            widthM = null;
            lengthM = null;
            if (tr == null || bt == null || string.IsNullOrWhiteSpace(blockName) || unitsPerM <= 1e-9) return;
            if (!bt.Has(blockName)) return;
            try
            {
                BlockTableRecord btr = tr.GetObject(bt[blockName], OpenMode.ForRead) as BlockTableRecord;
                if (btr == null) return;
                bool hasEx = false;
                Extents3d ex = new Extents3d();
                foreach (ObjectId oid in btr)
                {
                    if (oid.IsErased) continue;
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    try
                    {
                        Extents3d sub = ent.GeometricExtents;
                        if (!IsFiniteBounds(sub)) continue;
                        if (!hasEx) { ex = sub; hasEx = true; }
                        else ex.AddExtents(sub);
                    }
                    catch (System.Exception __exMeas) { CadDiagnosticLog.Warn("CadProjectLegendDb.MeasureEnt", __exMeas); }
                }
                if (!hasEx) return;
                double dxM = Math.Abs(ex.MaxPoint.X - ex.MinPoint.X) / unitsPerM;
                double dyM = Math.Abs(ex.MaxPoint.Y - ex.MinPoint.Y) / unitsPerM;
                double maxDim = Math.Max(dxM, dyM);
                double minDim = Math.Min(dxM, dyM);
                if (maxDim >= 0.05 && maxDim <= 2.50)
                {
                    lengthM = Math.Round(maxDim, 3);
                    widthM = Math.Round(Math.Max(0.05, minDim), 3);
                }
            }
            catch (System.Exception ex)
            {
                CadDiagnosticLog.Warn("CadProjectLegendDb.MeasureBlockDef", ex);
            }
        }

        internal static bool TryResolveLegendLuminaire(
            Document doc,
            Database db,
            Transaction tr,
            BlockTable bt,
            double unitsPerM,
            string queryOrBlock,
            string explicitLegendTag,
            bool checkSelectedLegendBlock,
            out ProjectLegendSpecItem resolvedSpec,
            out string matchedBy)
        {
            resolvedSpec = null;
            matchedBy = "";
            if (doc == null || db == null) return false;
            IntPtr dbPtr = db.UnmanagedObject;
            if (dbPtr == IntPtr.Zero) return false;

            string selBlockCandidate = null;
            if (checkSelectedLegendBlock)
            {
                List<string> selHandles = GetSelectedHandleStrings(doc);
                if (selHandles != null && selHandles.Count > 0 && tr != null)
                {
                    for (int si = 0; si < selHandles.Count; si++)
                    {
                        long hv;
                        if (!long.TryParse(selHandles[si], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hv)) continue;
                        ObjectId oid;
                        if (!db.TryGetObjectId(new Handle(hv), out oid) || oid.IsNull || oid.IsErased) continue;
                        BlockReference br = tr.GetObject(oid, OpenMode.ForRead) as BlockReference;
                        if (br == null) continue;
                        string bn = ResolveBlockName(tr, br);
                        if (!string.IsNullOrWhiteSpace(bn) && !IsAnonymousBlockName(bn) && !IsSystemBlockName(bn) && !IsLegendContainerBlockName(bn))
                        {
                            selBlockCandidate = bn;
                            break;
                        }
                    }
                }
            }

            List<string> probes = new List<string>();
            if (!string.IsNullOrWhiteSpace(explicitLegendTag)) probes.Add(explicitLegendTag.Trim());
            if (!string.IsNullOrWhiteSpace(queryOrBlock) && !queryOrBlock.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
                probes.Add(queryOrBlock.Trim());
            if (!string.IsNullOrWhiteSpace(selBlockCandidate)) probes.Add(selBlockCandidate.Trim());

            if (probes.Count == 0) return false;

            lock (s_lastCoordLock)
            {
                EnsureProjectLegendDbLoadedLocked(doc, db);
                Dictionary<string, ProjectLegendSpecItem> catPre;
                if (!s_legendCatalogByDb.TryGetValue(dbPtr, out catPre) || catPre == null || catPre.Count == 0)
                {
                    // Release lock briefly for EnsureAutoDrawingLegendExtracted if empty
                }
            }
            EnsureAutoDrawingLegendExtracted(doc, probes);

            lock (s_lastCoordLock)
            {
                EnsureProjectLegendDbLoadedLocked(doc, db);
                Dictionary<string, ProjectLegendSpecItem> cat;
                if (s_legendCatalogByDb.TryGetValue(dbPtr, out cat) && cat != null && cat.Count > 0)
                {
                    // Priority 1: Exact or normalized BlockName match
                    for (int pi = 0; pi < probes.Count; pi++)
                    {
                        string q = probes[pi];
                        ProjectLegendSpecItem hit;
                        if (cat.TryGetValue(q, out hit) && hit != null)
                        {
                            resolvedSpec = CloneLegendSpec(hit);
                            matchedBy = "legend_block_name";
                            break;
                        }
                        string qNorm = Regex.Replace(q.ToUpperInvariant(), @"[\s_\-]+", "");
                        foreach (KeyValuePair<string, ProjectLegendSpecItem> kv in cat)
                        {
                            if (kv.Value == null) continue;
                            string kNorm = Regex.Replace(kv.Key.ToUpperInvariant(), @"[\s_\-]+", "");
                            if (kNorm == qNorm)
                            {
                                resolvedSpec = CloneLegendSpec(kv.Value);
                                matchedBy = "legend_block_norm";
                                break;
                            }
                        }
                        if (resolvedSpec != null) break;
                    }

                    // Priority 2: Exact LegendTag match (e.g. "F1", "A", "L2")
                    if (resolvedSpec == null)
                    {
                        for (int pi = 0; pi < probes.Count; pi++)
                        {
                            string q = probes[pi];
                            string qNorm = Regex.Replace(q.ToUpperInvariant(), @"[\s_\-]+", "");
                            foreach (KeyValuePair<string, ProjectLegendSpecItem> kv in cat)
                            {
                                if (kv.Value == null || string.IsNullOrWhiteSpace(kv.Value.LegendTag)) continue;
                                string tNorm = Regex.Replace(kv.Value.LegendTag.ToUpperInvariant(), @"[\s_\-]+", "");
                                if (string.Equals(kv.Value.LegendTag.Trim(), q, StringComparison.OrdinalIgnoreCase) || tNorm == qNorm)
                                {
                                    resolvedSpec = CloneLegendSpec(kv.Value);
                                    matchedBy = "legend_tag";
                                    break;
                                }
                            }
                            if (resolvedSpec != null) break;
                        }
                    }

                    // Priority 3: Description / Block substring match for lighting items
                    if (resolvedSpec == null)
                    {
                        for (int pi = 0; pi < probes.Count; pi++)
                        {
                            string qUp = probes[pi].ToUpperInvariant();
                            if (qUp.Length < 2) continue;
                            foreach (KeyValuePair<string, ProjectLegendSpecItem> kv in cat)
                            {
                                ProjectLegendSpecItem item = kv.Value;
                                if (item == null || !string.Equals(item.Category, "lighting", StringComparison.OrdinalIgnoreCase)) continue;
                                string hay = ((item.BlockName ?? "") + " " + (item.LegendTag ?? "") + " " + (item.Description ?? "")).ToUpperInvariant();
                                if (hay.Contains(qUp))
                                {
                                    resolvedSpec = CloneLegendSpec(item);
                                    matchedBy = "legend_description";
                                    break;
                                }
                            }
                            if (resolvedSpec != null) break;
                        }
                    }
                }
            }

            if (resolvedSpec == null && !string.IsNullOrWhiteSpace(selBlockCandidate))
            {
                resolvedSpec = ParseSpecFromLegendDescription(selBlockCandidate, selBlockCandidate, "selected_block");
                matchedBy = "selected_block_geometry";
            }

            if (resolvedSpec != null && (!resolvedSpec.WidthM.HasValue || !resolvedSpec.LengthM.HasValue))
            {
                double? mw, ml;
                MeasureBlockDefDimensionsM(tr, bt, resolvedSpec.BlockName, unitsPerM, out mw, out ml);
                if (mw.HasValue && ml.HasValue)
                {
                    if (!resolvedSpec.WidthM.HasValue) resolvedSpec.WidthM = mw.Value;
                    if (!resolvedSpec.LengthM.HasValue) resolvedSpec.LengthM = ml.Value;
                }
            }
            return resolvedSpec != null;
        }

        internal static bool TryAutoPickLegendLuminaireForSpace(
            Document doc,
            Database db,
            Transaction tr,
            BlockTable bt,
            double unitsPerM,
            string spaceCategory,
            double targetLux,
            out ProjectLegendSpecItem picked)
        {
            picked = null;
            if (doc == null || db == null || db.UnmanagedObject == IntPtr.Zero) return false;
            IntPtr dbPtr = db.UnmanagedObject;

            EnsureAutoDrawingLegendExtracted(doc, null);

            string spLow = (spaceCategory ?? "").ToLowerInvariant();
            bool wantWet = spLow.Contains("restroom") || spLow.Contains("wc") || spLow.Contains("bath") ||
                           spLow.Contains("parking") || spLow.Contains("workshop") || spLow.Contains("elec");
            bool wantHighbay = spLow.Contains("warehouse") || spLow.Contains("storage");
            bool wantPanel = spLow.Contains("office") || spLow.Contains("hospital") || spLow.Contains("medical") ||
                             spLow.Contains("clinic") || spLow.Contains("class") || spLow.Contains("lab") ||
                             spLow.Contains("meeting") || spLow.Contains("kitchen") || spLow.Contains("library") ||
                             spLow.Contains("school") || targetLux >= 300.0;
            bool wantDownlight = !wantWet && !wantHighbay && !wantPanel;

            int bestScore = int.MinValue;
            lock (s_lastCoordLock)
            {
                EnsureProjectLegendDbLoadedLocked(doc, db);
                Dictionary<string, ProjectLegendSpecItem> cat;
                if (!s_legendCatalogByDb.TryGetValue(dbPtr, out cat) || cat == null || cat.Count == 0)
                    return false;

                foreach (ProjectLegendSpecItem item in cat.Values)
                {
                    if (item == null || !string.Equals(item.Category, "lighting", StringComparison.OrdinalIgnoreCase)) continue;
                    if (item.IsEmergency) continue;
                    bool hasEnergy = (item.Watt.HasValue && item.Watt.Value > 0.5) || (item.Lumens.HasValue && item.Lumens.Value > 50.0);
                    if (!hasEnergy) continue;

                    string up = ((item.BlockName ?? "") + " " + (item.Description ?? "") + " " + (item.IpRating ?? "") + " " + (item.MountingType ?? "")).ToUpperInvariant();
                    if (up.Contains("STREET") || up.Contains("POLE") || up.Contains("BOLLARD") || up.Contains("FLOOD")) continue;

                    double wVal = item.Watt ?? (item.Lumens.HasValue ? item.Lumens.Value / 100.0 : 18.0);
                    int score = 0;

                    if (wantWet)
                    {
                        if (up.Contains("IP44") || up.Contains("IP54") || up.Contains("IP65") || up.Contains("WATERPROOF") || up.Contains("WEATHERPROOF")) score += 45;
                        if (spLow.Contains("restroom") && (up.Contains("SPOT") || up.Contains("DOWNLIGHT") || wVal <= 24.0)) score += 20;
                        if ((spLow.Contains("parking") || spLow.Contains("workshop") || spLow.Contains("elec")) && (up.Contains("BATTEN") || up.Contains("LINEAR") || wVal >= 24.0)) score += 20;
                    }
                    else if (wantHighbay)
                    {
                        if (up.Contains("HIGHBAY") || up.Contains("HIGH BAY")) score += 55;
                        if (wVal >= 60.0) score += 25;
                    }
                    else if (wantPanel)
                    {
                        if (up.Contains("PANEL") || up.Contains("60X60") || up.Contains("600X600") || up.Contains("120X30") || up.Contains("LINEAR") || up.Contains("TROFFER")) score += 40;
                        if (up.Contains("UGR") || up.Contains("CLEANROOM")) score += 20;
                        if (wVal >= 24.0 && wVal <= 65.0) score += 20;
                        if (up.Contains("IP44") && !spLow.Contains("hospital")) score -= 10;
                    }
                    else if (wantDownlight)
                    {
                        if (up.Contains("DOWNLIGHT") || up.Contains("SPOT") || up.Contains("DL_")) score += 40;
                        if (wVal >= 7.0 && wVal <= 28.0) score += 25;
                        if (up.Contains("PANEL") && wVal >= 36.0) score -= 5;
                    }

                    if (item.Lumens.HasValue && item.Lumens.Value > 50.0) score += 10;
                    if (bt != null && bt.Has(item.BlockName)) score += 15;
                    if (string.Equals(item.Source, "user_verified", StringComparison.OrdinalIgnoreCase)) score += 10;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        picked = CloneLegendSpec(item);
                    }
                }
            }

            if (picked != null && bestScore >= 25)
            {
                if (!picked.WidthM.HasValue || !picked.LengthM.HasValue)
                {
                    double? mw, ml;
                    MeasureBlockDefDimensionsM(tr, bt, picked.BlockName, unitsPerM, out mw, out ml);
                    if (mw.HasValue && ml.HasValue)
                    {
                        if (!picked.WidthM.HasValue) picked.WidthM = mw.Value;
                        if (!picked.LengthM.HasValue) picked.LengthM = ml.Value;
                    }
                }
                return true;
            }
            picked = null;
            return false;
        }
    }
}
