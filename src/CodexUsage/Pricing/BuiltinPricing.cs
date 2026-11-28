namespace CodexUsage.Pricing;

// Port of pricing.rs: Supplement
internal readonly record struct Supplement(string Provider, string Model, Pricing Pricing, ulong? ContextLimit);

// Port of builtin_pricing.rs
internal static class BuiltinPricingTable
{
    // Port of builtin_pricing.rs: default_write_rates
    private static Pricing DefaultWriteRates(double input, double output, double cacheRead, CacheDefaults cacheDefaults) =>
        Pricing.Empty with { Input = input, Output = output, CacheRead = cacheRead, CacheDefaults = cacheDefaults };

    // NOTE(2026-11-20): Alibaba bills a whole qwen-plus request above 256K input tokens at $1.2 input and $12 thinking output per 1M.
    private static readonly Pricing QwenPlusThinking = Pricing.Rates(0.4e-6, 4e-6, 0.5e-6, 0.08e-6) with
    {
        LongContext = new LongContext
        {
            Threshold = 256_000,
            Mode = LongContextMode.WholeRequest,
            Rates = new LongContextRates
            {
                Input = 1.2e-6,
                Output = 12e-6,
                CacheCreate = 1.5e-6,
                CacheRead = 0.24e-6,
                CacheCreate1h = null,
            },
        },
    };

    private static readonly LongContext Grok47FastTier = new()
    {
        Threshold = PricingData.XaiLongContextThreshold,
        Mode = LongContextMode.WholeRequest,
        Rates = new LongContextRates
        {
            Input = 6e-6,
            Output = 18e-6,
            CacheCreate = 6e-6,
            CacheRead = 1.5e-6,
            CacheCreate1h = null,
        },
    };

