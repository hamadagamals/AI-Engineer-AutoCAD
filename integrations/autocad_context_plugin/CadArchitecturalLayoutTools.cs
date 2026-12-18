using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AIEngineer.AutoCAD
{
    internal static partial class CadToolExecutor
    {
        internal sealed class ArchRoomSpec
        {
            public string Id = "";
            public string Name = "";
            public string Category = "room"; // reception, living, corridor, kitchen, bathroom, guest_wc, lobby, bedroom, master_bedroom, ensuite, dressing, storage, staircase
            public string EnsuiteFor = "";
            public double X0; // interior clear min X (meters)
            public double Y0; // interior clear min Y (meters)
            public double X1; // interior clear max X (meters)
            public double Y1; // interior clear max Y (meters)
            public List<Point2d> PolygonVertsM = null;
            public bool IsPrimaryPart = true;
            public double? CustomAreaM2 = null;
            public double? LabelXm = null;
            public double? LabelYm = null;
            public double WidthM { get { return Math.Max(0.0, X1 - X0); } }
            public double DepthM { get { return Math.Max(0.0, Y1 - Y0); } }
            public double AreaM2 { get { return CustomAreaM2.HasValue ? CustomAreaM2.Value : (WidthM * DepthM); } }
            public double Cx { get { return LabelXm.HasValue ? LabelXm.Value : ((X0 + X1) * 0.5); } }
            public double Cy { get { return LabelYm.HasValue ? LabelYm.Value : ((Y0 + Y1) * 0.5); } }
            public string Handle = "";
            public bool HasExteriorWindow;
            public double WindowAreaM2;
            public List<string> ConnectedTo = new List<string>();
        }

        internal sealed class ArchDoorOpening
        {
            public string RoomA = ""; // source room id or "EXTERIOR"
            public string RoomB = ""; // target room id
            public bool IsHorizontalWall; // true => wall runs along X (fixed Y center), false => wall runs along Y (fixed X center)
            public double WallCenterCoord; // Y if horizontal, X if vertical
            public double StartCoord;      // X0 if horizontal, Y0 if vertical
            public double EndCoord;        // X1 if horizontal, Y1 if vertical
            public double WidthM { get { return Math.Abs(EndCoord - StartCoord); } }
            public bool IsOpenPassage;     // wide arch/cased passage without swing leaf
            public bool SwingIntoB = true; // door swings into RoomB
            public Point2d HingeM;
            public Point2d LatchM;
            public Point2d SwitchSuggestM;
            public Point2d SwitchDirInRoomM;
            public bool SwitchIsExteriorToB;
            public string WallSideInB = ""; // "S","N","W","E"
        }

        internal sealed class ArchWindowOpening
        {
            public string RoomId = "";
            public bool IsHorizontalWall;
            public double WallCenterCoord;
            public double StartCoord;
            public double EndCoord;
            public double HeightM = 1.20;
            public double WidthM { get { return Math.Abs(EndCoord - StartCoord); } }
        }

        internal sealed class ArchWallSegment
        {
            public bool IsHorizontal;
            public double CenterCoord;
            public double StartCoord;
            public double EndCoord;
            public double ThicknessM;
            public bool IsExterior;
            public string RoomNeg = ""; // room on -Y (if horiz) or -X (if vert)
            public string RoomPos = ""; // room on +Y (if horiz) or +X (if vert)
        }

        internal sealed class ArchPlanState
        {
            public double OriginXm;
            public double OriginYm;
            public double TotalWidthM;
            public double TotalDepthM;
            public double WallThicknessM;
            public double UnitsPerM;
            public string BuildingType = "residential";
            public string EntranceSide = "south";
            public List<ArchRoomSpec> Rooms = new List<ArchRoomSpec>();
            public List<ArchDoorOpening> Doors = new List<ArchDoorOpening>();
            public List<ArchWindowOpening> Windows = new List<ArchWindowOpening>();
        }

        private static readonly Dictionary<IntPtr, ArchPlanState> s_archPlanByDb = new Dictionary<IntPtr, ArchPlanState>();

        private static string NormalizeBuildingType(string rawType, Dictionary<string, object> args)
        {
            string bt = (rawType ?? "").Trim().ToLowerInvariant();
            if (bt.Contains("hospital") || bt.Contains("medical") || bt.Contains("clinic") || bt.Contains("health") ||
                bt.Contains("مستشفى") || bt.Contains("طبي") || bt.Contains("عيادة"))
                return "hospital";
            if (bt.Contains("school") || bt.Contains("educat") || bt.Contains("acad") ||
                bt.Contains("مدرسة") || bt.Contains("مدارس") || bt.Contains("تعليم"))
                return "school";
            if (args != null)
            {
                if (GetNullableInt(args, "operating_rooms").HasValue || GetNullableInt(args, "wards").HasValue ||
                    GetNullableInt(args, "patient_wards").HasValue || GetNullableInt(args, "clinics").HasValue ||
                    GetBool(args, "has_icu", false) || GetBool(args, "has_radiology", false))
                    return "hospital";
                if (GetNullableInt(args, "classrooms").HasValue || GetBool(args, "has_library", false))
                    return "school";
            }
            return "residential";
        }

        private static string NormalizeArchCategory(string rawCat, string rawName)
        {
            string c = (rawCat ?? "").Trim().ToLowerInvariant();
            string n = NormalizeRoomMatchText(rawName ?? "");
            if (c == "corridor" || c == "hallway" || c == "passage" || n.Contains("ممر") || n.Contains("طرقه") || n.Contains("طرق") || n.Contains("corridor"))
                return "corridor";
            if (c == "guest_wc" || c == "wc" || ((n.Contains("حمام") || n.Contains("wc") || n.Contains("دورات")) && (n.Contains("ضيوف") || n.Contains("guest"))))
                return "guest_wc";
            if (c == "ensuite" || c == "master_bath")
                return "ensuite";
            if (c == "bathroom" || c == "bath" || n.Contains("حمام") || n.Contains("bath") || n.Contains("تواليت") || n.Contains("دورات مياه"))
                return "bathroom";
            if (c == "lobby" || c == "foyer" || n.Contains("موزع") || n.Contains("مدخل") || n.Contains("lobby") || n.Contains("foyer"))
                return "lobby";
            // Hospital / Healthcare categories
            if (c == "operating_room" || c == "surgery" || n.Contains("عمليات") || n.Contains("جراح") || n.Contains("operating") || n.Contains("surgery"))
                return "operating_room";
            if (c == "icu" || c == "recovery" || n.Contains("عنايه") || n.Contains("افاقه") || n.Contains("انعاش") || n.Contains("icu") || n.Contains("intensive"))
                return "icu";
            if (c == "emergency" || n.Contains("طوارئ") || n.Contains("اسعاف") || n.Contains("emergency"))
                return "emergency";
            if (c == "radiology" || n.Contains("اشعه") || n.Contains("رنين") || n.Contains("radiology") || n.Contains("xray") || n.Contains("x-ray"))
                return "radiology";
            if (c == "pharmacy" || n.Contains("صيدليه") || n.Contains("تعقيم") || n.Contains("pharmacy") || n.Contains("steril"))
                return "pharmacy";
            if (c == "nurse_station" || n.Contains("تمريض") || n.Contains("ممرض") || n.Contains("nurse"))
                return "nurse_station";
            if (c == "patient_ward" || c == "ward" || n.Contains("عنبر") || n.Contains("مرضى") || n.Contains("تنويم") || n.Contains("ward") || n.Contains("patient"))
                return "patient_ward";
            if (c == "clinic" || n.Contains("عياده") || n.Contains("كشف") || n.Contains("clinic") || n.Contains("exam"))
                return "clinic";
            // School / Educational categories
            if (c == "computer_lab" || c == "science_lab" || c == "lab" || n.Contains("معمل") || n.Contains("مختبر") || n.Contains("حاسب") || n.Contains("كمبيوتر") || n.Contains("lab"))
                return c == "computer_lab" ? "computer_lab" : "science_lab";
            if (c == "library" || n.Contains("مكتبه") || n.Contains("قراءه") || n.Contains("library"))
                return "library";
            if (c == "teachers_room" || n.Contains("مدرسين") || n.Contains("معلمين") || n.Contains("teacher") || n.Contains("staff"))
                return "teachers_room";
            if (c == "admin_office" || c == "office" || n.Contains("اداره") || n.Contains("شئون") || n.Contains("مدير") || n.Contains("admin") || n.Contains("office"))
                return "admin_office";
            if (c == "auditorium" || c == "gym" || n.Contains("مسرح") || n.Contains("انشطه") || n.Contains("رياضيه") || n.Contains("auditorium") || n.Contains("gym"))
                return "auditorium";
            if (c == "canteen" || n.Contains("كانتين") || n.Contains("كافتيريا") || n.Contains("canteen") || n.Contains("cafeteria"))
                return "canteen";
            if (c == "classroom" || n.Contains("فصل") || n.Contains("محاضرات") || n.Contains("classroom") || n.Contains("lecture"))
                return "classroom";
            // Residential categories
            if (c == "master" || c == "master_bedroom" || n.Contains("ماستر") || n.Contains("رئيسيه") || n.Contains("master"))
                return "master_bedroom";
            if (c == "bedroom" || c == "bed" || n.Contains("نوم") || n.Contains("bed"))
                return "bedroom";
            if (c == "kitchen" || n.Contains("مطبخ") || n.Contains("kitchen"))
                return "kitchen";
            if (c == "living" || c == "family_living" || c == "hall" || n.Contains("معيشه") || n.Contains("صاله") || n.Contains("living"))
                return "living";
            if (c == "reception" || c == "salon" || c == "dining" || n.Contains("استقبال") || n.Contains("صالون") || n.Contains("سفره") || n.Contains("ريسيبشن") || n.Contains("reception"))
                return "reception";
            if (c == "dressing" || n.Contains("ملابس") || n.Contains("دريسنج") || n.Contains("dressing"))
                return "dressing";
            if (c == "storage" || n.Contains("مخزن") || n.Contains("storage"))
                return "storage";
            if (c == "staircase" || n.Contains("سلم") || n.Contains("درج") || n.Contains("stair"))
                return "staircase";
            return string.IsNullOrEmpty(c) ? "room" : c;
        }

        private static bool IsPrivateTerminalCategory(string cat)
        {
            return cat == "bedroom" || cat == "master_bedroom" || cat == "bathroom" ||
                   cat == "guest_wc" || cat == "ensuite" || cat == "dressing" || cat == "storage" ||
                   cat == "classroom" || cat == "science_lab" || cat == "computer_lab" || cat == "library" ||
                   cat == "teachers_room" || cat == "admin_office" || cat == "auditorium" || cat == "canteen" ||
                   cat == "operating_room" || cat == "icu" || cat == "patient_ward" || cat == "clinic" ||
                   cat == "radiology" || cat == "pharmacy" || cat == "emergency" || cat == "nurse_station";
        }

        private static bool IsCirculationCategory(string cat)
        {
            return cat == "corridor" || cat == "lobby" || cat == "living" || cat == "reception";
        }

        private static double DefaultDoorWidthForCategory(string cat)
        {
            if (cat == "operating_room" || cat == "icu" || cat == "patient_ward" || cat == "emergency" ||
                cat == "radiology" || cat == "corridor" || cat == "living" || cat == "reception" || cat == "auditorium")
                return 1.40;
            if (cat == "classroom" || cat == "science_lab" || cat == "computer_lab" || cat == "library" || cat == "canteen")
                return 1.10;
            if (cat == "clinic" || cat == "pharmacy" || cat == "nurse_station" || cat == "teachers_room" || cat == "admin_office")
                return 1.00;
            if (cat == "bathroom" || cat == "guest_wc" || cat == "ensuite" || cat == "dressing" || cat == "storage")
                return 0.80;
            return 0.90;
        }

        private static Dictionary<string, object> DesignArchitecturalFloorplan(Document doc, Dictionary<string, object> args)
        {
            Database db = doc.Database;
            string action = (GetStr(args, "action") ?? "build").Trim().ToLowerInvariant();
            double tWall = Math.Max(0.10, Math.Min(0.45, GetDouble(args, "wall_thickness_m", 0.20)));
            double[] originArr = GetDoubleArray(args, "origin_m");
            double originX = (originArr != null && originArr.Length >= 2) ? originArr[0] : 0.0;
            double originY = (originArr != null && originArr.Length >= 2) ? originArr[1] : 0.0;
            string entranceSide = (GetStr(args, "entrance_side") ?? "south").Trim().ToLowerInvariant();
            if (entranceSide != "south" && entranceSide != "north" && entranceSide != "east" && entranceSide != "west")
                entranceSide = "south";

            double? reqTotalW = GetNullableDouble(args, "total_width_m");
            double? reqTotalD = GetNullableDouble(args, "total_depth_m");
            bool autoBalance = GetBool(args, "auto_balance", true);
            bool replaceExisting = GetBool(args, "replace_existing", true);
            bool drawDims = GetBool(args, "draw_dimensions", true);
            bool drawWindows = GetBool(args, "draw_windows", true);
            bool zoom = GetBool(args, "zoom", true);
            bool sketchMode = GetBool(args, "sketch_mode", false);
            bool previewOnly = GetBool(args, "preview_only", false);
            bool autoConnectCirc = GetBool(args, "auto_connect_circulation", false);
            double? defaultDoorW = GetNullableDouble(args, "door_width_m");
            if (defaultDoorW.HasValue && (defaultDoorW.Value < 0.60 || defaultDoorW.Value > 2.50))
                defaultDoorW = null;
            string coordinateMode = (GetStr(args, "coordinate_mode") ?? "auto").Trim().ToLowerInvariant();

            List<object> bandsRaw = AsList(GetObj(args, "bands"));
            List<object> explicitRoomsRaw = AsList(GetObj(args, "rooms"));
            string buildingType = NormalizeBuildingType(GetStr(args, "building_type") ?? GetStr(args, "type"), args);
            bool autoLayout = GetBool(args, "auto_layout", false);
            double? reqTotalAreaM2 = GetNullableDouble(args, "total_area_m2") ?? GetNullableDouble(args, "area_m2");
            int? reqBedrooms = GetNullableInt(args, "bedrooms") ?? GetNullableInt(args, "bedrooms_count");
            if (sketchMode && explicitRoomsRaw.Count > 0) autoLayout = false;
            if (autoLayout || (bandsRaw.Count == 0 && explicitRoomsRaw.Count == 0 &&
                (reqTotalAreaM2.HasValue || reqBedrooms.HasValue || buildingType != "residential")))
            {
                double defaultArea = buildingType == "hospital" ? 500.0 : (buildingType == "school" ? 450.0 : 150.0);
                double autoArea = reqTotalAreaM2.HasValue && reqTotalAreaM2.Value > 20.0 ? reqTotalAreaM2.Value
                    : (reqTotalW.HasValue && reqTotalD.HasValue ? reqTotalW.Value * reqTotalD.Value : defaultArea);
                double solvedW, solvedD;
                bandsRaw = BuildOptimalBuildingBands(
                    buildingType, autoArea, reqTotalW, reqTotalD, tWall, args,
                    out solvedW, out solvedD);
                reqTotalW = solvedW;
                reqTotalD = solvedD;
                explicitRoomsRaw.Clear();
            }
            if (bandsRaw.Count == 0 && explicitRoomsRaw.Count == 0)
            {
                return Err("يجب تمرير `total_area_m2` + `building_type`/`bedrooms` (التوليد الذكي) أو مصفوفة `bands` أو `rooms` لبناء المخطط المعماري.");
            }

            List<string> closureErrors = new List<string>();
            List<string> codeWarnings = new List<string>();
            List<ArchRoomSpec> solvedRooms = new List<ArchRoomSpec>();
            double totalW = 0.0;
            double totalD = 0.0;

            if (bandsRaw.Count > 0)
            {
                bool fromTop = GetBool(args, "from_top", false);
                if (fromTop) bandsRaw.Reverse();

                int bandCount = bandsRaw.Count;
                double[] bandDepths = new double[bandCount];
                double knownDepthSum = 0.0;
                int flexDepthCount = 0;
                List<List<Dictionary<string, object>>> bandCells = new List<List<Dictionary<string, object>>>();

                for (int b = 0; b < bandCount; b++)
                {
                    Dictionary<string, object> bDict = AsDict(bandsRaw[b]);
                    if (bDict == null)
                    {
                        closureErrors.Add("Band #" + (b + 1) + " is not a valid object.");
                        continue;
                    }
                    double dVal = GetDouble(bDict, "depth_m", 0.0);
                    bandDepths[b] = dVal;
                    if (dVal > 0.05) knownDepthSum += dVal;
                    else flexDepthCount++;

                    List<object> rawCells = AsList(GetObj(bDict, "cells"));
                    List<Dictionary<string, object>> cellList = new List<Dictionary<string, object>>();
                    for (int c = 0; c < rawCells.Count; c++)
                    {
                        Dictionary<string, object> cd = AsDict(rawCells[c]);
                        if (cd != null) cellList.Add(cd);
                    }
                    if (cellList.Count == 0) closureErrors.Add("Band #" + (b + 1) + " has no cells.");
                    bandCells.Add(cellList);
                }

                if (closureErrors.Count > 0)
                    return Err(string.Join(" | ", closureErrors.ToArray()));

                double wallDepthSum = (bandCount + 1) * tWall;
                if (reqTotalD.HasValue && reqTotalD.Value > wallDepthSum + 0.5)
                {
                    totalD = reqTotalD.Value;
                    double targetClearD = totalD - wallDepthSum;
                    if (flexDepthCount > 0)
                    {
                        double remD = targetClearD - knownDepthSum;
                        if (remD <= 0.4 * flexDepthCount)
                        {
                            closureErrors.Add("مجموع أعماق الصفوف المعطاة (" + knownDepthSum.ToString("0.00", CultureInfo.InvariantCulture) + " م) + الجدران يتجاوز العمق الكلي (" + totalD.ToString("0.00", CultureInfo.InvariantCulture) + " م).");
                        }
                        else
                        {
                            double eachFlex = remD / flexDepthCount;
                            for (int b = 0; b < bandCount; b++)
                                if (bandDepths[b] <= 0.05) bandDepths[b] = Math.Round(eachFlex, 3);
                        }
                    }
                    else if (Math.Abs(knownDepthSum - targetClearD) > 0.03)
                    {
                        if (autoBalance)
                        {
                            double ratio = targetClearD / Math.Max(0.1, knownDepthSum);
                            for (int b = 0; b < bandCount; b++) bandDepths[b] = Math.Round(bandDepths[b] * ratio, 3);
                            codeWarnings.Add("تم ضبط أعماق الصفوف بنسبة متناسقة لتحقيق العمق الكلي الدقيق " + totalD.ToString("0.00", CultureInfo.InvariantCulture) + " م مع جدران " + (tWall * 100).ToString("0", CultureInfo.InvariantCulture) + " سم.");
                        }
                        else
                        {
                            closureErrors.Add("فرق إغلاق العمق (Y): صافي الصفوف + الجدران = " + (knownDepthSum + wallDepthSum).ToString("0.00", CultureInfo.InvariantCulture) + " م، بينما المطلوب " + totalD.ToString("0.00", CultureInfo.InvariantCulture) + " م.");
                        }
                    }
                }
                else
                {
                    for (int b = 0; b < bandCount; b++)
                        if (bandDepths[b] <= 0.05) bandDepths[b] = 3.60;
                    knownDepthSum = 0;
                    for (int b = 0; b < bandCount; b++) knownDepthSum += bandDepths[b];
                    totalD = knownDepthSum + wallDepthSum;
                }

                // Determine total width from explicit total_width_m or max band width
                double maxBandW = 0.0;
                for (int b = 0; b < bandCount; b++)
                {
                    List<Dictionary<string, object>> cells = bandCells[b];
                    double sumW = (cells.Count + 1) * tWall;
                    for (int c = 0; c < cells.Count; c++) sumW += Math.Max(0.0, GetDouble(cells[c], "width_m", 0.0));
                    if (sumW > maxBandW) maxBandW = sumW;
                }
                totalW = (reqTotalW.HasValue && reqTotalW.Value > 2.0) ? reqTotalW.Value : maxBandW;

                // Solve each band's cell X/Y rectangles accurately
                double curY = originY + tWall;
                int roomSeq = 1;
                for (int b = 0; b < bandCount; b++)
                {
                    double bd = bandDepths[b];
                    List<Dictionary<string, object>> cells = bandCells[b];
                    double wallsW = (cells.Count + 1) * tWall;
                    double targetClearW = totalW - wallsW;
                    double knownW = 0.0;
                    int flexWCount = 0;
                    double[] cellWidths = new double[cells.Count];

                    for (int c = 0; c < cells.Count; c++)
                    {
                        double cw = GetDouble(cells[c], "width_m", 0.0);
                        cellWidths[c] = cw;
                        if (cw > 0.05) knownW += cw;
                        else flexWCount++;
                    }

                    if (targetClearW <= 0.5)
                    {
                        closureErrors.Add("العرض الكلي " + totalW.ToString("0.00", CultureInfo.InvariantCulture) + " م لا يكفي لعدد الغرف + الجدران في الصف #" + (b + 1));
                        continue;
                    }

                    if (flexWCount > 0)
                    {
                        double remW = targetClearW - knownW;
                        if (remW <= 0.4 * flexWCount)
                        {
                            closureErrors.Add("مجموع عروض الغرف في الصف #" + (b + 1) + " يتجاوز العرض الكلي.");
                        }
                        else
                        {
                            double eachW = remW / flexWCount;
                            for (int c = 0; c < cells.Count; c++)
                                if (cellWidths[c] <= 0.05) cellWidths[c] = Math.Round(eachW, 3);
                        }
                    }
                    else if (Math.Abs(knownW - targetClearW) > 0.03)
                    {
                        if (autoBalance)
                        {
                            double ratio = targetClearW / Math.Max(0.1, knownW);
                            for (int c = 0; c < cells.Count; c++) cellWidths[c] = Math.Round(cellWidths[c] * ratio, 3);
                            codeWarnings.Add("تم موازنة عرض الصف #" + (b + 1) + " ليغلق تماماً عند " + totalW.ToString("0.00", CultureInfo.InvariantCulture) + " م.");
                        }
                        else
                        {
                            closureErrors.Add("فرق إغلاق العرض في الصف #" + (b + 1) + ": المجموع بالجدران = " + (knownW + wallsW).ToString("0.00", CultureInfo.InvariantCulture) + " م مقابل المطلوب " + totalW.ToString("0.00", CultureInfo.InvariantCulture) + " م.");
                        }
                    }

                    // Snap rounding drift onto widest cell in band so X1 of last cell == originX + totalW - tWall
                    double checkClearW = 0.0;
                    int widestIdx = 0;
                    for (int c = 0; c < cells.Count; c++)
                    {
                        checkClearW += cellWidths[c];
                        if (cellWidths[c] > cellWidths[widestIdx]) widestIdx = c;
                    }
                    cellWidths[widestIdx] += (targetClearW - checkClearW);

                    double curX = originX + tWall;
                    for (int c = 0; c < cells.Count; c++)
                    {
                        Dictionary<string, object> cd = cells[c];
                        double cw = cellWidths[c];
                        List<object> subRows = AsList(GetObj(cd, "sub_rows"));
                        if (subRows.Count > 0)
                        {
                            double subWallSum = (subRows.Count - 1) * tWall;
                            double subClearTarget = bd - subWallSum;
                            double knownSubD = 0.0;
                            int flexSub = 0;
                            double[] subDs = new double[subRows.Count];
                            for (int sr = 0; sr < subRows.Count; sr++)
                            {
                                Dictionary<string, object> srd = AsDict(subRows[sr]);
                                double sd = srd != null ? GetDouble(srd, "depth_m", 0.0) : 0.0;
                                subDs[sr] = sd;
                                if (sd > 0.05) knownSubD += sd;
                                else flexSub++;
                            }
                            if (subClearTarget <= 0.5)
                            {
                                closureErrors.Add("عمق الصف #" + (b + 1) + " غير كافٍ لتقسيمه رأسياً.");
                            }
                            else
                            {
                                if (flexSub > 0)
                                {
                                    double remSub = subClearTarget - knownSubD;
                                    for (int sr = 0; sr < subRows.Count; sr++)
                                        if (subDs[sr] <= 0.05) subDs[sr] = remSub / flexSub;
                                }
                                else if (Math.Abs(knownSubD - subClearTarget) > 0.02)
                                {
                                    double ratio = subClearTarget / Math.Max(0.1, knownSubD);
                                    for (int sr = 0; sr < subRows.Count; sr++) subDs[sr] *= ratio;
                                }

                                double subY = curY;
                                for (int sr = 0; sr < subRows.Count; sr++)
                                {
                                    Dictionary<string, object> srd = AsDict(subRows[sr]);
                                    if (srd == null) continue;
                                    string rName = GetStr(srd, "name") ?? ("Room " + roomSeq);
                                    string rCat = NormalizeArchCategory(GetStr(srd, "category"), rName);
                                    ArchRoomSpec rm = new ArchRoomSpec
                                    {
                                        Id = "R" + (roomSeq++),
                                        Name = rName,
                                        Category = rCat,
                                        EnsuiteFor = GetStr(srd, "ensuite_for") ?? "",
                                        X0 = curX,
                                        Y0 = subY,
                                        X1 = curX + cw,
                                        Y1 = subY + subDs[sr]
                                    };
                                    solvedRooms.Add(rm);
                                    subY += subDs[sr] + tWall;
                                }
                            }
                        }
                        else
                        {
                            string rName = GetStr(cd, "name") ?? ("Room " + roomSeq);
                            string rCat = NormalizeArchCategory(GetStr(cd, "category"), rName);
                            ArchRoomSpec rm = new ArchRoomSpec
                            {
                                Id = "R" + (roomSeq++),
                                Name = rName,
                                Category = rCat,
                                EnsuiteFor = GetStr(cd, "ensuite_for") ?? "",
                                X0 = curX,
                                Y0 = curY,
                                X1 = curX + cw,
                                Y1 = curY + bd
                            };
                            solvedRooms.Add(rm);
                        }
                        curX += cw + tWall;
                    }
                    curY += bd + tWall;
                }
            }
            else
            {
                // Explicit rooms mode (supports rectangular rooms AND rectilinear vertices_m polygons for L-shaped/custom sketches)
                if (!GetBool(args, "sketch_mode_explicit_set", false) && args.ContainsKey("explicit_doors"))
                    sketchMode = GetBool(args, "sketch_mode", true);

                List<List<Point2d>> polyRawList = new List<List<Point2d>>();
                List<Dictionary<string, object>> rectMetaList = new List<Dictionary<string, object>>();
                for (int i = 0; i < explicitRoomsRaw.Count; i++)
                {
                    Dictionary<string, object> rd = AsDict(explicitRoomsRaw[i]);
                    if (rd == null) continue;
                    string rName = GetStr(rd, "name") ?? ("Room " + (i + 1));
                    string rCat = NormalizeArchCategory(GetStr(rd, "category"), rName);
                    string rId = "R" + (i + 1);
                    string ensuiteFor = GetStr(rd, "ensuite_for") ?? "";

                    List<Point2d> poly = ParseArchVerticesArray(GetObj(rd, "vertices_m") ?? GetObj(rd, "polygon_m"), originX, originY);
                    if (poly != null && poly.Count >= 4)
                    {
                        polyRawList.Add(poly);
                        rectMetaList.Add(new Dictionary<string, object>
                        {
                            { "kind", "poly" }, { "poly_idx", polyRawList.Count - 1 },
                            { "id", rId }, { "name", rName }, { "cat", rCat }, { "ensuite_for", ensuiteFor }
                        });
                    }
                    else
                    {
                        double rx = originX + GetDouble(rd, "x_m", 0.0);
                        double ry = originY + GetDouble(rd, "y_m", 0.0);
                        double rw = GetDouble(rd, "width_m", 0.0);
                        double rdp = GetDouble(rd, "depth_m", 0.0);
                        if (rw <= 0.3 || rdp <= 0.3)
                        {
                            closureErrors.Add("الغرفة #" + (i + 1) + " لها أبعاد غير صالحة (" + rw + "x" + rdp + ").");
                            continue;
                        }
                        rectMetaList.Add(new Dictionary<string, object>
                        {
                            { "kind", "rect" }, { "id", rId }, { "name", rName }, { "cat", rCat }, { "ensuite_for", ensuiteFor },
                            { "x0", rx }, { "y0", ry }, { "x1", rx + rw }, { "y1", ry + rdp }
                        });
                    }
                }

                // Expand raw shapes temporarily to detect centerline touching edges vs clear-gap coords
                List<double[]> tempBoxes = new List<double[]>();
                for (int i = 0; i < rectMetaList.Count; i++)
                {
                    Dictionary<string, object> m = rectMetaList[i];
                    if ((string)m["kind"] == "poly")
                    {
                        List<double[]> parts = DecomposeRectilinearPolygonToRects(polyRawList[(int)m["poly_idx"]]);
                        for (int p = 0; p < parts.Count; p++) tempBoxes.Add(parts[p]);
                    }
                    else
                    {
                        tempBoxes.Add(new double[] { (double)m["x0"], (double)m["y0"], (double)m["x1"], (double)m["y1"] });
                    }
                }

                int touchingEdges = 0;
                int clearWallGaps = 0;
                for (int i = 0; i < tempBoxes.Count; i++)
                {
                    for (int j = i + 1; j < tempBoxes.Count; j++)
                    {
                        double[] a = tempBoxes[i], b = tempBoxes[j];
                        double ovX = Math.Min(a[2], b[2]) - Math.Max(a[0], b[0]);
                        double ovY = Math.Min(a[3], b[3]) - Math.Max(a[1], b[1]);
                        if (ovY > 0.25)
                        {
                            double gx = Math.Max(a[0], b[0]) - Math.Min(a[2], b[2]);
                            if (Math.Abs(gx) < 0.04) touchingEdges++;
                            else if (gx >= tWall * 0.5 && gx <= tWall * 1.5) clearWallGaps++;
                        }
                        if (ovX > 0.25)
                        {
                            double gy = Math.Max(a[1], b[1]) - Math.Min(a[3], b[3]);
                            if (Math.Abs(gy) < 0.04) touchingEdges++;
                            else if (gy >= tWall * 0.5 && gy <= tWall * 1.5) clearWallGaps++;
                        }
                    }
                }

                bool useCenterlineInset = (coordinateMode == "centerline") ||
                    (coordinateMode != "clear" && touchingEdges > 0 && clearWallGaps == 0);
                double insetM = useCenterlineInset ? (tWall * 0.5) : 0.0;

                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                for (int i = 0; i < rectMetaList.Count; i++)
                {
                    Dictionary<string, object> m = rectMetaList[i];
                    string rId = (string)m["id"];
                    string rName = (string)m["name"];
                    string rCat = (string)m["cat"];
                    string ensuiteFor = (string)m["ensuite_for"];

                    if ((string)m["kind"] == "poly")
                    {
                        List<Point2d> rawPoly = polyRawList[(int)m["poly_idx"]];
                        List<Point2d> finalPoly = useCenterlineInset ? (InsetRectilinearPolygon(rawPoly, insetM) ?? rawPoly) : rawPoly;
                        List<double[]> parts = DecomposeRectilinearPolygonToRects(finalPoly);
                        if (parts.Count == 0)
                        {
                            closureErrors.Add("الغرفة '" + rName + "' لها مضلع غير متعامد أو منهار.");
                            continue;
                        }
                        double polyArea = Math.Abs(ComputePolygonAreaSigned(finalPoly));
                        int bestIdx = 0;
                        double bestArea = -1.0;
                        for (int p = 0; p < parts.Count; p++)
                        {
                            double pa = (parts[p][2] - parts[p][0]) * (parts[p][3] - parts[p][1]);
                            if (pa > bestArea) { bestArea = pa; bestIdx = p; }
                        }
                        double lblX = (parts[bestIdx][0] + parts[bestIdx][2]) * 0.5;
                        double lblY = (parts[bestIdx][1] + parts[bestIdx][3]) * 0.5;
                        for (int p = 0; p < parts.Count; p++)
                        {
                            ArchRoomSpec rm = new ArchRoomSpec
                            {
                                Id = rId,
                                Name = rName,
                                Category = rCat,
                                EnsuiteFor = ensuiteFor,
                                X0 = parts[p][0],
                                Y0 = parts[p][1],
                                X1 = parts[p][2],
                                Y1 = parts[p][3],
                                PolygonVertsM = (p == 0) ? finalPoly : null,
                                IsPrimaryPart = (p == 0),
                                CustomAreaM2 = polyArea,
                                LabelXm = lblX,
                                LabelYm = lblY
                            };
                            solvedRooms.Add(rm);
                            if (rm.X0 < minX) minX = rm.X0;
                            if (rm.Y0 < minY) minY = rm.Y0;
                            if (rm.X1 > maxX) maxX = rm.X1;
                            if (rm.Y1 > maxY) maxY = rm.Y1;
                        }
                    }
                    else
                    {
                        double x0 = (double)m["x0"] + insetM;
                        double y0 = (double)m["y0"] + insetM;
                        double x1 = (double)m["x1"] - insetM;
                        double y1 = (double)m["y1"] - insetM;
                        if (x1 - x0 <= 0.25 || y1 - y0 <= 0.25)
                        {
                            closureErrors.Add("الغرفة '" + rName + "' صغيرة جداً بعد طرح سماكة الجدار.");
                            continue;
                        }
                        ArchRoomSpec rm = new ArchRoomSpec
                        {
                            Id = rId,
                            Name = rName,
                            Category = rCat,
                            EnsuiteFor = ensuiteFor,
                            X0 = x0,
                            Y0 = y0,
                            X1 = x1,
                            Y1 = y1,
                            IsPrimaryPart = true
                        };
                        solvedRooms.Add(rm);
                        if (rm.X0 < minX) minX = rm.X0;
                        if (rm.Y0 < minY) minY = rm.Y0;
                        if (rm.X1 > maxX) maxX = rm.X1;
                        if (rm.Y1 > maxY) maxY = rm.Y1;
                    }
                }

                if (solvedRooms.Count > 0)
                {
                    totalW = (maxX - minX) + 2.0 * tWall;
                    totalD = (maxY - minY) + 2.0 * tWall;
                    originX = minX - tWall;
                    originY = minY - tWall;
                }

                // Check genuine room overlap (different room IDs only; auto-trim sliver overlaps <= tWall in sketchMode)
                for (int i = 0; i < solvedRooms.Count; i++)
                {
                    for (int j = i + 1; j < solvedRooms.Count; j++)
                    {
                        if (string.Equals(solvedRooms[i].Id, solvedRooms[j].Id, StringComparison.OrdinalIgnoreCase)) continue;
                        double ox = Math.Min(solvedRooms[i].X1, solvedRooms[j].X1) - Math.Max(solvedRooms[i].X0, solvedRooms[j].X0);
                        double oy = Math.Min(solvedRooms[i].Y1, solvedRooms[j].Y1) - Math.Max(solvedRooms[i].Y0, solvedRooms[j].Y0);
                        if (ox > 0.01 && oy > 0.01)
                            closureErrors.Add("تداخل هندسي بين '" + solvedRooms[i].Name + "' و '" + solvedRooms[j].Name + "'.");
                    }
                }
            }

            if (closureErrors.Count > 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "stage", "dimension_closure_gate" },
                    { "error", "فشل التحقق الرياضي للمقاسات: " + string.Join(" | ", closureErrors.ToArray()) },
                    { "closure_errors", closureErrors }
                };
            }

            // Egyptian Code minimum dimension checks
            for (int i = 0; i < solvedRooms.Count; i++)
            {
                ArchRoomSpec rm = solvedRooms[i];
                if (!rm.IsPrimaryPart) continue;
                double minDim = Math.Min(rm.WidthM, rm.DepthM);
                if ((rm.Category == "bedroom" || rm.Category == "master_bedroom" || rm.Category == "living" || rm.Category == "reception") &&
                    (minDim < 2.50 - 0.02 || rm.AreaM2 < 7.5 - 0.05))
                {
                    codeWarnings.Add("تحذير الكود المصري: '" + rm.Name + "' (" + rm.WidthM.ToString("0.00", CultureInfo.InvariantCulture) + "x" + rm.DepthM.ToString("0.00", CultureInfo.InvariantCulture) + " م) أقل من الحد الأدنى الموصى به لغرف المعيشة/النوم (عرض >= 2.50 م، مساحة >= 7.5 م²).");
                }
                else if (rm.Category == "corridor" && minDim < 1.10 - 0.02)
                {
                    codeWarnings.Add("تحذير الكود المصري: الممر '" + rm.Name + "' عرضه " + minDim.ToString("0.00", CultureInfo.InvariantCulture) + " م (يفضل >= 1.20 م).");
                }
            }

            // Build deterministic wall segments + doors + windows + run BFS Connectivity Gate
            List<ArchWallSegment> wallSegments;
            List<ArchDoorOpening> doors;
            List<ArchWindowOpening> windows;
            List<string> connectivityErrors;
            SolveArchWallsDoorsWindowsAndConnectivity(
                solvedRooms, originX, originY, totalW, totalD, tWall, entranceSide,
                AsList(GetObj(args, "explicit_doors")),
                AsList(GetObj(args, "explicit_windows")),
                sketchMode, autoConnectCirc, defaultDoorW, drawWindows,
                out wallSegments, out doors, out windows, out connectivityErrors, codeWarnings);

            if (connectivityErrors.Count > 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "stage", "connectivity_topology_gate" },
                    { "error", "فشل التحقق المعماري من المداخل والخصوصية: " + string.Join(" | ", connectivityErrors.ToArray()) },
                    { "connectivity_errors", connectivityErrors },
                    { "warnings", codeWarnings }
                };
            }

            List<Dictionary<string, object>> roomPayload = new List<Dictionary<string, object>>();
            for (int i = 0; i < solvedRooms.Count; i++)
            {
                ArchRoomSpec rm = solvedRooms[i];
                if (!rm.IsPrimaryPart) continue;
                roomPayload.Add(new Dictionary<string, object>
                {
                    { "id", rm.Id },
                    { "name", rm.Name },
                    { "category", rm.Category },
                    { "net_width_m", Math.Round(rm.WidthM, 2) },
                    { "net_depth_m", Math.Round(rm.DepthM, 2) },
                    { "bounds_m", new double[] { Math.Round(rm.X0, 2), Math.Round(rm.Y0, 2), Math.Round(rm.X1, 2), Math.Round(rm.Y1, 2) } },
                    { "area_m2", Math.Round(rm.AreaM2, 2) },
                    { "has_exterior_window", rm.HasExteriorWindow },
                    { "window_area_m2", Math.Round(rm.WindowAreaM2, 2) },
                    { "connected_to", rm.ConnectedTo }
                });
            }

            if (action == "validate_only")
            {
                return Ok(new Dictionary<string, object>
                {
                    { "validated", true },
                    { "stage", "validate_only" },
                    { "total_width_m", Math.Round(totalW, 2) },
                    { "total_depth_m", Math.Round(totalD, 2) },
                    { "footprint_area_m2", Math.Round(totalW * totalD, 2) },
                    { "wall_thickness_m", tWall },
                    { "connectivity_verified", true },
                    { "doors_planned", doors.Count },
                    { "windows_planned", windows.Count },
                    { "warnings", codeWarnings },
                    { "rooms", roomPayload }
                });
            }

            // Build actual CAD entities inside AutoCAD ModelSpace
            double unitsPerM = 1.0;
            bool switchedToModel = false;
            try { if (!db.TileMode) { db.TileMode = true; switchedToModel = true; } } catch (System.Exception __swallowed1) { CadDiagnosticLog.Warn("CadArchitecturalLayoutTools:L798", __swallowed1); }

            List<ObjectId> createdIds = new List<ObjectId>();
            List<ObjectId> erasedIds = new List<ObjectId>();
            Extents3d? planExt = null;

            using (DocumentLock docLock = doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    // Use Meters (1.0) on empty drawings and set INSUNITS=Meters cleanly; otherwise match drawing scale
                    int nonAiCount = 0;
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    Dictionary<string, bool> layerHiddenFlags = BuildLayerHiddenMap(db, tr);

                    string lWalls = EnsureLayerSafe(db, tr, "A-WALLS", 7, "Continuous");
                    string lRooms = EnsureLayerSafe(db, tr, "A-ROOMS", 8, "DASHED");
                    string lDoors = EnsureLayerSafe(db, tr, "A-DOORS-WINDOWS", 4, "Continuous");
                    string lGarden = EnsureLayerSafe(db, tr, "A-GARDEN", 3, "Continuous");
                    string lText = EnsureLayerSafe(db, tr, "A-TEXT", 2, "Continuous");
                    string lDim = EnsureLayerSafe(db, tr, "A-DIM", 9, "Continuous");
                    try
                    {
                        LayerTable ltDim = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                        if (ltDim.Has(lDim))
                        {
                            LayerTableRecord ltrDim = (LayerTableRecord)tr.GetObject(ltDim[lDim], OpenMode.ForWrite);
                            if (ltrDim.Color.ColorIndex == 6)
                                ltrDim.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 9);
                        }
                    }
                    catch (System.Exception __swallowedDimClr) { CadDiagnosticLog.Warn("CadArchitecturalLayoutTools:DimLayerColor", __swallowedDimClr); }

                    HashSet<string> archLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        lWalls, lRooms, lDoors, lGarden, lText, lDim,
                        "A-WALL", "A-DOOR", "A-WINDOW", "A-FURN"
                    };
                    if (replaceExisting)
                    {
                        foreach (ObjectId oid in ms)
                        {
                            Entity oe = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                            if (oe == null || oe.IsErased) continue;
                            if (archLayers.Contains(oe.Layer ?? ""))
                            {
                                oe.UpgradeOpen();
                                oe.Erase(true);
                                erasedIds.Add(oid);
                            }
                        }
                    }

                    // Re-count remaining non-AI, non-replaced entities so replacing a stale mm template cleanly resets INSUNITS to Meters
                    nonAiCount = 0;
                    foreach (ObjectId oid in ms)
                    {
                        Entity oe = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (oe == null || oe.IsErased || IsAiAnnotationLayer(oe.Layer)) continue;
                        nonAiCount++;
                    }
                    if (nonAiCount == 0)
                    {
                        try { db.Insunits = UnitsValue.Meters; } catch (System.Exception __swallowed2) { CadDiagnosticLog.Warn("CadArchitecturalLayoutTools:L851", __swallowed2); }
                        unitsPerM = 1.0;
                    }
                    else
                    {
                        bool scInf;
                        string scWarn;
                        unitsPerM = ResolveLightingUnitsPerMeter(db, ms, tr, layerHiddenFlags, out scInf, out scWarn);
                        if (unitsPerM <= 1e-9) unitsPerM = 1.0;
                    }

                    ObjectId uStyle = EnsureUnicodeTextStyle(db, tr);

                    // 1. Draw A-ROOMS clean closed Polylines (read by lighting_design_engine & DIALux)
                    for (int i = 0; i < solvedRooms.Count; i++)
                    {
                        ArchRoomSpec rm = solvedRooms[i];
                        if (!rm.IsPrimaryPart) continue;
                        Polyline pl = new Polyline();
                        pl.Layer = lRooms;
                        pl.ColorIndex = 256;
                        if (rm.PolygonVertsM != null && rm.PolygonVertsM.Count >= 3)
                        {
                            for (int vi = 0; vi < rm.PolygonVertsM.Count; vi++)
                                pl.AddVertexAt(vi, new Point2d(rm.PolygonVertsM[vi].X * unitsPerM, rm.PolygonVertsM[vi].Y * unitsPerM), 0, 0, 0);
                        }
                        else
                        {
                            pl.AddVertexAt(0, new Point2d(rm.X0 * unitsPerM, rm.Y0 * unitsPerM), 0, 0, 0);
                            pl.AddVertexAt(1, new Point2d(rm.X1 * unitsPerM, rm.Y0 * unitsPerM), 0, 0, 0);
                            pl.AddVertexAt(2, new Point2d(rm.X1 * unitsPerM, rm.Y1 * unitsPerM), 0, 0, 0);
                            pl.AddVertexAt(3, new Point2d(rm.X0 * unitsPerM, rm.Y1 * unitsPerM), 0, 0, 0);
                        }
                        pl.Closed = true;
                        ms.AppendEntity(pl);
                        tr.AddNewlyCreatedDBObject(pl, true);
                        createdIds.Add(pl.ObjectId);
                        rm.Handle = pl.Handle.ToString();
                        try
                        {
                            string xPayload = rm.Id + "|" + rm.Category + "|" + rm.Name;
                            EnsureRegApp(db, tr, "AIENG_ARCH_ROOM");
                            pl.XData = new ResultBuffer(
                                new TypedValue((int)DxfCode.ExtendedDataRegAppName, "AIENG_ARCH_ROOM"),
                                new TypedValue((int)DxfCode.ExtendedDataAsciiString, xPayload));
                        }
                        catch (System.Exception __swallowed3) { CadDiagnosticLog.Warn("CadArchitecturalLayoutTools:L897", __swallowed3); }

                        // Centered room label on A-TEXT
                        double textH = Math.Max(0.08 * unitsPerM, Math.Min(0.15 * unitsPerM, Math.Min(rm.WidthM, rm.DepthM) * 0.065 * unitsPerM));
                        MText mt = new MText();
                        mt.SetDatabaseDefaults(db);
                        mt.Layer = lText;
                        mt.ColorIndex = 256;
                        mt.TextStyleId = uStyle;
                        mt.TextHeight = textH;
                        mt.Width = 0.0;
                        mt.Attachment = AttachmentPoint.MiddleCenter;
                        mt.Location = new Point3d(rm.Cx * unitsPerM, rm.Cy * unitsPerM, 0.0);
                        mt.Contents = rm.Name + "\\P" +
                                      (rm.PolygonVertsM != null && rm.PolygonVertsM.Count > 4
                                          ? (rm.AreaM2.ToString("0.0", CultureInfo.InvariantCulture) + " m²")
                                          : (rm.WidthM.ToString("0.00", CultureInfo.InvariantCulture) + "x" +
                                             rm.DepthM.ToString("0.00", CultureInfo.InvariantCulture) + "m (" +
                                             rm.AreaM2.ToString("0.0", CultureInfo.InvariantCulture) + " m²)"));
                        ms.AppendEntity(mt);
                        tr.AddNewlyCreatedDBObject(mt, true);
                        createdIds.Add(mt.ObjectId);
                    }

                    // 2. Draw double-line 20cm walls cut accurately around door openings on A-WALLS
                    DrawCutArchitecturalWalls(db, ms, tr, lWalls, unitsPerM, wallSegments, doors, windows, createdIds);

                    // 3. Draw Doors (jambs, leaf, 90-deg swing arc) and Windows on A-DOORS-WINDOWS
                    DrawArchitecturalDoorsAndWindows(db, ms, tr, lDoors, unitsPerM, tWall, doors, windows, createdIds);

                    // 4. Optional Front Garden + Entrance Walkway on A-GARDEN
                    Dictionary<string, object> gardenDict = AsDict(GetObj(args, "front_garden"));
                    if (gardenDict != null)
                    {
                        double gDepth = Math.Max(1.0, GetDouble(gardenDict, "depth_m", 6.0));
                        double gWidth = Math.Max(2.0, GetDouble(gardenDict, "width_m", totalW));
                        string gLabel = GetStr(gardenDict, "label") ?? "الحديقة الأمامية";
                        double gx0 = originX + (totalW - gWidth) * 0.5;
                        double gy0 = (entranceSide == "north") ? (originY + totalD) : (originY - gDepth);
                        double gy1 = (entranceSide == "north") ? (originY + totalD + gDepth) : originY;

                        Polyline gPl = new Polyline();
                        gPl.Layer = lGarden;
                        gPl.ColorIndex = 3;
                        gPl.AddVertexAt(0, new Point2d(gx0 * unitsPerM, gy0 * unitsPerM), 0, 0, 0);
                        gPl.AddVertexAt(1, new Point2d((gx0 + gWidth) * unitsPerM, gy0 * unitsPerM), 0, 0, 0);
                        gPl.AddVertexAt(2, new Point2d((gx0 + gWidth) * unitsPerM, gy1 * unitsPerM), 0, 0, 0);
                        gPl.AddVertexAt(3, new Point2d(gx0 * unitsPerM, gy1 * unitsPerM), 0, 0, 0);
                        gPl.Closed = true;
                        ms.AppendEntity(gPl);
                        tr.AddNewlyCreatedDBObject(gPl, true);
                        createdIds.Add(gPl.ObjectId);

                        MText gMt = new MText();
                        gMt.SetDatabaseDefaults(db);
                        gMt.Layer = lGarden;
                        gMt.ColorIndex = 3;
                        gMt.TextStyleId = uStyle;
                        gMt.TextHeight = 0.24 * unitsPerM;
                        gMt.Attachment = AttachmentPoint.MiddleCenter;
                        gMt.Location = new Point3d((gx0 + gWidth * 0.5) * unitsPerM, (gy0 + gDepth * 0.5) * unitsPerM, 0.0);
                        gMt.Contents = gLabel + "\\P" + gWidth.ToString("0.00", CultureInfo.InvariantCulture) + "x" + gDepth.ToString("0.00", CultureInfo.InvariantCulture) + "m (" + (gWidth * gDepth).ToString("0.0", CultureInfo.InvariantCulture) + " m²)";
                        ms.AppendEntity(gMt);
                        tr.AddNewlyCreatedDBObject(gMt, true);
                        createdIds.Add(gMt.ObjectId);
                    }

                    // 5. Outer Overall + Sketch Per-Segment Dimensions on A-DIM
                    if (drawDims)
                    {
                        double overallOff = sketchMode ? 1.15 : 0.90;
                        AddArchDimension(db, ms, tr, lDim, unitsPerM,
                            new Point3d(originX * unitsPerM, (originY + totalD) * unitsPerM, 0),
                            new Point3d((originX + totalW) * unitsPerM, (originY + totalD) * unitsPerM, 0),
                            new Point3d((originX + totalW * 0.5) * unitsPerM, (originY + totalD + overallOff) * unitsPerM, 0),
                            totalW.ToString("0.00", CultureInfo.InvariantCulture) + " m", createdIds);
                        AddArchDimension(db, ms, tr, lDim, unitsPerM,
                            new Point3d((originX + totalW) * unitsPerM, originY * unitsPerM, 0),
                            new Point3d((originX + totalW) * unitsPerM, (originY + totalD) * unitsPerM, 0),
                            new Point3d((originX + totalW + overallOff) * unitsPerM, (originY + totalD * 0.5) * unitsPerM, 0),
                            totalD.ToString("0.00", CultureInfo.InvariantCulture) + " m", createdIds);

                        if (sketchMode)
                        {
                            double segOff = 0.50;
                            for (int si = 0; si < wallSegments.Count; si++)
                            {
                                ArchWallSegment ws = wallSegments[si];
                                if (!ws.IsExterior) continue;
                                double segLen = ws.EndCoord - ws.StartCoord;
                                if (segLen < 0.85) continue;
                                // Avoid duplicating overall top/right dimensions on a single-wall straight side
                                if (ws.IsHorizontal && !string.IsNullOrEmpty(ws.RoomNeg) && Math.Abs((segLen + tWall) - totalW) < 0.08)
                                    continue;
                                if (!ws.IsHorizontal && !string.IsNullOrEmpty(ws.RoomNeg) && Math.Abs((segLen + tWall) - totalD) < 0.08)
                                    continue;
                                string lbl = segLen.ToString("0.00", CultureInfo.InvariantCulture) + " m";
                                if (ws.IsHorizontal)
                                {
                                    double dir = string.IsNullOrEmpty(ws.RoomNeg) ? -1.0 : 1.0;
                                    AddArchDimension(db, ms, tr, lDim, unitsPerM,
                                        new Point3d(ws.StartCoord * unitsPerM, ws.CenterCoord * unitsPerM, 0),
                                        new Point3d(ws.EndCoord * unitsPerM, ws.CenterCoord * unitsPerM, 0),
                                        new Point3d(((ws.StartCoord + ws.EndCoord) * 0.5) * unitsPerM, (ws.CenterCoord + dir * segOff) * unitsPerM, 0),
                                        lbl, createdIds);
                                }
                                else
                                {
                                    double dir = string.IsNullOrEmpty(ws.RoomNeg) ? -1.0 : 1.0;
                                    AddArchDimension(db, ms, tr, lDim, unitsPerM,
                                        new Point3d(ws.CenterCoord * unitsPerM, ws.StartCoord * unitsPerM, 0),
                                        new Point3d(ws.CenterCoord * unitsPerM, ws.EndCoord * unitsPerM, 0),
                                        new Point3d((ws.CenterCoord + dir * segOff) * unitsPerM, ((ws.StartCoord + ws.EndCoord) * 0.5) * unitsPerM, 0),
                                        lbl, createdIds);
                                }
                            }
                        }
                    }

                    foreach (ObjectId cid in createdIds)
                    {
                        Entity ce = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                        if (ce == null) continue;
                        if (previewOnly)
                        {
                            ce.UpgradeOpen();
                            DrawingExecutionCommands.TagEntityForReview(db, tr, ce);
                        }
                        try
                        {
                            Extents3d ex = ce.GeometricExtents;
                            if (!IsFiniteBounds(ex)) continue;
                            if (!planExt.HasValue) planExt = ex;
                            else { Extents3d m = planExt.Value; m.AddExtents(ex); planExt = m; }
                        }
                        catch (System.Exception __swallowed4) { CadDiagnosticLog.Warn("CadArchitecturalLayoutTools:L1022", __swallowed4); }
                    }

                    db.UpdateExt(false);
                    tr.Commit();
                }

                // Store active plan state for downstream MEP tools
                ArchPlanState state = new ArchPlanState
                {
                    OriginXm = originX,
                    OriginYm = originY,
                    TotalWidthM = totalW,
                    TotalDepthM = totalD,
                    WallThicknessM = tWall,
                    UnitsPerM = unitsPerM,
                    BuildingType = buildingType,
                    EntranceSide = entranceSide,
                    Rooms = solvedRooms,
                    Doors = doors,
                    Windows = windows
                };
                lock (s_lastCoordLock)
                {
                    EnsureDocDestroyedHook();
                    s_archPlanByDb[db.UnmanagedObject] = state;
                }

                if (createdIds.Count > 0 || erasedIds.Count > 0)
                {
                    CadUndoEntry undo = new CadUndoEntry();
                    undo.ToolName = "design_architectural_floorplan";
                    undo.Summary = "Architectural Floorplan (" + buildingType + ", " + solvedRooms.Count + " rooms, " + doors.Count + " doors, " + (totalW * totalD).ToString("0.0", CultureInfo.InvariantCulture) + " m²)";
                    undo.CreatedIds.AddRange(createdIds);
                    undo.ErasedIds.AddRange(erasedIds);
                    PushUndoEntry(doc, undo);
                }

                if (zoom && planExt.HasValue && IsFiniteBounds(planExt.Value))
                    ZoomToExtents3d(doc, planExt.Value, 1.15);
                else
                    doc.Editor.Regen();
                doc.Editor.UpdateScreen();
            }

            // Update room payload handles
            for (int i = 0; i < solvedRooms.Count && i < roomPayload.Count; i++)
                roomPayload[i]["handle"] = solvedRooms[i].Handle;

            return Ok(new Dictionary<string, object>
            {
                { "stage", "built_and_verified" },
                { "building_type", buildingType },
                { "units_per_m", unitsPerM },
                { "total_width_m", Math.Round(totalW, 2) },
                { "total_depth_m", Math.Round(totalD, 2) },
                { "footprint_area_m2", Math.Round(totalW * totalD, 2) },
                { "wall_thickness_m", tWall },
                { "connectivity_verified", true },
                { "doors_count", doors.Count },
                { "windows_count", windows.Count },
                { "created_count", createdIds.Count },
                { "erased_count", erasedIds.Count },
                { "switched_to_model", switchedToModel },
                { "preview_only", previewOnly },
                { "warnings", codeWarnings },
                { "rooms", roomPayload }
            });
        }

        private static List<object> BuildOptimalBuildingBands(
            string buildingType,
            double targetAreaM2,
            double? reqW,
            double? reqD,
            double tWall,
            Dictionary<string, object> args,
            out double totalW,
            out double totalD)
        {
            if (buildingType == "school")
            {
                return BuildOptimalSchoolBands(targetAreaM2, reqW, reqD, tWall, args, out totalW, out totalD);
            }
            if (buildingType == "hospital")
            {
                return BuildOptimalHospitalBands(targetAreaM2, reqW, reqD, tWall, args, out totalW, out totalD);
            }
            int? reqBed = GetNullableInt(args, "bedrooms") ?? GetNullableInt(args, "bedrooms_count");
            int beds = Math.Max(1, Math.Min(6, reqBed.HasValue ? reqBed.Value : 3));
            int baths = Math.Max(1, Math.Min(3, GetInt(args, "bathrooms", GetInt(args, "bathrooms_count", targetAreaM2 >= 120.0 ? 2 : 1))));
            bool hasKitchen = GetBool(args, "has_kitchen", true);
            bool hasLiving = GetBool(args, "has_living", targetAreaM2 >= 115.0);
            bool hasEntrance = GetBool(args, "has_entrance", true);
            return BuildOptimalEgyptianCodeBands(
                targetAreaM2, reqW, reqD, tWall,
                beds, baths, hasKitchen, hasLiving, hasEntrance,
                out totalW, out totalD);
        }

        private static List<object> BuildOptimalSchoolBands(
            double targetAreaM2,
            double? reqW,
            double? reqD,
            double tWall,
            Dictionary<string, object> args,
            out double totalW,
            out double totalD)
        {
            int classrooms = Math.Max(2, Math.Min(8, GetInt(args, "classrooms", targetAreaM2 >= 650.0 ? 6 : 4)));
            bool hasLab = GetBool(args, "has_lab", true);
            bool hasLibrary = GetBool(args, "has_library", true);

            if (reqW.HasValue && reqW.Value >= 12.0 && reqD.HasValue && reqD.Value >= 10.0)
            {
                totalW = reqW.Value;
                totalD = reqD.Value;
            }
            else if (reqW.HasValue && reqW.Value >= 12.0)
            {
                totalW = reqW.Value;
                totalD = Math.Round(targetAreaM2 / totalW, 2);
            }
            else if (reqD.HasValue && reqD.Value >= 10.0)
            {
                totalD = reqD.Value;
                totalW = Math.Round(targetAreaM2 / totalD, 2);
            }
            else
            {
                double minSchoolW = Math.Max(18.0, classrooms * 4.5 + 4.0);
                totalW = Math.Round(Math.Max(minSchoolW, Math.Sqrt(targetAreaM2 * 1.45)), 2);
                totalD = Math.Round(targetAreaM2 / totalW, 2);
            }

            List<object> bands = new List<object>();

            // Band 0 (South / Front Wing: Entrance + Admin + Teachers + Library/Lab + overflow classrooms if >= 5)
            int backClassrooms = classrooms >= 5 ? (int)Math.Ceiling(classrooms * 0.5) + 1 : classrooms;
            if (backClassrooms > 4) backClassrooms = 4;
            int frontClassrooms = classrooms - backClassrooms;

            List<object> frontCells = new List<object>();
            frontCells.Add(new Dictionary<string, object> { { "name", "مدخل المدرسة" }, { "category", "lobby" }, { "width_m", Math.Round(Math.Min(3.40, Math.Max(2.20, totalW * 0.13)), 2) } });
            frontCells.Add(new Dictionary<string, object> { { "name", "الإدارة وشئون الطلاب" }, { "category", "admin_office" }, { "width_m", 0.0 } });
            frontCells.Add(new Dictionary<string, object> { { "name", "غرفة المدرسين" }, { "category", "teachers_room" }, { "width_m", 0.0 } });
            if (hasLibrary)
                frontCells.Add(new Dictionary<string, object> { { "name", "المكتبة والمطالعة" }, { "category", "library" }, { "width_m", 0.0 } });
            if (hasLab)
                frontCells.Add(new Dictionary<string, object> { { "name", "معمل العلوم والحاسب" }, { "category", "science_lab" }, { "width_m", 0.0 } });
            for (int fc = 0; fc < frontClassrooms; fc++)
                frontCells.Add(new Dictionary<string, object> { { "name", "فصل دراسي " + (backClassrooms + fc + 1) }, { "category", "classroom" }, { "width_m", 0.0 } });
            bands.Add(new Dictionary<string, object> { { "depth_m", Math.Round(Math.Max(4.20, totalD * 0.36), 2) }, { "cells", frontCells.ToArray() } });

            // Band 1 (Central Full-Width School Corridor connecting all South & North rooms)
            double corrD = Math.Min(2.60, Math.Max(2.00, totalD * 0.15));
            bands.Add(new Dictionary<string, object>
            {
                { "depth_m", Math.Round(corrD, 2) },
                { "cells", new object[] { new Dictionary<string, object> { { "name", "ممر الفصول الرئيسي" }, { "category", "corridor" }, { "width_m", 0.0 } } } }
            });

            // Band 2 (North / Quiet Classrooms + Dedicated Student Restrooms with Corridor Lobby)
            List<object> backCells = new List<object>();
            int leftCls = backClassrooms / 2;
            for (int c = 1; c <= leftCls; c++)
                backCells.Add(new Dictionary<string, object> { { "name", "فصل دراسي " + c }, { "category", "classroom" }, { "width_m", 0.0 } });
            backCells.Add(new Dictionary<string, object>
            {
                { "width_m", Math.Round(Math.Min(3.20, Math.Max(2.20, totalW * 0.11)), 2) },
                { "sub_rows", new object[]
                    {
                        new Dictionary<string, object> { { "name", "موزع دورات المياه" }, { "category", "lobby" }, { "depth_m", 1.45 } },
                        new Dictionary<string, object> { { "name", "دورات مياه الطلاب" }, { "category", "bathroom" }, { "depth_m", 0.0 } }
                    }
                }
            });
            for (int c = leftCls + 1; c <= backClassrooms; c++)
                backCells.Add(new Dictionary<string, object> { { "name", "فصل دراسي " + c }, { "category", "classroom" }, { "width_m", 0.0 } });
            bands.Add(new Dictionary<string, object> { { "depth_m", 0.0 }, { "cells", backCells.ToArray() } });
            return bands;
        }

        private static List<object> BuildOptimalHospitalBands(
            double targetAreaM2,
            double? reqW,
            double? reqD,
            double tWall,
            Dictionary<string, object> args,
            out double totalW,
            out double totalD)
        {
            int wards = Math.Max(1, Math.Min(4, GetInt(args, "wards", GetInt(args, "patient_wards", 2))));
            int operatingRooms = Math.Max(0, Math.Min(2, GetInt(args, "operating_rooms", 1)));
            bool hasIcu = GetBool(args, "has_icu", true);
            bool hasRadiology = GetBool(args, "has_radiology", true);
            bool hasPharmacy = GetBool(args, "has_pharmacy", true);

            if (reqW.HasValue && reqW.Value >= 14.0 && reqD.HasValue && reqD.Value >= 12.0)
            {
                totalW = reqW.Value;
                totalD = reqD.Value;
            }
            else if (reqW.HasValue && reqW.Value >= 14.0)
            {
                totalW = reqW.Value;
                totalD = Math.Round(targetAreaM2 / totalW, 2);
            }
            else if (reqD.HasValue && reqD.Value >= 12.0)
            {
                totalD = reqD.Value;
                totalW = Math.Round(targetAreaM2 / totalD, 2);
            }
            else
            {
                totalW = Math.Round(Math.Max(22.0, Math.Sqrt(targetAreaM2 * 1.50)), 2);
                totalD = Math.Round(targetAreaM2 / totalW, 2);
            }

            List<object> bands = new List<object>();

            // Band 0 (South / Diagnostics, Emergency, Outpatient Clinic, Pharmacy & Radiology)
            List<object> frontCells = new List<object>();
            frontCells.Add(new Dictionary<string, object> { { "name", "مدخل الطوارئ والاستقبال" }, { "category", "lobby" }, { "width_m", Math.Round(Math.Min(3.40, Math.Max(2.20, totalW * 0.13)), 2) } });
            frontCells.Add(new Dictionary<string, object> { { "name", "قسم الطوارئ والإسعاف" }, { "category", "emergency" }, { "width_m", 0.0 } });
            frontCells.Add(new Dictionary<string, object> { { "name", "عيادة الكشف 1" }, { "category", "clinic" }, { "width_m", 0.0 } });
            if (hasPharmacy)
                frontCells.Add(new Dictionary<string, object> { { "name", "صيدلية ومعمل تحاليل" }, { "category", "pharmacy" }, { "width_m", 0.0 } });
            if (hasRadiology)
                frontCells.Add(new Dictionary<string, object> { { "name", "قسم الأشعة" }, { "category", "radiology" }, { "width_m", 0.0 } });
            bands.Add(new Dictionary<string, object> { { "depth_m", Math.Round(Math.Max(4.20, totalD * 0.36), 2) }, { "cells", frontCells.ToArray() } });

            // Band 1 (Central Wide Hospital Corridor for beds & stretchers)
            double corrD = Math.Min(2.80, Math.Max(2.20, totalD * 0.16));
            bands.Add(new Dictionary<string, object>
            {
                { "depth_m", Math.Round(corrD, 2) },
                { "cells", new object[] { new Dictionary<string, object> { { "name", "ممر المستشفى الرئيسي" }, { "category", "corridor" }, { "width_m", 0.0 } } } }
            });

            // Band 2 (North / Inpatient Wards, Patient Bath Lobby, Nurse Station, ICU, Operating Theatre)
            List<object> backCells = new List<object>();
            for (int w = 1; w <= wards; w++)
                backCells.Add(new Dictionary<string, object> { { "name", "عنبر مرضى " + w }, { "category", "patient_ward" }, { "width_m", 0.0 } });
            backCells.Add(new Dictionary<string, object>
            {
                { "width_m", Math.Round(Math.Min(3.00, Math.Max(2.10, totalW * 0.10)), 2) },
                { "sub_rows", new object[]
                    {
                        new Dictionary<string, object> { { "name", "موزع خدمات المرضى" }, { "category", "lobby" }, { "depth_m", 1.45 } },
                        new Dictionary<string, object> { { "name", "حمام المرضى" }, { "category", "bathroom" }, { "depth_m", 0.0 } }
                    }
                }
            });
            backCells.Add(new Dictionary<string, object> { { "name", "محطة التمريض" }, { "category", "nurse_station" }, { "width_m", Math.Round(Math.Min(3.60, Math.Max(2.40, totalW * 0.13)), 2) } });
            if (hasIcu)
                backCells.Add(new Dictionary<string, object> { { "name", "العناية المركزة (ICU)" }, { "category", "icu" }, { "width_m", 0.0 } });
            for (int op = 1; op <= operatingRooms; op++)
                backCells.Add(new Dictionary<string, object> { { "name", operatingRooms == 1 ? "غرفة العمليات الرئيسية" : "غرفة عمليات " + op }, { "category", "operating_room" }, { "width_m", 0.0 } });
            bands.Add(new Dictionary<string, object> { { "depth_m", 0.0 }, { "cells", backCells.ToArray() } });
            return bands;
        }

        private static List<object> BuildOptimalEgyptianCodeBands(
            double targetAreaM2,
            double? reqW,
            double? reqD,
            double tWall,
            int bedrooms,
            int bathrooms,
            bool hasKitchen,
            bool hasLiving,
            bool hasEntrance,
            out double totalW,
            out double totalD)
        {
            if (reqW.HasValue && reqW.Value >= 6.0 && reqD.HasValue && reqD.Value >= 6.0)
            {
                totalW = reqW.Value;
                totalD = reqD.Value;
            }
            else if (reqW.HasValue && reqW.Value >= 6.0)
            {
                totalW = reqW.Value;
                totalD = Math.Round(targetAreaM2 / totalW, 2);
            }
            else if (reqD.HasValue && reqD.Value >= 6.0)
            {
                totalD = reqD.Value;
                totalW = Math.Round(targetAreaM2 / totalD, 2);
            }
            else
            {
                double minAspectW = Math.Max(9.5, (bedrooms >= 4 ? 14.5 : (bedrooms == 3 ? 12.0 : 10.0)));
                totalW = Math.Round(Math.Max(minAspectW, Math.Sqrt(targetAreaM2 * 1.08)), 2);
                totalD = Math.Round(targetAreaM2 / totalW, 2);
            }

            List<object> bands = new List<object>();

            // Band 0 (South / Front Public Zone): Reception + Entrance + Guest WC Lobby (or Kitchen if no living band)
            List<object> frontCells = new List<object>();
            if (hasEntrance)
                frontCells.Add(new Dictionary<string, object> { { "name", "مدخل الشقة" }, { "category", "lobby" }, { "width_m", Math.Round(Math.Min(2.10, totalW * 0.15), 2) } });
            frontCells.Add(new Dictionary<string, object> { { "name", "الاستقبال والصالون" }, { "category", "reception" }, { "width_m", 0.0 } });
            if (bathrooms >= 2)
            {
                frontCells.Add(new Dictionary<string, object>
                {
                    { "width_m", Math.Round(Math.Min(2.20, Math.Max(1.60, totalW * 0.15)), 2) },
                    { "sub_rows", new object[]
                        {
                            new Dictionary<string, object> { { "name", "حمام الضيوف (1)" }, { "category", "guest_wc" }, { "depth_m", 0.0 } },
                            new Dictionary<string, object> { { "name", "موزع الضيوف" }, { "category", "lobby" }, { "depth_m", 1.35 } }
                        }
                    }
                });
            }
            else if (hasKitchen && !hasLiving)
            {
                frontCells.Add(new Dictionary<string, object> { { "name", "المطبخ" }, { "category", "kitchen" }, { "width_m", Math.Round(Math.Min(3.40, totalW * 0.26), 2) } });
            }
            bands.Add(new Dictionary<string, object> { { "depth_m", Math.Round(totalD * (hasLiving ? 0.30 : 0.40), 2) }, { "cells", frontCells.ToArray() } });

            // Band 1 (Middle Shared Living + Kitchen Zone, or Side Bedrooms if bedrooms >= 4)
            int backBedCount = bedrooms >= 4 ? Math.Max(3, bedrooms - 2) : bedrooms;
            int midSideBeds = bedrooms - backBedCount;
            if (hasLiving || midSideBeds > 0 || (hasKitchen && bathrooms >= 2))
            {
                List<object> midCells = new List<object>();
                if (midSideBeds >= 1)
                    midCells.Add(new Dictionary<string, object> { { "name", "غرفة نوم " + bedrooms }, { "category", "bedroom" }, { "width_m", Math.Round(totalW * 0.28, 2) } });
                if (hasLiving || midSideBeds == 0)
                    midCells.Add(new Dictionary<string, object> { { "name", "الصالة المشتركة" }, { "category", "living" }, { "width_m", 0.0 } });
                if (midSideBeds >= 2)
                    midCells.Add(new Dictionary<string, object> { { "name", "غرفة نوم " + (bedrooms - 1) }, { "category", "bedroom" }, { "width_m", Math.Round(totalW * 0.28, 2) } });
                else if (hasKitchen && (bathrooms >= 2 || hasLiving))
                    midCells.Add(new Dictionary<string, object> { { "name", "المطبخ" }, { "category", "kitchen" }, { "width_m", Math.Round(Math.Min(3.60, Math.Max(2.70, totalW * 0.27)), 2) } });
                bands.Add(new Dictionary<string, object> { { "depth_m", Math.Round(totalD * 0.23, 2) }, { "cells", midCells.ToArray() } });
            }

            // Band 2 (Dedicated Distribution Corridor connecting all Bedrooms & Main Bathroom)
            double corrD = targetAreaM2 >= 140.0 ? 1.40 : 1.25;
            bands.Add(new Dictionary<string, object>
            {
                { "depth_m", corrD },
                { "cells", new object[] { new Dictionary<string, object> { { "name", "ممر التوزيع" }, { "category", "corridor" }, { "width_m", 0.0 } } } }
            });

            // Band 3 (Back Private Zone: Bedrooms 1..N + Main Family Bathroom)
            List<object> backCells = new List<object>();
            backCells.Add(new Dictionary<string, object> { { "name", "غرفة نوم 1 (الرئيسية)" }, { "category", "master_bedroom" }, { "width_m", 0.0 } });
            backCells.Add(new Dictionary<string, object> { { "name", bathrooms >= 2 ? "الحمام الرئيسي (2)" : "الحمام الرئيسي" }, { "category", "bathroom" }, { "width_m", Math.Round(Math.Min(2.40, Math.Max(1.80, totalW * 0.16)), 2) } });
            for (int b = 2; b <= backBedCount; b++)
                backCells.Add(new Dictionary<string, object> { { "name", "غرفة نوم " + b }, { "category", "bedroom" }, { "width_m", 0.0 } });

            bands.Add(new Dictionary<string, object> { { "depth_m", 0.0 }, { "cells", backCells.ToArray() } });
            return bands;
        }

        private static List<Point2d> ParseArchVerticesArray(object rawVerts, double originX, double originY)
        {
            List<object> items = AsList(rawVerts);
            if (items == null || items.Count < 3) return null;
            List<Point2d> pts = new List<Point2d>();
            for (int i = 0; i < items.Count; i++)
            {
                double[] pair = items[i] as double[];
                if (pair != null && pair.Length >= 2)
                {
                    pts.Add(new Point2d(originX + pair[0], originY + pair[1]));
                    continue;
                }
                List<object> sub = AsList(items[i]);
                if (sub != null && sub.Count >= 2)
                {
                    double x, y;
                    if (double.TryParse(Convert.ToString(sub[0], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                        double.TryParse(Convert.ToString(sub[1], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out y))
                        pts.Add(new Point2d(originX + x, originY + y));
                    continue;
                }
                Dictionary<string, object> pd = AsDict(items[i]);
                if (pd != null)
                {
                    double? x = GetNullableDouble(pd, "x") ?? GetNullableDouble(pd, "x_m");
                    double? y = GetNullableDouble(pd, "y") ?? GetNullableDouble(pd, "y_m");
                    if (x.HasValue && y.HasValue)
                        pts.Add(new Point2d(originX + x.Value, originY + y.Value));
                }
            }
            if (pts.Count > 1)
            {
                Point2d first = pts[0];
                Point2d last = pts[pts.Count - 1];
                if (Math.Abs(first.X - last.X) < 1e-4 && Math.Abs(first.Y - last.Y) < 1e-4)
                    pts.RemoveAt(pts.Count - 1);
            }
            return pts.Count >= 4 ? pts : null;
        }

        private static double ComputePolygonAreaSigned(List<Point2d> pts)
        {
            if (pts == null || pts.Count < 3) return 0.0;
            double s = 0.0;
            for (int i = 0; i < pts.Count; i++)
            {
                Point2d a = pts[i];
                Point2d b = pts[(i + 1) % pts.Count];
                s += (a.X * b.Y - b.X * a.Y);
            }
            return s * 0.5;
        }

        private static List<Point2d> InsetRectilinearPolygon(List<Point2d> rawPts, double insetM)
        {
            if (rawPts == null || rawPts.Count < 4 || insetM <= 1e-6) return rawPts;
            List<Point2d> pts = new List<Point2d>(rawPts);
            if (ComputePolygonAreaSigned(pts) < 0.0) pts.Reverse();

            // Remove redundant collinear vertices first
            List<Point2d> clean = new List<Point2d>();
            int n0 = pts.Count;
            for (int i = 0; i < n0; i++)
            {
                Point2d prev = pts[(i - 1 + n0) % n0];
                Point2d cur = pts[i];
                Point2d next = pts[(i + 1) % n0];
                bool colH = Math.Abs(prev.Y - cur.Y) < 1e-4 && Math.Abs(cur.Y - next.Y) < 1e-4;
                bool colV = Math.Abs(prev.X - cur.X) < 1e-4 && Math.Abs(cur.X - next.X) < 1e-4;
                if (!colH && !colV) clean.Add(cur);
            }
            if (clean.Count < 4) return null;

            int n = clean.Count;
            List<Point2d> insetPts = new List<Point2d>(n);
            for (int i = 0; i < n; i++)
            {
                Point2d pPrev = clean[(i - 1 + n) % n];
                Point2d pCur = clean[i];
                Point2d pNext = clean[(i + 1) % n];

                double dx1 = pCur.X - pPrev.X, dy1 = pCur.Y - pPrev.Y;
                double l1 = Math.Sqrt(dx1 * dx1 + dy1 * dy1);
                double dx2 = pNext.X - pCur.X, dy2 = pNext.Y - pCur.Y;
                double l2 = Math.Sqrt(dx2 * dx2 + dy2 * dy2);
                if (l1 < 1e-5 || l2 < 1e-5) return null;

                // CCW inward normals: (-dy/l, dx/l)
                double nx1 = -dy1 / l1, ny1 = dx1 / l1;
                double nx2 = -dy2 / l2, ny2 = dx2 / l2;

                double a1 = pPrev.Y - pCur.Y, b1 = pCur.X - pPrev.X;
                double ax1 = pCur.X + nx1 * insetM, ay1 = pCur.Y + ny1 * insetM;
                double c1 = a1 * ax1 + b1 * ay1;

                double a2 = pCur.Y - pNext.Y, b2 = pNext.X - pCur.X;
                double ax2 = pCur.X + nx2 * insetM, ay2 = pCur.Y + ny2 * insetM;
                double c2 = a2 * ax2 + b2 * ay2;

                double det = a1 * b2 - a2 * b1;
                if (Math.Abs(det) < 1e-6)
                    insetPts.Add(new Point2d(ax1, ay1));
                else
                    insetPts.Add(new Point2d((b2 * c1 - b1 * c2) / det, (a1 * c2 - a2 * c1) / det));
            }
            return Math.Abs(ComputePolygonAreaSigned(insetPts)) > 0.05 ? insetPts : null;
        }

        private static List<double[]> DecomposeRectilinearPolygonToRects(List<Point2d> poly)
        {
            List<double[]> res = new List<double[]>();
            if (poly == null || poly.Count < 4) return res;
            List<double> xs = new List<double>();
            List<double> ys = new List<double>();
            Action<List<double>, double> addUniq = delegate(List<double> lst, double v)
            {
                for (int k = 0; k < lst.Count; k++)
                    if (Math.Abs(lst[k] - v) < 0.005) return;
                lst.Add(v);
            };
            for (int i = 0; i < poly.Count; i++)
            {
                addUniq(xs, poly[i].X);
                addUniq(ys, poly[i].Y);
            }
            xs.Sort();
            ys.Sort();
            if (xs.Count < 2 || ys.Count < 2) return res;

            Func<double, double, bool> ptInPoly = delegate(double px, double py)
            {
                bool inside = false;
                for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                {
                    double xi = poly[i].X, yi = poly[i].Y;
                    double xj = poly[j].X, yj = poly[j].Y;
                    bool intersect = ((yi > py) != (yj > py)) &&
                                     (px < (xj - xi) * (py - yi) / ((yj - yi) + 1e-18) + xi);
                    if (intersect) inside = !inside;
                }
                return inside;
            };

            for (int r = 0; r < ys.Count - 1; r++)
            {
                double y0 = ys[r], y1 = ys[r + 1];
                if (y1 - y0 < 0.05) continue;
                double cy = (y0 + y1) * 0.5;
                bool inRun = false;
                double runX0 = 0.0;
                for (int c = 0; c < xs.Count - 1; c++)
                {
                    double x0 = xs[c], x1 = xs[c + 1];
                    bool occ = (x1 - x0 >= 0.05) && ptInPoly((x0 + x1) * 0.5, cy);
                    if (occ)
                    {
                        if (!inRun) { inRun = true; runX0 = x0; }
                    }
                    else if (inRun)
                    {
                        res.Add(new double[] { runX0, y0, xs[c], y1 });
                        inRun = false;
                    }
                }
                if (inRun) res.Add(new double[] { runX0, y0, xs[xs.Count - 1], y1 });
            }
            return res;
        }

        private static void SolveArchWallsDoorsWindowsAndConnectivity(
            List<ArchRoomSpec> rooms,
            double originX,
            double originY,
            double totalW,
            double totalD,
            double tWall,
            string entranceSide,
            List<object> explicitDoorsRaw,
            List<object> explicitWindowsRaw,
            bool sketchMode,
            bool autoConnectCirc,
            double? defaultDoorW,
            bool drawWindows,
            out List<ArchWallSegment> segments,
            out List<ArchDoorOpening> doors,
            out List<ArchWindowOpening> windows,
            out List<string> connectivityErrors,
            List<string> codeWarnings)
        {
            segments = new List<ArchWallSegment>();
            List<ArchDoorOpening> doorList = new List<ArchDoorOpening>();
            windows = new List<ArchWindowOpening>();
            connectivityErrors = new List<string>();
            double tol = 0.03;

            // Collect horizontal and vertical wall line coordinates from room boundaries
            List<double> hCoords = new List<double>();
            List<double> vCoords = new List<double>();
            Action<List<double>, double> addUniqueCoord = delegate(List<double> list, double val)
            {
                for (int i = 0; i < list.Count; i++)
                    if (Math.Abs(list[i] - val) < 0.015) return;
                list.Add(val);
            };

            for (int i = 0; i < rooms.Count; i++)
            {
                ArchRoomSpec r = rooms[i];
                addUniqueCoord(hCoords, r.Y0 - tWall * 0.5);
                addUniqueCoord(hCoords, r.Y1 + tWall * 0.5);
                addUniqueCoord(vCoords, r.X0 - tWall * 0.5);
                addUniqueCoord(vCoords, r.X1 + tWall * 0.5);
            }
            hCoords.Sort();
            vCoords.Sort();

            // Build horizontal segments split at ALL vertical wall coordinates so cross-band checks are exact per cell
            for (int hi = 0; hi < hCoords.Count; hi++)
            {
                double yc = hCoords[hi];
                List<double> breaks = new List<double>(vCoords);
                addUniqueCoord(breaks, originX + tWall * 0.5);
                addUniqueCoord(breaks, originX + totalW - tWall * 0.5);
                breaks.Sort();
                for (int bi = 0; bi < breaks.Count - 1; bi++)
                {
                    double x0 = breaks[bi], x1 = breaks[bi + 1];
                    if (x1 - x0 < 0.15) continue;
                    double midX = (x0 + x1) * 0.5;
                    bool hasRealWallHere = false;
                    for (int ri = 0; ri < rooms.Count; ri++)
                    {
                        ArchRoomSpec rm = rooms[ri];
                        if ((Math.Abs((rm.Y0 - tWall * 0.5) - yc) < tol || Math.Abs((rm.Y1 + tWall * 0.5) - yc) < tol) &&
                            midX >= rm.X0 - tol && midX <= rm.X1 + tol)
                        {
                            hasRealWallHere = true;
                            break;
                        }
                    }
                    if (!hasRealWallHere) continue;
                    string negId = FindRoomContainingPoint(rooms, midX, yc - tWall);
                    string posId = FindRoomContainingPoint(rooms, midX, yc + tWall);
                    if (string.IsNullOrEmpty(negId) && string.IsNullOrEmpty(posId)) continue;
                    if (string.Equals(negId, posId, StringComparison.OrdinalIgnoreCase)) continue;
                    segments.Add(new ArchWallSegment
                    {
                        IsHorizontal = true,
                        CenterCoord = yc,
                        StartCoord = x0,
                        EndCoord = x1,
                        ThicknessM = tWall,
                        IsExterior = string.IsNullOrEmpty(negId) || string.IsNullOrEmpty(posId),
                        RoomNeg = negId,
                        RoomPos = posId
                    });
                }
            }

            // Build vertical segments split at ALL horizontal wall coordinates so cross-band checks never bleed across corridors/rooms
            for (int vi = 0; vi < vCoords.Count; vi++)
            {
                double xc = vCoords[vi];
                List<double> breaks = new List<double>(hCoords);
                addUniqueCoord(breaks, originY + tWall * 0.5);
                addUniqueCoord(breaks, originY + totalD - tWall * 0.5);
                breaks.Sort();
                for (int bi = 0; bi < breaks.Count - 1; bi++)
                {
                    double y0 = breaks[bi], y1 = breaks[bi + 1];
                    if (y1 - y0 < 0.15) continue;
                    double midY = (y0 + y1) * 0.5;
                    bool hasRealWallHere = false;
                    for (int ri = 0; ri < rooms.Count; ri++)
                    {
                        ArchRoomSpec rm = rooms[ri];
                        if ((Math.Abs((rm.X0 - tWall * 0.5) - xc) < tol || Math.Abs((rm.X1 + tWall * 0.5) - xc) < tol) &&
                            midY >= rm.Y0 - tol && midY <= rm.Y1 + tol)
                        {
                            hasRealWallHere = true;
                            break;
                        }
                    }
                    if (!hasRealWallHere) continue;
                    string negId = FindRoomContainingPoint(rooms, xc - tWall, midY);
                    string posId = FindRoomContainingPoint(rooms, xc + tWall, midY);
                    if (string.IsNullOrEmpty(negId) && string.IsNullOrEmpty(posId)) continue;
                    if (string.Equals(negId, posId, StringComparison.OrdinalIgnoreCase)) continue;
                    segments.Add(new ArchWallSegment
                    {
                        IsHorizontal = false,
                        CenterCoord = xc,
                        StartCoord = y0,
                        EndCoord = y1,
                        ThicknessM = tWall,
                        IsExterior = string.IsNullOrEmpty(negId) || string.IsNullOrEmpty(posId),
                        RoomNeg = negId,
                        RoomPos = posId
                    });
                }
            }

            Dictionary<string, ArchRoomSpec> roomById = new Dictionary<string, ArchRoomSpec>(StringComparer.OrdinalIgnoreCase);
            List<ArchRoomSpec> uniqueRooms = new List<ArchRoomSpec>();
            for (int i = 0; i < rooms.Count; i++)
            {
                if (rooms[i].IsPrimaryPart || !roomById.ContainsKey(rooms[i].Id))
                {
                    roomById[rooms[i].Id] = rooms[i];
                    uniqueRooms.Add(rooms[i]);
                }
            }

            Func<string, string, string> edgeKey = delegate(string a, string b)
            {
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0 ? (a + "<>" + b) : (b + "<>" + a);
            };
            HashSet<string> linkedPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Func<ArchDoorOpening, double[]> getDoorSwingBox = delegate(ArchDoorOpening d)
            {
                double dw = d.WidthM;
                double minX = Math.Min(d.HingeM.X, d.LatchM.X);
                double maxX = Math.Max(d.HingeM.X, d.LatchM.X);
                double minY = Math.Min(d.HingeM.Y, d.LatchM.Y);
                double maxY = Math.Max(d.HingeM.Y, d.LatchM.Y);
                if (!d.IsOpenPassage)
                {
                    if (d.IsHorizontalWall)
                    {
                        if (d.WallSideInB == "S") maxY += dw;
                        else minY -= dw;
                    }
                    else
                    {
                        if (d.WallSideInB == "W") maxX += dw;
                        else minX -= dw;
                    }
                }
                return new double[] { minX, minY, maxX, maxY };
            };

            Func<ArchWallSegment, string, string, double, bool, double?, string, string, bool, bool> tryAddDoorOnSegmentEx =
                delegate(ArchWallSegment seg, string fromId, string toId, double reqWidth, bool openPassage, double? offsetM, string posPref, string hingeEnd, bool swingIntoFrom)
            {
                if (seg == null) return false;
                double usableStart = seg.StartCoord + tWall * 0.5 + 0.15;
                double usableEnd = seg.EndCoord - tWall * 0.5 - 0.15;
                double avail = usableEnd - usableStart;
                if (avail < 0.72) return false;
                double dw = Math.Min(reqWidth, Math.Max(0.75, avail - 0.05));
                bool swingPos = (seg.RoomPos == toId);
                if (swingIntoFrom && !string.IsNullOrEmpty(fromId) && fromId != "EXTERIOR")
                    swingPos = (seg.RoomPos == fromId);
                double wallFaceInsideTarget = seg.CenterCoord + (swingPos ? tWall * 0.5 : -tWall * 0.5);
                string wallSide = seg.IsHorizontal ? (swingPos ? "S" : "N") : (swingPos ? "W" : "E");

                double mid = (usableStart + usableEnd) * 0.5;
                List<double> candStarts = new List<double>();
                if (offsetM.HasValue)
                    candStarts.Add(usableStart + offsetM.Value);
                string normPos = (posPref ?? "").Trim().ToLowerInvariant();
                if (normPos == "start" || normPos == "left" || normPos == "bottom")
                    candStarts.Add(usableStart);
                else if (normPos == "end" || normPos == "right" || normPos == "top")
                    candStarts.Add(usableEnd - dw);
                candStarts.Add(mid - dw * 0.5);
                candStarts.Add(usableStart);
                candStarts.Add(usableEnd - dw);
                candStarts.Add(usableStart + (avail - dw) * 0.25);
                candStarts.Add(usableStart + (avail - dw) * 0.75);

                for (int ci = 0; ci < candStarts.Count; ci++)
                {
                    double dStart = Math.Max(usableStart, Math.Min(usableEnd - dw, candStarts[ci]));
                    double dEnd = dStart + dw;
                    bool conflict = false;

                    for (int di = 0; di < doorList.Count; di++)
                    {
                        ArchDoorOpening ex = doorList[di];
                        if (ex.IsHorizontalWall == seg.IsHorizontal && Math.Abs(ex.WallCenterCoord - seg.CenterCoord) < 0.03)
                        {
                            if (Math.Min(dEnd, ex.EndCoord) - Math.Max(dStart, ex.StartCoord) > -0.15)
                            {
                                conflict = true;
                                break;
                            }
                        }
                    }
                    if (conflict) continue;

                    bool hingeAtEnd = string.Equals((hingeEnd ?? "").Trim(), "end", StringComparison.OrdinalIgnoreCase);
                    Point2d hinge = seg.IsHorizontal
                        ? new Point2d(hingeAtEnd ? dEnd : dStart, wallFaceInsideTarget)
                        : new Point2d(wallFaceInsideTarget, hingeAtEnd ? dEnd : dStart);
                    Point2d latch = seg.IsHorizontal
                        ? new Point2d(hingeAtEnd ? dStart : dEnd, wallFaceInsideTarget)
                        : new Point2d(wallFaceInsideTarget, hingeAtEnd ? dStart : dEnd);

                    ArchDoorOpening candDoor = new ArchDoorOpening
                    {
                        RoomA = fromId,
                        RoomB = toId,
                        IsHorizontalWall = seg.IsHorizontal,
                        WallCenterCoord = seg.CenterCoord,
                        StartCoord = dStart,
                        EndCoord = dEnd,
                        IsOpenPassage = openPassage,
                        SwingIntoB = !swingIntoFrom,
                        HingeM = hinge,
                        LatchM = latch,
                        WallSideInB = wallSide
                    };

                    if (!openPassage)
                    {
                        double[] b1 = getDoorSwingBox(candDoor);
                        for (int di = 0; di < doorList.Count; di++)
                        {
                            if (doorList[di].IsOpenPassage) continue;
                            double[] b2 = getDoorSwingBox(doorList[di]);
                            double ox = Math.Min(b1[2], b2[2]) - Math.Max(b1[0], b2[0]);
                            double oy = Math.Min(b1[3], b2[3]) - Math.Max(b1[1], b2[1]);
                            if (ox > -0.10 && oy > -0.10)
                            {
                                conflict = true;
                                break;
                            }
                        }
                    }
                    if (conflict) continue;

                    double swInset = 0.08;
                    candDoor.SwitchSuggestM = seg.IsHorizontal
                        ? new Point2d(Math.Min(usableEnd, dEnd + 0.18), wallFaceInsideTarget + (swingPos ? swInset : -swInset))
                        : new Point2d(wallFaceInsideTarget + (swingPos ? swInset : -swInset), Math.Min(usableEnd, dEnd + 0.18));

                    doorList.Add(candDoor);
                    linkedPairs.Add(edgeKey(fromId, toId));
                    if (roomById.ContainsKey(fromId) && !roomById[fromId].ConnectedTo.Contains(toId)) roomById[fromId].ConnectedTo.Add(toId);
                    if (roomById.ContainsKey(toId) && !roomById[toId].ConnectedTo.Contains(fromId)) roomById[toId].ConnectedTo.Add(fromId);
                    return true;
                }
                return false;
            };

            Func<ArchWallSegment, string, string, double, bool, bool> tryAddDoorOnSegment =
                delegate(ArchWallSegment seg, string fromId, string toId, double reqWidth, bool openPassage)
            {
                return tryAddDoorOnSegmentEx(seg, fromId, toId, reqWidth, openPassage, null, null, null, false);
            };

            // 1. Place explicit doors if provided
            bool hasExplicitExteriorDoor = false;
            for (int i = 0; i < explicitDoorsRaw.Count; i++)
            {
                Dictionary<string, object> ed = AsDict(explicitDoorsRaw[i]);
                if (ed == null) continue;
                string fName = GetStr(ed, "from") ?? "EXTERIOR";
                string tName = GetStr(ed, "to") ?? "";
                double dw = GetNullableDouble(ed, "width_m") ?? defaultDoorW ?? 0.90;
                bool openPass = GetBool(ed, "open_passage", false);
                string doorSide = (GetStr(ed, "side") ?? GetStr(ed, "wall_side") ?? "").Trim().ToLowerInvariant();
                double? offsetM = GetNullableDouble(ed, "offset_m");
                string posPref = GetStr(ed, "position");
                string hingeEnd = GetStr(ed, "hinge_end");
                bool swingIntoFrom = string.Equals((GetStr(ed, "swing_into") ?? "").Trim(), "from", StringComparison.OrdinalIgnoreCase);

                ArchRoomSpec rA = FindRoomByNameOrId(uniqueRooms, fName);
                ArchRoomSpec rB = FindRoomByNameOrId(uniqueRooms, tName);
                string idA = (fName.Equals("EXTERIOR", StringComparison.OrdinalIgnoreCase)) ? "EXTERIOR" : (rA != null ? rA.Id : "");
                string idB = (rB != null) ? rB.Id : "";
                if (string.IsNullOrEmpty(idB) && idA != "EXTERIOR" && rA != null) { idB = idA; idA = "EXTERIOR"; }
                if (string.IsNullOrEmpty(idA) || string.IsNullOrEmpty(idB) || string.Equals(idA, idB, StringComparison.OrdinalIgnoreCase)) continue;
                string extSide = !string.IsNullOrEmpty(doorSide) ? doorSide : entranceSide;
                ArchWallSegment bestSeg = (idA == "EXTERIOR")
                    ? (FindLongestExteriorWallOnSide(segments, idB, extSide) ?? FindLongestSharedWall(segments, "", idB, true, extSide))
                    : FindLongestSharedWall(segments, idA, idB, false, doorSide);
                if (tryAddDoorOnSegmentEx(bestSeg, idA, idB, dw, openPass, offsetM, posPref, hingeEnd, swingIntoFrom) && idA == "EXTERIOR")
                    hasExplicitExteriorDoor = true;
            }

            // 2. Place Main Entrance on entranceSide into Reception / Lobby / Living (unless explicit_doors already provided EXTERIOR entry)
            ArchRoomSpec entryRoom = null;
            if (hasExplicitExteriorDoor)
            {
                for (int di = 0; di < doorList.Count; di++)
                {
                    if (doorList[di].RoomA == "EXTERIOR" && roomById.ContainsKey(doorList[di].RoomB))
                    {
                        entryRoom = roomById[doorList[di].RoomB];
                        break;
                    }
                }
            }
            for (int i = 0; entryRoom == null && i < uniqueRooms.Count; i++)
            {
                if (uniqueRooms[i].Category == "reception" || uniqueRooms[i].Category == "lobby")
                {
                    if (FindLongestExteriorWallOnSide(segments, uniqueRooms[i].Id, entranceSide) != null)
                    {
                        entryRoom = uniqueRooms[i];
                        break;
                    }
                }
            }
            if (entryRoom == null)
            {
                for (int i = 0; i < uniqueRooms.Count; i++)
                {
                    if (FindLongestExteriorWallOnSide(segments, uniqueRooms[i].Id, entranceSide) != null && !IsPrivateTerminalCategory(uniqueRooms[i].Category))
                    {
                        entryRoom = uniqueRooms[i];
                        break;
                    }
                }
            }
            if (entryRoom == null && uniqueRooms.Count > 0) entryRoom = uniqueRooms[0];

            if (!hasExplicitExteriorDoor && entryRoom != null && !linkedPairs.Contains(edgeKey("EXTERIOR", entryRoom.Id)))
            {
                ArchWallSegment entSeg = FindLongestExteriorWallOnSide(segments, entryRoom.Id, entranceSide)
                                      ?? FindLongestSharedWall(segments, "", entryRoom.Id, true, entranceSide);
                double entW = defaultDoorW ?? 1.20;
                if (!tryAddDoorOnSegment(entSeg, "EXTERIOR", entryRoom.Id, entW, false))
                {
                    string errTxt = "تعذر إيجاد جدار خارجي مناسب لفتح المدخل الرئيسي في '" + entryRoom.Name + "'.";
                    if (sketchMode) codeWarnings.Add(errTxt);
                    else connectivityErrors.Add(errTxt);
                }
            }

            // 3. Connect all circulation spaces (reception, living, corridor, lobby) into one backbone graph
            // (In sketchMode with explicit_doors, respect the sketch's exact openings unless auto_connect_circulation=true)
            bool skipAutoCircDoors = sketchMode && explicitDoorsRaw.Count > 0 && !autoConnectCirc;
            for (int i = 0; !skipAutoCircDoors && i < segments.Count; i++)
            {
                ArchWallSegment seg = segments[i];
                if (seg.IsExterior) continue;
                ArchRoomSpec rNeg = roomById.ContainsKey(seg.RoomNeg) ? roomById[seg.RoomNeg] : null;
                ArchRoomSpec rPos = roomById.ContainsKey(seg.RoomPos) ? roomById[seg.RoomPos] : null;
                if (rNeg == null || rPos == null) continue;
                if (IsCirculationCategory(rNeg.Category) && IsCirculationCategory(rPos.Category))
                {
                    if (!linkedPairs.Contains(edgeKey(rNeg.Id, rPos.Id)))
                    {
                        double passW = (sketchMode && defaultDoorW.HasValue)
                            ? defaultDoorW.Value
                            : Math.Min(2.00, Math.Max(1.20, (seg.EndCoord - seg.StartCoord) - tWall - 0.40));
                        tryAddDoorOnSegment(seg, rNeg.Id, rPos.Id, passW, !sketchMode);
                    }
                }
            }

            bool hasCorridorOrLiving = false;
            for (int i = 0; i < uniqueRooms.Count; i++)
            {
                if (uniqueRooms[i].Category == "corridor" || uniqueRooms[i].Category == "living")
                {
                    hasCorridorOrLiving = true;
                    break;
                }
            }

            // 4. Connect non-circulation rooms STRICTLY to circulation spaces (or relaxed adjacent wall in sketchMode)
            for (int i = 0; i < uniqueRooms.Count; i++)
            {
                ArchRoomSpec rm = uniqueRooms[i];
                if (IsCirculationCategory(rm.Category)) continue;
                if (rm.ConnectedTo.Count > 0) continue;

                // Gather candidate adjacent segments sorted by desirability (corridor/lobby > living > reception; never through another bedroom/bath)
                List<ArchWallSegment> adjSegs = new List<ArchWallSegment>();
                for (int s = 0; s < segments.Count; s++)
                {
                    ArchWallSegment seg = segments[s];
                    if (seg.IsExterior) continue;
                    if (seg.RoomNeg == rm.Id || seg.RoomPos == rm.Id) adjSegs.Add(seg);
                }

                adjSegs.Sort(delegate(ArchWallSegment a, ArchWallSegment b)
                {
                    string oa = (a.RoomNeg == rm.Id) ? a.RoomPos : a.RoomNeg;
                    string ob = (b.RoomNeg == rm.Id) ? b.RoomPos : b.RoomNeg;
                    int sa = ScoreDoorNeighbor(rm, roomById.ContainsKey(oa) ? roomById[oa] : null, hasCorridorOrLiving) + (int)Math.Round((a.EndCoord - a.StartCoord) * 10);
                    int sb = ScoreDoorNeighbor(rm, roomById.ContainsKey(ob) ? roomById[ob] : null, hasCorridorOrLiving) + (int)Math.Round((b.EndCoord - b.StartCoord) * 10);
                    return sb.CompareTo(sa);
                });

                bool connected = false;
                double dw = defaultDoorW ?? DefaultDoorWidthForCategory(rm.Category);
                for (int s = 0; s < adjSegs.Count; s++)
                {
                    ArchWallSegment seg = adjSegs[s];
                    string otherId = (seg.RoomNeg == rm.Id) ? seg.RoomPos : seg.RoomNeg;
                    ArchRoomSpec other = roomById.ContainsKey(otherId) ? roomById[otherId] : null;
                    if (other == null) continue;
                    if (ScoreDoorNeighbor(rm, other, hasCorridorOrLiving) < 0) continue;
                    if (tryAddDoorOnSegment(seg, other.Id, rm.Id, dw, false))
                    {
                        connected = true;
                        break;
                    }
                }
                if (!connected && sketchMode)
                {
                    for (int s = 0; s < adjSegs.Count; s++)
                    {
                        ArchWallSegment seg = adjSegs[s];
                        string otherId = (seg.RoomNeg == rm.Id) ? seg.RoomPos : seg.RoomNeg;
                        ArchRoomSpec other = roomById.ContainsKey(otherId) ? roomById[otherId] : null;
                        if (other == null) continue;
                        if (tryAddDoorOnSegment(seg, other.Id, rm.Id, dw, false))
                        {
                            connected = true;
                            codeWarnings.Add("ملاحظة كروكي: تم فتح باب '" + rm.Name + "' عبر '" + other.Name + "' حسب تقسيم الكروكي المرفق.");
                            break;
                        }
                    }
                }
                if (!connected)
                {
                    string errTxt = "الغرفة/الفراغ '" + rm.Name + "' معزولة تماماً عن الصالة المشتركة أو الممر (تحتاج لممر توزيع مجاور حتى لا يتم الدخول إليها من داخل غرفة أخرى).";
                    if (sketchMode) codeWarnings.Add(errTxt);
                    else connectivityErrors.Add(errTxt);
                }
            }

            // 5. BFS Connectivity Gate from EXTERIOR: must reach 100% of rooms without traversing through bedrooms/bathrooms
            HashSet<string> visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Queue<string> q = new Queue<string>();
            if (entryRoom != null && linkedPairs.Contains(edgeKey("EXTERIOR", entryRoom.Id)))
            {
                visited.Add(entryRoom.Id);
                q.Enqueue(entryRoom.Id);
            }
            while (q.Count > 0)
            {
                string curId = q.Dequeue();
                ArchRoomSpec curRm = roomById.ContainsKey(curId) ? roomById[curId] : null;
                if (curRm == null) continue;
                // Private terminal rooms cannot act as pass-through corridors (except master_bedroom -> ensuite/dressing)
                for (int ni = 0; ni < curRm.ConnectedTo.Count; ni++)
                {
                    string nxtId = curRm.ConnectedTo[ni];
                    if (nxtId == "EXTERIOR" || visited.Contains(nxtId)) continue;
                    ArchRoomSpec nxtRm = roomById.ContainsKey(nxtId) ? roomById[nxtId] : null;
                    if (nxtRm == null) continue;
                    if (!sketchMode && IsPrivateTerminalCategory(curRm.Category))
                    {
                        bool allowedMasterChild = (curRm.Category == "master_bedroom") &&
                                                  (nxtRm.Category == "ensuite" || nxtRm.Category == "dressing");
                        if (!allowedMasterChild) continue;
                    }
                    visited.Add(nxtId);
                    q.Enqueue(nxtId);
                }
            }
            for (int i = 0; i < uniqueRooms.Count; i++)
            {
                if (!visited.Contains(uniqueRooms[i].Id))
                {
                    string errTxt = "لا يوجد مسار وصول قانوني من المدخل الرئيسي إلى '" + uniqueRooms[i].Name + "' عبر الصالة/الممر.";
                    if (sketchMode) codeWarnings.Add(errTxt);
                    else connectivityErrors.Add(errTxt);
                }
            }

            // 6. Explicit Windows (when provided) + Automatic Exterior Windows & Egyptian Code 10% Ventilation Audit
            HashSet<string> explicitWinRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (drawWindows && explicitWindowsRaw != null && explicitWindowsRaw.Count > 0)
            {
                for (int wi = 0; wi < explicitWindowsRaw.Count; wi++)
                {
                    Dictionary<string, object> ew = AsDict(explicitWindowsRaw[wi]);
                    if (ew == null) continue;
                    string rQuery = GetStr(ew, "room") ?? GetStr(ew, "to") ?? "";
                    ArchRoomSpec rm = FindRoomByNameOrId(uniqueRooms, rQuery);
                    if (rm == null) continue;
                    string wSide = (GetStr(ew, "side") ?? GetStr(ew, "wall_side") ?? "").Trim().ToLowerInvariant();
                    ArchWallSegment seg = !string.IsNullOrEmpty(wSide)
                        ? (FindLongestExteriorWallOnSide(segments, rm.Id, wSide) ?? FindLongestSharedWall(segments, "", rm.Id, true, wSide))
                        : FindLongestSharedWall(segments, "", rm.Id, true, "");
                    if (seg == null) continue;
                    double segLen = seg.EndCoord - seg.StartCoord;
                    double winW = Math.Max(0.50, Math.Min(segLen - tWall - 0.30, GetDouble(ew, "width_m", 1.20)));
                    double? wOff = GetNullableDouble(ew, "offset_m");
                    double wStart = wOff.HasValue
                        ? Math.Max(seg.StartCoord + tWall * 0.5 + 0.15, Math.Min(seg.EndCoord - tWall * 0.5 - 0.15 - winW, seg.StartCoord + tWall * 0.5 + 0.15 + wOff.Value))
                        : ((seg.StartCoord + seg.EndCoord) * 0.5 - winW * 0.5);
                    double winH = GetDouble(ew, "height_m", (rm.Category == "bathroom" || rm.Category == "guest_wc" || rm.Category == "ensuite") ? 0.80 : 1.25);
                    windows.Add(new ArchWindowOpening
                    {
                        RoomId = rm.Id,
                        IsHorizontalWall = seg.IsHorizontal,
                        WallCenterCoord = seg.CenterCoord,
                        StartCoord = wStart,
                        EndCoord = wStart + winW,
                        HeightM = winH
                    });
                    rm.HasExteriorWindow = true;
                    rm.WindowAreaM2 += winW * winH;
                    explicitWinRooms.Add(rm.Id);
                }
            }

            bool skipHeuristicWin = sketchMode && explicitWindowsRaw != null && explicitWindowsRaw.Count > 0;
            for (int i = 0; drawWindows && !skipHeuristicWin && i < uniqueRooms.Count; i++)
            {
                ArchRoomSpec rm = uniqueRooms[i];
                if (rm.Category == "corridor" || rm.Category == "lobby" || rm.Category == "dressing" || rm.Category == "storage" ||
                    rm.Category == "operating_room" || rm.Category == "radiology" || rm.Category == "nurse_station")
                    continue;

                ArchWallSegment bestExt = null;
                double bestLen = 0.0;
                for (int s = 0; s < segments.Count; s++)
                {
                    ArchWallSegment seg = segments[s];
                    if (!seg.IsExterior) continue;
                    if (seg.RoomNeg != rm.Id && seg.RoomPos != rm.Id) continue;
                    double segLen = seg.EndCoord - seg.StartCoord;
                    if (segLen > bestLen)
                    {
                        bestLen = segLen;
                        bestExt = seg;
                    }
                }
                if (bestExt == null)
                {
                    codeWarnings.Add("تحذير تهوية (الكود المصري): '" + rm.Name + "' لا يطل على أي جدار خارجي (يحتاج لمنور تهوية أو تعديل موقعه للواجهة).");
                    continue;
                }

                double winH = (rm.Category == "bathroom" || rm.Category == "guest_wc" || rm.Category == "ensuite") ? 0.80 : 1.25;
                double reqArea = rm.AreaM2 * 0.10;
                double targetW = Math.Max((rm.Category == "bathroom" || rm.Category == "guest_wc" || rm.Category == "ensuite") ? 0.80 : 1.40, reqArea / winH);
                double maxAllowedW = Math.Max(0.60, bestLen - tWall - 0.50);
                double winW = Math.Min(targetW, maxAllowedW);
                double mid = (bestExt.StartCoord + bestExt.EndCoord) * 0.5;
                double wStart = mid - winW * 0.5;
                double wEnd = mid + winW * 0.5;

                // Shift window away from Main Entrance door if on same exterior segment
                for (int di = 0; di < doorList.Count; di++)
                {
                    ArchDoorOpening dr = doorList[di];
                    if (dr.IsHorizontalWall == bestExt.IsHorizontal && Math.Abs(dr.WallCenterCoord - bestExt.CenterCoord) < 0.03)
                    {
                        if (Math.Min(wEnd, dr.EndCoord) - Math.Max(wStart, dr.StartCoord) > -0.25)
                        {
                            double leftSpace = (dr.StartCoord - 0.25) - (bestExt.StartCoord + tWall * 0.5 + 0.20);
                            double rightSpace = (bestExt.EndCoord - tWall * 0.5 - 0.20) - (dr.EndCoord + 0.25);
                            if (rightSpace >= leftSpace && rightSpace >= 0.80)
                            {
                                winW = Math.Min(winW, rightSpace);
                                wStart = (dr.EndCoord + 0.25 + bestExt.EndCoord - tWall * 0.5 - 0.20) * 0.5 - winW * 0.5;
                                wEnd = wStart + winW;
                            }
                            else if (leftSpace >= 0.80)
                            {
                                winW = Math.Min(winW, leftSpace);
                                wStart = (bestExt.StartCoord + tWall * 0.5 + 0.20 + dr.StartCoord - 0.25) * 0.5 - winW * 0.5;
                                wEnd = wStart + winW;
                            }
                            else
                            {
                                winW = 0.0;
                            }
                        }
                    }
                }
                if (winW >= 0.60)
                {
                    windows.Add(new ArchWindowOpening
                    {
                        RoomId = rm.Id,
                        IsHorizontalWall = bestExt.IsHorizontal,
                        WallCenterCoord = bestExt.CenterCoord,
                        StartCoord = wStart,
                        EndCoord = wEnd,
                        HeightM = winH
                    });
                    rm.HasExteriorWindow = true;
                    rm.WindowAreaM2 = winW * winH;
                }
            }
            doors = doorList;
        }

        private static int ScoreDoorNeighbor(ArchRoomSpec room, ArchRoomSpec neighbor, bool hasCorridorOrLiving)
        {
            if (room == null || neighbor == null) return -1000;
            if (room.Category == "ensuite" || room.Category == "dressing")
            {
                if (!string.IsNullOrWhiteSpace(room.EnsuiteFor))
                    return NormalizeRoomMatchText(neighbor.Name).Contains(NormalizeRoomMatchText(room.EnsuiteFor)) ? 500 : -1000;
                return neighbor.Category == "master_bedroom" ? 500 : (neighbor.Category == "corridor" ? 200 : -1000);
            }
            if (neighbor.Category == "corridor") return 400;
            if (neighbor.Category == "lobby") return 350;
            if (neighbor.Category == "living")
            {
                if (room.Category == "guest_wc") return 150;
                return 300;
            }
            if (neighbor.Category == "reception")
            {
                if (room.Category == "bedroom" || room.Category == "master_bedroom") return hasCorridorOrLiving ? -100 : 50; // bedrooms must use corridor/living when present
                if (room.Category == "guest_wc" || room.Category == "bathroom") return -50;
                return 180;
            }
            return -1000; // NEVER enter bedroom/bathroom/kitchen from another bedroom/bathroom!
        }

        private static string FindRoomContainingPoint(List<ArchRoomSpec> rooms, double x, double y)
        {
            for (int i = 0; i < rooms.Count; i++)
            {
                ArchRoomSpec r = rooms[i];
                if (x >= r.X0 - 0.02 && x <= r.X1 + 0.02 && y >= r.Y0 - 0.02 && y <= r.Y1 + 0.02)
                    return r.Id;
            }
            return "";
        }

        private static ArchRoomSpec FindRoomByNameOrId(List<ArchRoomSpec> rooms, string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return null;
            string qNorm = NormalizeRoomMatchText(query);
            for (int i = 0; i < rooms.Count; i++)
            {
                if (string.Equals(rooms[i].Id, query.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    NormalizeRoomMatchText(rooms[i].Name) == qNorm)
                    return rooms[i];
            }
            for (int i = 0; i < rooms.Count; i++)
            {
                if (NormalizeRoomMatchText(rooms[i].Name).Contains(qNorm))
                    return rooms[i];
            }
            return null;
        }

        private static ArchWallSegment FindLongestExteriorWallOnSide(List<ArchWallSegment> segments, string roomId, string side)
        {
            ArchWallSegment best = null;
            double bestLen = 0.0;
            bool wantHoriz = (side == "south" || side == "north");
            for (int i = 0; i < segments.Count; i++)
            {
                ArchWallSegment s = segments[i];
                if (!s.IsExterior || s.IsHorizontal != wantHoriz) continue;
                bool match = (side == "south" && s.RoomPos == roomId && string.IsNullOrEmpty(s.RoomNeg)) ||
                             (side == "north" && s.RoomNeg == roomId && string.IsNullOrEmpty(s.RoomPos)) ||
                             (side == "west" && s.RoomPos == roomId && string.IsNullOrEmpty(s.RoomNeg)) ||
                             (side == "east" && s.RoomNeg == roomId && string.IsNullOrEmpty(s.RoomPos));
                if (!match) continue;
                double len = s.EndCoord - s.StartCoord;
                if (len > bestLen) { bestLen = len; best = s; }
            }
            return best;
        }

        private static ArchWallSegment FindLongestSharedWall(List<ArchWallSegment> segments, string idA, string idB, bool exteriorOnly, string preferSide)
        {
            string side = (preferSide ?? "").Trim().ToLowerInvariant();
            ArchWallSegment bestPreferred = null;
            double bestPrefLen = 0.0;
            ArchWallSegment best = null;
            double bestLen = 0.0;
            for (int i = 0; i < segments.Count; i++)
            {
                ArchWallSegment s = segments[i];
                if (exteriorOnly)
                {
                    if (!s.IsExterior || (s.RoomNeg != idB && s.RoomPos != idB)) continue;
                }
                else
                {
                    if (!((s.RoomNeg == idA && s.RoomPos == idB) || (s.RoomNeg == idB && s.RoomPos == idA))) continue;
                }
                double len = s.EndCoord - s.StartCoord;
                if (!string.IsNullOrEmpty(side))
                {
                    bool sideMatch = (side == "south" && s.IsHorizontal && s.RoomPos == idB) ||
                                     (side == "north" && s.IsHorizontal && s.RoomNeg == idB) ||
                                     (side == "west" && !s.IsHorizontal && s.RoomPos == idB) ||
                                     (side == "east" && !s.IsHorizontal && s.RoomNeg == idB);
                    if (sideMatch && len > bestPrefLen) { bestPrefLen = len; bestPreferred = s; }
                }
                if (len > bestLen) { bestLen = len; best = s; }
            }
            return bestPreferred ?? best;
        }

        private static void DrawCutArchitecturalWalls(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            string wallLayer,
            double unitsPerM,
            List<ArchWallSegment> segments,
            List<ArchDoorOpening> doors,
            List<ArchWindowOpening> windows,
            List<ObjectId> createdIds)
        {
            // First compute solid runs (after subtracting door & window openings) for every wall segment
            List<List<double[]>> segSolidRuns = new List<List<double[]>>();
            for (int i = 0; i < segments.Count; i++)
            {
                ArchWallSegment seg = segments[i];
                double halfT = seg.ThicknessM * 0.5;
                List<double[]> cuts = new List<double[]>();
                for (int d = 0; d < doors.Count; d++)
                {
                    ArchDoorOpening dr = doors[d];
                    if (dr.IsHorizontalWall == seg.IsHorizontal && Math.Abs(dr.WallCenterCoord - seg.CenterCoord) < 0.03)
                    {
                        double cs = Math.Max(seg.StartCoord - halfT, dr.StartCoord);
                        double ce = Math.Min(seg.EndCoord + halfT, dr.EndCoord);
                        if (ce - cs > 0.05) cuts.Add(new double[] { cs, ce });
                    }
                }
                for (int w = 0; w < windows.Count; w++)
                {
                    ArchWindowOpening wn = windows[w];
                    if (wn.IsHorizontalWall == seg.IsHorizontal && Math.Abs(wn.WallCenterCoord - seg.CenterCoord) < 0.03)
                    {
                        double cs = Math.Max(seg.StartCoord - halfT, wn.StartCoord);
                        double ce = Math.Min(seg.EndCoord + halfT, wn.EndCoord);
                        if (ce - cs > 0.05) cuts.Add(new double[] { cs, ce });
                    }
                }

                cuts.Sort(delegate(double[] a, double[] b) { return a[0].CompareTo(b[0]); });
                double cursor = seg.StartCoord - halfT;
                double segMax = seg.EndCoord + halfT;
                List<double[]> solidRuns = new List<double[]>();
                for (int c = 0; c < cuts.Count; c++)
                {
                    if (cuts[c][0] > cursor + 0.01)
                        solidRuns.Add(new double[] { cursor, cuts[c][0] });
                    if (cuts[c][1] > cursor) cursor = cuts[c][1];
                }
                if (segMax > cursor + 0.01)
                    solidRuns.Add(new double[] { cursor, segMax });
                segSolidRuns.Add(solidRuns);
            }

            // Now draw both wall faces while subtracting perpendicular wall intersections so corners & T-junctions have zero crossing boxes
            for (int i = 0; i < segments.Count; i++)
            {
                ArchWallSegment seg = segments[i];
                double halfT = seg.ThicknessM * 0.5;
                List<double[]> solidRuns = segSolidRuns[i];
                double[] faces = new double[] { seg.CenterCoord - halfT, seg.CenterCoord + halfT };

                for (int fi = 0; fi < faces.Length; fi++)
                {
                    double faceCoord = faces[fi];
                    List<double[]> perpMasks = new List<double[]>();
                    for (int j = 0; j < segments.Count; j++)
                    {
                        if (segments[j].IsHorizontal == seg.IsHorizontal) continue;
                        double pHalf = segments[j].ThicknessM * 0.5;
                        List<double[]> pRuns = segSolidRuns[j];
                        for (int pr = 0; pr < pRuns.Count; pr++)
                        {
                            // Strictly inside perpendicular solid run -> hide crossing face line inside wall core
                            if (faceCoord > pRuns[pr][0] + 0.005 && faceCoord < pRuns[pr][1] - 0.005)
                                perpMasks.Add(new double[] { segments[j].CenterCoord - pHalf, segments[j].CenterCoord + pHalf });
                        }
                    }
                    perpMasks.Sort(delegate(double[] a, double[] b) { return a[0].CompareTo(b[0]); });

                    for (int r = 0; r < solidRuns.Count; r++)
                    {
                        double runStart = solidRuns[r][0];
                        double runEnd = solidRuns[r][1];
                        double cur = runStart;
                        for (int m = 0; m < perpMasks.Count; m++)
                        {
                            double ms0 = Math.Max(runStart, perpMasks[m][0]);
                            double ms1 = Math.Min(runEnd, perpMasks[m][1]);
                            if (ms1 <= ms0 + 0.005) continue;
                            if (ms0 > cur + 0.01)
                                EmitWallFace(ms, tr, wallLayer, seg.IsHorizontal, faceCoord, cur, ms0, unitsPerM, createdIds);
                            if (ms1 > cur) cur = ms1;
                        }
                        if (runEnd > cur + 0.01)
                            EmitWallFace(ms, tr, wallLayer, seg.IsHorizontal, faceCoord, cur, runEnd, unitsPerM, createdIds);
                    }
                }
            }
        }

        private static void EmitWallFace(BlockTableRecord ms, Transaction tr, string wallLayer, bool isHorizontal, double faceCoordM, double s0M, double s1M, double unitsPerM, List<ObjectId> createdIds)
        {
            if (isHorizontal)
                AddWallLine(ms, tr, wallLayer, s0M * unitsPerM, faceCoordM * unitsPerM, s1M * unitsPerM, faceCoordM * unitsPerM, createdIds);
            else
                AddWallLine(ms, tr, wallLayer, faceCoordM * unitsPerM, s0M * unitsPerM, faceCoordM * unitsPerM, s1M * unitsPerM, createdIds);
        }

        internal static ObjectId EnsureArchDoorBlockDef(Database db, Transaction tr, double widthM, double wallThickM, double unitsPerM, bool hingeRight)
        {
            int wMm = Math.Max(400, (int)Math.Round(widthM * 1000.0));
            int tMm = Math.Max(80, (int)Math.Round(wallThickM * 1000.0));
            int uTag = Math.Max(1, (int)Math.Round(unitsPerM * 100.0));
            string blkName = "_AI_DOOR_" + wMm.ToString(CultureInfo.InvariantCulture) + "x" + tMm.ToString(CultureInfo.InvariantCulture) + "_" + uTag.ToString(CultureInfo.InvariantCulture) + (hingeRight ? "_R" : "_L");
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(blkName)) return bt[blkName];

            bt.UpgradeOpen();
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = blkName;
            ObjectId btrId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            double wU = widthM * unitsPerM;
            double halfT = wallThickM * 0.5 * unitsPerM;
            double leafT = Math.Max(0.035 * unitsPerM, Math.Min(0.055 * unitsPerM, wU * 0.045));

            // Jamb caps on layer "0" (inherits BlockReference layer/color cleanly)
            Action<double, double, double, double> addLn = delegate(double x0, double y0, double x1, double y1)
            {
                Line ln = new Line(new Point3d(x0, y0, 0.0), new Point3d(x1, y1, 0.0));
                ln.Layer = "0";
                ln.ColorIndex = 256;
                btr.AppendEntity(ln);
                tr.AddNewlyCreatedDBObject(ln, true);
            };
            addLn(0.0, -halfT, 0.0, halfT);
            addLn(wU, -halfT, wU, halfT);

            // Architectural door leaf panel + 90-degree swing arc (swings into +Y)
            double hx = hingeRight ? wU : 0.0;
            double hy = halfT;
            double lx0 = hingeRight ? (wU - leafT) : 0.0;
            double lx1 = hingeRight ? wU : leafT;
            Polyline leafPl = new Polyline();
            leafPl.Layer = "0";
            leafPl.ColorIndex = 256;
            leafPl.AddVertexAt(0, new Point2d(lx0, hy), 0, 0, 0);
            leafPl.AddVertexAt(1, new Point2d(lx1, hy), 0, 0, 0);
            leafPl.AddVertexAt(2, new Point2d(lx1, hy + wU), 0, 0, 0);
            leafPl.AddVertexAt(3, new Point2d(lx0, hy + wU), 0, 0, 0);
            leafPl.Closed = true;
            btr.AppendEntity(leafPl);
            tr.AddNewlyCreatedDBObject(leafPl, true);

            Arc swingArc = new Arc(
                new Point3d(hx, hy, 0.0),
                wU,
                hingeRight ? (0.5 * Math.PI) : 0.0,
                hingeRight ? Math.PI : (0.5 * Math.PI));
            swingArc.Layer = "0";
            swingArc.ColorIndex = 256;
            btr.AppendEntity(swingArc);
            tr.AddNewlyCreatedDBObject(swingArc, true);

            return btrId;
        }

        internal static ObjectId EnsureArchWindowBlockDef(Database db, Transaction tr, double widthM, double wallThickM, double unitsPerM)
        {
            int wMm = Math.Max(300, (int)Math.Round(widthM * 1000.0));
            int tMm = Math.Max(80, (int)Math.Round(wallThickM * 1000.0));
            int uTag = Math.Max(1, (int)Math.Round(unitsPerM * 100.0));
            string blkName = "_AI_WINDOW_" + wMm.ToString(CultureInfo.InvariantCulture) + "x" + tMm.ToString(CultureInfo.InvariantCulture) + "_" + uTag.ToString(CultureInfo.InvariantCulture);
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(blkName)) return bt[blkName];

            bt.UpgradeOpen();
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = blkName;
            ObjectId btrId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            double wU = widthM * unitsPerM;
            double halfT = wallThickM * 0.5 * unitsPerM;
            double glassOff = halfT * 0.28;

            Action<double, double, double, double, short> addLn = delegate(double x0, double y0, double x1, double y1, short ci)
            {
                Line ln = new Line(new Point3d(x0, y0, 0.0), new Point3d(x1, y1, 0.0));
                ln.Layer = "0";
                ln.ColorIndex = ci;
                btr.AppendEntity(ln);
                tr.AddNewlyCreatedDBObject(ln, true);
            };
            // Frame sills & jambs + double glazing bars
            addLn(0.0, -halfT, wU, -halfT, 3);
            addLn(0.0, halfT, wU, halfT, 3);
            addLn(0.0, -halfT, 0.0, halfT, 3);
            addLn(wU, -halfT, wU, halfT, 3);
            addLn(0.0, -glassOff, wU, -glassOff, 4);
            addLn(0.0, glassOff, wU, glassOff, 4);

            return btrId;
        }

        private static void DrawArchitecturalDoorsAndWindows(
            Database db,
            BlockTableRecord ms,
            Transaction tr,
            string layer,
            double unitsPerM,
            double tWall,
            List<ArchDoorOpening> doors,
            List<ArchWindowOpening> windows,
            List<ObjectId> createdIds)
        {
            double halfT = tWall * 0.5;
            for (int i = 0; i < doors.Count; i++)
            {
                ArchDoorOpening dr = doors[i];
                if (dr.IsOpenPassage)
                {
                    double cNeg = dr.WallCenterCoord - halfT;
                    double cPos = dr.WallCenterCoord + halfT;
                    if (dr.IsHorizontalWall)
                    {
                        AddLayerLine(ms, tr, layer, 256, dr.StartCoord * unitsPerM, cNeg * unitsPerM, dr.StartCoord * unitsPerM, cPos * unitsPerM, createdIds);
                        AddLayerLine(ms, tr, layer, 256, dr.EndCoord * unitsPerM, cNeg * unitsPerM, dr.EndCoord * unitsPerM, cPos * unitsPerM, createdIds);
                    }
                    else
                    {
                        AddLayerLine(ms, tr, layer, 256, cNeg * unitsPerM, dr.StartCoord * unitsPerM, cPos * unitsPerM, dr.StartCoord * unitsPerM, createdIds);
                        AddLayerLine(ms, tr, layer, 256, cNeg * unitsPerM, dr.EndCoord * unitsPerM, cPos * unitsPerM, dr.EndCoord * unitsPerM, createdIds);
                    }
                    continue;
                }

                // Insert Door as a true AutoCAD BlockReference (_AI_DOOR_...) with exact 90-degree rotation
                double dw = dr.WidthM;
                bool hingeAtEnd = dr.IsHorizontalWall
                    ? (Math.Abs(dr.HingeM.X - dr.EndCoord) < Math.Abs(dr.HingeM.X - dr.StartCoord))
                    : (Math.Abs(dr.HingeM.Y - dr.EndCoord) < Math.Abs(dr.HingeM.Y - dr.StartCoord));

                Point3d insPt;
                double rotRad;
                bool useRightBlock;
                if (dr.IsHorizontalWall)
                {
                    bool swingUp = (dr.WallSideInB == "S");
                    if (swingUp)
                    {
                        insPt = new Point3d(dr.StartCoord * unitsPerM, dr.WallCenterCoord * unitsPerM, 0.0);
                        rotRad = 0.0;
                        useRightBlock = hingeAtEnd;
                    }
                    else
                    {
                        insPt = new Point3d(dr.EndCoord * unitsPerM, dr.WallCenterCoord * unitsPerM, 0.0);
                        rotRad = Math.PI;
                        useRightBlock = !hingeAtEnd;
                    }
                }
                else
                {
                    bool swingRight = (dr.WallSideInB == "W");
                    if (!swingRight)
                    {
                        insPt = new Point3d(dr.WallCenterCoord * unitsPerM, dr.StartCoord * unitsPerM, 0.0);
                        rotRad = 0.5 * Math.PI;
                        useRightBlock = hingeAtEnd;
                    }
                    else
                    {
                        insPt = new Point3d(dr.WallCenterCoord * unitsPerM, dr.EndCoord * unitsPerM, 0.0);
                        rotRad = 1.5 * Math.PI;
                        useRightBlock = !hingeAtEnd;
                    }
                }

                ObjectId doorDefId = EnsureArchDoorBlockDef(db, tr, dw, tWall, unitsPerM, useRightBlock);
                BlockReference doorRef = new BlockReference(insPt, doorDefId);
                doorRef.Rotation = rotRad;
                doorRef.Layer = layer;
                doorRef.ColorIndex = 256;
                ms.AppendEntity(doorRef);
                tr.AddNewlyCreatedDBObject(doorRef, true);
                createdIds.Add(doorRef.ObjectId);
            }

            for (int i = 0; i < windows.Count; i++)
            {
                ArchWindowOpening wn = windows[i];
                ObjectId winDefId = EnsureArchWindowBlockDef(db, tr, wn.WidthM, tWall, unitsPerM);
                Point3d wIns = wn.IsHorizontalWall
                    ? new Point3d(wn.StartCoord * unitsPerM, wn.WallCenterCoord * unitsPerM, 0.0)
                    : new Point3d(wn.WallCenterCoord * unitsPerM, wn.StartCoord * unitsPerM, 0.0);
                BlockReference winRef = new BlockReference(wIns, winDefId);
                winRef.Rotation = wn.IsHorizontalWall ? 0.0 : (0.5 * Math.PI);
                winRef.Layer = layer;
                winRef.ColorIndex = 256;
                ms.AppendEntity(winRef);
                tr.AddNewlyCreatedDBObject(winRef, true);
                createdIds.Add(winRef.ObjectId);
            }
        }

        private static void AddWallLine(BlockTableRecord ms, Transaction tr, string layer, double x0, double y0, double x1, double y1, List<ObjectId> createdIds)
        {
            AddLayerLine(ms, tr, layer, 256, x0, y0, x1, y1, createdIds);
        }

        private static void AddLayerLine(BlockTableRecord ms, Transaction tr, string layer, short colorIndex, double x0, double y0, double x1, double y1, List<ObjectId> createdIds)
        {
            Line ln = new Line(new Point3d(x0, y0, 0.0), new Point3d(x1, y1, 0.0));
            ln.Layer = layer;
            ln.ColorIndex = colorIndex;
            ms.AppendEntity(ln);
            tr.AddNewlyCreatedDBObject(ln, true);
            createdIds.Add(ln.ObjectId);
        }

        internal static void AddArchDimension(Database db, BlockTableRecord ms, Transaction tr, string layer, double unitsPerM, Point3d p1, Point3d p2, Point3d dimLinePt, string textOverride, List<ObjectId> createdIds, short colorIndex = 9)
        {
            AlignedDimension dim = new AlignedDimension(p1, p2, dimLinePt, textOverride, db.Dimstyle);
            dim.Layer = layer;
            dim.ColorIndex = colorIndex;
            try
            {
                Autodesk.AutoCAD.Colors.Color softClr = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, colorIndex);
                dim.Dimclrd = softClr;
                dim.Dimclre = softClr;
                dim.Dimclrt = softClr;
                dim.Dimtxt = 0.16 * unitsPerM;
                dim.Dimasz = 0.10 * unitsPerM;
                dim.Dimexo = 0.08 * unitsPerM;
                dim.Dimexe = 0.08 * unitsPerM;
                dim.Dimgap = 0.06 * unitsPerM;
            }
            catch (System.Exception __swallowed5) { CadDiagnosticLog.Warn("CadArchitecturalLayoutTools:L2423", __swallowed5); }
            ms.AppendEntity(dim);
            tr.AddNewlyCreatedDBObject(dim, true);
            if (createdIds != null) createdIds.Add(dim.ObjectId);
        }

        /// <summary>
        /// Deterministic CAD sketch extractor: converts rough LINE/LWPOLYLINE wall lines + TEXT/MTEXT
        /// room labels in AutoCAD selection (or ModelSpace) into structured rooms[] and optionally builds
        /// a clean architectural floorplan via DesignArchitecturalFloorplan(sketch_mode: true).
        /// </summary>
        private static Dictionary<string, object> ExtractSketchFromCad(Document doc, Dictionary<string, object> args)
        {
            if (doc == null) return Err("No active AutoCAD document.");
            Database db = doc.Database;
            bool selectedOnly = GetBool(args, "selected_only", false);
            bool buildPlan = GetBool(args, "build", false);
            bool previewOnly = GetBool(args, "preview_only", true);
            double wallThickM = Math.Max(0.10, Math.Min(0.45, GetDouble(args, "wall_thickness_m", 0.20)));
            double snapTolM = Math.Max(0.02, Math.Min(0.25, GetDouble(args, "snap_tolerance_m", 0.10)));
            double? overrideUnitsPerM = GetNullableDouble(args, "units_per_m");
            List<string> argHandles = GetStringList(args, "handles");
            if (argHandles.Count == 0 && selectedOnly)
                argHandles = GetSelectedHandleStrings(doc);
            if (argHandles.Count == 0 && !args.ContainsKey("selected_only"))
            {
                List<string> curSel = GetSelectedHandleStrings(doc);
                if (curSel.Count > 0) argHandles = curSel;
            }
            HashSet<string> handleSet = new HashSet<string>(argHandles, StringComparer.OrdinalIgnoreCase);

            double unitsPerM = 1.0;
            List<double[]> hLines = new List<double[]>(); // [y, x0, x1] in m
            List<double[]> vLines = new List<double[]>(); // [x, y0, y1] in m
            List<List<Point2d>> closedPolys = new List<List<Point2d>>();
            List<KeyValuePair<Point2d, string>> labels = new List<KeyValuePair<Point2d, string>>();
            int rawSegments = 0;
            int angledSegments = 0;

            using (DocumentLock docLock = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                Dictionary<string, bool> layerHidden = BuildLayerHiddenMap(db, tr);

                if (overrideUnitsPerM.HasValue && overrideUnitsPerM.Value > 1e-6)
                {
                    unitsPerM = overrideUnitsPerM.Value;
                }
                else
                {
                    bool scInf;
                    string scWarn;
                    unitsPerM = ResolveLightingUnitsPerMeter(db, ms, tr, layerHidden, out scInf, out scWarn);
                    if (unitsPerM <= 1e-9) unitsPerM = 1.0;
                }

                Action<Point2d, Point2d> collectSeg = delegate(Point2d p0, Point2d p1)
                {
                    double x0 = p0.X / unitsPerM, y0 = p0.Y / unitsPerM;
                    double x1 = p1.X / unitsPerM, y1 = p1.Y / unitsPerM;
                    double dx = x1 - x0, dy = y1 - y0;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < 0.20) return;
                    rawSegments++;
                    if (Math.Abs(dy) <= Math.Max(0.05, len * 0.08))
                    {
                        double ym = (y0 + y1) * 0.5;
                        hLines.Add(new double[] { ym, Math.Min(x0, x1), Math.Max(x0, x1) });
                    }
                    else if (Math.Abs(dx) <= Math.Max(0.05, len * 0.08))
                    {
                        double xm = (x0 + x1) * 0.5;
                        vLines.Add(new double[] { xm, Math.Min(y0, y1), Math.Max(y0, y1) });
                    }
                    else
                    {
                        angledSegments++;
                    }
                };

                foreach (ObjectId oid in ms)
                {
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    if (handleSet.Count > 0 && !handleSet.Contains(ent.Handle.ToString())) continue;
                    if (handleSet.Count == 0 && IsAiAnnotationLayer(ent.Layer)) continue;

                    if (ent is Line)
                    {
                        Line ln = (Line)ent;
                        collectSeg(new Point2d(ln.StartPoint.X, ln.StartPoint.Y), new Point2d(ln.EndPoint.X, ln.EndPoint.Y));
                    }
                    else if (ent is Polyline)
                    {
                        Polyline pl = (Polyline)ent;
                        int n = pl.NumberOfVertices;
                        if (n < 2) continue;
                        List<Point2d> pts = new List<Point2d>();
                        for (int vi = 0; vi < n; vi++)
                        {
                            Point2d vp = pl.GetPoint2dAt(vi);
                            pts.Add(new Point2d(vp.X / unitsPerM, vp.Y / unitsPerM));
                        }
                        int segCount = pl.Closed ? n : (n - 1);
                        for (int vi = 0; vi < segCount; vi++)
                        {
                            Point2d a = pl.GetPoint2dAt(vi);
                            Point2d b = pl.GetPoint2dAt((vi + 1) % n);
                            collectSeg(a, b);
                        }
                        if (pl.Closed && n >= 4)
                        {
                            double area = Math.Abs(ComputePolygonAreaSigned(pts));
                            if (area >= 1.0 && area <= 2500.0)
                                closedPolys.Add(pts);
                        }
                    }
                    else if (ent is DBText)
                    {
                        DBText dt = (DBText)ent;
                        string t = (dt.TextString ?? "").Trim();
                        if (!string.IsNullOrEmpty(t))
                            labels.Add(new KeyValuePair<Point2d, string>(new Point2d(dt.Position.X / unitsPerM, dt.Position.Y / unitsPerM), t));
                    }
                    else if (ent is MText)
                    {
                        MText mt = (MText)ent;
                        string t = CleanMTextForVisual(!string.IsNullOrEmpty(mt.Text) ? mt.Text : (mt.Contents ?? "")).Trim();
                        if (!string.IsNullOrEmpty(t))
                            labels.Add(new KeyValuePair<Point2d, string>(new Point2d(mt.Location.X / unitsPerM, mt.Location.Y / unitsPerM), t));
                    }
                }
                tr.Commit();
            }

            // Cluster orthogonal H/V wall coordinates
            Func<List<double>, List<double>> clusterCoords = delegate(List<double> raw)
            {
                raw.Sort();
                List<double> outC = new List<double>();
                for (int i = 0; i < raw.Count; i++)
                {
                    if (outC.Count == 0 || Math.Abs(raw[i] - outC[outC.Count - 1]) > snapTolM)
                        outC.Add(raw[i]);
                    else
                        outC[outC.Count - 1] = (outC[outC.Count - 1] + raw[i]) * 0.5;
                }
                return outC;
            };

            List<double> xsRaw = new List<double>();
            List<double> ysRaw = new List<double>();
            for (int i = 0; i < hLines.Count; i++) ysRaw.Add(hLines[i][0]);
            for (int i = 0; i < vLines.Count; i++) xsRaw.Add(vLines[i][0]);
            List<double> xs = clusterCoords(xsRaw);
            List<double> ys = clusterCoords(ysRaw);

            List<Dictionary<string, object>> extractedRooms = new List<Dictionary<string, object>>();
            HashSet<int> usedLabels = new HashSet<int>();
            double minRx = double.MaxValue, minRy = double.MaxValue, maxRx = double.MinValue, maxRy = double.MinValue;

            // Strategy 1: If distinct closed room polylines exist (>=2), extract them directly
            if (closedPolys.Count >= 2)
            {
                for (int pi = 0; pi < closedPolys.Count; pi++)
                {
                    List<Point2d> poly = closedPolys[pi];
                    double px0 = double.MaxValue, py0 = double.MaxValue, px1 = double.MinValue, py1 = double.MinValue;
                    for (int k = 0; k < poly.Count; k++)
                    {
                        if (poly[k].X < px0) px0 = poly[k].X;
                        if (poly[k].Y < py0) py0 = poly[k].Y;
                        if (poly[k].X > px1) px1 = poly[k].X;
                        if (poly[k].Y > py1) py1 = poly[k].Y;
                    }
                    double rw = px1 - px0, rd = py1 - py0;
                    if (rw < 0.7 || rd < 0.7) continue;

                    string roomName = "Room " + (extractedRooms.Count + 1);
                    for (int li = 0; li < labels.Count; li++)
                    {
                        if (usedLabels.Contains(li)) continue;
                        Point2d lp = labels[li].Key;
                        if (lp.X >= px0 && lp.X <= px1 && lp.Y >= py0 && lp.Y <= py1)
                        {
                            roomName = labels[li].Value;
                            usedLabels.Add(li);
                            break;
                        }
                    }
                    if (px0 < minRx) minRx = px0; if (py0 < minRy) minRy = py0;
                    if (px1 > maxRx) maxRx = px1; if (py1 > maxRy) maxRy = py1;
                    extractedRooms.Add(new Dictionary<string, object>
                    {
                        { "name", roomName },
                        { "category", NormalizeArchCategory(null, roomName) },
                        { "x_m", Math.Round(px0, 2) },
                        { "y_m", Math.Round(py0, 2) },
                        { "width_m", Math.Round(rw, 2) },
                        { "depth_m", Math.Round(rd, 2) }
                    });
                }
            }

            // Strategy 2: Reconstruct cells from orthogonal wall lines when no closed room polylines were found
            if (extractedRooms.Count == 0 && xs.Count >= 2 && ys.Count >= 2)
            {
                Func<double, double, double, bool> hasWallH = delegate(double yVal, double xa, double xb)
                {
                    double cover = 0.0;
                    for (int i = 0; i < hLines.Count; i++)
                    {
                        if (Math.Abs(hLines[i][0] - yVal) > snapTolM * 1.5) continue;
                        double ov = Math.Min(xb, hLines[i][2]) - Math.Max(xa, hLines[i][1]);
                        if (ov > 0.0) cover += ov;
                    }
                    return cover >= (xb - xa) * 0.45;
                };
                Func<double, double, double, bool> hasWallV = delegate(double xVal, double ya, double yb)
                {
                    double cover = 0.0;
                    for (int i = 0; i < vLines.Count; i++)
                    {
                        if (Math.Abs(vLines[i][0] - xVal) > snapTolM * 1.5) continue;
                        double ov = Math.Min(yb, vLines[i][2]) - Math.Max(ya, vLines[i][1]);
                        if (ov > 0.0) cover += ov;
                    }
                    return cover >= (yb - ya) * 0.45;
                };

                for (int r = 0; r < ys.Count - 1; r++)
                {
                    double ya = ys[r], yb = ys[r + 1];
                    if (yb - ya < 0.80) continue;
                    for (int c = 0; c < xs.Count - 1; c++)
                    {
                        double xa = xs[c], xb = xs[c + 1];
                        if (xb - xa < 0.80) continue;
                        int enclosedSides = (hasWallH(ya, xa, xb) ? 1 : 0) + (hasWallH(yb, xa, xb) ? 1 : 0) +
                                            (hasWallV(xa, ya, yb) ? 1 : 0) + (hasWallV(xb, ya, yb) ? 1 : 0);
                        if (enclosedSides < 3) continue;

                        string roomName = "Room " + (extractedRooms.Count + 1);
                        for (int li = 0; li < labels.Count; li++)
                        {
                            if (usedLabels.Contains(li)) continue;
                            Point2d lp = labels[li].Key;
                            if (lp.X >= xa && lp.X <= xb && lp.Y >= ya && lp.Y <= yb)
                            {
                                roomName = labels[li].Value;
                                usedLabels.Add(li);
                                break;
                            }
                        }
                        if (xa < minRx) minRx = xa; if (ya < minRy) minRy = ya;
                        if (xb > maxRx) maxRx = xb; if (yb > maxRy) maxRy = yb;
                        extractedRooms.Add(new Dictionary<string, object>
                        {
                            { "name", roomName },
                            { "category", NormalizeArchCategory(null, roomName) },
                            { "x_m", Math.Round(xa, 2) },
                            { "y_m", Math.Round(ya, 2) },
                            { "width_m", Math.Round(xb - xa, 2) },
                            { "depth_m", Math.Round(yb - ya, 2) }
                        });
                    }
                }
            }

            if (extractedRooms.Count == 0)
            {
                return Err("لم يتم العثور على غرف مغلقة أو شبكة جدران متعامدة واضحة في الرسم/التحديد. تأكد من تحديد خطوط الكروكي (LINE/LWPOLYLINE) أو إرفاق صورة الكروكي عبر زر [📎 كروكي].");
            }

            // Normalize origin to [0, 0] for clean rooms[] output
            double originShiftX = minRx;
            double originShiftY = minRy;
            for (int i = 0; i < extractedRooms.Count; i++)
            {
                extractedRooms[i]["x_m"] = Math.Round((double)extractedRooms[i]["x_m"] - originShiftX, 2);
                extractedRooms[i]["y_m"] = Math.Round((double)extractedRooms[i]["y_m"] - originShiftY, 2);
            }

            Dictionary<string, object> res = new Dictionary<string, object>
            {
                { "units_per_m", unitsPerM },
                { "raw_segments", rawSegments },
                { "angled_segments_ignored", angledSegments },
                { "labels_found", labels.Count },
                { "rooms_extracted", extractedRooms.Count },
                { "total_width_m", Math.Round(maxRx - minRx, 2) },
                { "total_depth_m", Math.Round(maxRy - minRy, 2) },
                { "rooms", extractedRooms }
            };

            if (buildPlan)
            {
                Dictionary<string, object> buildArgs = new Dictionary<string, object>
                {
                    { "sketch_mode", true },
                    { "coordinate_mode", "centerline" },
                    { "wall_thickness_m", wallThickM },
                    { "origin_m", new double[] { originShiftX, originShiftY } },
                    { "rooms", extractedRooms },
                    { "replace_existing", GetBool(args, "replace_existing", true) },
                    { "preview_only", previewOnly },
                    { "zoom", GetBool(args, "zoom", true) }
                };
                Dictionary<string, object> built = DesignArchitecturalFloorplan(doc, buildArgs);
                res["build_result"] = built;
                if (built == null || !built.ContainsKey("ok") || !(built["ok"] is bool) || !(bool)built["ok"])
                {
                    res["ok"] = false;
                    res["error"] = built != null && built.ContainsKey("error") ? built["error"] : "Failed to build floorplan from extracted CAD sketch.";
                    return res;
                }
            }

            return Ok(res);
        }
    }
}
