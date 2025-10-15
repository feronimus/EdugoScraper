using ClosedXML.Excel;
using EdugoScraper;
using System.Globalization;

public sealed class ExcelReportService
{
    #region API

    public async Task ExportAsync(
        IEnumerable<GroupData> groups,
        IEnumerable<TeacherDto> teachers,
        ScrapeSettings settings,
        DateTime? today = null,
        CancellationToken ct = default)
    {
        var outputDir = settings.OutputDir;
        Directory.CreateDirectory(outputDir);

        var totalsDir = Path.Combine(outputDir, "Demo_Totals");
        var teachersDir = Path.Combine(outputDir, "Teachers_Analytics");
        Directory.CreateDirectory(totalsDir);
        Directory.CreateDirectory(teachersDir);

        await ExportTeacherTotalsXlsx(
            groups,
            teachers,
            Path.Combine(totalsDir, $"Teacher_Totals_MacMillan_JustSpeak_{settings.Month}.xlsx"),
            GroupCategory.Demo_MacMillan_JustSpeak,
            settings,
            today,
            ct);

        await ExportTeacherTotalsXlsx(
            groups,
            teachers,
            Path.Combine(totalsDir, $"Teacher_Totals_Demo_Exam_{settings.Month}.xlsx"),
            GroupCategory.Demo_Exam,
            settings,
            today,
            ct);

        await ExportTeachersListXlsx(
            teachers,
            Path.Combine(teachersDir, $"Teachers_Analytics_{settings.Month}.xlsx"),
            settings.IncludeDemo_MacMillan_JustSpeak ? "demo" : settings.IncludeDemo_Exam ? "exam" : "all",
            today ?? DateTime.UtcNow,
            ct);

        var groupsByTeacher = groups.GroupBy(g => g.TeacherId);
        foreach (var grp in groupsByTeacher)
        {
            if (ct.IsCancellationRequested) return;

            var teacher = teachers.FirstOrDefault(t => t.Id == grp.Key);
            var teacherName = teacher is null ? grp.First().TeacherName : $"{teacher.Name} {teacher.Surname}";
            var safeName = MakeSafeFileName(teacherName);
            var file = Path.Combine(teachersDir, $"{safeName}_Demo_Conversions_{settings.Month}.xlsx");
            await ExportDemoConversionsPerTeacherXlsx(grp, teacherName, file, settings, today, ct);
        }
    }

    #endregion API

    #region Exports

    private async Task ExportTeachersListXlsx(
        IEnumerable<TeacherDto> teachers,
        string filePath,
        string scopeName,
        DateTime generatedAt,
        CancellationToken ct)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Teachers");

        ws.Cell(1, 1).Value = "Report=Teacher Directory";
        ws.Cell(2, 1).Value = $"Scope={scopeName}";
        ws.Cell(3, 1).Value = $"GeneratedAt={generatedAt:yyyy-MM-dd HH:mm:ss}";

        var startRow = 5;
        ws.Cell(startRow, 1).Value = "Teacher Id";
        ws.Cell(startRow, 2).Value = "Teacher Name";

        var row = startRow + 1;
        foreach (var t in teachers.OrderBy(t => t.Surname).ThenBy(t => t.Name))
        {
            if (ct.IsCancellationRequested) return;
            ws.Cell(row, 1).Value = t.Id.ToString(CultureInfo.InvariantCulture);
            ws.Cell(row, 2).Value = $"{t.Name} {t.Surname}";
            row++;
        }

