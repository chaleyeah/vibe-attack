using VibeAttack.Core.Matching;
using VibeAttack.Core.Profiles;
using Xunit;

namespace VibeAttack.Core.Tests;

public class CommandMatcherTests
{
    private static readonly string[] DefaultWakePhrases = ["calling", "requesting"];

    private static readonly List<MacroCommand> SampleCommands =
    [
        Cmd("MG-43 Machine Gun", "machine gun", ["Down", "Left", "Down", "Up", "Right"]),
        Cmd("MG-206 Heavy Machine Gun", "heavy machine gun", ["Down", "Left", "Up", "Down", "Down"]),
        Cmd("A/MG-43 Machine Gun Sentry", "machine gun sentry", ["Down", "Up", "Right", "Right", "Up"]),
        Cmd("Orbital 380mm HE Barrage", "orbital 380 barrage", ["Right", "Down", "Up", "Up", "Left", "Down", "Down"]),
        Cmd("Orbital 120mm HE Barrage", "orbital 120 barrage", ["Right", "Right", "Down", "Left", "Right", "Down"]),
        Cmd("Eagle 500kg Bomb", "eagle 500 bomb", ["Up", "Right", "Down", "Down", "Down"]),
        Cmd("Orbital EMS Strike", "orbital ems strike", ["Right", "Right", "Left", "Down"]),
        Cmd("Orbital Gas Strike", "orbital gas strike", ["Right", "Right", "Down", "Right"]),
        Cmd("Orbital Precision Strike", "orbital precision strike", ["Right", "Right", "Up"]),
        Cmd("Orbital Napalm Barrage", "orbital napalm barrage", ["Right", "Right", "Down", "Left", "Right", "Up"]),
        Cmd("APW-1 Anti-Materiel Rifle", "anti material rifle", ["Down", "Left", "Right", "Up", "Down"]),
        Cmd("Orbital Railcannon Strike", "orbital railcannon strike", ["Right", "Up", "Down", "Down", "Right"]),
        Cmd("Resupply", "resupply", ["Down", "Down", "Up", "Right"]),
        Cmd("Reinforce", "reinforce", ["Up", "Down", "Right", "Left", "Up"]),
        Cmd("Reinforcement Pods", "reinforcement pods", ["Left", "Right", "Up", "Up", "Up"]),
        Cmd("Autocannon", "autocannon", ["Down", "Left", "Down", "Up", "Up", "Right"]),
        Cmd("Stalwart", "stalwart", ["Down", "Left", "Down", "Up", "Up", "Left"]),
        Cmd("Eagle Rearm", "eagle rearm", ["Up", "Up", "Left", "Up", "Right"]),
        Cmd("Mortar Sentry", "mortar sentry", ["Down", "Up", "Right", "Right", "Down"]),
        Cmd("Upload Data", "upload data", ["Left", "Right", "Up", "Up", "Up"]),
        Cmd("TD-110 Maelstrom", "maelstrom", ["Left", "Down", "Right", "Down", "Left", "Down", "Up", "Left", "Right"]),
        Cmd("Eagle Fly By", "eagle fly by", ["Up", "Down", "Down", "Up", "Up", "Down", "Down", "Up", "Up"]),
        Cmd("B/MD C4 Pack", "c4 pack", ["Down", "Right", "Up", "Up", "Right", "Up"]),
        Cmd("AX/ARC-3 K-9", "k9", ["Down", "Up", "Left", "Up", "Right", "Left"]),
        Cmd("M-102 Gunner FRV", "gunner frv", ["Left", "Down", "Right", "Down", "Right", "Down", "Up"]),
    ];

