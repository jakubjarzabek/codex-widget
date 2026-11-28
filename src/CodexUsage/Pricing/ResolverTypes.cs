namespace CodexUsage.Pricing;

// Port of resolve.rs: MatchKind
internal enum MatchKind
{
    StrictExact,
    Exact,
    Fuzzy,
    Fallback,
}

// Port of resolve.rs: BillingRoute
internal readonly record struct BillingRoute(BillingRouteKind Kind, string? Vendor)
{
    public static BillingRoute Direct(string vendor) => new(BillingRouteKind.Direct, vendor);
    public static BillingRoute Host(string vendor) => new(BillingRouteKind.Host, vendor);
    public static BillingRoute Foreign => new(BillingRouteKind.Foreign, null);
}

internal enum BillingRouteKind
{
    Direct,
    Host,
    Foreign,
}

// Port of cache.rs: HitKind (the discriminants are the step indexes of CachedHit)
internal enum HitKind
{
    ReportedOverride = 0,
    AuthoritativeIdentity = 1,
    AuthoritativeSuffix = 2,
    ModelsDevIdentity = 3,
    AuthoritativeFuzzy = 4,
    ModelsDevFuzzy = 5,
}

// Port of cache.rs: CachedHit (flags as properties instead of packed bits)
internal readonly record struct CachedHit(int Id, HitKind Kind, bool Overridden, bool Aliased, bool Estimated, bool Folded)
{
    // Port of cache.rs: CachedHit::new
    public static CachedHit New(RowMatch found, HitKind kind) =>
        new(found.Id, kind, found.Row.Source == Source.Override, false, false, false);

    // Port of cache.rs: CachedHit::through_alias
    public CachedHit ThroughAlias(bool aliased) => aliased ? this with { Aliased = true } : this;

    // Port of cache.rs: CachedHit::as_estimate
    public CachedHit AsEstimate() => this with { Estimated = true };

    // Port of cache.rs: CachedHit::through_case_fallback
    public CachedHit ThroughCaseFallback() => this with { Folded = true };

    // Port of cache.rs: CachedHit::case_fallback
    public bool CaseFallback => Folded;

    // Port of cache.rs: CachedHit::same_row
    public bool SameRow(CachedHit other) =>
        Id == other.Id && Overridden == other.Overridden && IsModelsDev == other.IsModelsDev;

    // Port of cache.rs: CachedHit::scheduled
    public bool Scheduled => (int)Kind <= (int)HitKind.AuthoritativeIdentity;

    // Port of cache.rs: CachedHit::is_models_dev
    public bool IsModelsDev => Kind == HitKind.ModelsDevIdentity || Kind == HitKind.ModelsDevFuzzy;
}

// Port of cache.rs: RequestHit
internal readonly record struct RequestHit(int? Candidate, CachedHit Row);

// Port of cache.rs: Pass
internal enum Pass
{
    Label,
    S2,
    S34,
    S3f,
    S56,
    Host,
}

internal static class PassExtensions
{
    public static readonly Pass[] Identity = [Pass.S2, Pass.S34, Pass.S3f];

    // Port of cache.rs: Pass::searches
    public static bool Searches(this Pass pass, Lookup lookup) =>
        !((lookup == Lookup.Context || lookup == Lookup.Paid) && pass == Pass.S3f);

    // Port of cache.rs: Pass::allows
    public static bool Allows(this Pass pass, string model, MatchKind kind, string? reported) => pass switch
    {
        Pass.S2 => true,
        Pass.Host => kind == MatchKind.StrictExact || kind == MatchKind.Exact
            || reported == model || !model.Contains('/'),
        Pass.S34 or Pass.S3f => kind != MatchKind.StrictExact,
        Pass.S56 => kind == MatchKind.Fuzzy || kind == MatchKind.Fallback,
        _ => false,
    };
}

// Port of resolve.rs: RowSelection
internal enum RowSelection
{
    Any,
    Hosted,
    PaidSuffix,
    FreeDirectSuffix,
}

internal static class RowSelectionExtensions
{
    // Port of resolve.rs: RowSelection::includes
    public static bool Includes(this RowSelection selection, Row row, Lookup lookup) => selection switch
    {
        RowSelection.Any => true,
        RowSelection.Hosted => row.Scope == Scope.Hosted,
        RowSelection.PaidSuffix => !row.IsFree() || (lookup == Lookup.Context && row.Scope == Scope.Direct),
        RowSelection.FreeDirectSuffix => row.Scope == Scope.Direct && row.IsFree(),
        _ => false,
    };
}

