using Spectre.Console;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

public static class Ui
{
    #region Entry

    public static ScrapeSettings PromptSettings()
    {
        AnsiConsole.Write(Align.Left(new FigletText("Edugo").Color(Color.Green)));
        AnsiConsole.Write(new Rule().RuleStyle("grey"));

        if (AnsiConsole.Confirm("Manage teacher list now", false)) ManageTeachersInteractive();

        var ym = PromptMonth("Select");
        var startDate = new DateTime(ym.Year, ym.Month, 1, 0, 0, 0, DateTimeKind.Local);
        var eom = new DateTime(ym.Year, ym.Month, DateTime.DaysInMonth(ym.Year, ym.Month), 23, 59, 59, DateTimeKind.Local);
        var endDate = eom > DateTime.Now ? DateTime.Now : eom;

        var rootDir = GetDefaultRootDir();
        EnsureDirectory(rootDir);
        var period = $"{ym.Year:D4}-{ym.Month:D2}";
        var yearDir = Path.Combine(rootDir, $"{ym.Year:D4}");
        var monthDir = Path.Combine(yearDir, period);
        EnsureDirectory(yearDir);
        EnsureDirectory(monthDir);

        var toggles = AnsiConsole.Prompt(
            new MultiSelectionPrompt<string>()
                .Title("Global options")
                .InstructionsText("[grey](Arrows to move; Space to toggle; Enter to accept)[/]")
                .AddChoices("Headless browser")
                .Select("Headless browser")
                .Required(false));

        var mac = "MacMillan or Just Speak demo";
        var exam = "Exam demo";
        var perm = "Permanent lessons";

        var types = AnsiConsole.Prompt(
            new MultiSelectionPrompt<string>()
                .Title("Lesson types to include")
                .InstructionsText("[grey](Arrows to move; Space to toggle; Enter to accept)[/]")
                .AddChoices(mac, exam, perm)
                .Select(mac)
                .Required(false));

        var headless = toggles.Contains("Headless browser");
        var includeMac = types.Contains(mac);
        var includeExam = types.Contains(exam);
        var includePerm = types.Contains(perm);

        var user = AnsiConsole.Prompt(
       new TextPrompt<string>("Enter username")
           .Validate(s => !string.IsNullOrWhiteSpace(s) ? ValidationResult.Success() : ValidationResult.Error("Username required")));

        var pass = AnsiConsole.Prompt(
            new TextPrompt<string>("Enter password")
                .Secret()
                .Validate(s => !string.IsNullOrWhiteSpace(s) ? ValidationResult.Success() : ValidationResult.Error("Password required")));


        var teacherQueries = SelectTeachersForRun();

        return new ScrapeSettings
        {
            User = user,
            Pass = pass,
            TeacherSurnames = teacherQueries.Length == 0 ? new[] { "Krupa" } : teacherQueries,
            Headless = headless,
            StartDate = startDate,
            EndDate = endDate,
            OutputDir = monthDir,
            Month = period,
            IncludeDemo_MacMillan_JustSpeak = includeMac,
            IncludeDemo_Exam = includeExam,
            IncludePermament = includePerm
        };
    }

    #endregion Entry

    #region Teachers

    private static string[] SelectTeachersForRun()
    {
        var store = new TeacherStore(GetTeachersPath());
        var teachers = store.Load();

        var prompt = new MultiSelectionPrompt<Teacher>()
            .Title("Select teachers")
            .InstructionsText("[grey](Arrows to move, Space to toggle, Enter to accept)[/]")
            .NotRequired()
            .AddChoices(teachers)
            .UseConverter(PrettyTeacherLabel);

        foreach (var t in teachers) prompt.Select(t);
        var picked = AnsiConsole.Prompt(prompt);

        var final = picked
            .Select(NormalizeTeacher)
            .Where(t => !t.IsEmpty)
            .Distinct(TeacherComparer.Instance)
            .ToArray();

        return final.Select(SerializeQuery).ToArray();
    }