    private static MacroCommand Cmd(string name, string phrase, List<string> keys) =>
        new() { Name = name, Phrase = phrase, Keys = keys, Category = "Test" };

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!...")]
    public void Match_EmptyInput_ReturnsEmpty(string input)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(input, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Empty, result.Status);
        Assert.Null(result.MatchedCommand);
    }

    [Theory]
    [InlineData("machine gun")]
    [InlineData("hey guys I am calling machine gun soon")]
    [InlineData("resupply please thanks")]
    [InlineData("nice shot everyone")]
    [InlineData("orbital 380 barrage inbound")]
    public void Match_MissingOrNonPrefixWakeWord_ReturnsNoWakePhrase(string input)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(input, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.NoWakePhrase, result.Status);
        Assert.Null(result.MatchedCommand);
    }

    [Fact]
    public void Match_WakePrefixOnly_ReturnsEmptyOrBelowThreshold()
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match("calling", DefaultWakePhrases, SampleCommands, 0.78);
        Assert.NotEqual(MatchStatus.Matched, result.Status);
        Assert.Null(result.MatchedCommand);
    }

    [Theory]
    [InlineData("calling machine gun", "MG-43 Machine Gun", "calling")]
    [InlineData("requesting resupply", "Resupply", "requesting")]
    [InlineData("Calling, reinforce!", "Reinforce", "calling")]
    public void Match_ValidWakePrefix_MatchesExpectedCommand(string transcript, string expectedName, string expectedWake)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.NotNull(result.MatchedCommand);
        Assert.Equal(expectedName, result.MatchedCommand!.Name);
        Assert.Equal(expectedWake, result.WakePhraseUsed);
        Assert.True(result.Score >= 0.78, $"Expected score >= 0.78, got {result.Score}");
    }

    [Theory]
    [InlineData("380mm", "380")]
    [InlineData("three eighty", "380")]
    [InlineData("380 millimeter", "380")]
    [InlineData("120mm", "120")]
    [InlineData("one twenty", "120")]
    [InlineData("120 millimeter", "120")]
    [InlineData("500kg", "500")]
    [InlineData("five hundred", "500")]
    [InlineData("500 kilo", "500")]
    [InlineData("five hundred kilogram", "500")]
    [InlineData("e m s", "ems")]
    [InlineData("anti materiel", "anti material")]
    [InlineData("rail cannon", "railcannon")]
    [InlineData("air strike", "airstrike")]
    [InlineData("auto cannon", "autocannon")]
    [InlineData("flame thrower", "flamethrower")]
    [InlineData("hell bomb", "hellbomb")]
    [InlineData("rail gun", "railgun")]
    public void Normalize_SpokenForms_NormalizedConsistently(string raw, string expected)
    {
        Assert.Equal(expected, CommandMatcher.Normalize(raw));
    }

    [Theory]
    [InlineData("calling orbital 380mm barrage", "Orbital 380mm HE Barrage")]
    [InlineData("calling orbital three eighty barrage", "Orbital 380mm HE Barrage")]
    [InlineData("calling orbital 380 millimeter barrage", "Orbital 380mm HE Barrage")]
    [InlineData("calling orbital 120mm barrage", "Orbital 120mm HE Barrage")]
    [InlineData("calling orbital one twenty barrage", "Orbital 120mm HE Barrage")]
    [InlineData("requesting eagle 500kg bomb", "Eagle 500kg Bomb")]
    [InlineData("requesting eagle five hundred bomb", "Eagle 500kg Bomb")]
    [InlineData("calling orbital e m s strike", "Orbital EMS Strike")]
    [InlineData("calling anti materiel rifle", "APW-1 Anti-Materiel Rifle")]
    [InlineData("calling orbital rail cannon strike", "Orbital Railcannon Strike")]
    public void Match_SpokenNumberAndUnitVariants_MatchCorrectly(string transcript, string expectedName)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.75);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(expectedName, result.MatchedCommand?.Name);
    }

    [Theory]
    [InlineData("calling machine gun", "MG-43 Machine Gun")]
    [InlineData("calling heavy machine gun", "MG-206 Heavy Machine Gun")]
    [InlineData("calling machine gun sentry", "A/MG-43 Machine Gun Sentry")]
    public void Match_SimilarNames_DisambiguatesCorrectly(string transcript, string expectedName)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(expectedName, result.MatchedCommand?.Name);
    }

    [Fact]
    public void Match_UnrelatedUtteranceWithWakeWord_ReturnsBelowThreshold()
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match("calling pizza delivery for dinner", DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.BelowThreshold, result.Status);
        Assert.Null(result.MatchedCommand);
        Assert.True(result.Score < 0.78, $"Expected score < 0.78, got {result.Score}");
    }

    [Fact]
    public void Match_ThresholdBoundary_Respected()
    {
        var matcher = new CommandMatcher();
        // Slightly misspelled command should produce score < 1.0
        var loose = matcher.Match("calling machne gunn", DefaultWakePhrases, SampleCommands, 0.40);
        Assert.InRange(loose.Score, 0.40, 0.9999);

        var strict = matcher.Match("calling machne gunn", DefaultWakePhrases, SampleCommands, 0.98);
        Assert.Equal(MatchStatus.BelowThreshold, strict.Status);
    }

    [Fact]
    public void Match_RejectsEmptyCommandList()
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match("calling resupply", DefaultWakePhrases, [], 0.78);
        Assert.NotEqual(MatchStatus.Matched, result.Status);
        Assert.Null(result.MatchedCommand);
    }

    [Theory]
    [InlineData("CALLING AUTO CANON", "Autocannon")]
    [InlineData("REQUESTING RE SUPPLY", "Resupply")]
    [InlineData("CALLING RE INFORCE", "Reinforce")]
    [InlineData("CALLING EAGLE RE ARM", "Eagle Rearm")]
    [InlineData("RE QUESTING RE SUPPLY", "Resupply")]
    [InlineData("CALLING STALL WART", "Stalwart")]
    [InlineData("calling orbital rail canon strike", "Orbital Railcannon Strike")]
    public void Match_BpeSplitWordsAndCanonSpelling_MatchesCorrectly(string transcript, string expectedName)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(expectedName, result.MatchedCommand?.Name);
    }

    [Fact]
    public void Match_SplitWordRescue_PreservesNumericAndSemanticGuards()
    {
        var matcher = new CommandMatcher();

        var match120 = matcher.Match("calling orbital 120 barrage", DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, match120.Status);
        Assert.Equal("Orbital 120mm HE Barrage", match120.MatchedCommand?.Name);

        var only380 = SampleCommands.Where(c => c.Name == "Orbital 380mm HE Barrage").ToList();
        var miss120On380 = matcher.Match("calling orbital 120 barrage", DefaultWakePhrases, only380, 0.78);
        Assert.Equal(MatchStatus.BelowThreshold, miss120On380.Status);

        var onlyEms = SampleCommands.Where(c => c.Name == "Orbital EMS Strike").ToList();
        var gasVsEms = matcher.Match("calling orbital gas strike", DefaultWakePhrases, onlyEms, 0.78);
        Assert.Equal(MatchStatus.BelowThreshold, gasVsEms.Status);
    }

    [Theory]
    [InlineData("CALLING OTTO CANON", "Autocannon")]
    [InlineData("CALLING ORBITAL THREE EIGHTY", "Orbital 380mm HE Barrage")]
    [InlineData("CALLING ORBITAL ONE TWENTY", "Orbital 120mm HE Barrage")]
    [InlineData("CALLING EAGLE FIVE HUNDRED", "Eagle 500kg Bomb")]
    public void Match_PhoneticAndUnambiguousShortenedCommands_MatchesCorrectly(string transcript, string expectedName)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(expectedName, result.MatchedCommand?.Name);
    }

    [Fact]
    public void Match_AmbiguousShortenedCommand_RemainsBelowThreshold()
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match("CALLING ORBITAL STRIKE", DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.BelowThreshold, result.Status);
        Assert.Null(result.MatchedCommand);
    }

    [Theory]
    [InlineData("IN CALLING RESUPPLY", "Resupply")]
    [InlineData("OF CALLING MACHINE GUN", "MG-43 Machine Gun")]
    [InlineData("S CALLING MACHINE GUN", "MG-43 Machine Gun")]
    [InlineData("CALLING ORBITAL NAPALM BERAGE", "Orbital Napalm Barrage")]
    [InlineData("CALLING ORBITAL THREE EIGHTY MILLIMETER BARAGE", "Orbital 380mm HE Barrage")]
    public void Match_VideoRegressions_SingleShortLeadingArtifact_MatchesCorrectly(string transcript, string expectedName)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(expectedName, result.MatchedCommand?.Name);
    }

    [Theory]
    [InlineData("stop calling machine gun")]
    [InlineData("I am calling machine gun")]
    [InlineData("hey guys I am calling machine gun soon")]
    public void Match_NonArtifactConversationalPrefix_RemainsNoWakePhrase(string transcript)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.NoWakePhrase, result.Status);
        Assert.Null(result.MatchedCommand);
    }

    [Theory]
    [InlineData("CALLINGS STALWART", "Stalwart")]
    [InlineData("MENT REQUESTING STALWART", "Stalwart")]
    [InlineData("MENT CALLING MORTAR SENTRY", "Mortar Sentry")]
    [InlineData("CALLING APPLO DATA", "Upload Data")]
    [InlineData("CALLING MAELSTROM", "TD-110 Maelstrom")]
    [InlineData("CALLING EAGLE FLY BY", "Eagle Fly By")]
    [InlineData("CALLING C FOUR PACK", "B/MD C4 Pack")]
    [InlineData("CALLING K NINE", "AX/ARC-3 K-9")]
    [InlineData("CALLING GUNNER F R V", "M-102 Gunner FRV")]
    public void Match_LogRegressionsAndNewStratagems_MatchesCorrectly(string transcript, string expectedName)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(expectedName, result.MatchedCommand?.Name);
    }

    [Theory]
    [InlineData("CALLING ORGAN NAPALM BARRAGE", "Orbital Napalm Barrage")]
    [InlineData("CALLING ORBITAL NE POMBARAGE", "Orbital Napalm Barrage")]
    [InlineData("REQUESTING ORGO THREE EIGHTY MILLIMETER BARAGE", "Orbital 380mm HE Barrage")]
    [InlineData("REQUESTING ORBITAL THREE EIGHTY MILLIMETER BAS", "Orbital 380mm HE Barrage")]
    [InlineData("CALLING ORBITAL ONE HUNDRED TWENTY MILLIMETER BARRAGE", "Orbital 120mm HE Barrage")]
    [InlineData("CALLING FIVE HUNDRED KILOGRAM BOMB", "Eagle 500kg Bomb")]
    public void Match_Recording20261228Regressions_MatchesCorrectly(string transcript, string expectedName)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(expectedName, result.MatchedCommand?.Name);
    }

    [Fact]
    public void Match_UniqueNumberAnchorAndDisambiguation_RejectsUnrelatedOrConflicting()
    {
        var matcher = new CommandMatcher();

        var nonsense = matcher.Match("CALLING RANDOM THREE EIGHTY BANANA", DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.BelowThreshold, nonsense.Status);
        Assert.Null(nonsense.MatchedCommand);

        var smokeOnly = SampleCommands.Where(c => c.Name == "Orbital Precision Strike").ToList();
        var gasVsPrecision = matcher.Match("CALLING ORBITAL GAS STRIKE", DefaultWakePhrases, smokeOnly, 0.78);
        Assert.Equal(MatchStatus.BelowThreshold, gasVsPrecision.Status);

        var mg = matcher.Match("CALLING MACHINE GUN", DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, mg.Status);
        Assert.Equal("MG-43 Machine Gun", mg.MatchedCommand?.Name);
    }

    [Theory]
    [InlineData("CALLING REINFORCEMENTS", "Reinforce")]
    [InlineData("CALLING REINFORCEMENT", "Reinforce")]
    [InlineData("REQUESTING REINFORCEMENTS.", "Reinforce")]
    [InlineData("CALLING REINFORCEMENT PODS", "Reinforcement Pods")]
    [InlineData("CALLING RESUPPLIES", "Resupply")]
    [InlineData("CALLING ORBITAL NAPALM STRIKE", "Orbital Napalm Barrage")]
    public void Match_CommonSpokenPluralsAndSynonyms_MatchesCorrectly(string transcript, string expectedName)
    {
        var matcher = new CommandMatcher();
        var result = matcher.Match(transcript, DefaultWakePhrases, SampleCommands, 0.78);
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(expectedName, result.MatchedCommand?.Name);
    }
}
