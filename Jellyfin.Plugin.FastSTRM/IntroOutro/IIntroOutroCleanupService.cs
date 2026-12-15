using System;

namespace FastSTRM.IntroOutro;

public enum IntroOutroCleanupStartResult
{
    Started,
    Busy,
    LibraryNotFound
}

public enum IntroOutroCleanupState
{
    Idle,
    Running,
    Completed,
    Cancelled,
    Failed
}

public sealed record IntroOutroCleanupSnapshot(
    Guid? LibraryId,
    string LibraryName,
    IntroOutroCleanupState State,
    int Total,
    int Processed,
    int ItemsCleared,
    int SegmentsCleared,
    int Failed,
    string? Message);

public interface IIntroOutroCleanupService
{
    IntroOutroCleanupSnapshot GetSnapshot();

    IntroOutroCleanupStartResult Start(Guid libraryId);
}
