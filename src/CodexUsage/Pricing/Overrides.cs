namespace CodexUsage.Pricing;

// Port of overrides.rs: Overrides. User pricing overrides from the ccusage config are out of scope, so the
// set is always empty; the resolver (Phase 3) only ever sees `IsEmpty == true`.
internal sealed class Overrides
{
    // Port of overrides.rs: Overrides::is_empty
    public bool IsEmpty => true;
}
