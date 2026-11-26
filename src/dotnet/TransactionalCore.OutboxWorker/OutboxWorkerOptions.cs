namespace TransactionalCore.OutboxWorker;

public class OutboxWorkerOptions
{
    public const string SectionName = "OutboxWorker";

    public int BatchSize { get; set; } = 50;
    public int PollIntervalSeconds { get; set; } = 3;
    public int LeaseDurationSeconds { get; set; } = 30;
}
