using Spectre.Console;
using System.Diagnostics;

public sealed class Program
{
    public static async Task Main(string[] args)
    {
        var sw = Stopwatch.StartNew();
        AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", true);

        var settings = Ui.PromptSettings();

        await AnsiConsole.Progress()
            .AutoClear(false)
            .Columns(new ProgressColumn[]
            {
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new PercentageColumn(),
                new SpinnerColumn(),
            })
            .StartAsync(async ctx =>
            {
                var tLogin = ctx.AddTask("Login").IsIndeterminate();
                var tFind = ctx.AddTask("Find teachers").IsIndeterminate();
                var tTeachers = ctx.AddTask("Teachers"); tTeachers.IsIndeterminate(false); tTeachers.MaxValue = 1; tTeachers.Value = 0;
                var tGroups = ctx.AddTask("Discover groups"); tGroups.IsIndeterminate(); tGroups.MaxValue = 1; tGroups.Value = 0;
                var tStudents = ctx.AddTask("Collect students"); tStudents.IsIndeterminate(); tStudents.MaxValue = 1; tStudents.Value = 0;
                var tContracts = ctx.AddTask("Fetch contracts"); tContracts.IsIndeterminate(); tContracts.MaxValue = 1; tContracts.Value = 0;

                static void ResetIndeterminate(ProgressTask t)
                {
                    t.IsIndeterminate(true);
                    t.MaxValue = 1;
                    t.Value = 0;
                }

                static void Set(ProgressTask t, double current, double total)
                {
                    t.IsIndeterminate(false);
                    var max = Math.Max(1.0, total);
                    t.MaxValue = max;
                    t.Value = Math.Clamp(current, 0.0, max);
                }

                void Wire(ProgressEvent e)
                {
                    switch (e.Kind)
                    {
                        case ProgressKind.Info:
                            break;

                        case ProgressKind.LoginStarted:
                            ResetIndeterminate(tLogin);
                            break;

                        case ProgressKind.LoginCompleted:
                            Set(tLogin, 1, 1);
                            break;

                        case ProgressKind.TeacherSearchStarted:
                            ResetIndeterminate(tFind);
                            break;

                        case ProgressKind.TeacherSearchCompleted:
                            Set(tFind, 1, 1);
                            break;

                        case ProgressKind.TeacherStarted:
                            Set(tTeachers, Math.Max(0, e.Current - 1), Math.Max(1, e.Total));
                            tTeachers.Description = "Teachers";
                            ResetIndeterminate(tGroups);
                            ResetIndeterminate(tStudents);
                            ResetIndeterminate(tContracts);
                            break;

                        case ProgressKind.TeacherCompleted:
                            Set(tTeachers, e.Current, Math.Max(1, e.Total));
                            tTeachers.Description = "Teachers";
                            break;

                        case ProgressKind.GroupsDiscoveryStarted:
                            ResetIndeterminate(tGroups);
                            break;

                        case ProgressKind.GroupsDiscovered:
                            {
                                var cur = Math.Max(0.0, e.Current);
                                var mx = Math.Max(1.0, Math.Max(tGroups.MaxValue, cur + 3.0));
                                Set(tGroups, cur, mx);
                                break;
                            }

                        case ProgressKind.GroupsDiscoveryCompleted:
                            Set(tGroups, Math.Max(tGroups.Value, e.Total), Math.Max(1.0, e.Total));
                            break;

                        case ProgressKind.GroupStudentsStarted:
                            Set(tStudents, 0, Math.Max(1.0, e.Total));
                            break;

                        case ProgressKind.GroupStudentsCountKnown:
                            if (tStudents.MaxValue <= 1) Set(tStudents, 0, Math.Max(1.0, e.Total));
                            break;

                        case ProgressKind.GroupStudentsCompleted:
                            Set(tStudents, tStudents.Value + 1.0, Math.Max(1.0, tStudents.MaxValue));
                            break;

                        case ProgressKind.ContractsStarted:
                            Set(tContracts, 0, Math.Max(1.0, e.Total));
                            break;

                        case ProgressKind.StudentContractProcessed:
                            if (tContracts.MaxValue <= 1) Set(tContracts, 0, Math.Max(1.0, e.Total));
                            else Set(tContracts, tContracts.Value + 1.0, tContracts.MaxValue);
                            break;

                        case ProgressKind.ContractsCompleted:
                            if (tContracts.MaxValue <= 1) Set(tContracts, Math.Max(0.0, e.Total), Math.Max(1.0, e.Total));
                            else Set(tContracts, tContracts.MaxValue, tContracts.MaxValue);
                            break;

                        case ProgressKind.AllDone:
                            break;
                    }
                }

                var wired = new Progress<ProgressEvent>(ev =>
                {
                    Wire(ev);
                    OnProgress(ev, sw);
                });

                var job = new EdugoScrapeJob(settings, wired);
                await job.RunAsync();
            });

        AnsiConsole.MarkupLine($"[green]Done[/] [grey]in {sw.Elapsed:hh\\:mm\\:ss}[/]");
    }

    private static void OnProgress(ProgressEvent e, Stopwatch sw)
    {
        if (e.Kind != ProgressKind.Info || string.IsNullOrWhiteSpace(e.Message))
            return;

        var ts = sw.Elapsed.ToString(@"hh\:mm\:ss");
        var msg = Spectre.Console.Markup.Escape(e.Message!);
        AnsiConsole.MarkupLine($"[grey][[{ts}]][/] {msg}");
    }
}