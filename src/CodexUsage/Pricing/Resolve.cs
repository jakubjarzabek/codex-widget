namespace CodexUsage.Pricing;

// Port of resolve.rs (non-trace parts), including the user-override branches.
// The NameCache / RequestCache are replaced by a request-level memo (PricingMap._requests): results are identical.
internal sealed partial class PricingMap
{
    // Port of resolve.rs: direct_billing_vendor
    internal static string? DirectBillingVendor(string provider)
    {
        foreach ((string id, string vendor) in PricingData.DirectBillingProviders)
        {
            if (string.Equals(id, provider, StringComparison.Ordinal))
            {
                return vendor;
            }
        }
        return null;
    }

    // Port of resolve.rs: host_billing_vendor
    internal static string? HostBillingVendor(string provider)
    {
        foreach ((string id, string vendor) in PricingData.HostsFollowingVendorPrices)
        {
            if (string.Equals(id, provider, StringComparison.Ordinal))
            {
                return vendor;
            }
        }
        return null;
    }

    // Port of models_dev.rs: is_vendor_segment
    internal static bool IsVendorSegment(string segment)
    {
        string dashed = segment.ToLowerInvariant().Replace('_', '-');
        LiteLlmSources? sources = EmbeddedSources.LiteLlmSources();
        bool direct = sources != null && sources.DirectProviders.Any(id => RowFunctions.SameHostSpelling(id, segment));
        ModelsDevCatalogRules rules = ModelsDevCatalogRules.Get();
        return direct || DirectBillingVendor(dashed) != null || rules.IsOwner(dashed) || rules.IsOwner(segment);
    }

    // Port of resolve.rs: PricingMap::find
    public Pricing? Find(string model)
    {
        var resolved = ResolveRowWith(model, [(model, MatchKind.Fuzzy)], Lookup.Pricing, ModelsDevPricing.Live);
        return resolved is { } found ? found.Found.Row.Rates() with { Estimated = found.Hit.Estimated } : null;
    }

    // Port of resolve.rs: PricingMap::explain (always available here; used by tests)
    internal (string Candidate, HitKind Step, string RowKey, Source Source)? Explain(
        string? reportedModel, IReadOnlyList<(string Model, MatchKind Kind)> candidates)
    {
        var resolved = ResolveRowWith(reportedModel, candidates, Lookup.Pricing, ModelsDevPricing.Live);
        return resolved is { } found ? (found.Model, found.Hit.Kind, found.Found.Key, found.Found.Row.Source) : null;
    }

    // Port of resolve.rs: PricingMap::resolve_at
    public (string Model, Pricing Rates)? ResolveAt(
        string? reportedModel, IReadOnlyList<(string Model, MatchKind Kind)> candidates, long? timestamp)
    {
        var resolved = ResolveRowWith(reportedModel, candidates, Lookup.Pricing, ModelsDevPricing.Live);
        if (resolved is not { } found)
        {
            return null;
        }
        return (found.Model, PricingHandle.New(found.Found.Row, found.Hit).WithRatesAt(timestamp));
    }

    // Port of resolve.rs: PricingMap::resolve_on_route_at
    internal (string Model, Pricing Rates)? ResolveOnRouteAt(
        string? reportedModel, IReadOnlyList<(string Model, MatchKind Kind)> candidates, BillingRoute route, long? timestamp)
    {
        Lookup lookup = route.Kind == BillingRouteKind.Direct ? Lookup.DirectPricing : Lookup.Pricing;
        var resolved = ResolveRowWith(reportedModel, candidates, lookup, ModelsDevPricing.Live);
        if (resolved is not { } found)
        {
            return null;
        }
        PricingHandle handle = PricingHandle.OnRoute(found.Found.Row, route, reportedModel ?? found.Model, found.Model, found.Hit);
        return (found.Model, handle.WithRatesAt(timestamp));
    }

    // Port of resolve.rs: PricingMap::available_models_dev
    internal PricingRows? AvailableModelsDev() =>
        LiveModelsDev.TryGet(out PricingRows? live) && live != null ? live : ModelsDev;

    // Port of resolve.rs: PricingMap::select_models_dev
    private PricingRows? SelectModelsDev(Func<PricingMap?> live)
    {
        if (EnableModelsDevFallback)
        {
            LiveModelsDev.GetOrInit(() => live()?.Rows);
        }
        return AvailableModelsDev();
    }

