using System.Runtime.CompilerServices;
using CodexUsage.Pricing;

namespace CodexUsage.Tests.Pricing;

// The tests never touch the network: the default fetcher is replaced for the whole test assembly
// (the Rust tests run without an installed fetcher, which fails the same way).
internal static class NoNetwork
{
    [ModuleInitializer]
    internal static void Install()
    {
        PricingFetch.SetJsonFetcher((url, load) => throw new IOException("no HTTP client installed for pricing refresh"));
    }
}
