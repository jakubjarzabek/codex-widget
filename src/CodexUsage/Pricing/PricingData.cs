namespace CodexUsage.Pricing;

// Port of data.rs: HostListing
internal sealed class HostListing
{
    public string[] Spellings { get; init; } = [];
    public string[] Prefixes { get; init; } = [];
    public string[] BareProviders { get; init; } = [];
    public string[] ModelIdWords { get; init; } = [];
}

// Port of data.rs: WholeRequestVendor
internal sealed class WholeRequestVendor
{
    public string[] ModelFamilies { get; init; } = [];
    public string[] Namespaces { get; init; } = [];
    public ulong Threshold { get; init; }
}

// Port of data.rs: CuratedLongContext
internal readonly record struct CuratedLongContext
{
    public double Input { get; init; }
    public double Output { get; init; }
    public LongContext? LongContext { get; init; }
    public string? Schedule { get; init; }
}

// Port of data.rs (all constant tables). The long explanatory NOTE(...) comments of the Rust source
// are abbreviated here; the values are transcribed 1:1. Declaration order matters for static
// initialisation: every table is declared after the tables it references.
internal static class PricingData
{
    // NOTE(2026-11-20): OpenAI charges no cache-write surcharge through GPT-5.5 and reads cached input at 0.1x.
    public static readonly CacheDefaults WritesAtInputRate = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.1 };

    // NOTE(2026-11-20): Anthropic lists 1.25x for five-minute writes, 2x for one-hour writes and 0.1x reads.
    public static readonly CacheDefaults WritesSurcharged = new() { WriteX = 1.25, Write1hX = 2.0, ReadX = 0.1 };

    // NOTE(2026-11-20): Anthropic reads cache at 0.05x on Opus 5.5 and Sonnet 5.5.
    private static readonly CacheDefaults Anthropic55 = new() { WriteX = 1.25, Write1hX = 2.0, ReadX = 0.05 };

    // NOTE(2026-11-20): Anthropic reads cache at 0.025x on Fable and Mythos 5.1 and 5.2.
    private static readonly CacheDefaults AnthropicFableMythos5 = new() { WriteX = 1.25, Write1hX = 2.0, ReadX = 0.025 };

    // NOTE(2026-11-20): OpenAI charges 1.25x for 30-minute writes and 2.5x for 12-hour writes from GPT-5.6.
    private static readonly CacheDefaults OpenAiGpt56 = new() { WriteX = 1.25, Write1hX = 2.5, ReadX = 0.1 };

    // NOTE(2026-11-20): OpenAI reads cache at 0.05x on GPT-6.2 Astra / Sol, GPT-6.1 Sol / Terra.
    public static readonly CacheDefaults OpenAiGpt6ReducedRead = new() { WriteX = 1.25, Write1hX = 2.5, ReadX = 0.05 };

    // NOTE(2026-11-20): Gemini 2.5 and 3.x read cache at 0.1x; implicit caching has no write charge.
    private static readonly CacheDefaults Gemini = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.1 };

    // NOTE(2026-11-20): Gemini 4 models read cache at 0.05x.
    private static readonly CacheDefaults Gemini4 = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.05 };

    // NOTE(2026-11-20): DeepSeek lists cache hits and misses only.
    private static readonly CacheDefaults Deepseek = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.02 };

    // NOTE(2026-11-20): xAI lists no cache-write charge; Grok 4.6 and 4.7 read cache at 0.25x.
    private static readonly CacheDefaults Xai = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.25 };

    // NOTE(2026-11-20): xAI reads Grok 4.5 cache at 0.15x.
    private static readonly CacheDefaults XaiGrok45 = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.15 };

    // NOTE(2026-11-20): Moonshot Kimi K3: five-minute writes at input, one-hour writes at 2x, reads at 0.1x.
    private static readonly CacheDefaults MoonshotKimiK3 = new() { WriteX = 1.0, Write1hX = 2.0, ReadX = 0.1 };

    // NOTE(2026-11-20): Z.ai lists no cache-write fee.
    private static readonly CacheDefaults ZaiGlm = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.2 };

    // NOTE(2026-11-20): Alibaba Model Studio implicit cache.
    private static readonly CacheDefaults Qwen = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.2 };

    // NOTE(2026-11-20): MiniMax M3 reads cache at 0.2x.
    private static readonly CacheDefaults Minimax = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.2 };

    // NOTE(2026-11-20): Mistral's own models read cache at 0.1x.
    private static readonly CacheDefaults Mistral = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.1 };

    // NOTE(2026-11-20): Bedrock reads Amazon Nova cache at 75% below input.
    private static readonly CacheDefaults AmazonNova = new() { WriteX = 1.0, Write1hX = 1.0, ReadX = 0.25 };

    public static readonly (string Prefix, CacheDefaults Defaults)[] CacheDefaultsBySegmentPrefix =
    [
        ("claude-fable-5-1", AnthropicFableMythos5),
        ("claude-fable-5-2", AnthropicFableMythos5),
        ("claude-mythos-5-1", AnthropicFableMythos5),
        ("claude-mythos-5-2", AnthropicFableMythos5),
        ("claude-opus-5-5", Anthropic55),
        ("claude-sonnet-5-5", Anthropic55),
        ("claude-", WritesSurcharged),
        ("gpt-6-2-astra", OpenAiGpt6ReducedRead),
        ("gpt-6-2-sol", OpenAiGpt6ReducedRead),
        ("gpt-6-1-sol", OpenAiGpt6ReducedRead),
        ("gpt-6-1-terra", OpenAiGpt6ReducedRead),
        ("openai-gpt-6-2-astra", OpenAiGpt6ReducedRead),
        ("openai-gpt-6-2-sol", OpenAiGpt6ReducedRead),
        ("openai-gpt-6-1-sol", OpenAiGpt6ReducedRead),
        ("openai-gpt-6-1-terra", OpenAiGpt6ReducedRead),
        ("gpt-5-6", OpenAiGpt56),
        ("gpt-5-7", OpenAiGpt56),
        ("gpt-5-8", OpenAiGpt56),
        ("gpt-5-9", OpenAiGpt56),
        ("gpt-6", OpenAiGpt56),
        ("openai-gpt-5-6", OpenAiGpt56),
        ("openai-gpt-5-7", OpenAiGpt56),
        ("openai-gpt-5-8", OpenAiGpt56),
        ("openai-gpt-5-9", OpenAiGpt56),
        ("openai-gpt-6", OpenAiGpt56),
        ("codex-", WritesAtInputRate),
        ("gpt-", WritesAtInputRate),
        ("chatgpt-", WritesAtInputRate),
        ("o1-", WritesAtInputRate),
        ("o3-", WritesAtInputRate),
        ("o4-", WritesAtInputRate),
        ("openai-codex-", WritesAtInputRate),
        ("openai-gpt-", WritesAtInputRate),
        ("openai-chatgpt-", WritesAtInputRate),
        ("openai-o1-", WritesAtInputRate),
        ("openai-o3-", WritesAtInputRate),
        ("openai-o4-", WritesAtInputRate),
        ("gemini-4", Gemini4),
        ("gemini-", Gemini),
        ("deepseek-", Deepseek),
        ("grok-4-5", XaiGrok45),
        ("grok-", Xai),
        ("kimi-k3", MoonshotKimiK3),
        ("glm-", ZaiGlm),
        ("qwen", Qwen),
        ("minimax-m", Minimax),
        ("mistral-", Mistral),
        ("devstral-", Mistral),
        ("codestral-", Mistral),
        ("ministral-", Mistral),
        ("magistral-", Mistral),
        ("pixtral-", Mistral),
        ("nova-", AmazonNova),
    ];

    public static readonly (string Key, CacheDefaults Defaults)[] CacheDefaultsBySegment =
    [
        ("o1", WritesAtInputRate),
        ("o3", WritesAtInputRate),
        ("o4", WritesAtInputRate),
        ("openai-o1", WritesAtInputRate),
        ("openai-o3", WritesAtInputRate),
        ("openai-o4", WritesAtInputRate),
    ];

    public static readonly (string Key, CacheDefaults Defaults)[] CacheDefaultsByProvider =
    [
        ("openai", WritesAtInputRate),
        ("text-completion-openai", WritesAtInputRate),
        ("azure", WritesAtInputRate),
        ("azure_text", WritesAtInputRate),
        ("anthropic", WritesSurcharged),
        ("bedrock", WritesSurcharged),
        ("bedrock_converse", WritesSurcharged),
        ("vertex_ai-anthropic_models", WritesSurcharged),
    ];

    // NOTE(2026-11-19, #2236): price-neutral suffix words.
    public static readonly string[] PriceNeutralSuffixWords =
    [
        "minimal",
        "low",
        "medium",
        "high",
        "xhigh",
        "extra-low",
        "extra-high",
        "latest",
        "default",
        "beta",
    ];

    // NOTE(2026-11-20): vendors that bill thinking as ordinary output tokens.
    public static readonly (string Family, string[] Words)[] FamilyPriceNeutralSuffixWords =
    [
        ("claude-", ["thinking"]),
        ("gemini-", ["thinking"]),
        ("deepseek-", ["thinking"]),
        ("glm-", ["thinking"]),
        ("grok-", ["non-reasoning", "reasoning"]),
        ("kimi-", ["thinking"]),
        ("mistral-", ["thinking"]),
        ("qwen4-max", ["thinking"]),
        ("qwen3.8-max", ["thinking"]),
        ("qwen3.7-max", ["thinking"]),
        ("qwen3.6-max", ["thinking"]),
        ("qwen3-max", ["thinking"]),
        ("qwen3.7-plus", ["thinking"]),
        ("qwen3.6-plus", ["thinking"]),
        ("qwen3.5-plus", ["thinking"]),
        ("qwen3.8-flash", ["thinking"]),
        ("qwen3.7-flash", ["thinking"]),
        ("qwen3.6-flash", ["thinking"]),
        ("qwen3.5-flash", ["thinking"]),
        ("qwen-flash", ["thinking"]),
        ("qwen3-vl-plus", ["thinking"]),
        ("qwen3-vl-flash", ["thinking"]),
        ("qwen3.8-27b", ["thinking"]),
        ("qwen3.6-35b-a3b", ["thinking"]),
        ("qwen3.6-27b", ["thinking"]),
        ("qwen3.5-397b-a17b", ["thinking"]),
        ("qwen3.5-122b-a10b", ["thinking"]),
        ("qwen3.5-35b-a3b", ["thinking"]),
        ("qwen3.5-27b", ["thinking"]),
        ("qwen3-32b", ["thinking"]),
    ];

    public const byte BedrockHost = 0;

    // NOTE(2026-11-21, #2229): cloud hosts logged under models.dev IDs vs LiteLLM keys.
    public static readonly HostListing[] Hosts =
    [
        new HostListing
        {
            Spellings = ["bedrock", "amazon_bedrock", "aws_bedrock", "bedrock_converse"],
            Prefixes = ["bedrock", "bedrock_converse"],
            BareProviders = ["bedrock_converse", "bedrock"],
            ModelIdWords =
            [
                "ai21",
                "amazon",
                "anthropic",
                "apac",
                "au",
                "ca",
                "cohere",
                "deepseek",
                "eu",
                "global",
                "google",
                "in",
                "jp",
                "meta",
                "minimax",
                "mistral",
                "moonshot",
                "moonshotai",
                "nvidia",
                "openai",
                "qwen",
                "stability",
                "twelvelabs",
                "us",
                "us-gov",
                "writer",
                "xai",
                "zai",
            ],
        },
        new HostListing
        {
            Spellings = ["azure", "azure_openai"],
            Prefixes = ["azure"],
            BareProviders = [],
            ModelIdWords = [],
        },
        new HostListing
        {
            Spellings = ["vertex_ai", "google_vertex"],
            Prefixes = ["vertex_ai"],
            BareProviders = [],
            ModelIdWords = [],
        },
    ];

    // NOTE(2026-11-21, #2226): `google/` reads as the vendor row `gemini/`.
    public static readonly (string Spelling, string Vendor)[] VendorSpellings = [("google", "gemini")];

    // NOTE(2026-11-21, #2227): xAI long when context exceeds 200,000, so 199,999 makes a 200,000-token prompt long.
    public const ulong XaiLongContextThreshold = 199_999;

    // NOTE(2026-11-21, #2472) / NOTE(2026-11-22, #2495): whole-request long-context vendors.
    public static readonly WholeRequestVendor[] WholeRequestLongContextVendors =
    [
        new WholeRequestVendor
        {
            ModelFamilies = ["claude", "anthropic-claude", "anthropic--claude", "databricks-claude"],
            Namespaces = ["anthropic"],
            Threshold = PricingConstants.DefaultLongContextThresholdTokens,
        },
        new WholeRequestVendor
        {
            ModelFamilies = ["gemini", "google-gemini", "databricks-gemini"],
            Namespaces = ["gemini", "google"],
            Threshold = PricingConstants.DefaultLongContextThresholdTokens,
        },
        new WholeRequestVendor
        {
            ModelFamilies = ["grok", "grok4", "xai-grok", "x-ai-grok", "spacexai-grok", "databricks-grok"],
            Namespaces = ["xai"],
            Threshold = XaiLongContextThreshold,
        },
    ];

    // Port of data.rs: whole_request
    private static LongContext WholeRequest(ulong threshold, double[] tier) => new()
    {
        Threshold = threshold,
        Mode = LongContextMode.WholeRequest,
        Rates = new LongContextRates
        {
            Input = tier[0],
            Output = tier[1],
            CacheCreate = tier[2],
            CacheCreate1h = tier[3],
            CacheRead = tier[4],
        },
    };

    // Port of data.rs: whole_request_tier
    private static CuratedLongContext WholeRequestTier(double input, double output, ulong threshold, double[] tier) => new()
    {
        Input = input,
        Output = output,
        LongContext = WholeRequest(threshold, tier),
        Schedule = null,
    };

    // Port of data.rs: standard_rates_only
    private static CuratedLongContext StandardRatesOnly(double input, double output) => new()
    {
        Input = input,
        Output = output,
        LongContext = null,
        Schedule = null,
    };

    private const long Anthropic1mGaMs = 1_773_360_000_000;

    // Port of data.rs: premium_until_1m_ga
    private static PricingSchedule PremiumUntil1mGa(double input, double output, double[] tier)
    {
        var standard = new ScheduledRates
        {
            Input = input,
            Output = output,
            CacheCreate = input * 1.25,
            CacheRead = input * 0.1,
            LongContext = null,
        };
        return new PricingSchedule
        {
            CutoffMs = Anthropic1mGaMs,
            PeakWeekdays = new WeekdayRange(1, 5),
            PeakHours = [],
            Before = standard with { LongContext = WholeRequest(200_000, tier) },
            OffPeak = standard,
            Peak = standard,
            Successor = null,
            FollowsRow = true,
            FlatInFastMode = true,
            Vendor = "anthropic",
        };
    }

    // NOTE(2026-11-21, #2235): Sonnet 4 / 4.5 whole-request tier above 200K.
    private static readonly CuratedLongContext AnthropicSonnet4LongContext =
        WholeRequestTier(3e-6, 15e-6, 200_000, [6e-6, 22.5e-6, 7.5e-6, 12e-6, 0.6e-6]);

    // NOTE(2026-11-21, #2235): Haiku 5.5 whole-request tier above 100K.
    private static readonly CuratedLongContext AnthropicHaiku55LongContext =
        WholeRequestTier(0.1e-6, 0.5e-6, 100_000, [0.5e-6, 2.5e-6, 0.625e-6, 1e-6, 0.05e-6]);

    // NOTE(2026-11-21, #2451): Claude 4.6+ bill the full 1M window at standard rates; 4.6 had a beta premium until GA.
    private static readonly PricingSchedule Sonnet46_1mBeta =
        PremiumUntil1mGa(3e-6, 15e-6, [6e-6, 22.5e-6, 7.5e-6, 12e-6, 0.6e-6]);
    private static readonly PricingSchedule Opus46_1mBeta =
        PremiumUntil1mGa(5e-6, 25e-6, [10e-6, 37.5e-6, 12.5e-6, 20e-6, 1e-6]);
    private static readonly CuratedLongContext AnthropicSonnet46 = StandardRatesOnly(3e-6, 15e-6) with { Schedule = "claude-sonnet-4-6" };
    private static readonly CuratedLongContext AnthropicOpus46 = StandardRatesOnly(5e-6, 25e-6) with { Schedule = "claude-opus-4-6" };
    private static readonly CuratedLongContext AnthropicOpus47 = StandardRatesOnly(5e-6, 25e-6);

    public static readonly (string Id, CuratedLongContext Curated)[] AnthropicLongContext =
    [
        ("claude-sonnet-4", AnthropicSonnet4LongContext),
        ("claude-sonnet-4-5", AnthropicSonnet4LongContext),
        ("claude-haiku-5-5", AnthropicHaiku55LongContext),
        ("claude-sonnet-4-6", AnthropicSonnet46),
        ("claude-4-6-sonnet", AnthropicSonnet46),
        ("claude-opus-4-6", AnthropicOpus46),
        ("claude-opus-4-7", AnthropicOpus47),
        ("claude-opus-4-8", AnthropicOpus47),
    ];

    public static readonly (string Key, string Alias)[] Aliases =
    [
        ("gpt-reserve", "gpt-5.6-luna"),
        ("gpt-5.6", "gpt-5.6-sol"),
        ("gpt-5.3-spark", "gpt-5.3-codex-spark"),
    ];

    // NOTE(2026-08-31, #1679) / NOTE(2026-11-17) / NOTE(2026-11-20, #2401): DeepSeek V4 rate schedules (UTC peak windows).
    private const long DeepseekV41FlashMs = 1_789_012_800_000;

    // NOTE(2026-11-21, #2167): DeepSeek V4.1 Flash rates from the 04:00 UTC cutoff on September 10, 2026.
    // Declared before DeepseekV4Flash, which hands off to it.
    private static readonly PricingSchedule DeepseekFlash = new()
    {
        CutoffMs = DeepseekV41FlashMs,
        PeakWeekdays = new WeekdayRange(1, 5),
        PeakHours = [new HourRange(1, 4), new HourRange(6, 10)],
        Before = new ScheduledRates { Input = 0.3e-6, Output = 1.2e-6, CacheCreate = 0.3e-6, CacheRead = 0.006e-6, LongContext = null },
        OffPeak = new ScheduledRates { Input = 0.15e-6, Output = 0.6e-6, CacheCreate = 0.15e-6, CacheRead = 0.003e-6, LongContext = null },
        Peak = new ScheduledRates { Input = 0.3e-6, Output = 1.2e-6, CacheCreate = 0.3e-6, CacheRead = 0.006e-6, LongContext = null },
        Successor = null,
        FollowsRow = false,
        FlatInFastMode = false,
        Vendor = "deepseek",
    };

    private static readonly PricingSchedule DeepseekV4Flash = new()
    {
        CutoffMs = 1_786_896_000_000,
        PeakWeekdays = new WeekdayRange(1, 5),
        PeakHours = [new HourRange(1, 4), new HourRange(6, 10)],
        Before = new ScheduledRates { Input = 0.14e-6, Output = 0.28e-6, CacheCreate = 0.14e-6, CacheRead = 0.0028e-6, LongContext = null },
        OffPeak = new ScheduledRates { Input = 0.22e-6, Output = 0.66e-6, CacheCreate = 0.22e-6, CacheRead = 0.007e-6, LongContext = null },
        Peak = new ScheduledRates { Input = 0.44e-6, Output = 1.32e-6, CacheCreate = 0.44e-6, CacheRead = 0.014e-6, LongContext = null },
        // NOTE(2026-11-20, #2401): the retired V4 Flash ids follow this handoff to the Flash rates.
        Successor = new Successor { FromMs = DeepseekV41FlashMs, Schedule = DeepseekFlash },
        FollowsRow = false,
        FlatInFastMode = false,
        Vendor = "deepseek",
    };

    // NOTE(2026-11-21, #2167): V4 Pro billing stayed unchanged; no Flash successor.
    private static readonly PricingSchedule DeepseekV4Pro = new()
    {
        CutoffMs = 1_786_896_000_000,
        PeakWeekdays = new WeekdayRange(1, 5),
        PeakHours = [new HourRange(1, 4), new HourRange(6, 10)],
        Before = new ScheduledRates { Input = 0.435e-6, Output = 0.87e-6, CacheCreate = 0.435e-6, CacheRead = 0.003625e-6, LongContext = null },
        OffPeak = new ScheduledRates { Input = 0.66e-6, Output = 1.98e-6, CacheCreate = 0.66e-6, CacheRead = 0.022e-6, LongContext = null },
        Peak = new ScheduledRates { Input = 1.32e-6, Output = 3.96e-6, CacheCreate = 1.32e-6, CacheRead = 0.044e-6, LongContext = null },
        Successor = null,
        FollowsRow = false,
        FlatInFastMode = false,
        Vendor = "deepseek",
    };

    private const long GeminiDecember2026Ms = 1_796_083_200_000;
    private const long GeminiJanuary2027Ms = 1_798_761_600_000;

    // Port of data.rs: date_step
    private static PricingSchedule DateStep(long cutoffMs, ScheduledRates before, ScheduledRates after) => new()
    {
        CutoffMs = cutoffMs,
        PeakWeekdays = new WeekdayRange(0, 6),
        PeakHours = [],
        Before = before,
        OffPeak = after,
        Peak = after,
        Successor = null,
        FollowsRow = false,
        FlatInFastMode = false,
        Vendor = "google",
    };

    // NOTE(2026-11-21, #2226): Gemini 4 Argon and Carbon step on December 1, 2026.
    private static readonly PricingSchedule Gemini4ProTier = DateStep(
        GeminiDecember2026Ms,
        new ScheduledRates { Input = 2.0e-6, Output = 10.0e-6, CacheCreate = 2.0e-6, CacheRead = 0.1e-6, LongContext = null },
        new ScheduledRates { Input = 4.0e-6, Output = 20.0e-6, CacheCreate = 4.0e-6, CacheRead = 0.2e-6, LongContext = null });

    // NOTE(2026-11-21, #2226): Gemini 3.8 / 3.7 / 3.6 Flash step on January 1, 2027.
    private static readonly PricingSchedule GeminiFlash2027 = DateStep(
        GeminiJanuary2027Ms,
        new ScheduledRates { Input = 0.75e-6, Output = 3.75e-6, CacheCreate = 0.75e-6, CacheRead = 0.075e-6, LongContext = null },
        new ScheduledRates { Input = 1.5e-6, Output = 7.5e-6, CacheCreate = 1.5e-6, CacheRead = 0.15e-6, LongContext = null });

    // NOTE(2026-11-21, #2226): gemini-2.5-pro routes to gemini-3.8-flash from December 1, 2026.
    private static readonly PricingSchedule Gemini25Pro = new()
    {
        CutoffMs = GeminiDecember2026Ms,
        PeakWeekdays = new WeekdayRange(0, 6),
        PeakHours = [],
        Before = new ScheduledRates
        {
            Input = 1.25e-6,
            Output = 10.0e-6,
            CacheCreate = 1.25e-6,
            CacheRead = 0.125e-6,
            LongContext = new LongContext
            {
                Threshold = 200_000,
                Mode = LongContextMode.WholeRequest,
                Rates = new LongContextRates
                {
                    Input = 2.5e-6,
                    Output = 15.0e-6,
                    CacheCreate = 2.5e-6,
                    CacheCreate1h = null,
                    CacheRead = 0.25e-6,
                },
            },
        },
        OffPeak = new ScheduledRates { Input = 0.75e-6, Output = 3.75e-6, CacheCreate = 0.75e-6, CacheRead = 0.075e-6, LongContext = null },
        Peak = new ScheduledRates { Input = 0.75e-6, Output = 3.75e-6, CacheCreate = 0.75e-6, CacheRead = 0.075e-6, LongContext = null },
        Successor = new Successor { FromMs = GeminiJanuary2027Ms, Schedule = GeminiFlash2027 },
        FollowsRow = false,
        FlatInFastMode = false,
        Vendor = "google",
    };

    // NOTE(2026-11-21, #2226): gemini-2.5-flash routes to gemini-3.5-flash-lite from December 1, 2026 (same rates).
    private static readonly PricingSchedule Gemini25Flash = new()
    {
        CutoffMs = GeminiDecember2026Ms,
        PeakWeekdays = new WeekdayRange(0, 6),
        PeakHours = [],
        Before = new ScheduledRates { Input = 0.3e-6, Output = 2.5e-6, CacheCreate = 0.3e-6, CacheRead = 0.03e-6, LongContext = null },
        OffPeak = new ScheduledRates { Input = 0.3e-6, Output = 2.5e-6, CacheCreate = 0.3e-6, CacheRead = 0.03e-6, LongContext = null },
        Peak = new ScheduledRates { Input = 0.3e-6, Output = 2.5e-6, CacheCreate = 0.3e-6, CacheRead = 0.03e-6, LongContext = null },
        Successor = null,
        FollowsRow = false,
        FlatInFastMode = false,
        Vendor = "google",
    };

    // NOTE(2026-11-21, #2226): Gemini 3.8 Flash TTS.
    private static readonly PricingSchedule Gemini38FlashTts = DateStep(
        GeminiJanuary2027Ms,
        new ScheduledRates { Input = 0.5e-6, Output = 9.0e-6, CacheCreate = 0.5e-6, CacheRead = 0.05e-6, LongContext = null },
        new ScheduledRates { Input = 1.0e-6, Output = 18.0e-6, CacheCreate = 1.0e-6, CacheRead = 0.1e-6, LongContext = null });

    // NOTE(2026-11-21, #2226): Gemini 3.8 Flash-Lite TTS.
    private static readonly PricingSchedule Gemini38FlashLiteTts = DateStep(
        GeminiJanuary2027Ms,
        new ScheduledRates { Input = 0.5e-6, Output = 6.0e-6, CacheCreate = 0.5e-6, CacheRead = 0.05e-6, LongContext = null },
        new ScheduledRates { Input = 1.0e-6, Output = 12.0e-6, CacheCreate = 1.0e-6, CacheRead = 0.1e-6, LongContext = null });

    // NOTE(2026-11-21, #2226): Gemini Robotics-ER 2 Preview and streaming preview.
    private static readonly PricingSchedule GeminiRoboticsEr2 = DateStep(
        GeminiJanuary2027Ms,
        new ScheduledRates { Input = 1.0e-6, Output = 5.0e-6, CacheCreate = 1.0e-6, CacheRead = 0.1e-6, LongContext = null },
        new ScheduledRates { Input = 2.0e-6, Output = 10.0e-6, CacheCreate = 2.0e-6, CacheRead = 0.2e-6, LongContext = null });

    // NOTE(2026-11-21, #2227): grok-code-fast-1 reprices as grok-build-0.1 from the last old capture.
    private static readonly ScheduledRates GrokCodeFast1AsGrokBuild = new()
    {
        Input = 1e-6,
        Output = 2e-6,
        CacheCreate = 1e-6,
        CacheRead = 0.2e-6,
        LongContext = new LongContext
        {
            Threshold = XaiLongContextThreshold,
            Mode = LongContextMode.WholeRequest,
            Rates = new LongContextRates
            {
                Input = 2e-6,
                Output = 4e-6,
                CacheCreate = 2e-6,
                CacheCreate1h = null,
                CacheRead = 0.4e-6,
            },
        },
    };

    private static readonly PricingSchedule GrokCodeFast1 = new()
    {
        CutoffMs = 1_778_857_152_000,
        PeakWeekdays = new WeekdayRange(1, 5),
        PeakHours = [],
        Before = new ScheduledRates { Input = 0.2e-6, Output = 1.5e-6, CacheCreate = 0.2e-6, CacheRead = 0.02e-6, LongContext = null },
        OffPeak = GrokCodeFast1AsGrokBuild,
        Peak = GrokCodeFast1AsGrokBuild,
        Successor = null,
        FollowsRow = false,
        FlatInFastMode = false,
        Vendor = "xai",
    };

    // NOTE(2026-11-21, #2226): Vertex AI follows Google's vendor prices when it falls back to Google's row.
    public static readonly (string Host, string Vendor)[] HostsFollowingVendorPrices = [("vertex-ai", "google")];

    // NOTE(2026-11-21, #2455) / NOTE(2026-11-21, #2228): provider IDs that name a vendor's own API.
    public static readonly (string Provider, string Vendor)[] DirectBillingProviders =
    [
        ("deepseek", "deepseek"),
        ("deepseek-official", "deepseek"),
        ("deepseek-account", "deepseek"),
        ("xai", "xai"),
        ("anthropic", "anthropic"),
        ("google", "google"),
        ("gemini", "google"),
        ("zai-coding-plan", "zai"),
    ];

    public static readonly (string Id, PricingSchedule Schedule)[] Schedules =
    [
        ("deepseek-flash", DeepseekFlash),
        ("deepseek-v4-flash", DeepseekV4Flash),
        // NOTE(2026-11-20, #2401): the Vision Exp alias shares the V4 Flash schedule, including the handoff.
        ("deepseek-v4-flash-vision-exp", DeepseekV4Flash),
        ("deepseek-v4-pro", DeepseekV4Pro),
        ("claude-sonnet-4-6", Sonnet46_1mBeta),
        ("claude-opus-4-6", Opus46_1mBeta),
        ("grok-code-fast-1", GrokCodeFast1),
        ("grok-code-fast", GrokCodeFast1),
        ("grok-code-fast-1-0825", GrokCodeFast1),
        ("gemini-4-argon", Gemini4ProTier),
        ("gemini-4-carbon", Gemini4ProTier),
        ("gemini-3-8-flash", GeminiFlash2027),
        ("gemini-3-7-flash", GeminiFlash2027),
        ("gemini-3-6-flash", GeminiFlash2027),
        ("gemini-2-5-pro", Gemini25Pro),
        ("gemini-2-5-flash", Gemini25Flash),
        ("gemini-3-8-flash-tts", Gemini38FlashTts),
        ("gemini-3-8-flash-lite-tts", Gemini38FlashLiteTts),
        ("gemini-robotics-er-2-preview", GeminiRoboticsEr2),
        ("gemini-robotics-er-2-streaming-preview", GeminiRoboticsEr2),
    ];
}
