# Releasing

Pushing builds the mod. Releasing is a manual workflow that creates a GitHub release and then publishes to [Thunderstore](https://thunderstore.io/c/riskofrain2/). The mod is published on Thunderstore only.

## One-time setup

The icon lives at `packaging/icon.png`: a 256x256 PNG, committed to the repository. The release workflow stops if it is missing or the wrong size.

Thunderstore needs a token stored as the repository secret `THUNDERSTORE_TOKEN`: on Thunderstore, Settings, Teams, your team, Service Accounts, Add service account. The token is shown once. The workflow checks for it before building.

## Cutting a release

1. Set the new version in `ShareSuiteOptions.csproj` (`<Version>`), `src/Plugin.cs` (`public const string Version`) and `packaging/manifest.json` (`version_number`). The workflow checks that all three agree.
2. Add a CHANGELOG entry. It ships in the package and appears on the mod pages.
3. Push, and wait for the Build workflow to pass.
4. Run the Release workflow from the Actions tab. It asks for the version (without `v`), optional release notes, the draft flag, whether to publish to Thunderstore after the GitHub release, the team and the categories.

The workflow then runs these steps in order:

| Step | |
|---|---|
| Version check | All three version sources match the input. |
| Icon check | `packaging/icon.png` exists. |
| Token check | `THUNDERSTORE_TOKEN` is set, when publishing. |
| Build | Against `lib/`, so no game install is needed. |
| Package | One zip with the manifest, icon, README, CHANGELOG, LICENSE and the DLL. The manifest lists BepInEx, ShareSuite and Risk of Options as dependencies (`THUNDERSTORE_DEPENDENCIES` in the workflow); InLobbyConfig is optional and not listed. |
| Package check | The zip against Thunderstore's rules: required files at the root, icon exactly 256x256, name of letters, digits and underscores, description of at most 256 characters. |
| GitHub release | Tags `vX.Y.Z` and attaches the zip and the DLL. |
| Thunderstore | Uploads and submits the version, if selected. |

If publishing fails, fix the cause and run the workflow again with the same version. The GitHub release is updated rather than duplicated, and Thunderstore refuses a version it already has.

## Categories

Thunderstore takes category slugs. Its rules require the `ai-generated` category for packages with AI-generated code, so keep it in the list. The current list is at `https://thunderstore.io/api/experimental/community/riskofrain2/category/`.

## Install location and compatibility

For runs, only the host needs Unofficial ShareSuite Options, because ShareSuite shares on the host. Its chat lines are the game's own broadcast chat messages, it adds no network messages and no content, and it does not depend on R2API, so it never enters a lobby's list of required mods. Anyone can use the settings page in their own game. This is worth stating on the mod pages.

## Checking before a release

Launch the game once with the new build and check the log for `Settings page:` with the counts of ShareSuite settings and Command choices, and for no error naming Unofficial ShareSuite Options. Open *Settings*, *Mod Options*, *ShareSuite* and check the rows; with InLobbyConfig installed, check its lobby panel the same way and the log's `Lobby panel:` line. Then host a lobby with a second player, switch Artifact of Command on and off and read the lobby line, start the run and read the run line, and check the log for the `Command run:` line naming the settings changed for the run.

## How the publish works

`tools/publish.py` uses the standard library only. It sends Thunderstore's experimental API these requests:

1. `POST /api/experimental/usermedia/initiate-upload/` returns an upload UUID and a presigned URL per part.
2. `PUT` each part, keeping the returned `ETag`.
3. `POST /api/experimental/usermedia/{uuid}/finish-upload/` with those ETags.
4. `POST /api/experimental/submission/submit/` with `author_name` set to the team, `communities` set to `["riskofrain2"]` and the categories.

The script checks the communities in the submit answer. It also knows Hexium's API, which this mod doesn't use.

For authorization the script tries `Bearer` first and falls back to `Token`, printing which one the server accepted.

It can also be run by hand:

```bash
THUNDERSTORE_TOKEN=... python3 tools/publish.py dist/ShareSuiteOptions-0.1.0.zip --store thunderstore --team isimp --categories "ai-generated,mods,tweaks,server-side"
python3 tools/publish.py dist/ShareSuiteOptions-0.1.0.zip --check-only   # validate only
```

## After a game update

Regenerate the reference stubs and commit `lib/`:

```powershell
powershell -File tools/strip-references.ps1 -Ror2Dir "D:\SteamLibrary\steamapps\common\Risk of Rain 2" -BepInExDir "$env:APPDATA\com.kesomannen.gale\riskofrain2\profiles\<profile>\BepInEx"
```

The script reads the installed game and the BepInEx of a Gale profile and writes stubs of the assemblies `GameReferences.props` takes from them to `lib/` (Risk of Options comes from NuGet). A stub can be compiled against but not run: every method body is `throw null`, resources and static data are gone, and every type and member the plugin does not use is left out. What the plugin uses is read from the compiled plugin, so the script builds it twice, once against stubs of everything and once against the cut-down ones. The two builds, made without a `.pdb` because that lists the identity of every reference and so differs between the two, have to be byte for byte the same; when they are not, or the second does not build, `lib/` stays as it was.

Besides what the compiled code names, the cut-down stubs keep what the compiler needs next to it: the base types and interfaces of every kept type, all overloads of a called method, the property or event of a called accessor, constants, struct fields, enum values, every member of a game class the plugin derives from or a game interface it implements that it could override or must implement, and the game types in the signatures of the other libraries the project references, Risk of Options among them. The remarks in `tools/StubPruner/Pruner.cs` list the rules, and `dotnet test tests/StubPruner.Tests` checks each of them.

Two kinds of change in the plugin call for running the script again before a push, because CI and the release build only see `lib/`:

- A new call into the game. The build fails on a type or member `lib/` lacks, with the compiler's message.
- A new call with a better candidate in a game class the stubs do not hold, such as an extension method, an operator or a conversion. That is not an error: the build picks the next best candidate the stubs do hold. The script settles it, because its first build is against stubs of everything.

A dependency only the plugin's source has leaves no trace in its compiled code, such as a constant of a game class nothing else in the plugin names. The second build then fails with the compiler's message; the type goes into `tools/stub-keep.txt` and the script runs again.

If you add a reference to `GameReferences.props`, add it to the list in the script as well.