    // Port of resolve.rs: PricingMap::authoritative
    private RowMatch? Authoritative(Name model, Lookup lookup, bool hosted, bool fold, RowSelection selection, Func<PricingRows?> modelsDev)
    {
        RowMatch? Project(RowMatch found) =>
            lookup.Includes(found.Row) && selection.Includes(found.Row, lookup) ? found : null;
        if (Overrides.IsEmpty)
        {
            return Rows.Authoritative(model, hosted, fold, Project);
        }
        RowMatch? overridden = Overrides.IdentityId(model) is { } id && ResolveOverride(id, modelsDev, false) is { } resolved
            ? Project(resolved) : null;
        if (overridden != null)
        {
            return overridden;
        }
        return Rows.Authoritative(model, hosted, fold, found =>
        {
            if (Overrides.Shadow(found) is { } shadow)
            {
                RowMatch? shadowed = ResolveOverride(shadow, modelsDev, false);
                if (shadowed == null)
                {
                    return null;
                }
                found = shadowed.Value;
            }
            return Project(found);
        });
    }

    // Port of resolve.rs: PricingMap::resolve_row_with
    internal (string Model, RowMatch Found, CachedHit Hit)? ResolveRowWith(
        string? reported,
        IReadOnlyList<(string Model, MatchKind Kind)> candidates,
        Lookup lookup,
        Func<PricingMap?> live)
    {
        // The Rust wraps `live` in a Cell so that it is taken at most once per request.
        Func<PricingMap?>? pending = live;
        Func<PricingMap?> once = () =>
        {
            Func<PricingMap?>? load = pending;
            pending = null;
            return load?.Invoke();
        };

        RequestHit? Search()
        {
            RequestHit? hit = SearchRequest(reported, candidates, lookup, once);
            if (hit is not { } value)
            {
                return null;
            }
            if (lookup == Lookup.Pricing && IsFreeVendorRow(value.Row) && NamesForeignHost(reported, candidates))
            {
                RequestHit? paid = SearchRequest(reported, candidates, Lookup.Paid, once);
                return paid is { } p ? p with { Row = p.Row.AsEstimate() } : null;
            }
            return value;
        }

        RequestHit? requestHit;
        if (lookup == Lookup.Pricing || lookup == Lookup.DirectPricing)
        {
            string key = RequestKey(reported, candidates, lookup == Lookup.DirectPricing);
            if (_requests.TryGetValue(key, out var cached))
            {
                requestHit = cached.Hit ? cached.Value : null;
            }
            else
            {
                requestHit = Search();
                _requests[key] = (requestHit.HasValue, requestHit ?? default);
            }
        }
        else
        {
            requestHit = Search();
        }
        if (requestHit is not { } resolved)
        {
            return null;
        }
        string model;
        if (resolved.Candidate is { } index)
        {
            if (index >= candidates.Count)
            {
                return null;
            }
            model = candidates[index].Model;
        }
        else
        {
            if (reported == null)
            {
                return null;
            }
            model = reported;
        }
        RowMatch? row = CachedRow(resolved.Row);
        return row is { } match ? (model, match, resolved.Row) : null;
    }

    private static string RequestKey(string? reported, IReadOnlyList<(string Model, MatchKind Kind)> candidates, bool direct)
    {
        var builder = new System.Text.StringBuilder();
        builder.Append(direct ? 'D' : 'P').Append('\u0001').Append(reported == null ? '\u0002' : '\u0003').Append(reported);
        foreach ((string model, MatchKind kind) in candidates)
        {
            builder.Append('\u0001').Append((int)kind).Append(':').Append(model);
        }
        return builder.ToString();
    }

    // Port of resolve.rs: PricingMap::is_free_vendor_row
    private bool IsFreeVendorRow(CachedHit hit) =>
        !hit.Overridden && !hit.IsModelsDev
        && Rows.At(hit.Id) is { } found && found.Row.Scope == Scope.Direct && found.Row.IsFree();

    // Port of resolve.rs: PricingMap::cached_row
    private RowMatch? CachedRow(CachedHit hit)
    {
        if (hit.Overridden)
        {
            return Overrides.Resolved(hit.Id);
        }
        if (hit.IsModelsDev)
        {
            return AvailableModelsDev()?.At(hit.Id);
        }
        return Rows.At(hit.Id);
    }