    // Port of builtin_pricing.rs: BUILTIN_PRICING
    internal static readonly Supplement[] BuiltinPricing =
    [
        new Supplement("anthropic", "claude-opus-4-5", Pricing.Rates(5e-6, 25e-6, 6.25e-6, 0.5e-6), 200000),
        new Supplement("anthropic", "claude-opus-4-6", Pricing.Rates(5e-6, 25e-6, 6.25e-6, 0.5e-6), 1000000),
        new Supplement("anthropic", "claude-opus-4-7", Pricing.Rates(5e-6, 25e-6, 6.25e-6, 0.5e-6), 1000000),
        new Supplement("anthropic", "claude-opus-4-8", Pricing.Rates(5e-6, 25e-6, 6.25e-6, 0.5e-6), 1000000),
        new Supplement("anthropic", "claude-haiku-4-5", Pricing.Rates(1e-6, 5e-6, 1.25e-6, 0.1e-6), 200000),
        new Supplement("anthropic", "claude-opus-4", Pricing.Rates(15e-6, 75e-6, 18.75e-6, 1.5e-6), 200000),
        new Supplement("anthropic", "claude-sonnet-4-6", Pricing.Rates(3e-6, 15e-6, 3.75e-6, 0.3e-6), 1000000),
        new Supplement("anthropic", "claude-sonnet-4", Pricing.Rates(3e-6, 15e-6, 3.75e-6, 0.3e-6), 200000),
        new Supplement("anthropic", "claude-3-5-haiku", Pricing.Rates(0.8e-6, 4e-6, 1e-6, 0.08e-6), 200000),
        new Supplement("anthropic", "claude-3-5-haiku-20241022", Pricing.Rates(0.8e-6, 4e-6, 1e-6, 0.08e-6), 200000),
        new Supplement("anthropic", "claude-3-opus", Pricing.Rates(15e-6, 75e-6, 18.75e-6, 1.5e-6), 200000),
        new Supplement("anthropic", "claude-3-sonnet", Pricing.Rates(3e-6, 15e-6, 3.75e-6, 0.3e-6), 200000),
        new Supplement("anthropic", "claude-3-haiku", Pricing.Rates(0.25e-6, 1.25e-6, 0.3e-6, 0.03e-6), 200000),
        new Supplement("openai", "gpt-5", DefaultWriteRates(1.25e-6, 10e-6, 0.125e-6, PricingData.WritesAtInputRate), null),
        new Supplement("openai", "gpt-5.1", DefaultWriteRates(1.25e-6, 10e-6, 0.125e-6, PricingData.WritesAtInputRate), null),
        new Supplement("openai", "gpt-5.5", DefaultWriteRates(5e-6, 30e-6, 0.5e-6, PricingData.WritesAtInputRate), 1050000),
        new Supplement("xai", "grok-4.3", Pricing.Rates(1.25e-6, 2.5e-6, 1.25e-6, 0.125e-6) with { CacheRead = null }, 1000000),
        // NOTE(2026-11-25, #2545): xAI lists Grok 4.7 Fast, sold only in Cursor and Grok Build and absent from
        new Supplement("xai", "grok-4.7-fast", Pricing.Rates(4e-6, 12e-6, 4e-6, 1e-6) with { LongContext = Grok47FastTier }, 500000),
        new Supplement("moonshot", "moonshot/kimi-k2.5", DefaultWriteRates(0.6e-6, 3e-6, 0.1e-6, PricingData.WritesSurcharged), 262144),
        new Supplement("moonshot", "moonshot/kimi-k2.6", DefaultWriteRates(0.95e-6, 4e-6, 0.16e-6, PricingData.WritesSurcharged), 262144),
        new Supplement("openai", "gpt-5.3-codex", DefaultWriteRates(1.75e-6, 14e-6, 0.175e-6, PricingData.WritesAtInputRate), null),
        new Supplement("openai", "gpt-5.4", DefaultWriteRates(2.5e-6, 15e-6, 0.25e-6, PricingData.WritesAtInputRate), 1050000),
        new Supplement("openai", "gpt-5.4-mini", DefaultWriteRates(0.75e-6, 4.5e-6, 0.075e-6, PricingData.WritesAtInputRate), null),
        new Supplement("openai", "gpt-5.4-nano", DefaultWriteRates(0.2e-6, 1.25e-6, 0.02e-6, PricingData.WritesAtInputRate), null),
        new Supplement("openai", "gpt-5.6-sol", Pricing.Rates(5e-6, 30e-6, 6.25e-6, 0.5e-6), 1050000),
        new Supplement("openai", "gpt-5.6-terra", Pricing.Rates(2.5e-6, 15e-6, 3.125e-6, 0.25e-6), 1050000),
        new Supplement("openai", "gpt-5.6-luna", Pricing.Rates(1e-6, 6e-6, 1.25e-6, 0.1e-6), 1050000),
        // NOTE(2026-08-15, #1541): Z.AI lists separate GLM cache-read rates and free cache storage at https://
        new Supplement("zai", "glm-4.5", Pricing.Rates(0.6e-6, 2.2e-6, 0.0, 0.11e-6), null),
        new Supplement("zai", "zai/glm-4.5", Pricing.Rates(0.6e-6, 2.2e-6, 0.0, 0.11e-6), null),
        new Supplement("zai", "glm-4.6", Pricing.Rates(0.6e-6, 2.2e-6, 0.0, 0.11e-6), null),
        new Supplement("zai", "glm-4.7", Pricing.Rates(0.6e-6, 2.2e-6, 0.0, 0.11e-6), null),
        new Supplement("zai", "zai/glm-4.5-x", Pricing.Rates(2.2e-6, 8.9e-6, 0.0, 0.45e-6), null),
        new Supplement("zai", "zai/glm-4.5-air", Pricing.Rates(0.2e-6, 1.1e-6, 0.0, 0.03e-6), null),
        new Supplement("zai", "zai/glm-4.5-airx", Pricing.Rates(1.1e-6, 4.5e-6, 0.0, 0.22e-6), null),
        new Supplement("zai", "zai/glm-4.5v", Pricing.Rates(0.6e-6, 1.8e-6, 0.0, 0.11e-6), null),
        new Supplement("zai", "zai/glm-4-32b-0414-128k", Pricing.Rates(0.1e-6, 0.1e-6, 0.0, 0.0), null),
        new Supplement("zai", "zai/glm-4.5-flash", Pricing.Rates(0.0, 0.0, 0.0, 0.0), null),
        new Supplement("zai", "glm-5", Pricing.Rates(1e-6, 3.2e-6, 0.0, 0.2e-6), null),
        new Supplement("zai", "glm-5-turbo", Pricing.Rates(1.2e-6, 4e-6, 0.0, 0.24e-6), null),
        new Supplement("zai", "glm-5.1", Pricing.Rates(1.4e-6, 4.4e-6, 0.0, 0.26e-6), null),
        // NOTE(2026-11-20): Alibaba lists a separate thinking-mode output price for qwen-plus at https://www.a
        // NOTE(2026-11-20): Alibaba bills an explicit-cache write at 125% of input and an implicit-cache hit, 
        new Supplement("dashscope", "qwen-plus-thinking", QwenPlusThinking, null),
        // NOTE(2026-11-20): Alibaba lists qwen-plus-latest and qwen-plus-2025-12-01 at https://www.alibabaclou
        new Supplement("dashscope", "qwen-plus-latest-thinking", QwenPlusThinking, null),
        new Supplement("dashscope", "qwen-plus-2025-12-01-thinking", QwenPlusThinking, null),
        new Supplement("dashscope", "qwen-plus-2025-09-11-thinking", QwenPlusThinking, null),
        new Supplement("dashscope", "qwen-plus-2025-07-28-thinking", QwenPlusThinking, null),
        new Supplement("dashscope", "qwen-plus-2025-07-14-thinking", QwenPlusThinking with { LongContext = null }, null),
        new Supplement("dashscope", "qwen-plus-2025-04-28-thinking", QwenPlusThinking with { LongContext = null }, null),
        new Supplement("dashscope", "qwen-turbo-thinking", Pricing.Rates(0.05e-6, 0.5e-6, 0.0625e-6, 0.005e-6), null),
        new Supplement("dashscope", "qwen3-30b-a3b-thinking", Pricing.Rates(0.2e-6, 2.4e-6, 0.25e-6, 0.02e-6), null),
        new Supplement("dashscope", "qwen3-14b-thinking", Pricing.Rates(0.35e-6, 4.2e-6, 0.4375e-6, 0.035e-6), null),
        new Supplement("dashscope", "qwen3-8b-thinking", Pricing.Rates(0.18e-6, 2.1e-6, 0.225e-6, 0.018e-6), null),
    ];