// Port of std::sync::OnceLock<T> with an explicit "set" state (the stored value may itself be null).
internal sealed class OnceCell<T>
{
    private readonly object _gate = new();
    private bool _set;
    private T? _value;

    public bool IsSet => Volatile.Read(ref _set);

    public bool TryGet(out T? value)
    {
        lock (_gate)
        {
            value = _value;
            return _set;
        }
    }

    public T? GetOrInit(Func<T?> init)
    {
        lock (_gate)
        {
            if (!_set)
            {
                _value = init();
                _set = true;
            }
            return _value;
        }
    }

    // OnceLock::clone
    public OnceCell<T> Clone()
    {
        var copy = new OnceCell<T>();
        lock (_gate)
        {
            copy._set = _set;
            copy._value = _value;
        }
        return copy;
    }
}

// Port of resolve.rs: PricingHandle
internal readonly struct PricingHandle
{
    private readonly Pricing _rates;
    private readonly PricingSchedule? _schedule;

    private PricingHandle(Pricing rates, PricingSchedule? schedule)
    {
        _rates = rates;
        _schedule = schedule;
    }

    // Port of resolve.rs: PricingHandle::new
    internal static PricingHandle New(Row row, CachedHit hit)
    {
        PricingSchedule? schedule = row.Schedule;
        if (schedule != null && !(schedule.FollowsRow || hit.Scheduled))
        {
            schedule = null;
        }
        return new PricingHandle(row.Rates() with { Estimated = hit.Estimated }, schedule);
    }

    // Port of resolve.rs: PricingHandle::on_route
    internal static PricingHandle OnRoute(Row row, BillingRoute route, string reported, string matched, CachedHit hit)
    {
        string? vendor = route.Kind switch
        {
            BillingRouteKind.Direct => route.Vendor,
            BillingRouteKind.Host => row.Scope == Scope.Direct ? route.Vendor : null,
            _ => null,
        };
        PricingSchedule? schedule = null;
        if (vendor != null)
        {
            foreach (string name in new[] { reported, matched })
            {
                string resolved = ModelAliases.ResolveModelName(name);
                foreach (string candidate in new[] { resolved, name })
                {
                    if (RowFunctions.ScheduleFor(PricingKeys.LastSegment(candidate)) is { } found)
                    {
                        schedule = found;
                        break;
                    }
                }
                if (schedule != null)
                {
                    break;
                }
            }
            schedule ??= row.Schedule is { } own && (own.FollowsRow || hit.CaseFallback) ? own : null;
            if (schedule != null && !string.Equals(schedule.Vendor, vendor, StringComparison.Ordinal))
            {
                schedule = null;
            }
        }
        return new PricingHandle(row.Rates() with { Estimated = hit.Estimated }, schedule);
    }

    // Port of resolve.rs: PricingHandle::is_time_dependent
    public bool IsTimeDependent() => _schedule != null;

    // Port of resolve.rs: PricingHandle::is_estimate
    public bool IsEstimate() => _rates.Estimated;

    // Port of resolve.rs: PricingHandle::with_rates_at(timestamp, |rates| *rates)
    public Pricing WithRatesAt(long? timestampMs) =>
        timestampMs is { } timestamp && _schedule is { } schedule ? _rates.At(schedule, timestamp) : _rates;
}

// Port of resolve.rs: AgentModel. The `[agent] model` display label is what the pi and openclaw adapters pass to the
// resolver; only a user override keyed by that exact label (or by the bare id) can match it. The Codex adapter
// logs unlabeled model ids and calls PricingIdentity / FindHandle with them, so a "[codex] X" key never matches.
internal sealed class AgentModel
{
    private readonly string _raw;

    private AgentModel(string raw, string display)
    {
        _raw = raw;
        Display = display;
    }

    public string Display { get; }

    // Port of resolve.rs: AgentModel::new
    public static AgentModel New(string agent, string raw) => new(raw, "[" + agent + "] " + raw);

    // Port of resolve.rs: AgentModel::candidates
    public (string Model, MatchKind Kind)[] Candidates() => [(Display, MatchKind.StrictExact), (_raw, MatchKind.Fuzzy)];

    // Port of resolve.rs: AgentModel::overriding_candidate
    public (string Model, MatchKind Kind)? OverridingCandidate(PricingMap? pricing)
    {
        if (pricing == null)
        {
            return null;
        }
        foreach (string model in new[] { Display, _raw })
        {
            if (pricing.HasUserOverride(model))
            {
                return (model, MatchKind.Fuzzy);
            }
        }
        return null;
    }
}
