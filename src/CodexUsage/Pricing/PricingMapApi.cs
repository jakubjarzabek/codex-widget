namespace CodexUsage.Pricing;

// Public consumer API of the pricing engine.
internal sealed partial class PricingMap
{
    // Port of pricing.rs: PricingMap::load_embedded (offline; ccusage --offline)
    // The body lives in PricingMap.cs (LoadEmbeddedCore).
    public static PricingMap LoadEmbedded() => LoadEmbeddedCore();

    // Port of pricing.rs: PricingMap::load_with_overrides (offline = false: LiteLLM refresh + models.dev fallback).
    // The body lives in OnlinePricing.cs.
    public static PricingMap Load(CodexUsage.PricingMode mode) => LoadCore(mode);

    // Port of resolve.rs: PricingMap::pricing_identity
    public PricedIdentity PricingIdentity(string logged)
    {
        (PricingHandle Handle, CachedHit Hit)? Resolve(string model)
        {
            var resolved = ResolveRowWith(model, [(model, MatchKind.Fuzzy)], Lookup.Pricing, ModelsDevPricing.Live);
            return resolved is { } found ? (PricingHandle.New(found.Found.Row, found.Hit), found.Hit) : null;
        }

        (PricingHandle Handle, CachedHit Hit)? resolved = Resolve(logged);
        string name = logged;
        if (resolved is { } value && value.Hit.Aliased && ConfiguredAlias(logged) is { } alias
            && Resolve(alias) is { } own && own.Hit.SameRow(value.Hit))
        {
            name = alias;
        }
        return new PricedIdentity(name, resolved?.Handle);
    }

    // Port of resolve.rs: PricingMap::find_handle
    public PricingHandle? FindHandle(string model)
    {
        var resolved = ResolveRowWith(model, [(model, MatchKind.Fuzzy)], Lookup.Pricing, ModelsDevPricing.Live);
        return resolved is { } found ? PricingHandle.New(found.Found.Row, found.Hit) : null;
    }
}

// Port of resolve.rs: PricedIdentity
internal readonly record struct PricedIdentity(string Name, PricingHandle? Handle);
