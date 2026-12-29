namespace OrderSystem.OrderWorker;

public sealed class OrderProcessingOptions
{
    public const string SectionName = "OrderProcessing";

    public int ProcessingDelayMs { get; set; } = 2500;
    public int MaxQuantityPerItem { get; set; } = 100;
    public double RandomFailureRate { get; set; } = 0.0;
    public ushort PrefetchCount { get; set; } = 1;
}
