using Microsoft.Playwright;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EdugoScraper;

public sealed class EdugoClient
{
    #region State

    private readonly IPlaywright _pw;
    private readonly IPage _page;
    private readonly IBrowserContext _ctx;
    internal readonly bool _demoOnly;
    internal readonly bool _examOnly;

    public EdugoClient(IPlaywright pw, IPage page, IBrowserContext ctx, bool demoOnly, bool examOnly)
    {
        _pw = pw;
        _page = page;
        _ctx = ctx;
        _demoOnly = demoOnly;
        _examOnly = examOnly;
    }

    #endregion State

    #region Auth

    public async Task LoginAsync(string username, string password)
    {
        await _page.GotoAsync("https://edugo.edusky.pl/");
        if (await _page.GetByRole(AriaRole.Textbox, new() { Name = "Login" }).IsVisibleAsync())
        {
            await _page.GetByRole(AriaRole.Textbox, new() { Name = "Login" }).FillAsync(username);
            await _page.GetByRole(AriaRole.Textbox, new() { Name = "Password" }).FillAsync(password);
            await _page.GetByRole(AriaRole.Button, new() { Name = "Log in" }).ClickAsync();
        }
        else
        {
            var userSel = "input[name='username'], input[name='login'], #username";
            var passSel = "input[name='password'], input[type='password']";
            await _page.FillAsync(userSel, username);
            await _page.FillAsync(passSel, password);
            await _page.Locator("button[type='submit'], button:has-text('Log in'), button:has-text('Zaloguj')").First.ClickAsync();
        }

        var dialog = _page.Locator("[role=dialog]");
        if (await dialog.IsVisibleAsync(new() { Timeout = 2000 }))
        {
            Console.WriteLine("Close the dashboard popup in the browser and press Enter");
            Console.ReadLine();
            for (int i = 0; i < 30 && await dialog.IsVisibleAsync(new() { Timeout = 500 }); i++)
                await _page.WaitForTimeoutAsync(500);
        }

        var dashboardSelectors = new[] {
            ".MuiAvatar-root",
            ".user-avatar",
            "[class*=avatar]",
            "[class*=Avatar]",
            "[class*=user]",
            "text=Magdalena Krupa",
            "[data-testid=UserMenu]",
            "[data-testid=points]"
        };

        bool dashboardReady = false;
        for (int i = 0; i < 20 && !dashboardReady; i++)
        {
            foreach (var sel in dashboardSelectors)
            {
                if (await _page.Locator(sel).IsVisibleAsync(new() { Timeout = 500 }))
                {
                    dashboardReady = true;
                    break;
                }
            }
            if (!dashboardReady)
                await _page.WaitForTimeoutAsync(500);
        }

        if (!dashboardReady) throw new Exception("Login did not reach dashboard state");
        if (await _page.Locator("text=Incorrect").IsVisibleAsync()) throw new InvalidOperationException("Login failed");
        await _ctx.StorageStateAsync();
    }

