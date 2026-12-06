# Technical notes

## Reaching ShareSuite

Unofficial ShareSuite Options never touches ShareSuite's code. It takes ShareSuite's `ConfigFile` from its plugin instance (GUID `com.funkfrog_sipondo.sharesuite`) and reads and writes its entries by section and key, the names every user's `com.funkfrog_sipondo.sharesuite.cfg` holds. ShareSuite reads each of these entries through `.Value` at the moment it needs it (a pickup, a money gain, a drop chance), and rebuilds its blacklists on `SettingChanged`, so a change takes effect at once.

Which entries appear where follows from their names alone, in `src/SharingRules.cs` (`ShareSuiteRows`):

| Rule | Entries |
|---|---|
| On the page | Every entry of type `bool`, `int`, `float`, `double` or `string` outside the `[Debug]` section. `NetworkMessageType` is a `short` and stays off. |
| Sharing | Entries of `[Settings]` whose key ends in `Shared`: money, equipment and each item tier. |
| Command choice | `[Settings] ModEnabled` (row *All of ShareSuite*), the sharing entries except `MoneyShared`, plus `[Balance] SacrificeFixEnabled`. |

A setting or item tier ShareSuite adds later therefore shows up on the page, and gets a Command choice if it is a sharing entry, without a new version of this mod. A renamed or removed entry drops off the page; a Command choice for it is logged as missing at run start and skipped.

## The settings page