        StyleHeader(ws.Range(startRow, 1, startRow, 2));
        FinalizeSheet(ws, startRow, row - 1, 2);
        wb.SaveAs(filePath);
        await Task.CompletedTask;
    }

    private async Task ExportDemoConversionsPerTeacherXlsx(
        IEnumerable<GroupData> teacherGroups,
        string teacherName,
        string filePath,
        ScrapeSettings settings,
        DateTime? today,
        CancellationToken ct)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Demo Conversions");

        ws.Cell(1, 1).Value = "Report=Demo Conversions Per Teacher";
        ws.Cell(2, 1).Value = $"Month={settings.Month}";
        ws.Cell(3, 1).Value = $"Scope={(settings.IncludeDemo_MacMillan_JustSpeak ? "demo" : settings.IncludeDemo_Exam ? "exam" : "all")}";
        ws.Cell(4, 1).Value = $"Teacher={teacherName}";
        ws.Cell(5, 1).Value = $"GeneratedAt={(today ?? DateTime.UtcNow):yyyy-MM-dd HH:mm:ss}";

        var startRow = 7;
        ws.Cell(startRow, 1).Value = "Teacher";
        ws.Cell(startRow, 2).Value = "Student Id";
        ws.Cell(startRow, 3).Value = "Student Name";
        ws.Cell(startRow, 4).Value = "Group Id";
        ws.Cell(startRow, 5).Value = "Group Name";
        ws.Cell(startRow, 6).Value = "Course";
        StyleHeader(ws.Range(startRow, 1, startRow, 6));

        var row = startRow + 1;
        foreach (var g in teacherGroups.Where(x => x.Type is GroupCategory.Demo_Exam or GroupCategory.Demo_MacMillan_JustSpeak))
        {
            foreach (var s in g.Students)
            {
                if (ct.IsCancellationRequested) return;
                if (s.IsAbsent) continue;

                var contracts = s.Contracts?.Count > 0
                    ? s.Contracts
                    : (s.Contract is not null ? new List<Contract> { s.Contract } : new List<Contract>());

                foreach (var c in contracts.Where(c => c is { Active: true }))
                {
                    ws.Cell(row, 1).Value = teacherName;
                    ws.Cell(row, 2).Value = s.Id;
                    ws.Cell(row, 3).Value = s.Name;
                    ws.Cell(row, 4).Value = g.GroupId;
                    ws.Cell(row, 5).Value = g.GroupName;
                    ws.Cell(row, 6).Value = string.IsNullOrWhiteSpace(c.Course) ? g.Course : c.Course;
                    row++;
                }
            }
        }

        FinalizeSheet(ws, startRow, row - 1, 6);
        wb.SaveAs(filePath);
        await Task.CompletedTask;
    }

    private async Task ExportTeacherTotalsXlsx(
        IEnumerable<GroupData> groups,
        IEnumerable<TeacherDto> teachers,
        string filePath,
        GroupCategory type,
        ScrapeSettings settings,
        DateTime? today,
        CancellationToken ct)
    {
        var filtered = groups.Where(g => g.Type == type);
        var groupsByTeacher = filtered.GroupBy(g => g.TeacherId).ToDictionary(g => g.Key, g => g.ToList());

        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Totals");

        ws.Cell(1, 1).Value = "Report=Teacher Totals";
        ws.Cell(2, 1).Value = $"Month={settings.Month}";
        ws.Cell(3, 1).Value = $"Type={type}";
        ws.Cell(4, 1).Value = $"GeneratedAt={(today ?? DateTime.UtcNow):yyyy-MM-dd HH:mm:ss}";

        var startRow = 6;
        ws.Cell(startRow, 1).Value = "Teacher Id";
        ws.Cell(startRow, 2).Value = "Teacher Name";
        ws.Cell(startRow, 3).Value = "Lessons";
        ws.Cell(startRow, 4).Value = "Attendees";
        ws.Cell(startRow, 5).Value = "Conversions";
        ws.Cell(startRow, 6).Value = "Conversion %";
        StyleHeader(ws.Range(startRow, 1, startRow, 6));

        var row = startRow + 1;
        var totalLessons = 0;
        var totalAttendees = 0;
        var totalConv = 0;
        var teacherIdsWritten = new HashSet<long>();

        foreach (var t in teachers)
        {
            if (ct.IsCancellationRequested) return;

            groupsByTeacher.TryGetValue(t.Id, out var tgList);
            tgList ??= new List<GroupData>();
            var m = CalcMetrics(tgList, ct);

            ws.Cell(row, 1).Value = t.Id.ToString(CultureInfo.InvariantCulture);
            ws.Cell(row, 2).Value = $"{t.Name} {t.Surname}";
            ws.Cell(row, 3).Value = m.Lessons;
            ws.Cell(row, 4).Value = m.Attendees;
            ws.Cell(row, 5).Value = m.Conversions;
            ws.Cell(row, 6).SetValue(m.Attendees == 0 ? 0.0 : (double)m.Conversions / m.Attendees);
            ws.Cell(row, 6).Style.NumberFormat.Format = "0.0%";

            totalLessons += m.Lessons;
            totalAttendees += m.Attendees;
            totalConv += m.Conversions;
            teacherIdsWritten.Add(t.Id);
            row++;
        }

        foreach (var kv in groupsByTeacher)
        {
            if (ct.IsCancellationRequested) return;
            if (teacherIdsWritten.Contains(kv.Key)) continue;

            var tgList = kv.Value;
            var teacherRowName = tgList.Select(x => x.TeacherName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? $"Teacher {kv.Key}";
            var m = CalcMetrics(tgList, ct);

            ws.Cell(row, 1).Value = kv.Key.ToString(CultureInfo.InvariantCulture);
            ws.Cell(row, 2).Value = teacherRowName;
            ws.Cell(row, 3).Value = m.Lessons;
            ws.Cell(row, 4).Value = m.Attendees;
            ws.Cell(row, 5).Value = m.Conversions;
            ws.Cell(row, 6).SetValue(m.Attendees == 0 ? 0.0 : (double)m.Conversions / m.Attendees);
            ws.Cell(row, 6).Style.NumberFormat.Format = "0.0%";

            totalLessons += m.Lessons;
            totalAttendees += m.Attendees;
            totalConv += m.Conversions;
            row++;
        }

        ws.Cell(row, 1).Value = "TOTAL";
        ws.Cell(row, 2).Value = "All Teachers";
        ws.Cell(row, 3).Value = totalLessons;
        ws.Cell(row, 4).Value = totalAttendees;
        ws.Cell(row, 5).Value = totalConv;
        ws.Cell(row, 6).SetValue(totalAttendees == 0 ? 0.0 : (double)totalConv / totalAttendees);
        ws.Cell(row, 6).Style.NumberFormat.Format = "0.0%";
        ws.Range(row, 1, row, 6).Style.Font.SetBold();

        FinalizeSheet(ws, startRow, row, 6);
        wb.SaveAs(filePath);
        await Task.CompletedTask;
    }

    #endregion Exports

    #region Styling

    private static void StyleHeader(IXLRange headerRange)
    {
        headerRange.Style.Font.SetBold();
        headerRange.Style.Fill.SetBackgroundColor(XLColor.LightGray);
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        headerRange.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
    }

    private static void FinalizeSheet(IXLWorksheet ws, int headerRow, int lastRow, int lastCol)
    {
        var dataRange = ws.Range(headerRow, 1, Math.Max(headerRow, lastRow), lastCol);
        dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Hair;

        ws.SheetView.FreezeRows(headerRow);
        ws.Columns(1, lastCol).AdjustToContents();

        if (2 <= lastCol)
        {
            var nameCol = ws.Column(2);
            if (nameCol.Width < 28) nameCol.Width = 28;
        }

        ws.RangeUsed().Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
    }

    #endregion Styling

    #region Metrics

    private static Metrics CalcMetrics(List<GroupData> gs, CancellationToken ct)
    {
        var demoAttendeeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activePairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeContractsPerStudent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var g in gs)
        {
            if (ct.IsCancellationRequested) break;

            foreach (var s in g.Students)
            {
                if (string.IsNullOrWhiteSpace(s.Id)) continue;

                if (!s.IsAbsent) demoAttendeeIds.Add(s.Id);

                var contracts = s.Contracts?.Count > 0
                    ? s.Contracts
                    : (s.Contract is not null ? new List<Contract> { s.Contract } : new List<Contract>());

                var activeCountForThisStudent = 0;

                foreach (var c in contracts.Where(c => c is { Active: true }))
                {
                    var courseKey = (string.IsNullOrWhiteSpace(c.Course) ? g.Course : c.Course) ?? "";
                    var pairKey = $"{s.Id}||{courseKey}".ToLowerInvariant();
                    if (activePairs.Add(pairKey)) activeCountForThisStudent++;
                }

                if (activeCountForThisStudent > 0)
                    activeContractsPerStudent[s.Id] = activeContractsPerStudent.GetValueOrDefault(s.Id) + activeCountForThisStudent;
            }
        }

        var conversions = demoAttendeeIds.Sum(id => activeContractsPerStudent.TryGetValue(id, out var n) ? n : 0);
        var lessons = gs.Select(g => g.GroupId ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Count();

        return new Metrics
        {
            Lessons = lessons,
            Attendees = demoAttendeeIds.Count,
            Conversions = conversions
        };
    }

    private sealed class Metrics
    {
        public int Lessons { get; set; }
        public int Attendees { get; set; }
        public int Conversions { get; set; }
    }

    #endregion Metrics

    #region Utils

    private static string MakeSafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "unknown" : cleaned;
    }

    #endregion Utils
}