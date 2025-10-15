public enum ProgressKind
{
    Info,
    LoginStarted,
    LoginCompleted,
    TeacherSearchStarted,
    TeacherSearchCompleted,
    TeacherStarted,
    TeacherCompleted,
    GroupsDiscoveryStarted,
    GroupsDiscovered,
    GroupsDiscoveryCompleted,
    GroupStudentsStarted,
    GroupStudentsCountKnown,
    GroupStudentsCompleted,
    ContractsStarted,
    StudentContractProcessed,
    ContractsCompleted,
    AllDone
}

public sealed record ProgressEvent(
    ProgressKind Kind,
    string? Message = null,
    int Current = 0,
    int Total = 0,
    string? GroupId = null
);