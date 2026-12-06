using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ShareSuiteSettings.Tests
{
    /// <summary>
    /// What a host and the players in their lobby need from the mod, checked through the rules the
    /// plugin calls: the settings page, a Command run's changes and their undoing, and the chat lines.
    /// </summary>
    public class SharingRulesTests
    {
        private static readonly SettingKey Money = new SettingKey("Settings", "MoneyShared");
        private static readonly SettingKey White = new SettingKey("Settings", "WhiteItemsShared");
        private static readonly SettingKey Green = new SettingKey("Settings", "GreenItemsShared");
        private static readonly SettingKey Red = new SettingKey("Settings", "RedItemsShared");
        private static readonly SettingKey Boss = new SettingKey("Settings", "BossItemsShared");
        private static readonly SettingKey Equipment = new SettingKey("Settings", "EquipmentShared");
        private static readonly SettingKey SacrificeFix = new SettingKey("Balance", "SacrificeFixEnabled");
        private static readonly SettingKey ModEnabled = new SettingKey("Settings", "ModEnabled");

        /// <summary>
        /// Stands in for ShareSuite's config file: what is in memory, and what is on disk. Setting a value
        /// follows BepInEx's ConfigEntry: the value it already has changes nothing and tells nobody;
        /// any other value is stored, saved if the file saves on every change, and then announced.
        /// ShareSuite's console commands (ss_WhiteItemsShared and the rest) and the settings page both
        /// set values this way.
        /// </summary>
        private sealed class FakeShareSuiteConfig : ISettingStore
        {
            public readonly Dictionary<SettingKey, bool> Values = new Dictionary<SettingKey, bool>();
            public readonly Dictionary<SettingKey, bool> OnDisk = new Dictionary<SettingKey, bool>();
            public bool SaveOnSet { get; set; } = true;
            public event System.Action<SettingKey> Changed;

            /// <summary>What ShareSuite's console command for this setting does with a value.</summary>
            public void Command(SettingKey key, bool value) => Write(key, value);

            public FakeShareSuiteConfig(params (SettingKey key, bool value)[] values)
            {
                foreach (var (key, value) in values) Values[key] = value;
                Save();
            }

            public bool TryGet(SettingKey key, out bool value) => Values.TryGetValue(key, out value);

            public void Write(SettingKey key, bool value)
            {
                if (Values.TryGetValue(key, out bool old) && old == value) return;
                Values[key] = value;
                if (SaveOnSet) Save();
                Changed?.Invoke(key);
            }

            public void Save()
            {
                OnDisk.Clear();
                foreach (var pair in Values) OnDisk[pair.Key] = pair.Value;
            }
        }

        private static FakeShareSuiteConfig SharingEverythingCommon() => new FakeShareSuiteConfig(
            (Money, true), (White, true), (Green, true), (Red, false), (Boss, true), (Equipment, false), (SacrificeFix, true));

        private static Dictionary<SettingKey, CommandChoice> OwnEssencesCommandChoices() => new Dictionary<SettingKey, CommandChoice>
        {
            [White] = CommandChoice.Off,
            [Green] = CommandChoice.Off,
            [Red] = CommandChoice.Unchanged,
            [Boss] = CommandChoice.Off,
            [Equipment] = CommandChoice.Unchanged,
            [SacrificeFix] = CommandChoice.Off,
        };

        /// <summary>A run override listening to the config file, as the plugin wires it.</summary>
        private static RunOverride Watching(FakeShareSuiteConfig config)
        {
            var run = new RunOverride();
            config.Changed += run.SettingChanged;
            return run;
        }

        private static Dictionary<SettingKey, bool> Plan(FakeShareSuiteConfig config, bool isHost, bool commandOn,
            Dictionary<SettingKey, CommandChoice> choices)
            => RunPlan.Changes(isHost, commandOn, choices, key => config.TryGet(key, out bool v) ? v : (bool?)null);

        // ---- The settings page ----

        [Fact]
        public void EveryItemTierEquipmentAndShareSuiteAsAWholeGetACommandChoiceButMoneyDoesNot()
        {
            var keys = new[] { "ModEnabled", "MoneyShared", "WhiteItemsShared", "VoidItemsShared", "RentalItemsShared", "EquipmentShared", "RichMessagesEnabled" };
            var withChoice = keys.Where(k => ShareSuiteRows.HasCommandChoice(new SettingKey("Settings", k), SettingKind.Toggle)).ToArray();
            Assert.Equal(new[] { "ModEnabled", "WhiteItemsShared", "VoidItemsShared", "RentalItemsShared", "EquipmentShared" }, withChoice);
        }

        [Fact]
        public void TheCommandChoiceForAllOfShareSuiteSaysSo()
        {
            Assert.Equal("All of ShareSuite", ShareSuiteRows.CommandLabel(ModEnabled));
            Assert.Equal("White items shared", ShareSuiteRows.CommandLabel(White));
        }

        [Fact]
        public void ATierShareSuiteAddsLaterGetsACommandChoiceWithoutAnUpdateOfThisMod()
        {
            Assert.True(ShareSuiteRows.HasCommandChoice(new SettingKey("Settings", "ShinyItemsShared"), SettingKind.Toggle));
        }

        [Fact]
        public void TheSacrificeDropFixGetsACommandChoice()
        {
            Assert.True(ShareSuiteRows.HasCommandChoice(SacrificeFix, SettingKind.Toggle));
            Assert.False(ShareSuiteRows.HasCommandChoice(new SettingKey("Balance", "PrinterCauldronFix"), SettingKind.Toggle));
        }

        [Fact]
        public void DebugSettingsAndTheNetworkIdStayOffThePage()
        {
            Assert.False(ShareSuiteRows.OnPage(new SettingKey("Debug", "GodMode"), SettingKind.Toggle));
            Assert.False(ShareSuiteRows.OnPage(new SettingKey("Debug", "LastMessageSent"), SettingKind.Text));
            Assert.False(ShareSuiteRows.OnPage(new SettingKey("Settings", "NetworkMessageType"), SettingKind.Other));
        }

        [Fact]
        public void PlayerSettingsOfEveryEditableKindAreOnThePage()
        {
            Assert.True(ShareSuiteRows.OnPage(White, SettingKind.Toggle));
            Assert.True(ShareSuiteRows.OnPage(new SettingKey("Balance", "BossLootCredit"), SettingKind.Number));
            Assert.True(ShareSuiteRows.OnPage(new SettingKey("Settings", "MoneyScalar"), SettingKind.Decimal));
            Assert.True(ShareSuiteRows.OnPage(new SettingKey("Settings", "ItemBlacklist"), SettingKind.Text));
        }

        [Fact]
        public void PageRowsReadAsWordsNotAsConfigKeys()
        {
            Assert.Equal("White items shared", ShareSuiteRows.Label("WhiteItemsShared"));
            Assert.Equal("Sacrifice fix enabled", ShareSuiteRows.Label("SacrificeFixEnabled"));
            Assert.Equal("Drop blacklisted equipment on share", ShareSuiteRows.Label("DropBlacklistedEquipmentOnShare"));
        }

        // ---- A Command run ----

        [Fact]
        public void HostStartingACommandRunStopsSharingTheTiersSetToOff()
        {
            var config = SharingEverythingCommon();
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            Assert.False(config.Values[White]);
            Assert.False(config.Values[Green]);
            Assert.False(config.Values[Boss]);
            Assert.False(config.Values[SacrificeFix]);
        }

        [Fact]
        public void TiersLeftUnchangedKeepShareSuitesOwnSetting()
        {
            var config = SharingEverythingCommon();
            Watching(config).Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            Assert.True(config.Values[Money]);
            Assert.False(config.Values[Red]);
            Assert.False(config.Values[Equipment]);
        }

        [Fact]
        public void ARunWithoutCommandChangesNothing()
        {
            var config = SharingEverythingCommon();
            Assert.Empty(Plan(config, isHost: true, commandOn: false, OwnEssencesCommandChoices()));
        }

        [Fact]
        public void APlayerWhoIsNotHostingChangesNothing()
        {
            var config = SharingEverythingCommon();
            Assert.Empty(Plan(config, isHost: false, commandOn: true, OwnEssencesCommandChoices()));
        }

        [Fact]
        public void AChoiceThatMatchesShareSuiteAlreadyIsNoChange()
        {
            var config = SharingEverythingCommon();
            var choices = new Dictionary<SettingKey, CommandChoice> { [Red] = CommandChoice.Off, [White] = CommandChoice.On };
            Assert.Empty(Plan(config, isHost: true, commandOn: true, choices));
        }

        [Fact]
        public void ACommandRunsSharingIsNeverSavedToShareSuitesFile()
        {
            var config = SharingEverythingCommon();
            Watching(config).Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            Assert.True(config.OnDisk[White]);
            Assert.True(config.OnDisk[SacrificeFix]);
        }

        [Fact]
        public void WhenTheRunEndsShareSuitesOwnSettingsAreBackAndSavingWorksAgain()
        {
            var config = SharingEverythingCommon();
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            run.End();
            Assert.True(config.Values[White] && config.Values[Green] && config.Values[Boss] && config.Values[SacrificeFix]);
            Assert.True(config.SaveOnSet);
            Assert.False(run.Active);
        }

        [Fact]
        public void EditingAnotherSettingDuringTheRunSavesItWithoutTheCommandValues()
        {
            var config = SharingEverythingCommon();
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);

            config.Command(Money, false);

            Assert.False(config.OnDisk[Money]);
            Assert.True(config.OnDisk[White]);
            Assert.False(config.Values[White]);
        }

        [Fact]
        public void ChangingAChangedTierDuringTheRunKeepsTheNewValueForTheRestOfTheRunAndAfter()
        {
            var config = SharingEverythingCommon();
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);

            config.Command(White, true);
            Assert.True(config.Values[White]);
            Assert.False(run.Covers(White));

            config.Command(Green, false);
            Assert.True(run.Covers(Green));
            run.End();

            Assert.True(config.Values[White]);
            Assert.True(config.OnDisk[White]);
            Assert.False(run.Covers(White));
            Assert.True(config.Values[Green]);
        }

        [Fact]
        public void ThePageGreysOutExactlyTheRowsTheRunChanged()
        {
            var config = SharingEverythingCommon();
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            Assert.True(run.Covers(White));
            Assert.False(run.Covers(Red));
            run.End();
            Assert.False(run.Covers(White));
        }

        [Fact]
        public void ASettingShareSuiteNoLongerHasIsReportedAndSkipped()
        {
            var config = new FakeShareSuiteConfig((White, true), (Green, true));
            var gone = new SettingKey("Settings", "BossItemsShared");
            var changes = new Dictionary<SettingKey, bool> { [White] = false, [gone] = false };
            var missing = Watching(config).Start(changes, config);
            Assert.Equal(new[] { gone }, missing);
            Assert.False(config.Values[White]);
            Assert.False(config.Values.ContainsKey(gone));
        }

        [Fact]
        public void ASecondRunStartWithoutAnEndFirstPutsTheSettingsBack()
        {
            var config = SharingEverythingCommon();
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            run.Start(Plan(config, isHost: true, commandOn: false, OwnEssencesCommandChoices()), config);
            Assert.True(config.Values[White]);
            Assert.True(config.SaveOnSet);
        }

        [Fact]
        public void AConfigThatWasNotSavingOnEachChangeStaysThatWay()
        {
            var config = SharingEverythingCommon();
            config.SaveOnSet = false;
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            run.End();
            Assert.False(config.SaveOnSet);
        }

        [Fact]
        public void AShareSuiteCommandOutsideACommandRunWorksAndIsSavedAsWithoutThisMod()
        {
            var config = SharingEverythingCommon();
            Watching(config);
            config.Command(White, false);
            Assert.False(config.Values[White]);
            Assert.False(config.OnDisk[White]);
        }

        [Fact]
        public void AShareSuiteCommandForAnotherSettingDuringACommandRunTakesEffectAndIsSaved()
        {
            var config = SharingEverythingCommon();
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            config.Command(Red, true);
            Assert.True(config.Values[Red]);
            Assert.True(config.OnDisk[Red]);
            run.End();
            Assert.True(config.Values[Red]);
        }

        [Fact]
        public void AShareSuiteCommandAskingForAValueDuringACommandRunReadsWhatTheRunUses()
        {
            var config = SharingEverythingCommon();
            Watching(config).Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            Assert.True(config.TryGet(White, out bool white));
            Assert.False(white);
        }

        [Fact]
        public void AShareSuiteCommandRepeatingTheRunsOwnValueHoldsForTheRunOnly()
        {
            // BepInEx tells nobody when a setting gets the value it already has, so this command
            // can't be told apart from no command: after the run ShareSuite's own setting is back.
            var config = SharingEverythingCommon();
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            config.Command(White, false);
            run.End();
            Assert.True(config.Values[White]);
            Assert.True(config.OnDisk[White]);
        }

        [Fact]
        public void ShareSuitesOwnSettingsPageTakesOverItsRowsWhenShareSuiteHasOne()
        {
            Assert.True(ShareSuiteRows.ShareSuiteHasOwnPage(new[] { "com.bepis.r2api", "com.rune580.riskofoptions" }));
            Assert.False(ShareSuiteRows.ShareSuiteHasOwnPage(new[] { "com.bepis.r2api", "com.bepis.r2api.commandhelper" }));
            Assert.False(ShareSuiteRows.ShareSuiteHasOwnPage(null));
        }

        [Fact]
        public void ShareSuitesOwnLobbyPanelTakesOverItsRowsWhenShareSuiteHasOne()
        {
            // Declared as a dependency, or already listed by InLobbyConfig under ShareSuite's name.
            Assert.True(ShareSuiteRows.ShareSuiteHasOwnLobbyPanel(new[] { "com.bepis.r2api", "com.KingEnderBrine.InLobbyConfig" }, new string[0], "ShareSuite"));
            Assert.True(ShareSuiteRows.ShareSuiteHasOwnLobbyPanel(new[] { "com.bepis.r2api" }, new[] { "Some other mod", "ShareSuite" }, "ShareSuite"));
            Assert.False(ShareSuiteRows.ShareSuiteHasOwnLobbyPanel(new[] { "com.bepis.r2api" }, new[] { "Unofficial ShareSuite Settings" }, "ShareSuite"));
            Assert.False(ShareSuiteRows.ShareSuiteHasOwnLobbyPanel(null, null, "ShareSuite"));
        }

        [Fact]
        public void TheLobbyPanelKeepsTheSettingsPagesSectionOrder()
        {
            Assert.Equal(new[] { "Settings", "In Command runs", "Balance", "Chat" },
                ShareSuiteRows.SectionOrder(new[] { "Settings", "Balance", "Settings", "Balance" }, "In Command runs", "Chat"));
            Assert.Equal(new[] { "In Command runs", "Chat" },
                ShareSuiteRows.SectionOrder(new string[0], "In Command runs", "Chat"));
        }

        // ---- Chat lines ----

        private static IEnumerable<KeyValuePair<SettingKey, bool>> Sharing(FakeShareSuiteConfig config)
            => config.Values.Where(p => p.Key.Section == "Settings" && p.Key.Key.EndsWith("Shared", System.StringComparison.Ordinal));

        [Fact]
        public void EveryPlayerReadsWhatTheRunShares()
        {
            var config = SharingEverythingCommon();
            Assert.Equal("Shared this run: white, green and boss items, plus money. Everything else stays with whoever picks it up.",
                ChatLines.RunStart(shareSuiteOn: true, multiplayer: true, Sharing(config)));
        }

        [Fact]
        public void ACommandRunsLineShowsTheCommandSharing()
        {
            var config = SharingEverythingCommon();
            Watching(config).Start(Plan(config, isHost: true, commandOn: true, OwnEssencesCommandChoices()), config);
            Assert.Equal("Shared this run: money. Everything else stays with whoever picks it up.",
                ChatLines.RunStart(shareSuiteOn: true, multiplayer: true, Sharing(config)));
        }

        [Fact]
        public void ARunSharingNothingSaysSo()
        {
            var config = new FakeShareSuiteConfig((Money, false), (White, false));
            Assert.Equal("Nothing is shared this run: everything stays with whoever picks it up.",
                ChatLines.RunStart(shareSuiteOn: true, multiplayer: true, Sharing(config)));
        }

        [Fact]
        public void NoRunLineWhenShareSuiteIsOffOrSomeonePlaysAlone()
        {
            var config = SharingEverythingCommon();
            Assert.Null(ChatLines.RunStart(shareSuiteOn: false, multiplayer: true, Sharing(config)));
            Assert.Null(ChatLines.RunStart(shareSuiteOn: true, multiplayer: false, Sharing(config)));
        }

        [Fact]
        public void TheLobbyLearnsWhichTiersWontBeSharedWhenCommandIsSwitchedOn()
        {
            var config = SharingEverythingCommon();
            var lobby = new LobbyAnnouncer();
            Assert.Null(lobby.Update(isHost: true, commandOn: false, new Dictionary<SettingKey, bool>()));
            Assert.Equal("Artifact of Command is on: white, green and boss items won't be shared this run.",
                lobby.Update(isHost: true, commandOn: true, Plan(config, true, true, OwnEssencesCommandChoices())));
        }

        [Fact]
        public void TheLobbyLineNamesTiersThatWillBeSharedAndOnesThatWont()
        {
            var changes = new Dictionary<SettingKey, bool> { [Red] = true, [White] = false, [Equipment] = false, [SacrificeFix] = false };
            Assert.Equal("Artifact of Command is on: red items will be shared this run, white items and equipment won't.",
                new LobbyAnnouncer().Update(isHost: true, commandOn: true, changes));
        }

        [Fact]
        public void TheLobbyIsToldWhenCommandIsSwitchedOffAgain()
        {
            var config = SharingEverythingCommon();
            var lobby = new LobbyAnnouncer();
            lobby.Update(isHost: true, commandOn: true, Plan(config, true, true, OwnEssencesCommandChoices()));
            Assert.Equal("Artifact of Command is off: this run shares what ShareSuite's settings say.",
                lobby.Update(isHost: true, commandOn: false, new Dictionary<SettingKey, bool>()));
        }

        [Fact]
        public void OtherLobbyRuleChangesPostNothingNew()
        {
            var config = SharingEverythingCommon();
            var lobby = new LobbyAnnouncer();
            lobby.Update(isHost: true, commandOn: true, Plan(config, true, true, OwnEssencesCommandChoices()));
            Assert.Null(lobby.Update(isHost: true, commandOn: true, Plan(config, true, true, OwnEssencesCommandChoices())));
        }

        [Fact]
        public void NoLobbyLineWhenCommandChangesNoSharingOrForAPlayerWhoIsNotHosting()
        {
            var config = SharingEverythingCommon();
            Assert.Null(new LobbyAnnouncer().Update(isHost: true, commandOn: true, new Dictionary<SettingKey, bool> { [SacrificeFix] = false }));
            Assert.Null(new LobbyAnnouncer().Update(isHost: false, commandOn: true, Plan(config, true, true, OwnEssencesCommandChoices())));
            var lobby = new LobbyAnnouncer();
            lobby.Update(isHost: true, commandOn: true, new Dictionary<SettingKey, bool>());
            Assert.Null(lobby.Update(isHost: true, commandOn: false, new Dictionary<SettingKey, bool>()));
        }

        // ---- All of ShareSuite off for Command runs ----

        private static Dictionary<SettingKey, CommandChoice> ShareSuiteOffInCommandRuns() => new Dictionary<SettingKey, CommandChoice>
        {
            [ModEnabled] = CommandChoice.Off,
            [White] = CommandChoice.Off,
        };

        [Fact]
        public void AHostCanTurnAllOfShareSuiteOffForACommandRunAndBackAfterIt()
        {
            var config = SharingEverythingCommon();
            config.Values[ModEnabled] = true;
            var run = Watching(config);
            run.Start(Plan(config, isHost: true, commandOn: true, ShareSuiteOffInCommandRuns()), config);
            Assert.False(config.Values[ModEnabled]);
            Assert.True(run.Covers(ModEnabled));
            run.End();
            Assert.True(config.Values[ModEnabled]);
            Assert.True(config.OnDisk[ModEnabled]);
        }

        [Fact]
        public void TheLobbyLearnsShareSuiteIsOffForTheCommandRunMoneyIncluded()
        {
            var config = SharingEverythingCommon();
            config.Values[ModEnabled] = true;
            Assert.Equal("Artifact of Command is on: ShareSuite is off this run, so nothing is shared, money included.",
                new LobbyAnnouncer().Update(isHost: true, commandOn: true, Plan(config, true, true, ShareSuiteOffInCommandRuns())));
        }

        [Fact]
        public void TheLobbyLearnsShareSuiteIsOnForTheCommandRunWhenItIsOffOtherwise()
        {
            var changes = new Dictionary<SettingKey, bool> { [ModEnabled] = true, [White] = false };
            Assert.Equal("Artifact of Command is on: ShareSuite is on this run, and white items won't be shared.",
                new LobbyAnnouncer().Update(isHost: true, commandOn: true, changes, shareSuiteOn: false));
            Assert.Equal("Artifact of Command is on: ShareSuite is on this run.",
                new LobbyAnnouncer().Update(isHost: true, commandOn: true, new Dictionary<SettingKey, bool> { [ModEnabled] = true }, shareSuiteOn: false));
        }

        [Fact]
        public void NoLobbyLineAboutTiersWhileShareSuiteIsOffAndStaysOff()
        {
            var changes = new Dictionary<SettingKey, bool> { [White] = false };
            Assert.Null(new LobbyAnnouncer().Update(isHost: true, commandOn: true, changes, shareSuiteOn: false));
        }

        [Fact]
        public void EveryPlayerReadsThatShareSuiteIsOffForTheCommandRun()
        {
            var config = SharingEverythingCommon();
            Assert.Equal("ShareSuite is off for this Command run: everything stays with whoever picks it up, money included.",
                ChatLines.RunStart(shareSuiteOn: false, multiplayer: true, Sharing(config), turnedOffForRun: true));
            Assert.Null(ChatLines.RunStart(shareSuiteOn: false, multiplayer: false, Sharing(config), turnedOffForRun: true));
        }

        [Fact]
        public void ShareSuiteComesBackAfterTheRunOnlyOnceTheRunsPlayersAreGone()
        {
            // ShareSuite turning itself back on checks the player count; with the run's players still
            // there it would start as a multiplayer game's, unlike after the game's own start.
            Assert.False(RunOverride.CanEndNow(playerMasters: 2, waitedSeconds: 0f));
            Assert.True(RunOverride.CanEndNow(playerMasters: 0, waitedSeconds: 0f));
            Assert.True(RunOverride.CanEndNow(playerMasters: 2, waitedSeconds: RunOverride.MaxEndWait));
        }

        [Fact]
        public void TheNextLobbyAnnouncesAgainAfterARun()
        {
            var config = SharingEverythingCommon();
            var lobby = new LobbyAnnouncer();
            lobby.Update(isHost: true, commandOn: true, Plan(config, true, true, OwnEssencesCommandChoices()));
            lobby.Reset();
            Assert.NotNull(lobby.Update(isHost: true, commandOn: true, Plan(config, true, true, OwnEssencesCommandChoices())));
        }
    }
}