    // Port of resolve.rs: PricingMap::search_request
    private RequestHit? SearchRequest(
        string? reported,
        IReadOnlyList<(string Model, MatchKind Kind)> candidates,
        Lookup lookup,
        Func<PricingMap?> live)
    {
        if (lookup == Lookup.Pricing
            && reported is { } dotted && dotted.Contains('.') && !dotted.Contains('/')
            && candidates.Any(candidate =>
            {
                if (candidate.Kind != MatchKind.Exact && candidate.Kind != MatchKind.StrictExact)
                {
                    return false;
                }
                int slash = candidate.Model.IndexOf('/');
                if (slash < 0)
                {
                    return false;
                }
                string provider = candidate.Model.Substring(0, slash);
                string id = candidate.Model.Substring(slash + 1);
                return id == dotted && (DirectBillingVendor(provider) != null || !RowFunctions.IsHostSegment(provider));
            }))
        {
            lookup = Lookup.DirectPricing;
        }
        Func<PricingRows?> modelsDev = () => SelectModelsDev(live);
        CachedHit? Matching(string name, Pass pass) => SearchPass(name, lookup, pass, modelsDev);

        if (!Overrides.IsEmpty)
        {
            RequestHit? foldedHit = null;
            var labels = new List<(int? Candidate, string Model)>();
            if (reported != null)
            {
                labels.Add((null, reported));
            }
            for (int index = 0; index < candidates.Count; index++)
            {
                if (candidates[index].Kind != MatchKind.Fallback)
                {
                    labels.Add((index, candidates[index].Model));
                }
            }
            foreach ((int? candidate, string model) in labels)
            {
                if (Matching(model, Pass.Label) is { } row)
                {
                    var hit = new RequestHit(candidate, row);
                    if (!row.CaseFallback)
                    {
                        return hit;
                    }
                    foldedHit ??= hit;
                }
            }
            if (foldedHit != null)
            {
                return foldedHit;
            }
        }
        if (reported != null && ConfiguredAlias(reported) is { } alias && IdentityHit(alias, lookup, false, modelsDev) is { } aliased)
        {
            return new RequestHit(null, aliased.ThroughAlias(true));
        }
        bool hasFallback = candidates.Any(candidate => candidate.Kind == MatchKind.Fallback);
        foreach (bool fallback in new[] { false, true })
        {
            if (fallback && !hasFallback)
            {
                break;
            }
            RequestHit? ForPass(Pass pass)
            {
                if (!pass.Searches(lookup))
                {
                    return null;
                }
                for (int index = 0; index < candidates.Count; index++)
                {
                    (string model, MatchKind kind) = candidates[index];
                    if ((kind == MatchKind.Fallback) == fallback && pass.Allows(model, kind, reported)
                        && Matching(model, pass) is { } row)
                    {
                        return new RequestHit(index, row);
                    }
                }
                return null;
            }
            RequestHit? Host(bool qualified, bool fold) =>
                SearchHostCandidates(reported, candidates, lookup, fallback, modelsDev, qualified, fold);

            RequestHit? hit = Host(true, false) ?? Host(true, true) ?? Host(false, false);
            if (hit == null)
            {
                foreach (Pass pass in PassExtensions.Identity)
                {
                    hit = ForPass(pass);
                    if (hit != null)
                    {
                        break;
                    }
                }
            }
            hit ??= SearchCaseFallback(reported, candidates, lookup, fallback, modelsDev) ?? ForPass(Pass.S56);
            if (hit != null)
            {
                return hit;
            }
        }
        return null;
    }

    // Port of resolve.rs: PricingMap::search_host_candidates
    private RequestHit? SearchHostCandidates(
        string? reported,
        IReadOnlyList<(string Model, MatchKind Kind)> candidates,
        Lookup lookup,
        bool fallback,
        Func<PricingRows?> modelsDev,
        bool qualified,
        bool fold)
    {
        for (int index = 0; index < candidates.Count; index++)
        {
            (string model, MatchKind kind) = candidates[index];
            if ((kind == MatchKind.Fallback) != fallback
                || model.Contains('/') != qualified
                || !Pass.Host.Allows(model, kind, reported))
            {
                continue;
            }
            CachedHit? row = SearchHost(model, lookup, fold, modelsDev);
            if (row is not { } hit)
            {
                continue;
            }
            return new RequestHit(index, fold ? hit.ThroughCaseFallback() : hit);
        }
        return null;
    }