    // Port of builtin_pricing.rs: CURATED_LIST_PRICES
    internal static readonly Supplement[] CuratedListPrices =
    [
        // NOTE(2026-11-21, #2231): Moonshot listed kimi-k2-thinking at $0.60 input (cache miss), $0.15 cache h
        new Supplement("moonshot", "moonshot/kimi-k2-thinking", Pricing.Rates(0.6e-6, 2.5e-6, 0.6e-6, 0.15e-6), 262144),
        new Supplement("moonshot", "moonshot/kimi-k2-turbo-preview", Pricing.Rates(1.15e-6, 8e-6, 1.15e-6, 0.15e-6), 262144),
        // NOTE(2026-11-21, #2231): DeepSeek listed DeepSeek-V3.2 at $0.28 input (cache miss), $0.028 cache hit
        new Supplement("deepseek", "deepseek/deepseek-v3.2", DefaultWriteRates(0.28e-6, 0.42e-6, 0.028e-6, PricingData.WritesAtInputRate), null),
        // NOTE(2026-11-21, #2231): Google listed gemini-2.0-flash at $0.10 text, image and video input, $0.40 
        new Supplement("gemini", "gemini-2.0-flash", DefaultWriteRates(0.1e-6, 0.4e-6, 0.025e-6, PricingData.WritesAtInputRate), null),
        // NOTE(2026-11-25): Alibaba Cloud Model Studio listed qwen3-coder-plus at $1 input and $5 output per 1
        new Supplement("dashscope", "qwen3-coder-plus", Pricing.Rates(1e-6, 5e-6, 1e-6, 0.2e-6), null),
    ];
}
