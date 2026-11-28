using CodexUsage.Model;
using CodexUsage.Speed;

namespace CodexUsage.Tests.Speed;

// Ports of the mod tests block in speed.rs.
public class CodexSpeedTests
{
    private sealed class TempHome : IDisposable
    {
        public TempHome(string config)
        {
            Root = Path.Combine(Path.GetTempPath(), "codexspeed-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "config.toml"), config);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void DetectsExplicitServiceTierValues()
    {
        Assert.Equal(
            CodexServiceTier.Fast,
            CodexSpeed.CodexConfigServiceTier(@"service_tier = ""fast"""));
        Assert.Equal(
            CodexServiceTier.Fast,
            CodexSpeed.CodexConfigServiceTier(@"service_tier = 'priority' # use higher tier"));
        Assert.Equal(
            CodexServiceTier.Flex,
            CodexSpeed.CodexConfigServiceTier(@"service_tier = ""flex"""));
    }

    [Fact]
    public void IgnoresUnrelatedOrSubstringServiceTierValues()
    {
        Assert.Null(CodexSpeed.CodexConfigServiceTier(@"service_tier_override = ""fast"""));
        Assert.Null(CodexSpeed.CodexConfigServiceTier(@"service_tier = ""breakfast"""));
        Assert.Equal(
            CodexServiceTier.Standard,
            CodexSpeed.CodexConfigServiceTier(@"service_tier = ""standard"""));
    }

    [Fact]
    public void IgnoresInactiveProfilesWhenResolvingConfigTier()
    {
        Assert.Equal(
            CodexServiceTier.Standard,
            CodexSpeed.CodexConfigServiceTier("""
                    service_tier = "standard"
                    [profiles.flex]
                    service_tier = "flex"
                """));
        Assert.Null(CodexSpeed.CodexConfigServiceTier("""
                    [profiles.flex]
                    service_tier = "flex"
                """));
    }

    [Fact]
    public void SelectedProfileOverridesTopLevelTier()
    {
        Assert.Equal(
            CodexServiceTier.Flex,
            CodexSpeed.CodexConfigServiceTier("""
                    service_tier = "standard"
                    profile = "flex.#"
                    [profiles."flex.#"]
                    service_tier = "flex"
                    [profiles.fast]
                    service_tier = "priority"
                """));
        Assert.Equal(
            CodexServiceTier.Standard,
            CodexSpeed.CodexConfigServiceTier("""
                    service_tier = "priority"
                    profile = "standard"
                    [profiles.standard]
                    service_tier = "default"
                """));
    }

    [Fact]
    public void SelectedProfileWithoutATierInheritsTopLevelTier()
    {
        Assert.Equal(
            CodexServiceTier.Flex,
            CodexSpeed.CodexConfigServiceTier("""
                    service_tier = "flex"
                    profile = "work"
                    [profiles.work]
                    model = "gpt-6.1-sol"
                    [profiles.fast]
                    service_tier = "priority"
                """));
    }

    [Fact]
    public void IgnoresTierAssignmentsInsideMultilineStrings()
    {
        Assert.Equal(
            CodexServiceTier.Standard,
            CodexSpeed.CodexConfigServiceTier("""
                    service_tier = "standard"
                    instructions = '''
                    service_tier = "flex"
                    '''
                """));
    }

    [Fact]
    public void InvalidConfigDoesNotSelectATier()
    {
        Assert.Null(CodexSpeed.CodexConfigServiceTier("service_tier = \"flex"));
    }

    [Fact]
    public void InactiveFlexProfileDoesNotDiscountUnclassifiedUsage()
    {
        using var fixture = new TempHome("""
                service_tier = "standard"
                [profiles.flex]
                service_tier = "flex"
            """);
        Assert.Equal(CodexServiceTier.Standard, CodexSpeed.ConfiguredTier(fixture.Root));
    }
}