    // Port of resolve.rs: PricingMap::search_case_fallback
    private RequestHit? SearchCaseFallback(
        string? reported,
        IReadOnlyList<(string Model, MatchKind Kind)> candidates,
        Lookup lookup,
        bool fallback,
        Func<PricingRows?> modelsDev)
    {
        if (!fallback && reported != null && ConfiguredAlias(reported) is { } alias
            && IdentityHit(alias, lookup, true, modelsDev) is { } row)
        {
            return new RequestHit(null, row.ThroughAlias(true).ThroughCaseFallback());
        }
        if (SearchHostCandidates(reported, candidates, lookup, fallback, modelsDev, false, true) is { } hostHit)
        {
            return hostHit;
        }
        foreach (Pass pass in PassExtensions.Identity)
        {
            if (!pass.Searches(lookup))
            {
                continue;
            }
            for (int index = 0; index < candidates.Count; index++)
            {
                (string model, MatchKind kind) = candidates[index];
                if ((kind == MatchKind.Fallback) == fallback && pass.Allows(model, kind, reported)
                    && SearchIdentity(model, lookup, pass, true, modelsDev) is { } found)
                {
                    return new RequestHit(index, found.ThroughCaseFallback());
                }
            }
        }
        return null;
    }

    // Port of resolve.rs: PricingMap::models_dev_names (lazy, as the Rust iterator is)
    private IEnumerable<Name> ModelsDevNames(Name name, Lookup lookup, bool fold, Func<PricingRows?> modelsDev)
    {
        yield return name;
        foreach (Name suffix in name.Suffixes())
        {
            // NOTE(2026-11-20, #2238): an authoritative row for an id behind the path outranks the models.dev row for it.
            if (Authoritative(suffix, lookup, false, fold, RowSelection.Any, modelsDev) != null)
            {
                yield break;
            }
            yield return suffix;
        }
    }

    // Port of cache.rs: Candidate::own_names
    private static T? OwnNames<T>(string text, Func<Name, T?> select) where T : struct
    {
        T? first = select(Name.From(text));
        if (first.HasValue)
        {
            return first;
        }
        foreach (string spelling in PricingKeys.AlternateSpellings(text))
        {
            T? found = select(Name.From(spelling));
            if (found.HasValue)
            {
                return found;
            }
        }
        return null;
    }

    // Port of cache.rs: Candidate::names_marked
    private static (T Value, bool Aliased)? NamesMarked<T>(string text, Func<Name, T?> select) where T : struct
    {
        if (OwnNames(text, select) is { } own)
        {
            return (own, false);
        }
        string alias = ModelAliases.ResolveModelName(text);
        if (string.Equals(alias, text, StringComparison.Ordinal))
        {
            return null;
        }
        T? configured = select(Name.From(alias));
        if (configured.HasValue)
        {
            return (configured.Value, true);
        }
        foreach (string spelling in PricingKeys.AlternateSpellings(alias))
        {
            T? found = select(Name.From(spelling));
            if (found.HasValue)
            {
                return (found.Value, true);
            }
        }
        return null;
    }

    // Port of resolve.rs: PricingMap::identity_hit
    private CachedHit? IdentityHit(string model, Lookup lookup, bool fold, Func<PricingRows?> modelsDev)
    {
        RowMatch? found = OwnNames(model, name => Authoritative(name, lookup, true, fold, RowSelection.Any, modelsDev));
        if (found is { } match)
        {
            return CachedHit.New(match, HitKind.AuthoritativeIdentity);
        }
        PricingRows? rows = modelsDev();
        if (rows == null)
        {
            return null;
        }
        RowMatch? secondary = OwnNames(model, name => rows.Exact(name, lookup, fold));
        return secondary is { } hit ? CachedHit.New(hit, HitKind.ModelsDevIdentity) : null;
    }