    private async Task<IAPIRequestContext> NewApiAsync()
    {
        var cookies = await _ctx.CookiesAsync();
        var accessToken = cookies.FirstOrDefault(c => c.Name == "accessToken")?.Value;
        if (string.IsNullOrEmpty(accessToken)) throw new Exception("accessToken cookie not found");
        var cookieHeader = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
        return await _pw.APIRequest.NewContextAsync(new APIRequestNewContextOptions
        {
            BaseURL = "https://edugo.edusky.pl",
            ExtraHTTPHeaders = new Dictionary<string, string>
            {
                ["accept"] = "*/*",
                ["authorization"] = $"Bearer {accessToken}",
                ["cookie"] = cookieHeader,
                ["user-agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36"
            }
        });
    }

    #endregion Auth

    #region Teachers

    public async Task<IReadOnlyList<TeacherDto>> FindTeachersByQueriesAsync(IEnumerable<string> queries)
    {
        var list = new List<TeacherDto>();
        foreach (var raw in queries.Where(q => !string.IsNullOrWhiteSpace(q)))
        {
            var q = raw.Trim();
            if (TryParseNameQuery(q, out var surname, out var name))
            {
                var results = await SearchTeachersAsync(name, surname);
                var picked = PickBest(results, name, surname);
                if (picked is not null) list.Add(picked);
            }
            else
            {
                var t = await FindTeacherBySurnameAsync(q);
                if (t is not null) list.Add(t);
            }
        }
        return Dedup(list);
    }

    private async Task<List<TeacherDto>> SearchTeachersAsync(string name, string surname)
    {
        var api = await NewApiAsync();
        var filters = new
        {
            state = 1,
            name = name ?? "",
            surname = surname ?? "",
            idCompanyOptions = (string?)null,
            idDepartment = (string?)null,
            idDepartments = Array.Empty<string>(),
            classificationType = Array.Empty<string>(),
            subjects = Array.Empty<string>(),
            city = "",
            availabilityDate = "",
            timeFrom = "",
            timeTo = "",
            native = (string?)null,
            province = Array.Empty<string>(),
            teachingModes = Array.Empty<string>(),
            agreementTypes = Array.Empty<string>(),
            hourlyRate = Array.Empty<string>(),
            tags = Array.Empty<string>(),
            idLanguageServicesCoordinator = Array.Empty<string>(),
            idAdministrativeRepresentative = Array.Empty<string>(),
            teacherActiveStatus = 0
        };
        var qs = $"teacherFilters={Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(filters))}&page=1&perPage=50&sortBy=surname&sortDirection=ASC";
        var res = await api.GetAsync($"/core/web/api/teachers?{qs}");
        if (!res.Ok) throw new Exception($"API failed {res.Status}");
        var json = await res.TextAsync();
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");
        var list = new List<TeacherDto>();
        foreach (var e in data.EnumerateArray())
        {
            var id = e.GetProperty("id").GetInt64();
            var n = e.GetProperty("name").GetString() ?? "";
            var s = e.GetProperty("surname").GetString() ?? "";
            list.Add(new TeacherDto(id, n, s));
        }
        return list;
    }

    private static TeacherDto? PickBest(IEnumerable<TeacherDto> items, string name, string surname)
    {
        static string Norm(string x)
        {
            if (string.IsNullOrWhiteSpace(x)) return "";
            var t = x.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(t.Length);
            foreach (var ch in t)
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat != UnicodeCategory.NonSpacingMark) sb.Append(ch);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        var nName = Norm(name);
        var nSur = Norm(surname);

        var exact = items.FirstOrDefault(t => Norm(t.Name) == nName && Norm(t.Surname) == nSur);
        if (exact is not null) return exact;

        var sur = items.FirstOrDefault(t => Norm(t.Surname) == nSur);
        if (sur is not null) return sur;

        return items.FirstOrDefault();
    }

    private static bool TryParseNameQuery(string input, out string surname, out string name)
    {
        surname = "";
        name = "";
        var parts = input.Split("*-*", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            surname = parts[0];
            name = string.Join(" ", parts.Skip(1));
            return true;
        }
        return false;
    }

    private static List<TeacherDto> Dedup(IEnumerable<TeacherDto> items)
    {
        var seen = new HashSet<long>();
        var res = new List<TeacherDto>();
        foreach (var t in items)
            if (seen.Add(t.Id)) res.Add(t);
        return res;
    }

    public async Task<TeacherDto?> FindTeacherBySurnameAsync(string surname)
    {
        var api = await NewApiAsync();
        var filters = new
        {
            state = 1,
            name = "",
            surname = surname,
            idCompanyOptions = (string?)null,
            idDepartment = (string?)null,
            idDepartments = Array.Empty<string>(),
            classificationType = Array.Empty<string>(),
            subjects = Array.Empty<string>(),
            city = "",
            availabilityDate = "",
            timeFrom = "",
            timeTo = "",
            native = (string?)null,
            province = Array.Empty<string>(),
            teachingModes = Array.Empty<string>(),
            agreementTypes = Array.Empty<string>(),
            hourlyRate = Array.Empty<string>(),
            tags = Array.Empty<string>(),
            idLanguageServicesCoordinator = Array.Empty<string>(),
            idAdministrativeRepresentative = Array.Empty<string>(),
            teacherActiveStatus = 0
        };
        var qs = $"teacherFilters={Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(filters))}&page=1&perPage=50&sortBy=surname&sortDirection=ASC";
        var res = await api.GetAsync($"/core/web/api/teachers?{qs}");
        if (!res.Ok) throw new Exception($"API failed {res.Status}");
        var json = await res.TextAsync();
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");
        if (data.ValueKind != JsonValueKind.Array) return null;
        var first = data.EnumerateArray().FirstOrDefault();
        if (first.ValueKind == JsonValueKind.Undefined) return null;

        var id = first.GetProperty("id").GetInt64();
        var name = first.GetProperty("name").GetString() ?? "";
        var s = first.GetProperty("surname").GetString() ?? surname;
        return new TeacherDto(id, name, s);
    }

    #endregion Teachers

    #region Groups

    public async Task<List<GroupData>> GetTeacherGroupIdsFromCompletedAsync(long teacherId, string teacherName, DateTime? dateFrom, DateTime? dateTo, IProgress<ProgressEvent>? progress = null)
    {
        if (dateFrom is null || dateTo is null) throw new ArgumentNullException("date range required");

        await _page.GotoAsync($"https://edugo.edusky.pl/teachers/{teacherId}");
        await _page.WaitForSelectorAsync("div.v-tab", new() { Timeout = 20000 });

        var nauczycielTab = _page.Locator("div.v-tab#teacher");
        if (await nauczycielTab.IsVisibleAsync(new() { Timeout = 2000 }))
            await nauczycielTab.ClickAsync();

        var zrealizowaneTab = _page.Locator("div.v-tab", new() { HasText = "ZREALIZOWANE ZAJĘCIA" });
        int tabCount = await zrealizowaneTab.CountAsync();
        if (tabCount > 1)
        {
            for (int i = 0; i < tabCount; i++)
            {
                var tab = zrealizowaneTab.Nth(i);
                if (await tab.IsVisibleAsync(new() { Timeout = 1000 }) && await tab.IsEnabledAsync())
                {
                    await tab.ClickAsync();
                    break;
                }
            }
        }
        else if (tabCount == 1 && await zrealizowaneTab.First.IsVisibleAsync(new() { Timeout = 2000 }))
        {
            await zrealizowaneTab.First.ClickAsync();
        }

        await PickDateRangeAsync(dateFrom.Value, dateTo.Value);
        await _page.WaitForSelectorAsync("table");
        await _page.WaitForTimeoutAsync(800);

        var set = new List<GroupData>();
        var rxGroup = new Regex(@"\((\d{3,})\/\d{4}\)", RegexOptions.Compiled);

        while (true)
        {
            await _page.WaitForSelectorAsync("table", new() { Timeout = 10000 });
            var rows = _page.Locator("table >> tbody >> tr");
            var count = await rows.CountAsync();

            for (int i = 0; i < count; i++)
            {
                var text = await rows.Nth(i).InnerTextAsync();
                foreach (Match m in rxGroup.Matches(text))
                {
                    if ((_demoOnly || _examOnly) && text.Contains("STAŁE"))
                        continue;

                    var num = m.Groups[1].Value;
                    var link = rows.Nth(i).Locator($":scope span.link:has-text('({num}/')");
                    if (await link.CountAsync() > 0)
                    {
                        await link.First.ClickAsync();
                        var dialog = _page.Locator(".v-dialog.v-dialog--active");
                        await dialog.WaitForAsync(new() { Timeout = 10000 });
                        await dialog.Locator("table").WaitForAsync(new() { Timeout = 10000 });

                        var courseLocator = _page.Locator("span:has-text('Kurs') b");

                        var course = await courseLocator.IsVisibleAsync(new() { Timeout = 1000 })
                            ? (await courseLocator.InnerTextAsync()).Trim()
                            : string.Empty;

                        var containsPermanent = text.Contains("STAŁE", StringComparison.OrdinalIgnoreCase) || text.Contains("STALE", StringComparison.OrdinalIgnoreCase);
                        var hasExam = course.Contains("egzamin", StringComparison.OrdinalIgnoreCase);

                        var group = new GroupData
                        {
                            TeacherId = teacherId,
                            TeacherName = teacherName,
                            GroupId = num,
                            GroupName = Regex.Match(text, @"\/(.*?)\/").Groups[1].Value.Trim(),
                            Course = course,
                            Type = containsPermanent ? GroupCategory.Permanent : hasExam ? GroupCategory.Demo_Exam : GroupCategory.Demo_MacMillan_JustSpeak
                        };

                        var include = group.Type switch
                        {
                            GroupCategory.Permanent => !_examOnly && !_demoOnly,
                            GroupCategory.Demo_MacMillan_JustSpeak => _demoOnly,
                            GroupCategory.Demo_Exam => _examOnly,
                            _ => false
                        };

                        if (!include)
                        {
                            await CloseActiveDialogAsync(dialog);
                            continue;
                        }

                        group.DateOflesson = await ParseGroupDateFromDialogAsync(dialog) ?? group.DateOflesson;

                        var studentRows = dialog.Locator("table tr");
                        var studentCount = await studentRows.CountAsync();
                        for (int j = 1; j < studentCount; j++)
                        {
                            var nm = await studentRows.Nth(j).Locator("td").Nth(0).InnerTextAsync();
                            var abs = (await studentRows.Nth(j).Locator("td").Nth(1).InnerTextAsync()).Contains("Nieobecny", StringComparison.OrdinalIgnoreCase);
                            group.Students.Add(new Student { Name = nm, IsAbsent = abs });
                        }

                        await CloseActiveDialogAsync(dialog);
                        set.Add(group);
                    }
                    progress?.Report(new ProgressEvent(ProgressKind.GroupsDiscovered, Current: set.Count));
                }
            }

            var nextBtn = _page.Locator("button[aria-label='Następna strona']:not([disabled])");
            if (await nextBtn.CountAsync() > 0)
            {
                string? prevFirstRow = null;
                if (count > 0)
                    prevFirstRow = await rows.Nth(0).InnerTextAsync();
                await nextBtn.First.ClickAsync();
                await _page.WaitForFunctionAsync(
                    "(prev) => { const rows = document.querySelectorAll('table tbody tr'); if (!rows.length) return false; return rows[0].innerText !== prev; }",
                    prevFirstRow,
                    new() { Timeout = 10000 }
                );
            }
            else
            {
                break;
            }
        }

        return set;
    }

    private async Task CloseActiveDialogAsync(ILocator dialog)
    {
        try
        {
            var closeBtns = dialog.Locator("button[aria-label='Close'], .v-btn--text:has-text('Anuluj'), .v-btn--text:has-text('Zamknij'), .v-btn:has(.mdi-close)");
            var cnt = await closeBtns.CountAsync();
            for (int i = 0; i < cnt; i++)
            {
                var btn = closeBtns.Nth(i);
                if (await btn.IsVisibleAsync(new() { Timeout = 300 }))
                {
                    await btn.ClickAsync(new() { Force = true });
                    break;
                }
            }
        }
        catch { }
        await _page.WaitForSelectorAsync(".v-dialog.v-dialog--active", new() { State = WaitForSelectorState.Detached, Timeout = 5000 });
        await _page.WaitForTimeoutAsync(50);
    }

    private async Task<DateTime?> ParseGroupDateFromDialogAsync(ILocator dialog)
    {
        var h3 = dialog.Locator("h3").First;
        if (await h3.IsVisibleAsync(new() { Timeout = 300 }))
        {
            var t = (await h3.InnerTextAsync())?.Trim() ?? "";
            var m = Regex.Match(t, @"\b(20\d{2}-\d{2}-\d{2})\b");
            if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d;
        }

        var od = dialog.Locator(":scope span:has-text('Od') b").First;
        if (await od.IsVisibleAsync(new() { Timeout = 300 }))
        {
            var s = (await od.InnerTextAsync())?.Trim();
            if (DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d2))
                return d2;
        }

        var doLoc = dialog.Locator(":scope span:has-text('Do') b").First;
        if (await doLoc.IsVisibleAsync(new() { Timeout = 300 }))
        {
            var s2 = (await doLoc.InnerTextAsync())?.Trim();
            if (DateTime.TryParseExact(s2, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d3))
                return d3;
        }

        return null;
    }

