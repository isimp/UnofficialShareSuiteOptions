using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ShareSuiteSettings
{
    /// <summary>What a Command run does with one of ShareSuite's settings.</summary>
    public enum CommandChoice
    {
        /// <summary>ShareSuite's own setting applies.</summary>
        Unchanged,
        /// <summary>On for runs with Artifact of Command, whatever ShareSuite's setting says.</summary>
        On,
        /// <summary>Off for runs with Artifact of Command, whatever ShareSuite's setting says.</summary>
        Off,
    }

    /// <summary>The kind of value a ShareSuite setting holds, as far as the settings page cares.</summary>
    public enum SettingKind
    {
        Toggle,
        Number,
        Decimal,
        Text,
        /// <summary>A type the settings menu has no control for.</summary>
        Other,
    }

    /// <summary>One of ShareSuite's settings, by its section and key in ShareSuite's config file.</summary>
    public readonly struct SettingKey : IEquatable<SettingKey>
    {
        public string Section { get; }
        public string Key { get; }

        public SettingKey(string section, string key)
        {
            Section = section;
            Key = key;
        }

        public bool Equals(SettingKey other) => string.Equals(Section, other.Section, StringComparison.Ordinal)
                                                && string.Equals(Key, other.Key, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is SettingKey other && Equals(other);

        public override int GetHashCode() => (Section ?? "").GetHashCode(StringComparison.Ordinal) * 31
                                             + (Key ?? "").GetHashCode(StringComparison.Ordinal);

        public override string ToString() => "[" + Section + "] " + Key;

        public static bool operator ==(SettingKey left, SettingKey right) => left.Equals(right);

        public static bool operator !=(SettingKey left, SettingKey right) => !left.Equals(right);
    }

    /// <summary>
    /// ShareSuite's on/off settings as a run sees them: the config file in the game, a stand-in in the
    /// tests. Saving is the config file's own: while <see cref="SaveOnSet"/> is off, a change stays in
    /// memory until <see cref="Save"/>.
    /// </summary>
    public interface ISettingStore
    {
        /// <returns>False when ShareSuite has no such setting.</returns>
        bool TryGet(SettingKey key, out bool value);

        void Write(SettingKey key, bool value);

        bool SaveOnSet { get; set; }

        void Save();
    }

    /// <summary>
    /// Which of ShareSuite's settings the page shows and which get a choice for Command runs. Both are
    /// read off ShareSuite's setting names, so a setting or item tier ShareSuite adds later shows up
    /// without an update of this mod.
    /// </summary>
    public static class ShareSuiteRows
    {
        private const string Shared = "Shared";
        private const string ItemsShared = "ItemsShared";

        /// <summary>ShareSuite's section holding what is shared.</summary>
        public const string SharingSection = "Settings";

        /// <summary>Test and diagnosis switches, not settings for players.</summary>
        public const string DebugSection = "Debug";

        public static readonly SettingKey ModEnabled = new SettingKey(SharingSection, "ModEnabled");
        public static readonly SettingKey Money = new SettingKey(SharingSection, "MoneyShared");
        public static readonly SettingKey OverrideMultiplayerCheck = new SettingKey(DebugSection, "OverrideMultiplayerCheck");

        // Lowers the Sacrifice drop chance by the player count, which a per-player loot mod may already do.
        public static readonly SettingKey SacrificeFix = new SettingKey("Balance", "SacrificeFixEnabled");

        /// <summary>Risk of Options' plugin id.</summary>
        public const string RiskOfOptionsGuid = "com.rune580.riskofoptions";

        /// <summary>
        /// Whether ShareSuite builds a settings page of its own. A mod adding Risk of Options settings
        /// has to declare Risk of Options as a dependency, so that declaration is the sign; ShareSuite's
        /// rows are then its own, and only the Command and chat rows remain to show.
        /// </summary>
        /// <param name="shareSuiteDependencies">The plugin ids ShareSuite declares as dependencies.</param>
        public static bool ShareSuiteHasOwnPage(IEnumerable<string> shareSuiteDependencies)
            => shareSuiteDependencies != null
               && shareSuiteDependencies.Any(d => string.Equals(d, RiskOfOptionsGuid, StringComparison.Ordinal));

        /// <summary>InLobbyConfig's plugin id.</summary>
        public const string InLobbyConfigGuid = "com.KingEnderBrine.InLobbyConfig";

        /// <summary>
        /// Whether ShareSuite puts its settings into InLobbyConfig's lobby panel itself: it declares
        /// InLobbyConfig as a dependency, or InLobbyConfig already lists an entry under ShareSuite's
        /// name once every mod has loaded. Only the Command and chat rows then remain to list.
        /// </summary>
        /// <param name="shareSuiteDependencies">The plugin ids ShareSuite declares as dependencies.</param>
        /// <param name="panelNames">The names InLobbyConfig lists so far.</param>
        /// <param name="shareSuiteName">ShareSuite's plugin name.</param>
        public static bool ShareSuiteHasOwnLobbyPanel(IEnumerable<string> shareSuiteDependencies, IEnumerable<string> panelNames, string shareSuiteName)
            => (shareSuiteDependencies != null
                && shareSuiteDependencies.Any(d => string.Equals(d, InLobbyConfigGuid, StringComparison.Ordinal)))
               || (panelNames != null && !string.IsNullOrEmpty(shareSuiteName)
                   && panelNames.Any(n => string.Equals(n, shareSuiteName, StringComparison.OrdinalIgnoreCase)));

        /// <summary>
        /// The sections in the settings page's order: what is shared, then what Command runs do to
        /// it, then ShareSuite's other sections as they first appear, then the chat lines.
        /// </summary>
        /// <param name="shareSuiteSections">The section of every ShareSuite row listed, in ShareSuite's order.</param>
        /// <param name="commandSection">This mod's section of Command choices.</param>
        /// <param name="chatSection">This mod's section of chat switches.</param>
        public static IReadOnlyList<string> SectionOrder(IEnumerable<string> shareSuiteSections, string commandSection, string chatSection)
        {
            var seen = (shareSuiteSections ?? Enumerable.Empty<string>()).Distinct(StringComparer.Ordinal).ToList();
            var order = new List<string>();
            if (seen.Contains(SharingSection, StringComparer.Ordinal)) order.Add(SharingSection);
            order.Add(commandSection);
            order.AddRange(seen.Where(s => !string.Equals(s, SharingSection, StringComparison.Ordinal)));
            order.Add(chatSection);
            return order;
        }

        public static bool OnPage(SettingKey key, SettingKind kind)
            => kind != SettingKind.Other && !string.Equals(key.Section, DebugSection, StringComparison.Ordinal);

        /// <summary>Money, equipment and every item tier: the settings saying what is shared.</summary>
        public static bool IsSharing(SettingKey key)
            => string.Equals(key.Section, SharingSection, StringComparison.Ordinal)
               && key.Key != null && key.Key.Length > Shared.Length
               && key.Key.EndsWith(Shared, StringComparison.Ordinal);

        /// <summary>
        /// Item tiers, equipment and the Sacrifice fix: what Command's essences hand out and how often
        /// they drop. Money doesn't come from Command, so it keeps ShareSuite's setting. ShareSuite as a
        /// whole gets one too, for groups who want none of it in Command runs.
        /// </summary>
        public static bool HasCommandChoice(SettingKey key, SettingKind kind)
            => kind == SettingKind.Toggle && ((IsSharing(key) && key != Money) || key == SacrificeFix || key == ModEnabled);

        /// <summary>A setting's key as the page shows it: "WhiteItemsShared" reads "White items shared".</summary>
        public static string Label(string key)
        {
            if (string.IsNullOrEmpty(key)) return key;
            var text = new StringBuilder(key.Length + 8);
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                bool wordStart = i > 0 && char.IsUpper(c)
                                 && (char.IsLower(key[i - 1]) || (i + 1 < key.Length && char.IsLower(key[i + 1])));
                if (wordStart) text.Append(' ');
                text.Append(i == 0 ? char.ToUpperInvariant(c) : wordStart ? char.ToLowerInvariant(c) : c);
            }
            return text.ToString();
        }

        /// <summary>A Command choice's row name: the setting's, except ShareSuite's on/off switch.</summary>
        public static string CommandLabel(SettingKey key) => key == ModEnabled ? "All of ShareSuite" : Label(key.Key);

        /// <summary>What a sharing setting is about, for chat: "white" for white items, "money", "equipment".</summary>
        public static string Noun(SettingKey key)
        {
            string stem = IsItemTier(key) ? key.Key.Substring(0, key.Key.Length - ItemsShared.Length)
                                          : key.Key.Substring(0, key.Key.Length - Shared.Length);
            return Label(stem).ToLowerInvariant();
        }

        public static bool IsItemTier(SettingKey key)
            => IsSharing(key) && key.Key.Length > ItemsShared.Length && key.Key.EndsWith(ItemsShared, StringComparison.Ordinal);
    }

    public static class RunPlan
    {
        /// <summary>
        /// The settings a run starting now changes, with their values for the run. Only the host
        /// changes anything (ShareSuite shares on the host), and only with Artifact of Command on.
        /// A choice that matches ShareSuite's setting already is no change. A setting ShareSuite
        /// doesn't have stays in, so starting the run reports it.
        /// </summary>
        /// <param name="isHost">Whether this game is the host.</param>
        /// <param name="commandOn">Whether Artifact of Command is on for the run.</param>
        /// <param name="choices">The Command choice of every setting that has one.</param>
        /// <param name="current">ShareSuite's setting now, or null when it has no such setting.</param>
        public static Dictionary<SettingKey, bool> Changes(bool isHost, bool commandOn,
            IReadOnlyDictionary<SettingKey, CommandChoice> choices, Func<SettingKey, bool?> current)
        {
            var changes = new Dictionary<SettingKey, bool>();
            if (!isHost || !commandOn || choices == null || current == null) return changes;
            foreach (var choice in choices)
            {
                if (choice.Value == CommandChoice.Unchanged) continue;
                bool want = choice.Value == CommandChoice.On;
                if (current(choice.Key) == want) continue;
                changes[choice.Key] = want;
            }
            return changes;
        }
    }

    /// <summary>
    /// A run's changes to ShareSuite's settings. They live in memory only: saving stays off for the
    /// run, so ShareSuite's file always holds its own settings, even when the game stops mid-run.
    /// The run's end puts every changed setting back.
    /// </summary>
    public sealed class RunOverride
    {
        private ISettingStore store;
        private bool storeSavedOnSet;
        private bool writing;

        // ShareSuite's own value of each changed setting, and the run's value.
        private readonly Dictionary<SettingKey, bool> own = new Dictionary<SettingKey, bool>();
        private readonly Dictionary<SettingKey, bool> forRun = new Dictionary<SettingKey, bool>();

        /// <summary>The longest the run's end waits for the run's players to be gone, in seconds.</summary>
        public const float MaxEndWait = 10f;

        /// <summary>
        /// Whether the settings can go back now that the run is over. The game fires the run's end
        /// before it removes the run's player characters, and ShareSuite turning itself back on reads
        /// the player count: with the players still there it would set up as a multiplayer game's
        /// (its Gold Gat change among it), unlike after the game's own start. So the end waits until
        /// the players are gone, or <see cref="MaxEndWait"/> has passed.
        /// </summary>
        public static bool CanEndNow(int playerMasters, float waitedSeconds)
            => playerMasters == 0 || waitedSeconds >= MaxEndWait;

        public bool Active => store != null;

        /// <summary>Whether the run changed this setting, so the page shows it greyed out.</summary>
        public bool Covers(SettingKey key) => forRun.ContainsKey(key);

        /// <returns>The settings ShareSuite doesn't have; they are skipped.</returns>
        public IReadOnlyList<SettingKey> Start(IReadOnlyDictionary<SettingKey, bool> changes, ISettingStore settings)
        {
            End();
            var missing = new List<SettingKey>();
            if (changes == null || settings == null || changes.Count == 0) return missing;

            store = settings;
            storeSavedOnSet = settings.SaveOnSet;
            settings.SaveOnSet = false;
            writing = true;
            try
            {
                foreach (var change in changes)
                {
                    if (!settings.TryGet(change.Key, out bool value))
                    {
                        missing.Add(change.Key);
                        continue;
                    }
                    own[change.Key] = value;
                    forRun[change.Key] = change.Value;
                    settings.Write(change.Key, change.Value);
                }
            }
            finally
            {
                writing = false;
            }
            if (forRun.Count == 0) End();
            return missing;
        }

        /// <summary>
        /// One of ShareSuite's settings changed during the run, from the settings page or ShareSuite's
        /// console commands. A changed setting set to something else than the run's value keeps that
        /// value after the run. The change is saved, with ShareSuite's own values in place of the run's.
        /// </summary>
        public void SettingChanged(SettingKey key)
        {
            if (!Active || writing) return;
            if (forRun.TryGetValue(key, out bool runValue) && store.TryGet(key, out bool now) && now != runValue)
            {
                forRun.Remove(key);
                own.Remove(key);
            }
            SaveOwnValues();
        }

        public void End()
        {
            if (!Active) return;
            writing = true;
            try
            {
                foreach (var setting in own) store.Write(setting.Key, setting.Value);
                store.SaveOnSet = storeSavedOnSet;
                if (storeSavedOnSet) store.Save();
            }
            finally
            {
                writing = false;
                own.Clear();
                forRun.Clear();
                store = null;
            }
        }

        private void SaveOwnValues()
        {
            writing = true;
            try
            {
                foreach (var setting in own) store.Write(setting.Key, setting.Value);
                store.Save();
                foreach (var setting in forRun) store.Write(setting.Key, setting.Value);
            }
            finally
            {
                writing = false;
            }
        }
    }

    /// <summary>The chat lines every player in the run reads.</summary>
    public static class ChatLines
    {
        private const string Rest = "Everything else stays with whoever picks it up.";

        /// <summary>The run line when a Command choice turned all of ShareSuite off.</summary>
        public const string OffForCommandRun = "ShareSuite is off for this Command run: everything stays with whoever picks it up, money included.";

        /// <summary>
        /// What the run shares, once it has started. Nothing when someone plays alone, and nothing when
        /// ShareSuite is off by its own setting: ShareSuite shares nothing then. When the Command choice
        /// turned it off, the players are told, since their lobby otherwise shares.
        /// </summary>
        /// <param name="shareSuiteOn">ShareSuite's ModEnabled as the run uses it.</param>
        /// <param name="multiplayer">More than one player, or ShareSuite's multiplayer check overridden.</param>
        /// <param name="sharing">ShareSuite's sharing settings as the run uses them, in ShareSuite's order.</param>
        /// <param name="turnedOffForRun">Whether the run's Command choice turned ShareSuite off.</param>
        public static string RunStart(bool shareSuiteOn, bool multiplayer, IEnumerable<KeyValuePair<SettingKey, bool>> sharing, bool turnedOffForRun = false)
        {
            if (!multiplayer) return null;
            if (!shareSuiteOn) return turnedOffForRun ? OffForCommandRun : null;
            if (sharing == null) return null;
            var on = sharing.Where(s => s.Value && ShareSuiteRows.IsSharing(s.Key)).Select(s => s.Key).ToList();
            var tiers = on.Where(ShareSuiteRows.IsItemTier).Select(ShareSuiteRows.Noun).ToList();
            var others = on.Where(k => !ShareSuiteRows.IsItemTier(k)).Select(ShareSuiteRows.Noun).ToList();

            if (tiers.Count == 0 && others.Count == 0) return "Nothing is shared this run: everything stays with whoever picks it up.";
            if (tiers.Count == 0) return "Shared this run: " + Join(others) + ". " + Rest;
            string line = "Shared this run: " + Join(tiers) + " items";
            if (others.Count > 0) line += ", plus " + Join(others);
            return line + ". " + Rest;
        }

        /// <summary>"white, green and boss items and equipment": item tiers first, then the rest.</summary>
        public static string Things(IEnumerable<SettingKey> keys)
        {
            var list = keys.ToList();
            var parts = new List<string>();
            var tiers = list.Where(ShareSuiteRows.IsItemTier).Select(ShareSuiteRows.Noun).ToList();
            if (tiers.Count > 0) parts.Add(Join(tiers) + " items");
            parts.AddRange(list.Where(k => !ShareSuiteRows.IsItemTier(k)).Select(ShareSuiteRows.Noun));
            return Join(parts);
        }

        public static string Join(IList<string> words)
        {
            if (words == null || words.Count == 0) return "";
            if (words.Count == 1) return words[0];
            return string.Join(", ", words.Take(words.Count - 1)) + " and " + words[words.Count - 1];
        }
    }

    /// <summary>
    /// Decides the host's lobby line. The lobby's rules change many times (every vote, every
    /// artifact), so a line is posted only when Artifact of Command flips, and only when the Command
    /// choices change what is shared.
    /// </summary>
    public sealed class LobbyAnnouncer
    {
        private bool? lastCommandOn;
        private bool announcedOn;

        /// <param name="isHost">Only the host's copy speaks: its settings decide the run.</param>
        /// <param name="commandOn">Whether the lobby has Artifact of Command on.</param>
        /// <param name="changes">What a run started now would change (<see cref="RunPlan.Changes"/>).</param>
        /// <param name="shareSuiteOn">ShareSuite's own ModEnabled.</param>
        /// <returns>The line to post, or null.</returns>
        public string Update(bool isHost, bool commandOn, IReadOnlyDictionary<SettingKey, bool> changes, bool shareSuiteOn = true)
        {
            if (!isHost || lastCommandOn == commandOn) return null;
            lastCommandOn = commandOn;

            if (!commandOn)
            {
                if (!announcedOn) return null;
                announcedOn = false;
                return "Artifact of Command is off: this run shares what ShareSuite's settings say.";
            }

            changes ??= new Dictionary<SettingKey, bool>();
            bool switched = changes.TryGetValue(ShareSuiteRows.ModEnabled, out bool onForRun);
            if (!(switched ? onForRun : shareSuiteOn))
            {
                // ShareSuite off for the run, so the tier choices change nothing. Off by its own
                // setting is how this lobby always plays; only a Command choice turning it off is news.
                if (!switched) return null;
                announcedOn = true;
                return Head + "ShareSuite is off this run, so nothing is shared, money included.";
            }

            var sharing = changes.Where(c => ShareSuiteRows.IsSharing(c.Key)).ToList();
            string tiers = TierChanges(sharing.Where(c => c.Value).Select(c => c.Key).ToList(),
                                       sharing.Where(c => !c.Value).Select(c => c.Key).ToList(),
                                       switched ? "" : " this run");
            if (switched)
            {
                announcedOn = true;
                return Head + "ShareSuite is on this run" + (tiers == null ? "." : ", and " + tiers);
            }
            if (tiers == null) return null;
            announcedOn = true;
            return Head + tiers;
        }

        private const string Head = "Artifact of Command is on: ";

        // "white items won't be shared this run." The run is left out where the line has named it.
        private static string TierChanges(List<SettingKey> willShare, List<SettingKey> wont, string when)
        {
            if (willShare.Count == 0 && wont.Count == 0) return null;
            if (wont.Count == 0) return ChatLines.Things(willShare) + " will be shared" + when + ".";
            if (willShare.Count == 0) return ChatLines.Things(wont) + " won't be shared" + when + ".";
            return ChatLines.Things(willShare) + " will be shared" + when + ", " + ChatLines.Things(wont) + " won't.";
        }

        /// <summary>Called when a run starts, so the next lobby announces again.</summary>
        public void Reset()
        {
            lastCommandOn = null;
            announcedOn = false;
        }
    }
}