    // Port of resolve.rs: PricingMap::search_identity
    private CachedHit? SearchIdentity(string model, Lookup lookup, Pass pass, bool fold, Func<PricingRows?> modelsDev)
    {
        switch (pass)
        {
            case Pass.S2:
            {
                var found = NamesMarked(model, name => Authoritative(name, lookup, true, fold, RowSelection.Any, modelsDev));
                return found is { } value
                    ? CachedHit.New(value.Value, HitKind.AuthoritativeIdentity).ThroughAlias(value.Aliased)
                    : null;
            }
            case Pass.S34:
            case Pass.S3f:
            {
                bool free = pass == Pass.S3f;
                if (free && lookup == Lookup.Context)
                {
                    return null;
                }
                RowSelection selection = free ? RowSelection.FreeDirectSuffix : RowSelection.PaidSuffix;
                var found = NamesMarked(model, name =>
                {
                    foreach (Name suffix in name.Suffixes())
                    {
                        if (Authoritative(suffix, lookup, false, fold, selection, modelsDev) is { } match)
                        {
                            return match;
                        }
                    }
                    return (RowMatch?)null;
                });
                if (found is { } value)
                {
                    return CachedHit.New(value.Value, HitKind.AuthoritativeSuffix).ThroughAlias(value.Aliased);
                }
                if (free)
                {
                    return null;
                }
                PricingRows? rows = modelsDev();
                if (rows == null)
                {
                    return null;
                }
                var secondary = NamesMarked(model, name =>
                {
                    foreach (Name candidate in ModelsDevNames(name, lookup, fold, modelsDev))
                    {
                        if (rows.Exact(candidate, lookup, fold) is { } match)
                        {
                            return match;
                        }
                    }
                    return (RowMatch?)null;
                });
                return secondary is { } hit
                    ? CachedHit.New(hit.Value, HitKind.ModelsDevIdentity).ThroughAlias(hit.Aliased)
                    : null;
            }
            default:
                throw new InvalidOperationException("unreachable pass");
        }
    }

    // Port of resolve.rs: PricingMap::search_pass
    private CachedHit? SearchPass(string model, Lookup lookup, Pass pass, Func<PricingRows?> modelsDev)
    {
        switch (pass)
        {
            case Pass.Label:
            {
                if (Overrides.LabelId(model) is not { } label || ResolveOverride(label.Id, modelsDev, false) is not { } found)
                {
                    return null;
                }
                if (!lookup.Includes(found.Row))
                {
                    return null;
                }
                CachedHit hit = CachedHit.New(found, HitKind.ReportedOverride);
                return label.Folded ? hit.ThroughCaseFallback() : hit;
            }
            case Pass.S2:
            case Pass.S34:
            case Pass.S3f:
                return SearchIdentity(model, lookup, pass, false, modelsDev);
            case Pass.S56:
            {
                PricingRows? secondary = modelsDev();
                if (secondary != null)
                {
                    // Candidate::names: own names, then the configured alias and its spellings
                    var claimed = NamesMarked(model, name =>
                        ModelsDevNames(name, lookup, false, modelsDev).Any(candidate =>
                            secondary.ContainsExactOnlyIdentity(candidate.Raw, candidate.Identity))
                            ? (bool?)true : null);
                    if (claimed.HasValue)
                    {
                        return null;
                    }
                }
                var found = NamesMarked(model, name => SearchFuzzy(name, lookup, secondary, modelsDev));
                return found is { } hit ? hit.Value.ThroughAlias(hit.Aliased) : null;
            }
            default:
                throw new InvalidOperationException("unreachable pass");
        }
    }

    // NOTE(2026-11-21, #2229): When an agent names the host that served a request, the host's own listing bills it
    // ahead of the vendor's list price found through another candidate.
    // Port of resolve.rs: PricingMap::search_host
    private CachedHit? SearchHost(string model, Lookup lookup, bool fold, Func<PricingRows?> modelsDev)
    {
        Name name = Name.From(model);
        RowMatch? listed;
        int slash = model.IndexOf('/');
        if (slash >= 0)
        {
            string segment = model.Substring(0, slash);
            if (!RowFunctions.IsHostSegment(segment))
            {
                return null;
            }
            if (RowFunctions.HostListing(segment) is { } host)
            {
                Name? first = name.Suffixes().Cast<Name?>().FirstOrDefault();
                if (first is not { } id)
                {
                    return null;
                }
                listed = HostListingRow(id, host.Index, host.Listing, lookup, fold, modelsDev);
            }
            else
            {
                listed = Authoritative(name, lookup, false, fold, RowSelection.Hosted, modelsDev);
            }
        }
        else
        {
            if (RowFunctions.HostOfModelId(model) is not { } host)
            {
                return null;
            }
            listed = HostListingRow(name, host.Index, host.Listing, lookup, fold, modelsDev);
        }
        return listed is { } found ? CachedHit.New(found, HitKind.AuthoritativeIdentity) : null;
    }