    private async Task PickDateRangeAsync(DateTime from, DateTime to)
    {
        await PickDateAsync(".v-text-field__slot:has(label:has-text('Od')) input[role='button'], #input-1018", from);
        await PickDateAsync(".v-text-field__slot:has(label:has-text('Do')) input[role='button'], #input-1022", to);
    }

    private async Task PickDateAsync(string inputSelector, DateTime date)
    {
        var input = _page.Locator(inputSelector).First;
        await input.ClickAsync();

        var dlg = _page.Locator(".v-menu__content.menuable__content__active, .v-dialog--active").First;
        await dlg.WaitForAsync(new() { Timeout = 5000 });

        await EnsureYearMonthVisibleAsync(dlg, date);

        await dlg.Locator(".v-date-picker-table--date .v-btn:not(.v-btn--disabled)")
                 .Filter(new() { HasText = date.Day.ToString() })
                 .First.ClickAsync();

        var okBtn = dlg.Locator("button:has-text('OK')");
        if (await okBtn.IsVisibleAsync(new() { Timeout = 600 })) await okBtn.ClickAsync();
    }

    private async Task EnsureYearMonthVisibleAsync(ILocator dlg, DateTime target)
    {
        var header = dlg.Locator(".v-date-picker-header__value, .v-date-picker-title, .v-picker__title").First;
        var cur = TryParsePickerMonthYear(await header.InnerTextAsync());

        if (cur is null || cur.Value.year != target.Year)
            await SelectYearAsync(dlg, target.Year);

        if (await dlg.Locator(".v-date-picker-table--month").IsVisibleAsync(new() { Timeout = 400 }))
        {
            await ClickMonthAsync(dlg, target.Month);
            await dlg.Locator(".v-date-picker-table--date").WaitForAsync(new() { Timeout = 2500 });
            return;
        }

        var prev = dlg.Locator(".v-date-picker-header .v-btn:has(.mdi-chevron-left)").First;
        var next = dlg.Locator(".v-date-picker-header .v-btn:has(.mdi-chevron-right)").First;

        for (int i = 0; i < 24; i++)
        {
            cur = TryParsePickerMonthYear(await header.InnerTextAsync());
            if (cur is { } c && c.year == target.Year && c.month == target.Month) break;

            int delta = cur is null ? 1 : (target.Year - cur.Value.year) * 12 + (target.Month - cur.Value.month);
            var btn = delta > 0 ? next : prev;

            await btn.ClickAsync(new() { Force = true });
            await _page.WaitForTimeoutAsync(80);
        }
    }

