namespace EdugoScraper;

public record TeacherDto(long Id, string Name, string Surname);

public sealed class ResultRow
{
    public string ResignDate { get; init; } = "";
    public string StudentId { get; init; } = "";
    public string Course { get; init; } = "";
    public string DateOfLastLesson { get; init; } = "";
    public string TeacherOrGroupName { get; init; } = "";
    public string GroupId { get; init; } = "";
    public string TeacherDayBeforeResign { get; init; } = "";
}

public enum GroupCategory : byte
{
    Demo_MacMillan_JustSpeak = 0,
    Demo_Exam = 1,
    Permanent = 2
}

public sealed class GroupData
{
    public long TeacherId { get; set; }
    public string TeacherName { get; set; } = "";
    public string GroupId { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string Course { get; set; } = "";
    public List<Student> Students { get; set; } = new();
    public DateTime DateOflesson { get; set; }
    public GroupCategory Type { get; set; }
}

public sealed class Student
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public Contract? Contract { get; set; }
    public List<Contract> Contracts { get; set; } = new();
    public bool IsAbsent { get; set; }
}

public sealed class Contract
{
    public string Course { get; set; } = "";
    public bool? Active { get; set; } = null;
    public DateTime? TerminationDate { get; set; }
    public string TerminationReason { get; set; } = "";
    public DateTime? EffectiveTerminationDate { get; set; }
    public string LastTeacher { get; set; } = "";
    public string LastGroupId { get; set; } = "";
}