The rows are Risk of Options options registered under ShareSuite's GUID and name, so they form ShareSuite's page. Each keeps ShareSuite's section as its category: OptionGenerator, when installed, looks an entry up in the category named after its section and adds only those it doesn't find, so the two fill one page without doubles. The order is `[Settings]`, then *In Command runs* (this mod's entries), then ShareSuite's other sections, then *Chat*. Labels split the key into words (`WhiteItemsShared` reads *White items shared*); descriptions are ShareSuite's.

Risk of Options has no field for a `double`. Each of ShareSuite's `double` entries gets a `float` stand-in of the same name in a `ConfigFile` that never saves (`SaveOnConfigSet` off, never written), and every change passes both ways. The page icon is the `icon.png` of ShareSuite's package folder, when present.

If ShareSuite itself declares a dependency on Risk of Options (`ShareSuiteRows.ShareSuiteHasOwnPage`, checked against the `BepInDependency` list of ShareSuite's plugin info), it is taken to build its own page. Then none of ShareSuite's rows, its description or icon are registered; the *In Command runs* and *Chat* rows go under this mod's own GUID and name instead, so the two pages never fight over the same entries.

## The lobby panel

When InLobbyConfig (`com.KingEnderBrine.InLobbyConfig`, a soft dependency) is loaded, `RoR2Application.onLoad` lists the same rows in its lobby panel (`src/LobbyPanel.cs`). InLobbyConfig publishes no license, so no copy of it is compiled against: it is reached by reflection through its public API only, `ModConfigEntry` (`DisplayName`, `SectionFields`), `ModConfigCatalog.Add` and `ReadonlyList`, and the constructors of `BooleanConfigField`, `IntConfigField`, `FloatConfigField`, `StringConfigField` and `EnumConfigField` that take a name and a tooltip text. The fields are built with those constructors rather than with `ConfigFieldUtilities.CreateFromBepInExConfigFile`, which names each row by its raw key and lists every entry, `[Debug]` included. Each field reads and sets the entry's `Value`, as the settings page does. The Command choices are enum entries and show as dropdowns; the `double` entries use the page's `float` stand-ins (one per entry, shared by both). Should InLobbyConfig's API change, the panel is left out with a warning in the log; the page and the runs are unaffected. The names follow InLobbyConfig 1.7.2's source.

The sections follow the page's order (`ShareSuiteRows.SectionOrder`). ShareSuite is taken to list itself (`ShareSuiteRows.ShareSuiteHasOwnLobbyPanel`) when it declares InLobbyConfig as a dependency, or when InLobbyConfig already lists an entry under ShareSuite's plugin name at `onLoad`, after every plugin's `Awake` and `Start`. Then only the *In Command runs* and *Chat* rows are listed, under this mod's name. A ShareSuite listing itself later than `onLoad` without declaring the dependency would show up twice.

The panel exists in the lobby only, so it never meets a Command run's values. InLobbyConfig shows every player their own settings; only the host's count for a run.

## A Command run

On the host (`NetworkServer.active`), `Run.onRunStartGlobal` checks Artifact of Command with `RunArtifactManager.IsArtifactEnabled(RoR2Content.Artifacts.commandArtifactDef)`. `RunPlan.Changes` turns every choice set to *On* or *Off* that differs from ShareSuite's current value into a change. `RunOverride.Start` then turns ShareSuite's `SaveOnConfigSet` off, notes each entry's value and writes the run's value.

While the run lasts, nothing of it reaches ShareSuite's file. When any of ShareSuite's entries changes (the page, its `ss_` console commands), `RunOverride.SettingChanged` writes ShareSuite's own values back in memory, saves the file and puts the run's values back, so the file only ever holds ShareSuite's own settings. A changed entry set to something else than the run's value is dropped from the run and keeps the new value.

ShareSuite hooks the game only while `ModEnabled` is true: its `SettingChanged` handler (`ReloadHooks`) removes every hook when it turns false and adds them back when it turns true, as its `ss_Enabled` command does. `Run.Start` raises `onRunStartGlobal` before the first stage is set up, so a Command run with *All of ShareSuite* off runs entirely without ShareSuite's hooks, its money sync in `Update` included. Adding the hooks back reads the player count (`GeneralHooks.IsMultiplayer`) for ShareSuite's Gold Gat change, and `Run.OnDestroy` raises `onRunDestroyGlobal` before it destroys the run's masters. So the run's end waits until `PlayerCharacterMasterController.instances` is empty, at most `RunOverride.MaxEndWait` seconds (`RunOverride.CanEndNow`), and ShareSuite comes back as after the game's own start. A run starting meanwhile ends the old override first.

ShareSuite's `ss_` commands set an entry's `Value` and nothing else; without an argument they print the value, which during a Command run is the run's. `ConfigEntry.Value` raises no event when the new value equals the current one, so a command that sets a held entry to the run's own value is indistinguishable from no command: it holds for the run, and the entry's own value returns at the end. The requirement tests use a fake config file that behaves like BepInEx here, and cover commands outside a run, commands on other entries and on held entries during one, and this case. The page greys out exactly the entries the run holds (`checkIfDisabled`).

`Run.onRunDestroyGlobal`, and the plugin's `OnDestroy` when the game closes, call `RunOverride.End`: every held entry gets its own value back, `SaveOnConfigSet` returns to what it was, and the file is saved if it was saving before. If the game stops without either, the file still holds ShareSuite's own settings.

Mods that read ShareSuite's entries once at start and keep the values see ShareSuite's own settings during a Command run, not the run's.

## Chat lines

Both lines are `Chat.SimpleChatMessage`s sent with `Chat.SendBroadcastChat` by the host, so every player's game shows them without this mod. `PreGameController.onPreGameControllerSetRuleBookGlobal` fires on every rule change in the lobby; `LobbyAnnouncer` posts only when Artifact of Command flips and the Command choices change what is shared, and the line for switching it off only after one for switching it on. The run line waits for the first stage's HUD and three seconds, and is skipped when ShareSuite is off by its own setting or only one player is in the run; when the run's Command choice turned it off, the line says so (ShareSuite's own multiplayer check, including its `OverrideMultiplayerCheck`).

## Building

`GameReferences.props` finds the game (`Ror2Dir`, `ROR2_DIR` or the default Steam path) and a BepInEx profile (`ProfileDir`, default Gale profile *Default*), and the build deploys into that profile. `dotnet build -c Release -p:LibsDir=lib` builds against the committed reference stubs instead and deploys nothing; CI does that. `tools/strip-references.ps1` writes the stubs: metadata only, every method body replaced, and only the part of the game the plugin uses (`docs/releasing.md` says how).

Risk of Options is compiled against the package its author publishes on NuGet (`Rune580.Mods.RiskOfRain2.RiskOfOptions`, version in `RiskOfOptionsVersion`), fetched with `PackageDownload` so that its own dependencies stay out of the build and nothing of it is shipped. Keep that version in step with the dependency in the release workflow.

`dotnet test tests/ShareSuiteOptions.Tests` runs the requirement tests of `src/SharingRules.cs`, which needs no game assemblies. `dotnet test tests/StubPruner.Tests` tests the tool that writes the stubs on small game libraries and plugins built with Roslyn; it needs no game either.