    // NOTE(2026-11-21, #2229): A host's default-region listing is its bare row, then its prefixed rows.
    // Port of resolve.rs: PricingMap::host_listing_row
    private RowMatch? HostListingRow(Name id, byte host, HostListing listing, Lookup lookup, bool fold, Func<PricingRows?> modelsDev)
    {
        RowMatch? hostRow = Rows.HostRow(id, host, lookup, fold) is { } direct
            ? (Overrides.Shadow(direct) is { } shadow ? ResolveOverride(shadow, modelsDev, false) : direct)
            : null;
        if (hostRow != null)
        {
            return hostRow;
        }
        foreach (string prefix in listing.Prefixes)
        {
            if (Authoritative(Name.From(prefix + "/" + id.Raw), lookup, false, fold, RowSelection.Hosted, modelsDev) is { } found)
            {
                return found;
            }
        }
        Name? defaultRegion = id.Suffixes().Cast<Name?>().FirstOrDefault();
        return defaultRegion is { } region ? HostListingRow(region, host, listing, lookup, fold, modelsDev) : null;
    }

    // Port of resolve.rs: PricingMap::search_fuzzy
    private CachedHit? SearchFuzzy(Name name, Lookup lookup, PricingRows? secondary, Func<PricingRows?> modelsDev)
    {
        string normalized = name.Identity;
        bool Matches(string key) => PricingKeys.PricingKeyMatches(key, name.Raw, normalized);
        var primaryPool = new List<(string Key, RowMatch Found)>();
        if (Overrides.IsEmpty)
        {
            foreach ((int id, string key) in Rows.Keys())
            {
                if (Matches(key) && Rows.At(id) is { } found)
                {
                    primaryPool.Add((key, found));
                }
            }
        }
        else
        {
            HashSet<int> shadowed = OverrideShadows();
            foreach ((int id, string key) in Rows.Keys())
            {
                if (!Matches(key) || Rows.At(id) is not { } raw)
                {
                    continue;
                }
                RowMatch found = raw;
                if (Overrides.ShadowIdentity(PricingKeys.NormalizedPricingKey(key), () => raw.Row.VendorIdOrNull()?.Length) is { } shadow)
                {
                    if (ResolveOverride(shadow, modelsDev, true) is not { } resolvedShadow)
                    {
                        continue;
                    }
                    found = resolvedShadow;
                }
                primaryPool.Add((key, found));
            }
            for (int id = 0; id < Overrides.Rows.Count; id++)
            {
                string key = Overrides.Rows[id].Key;
                if (shadowed.Contains(id) || !Matches(key))
                {
                    continue;
                }
                if (ResolveOverride(id, modelsDev, true) is { } resolvedOverride)
                {
                    primaryPool.Add((key, resolvedOverride));
                }
            }
        }
        if (Fuzzy(primaryPool, name.Raw, normalized, lookup) is { } primary)
        {
            return CachedHit.New(primary, HitKind.AuthoritativeFuzzy);
        }
        if (secondary == null || !secondary.MayMatchFuzzy(name.Raw))
        {
            return null;
        }
        var secondaryPool = new List<(string Key, RowMatch Found)>();
        foreach ((int id, string key) in secondary.Keys())
        {
            if (Matches(key) && secondary.At(id) is { } found)
            {
                secondaryPool.Add((key, found));
            }
        }
        return Fuzzy(secondaryPool, name.Raw, normalized, lookup) is { } hit
            ? CachedHit.New(hit, HitKind.ModelsDevFuzzy)
            : null;
    }

