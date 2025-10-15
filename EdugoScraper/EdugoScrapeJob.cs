using EdugoScraper;
using Microsoft.Playwright;

public sealed class EdugoScrapeJob
{
    private readonly ScrapeSettings _settings;
    private readonly IProgress<ProgressEvent>? _progress;

    public EdugoScrapeJob(ScrapeSettings settings, IProgress<ProgressEvent>? progress = null)
    {
        _settings = settings;
        _progress = progress;
    }

    public async Task RunAsync()
    {
        List<GroupData> allGroups;
        List<TeacherDto> allTeachers;

        await EnsureBrowsersAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = _settings.Headless,
            Args = new[] { "--disable-features=IsolateOrigins,site-per-process" }
        });

        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            ViewportSize = _settings.Headless ? null : new ViewportSize { Width = 1400, Height = 900 }
        });

        var page = await context.NewPageAsync();
        var client = new EdugoClient(playwright, page, context, _settings.IncludeDemo_MacMillan_JustSpeak, _settings.IncludeDemo_Exam);

        _progress?.Report(new ProgressEvent(ProgressKind.LoginStarted));
        await client.LoginAsync(_settings.User, _settings.Pass);
        _progress?.Report(new ProgressEvent(ProgressKind.LoginCompleted));

        _progress?.Report(new ProgressEvent(ProgressKind.TeacherSearchStarted));
        IReadOnlyList<TeacherDto> teachers = await client.FindTeachersByQueriesAsync(_settings.TeacherSurnames);
        _progress?.Report(new ProgressEvent(ProgressKind.TeacherSearchCompleted));

        if (teachers.Count == 0)
        {
            _progress?.Report(new ProgressEvent(ProgressKind.Info, "No teachers found"));
            _progress?.Report(new ProgressEvent(ProgressKind.AllDone));
            return;
        }

        var allGroupsList = new List<GroupData>();
        var totalTeachers = teachers.Count;
        var teacherIndex = 0;

        foreach (var teacher in teachers)
        {
            teacherIndex++;
            _progress?.Report(new ProgressEvent(
                ProgressKind.TeacherStarted,
                Message: $"Starting {teacher.Name} {teacher.Surname} ({teacher.Id})",
                Current: teacherIndex,
                Total: totalTeachers));

            _progress?.Report(new ProgressEvent(ProgressKind.GroupsDiscoveryStarted));

            var groups = await client.GetTeacherGroupIdsFromCompletedAsync(
                teacher.Id,
                $"{teacher.Name} {teacher.Surname}",
                _settings.StartDate,
                _settings.EndDate,
                _progress);

            _progress?.Report(new ProgressEvent(ProgressKind.GroupsDiscoveryCompleted, Total: groups.Count));

            _progress?.Report(new ProgressEvent(ProgressKind.GroupStudentsStarted, Total: groups.Count));
            int totalStudents = 0;

            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                await client.PopulateStudentsForGroupAsync(g);

                g.Students = g.Students
                    .Where(s => !string.IsNullOrWhiteSpace(s.Id))
                    .ToList();

                totalStudents += g.Students.Count;

                _progress?.Report(new ProgressEvent(ProgressKind.GroupStudentsCountKnown, GroupId: g.GroupId, Total: groups.Count));
                _progress?.Report(new ProgressEvent(ProgressKind.GroupStudentsCompleted, Current: i + 1, Total: groups.Count));
            }

            _progress?.Report(new ProgressEvent(
                ProgressKind.Info,
                Message: $"Teacher {teacher.Name} {teacher.Surname}: {groups.Count} groups; approx {totalStudents} students"));

            _progress?.Report(new ProgressEvent(ProgressKind.ContractsStarted, Total: totalStudents));
            int processed = 0;
            foreach (var g in groups)
            {
                foreach (var s in g.Students)
                {
                    if (string.IsNullOrWhiteSpace(s.Id)) { processed++; continue; }

                    if ((g.Type is not GroupCategory.Permanent) && g.DateOflesson != default)
                    {
                        var contracts = await client.TryFindContractsAfterDateForOurCoursesAsync(s.Id, g.DateOflesson);
                        s.Contracts = contracts;
                        s.Contract = contracts.FirstOrDefault();
                    }

                    processed++;
                    _progress?.Report(new ProgressEvent(ProgressKind.StudentContractProcessed, Current: processed, Total: totalStudents, GroupId: g.GroupId));
                }
            }
            _progress?.Report(new ProgressEvent(ProgressKind.ContractsCompleted, Total: totalStudents));

            allGroupsList.AddRange(groups);

            _progress?.Report(new ProgressEvent(
                ProgressKind.TeacherCompleted,
                Message: $"Finished {teacher.Name} {teacher.Surname}",
                Current: teacherIndex,
                Total: totalTeachers));
        }

        allTeachers = DedupTeachers(teachers.ToList());
        allGroups = allGroupsList;

        var exporter = new ExcelReportService();
        await exporter.ExportAsync(
            allGroups,
            allTeachers,
            _settings,
            ct: default);

        _progress?.Report(new ProgressEvent(ProgressKind.AllDone));
    }

    private static async Task EnsureBrowsersAsync()
    {
        try
        {
            using var playwright = await Playwright.CreateAsync();
            return;
        }
        catch { }

        var exitCode = await Task.Run(() =>
            Microsoft.Playwright.Program.Main(new[] { "install", "chromium" }));

        if (exitCode != 0)
            throw new Exception("Failed to install Playwright Chromium");

        using var verify = await Playwright.CreateAsync();
    }

    private static List<TeacherDto> DedupTeachers(IEnumerable<TeacherDto> items)
    {
        var set = new HashSet<long>();
        var list = new List<TeacherDto>();
        foreach (var t in items)
        {
            if (set.Add(t.Id))
                list.Add(t);
        }
        return list;
    }
}