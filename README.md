# Unofficial ShareSuite Options

ShareSuite's settings in the game's settings menu, choices for runs with *Artifact of Command* (all of ShareSuite, or one item tier at a time), and a chat line telling every player what a run shares.

This is an unofficial add-on to [ShareSuite](https://thunderstore.io/package/FunkFrog-and-Sipondo/ShareSuite/) by FunkFrog and Sipondo, which does all the sharing; this mod only changes ShareSuite's settings. It is not made by ShareSuite's authors, so please report problems with it on this mod's GitHub page (link at the bottom), not to ShareSuite.

## AI notice

Most of Unofficial ShareSuite Options was written by Claude Code (Anthropic), which did the heavy lifting on implementation and design. Heads-up so you can judge for yourself.

## Settings menu

Open *Settings*, then *Mod Options*, and pick *ShareSuite*. Every ShareSuite setting a player would change is there with ShareSuite's own description, and a change applies right away, also in the middle of a run. ShareSuite's debug switches are left out.

Should a ShareSuite version bring a settings page of its own, ShareSuite's settings stay on that page, and the Command choices and chat switches get a page of their own named *Unofficial ShareSuite Options*.

## Lobby panel

With [InLobbyConfig](https://thunderstore.io/package/KingEnderBrine/InLobbyConfig/) installed, the same rows are also in the lobby's config panel under *ShareSuite*, in the same order as on the settings page. Should a ShareSuite version list itself there, its own entry stays, and the Command choices and chat switches get an entry of their own named *Unofficial ShareSuite Options*. InLobbyConfig is optional; without it nothing changes.

## Command runs

The page's *In Command runs* section has a choice for all of ShareSuite, for every item tier, for equipment and for the Sacrifice drop fix. *Unchanged* keeps ShareSuite's setting, while *On* and *Off* set it for runs with *Artifact of Command* only. That suits players who use a mod giving each of them their own essences, where shared picks would hand out each item twice, and players who want a Command pick to stay with whoever makes it. *All of ShareSuite* set to *Off* plays Command runs without ShareSuite at all, money sharing included.

The change holds for that one run and is never saved into ShareSuite's file, so it is gone when the run ends, even if the game closes mid-run. While it holds, the changed rows are greyed out on the page. ShareSuite's console commands keep working as usual. One made during the run is kept, except one that sets a changed row to the value the run already gave it: that one counts for this run only.

## Chat

When *Artifact of Command* is switched on in the lobby, the host's game says which tiers the run will or won't share, or that ShareSuite is off for the run. Once a multiplayer run has started, it says what the run shares, for example *Shared this run: white, green and boss items, plus money.* Both are ordinary chat messages, so every player reads them, and both can be turned off in the page's *Chat* section.

## Multiplayer

ShareSuite shares on the host, so the Command choices and chat lines come from the host's copy, and nobody else needs the mod to join. Anyone can use the settings page in their own game.

## Settings

The Command choices and chat switches are in `BepInEx/config/isimp.ShareSuiteOptions.cfg`. ShareSuite's own settings stay in ShareSuite's file.

## Credits

ShareSuite is made by FunkFrog and Sipondo; its source is at https://github.com/FunkFrog/ShareSuite. This mod contains none of ShareSuite's code or artwork, and its icon is drawn new in ShareSuite's colours. The lobby panel is InLobbyConfig's, by KingEnderBrine.

## More

Technical notes and build instructions are on GitHub at https://github.com/isimp/UnofficialShareSuiteOptions