    // Port of resolve.rs: PricingMap::fuzzy
    // NOTE: key lengths are UTF-16 chars here; the Rust compares UTF-8 byte lengths (same for ASCII keys).
    private static RowMatch? Fuzzy(IEnumerable<(string Key, RowMatch Found)> rows, string name, string normalized, Lookup lookup)
    {
        string segment = PricingKeys.LastSegment(normalized);
        (int Length, string Key, RowMatch Found)? best = null;
        (int Length, string Key, RowMatch Found)? bestNotLonger = null;
        bool equalSegmentSeen = false;

        // rank = (key.len(), Reverse(key)); a larger rank wins
        static bool Greater((int Length, string Key) left, (int Length, string Key) right) =>
            left.Length != right.Length ? left.Length > right.Length : string.CompareOrdinal(left.Key, right.Key) < 0;

        foreach ((string key, RowMatch found) in rows)
        {
            bool pooled = lookup.Includes(found.Row)
                && (!found.Row.IsFree() || (lookup == Lookup.Context && found.Row.Scope == Scope.Direct))
                && (!found.Row.ExactOnly || PricingKeys.NamesPricingKey(key, name, normalized));
            if (!pooled)
            {
                continue;
            }
            string rowSegment = PricingKeys.LastSegment(key);
            if (best is not { } currentBest || Greater((key.Length, key), (currentBest.Length, currentBest.Key)))
            {
                best = (key.Length, key, found);
            }
            if (rowSegment.Length <= segment.Length)
            {
                if (bestNotLonger is not { } currentNotLonger || Greater((key.Length, key), (currentNotLonger.Length, currentNotLonger.Key)))
                {
                    bestNotLonger = (key.Length, key, found);
                }
                equalSegmentSeen |= string.Equals(PricingKeys.NormalizedPricingKey(rowSegment), segment, StringComparison.Ordinal);
            }
        }
        var winner = equalSegmentSeen ? bestNotLonger : best;
        return winner?.Found;
    }

    // Port of resolve.rs: configured_alias
    internal static string? ConfiguredAlias(string label)
    {
        foreach (string model in new[] { label, PricingKeys.UnlabeledModel(label) })
        {
            string alias = ModelAliases.ResolveModelName(model);
            if (!string.Equals(alias, model, StringComparison.Ordinal))
            {
                return alias;
            }
        }
        return null;
    }

    // NOTE(2026-11-21, #2228): a vendor's free listing reached through a paid host bills an estimate from the closest paid listing.
    // Port of resolve.rs: names_foreign_host
    private static bool NamesForeignHost(string? reported, IReadOnlyList<(string Model, MatchKind Kind)> candidates)
    {
        var names = new List<string>();
        foreach ((string name, MatchKind kind) in candidates)
        {
            if (name == reported || kind == MatchKind.Exact || kind == MatchKind.StrictExact)
            {
                names.Add(name);
            }
        }
        if (reported != null)
        {
            names.Add(reported);
        }
        foreach (string name in names)
        {
            string unlabeled = PricingKeys.UnlabeledModel(name);
            int slash = unlabeled.IndexOf('/');
            if (slash >= 0 && IsPaidHost(unlabeled.Substring(0, slash)))
            {
                return true;
            }
        }
        return false;
    }

    // Port of resolve.rs: is_paid_host
    private static bool IsPaidHost(string segment) =>
        !IsVendorSegment(segment)
        && (RowFunctions.HostListing(segment) != null
            || (EmbeddedSources.LiteLlmSources() is { } sources
                && sources.PaidHostProviders.Any(provider => RowFunctions.SameHostSpelling(provider, segment))));

    // Port of resolve.rs: PricingMap::context_limit
    public ulong? ContextLimit(string model) => ResolveContextLimit(model, MatchKind.Fuzzy, ModelsDevPricing.Live);

    // Port of resolve.rs: PricingMap::resolve_context_limit
    internal ulong? ResolveContextLimit(string model, MatchKind kind, Func<PricingMap?> live)
    {
        (string, MatchKind)[] candidates = [(model, kind)];
        Func<PricingMap?>? pending = live;
        Func<PricingMap?> once = () =>
        {
            Func<PricingMap?>? load = pending;
            pending = null;
            return load?.Invoke();
        };
        ulong? Limit(Lookup lookup) =>
            ResolveRowWith(model, candidates, lookup, once) is { } found ? found.Found.Row.ContextLimit : null;
        return Limit(Lookup.Pricing) ?? Limit(Lookup.Context);
    }
}
