# Releasing

Pushing builds the mod. Releasing is a manual workflow that creates a GitHub release and then publishes to [Thunderstore](https://thunderstore.io/c/riskofrain2/), [Hexium](https://riskofrain2.hexium.gg/) or both.

## One-time setup

The icon lives at `packaging/icon.png`: a 256x256 PNG, committed to the repository. The release workflow stops if it is missing or the wrong size.

Each store needs a token stored as a repository secret. The workflow checks for the tokens of the selected stores before building.

| Secret | Where to create it |
|---|---|
| `THUNDERSTORE_TOKEN` | Thunderstore: Settings, Teams, your team, Service Accounts, Add service account. The token is shown once. |
| `HEXIUM_TOKEN` | Hexium team settings (the settings icon next to your username, then the bottom of the page). |

## Cutting a release

1. Set the new version in `ShareSuiteSettings.csproj` (`<Version>`), `src/Plugin.cs` (`public const string Version`) and `packaging/manifest.json` (`version_number`). The workflow checks that all three agree.
2. Add a CHANGELOG entry. It ships in the package and appears on the mod pages.
3. Push, and wait for the Build workflow to pass.
4. Run the Release workflow from the Actions tab. It asks for the version (without `v`), optional release notes, the draft flag, which stores to publish to (both, Hexium only or Thunderstore only), the team, and each store's categories.

The workflow then runs these steps in order:

| Step | |
|---|---|
| Version check | All three version sources match the input. |
| Icon check | `packaging/icon.png` exists. |
| Token checks | The token of each selected store is set. |
| Build | Against `lib/`, so no game install is needed. |
| Package | One zip per store with the manifest, icon, README, CHANGELOG, LICENSE and the DLL. The Thunderstore zip's manifest also lists BepInEx, ShareSuite and Risk of Options (`THUNDERSTORE_DEPENDENCIES` in the workflow); the Hexium zip lists none. |
| Package check | Both zips against the stores' rules: required files at the root, icon exactly 256x256, name of letters, digits and underscores, description of at most 256 characters. |
| GitHub release | Tags `vX.Y.Z` and attaches the Hexium zip and the DLL. |
| Hexium | Uploads and submits the version, if selected. |
| Thunderstore | Uploads and submits the version, if selected. |

If a publish step fails, fix the cause and run the workflow again with the same version and only the store that failed. The GitHub release is updated rather than duplicated, and each store refuses a version it already has.

## Categories

The two stores have different category lists. Hexium takes category names, Thunderstore takes slugs. Thunderstore's rules require the `ai-generated` category for packages with AI-generated code, so keep it in the Thunderstore list. The current lists are at `https://hexium.gg/api/experimental/community/riskofrain2/category/` and `https://thunderstore.io/api/experimental/community/riskofrain2/category/`.

## Install location and compatibility

For runs, only the host needs Unofficial ShareSuite Settings, because ShareSuite shares on the host. Its chat lines are the game's own broadcast chat messages, it adds no network messages and no content, and it does not depend on R2API, so it never enters a lobby's list of required mods. Anyone can use the settings page in their own game. This is worth stating on the mod pages.

## Checking before a release

Launch the game once with the new build and check the log for `Settings page:` with the counts of ShareSuite settings and Command choices, and for no error naming Unofficial ShareSuite Settings. Open *Settings*, *Mod Options*, *ShareSuite* and check the rows. Then host a lobby with a second player, switch Artifact of Command on and off and read the lobby line, start the run and read the run line, and check the log for the `Command run:` line naming the settings changed for the run.

## How the publish works

`tools/publish.py` uses the standard library only. Both stores take the same requests:

1. `POST /api/experimental/usermedia/initiate-upload/` returns an upload UUID and a presigned URL per part.
2. `PUT` each part, keeping the returned `ETag`.
3. `POST /api/experimental/usermedia/{uuid}/finish-upload/` with those ETags.
4. `POST /api/experimental/submission/submit/` with `author_name` set to the team, `communities` set to `["riskofrain2"]` and the categories.

Hexium decides the game from the host, not from `communities`: a submission to `hexium.gg` itself is filed under Valheim. The script therefore sends Hexium requests to `riskofrain2.hexium.gg`, asks that host's `/api/experimental/current-community/` before uploading and stops unless it answers `riskofrain2`. Hexium's submit answer names Valheim even when the upload went to Risk of Rain 2, so after a Hexium submit the script reads the public Risk of Rain 2 listing instead and fails unless the new version shows up there within a minute. For Thunderstore it checks the communities in the submit answer.

For authorization the script tries `Bearer` first and falls back to `Token`, printing which one the server accepted.

It can also be run by hand:

```bash
THUNDERSTORE_TOKEN=... python3 tools/publish.py dist/thunderstore/ShareSuiteSettings-0.1.0.zip --store thunderstore --team isimp --categories "ai-generated,mods,tweaks,server-side"
HEXIUM_TOKEN=... python3 tools/publish.py dist/hexium/ShareSuiteSettings-0.1.0.zip --store hexium --team isimp --categories "Config,Open Source"
python3 tools/publish.py dist/hexium/ShareSuiteSettings-0.1.0.zip --check-only   # validate only
```

## After a game update

Regenerate the reference stubs, then rebuild and commit `lib/`:

```powershell
pwsh tools/strip-references.ps1 -Ror2Dir "D:\SteamLibrary\steamapps\common\Risk of Rain 2"
```

The script reads the installed game and the BepInEx of a Gale profile, replaces every method body with `throw null` and writes the result to `lib/`. The stubs can be compiled against but not run. If you add a reference to `GameReferences.props`, add it to the list in the script as well.
