using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using IOPath = System.IO.Path;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using RiskOfOptions;
using RiskOfOptions.OptionConfigs;
using RiskOfOptions.Options;
using RoR2;
using UnityEngine;
using UnityEngine.Networking;

namespace ShareSuiteSettings
{
    /// <summary>
    /// Puts ShareSuite's settings into the in-game settings menu, adds a choice per item tier and one
    /// for all of ShareSuite for runs with Artifact of Command, and tells every player in chat what a
    /// run shares. Everything goes
    /// through ShareSuite's own config entries, by name; none of ShareSuite's code is touched.
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency(ShareSuiteGuid)]
    [BepInDependency(RiskOfOptions.PluginInfo.PLUGIN_GUID)]
    [BepInDependency(ShareSuiteRows.InLobbyConfigGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "isimp.ShareSuiteSettings";
        public const string Name = "Unofficial ShareSuite Settings";
        public const string Version = "0.1.0";

        private const string ShareSuiteGuid = "com.funkfrog_sipondo.sharesuite";
        private const string CommandSection = "In Command runs";
        private const string ChatSection = "Chat";

        private ConfigFile shareSuiteConfig;
        private string shareSuiteName;
        private BepInEx.PluginInfo shareSuiteInfo;
        private readonly Dictionary<SettingKey, ConfigEntry<CommandChoice>> commandChoices = new Dictionary<SettingKey, ConfigEntry<CommandChoice>>();
        private ConfigEntry<bool> lobbyLine, runLine;

        private readonly RunOverride run = new RunOverride();
        private readonly LobbyAnnouncer lobby = new LobbyAnnouncer();
        private ConfigStore store;
        private bool runLinePending;
        private Coroutine pendingEnd;

        private void Awake()
        {
            if (!Chainloader.PluginInfos.TryGetValue(ShareSuiteGuid, out var shareSuite) || shareSuite.Instance == null)
            {
                Logger.LogError("ShareSuite isn't loaded; nothing to show or change.");
                return;
            }
            shareSuiteInfo = shareSuite;
            shareSuiteConfig = shareSuite.Instance.Config;
            shareSuiteName = shareSuite.Metadata.Name;
            store = new ConfigStore(shareSuiteConfig);

            BindOwnSettings();
            try
            {
                BuildPage(shareSuite);
            }
            catch (Exception e)
            {
                // The page is a convenience; the Command choices and chat lines work without it.
                Logger.LogError("Couldn't build ShareSuite's settings page: " + e);
            }

            shareSuiteConfig.SettingChanged += OnShareSuiteSettingChanged;
            Run.onRunStartGlobal += OnRunStart;
            Run.onRunDestroyGlobal += OnRunEnd;
            Stage.onStageStartGlobal += OnStageStart;
            PreGameController.onPreGameControllerSetRuleBookGlobal += OnLobbyRulesChanged;
            RoR2Application.onLoad += AddLobbyPanel;
        }

        private void OnDestroy()
        {
            run.End();
            if (shareSuiteConfig != null) shareSuiteConfig.SettingChanged -= OnShareSuiteSettingChanged;
            Run.onRunStartGlobal -= OnRunStart;
            Run.onRunDestroyGlobal -= OnRunEnd;
            Stage.onStageStartGlobal -= OnStageStart;
            PreGameController.onPreGameControllerSetRuleBookGlobal -= OnLobbyRulesChanged;
            RoR2Application.onLoad -= AddLobbyPanel;
        }

        // ---- Settings ----

        private void BindOwnSettings()
        {
            foreach (var entry in ShareSuiteEntries())
            {
                var key = KeyOf(entry);
                if (!ShareSuiteRows.HasCommandChoice(key, KindOf(entry))) continue;
                string what = key == ShareSuiteRows.ModEnabled
                    ? "All of ShareSuite in runs with Artifact of Command. Off turns ShareSuite off for those runs, money sharing included, "
                      + "and the choices below then change nothing; On turns it on even when ShareSuite's own setting is off. Unchanged keeps ShareSuite's own setting; "
                    : $"ShareSuite's {key.Key} in runs with Artifact of Command. Unchanged keeps ShareSuite's own setting; ";
                commandChoices[key] = Config.Bind(CommandSection, ShareSuiteRows.CommandLabel(key), CommandChoice.Unchanged,
                    what + "On and Off set it for those runs only and are never saved into ShareSuite's file. Only the host's setting counts.");
            }

            lobbyLine = Config.Bind(ChatSection, "Lobby line", true,
                "When Artifact of Command is switched on in the lobby, the host's game tells every player what the Command choices change.");
            runLine = Config.Bind(ChatSection, "Run start line", true,
                "Once a multiplayer run has started, the host's game tells every player what the run shares.");
        }

        // ShareSuite's entries in the order ShareSuite made them.
        private List<ConfigEntryBase> ShareSuiteEntries() => shareSuiteConfig.Keys.Select(k => shareSuiteConfig[k]).ToList();

        private static SettingKey KeyOf(ConfigEntryBase entry) => new SettingKey(entry.Definition.Section, entry.Definition.Key);

        private static SettingKind KindOf(ConfigEntryBase entry)
        {
            var type = entry.SettingType;
            if (type == typeof(bool)) return SettingKind.Toggle;
            if (type == typeof(int)) return SettingKind.Number;
            if (type == typeof(double) || type == typeof(float)) return SettingKind.Decimal;
            if (type == typeof(string)) return SettingKind.Text;
            return SettingKind.Other;
        }

        // ---- The settings page ----

        // The page the rows go on: ShareSuite's, or this mod's own when ShareSuite builds one itself.
        private string pageGuid, pageName;

        private void BuildPage(BepInEx.PluginInfo shareSuite)
        {
            if (ShareSuiteRows.ShareSuiteHasOwnPage(shareSuite.Dependencies.Select(d => d.DependencyGUID)))
            {
                pageGuid = Guid;
                pageName = Name;
                AddCommandRows();
                AddChatRows();
                ModSettingsManager.SetModDescription(
                    "A choice per item tier, and one for all of ShareSuite, for runs with Artifact of Command, and chat lines telling every player what a run shares. "
                    + "ShareSuite's own settings are on ShareSuite's page.",
                    Guid, Name);
                Logger.LogInfo($"Settings page: ShareSuite has its own; {commandChoices.Count} Command choices on this mod's page.");
                return;
            }

            pageGuid = ShareSuiteGuid;
            pageName = shareSuiteName;
            var rows = ShareSuiteEntries().Where(e => ShareSuiteRows.OnPage(KeyOf(e), KindOf(e))).ToList();

            // Risk of Options lists categories in the order they first appear: sharing first, then
            // what Command runs do to it, then ShareSuite's other sections, then the chat lines.
            foreach (var entry in rows.Where(e => e.Definition.Section == ShareSuiteRows.SharingSection)) AddShareSuiteRow(entry);
            AddCommandRows();
            foreach (var entry in rows.Where(e => e.Definition.Section != ShareSuiteRows.SharingSection)) AddShareSuiteRow(entry);
            AddChatRows();

            ModSettingsManager.SetModDescription(
                "Share items, money and equipment with your party. Unofficial ShareSuite Settings shows these settings here, adds a choice per item tier "
                + "and one for all of ShareSuite for runs with Artifact of Command, and can tell every player in chat what a run shares.",
                ShareSuiteGuid, shareSuiteName);
            var icon = LoadPackageIcon(shareSuite.Location);
            if (icon != null) ModSettingsManager.SetModIcon(icon, ShareSuiteGuid, shareSuiteName);
            Logger.LogInfo($"Settings page: {rows.Count} ShareSuite settings, {commandChoices.Count} Command choices.");
        }

        private void AddCommandRows()
        {
            foreach (var choice in commandChoices)
            {
                AddRow(new ChoiceOption(choice.Value, new ChoiceConfig
                {
                    name = ShareSuiteRows.CommandLabel(choice.Key),
                    description = choice.Value.Description.Description,
                }));
            }
        }

        private void AddChatRows()
        {
            AddRow(new CheckBoxOption(lobbyLine));
            AddRow(new CheckBoxOption(runLine));
        }

        // The category stays ShareSuite's section name: OptionGenerator looks a setting up by it and
        // adds only those it doesn't find, so the two never show a setting twice.
        private void AddShareSuiteRow(ConfigEntryBase entry)
        {
            var key = KeyOf(entry);
            string name = ShareSuiteRows.Label(key.Key);
            string description = entry.Description?.Description ?? "";
            switch (entry)
            {
                case ConfigEntry<bool> toggle:
                    AddRow(new CheckBoxOption(toggle, new CheckBoxConfig
                    {
                        name = name,
                        description = description,
                        checkIfDisabled = () => run.Covers(key),
                    }));
                    break;
                case ConfigEntry<int> number:
                    AddRow(new IntFieldOption(number, new IntFieldConfig { name = name, description = description }));
                    break;
                case ConfigEntry<float> single:
                    AddRow(new FloatFieldOption(single, new FloatFieldConfig { name = name, description = description }));
                    break;
                case ConfigEntry<double> wide:
                    AddRow(new FloatFieldOption(DecimalField(wide), new FloatFieldConfig { name = name, description = description }));
                    break;
                case ConfigEntry<string> text:
                    AddRow(new StringInputFieldOption(text, new InputFieldConfig
                    {
                        name = name,
                        description = description,
                        submitOn = InputFieldConfig.SubmitEnum.OnExitOrSubmit,
                    }));
                    break;
                default:
                    break;
            }
        }

        private void AddRow(BaseOption option) => ModSettingsManager.AddOption(option, pageGuid, pageName);

        private ConfigFile decimalFields;
        private readonly Dictionary<ConfigDefinition, ConfigEntry<float>> decimalStandIns = new Dictionary<ConfigDefinition, ConfigEntry<float>>();

        /// <summary>
        /// Neither the settings menu nor InLobbyConfig has a field for a double. A float entry of the
        /// same name, kept in memory and never saved, stands in for it and passes every change both
        /// ways. Both share the one stand-in.
        /// </summary>
        private ConfigEntry<float> DecimalField(ConfigEntry<double> setting)
        {
            if (decimalStandIns.TryGetValue(setting.Definition, out var known)) return known;
            decimalFields ??= new ConfigFile(IOPath.Combine(Paths.ConfigPath, Guid + ".decimal-fields.cfg"), false) { SaveOnConfigSet = false };
            var field = decimalFields.Bind(setting.Definition, (float)(double)setting.DefaultValue, setting.Description);
            decimalStandIns[setting.Definition] = field;
            field.Value = (float)setting.Value;
            field.SettingChanged += (_, __) =>
            {
                if (Math.Abs(field.Value - setting.Value) > 1e-6) setting.Value = field.Value;
            };
            setting.SettingChanged += (_, __) => field.Value = (float)setting.Value;
            return field;
        }

        // ---- InLobbyConfig's lobby panel ----

        // Once every mod has loaded, so a ShareSuite listing itself is already in InLobbyConfig's list.
        private void AddLobbyPanel()
        {
            try
            {
                var panel = LobbyPanel.Find();
                if (panel == null) return;

                bool own = ShareSuiteRows.ShareSuiteHasOwnLobbyPanel(
                    shareSuiteInfo.Dependencies.Select(d => d.DependencyGUID), panel.ListedNames(), shareSuiteName);
                var rows = own ? new List<ConfigEntryBase>()
                               : ShareSuiteEntries().Where(e => ShareSuiteRows.OnPage(KeyOf(e), KindOf(e))).ToList();
                var sections = ShareSuiteRows.SectionOrder(rows.Select(e => e.Definition.Section), CommandSection, ChatSection)
                    .Select(section => new KeyValuePair<string, List<LobbyRow>>(section, LobbyRows(section, rows)))
                    .ToList();

                foreach (var row in panel.Add(own ? Name : shareSuiteName, sections))
                    Logger.LogWarning($"Lobby panel: no field for {row.Entry.Definition}; left out.");
                Logger.LogInfo(own
                    ? $"Lobby panel: ShareSuite has its own; {commandChoices.Count} Command choices under {Name}."
                    : $"Lobby panel: {rows.Count} ShareSuite settings, {commandChoices.Count} Command choices.");
            }
            catch (Exception e)
            {
                // The lobby panel is a convenience beside the settings page.
                Logger.LogWarning("Couldn't add the lobby panel to InLobbyConfig: " + e);
            }
        }

        private List<LobbyRow> LobbyRows(string section, List<ConfigEntryBase> shareSuiteRows)
        {
            if (section == CommandSection)
                return commandChoices.Select(c => new LobbyRow(c.Value, ShareSuiteRows.CommandLabel(c.Key), c.Value.Description.Description)).ToList();
            if (section == ChatSection)
                return new[] { lobbyLine, runLine }.Select(e => new LobbyRow(e, e.Definition.Key, e.Description.Description)).ToList();
            return shareSuiteRows.Where(e => e.Definition.Section == section)
                .Select(e => new LobbyRow(e is ConfigEntry<double> wide ? DecimalField(wide) : e,
                                          ShareSuiteRows.Label(e.Definition.Key), e.Description?.Description ?? ""))
                .ToList();
        }

        // A Thunderstore package keeps its icon next to the folder holding the DLL.
        private Sprite LoadPackageIcon(string dllPath)
        {
            try
            {
                var folder = IOPath.GetDirectoryName(dllPath);
                for (int up = 0; up < 2 && folder != null; up++, folder = IOPath.GetDirectoryName(folder))
                {
                    var path = IOPath.Combine(folder, "icon.png");
                    if (!File.Exists(path)) continue;
                    var texture = new Texture2D(2, 2);
                    if (!texture.LoadImage(File.ReadAllBytes(path))) return null;
                    return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                }
            }
            catch (Exception e)
            {
                Logger.LogWarning("Couldn't load ShareSuite's icon: " + e.Message);
            }
            return null;
        }

        // ---- Runs ----

        private Dictionary<SettingKey, bool> PlanFor(bool commandOn)
            => RunPlan.Changes(NetworkServer.active, commandOn,
                commandChoices.ToDictionary(c => c.Key, c => c.Value.Value),
                key => store.TryGet(key, out bool value) ? value : (bool?)null);

        // Run.Start applies the lobby's rulebook (artifacts included) before onRunStartGlobal fires.
        private void OnRunStart(Run started)
        {
            StopPendingEnd();
            lobby.Reset();
            runLinePending = false;
            if (!NetworkServer.active) return;

            bool commandOn = IsCommandEnabled();
            var changes = PlanFor(commandOn);
            foreach (var key in run.Start(changes, store))
                Logger.LogWarning($"ShareSuite has no setting {key}; this run leaves it alone.");
            if (run.Active)
                Logger.LogInfo("Command run: " + string.Join(", ", changes.Where(c => run.Covers(c.Key)).Select(c => $"{c.Key.Key} {(c.Value ? "on" : "off")}")) + " for this run.");
            runLinePending = runLine.Value;
        }

        // The game fires the run's end before it removes the run's players; see RunOverride.CanEndNow.
        private void OnRunEnd(Run ended)
        {
            runLinePending = false;
            StopPendingEnd();
            if (run.Active) pendingEnd = StartCoroutine(EndOnceThePlayersAreGone());
        }

        private IEnumerator EndOnceThePlayersAreGone()
        {
            float waited = 0f;
            while (!RunOverride.CanEndNow(PlayerCharacterMasterController.instances.Count, waited))
            {
                yield return null;
                waited += Time.unscaledDeltaTime;
            }
            pendingEnd = null;
            run.End();
        }

        private void StopPendingEnd()
        {
            if (pendingEnd == null) return;
            StopCoroutine(pendingEnd);
            pendingEnd = null;
        }

        private void OnShareSuiteSettingChanged(object sender, SettingChangedEventArgs e)
            => run.SettingChanged(KeyOf(e.ChangedSetting));

        // Read once the run has applied the lobby's rules, artifacts included.
        private static bool IsCommandEnabled()
        {
            var artifacts = RunArtifactManager.instance;
            return artifacts != null
                   && artifacts.isActiveAndEnabled
                   && artifacts.IsArtifactEnabled(RoR2Content.Artifacts.commandArtifactDef);
        }

        // ---- Chat ----

        // Fires whenever the lobby's rules change (every vote, every artifact); only the host speaks.
        private void OnLobbyRulesChanged(PreGameController controller, RuleBook rules)
        {
            if (rules == null || !NetworkServer.active) return;
            bool commandOn = rules.GenerateArtifactMask().HasArtifact(RoR2Content.Artifacts.commandArtifactDef.artifactIndex);
            bool shareSuiteOn = !store.TryGet(ShareSuiteRows.ModEnabled, out bool enabled) || enabled;
            string line = lobby.Update(true, commandOn, PlanFor(commandOn), shareSuiteOn);
            if (line != null && lobbyLine.Value) Broadcast(line);
        }

        // The run line waits for the first stage's HUD and a short pause, so it doesn't arrive during
        // loading or the drop pod and go unseen.
        private void OnStageStart(Stage stage)
        {
            if (!runLinePending) return;
            runLinePending = false;
            StartCoroutine(PostRunLineWhenHudIsUp());
        }

        private IEnumerator PostRunLineWhenHudIsUp()
        {
            const float giveUpAfter = 60f;
            float waited = 0f;
            while (RoR2.UI.HUD.readOnlyInstanceList.Count == 0 && waited < giveUpAfter)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                waited += 0.5f;
            }
            yield return new WaitForSecondsRealtime(3f);
            if (!NetworkServer.active || Run.instance == null) yield break;

            bool on = store.TryGet(ShareSuiteRows.ModEnabled, out bool enabled) && enabled;
            bool multiplayer = PlayerCharacterMasterController.instances.Count > 1
                               || (store.TryGet(ShareSuiteRows.OverrideMultiplayerCheck, out bool forced) && forced);
            var sharing = ShareSuiteEntries().OfType<ConfigEntry<bool>>()
                .Select(e => new KeyValuePair<SettingKey, bool>(KeyOf(e), e.Value));
            string line = ChatLines.RunStart(on, multiplayer, sharing, turnedOffForRun: run.Covers(ShareSuiteRows.ModEnabled));
            if (line != null) Broadcast(line);
        }

        // A plain chat message from the server: every player reads it, with or without this mod.
        private static void Broadcast(string line)
            => Chat.SendBroadcastChat(new Chat.SimpleChatMessage { baseToken = "<style=cEvent>{0}</style>", paramTokens = new[] { line } });

        /// <summary>ShareSuite's on/off settings, read and written through its own config file.</summary>
        private sealed class ConfigStore : ISettingStore
        {
            private readonly ConfigFile file;

            public ConfigStore(ConfigFile file)
            {
                this.file = file;
            }

            public bool TryGet(SettingKey key, out bool value)
            {
                value = false;
                if (!file.TryGetEntry(new ConfigDefinition(key.Section, key.Key), out ConfigEntry<bool> entry)) return false;
                value = entry.Value;
                return true;
            }

            public void Write(SettingKey key, bool value)
            {
                if (file.TryGetEntry(new ConfigDefinition(key.Section, key.Key), out ConfigEntry<bool> entry)) entry.Value = value;
            }

            public bool SaveOnSet
            {
                get => file.SaveOnConfigSet;
                set => file.SaveOnConfigSet = value;
            }

            public void Save() => file.Save();
        }
    }
}