    private async Task SelectYearAsync(ILocator dlg, int year)
    {
        var toggle = dlg.Locator(".v-date-picker-title__year, .v-picker__title__year, .v-date-picker-title button").First;
        if (await dlg.Locator(".v-date-picker-years, .v-date-picker-years__container").CountAsync() == 0)
            if (await toggle.IsVisibleAsync(new() { Timeout = 700 })) await toggle.ClickAsync();

        var list = dlg.Locator(".v-date-picker-years, .v-date-picker-years__container").First;
        await list.WaitForAsync(new() { Timeout = 2500 });

        var item = list.Locator($":scope button:has-text('{year}'), :scope .v-btn:has-text('{year}'), :scope *:text-is('{year}')").First;

        for (int i = 0; i < 30 && !await item.IsVisibleAsync(new() { Timeout = 150 }); i++)
        {
            await list.EvaluateAsync("el => el.scrollTop += 240");
            await _page.WaitForTimeoutAsync(40);
        }

        await item.ClickAsync(new() { Force = true });

        var monthGrid = dlg.Locator(".v-date-picker-table--month");
        if (await monthGrid.IsVisibleAsync(new() { Timeout = 1000 })) return;

        await dlg.Locator(".v-date-picker-table--date").WaitForAsync(new() { Timeout = 2500 });
    }

