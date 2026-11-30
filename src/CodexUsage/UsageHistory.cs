namespace CodexUsage;

/// <summary>Usage of one chart bucket. <paramref name="Start"/> is the wall-clock start of the hour / day in the report
/// time zone (<see cref="DateTimeKind.Unspecified"/>). Models sorted by ordinal name; empty for buckets without usage.</summary>
public sealed record UsageBucket(DateTime Start, long TotalTokens, double CostUsd, IReadOnlyList<ModelUsage> Models);

/// <summary>A chart period: its total and a complete, ascending list of buckets (future buckets are empty).</summary>
public sealed record UsagePeriod(UsageSection Total, IReadOnlyList<UsageBucket> Buckets);

/// <summary>Chart data: today by hour (24 buckets), this month by day, and this month plus the previous two by day.</summary>
public sealed record UsageHistory(UsagePeriod Day, UsagePeriod Month, UsagePeriod ThreeMonths);
