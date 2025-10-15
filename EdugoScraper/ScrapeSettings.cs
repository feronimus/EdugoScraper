public sealed class ScrapeSettings
{
    public string User { get; init; } = "MagdalenaKrupa12";
    public string Pass { get; init; } = "magdalena1";
    public string[] TeacherSurnames { get; init; } = new[] { "Krupa" };
    public bool Headless { get; init; } = false;
    public DateTime StartDate { get; init; } = new DateTime(DateTime.Now.Year, 10, 1);
    public DateTime EndDate { get; init; } = new DateTime(DateTime.Now.Year, 10, 3, 23, 59, 59);
    public string Month { get; init; } = "";
    public string OutputDir { get; set; } = "";
    public bool IncludeDemo_MacMillan_JustSpeak { get; set; } = true;
    public bool IncludeDemo_Exam { get; set; } = false;
    public bool IncludePermament { get; set; } = false;
}