    private async Task ClickMonthAsync(ILocator dlg, int month)
    {
        var labels = new[] { "sty", "lut", "mar", "kwi", "maj", "cze", "lip", "sie", "wrz", "paź", "lis", "gru" };
        var label = labels[month - 1];

        var cell = dlg.Locator(".v-date-picker-table--month .v-btn").Filter(new() { HasText = label }).First;
        if (!await cell.IsVisibleAsync(new() { Timeout = 250 }))
            cell = dlg.Locator(".v-date-picker-table--month .v-btn").Filter(new() { HasText = label.ToUpperInvariant() }).First;

        await cell.ClickAsync(new() { Force = true });
    }

    private (int year, int month)? TryParsePickerMonthYear(string header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        var h = header.Trim().ToLowerInvariant();

        var months = new Dictionary<string, int>
        {
            ["styczeń"] = 1,
            ["styczen"] = 1,
            ["january"] = 1,
            ["luty"] = 2,
            ["february"] = 2,
            ["marzec"] = 3,
            ["march"] = 3,
            ["kwiecień"] = 4,
            ["kwiecien"] = 4,
            ["april"] = 4,
            ["maj"] = 5,
            ["may"] = 5,
            ["czerwiec"] = 6,
            ["june"] = 6,
            ["lipiec"] = 7,
            ["july"] = 7,
            ["sierpień"] = 8,
            ["sierpien"] = 8,
            ["august"] = 8,
            ["wrzesień"] = 9,
            ["wrzesien"] = 9,
            ["wrz"] = 9,
            ["september"] = 9,
            ["październik"] = 10,
            ["pazdziernik"] = 10,
            ["paź"] = 10,
            ["paz"] = 10,
            ["october"] = 10,
            ["listopad"] = 11,
            ["november"] = 11,
            ["grudzień"] = 12,
            ["grudzien"] = 12,
            ["december"] = 12
        };

        var y = Regex.Match(h, @"\b(20\d{2})\b");
        if (!y.Success) return null;
        int year = int.Parse(y.Groups[1].Value);

        foreach (var kv in months)
            if (h.Contains(kv.Key)) return (year, kv.Value);

        return null;
    }

    #endregion Groups

    #region Students and contracts