    private static void ManageTeachersInteractive()
    {
        var store = new TeacherStore(GetTeachersPath());
        var list = store.Load();

        while (true)
        {
            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("Teacher list")
                    .AddChoices("View", "Add", "Remove", "Import CSV", "Clear all", "Back"));

            if (choice == "View")
            {
                if (list.Count == 0) { AnsiConsole.MarkupLine("[grey]No teachers[/]"); continue; }
                var table = new Table().Border(TableBorder.Rounded);
                table.AddColumn("Surname");
                table.AddColumn("Name");
                foreach (var t in list.OrderBy(t => t.Surname).ThenBy(t => t.Name)) table.AddRow(t.Surname, t.Name);
                AnsiConsole.Write(table);
            }
            else if (choice == "Add")
            {
                var input = AnsiConsole.Prompt(new TextPrompt<string>("Enter teacher as Surname*-*Name or Name Surname or Surname").AllowEmpty());
                var items = ParseTeachersCsv(input);
                list = list.Concat(items).Select(NormalizeTeacher).Where(t => !t.IsEmpty).Distinct(TeacherComparer.Instance).ToList();
                store.Save(list);
                AnsiConsole.MarkupLine("[green]Saved[/]");
            }
            else if (choice == "Remove")
            {
                if (list.Count == 0) { AnsiConsole.MarkupLine("[yellow]List is empty[/]"); continue; }
                var toRemove = AnsiConsole.Prompt(
                    new MultiSelectionPrompt<Teacher>()
                        .Title("Select teachers to remove")
                        .AddChoices(list)
                        .UseConverter(PrettyTeacherLabel));
                list = list.Except(toRemove, TeacherComparer.Instance).ToList();
                store.Save(list);
                AnsiConsole.MarkupLine("[green]Saved[/]");
            }
            else if (choice == "Import CSV")
            {
                var input = AnsiConsole.Prompt(new TextPrompt<string>("Paste CSV of teachers").AllowEmpty());
                var items = ParseTeachersCsv(input);
                list = list.Concat(items).Select(NormalizeTeacher).Where(t => !t.IsEmpty).Distinct(TeacherComparer.Instance).ToList();
                store.Save(list);
                AnsiConsole.MarkupLine("[green]Saved[/]");
            }
            else if (choice == "Clear all")
            {
                if (AnsiConsole.Confirm("Are you sure", false))
                {
                    list.Clear();
                    store.Save(list);
                    AnsiConsole.MarkupLine("[green]Cleared[/]");
                }
            }
            else if (choice == "Back") break;
        }
    }

    private static string GetTeachersPath()
    {
        var exeDir = AppContext.BaseDirectory;
        return Path.Combine(exeDir, "default_teachers.txt");
    }

    #endregion Teachers

    #region Parsing

    private static Teacher ParseTeacher(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return Teacher.Empty;
        var raw = Regex.Replace(s.Trim(), @"\s+", " ");
        if (raw.Contains("*-*"))
        {
            var p = raw.Split("*-*", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2) return new Teacher(p[0], string.Join(" ", p.Skip(1)));
            if (p.Length == 1) return new Teacher(p[0], "");
        }
        if (raw.Contains('|'))
        {
            var p = raw.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2) return new Teacher(p[0], string.Join(" ", p.Skip(1)));
            if (p.Length == 1) return new Teacher(p[0], "");
        }
        var tokens = raw.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1) return new Teacher(tokens[0], "");
        var surname = tokens[^1];
        var name = string.Join(" ", tokens[..^1]);
        return new Teacher(surname, name);
    }

    private static List<Teacher> ParseTeachersCsv(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return new List<Teacher>();
        var parts = csv.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Select(ParseTeacher).ToList();
    }

    private static Teacher NormalizeTeacher(Teacher t)
    {
        var s = Regex.Replace(t.Surname ?? "", @"\s+", " ").Trim();
        var n = Regex.Replace(t.Name ?? "", @"\s+", " ").Trim();
        return new Teacher(s, n);
    }

    private static string SerializeQuery(Teacher t)
    {
        if (string.IsNullOrWhiteSpace(t.Surname) && string.IsNullOrWhiteSpace(t.Name)) return "";
        if (string.IsNullOrWhiteSpace(t.Name)) return t.Surname;
        return $"{t.Surname}*-*{t.Name}";
    }

    private static string PrettyTeacherLabel(Teacher t)
    {
        if (t.IsEmpty) return "";
        if (string.IsNullOrWhiteSpace(t.Name)) return t.Surname;
        return $"{t.Name} {t.Surname}";
    }

    #endregion Parsing

    #region Month and IO

    private static YearMonth PromptMonth(string caption)
    {
        var allowed = GetAllowedMonths();
        return AnsiConsole.Prompt(
            new SelectionPrompt<YearMonth>()
                .Title($"{caption} month")
                .PageSize(12)
                .AddChoices(allowed)
                .UseConverter(ym => new DateTime(ym.Year, ym.Month, 1).ToString("MMMM yyyy", CultureInfo.CurrentCulture)));
    }

    private static List<YearMonth> GetAllowedMonths()
    {
        var now = DateTime.Now;
        var start = now.AddMonths(-11);
        var list = new List<YearMonth>();
        for (var d = new DateTime(start.Year, start.Month, 1); d <= now; d = d.AddMonths(1))
            list.Add(new YearMonth(d.Year, d.Month));
        return list.OrderByDescending(x => x).ToList();
    }

    private static string GetDefaultRootDir()
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            if (!string.IsNullOrWhiteSpace(desktop)) return Path.Combine(desktop, "EdugoRuns");
        }
        catch { }
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return @"C:\EdugoRuns";
        return "/tmp/edugo_runs";
    }

    private static void EnsureDirectory(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) throw new ArgumentException("Output directory is required");
        Directory.CreateDirectory(dir);
        var testFile = Path.Combine(dir, ".write_test");
        File.WriteAllText(testFile, "ok");
        File.Delete(testFile);
    }

    #endregion Month and IO

    #region Types

    public readonly record struct YearMonth(int Year, int Month) : IComparable<YearMonth>
    {
        public int CompareTo(YearMonth other)
        {
            var yc = Year.CompareTo(other.Year);
            if (yc != 0) return yc;
            return Month.CompareTo(other.Month);
        }
        public static bool operator <(YearMonth a, YearMonth b) => a.CompareTo(b) < 0;
        public static bool operator >(YearMonth a, YearMonth b) => a.CompareTo(b) > 0;
        public static bool operator <=(YearMonth a, YearMonth b) => a.CompareTo(b) <= 0;
        public static bool operator >=(YearMonth a, YearMonth b) => a.CompareTo(b) >= 0;
    }

    private readonly record struct Teacher(string Surname, string Name)
    {
        public static readonly Teacher Empty = new("", "");
        public bool IsEmpty => string.IsNullOrWhiteSpace(Surname) && string.IsNullOrWhiteSpace(Name);
        public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Surname : $"{Name} {Surname}";
    }

    private sealed class TeacherComparer : IEqualityComparer<Teacher>
    {
        public static readonly TeacherComparer Instance = new();

        public bool Equals(Teacher x, Teacher y) =>
            string.Equals(x.Surname ?? "", y.Surname ?? "", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Name ?? "", y.Name ?? "", StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(Teacher obj)
        {
            var s = (obj.Surname ?? "").ToUpperInvariant();
            var n = (obj.Name ?? "").ToUpperInvariant();
            return HashCode.Combine(s, n);
        }
    }

    private sealed class TeacherStore
    {
        private readonly string _path;

        public TeacherStore(string path)
        { _path = path; EnsureBootstrapDefaults(); }

        public List<Teacher> Load()
        {
            try
            {
                if (!File.Exists(_path)) return new List<Teacher>();
                return File.ReadAllLines(_path)
                    .Select(ParseTeacher)
                    .Select(NormalizeTeacher)
                    .Where(t => !t.IsEmpty)
                    .Distinct(TeacherComparer.Instance)
                    .ToList();
            }
            catch { return new List<Teacher>(); }
        }

        public void Save(IEnumerable<Teacher> teachers)
        {
            try
            {
                File.WriteAllLines(_path, teachers.Select(SerializeQuery));
            }
            catch { }
        }

        private void EnsureBootstrapDefaults()
        {
            try
            {
                if (File.Exists(_path)) return;
                var bootstrap = new[]
                {
                    "Krupa",
                    "Justyna Styczeń-Radoń",
                    "Sara Uchmanowicz",
                    "Weronika Orzechowska",
                    "Maja Nikel",
                    "Katarzyna Kosmaty",
                    "Martyna Poluchowicz",
                    "Martyna Bizoń",
                    "Klaudia Kosno",
                    "Amelia Iżykowska",
                    "Aleksandra Różycka",
                    "Weronika Ostrowicka",
                    "Paulina Śmigiel",
                    "Martyna Korkmaz",
                    "Zuzanna Olek",
                    "Kamil Zaremba",
                    "Anastazja Iwanowa",
                    "Jakub Dzieweczyński",
                    "Desisława Żelewa",
                    "Oleg Lipatov"
                };
                var lines = bootstrap
                    .Select(ParseTeacher)
                    .Select(NormalizeTeacher)
                    .Where(t => !t.IsEmpty)
                    .Distinct(TeacherComparer.Instance)
                    .Select(SerializeQuery)
                    .ToArray();
                File.WriteAllLines(_path, lines);
            }
            catch { }
        }
    }

    #endregion Types
}