namespace ShowTrainer.Core.Session;

/// <summary>One trainer write at a time: each guarded write holds this from its checks through the write and read-back,
/// whichever thread, tab, background job or freeze tick it comes from. Lock order: WriteLock, then EditHistory, then EditMemory.</summary>
public static class WriteLock
{
    public static readonly object Gate = new();
}