    public async Task PopulateStudentsForGroupAsync(GroupData group)
    {
        await _page.GotoAsync($"https://edugo.edusky.pl/groups/{group.GroupId}");
        await _page.WaitForSelectorAsync("div.v-card__title:has-text('Uczniowie')", new() { Timeout = 20000 });

        if (group.DateOflesson == default)
        {
            var header = _page.Locator("h3").First;
            if (await header.IsVisibleAsync(new() { Timeout = 500 }))
            {
                var m = Regex.Match((await header.InnerTextAsync()) ?? "", @"\b(20\d{2}-\d{2}-\d{2})\b");
                if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    group.DateOflesson = d;
            }
            if (group.DateOflesson == default)
            {
                var od = _page.Locator(":scope span:has-text('Od') b").First;
                if (await od.IsVisibleAsync(new() { Timeout = 500 }))
                {
                    var odText = (await od.InnerTextAsync())?.Trim();
                    if (DateTime.TryParseExact(odText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                        group.DateOflesson = parsed;
                }
            }
        }

        var rows = _page.Locator("table >> tbody >> tr");
        var count = await rows.CountAsync();

        var scraped = new List<(string Id, string Name)>();
        var rxId = new Regex(@"/students/([A-Za-z0-9]+)", RegexOptions.Compiled);

        for (int i = 0; i < count; i++)
        {
            var row = rows.Nth(i);
            var a = row.Locator("a[href*='/students/']");
            if (await a.CountAsync() == 0) continue;

            var href = await a.First.GetAttributeAsync("href") ?? "";
            var nameTxt = (await a.First.InnerTextAsync())?.Trim();
            if (string.IsNullOrWhiteSpace(nameTxt))
                nameTxt = (await row.Locator("td").First.InnerTextAsync())?.Trim();

            var m = rxId.Match(href);
            if (!m.Success) continue;

            var id = m.Groups[1].Value;
            if (!string.IsNullOrWhiteSpace(nameTxt))
                scraped.Add((id, nameTxt));
        }

        var matches = MatchByTokenSet(group.Students, scraped);

        foreach (var pair in matches)
        {
            var existing = group.Students[pair.existingIndex];
            var s = scraped[pair.scrapedIndex];
            if (string.IsNullOrWhiteSpace(existing.Id)) existing.Id = s.Id;
            if (string.IsNullOrWhiteSpace(existing.Name)) existing.Name = s.Name;
        }
    }

    private static List<(int existingIndex, int scrapedIndex)> MatchByTokenSet(IList<Student> existing, IList<(string Id, string Name)> scraped)
    {
        var exSig = existing.Select((e, i) => (i, Sig: CanonicalTokenKey(e.Name))).ToList();
        var scSig = scraped.Select((s, i) => (i, Sig: CanonicalTokenKey(s.Name))).ToList();

        var exBuckets = exSig.GroupBy(x => x.Sig).ToDictionary(g => g.Key, g => g.Select(x => x.i).ToList(), StringComparer.Ordinal);
        var scBuckets = scSig.GroupBy(x => x.Sig).ToDictionary(g => g.Key, g => g.Select(x => x.i).ToList(), StringComparer.Ordinal);

        var result = new List<(int existingIndex, int scrapedIndex)>();
        var usedExisting = new HashSet<int>();
        var usedScraped = new HashSet<int>();

        foreach (var key in exBuckets.Keys)
        {
            if (!scBuckets.TryGetValue(key, out var scList)) continue;
            var exList = exBuckets[key];

            if (exList.Count == 1 && scList.Count == 1)
            {
                var ei = exList[0];
                var si = scList[0];
                result.Add((ei, si));
                usedExisting.Add(ei);
                usedScraped.Add(si);
            }
        }

        var remainingExisting = exSig.Where(x => !usedExisting.Contains(x.i)).Select(x => x.i).ToList();
        var remainingScraped = scSig.Where(x => !usedScraped.Contains(x.i)).Select(x => x.i).ToList();

        if (remainingExisting.Count == 1 && remainingScraped.Count == 1)
        {
            result.Add((remainingExisting[0], remainingScraped[0]));
        }

        return result;
    }

    private static string CanonicalTokenKey(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var norm = RemoveDiacritics(name).ToLowerInvariant();
        var tokens = Regex.Matches(norm, @"\p{L}+")
                          .Select(m => m.Value)
                          .Where(t => !string.IsNullOrWhiteSpace(t))
                          .Distinct(StringComparer.Ordinal)
                          .OrderBy(t => t, StringComparer.Ordinal)
                          .ToArray();
        return string.Join("|", tokens);
    }

    private static string RemoveDiacritics(string s)
    {
        var nf = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(nf.Length);
        foreach (var ch in nf)
        {
            var uc = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (uc != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    public async Task<List<Contract>> TryFindContractsAfterDateForOurCoursesAsync(string studentId, DateTime cutoffDate)
    {
        await _page.GotoAsync($"https://edugo.edusky.pl/students/{studentId}");

        async Task<ILocator> ResolveContractsTableAsync()
        {
            var tbl = _page.Locator(".v-data-table__wrapper table").Filter(new() { HasText = "Nr Umowy" }).First;
            if (await tbl.CountAsync() > 0) return tbl;

            var tab = _page.GetByRole(AriaRole.Tab, new() { Name = "Umowy" });
            if (await tab.IsVisibleAsync(new() { Timeout = 1500 })) await tab.ClickAsync();

            var tbl2 = _page.Locator(".v-data-table__wrapper table").Filter(new() { HasText = "Nr Umowy" }).First;
            await tbl2.WaitForAsync(new() { Timeout = 30000 });
            return tbl2;
        }

        var table = await ResolveContractsTableAsync();

        await _page.WaitForFunctionAsync(
            @"() => {
          const tbl = Array.from(document.querySelectorAll('.v-data-table__wrapper table'))
            .find(t => (t.querySelector('thead')?.innerText || '').includes('Nr Umowy'));
          if (!tbl) return false;
          const busy = tbl.closest('.v-data-table')?.querySelector('.v-progress-linear');
          return !busy;
        }",
            null,
            new() { Timeout = 30000 });

        var results = new List<Contract>();

        if (await table.Locator("tr.v-data-table__empty-wrapper").CountAsync() > 0)
            return results;

        while (true)
        {
            var rows = table.Locator("tbody tr:not(.v-data-table__empty-wrapper)");
            var count = await rows.CountAsync();

            for (int i = 0; i < count; i++)
            {
                var r = rows.Nth(i);

                var kursCell = r.Locator("td:nth-child(4)");
                string kurs = ((await kursCell.Locator("div").CountAsync()) > 0)
                    ? (await kursCell.Locator("div").InnerTextAsync()).Trim()
                    : (await kursCell.InnerTextAsync()).Trim();

                if (!CourseMatchesOurSet(kurs)) continue;

                var signTxt = (await r.Locator("td:nth-child(2)").InnerTextAsync())?.Trim() ?? "";
                if (!DateTime.TryParseExact(signTxt, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var signed))
                    continue;

                if (signed.Date < cutoffDate.Date) continue;

                results.Add(new Contract
                {
                    Course = kurs,
                    Active = true,
                    TerminationDate = null,
                    TerminationReason = null,
                    EffectiveTerminationDate = null,
                    LastTeacher = null,
                    LastGroupId = null
                });
            }

            var tableRoot = table.Locator("xpath=ancestor::*[contains(@class,'v-data-table')][1]");
            var nextBtn = tableRoot.Locator("button[aria-label='Następna strona']:not([disabled])");
            if (await nextBtn.CountAsync() == 0) break;

            string? prevKey = count > 0 ? await rows.First.InnerTextAsync() : "";
            await nextBtn.First.ClickAsync();
            await _page.WaitForFunctionAsync(
                @"prev => {
              const tbl = Array.from(document.querySelectorAll('.v-data-table__wrapper table'))
                .find(t => (t.querySelector('thead')?.innerText || '').includes('Nr Umowy'));
              const r = tbl?.querySelector('tbody tr');
              if (!r) return false;
              return r.innerText !== prev;
            }",
                prevKey,
                new() { Timeout = 10000 });
        }

        return results;
    }

    public async Task<Contract?> TryFindAnyContractAfterDateForOurCoursesAsync(string studentId, DateTime cutoffDate)
    {
        var list = await TryFindContractsAfterDateForOurCoursesAsync(studentId, cutoffDate);
        return list.FirstOrDefault();
    }

    private bool CourseMatchesOurSet(string course)
    {
        var c = course ?? string.Empty;
        if (_demoOnly) return c.Contains("just speak", StringComparison.OrdinalIgnoreCase) || c.Contains("macmillan", StringComparison.OrdinalIgnoreCase);
        if (_examOnly) return c.Contains("egzamin", StringComparison.OrdinalIgnoreCase);
        return c.Contains("just speak", StringComparison.OrdinalIgnoreCase) || c.Contains("macmillan", StringComparison.OrdinalIgnoreCase) || c.Contains("egzamin", StringComparison.OrdinalIgnoreCase);
    }

    #endregion Students and contracts

    #region Deprecated termination logic

    [Obsolete("TerminationContract Logic")]
    private async Task PopulateTerminationDetailsAsync(string agreementRelativeUrl, Contract contract)
    {
        await _page.GotoAsync($"https://edugo.edusky.pl{agreementRelativeUrl}");

        var infoCard = _page.Locator(".v-card").Filter(new() { Has = _page.Locator(".v-card__title:has-text('Informacje o umowie')") }).First;
        await infoCard.WaitForAsync(new() { Timeout = 30000 });

        await _page.WaitForFunctionAsync(
            @"() => {
            const card = Array.from(document.querySelectorAll('.v-card'))
              .find(c => (c.querySelector('.v-card__title')?.textContent || '').includes('Informacje o umowie'));
            if (!card) return false;
            const busy = card.querySelector('.v-progress-linear');
            if (busy) return false;
            return card.innerText.includes('Nr umowy');
        }",
            null,
            new() { Timeout = 30000 });

        contract.TerminationReason = await TryInnerText(infoCard, "span:has-text('Powód rozwiązania umowy:') b") ?? "";
        contract.TerminationDate = ParseDate(await TryInnerText(infoCard, "span:has-text('Data rozwiązania umowy:') b"));
        contract.EffectiveTerminationDate = ParseDate(await TryInnerText(infoCard, "span:has-text('Data efektywnego rozwiązania umowy:') b"));

        var groupsTab = _page.Locator(".v-tabs .v-tab:has-text('Dodany do grup')").First;
        if (!await groupsTab.EvaluateAsync<bool>("el => el.classList.contains('v-tab--active')"))
            await groupsTab.ClickAsync();

        var groupsTable = _page.Locator(".v-window-item.v-window-item--active .v-data-table__wrapper table:has-text('Nazwa grupy')").First;
        await groupsTable.WaitForAsync(new() { Timeout = 30000 });

        await _page.WaitForFunctionAsync(
            @"() => {
            const active = document.querySelector('.v-window-item.v-window-item--active') || document;
            const tbl = Array.from(active.querySelectorAll('.v-data-table__wrapper table'))
              .find(t => (t.querySelector('thead')?.innerText || '').includes('Nazwa grupy'));
            if (!tbl) return false;
            const busy = tbl.closest('.v-data-table')?.querySelector('.v-progress-linear');
            if (busy) return false;
            const pag = tbl.closest('.v-card, .v-data-table')?.querySelector('.v-data-footer__pagination');
            if (pag && pag.textContent && pag.textContent.trim() === '–') return false;
            const body = tbl.querySelector('tbody');
            if (!body) return false;
            const hasRows = body.querySelectorAll('tr:not(.v-data-table__empty-wrapper)').length > 0;
            const isEmpty = !!body.querySelector('tr.v-data-table__empty-wrapper');
            return hasRows || isEmpty;
        }",
            null,
            new() { Timeout = 30000 });

        if (await groupsTable.Locator("tr.v-data-table__empty-wrapper").CountAsync() > 0)
            return;

        var gRows = groupsTable.Locator("tbody tr:not(.v-data-table__empty-wrapper)");
        var gCount = await gRows.CountAsync();

        DateTime? target = contract.EffectiveTerminationDate ?? contract.TerminationDate;
        string? lastTeacher = null;
        string? lastGroupId = null;
        DateTime? bestDo = null;

        for (int i = 0; i < gCount; i++)
        {
            var gr = gRows.Nth(i);
            var link = gr.Locator("td:nth-child(1) a");
            string groupName = (await link.InnerTextAsync()).Trim();
            string href = await link.GetAttributeAsync("href") ?? "";
            string doTxt = (await gr.Locator("td:nth-child(4)").InnerTextAsync()).Trim();
            DateTime? doDate = ParseDate(doTxt);

            if (target.HasValue && doDate.HasValue && doDate.Value.Date == target.Value.Date)
            {
                lastTeacher = ExtractTeacherFromGroupName(groupName);
                lastGroupId = Regex.Match(href, @"/groups/(\d+)").Groups[1].Value;
                bestDo = doDate;
                break;
            }

            if (doDate.HasValue && (!bestDo.HasValue || doDate > bestDo))
            {
                bestDo = doDate;
                lastTeacher = ExtractTeacherFromGroupName(groupName);
                lastGroupId = Regex.Match(href, @"/groups/(\d+)").Groups[1].Value;
            }
        }

        contract.LastTeacher = lastTeacher ?? "";
        contract.LastGroupId = lastGroupId ?? "";
    }

    private static async Task<string?> TryInnerText(ILocator scope, string selector)
    {
        var loc = scope.Locator(selector).First;
        if (await loc.CountAsync() == 0) return null;
        return (await loc.InnerTextAsync())?.Trim();
    }

    private static DateTime? ParseDate(string? txt)
    {
        if (string.IsNullOrWhiteSpace(txt)) return null;
        return DateTime.TryParseExact(txt.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
    }

    private static string ExtractTeacherFromGroupName(string groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName)) return groupName?.Trim() ?? "";
        var parts = groupName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return groupName.Trim();
        if (Regex.IsMatch(parts[^1], @"^\d{1,2}:\d{2}$")) parts = parts[..^1];
        if (parts.Length >= 2 && Regex.IsMatch(parts[^1], @"^[A-ZĄĆĘŁŃÓŚŹŻ]{1,3}$")) parts = parts[..^1];
        int start = 0;
        var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "STAŁE", "STALE", "PERMANENT" };
        if (prefixes.Contains(parts[0])) start = 1;
        return string.Join(" ", parts[start..]);
    }

    #endregion Deprecated termination logic
}