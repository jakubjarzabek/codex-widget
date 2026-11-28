namespace CodexUsage.Tests.Golden;

public class CrossCheckSeedTests
{
    // Seeds the golden tree into $CODEXUSAGE_SEED_DIR (kept) for cross-checking against real ccusage.
    [Fact]
    public void SeedGoldenTreeForCrossCheck()
    {
        var dir = Environment.GetEnvironmentVariable("CODEXUSAGE_SEED_DIR");
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }
        Directory.CreateDirectory(dir);
        var homes = GoldenSeed.Seed(dir);
        var env = string.Join("\n",
            "CODEX_HOME=" + string.Join(",", homes),
            "CCUSAGE_TEST_NOW=" + GoldenSeed.FixedNow,
            "WINDOW_SINCE=" + GoldenSeed.WindowSince,
            "WINDOW_UNTIL=" + GoldenSeed.WindowUntil,
            "CASE daily__json: codex daily --offline --json",
            "CASE monthly__json: codex monthly --offline --json",
            "CASE daily__json_speed_standard: codex daily --offline --json --speed standard",
            "CASE daily__json_speed_fast: codex daily --offline --json --speed fast",
            "CASE daily__json_speed_flex: codex daily --offline --json --speed flex",
            "CASE daily__json_tz_tokyo: codex daily --offline --json --timezone Asia/Tokyo",
            "CASE monthly__json_tz_tokyo: codex monthly --offline --json --timezone Asia/Tokyo",
            $"CASE daily__json_window: codex daily --offline --json --since {GoldenSeed.WindowSince} --until {GoldenSeed.WindowUntil}",
            $"CASE monthly__json_window: codex monthly --offline --json --since {GoldenSeed.WindowSince} --until {GoldenSeed.WindowUntil}",
            "CASE statusline__today_json: codex statusline --offline --json",
            "NOTE: goldens run with TZ=UTC unless --timezone is given; pass --timezone UTC (or TZ=UTC) for non-tokyo cases",
            "");
        File.WriteAllText(Path.Combine(dir, "env.txt"), env);
    }
}
