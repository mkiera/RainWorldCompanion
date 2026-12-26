# Changelog

What changed in each release, newest first. Headings are the version on its own,
without a leading `v`, and match the tag the release was built from. Work that
has not been released yet sits under Unreleased.

A pre-release takes a heading under its whole tag, as in `1.1.0-beta.1`. The
release build looks the heading up by the exact version it was tagged with and
fails when it finds none, so rename Unreleased before tagging, not after.

A stable release collects what its pre-releases brought into one section,
worded as things ended up. The pre-release sections stay for their tags.

## Unreleased

## 1.6.0-beta.2 - 2026-12-26

- Live features now reconnect after a slow moment in Rain World. Before, Game Hook could lose its connection to Companion until you restarted the game, and autosync before loading a save stopped with it.

## 1.6.0-beta.1 - 2026-12-22

- Companion downloads fixes for each enabled mod from RainWorldPatches separately from app and Game Hook updates, leaving your mod files untouched. In Mods, click a mod to choose its patches. Stable patches start on and beta patches start off.
- If you go back to a Companion version without mod patches, Game Hook removes the downloaded patches the next time Rain World starts. Your patch choices are kept.
- Multiplayer patches show “Waiting for players” until compatible players are in the lobby.
- Exported game logs now show each patch’s ID, pack version, revision and state at startup and whenever its state changes.
- The Rain World title screen shows the Game Hook version and the number of loaded patches in the bottom left corner.
- Rain Meadow guests with the patch keep their carried item after sleeping or restarting the next cycle. If only the host has the patch, the game removes the extra shelter copy once it confirms the guest kept the original.
- Rain Meadow 1.17.2 patches help guests rejoin after leaving a gate, keep Story ending progress and prevent duplicate spear hits and popcorn plants. They also stop the game getting stuck if you disconnect in the Story or Menagerie lobby menu.
- In Rain Meadow, each player can take one Rarefaction Cell even after another player shuts down the core. The patches also keep cells in the shelter overnight and stop carried items from appearing twice when players enter a room.
- Autosync now reports a timeout even when a late reply arrives just as Companion stops waiting.
- Alpha builds now download from Companion's own download host, and from the previous one when
  that fails, so an outage at one of them no longer blocks installing a branch build.

## 1.5.2 - 2026-12-20

- Companion can now recover campaigns that Rain World shows as empty after an interrupted save.
  Repair save backs up a live slot first and creates a new library copy for a backup or library save.
- With Companion Game Hook enabled, Rain World can resume local campaigns after an interrupted save even when Companion is closed.

## 1.5.1 - 2026-12-19

- In Mods, search by name or mod ID to find a mod and turn it on or off.

## 1.5.0 - 2026-12-19

- Each slot in the Rain Meadow section has an Autosync switch. While Companion
  is open, every new save in that slot is copied to its other file, with a
  backup first, so local and online play continue from the same place. When
  you turn it on and the two files differ, you pick which one to keep. With
  Companion Game Hook 1.0.16, the copy also happens the moment you join or
  leave a lobby, before the game loads the save.
- Companion Game Hook 1.0.16 opens RainWorld Companion, minimized, when Rain
  World starts, so Recent saves and Autosync work without opening it first.
  The switch beside the Game Hook indicator turns this off.
- When Rain World is closed, the status at the top left is a Launch Rain World
  button that starts the game through Steam.
- The Live save panel has an Active slot picker that sets which save slot
  Rain World opens on its next start, without opening the game first.
- The Meadow window closes by itself once the game it started to join a lobby
  has opened, so the live map is in view.
- On the Alpha channel, a build you chose Install when ready for installs as
  soon as it finishes, without asking again.

## 1.5.0-beta.1 - 2026-12-12

- Each slot in the Rain Meadow section has an Autosync switch. While Companion
  is open, every new save in that slot is copied to its other file, with a
  backup first, so local and online play continue from the same place. When
  you turn it on and the two files differ, you pick which one to keep. With
  Companion Game Hook 1.0.16, the copy also happens the moment you join or
  leave a lobby, before the game loads the save.
- Companion Game Hook 1.0.16 opens RainWorld Companion, minimized, when Rain
  World starts, so Recent saves and Autosync work without opening it first.
  The switch beside the Game Hook indicator turns this off.
- On the Alpha channel, a build you chose Install when ready for installs as
  soon as it finishes, without asking again.
- The Live save panel has an Active slot picker that sets which save slot
  Rain World opens on its next start, without opening the game first.

## 1.4.3-beta.1 - 2026-12-06

- The Meadow window closes by itself once the game it started to join a lobby
  has opened, so the live map is in view.

## 1.4.2 - 2026-11-09

- The app refuses to close, and asks Windows not to sign out or shut down,
  while a backup, restore, copy or edit is still running, so a save is no
  longer left half written.
- An automatic Companion Game Hook install no longer turns the buttons back on,
  or lets an update start, while a restore or another save write is running.
- A failed Companion Game Hook download shows one error on the Live page
  instead of an error box every few seconds.
- On the Alpha channel, closing the Updates window cancels a waiting "Install
  when ready", and the app asks before it installs the finished build and
  closes.
- If the settings file is damaged, the app keeps a copy of it next to the
  original and warns you. Before, it replaced the file with defaults and lost
  your backup and library folders.
- Backup records are fully written to disk before they replace the old ones,
  so a power cut cannot leave a backup that the app refuses to restore.
- Copying a slot, loading a library save, or writing or deleting mod settings
  no longer overwrites or deletes a file that changed after its safety backup
  was taken. The file is left as it is and the action reports it.
- Changing how much a creature likes you in the editor keeps its fear of you
  and the rest of its relationships as they were.
- Moving a creature in the editor puts every saved copy of it in the new room.
- Take from slot on a library campaign takes from the slot you put it into,
  and Undo take puts back the slot it came from.
- Deleting a library save, or deleting or replacing a saved mod list, sends
  the old one to the Recycle Bin. Undo take keeps the newer save, so a second
  Undo take brings it back.
- Renaming a library save or releasing its slot keeps details that a newer
  version of the app recorded.
- Saving a campaign or a whole slot to the library from a backup or a Recent
  save keeps that save's mod settings, as Export campaign already did.
- A campaign file that an editor saved with a byte order mark imports as a
  campaign, not as a whole slot.
- The Live page stops reporting an incompatible Companion Game Hook after the
  game closes.
- The empty library tells you to use Save slot to library, the button that
  replaced Store Slot.

## 1.4.2-beta.1 - 2026-10-30

- The app refuses to close, and asks Windows not to sign out or shut down,
  while a backup, restore, copy or edit is still running, so a save is no
  longer left half written.
- An automatic Companion Game Hook install no longer turns the buttons back on,
  or lets an update start, while a restore or another save write is running.
- A failed Companion Game Hook download shows one error on the Live page
  instead of an error box every few seconds.
- On the Alpha channel, closing the Updates window cancels a waiting "Install
  when ready", and the app asks before it installs the finished build and
  closes.
- If the settings file is damaged, the app keeps a copy of it next to the
  original and warns you. Before, it replaced the file with defaults and lost
  your backup and library folders.
- Backup records are fully written to disk before they replace the old ones,
  so a power cut cannot leave a backup that the app refuses to restore.
- Copying a slot, loading a library save, or writing or deleting mod settings
  no longer overwrites or deletes a file that changed after its safety backup
  was taken. The file is left as it is and the action reports it.
- Changing how much a creature likes you in the editor keeps its fear of you
  and the rest of its relationships as they were.
- Moving a creature in the editor puts every saved copy of it in the new room.
- Take from slot on a library campaign takes from the slot you put it into,
  and Undo take puts back the slot it came from.
- Deleting a library save, or deleting or replacing a saved mod list, sends
  the old one to the Recycle Bin. Undo take keeps the newer save, so a second
  Undo take brings it back.
- Renaming a library save or releasing its slot keeps details that a newer
  version of the app recorded.
- Saving a campaign or a whole slot to the library from a backup or a Recent
  save keeps that save's mod settings, as Export campaign already did.
- A campaign file that an editor saved with a byte order mark imports as a
  campaign, not as a whole slot.
- The Live page stops reporting an incompatible Companion Game Hook after the
  game closes.

## 1.4.1 - 2026-10-04

- Restoring an automatic backup keeps that backup from being cleaned up until
  the restore finishes.
- When taking a slot into a library save or undoing a take fails partway, the
  library save keeps its last complete save, its earlier save, and its
  settings. A take cut off by a crash is undone the next time the library
  opens.
- Taking a slot into a library save stops without changing anything when the
  stored save or its earlier save no longer matches its checksum.
- A restore no longer overwrites or deletes a file that appeared or changed
  after its safety backup was taken, for example by a cloud sync. The file is
  left as it is and the restore reports it.
- Backup and library folders that do not exist yet are checked through any
  junctions above them, so they cannot end up inside the save folder. Both
  folders are checked again before anything is written to them.

## 1.4.0 - 2026-09-25

- Campaign den fields have a map picker for the supported timelines. Shelter
  locations can be selected on the map or entered by room name.
- Live features are part of the main window, with room tracking, player
  following, and a spoiler mode that reveals explored rooms and connections.
  Saves and live features remain accessible while the game is running.
- Companion installs, enables, and updates Companion Game Hook automatically.
  A setting can disable and remove it, while a hook disabled in Remix stays
  off. This release includes Game Hook 1.0.14.
- The live map supports local teleports and Rain Meadow host requests. Guests
  opt in to host control, and player indicators show who is host and who has
  granted permission. Host control is on by default for new Game Hook
  configurations. Teleport all supports travel between regions when every
  guest has a compatible Game Hook and allows host control.
- Recover me revives and moves your existing local player to an open position
  in their current region. It also restores local Rain Meadow players after
  a void fall removes their network registration. Players whose bodies are
  gone are shown as dead.
- Campaign transfers carry discovered passage destinations for the selected
  slugcat while preserving other progression in the destination slot. Store
  or update a campaign library entry with this version to include them. Older
  entries and loose campaign files do not contain this extra data.
- Modded campaign contents can be copied into a chosen live campaign,
  including a different slugcat, without replacing the rest of that campaign.
- While Rain World is open, Recent keeps the first saved state from each cycle
  for each campaign. Each entry contains only that campaign, can be restored
  or kept in the library, and the latest five cycles per campaign are retained.
- Automatic safety backups retain the newest 20 entries. Manual backups are
  never removed automatically, and the limit is shown above the backups list.
- Library saves remember which live slot they are tied to after the app
  restarts.
- Live slots can be exported directly as `.rwsave` files. Individual campaigns
  in live saves, backups, and Recent can be exported as `.rwcampaign` files
  without first adding them to the library.
- Exported files can be dropped onto the window to import them. A `.rwsave`
  or `.rwcampaign` file goes into the library, a `.rwconfigs` file opens the
  settings picker, and a `.rwmods` file opens the Mods window with its list
  ready. The Mods window also accepts dropped `.rwmods` files.
- Log bundle filenames include the signed-in Steam display name when available.
- Steam Rain Meadow lobbies can stream game logs from consenting players into
  one capture, including the receiver's logs, active mod versions and code
  fingerprints, reconnection history, connection charts, and event markers.
  Captures can be saved to a folder chosen in the log streaming panel.
  Downloads remains the default.
- Captures open in a synchronized timeline with separate tracks for players,
  playback, event filters, shared alerts, player locations on the world map,
  and graphs for errors, network latency, frame time, and memory. The view can
  follow a capture while it is being recorded.
- Capture analysis compares mod versions and third-party code fingerprints,
  flags different builds that report the same version, marks incomplete
  comparisons, and ranks possible mod causes with the evidence for each.
  Continuous repeats of the same error, including changing entity IDs, are
  combined with their repeat count and duration.
- Captures record lightweight frame and memory summaries with deep trace off.
  Automatic deep trace records up to 60 seconds from an affected player and
  the host after sustained gameplay stalls, with a cooldown and visible start
  and stop events. It can be disabled in the log streaming menu. Manual deep
  trace can be switched during an approved stream and covers all approved
  senders. Captures distinguish exact local traces from receiver-observed
  player, room, lobby, and network data.
- Log streaming compresses chunks and paces traffic per recipient. Room
  changes and gameplay events stream separately from raw logs, so repeated
  errors do not leave the timeline waiting for old data. Remote deep trace
  uses bandwidth left after normal logs, with an event when sampling is paced.
  The receiver's local sampling is unchanged.
- Briefly reordered log chunks are buffered, and delayed acknowledgements
  avoid repeated retransmissions. Missing chunks still mark a session
  incomplete. Starting another capture begins with current gameplay metadata.
  Both sender and receiver must update Companion and Game Hook to use the
  revised protocol. Existing captures remain readable.
- Live capture analysis handles partially received lines without repeatedly
  reading the whole file. Timeline refreshes reuse unchanged controls, and
  the raw log viewer batches large updates to reduce UI stalls.
- Following raw logs scrolls only the log panel. Timeline follow stays enabled
  through new events, zooming, selection, and playhead movement. Horizontal
  panning turns it off, and enabling it returns to the present. With follow
  off, new logs leave the playhead and visible time range steady.
- Completed update downloads stay at 100 percent while the installer is prepared.
- The Alpha update list includes builds still running on GitHub. Selecting one
  waits for it to finish, then downloads its installer if the build succeeds.

## 1.4.0-beta.10 - 2026-09-25

- Live streamed logs buffer briefly reordered chunks instead of reporting a
  capture gap. Missing chunks still mark the affected session incomplete.
- Capture analysis combines continuous repeats of the same error, including
  changing entity IDs, and reports the repeat count and duration.

## 1.4.0-beta.9 - 2026-09-17

- A mod's stored contents can be copied from one campaign into any chosen live
  campaign, including a different slugcat, without replacing the rest of the
  target campaign.
- While Rain World is open, the Recent tab keeps the first saved state from
  each cycle for each campaign. Each entry contains only that campaign, can be
  restored or kept in the library, and the latest five cycles per campaign are
  retained.
- Automatic safety backups retain the newest 20 entries. Manual backups are
  never removed automatically, and the limit is shown above the backups list.
- Library saves remember which live slot they are tied to after the app
  restarts.
- Live slots can be exported directly as `.rwsave` files. Individual campaigns
  in live saves, backups, and Recent can be exported directly as `.rwcampaign`
  files without first adding them to the library.

## 1.4.0-beta.8 - 2026-09-16

- Room changes and gameplay events stream separately from raw logs, so a flood
  of repeated errors does not leave the live timeline waiting for old log data.
  Starting another capture begins with current gameplay metadata. Delayed or
  reordered acknowledgements no longer cause repeated chunk retransmissions.
- Live capture analysis handles partially received log lines without repeatedly
  reading the entire file. Timeline refreshes reuse unchanged controls, and the
  live log viewer batches large updates to reduce UI stalls.
- Following raw logs scrolls only the log panel. Timeline follow stays enabled
  through new events, zooming, event selection, and playhead movement. Horizontal
  panning turns it off, and enabling it returns the view to the present.
- Includes Companion Game Hook 1.0.14. Both sender and receiver must update
  Companion and Game Hook to use the revised log streaming protocol. Existing
  captures remain readable.

## 1.4.0-beta.7 - 2026-09-16

- Captures now record lightweight frame and memory summaries even with deep
  trace off. Automatic deep trace records up to 60 seconds from an affected
  player and the host after sustained gameplay stalls, with a cooldown and
  visible start and stop events. Manual deep trace still covers all approved
  senders. Automatic recording can be disabled in the log streaming menu.
- Log streaming compresses chunks between updated apps and gives the receiver
  more capacity for simultaneous senders. Game Hook drains busy relay queues
  more frequently so room events and other logs can keep up in larger lobbies.
  Remote deep trace samples use available bandwidth after normal logs, with an
  event marking when sampling is paced. The receiver's local sampling is unchanged.

## 1.4.0-beta.6 - 2026-09-16

- Fixed remote room changes and gameplay events falling far behind during log
  streaming. Transfers now pace traffic per recipient and batch small raw-log writes.

## 1.4.0-beta.5 - 2026-09-15

- Live capture timelines keep their playhead and visible time range steady while
  Follow live edge is off, as new logs arrive.

## 1.4.0-beta.4 - 2026-09-14

- Streamed-log captures can be loaded into a synchronized, multitrack timeline
  with playback, event filters, shared alerts, player locations on the world
  map, and graphs for errors, network latency, frame time, and memory. The view
  can follow a capture live while it is still being recorded.
- Capture analysis compares each player's reported mod versions and third-party
  code fingerprints, clearly flags different builds that report the same
  version, marks incomplete comparisons, and ranks possible mod causes for an
  incident with the evidence behind each likelihood.
- Remote log sharing keeps room changes and other structured events moving
  during heavy raw-log activity.

## 1.4.0-beta.3 - 2026-09-13

- Files the app exports can be dropped onto the window to import them. A
  `.rwsave` or `.rwcampaign` file goes into the library, a `.rwconfigs` file
  opens the settings picker, and a `.rwmods` file opens the Mods window with
  its list ready. The Mods window takes a dropped `.rwmods` file too.
- Companion installs and enables Companion Game Hook automatically on startup. A
  setting can disable and remove it, while a hook disabled in Remix stays off.
  Rain Meadow host control is on by default for new Game Hook configurations.
- Log bundle filenames include the signed-in Steam display name when available.
- Steam Rain Meadow lobbies can stream game logs from consenting players into one
  capture, including the receiver's own logs, active mod versions and code
  fingerprints, reconnection history, live connection charts, and event markers.
- Deep trace can be switched during an approved stream. Captures keep exact local
  player traces separate from receiver-observed Meadow roster, room, life state,
  lobby configuration, and network data available for every visible player.
- Streamed-log captures can be saved to a persistent folder chosen in the log
  streaming panel. Downloads remains the default.

## 1.4.0-beta.2 - 2026-09-13

- Recover me restores local Rain Meadow players after a void fall removes their
  network registration. Players whose bodies are gone are shown as dead.

## 1.4.0-beta.1 - 2026-09-12

- Campaign den fields have a map picker with maps for the supported timelines.
  Shelter locations can be selected on the map or entered by room name.
- Live features are part of the main window, with room tracking, player following,
  and a spoiler mode that reveals explored rooms and their connections. Companion
  installs, enables, and updates Companion Game Hook, which supplies live game data.
  You can switch between saves and live features while the game is running.
- The live map supports local teleports and Rain Meadow host requests. Guests opt
  in to host control, and player indicators show who is host and who has granted
  permission. Teleport all supports travel between regions when every guest has
  a compatible Game Hook and allows host control. Recover me revives and moves
  your existing local player to an open position in their current region.
- Campaign transfers now carry discovered passage destinations for the selected
  slugcat, preserving other progression in the destination slot. Store or update
  a campaign library entry with this version to include those destinations.
  Older entries and loose campaign files do not contain this extra data.
- Completed update downloads stay at 100 percent while the installer is prepared.

## 1.3.0 - 2026-09-05

- The app opens with the live save selected and the save library visible. The
  library is on the left of the backups tab.
- Mod lists can be imported from and exported to `.rwmods` files. The Mods
  window keeps named profiles and recent pre-Apply lists for loading, exporting,
  and returning to an earlier setup.
- The live save's mod settings can be selected, exported to or imported from
  `.rwconfigs` files, and deleted. Each replace or delete makes a safety
  snapshot first.
- Meadow lists, searches, and joins Rain Meadow lobbies, including lobbies
  friends are in. It can match a lobby's mods before starting Rain World and
  guides you through installing or enabling Rain Meadow when needed.
- New installs open in dark mode. Exported game logs include
  `BepInEx/LogOutput.log` when it exists.

## 1.3.0-beta.3 - 2026-09-05

- New installs open in dark mode. Existing settings files without a theme keep
  light mode.
- Log bundles include `BepInEx/LogOutput.log` when it exists.

## 1.3.0-beta.2 - 2026-09-05

- The live save's SETTINGS list has a tick box on each mod. Ticked settings
  can be exported to a `.rwconfigs` file to share, and a `.rwconfigs` file
  from somebody else can be imported, picking which mods to take. A safety
  snapshot is taken before anything is replaced.
- Ticked settings can be deleted from the save folder. A safety snapshot is
  taken first, and restoring it puts them back.
- Join in the Meadow window asks Steam once more before starting the game, so
  a lobby that closed or filled up since the last Refresh is reported instead
  of joined.
- After Sync mods and join, the Mods window closes by itself once Apply has
  run, and the Meadow window says which lobby it is joining. The join buttons
  come back when Rain World closes, and stay away while it is open.

## 1.3.0-beta.1 - 2026-09-04

- Meadow in the top bar lists the Rain Meadow lobbies that are up, says which
  ones your friends are in, and starts Rain World straight into the one you
  pick. A lobby id, a join code, or a Steam invite link can be pasted in
  instead. Steam is asked only when Refresh is pressed, and it shows Rain
  World as running for the second or two that takes and at no other time.
- The lobby list has a search box. It matches a lobby's name, mode, campaign,
  who is in it, and the mods it needs.
- Joining a lobby can match its mods first, turning on what it needs and off
  what it does not, in the order it loads them. The game then has nothing left
  to change and does not restart to sync them. Mods the lobby says nothing
  about stay as they are, and Join on its own is offered only when nothing
  needs to change.
- The Meadow button is there without the mod too, with a dot on it when Rain
  Meadow is missing or turned off. The window then says what the mod is and
  offers its Workshop page or turns it on, and Refresh moves on to the lobbies
  once it is.

## 1.2.5-beta.1 - 2026-09-04

- The app opens with the live save selected and the save library visible. The
  library is on the left of the backups tab.
- Mod lists can be imported from and exported to `.rwmods` files. Importing
  previews the selection and load order before anything changes.
- The Mods window keeps named profiles and the ten most recent lists replaced
  by Apply. Profiles and earlier lists can be loaded into the checklist or
  exported, and loading one still waits for Apply before changing the game.

## 1.2.4 - 2026-09-01

- What a mod records inside a campaign is shown, and offered for editing,
  only when the slot already carries it or that mod is installed.

## 1.2.4-beta.1 - 2026-09-01

- What a mod records inside a campaign is shown, and offered for editing,
  only when the slot already carries it or that mod is installed.

## 1.2.3 - 2026-09-01

- Launch Rain World now starts the game through Steam.

## 1.2.2 - 2026-08-31

- A save from a Rain Meadow session shows what is inside what, instead of
  reporting every relationship as a shape the app could not read. Editing one
  keeps each entry attached to the player it belongs to.
- A save already stored in the library, and the saves inside a backup, are
  read again once the app can read more out of them, so their details update
  instead of staying what an older version saw. A backup taken before entity
  ids were recorded draws its tree nested rather than flat.

## 1.2.2-beta.1 - 2026-08-31

- A save from a Rain Meadow session shows what is inside what, instead of
  reporting every relationship as a shape the app could not read. Editing one
  keeps each entry attached to the player it belongs to.
- A save already stored in the library, and the saves inside a backup, are
  read again once the app can read more out of them, so their details update
  instead of staying what an older version saw.

## 1.2.1 - 2026-08-29

- The buttons across the top are split into groups, with a line between one
  group and the next, so backups, slots, the save folder and the app itself are
  told apart at a glance. Settings is a gear at the right hand end of that row.
- Going back to an older version and returning no longer loses the settings the
  newer one had added.
- The Alpha list only offers branches that are still on GitHub, instead of ones
  that were merged and deleted long ago.
- Updating from an alpha build no longer lists changes you have already seen.
  Alpha builds are named after the release they follow, as in
  1.2.1-beta.1.alpha.3.

## 1.2.1-beta.3 - 2026-08-29

- The buttons across the top are split into groups, with a line between one
  group and the next, so backups, slots, the save folder and the app itself are
  told apart at a glance.
- Settings is a gear at the right hand end of that row.

## 1.2.1-beta.2 - 2026-08-29

- The Alpha list only offers branches that are still on GitHub, instead of ones
  that were merged and deleted long ago.
- Updating from an alpha build no longer lists changes you have already seen.
  Alpha builds are named after the release they follow, as in
  1.2.1-beta.1.alpha.3.

## 1.2.1-beta.1 - 2026-08-29

- Going back to an older version and returning no longer loses the settings the
  newer one had added.

## 1.2.0 - 2026-08-28

- Turn Rain World's mods on and off from the app, without opening the game.
  The Mods window lists every mod you have with a tick beside it, and Apply
  writes what the game reads the next time it starts.
- Turning a mod on turns on the mods it needs, the way the game's own Remix
  menu does. One a mod needs that you do not have is named instead.
- The Mods window can match what a backup or library save was played with in
  one press, and put your own list back afterwards. Any mod you would rather
  leave alone stays where you put it.
- A mod a save needs but you do not have gets a button to its Steam Workshop
  page, and Refresh picks it up once you have subscribed. The link opens in
  Steam where it is installed, so Subscribe is there without signing in to
  the site.
- Restoring, loading or sending a save offers to turn its mods on there and
  then, instead of telling you to go and do it in the game's Remix menu. The
  Mods window opens over that one and hands you back to it when you close it.
  That covers mods you have turned on that the save never used, not just the
  ones it is missing.
- Writing a save whose mods do not match this machine now asks you to tick
  that you know, before the button will do anything.
- A library save and a `.rwsave` carry the mod settings that were on with
  them. Loading one asks which mods' settings to take, and takes none unless
  you tick them.
- Sending a campaign out of a backup or a library save offers its mod
  settings the same way.
- Take settings takes a library save's mod settings on their own, with no
  slot written and no campaign touched. It picks per mod the same way loading
  one does.
- Every place mod settings are listed says whether they are the same as the
  ones you have, different, or new to you. Ticking ones you already have says
  so before you apply them.
- The panel has a SETTINGS section under MODS, showing which mods' settings a
  save carries.
- Backups now take everything under ModConfigs, so a mod that keeps its
  settings in a folder or a .json is covered too.
- A backup or library save says which of its slots and campaigns differ from
  the ones in the game now. Opening a campaign marks the values that are not
  what the live slot holds.
- A whole slot can go to the library, every campaign in it at once, rather
  than only one campaign at a time. Save slot to library sits on the slot
  heading, in a backup and in the live save folder alike.
- Campaigns from Steam Workshop slugcat mods show the mod's own portrait
  instead of a grey placeholder, so Pearlcat and The DroneMaster look like
  themselves in the panel.
- Settings has a Dark mode tick that repaints the window and every dialog in
  dark colours. It is off unless you turn it on, and the choice is kept for
  next time.
- The window opens at a size that fits your screen instead of a fixed small
  one, and remembers any size or position you drag it to.
- The window shows which version is running, under the folder paths in the
  bottom left. Alpha builds also show their commit.
- The app tells you what changed the first time you run a new version, which
  used to silently never happen. The banner is one line with a count on it
  and a Read it button that opens the full list in its own window.
- The what's new banner covers every version between the one you last ran and
  the one you are on now, so skipping a release no longer skips what it
  changed.
- Check now in the Updates window records when it looked, so the line above
  it stops saying the last check was hours ago.
- Turning mods on to match a save before loading it no longer leaves the
  safety backup claiming the new mod list. It records the one you had before,
  so matching that backup's mods puts you back where you started.

## 1.2.0-beta.6 - 2026-08-28

- Turning a mod on in the Mods window turns on the mods it needs, the way the game's own
  Remix menu does. One a mod needs that you do not have is named instead.
- Campaigns from Steam Workshop slugcat mods show the mod's own portrait instead of a grey
  placeholder, so Pearlcat and The DroneMaster look like themselves in the panel.

## 1.2.0-beta.5 - 2026-08-28

- Settings has a Dark mode tick that repaints the window and every dialog in dark colours. It
  is off unless you turn it on, and the choice is kept for next time.

## 1.2.0-beta.4 - 2026-08-28

- Take settings takes a library save's mod settings on their own, with no slot written and
  no campaign touched. It picks per mod the same way loading one does.
- A whole slot in a backup can go to the library, every campaign in it at once, rather than
  only one campaign at a time. Save slot to library sits on the slot heading, in a backup and
  in the live save folder alike.
- Every place mod settings are listed says whether they are the same as the ones you have,
  different, or new to you. Ticking ones you already have says so before you apply them.
- A backup or library save says which of its slots and campaigns differ from the ones in the
  game now. Opening a campaign marks the values that are not what the live slot holds.

## 1.2.0-beta.3 - 2026-08-27

- The what's new banner covers every version between the one you last ran and the one
  you are on now, so skipping a release no longer skips what it changed.

## 1.2.0-beta.2 - 2026-08-27

- The what's new banner is one line with a count on it, and a Read it button that opens
  the full list in its own window, so a release with a lot in it no longer buries the app.
- Turn Rain World's mods on and off from the app, without opening the game. The
  Mods window lists every mod you have with a tick beside it, and Apply writes
  what the game reads the next time it starts.
- The Mods window can match what a backup or library save was played with in one
  press, and put your own list back afterwards. Any mod you would rather leave
  alone stays where you put it.
- A mod a save needs but you do not have gets a button to its Steam Workshop
  page, and Refresh picks it up once you have subscribed.
- Restoring, loading or sending a save offers to turn its mods on there and
  then, instead of telling you to go and do it in the game's Remix menu. The
  Mods window opens over that one and hands you back to it when you close it.
  That covers mods you have turned on that the save never used, not just the
  ones it is missing.
- Writing a save whose mods do not match this machine now asks you to tick that
  you know, before the button will do anything.
- A library save and a `.rwsave` carry the mod settings that were on with them.
  Loading one asks which mods' settings to take, and takes none unless you tick
  them.
- Sending a campaign out of a backup or a library save offers its mod settings
  the same way.
- The panel has a SETTINGS section under MODS, showing which mods' settings a
  save carries.
- Steam Workshop links open in Steam where it is installed, so Subscribe is
  there without signing in to the site.
- Check now in the Updates window records when it looked, so the line above it
  stops saying the last check was hours ago.
- Turning mods on to match a save before loading it no longer leaves the safety
  backup claiming the new mod list. It records the one you had before, so
  matching that backup's mods puts you back where you started.
- Backups now take everything under ModConfigs, so a mod that keeps its settings
  in a folder or a .json is covered too.
- The window shows which version is running, under the folder paths in the
  bottom left. Alpha builds also show their commit.
- The window opens at a size that fits your screen instead of a fixed small
  one, and remembers any size or position you drag it to.
- The app tells you what changed the first time you run a new version, which
  used to silently never happen.

## 1.1.0 - 2026-08-26

- Every backup and library save records the mods and game version it was
  played with, and carries that record inside a `.rwsave` when it is exported.
- The panel has a MODS section, and restoring, loading or sending a campaign
  says how this machine has moved since those bytes were written: what is
  missing, what is turned off, and what sits at another version. A missing
  workshop mod gets a link to its page. None of it blocks the operation.
- The app says what a version changed, once, the first time it runs on it.
- The Updates window shows a release's notes in place. The button that used to
  send you to the release page in a browser now opens them under the row, and
  the page is still one press away inside.
- Delete a save slot from the app. A slot can lose its campaigns or be emptied
  down to nothing, including a slot that holds data but no campaign.
- The food a run starts with reads correctly instead of showing a negative
  number.
- The Updates window calls its channels Beta and Alpha.

## 1.1.0-beta.1 - 2026-08-26

- Every backup and library save records the mods and game version it was
  played with, and carries that record inside a `.rwsave` when it is exported.
- The panel has a MODS section, and restoring, loading or sending a campaign
  says how this machine has moved since those bytes were written: what is
  missing, what is turned off, and what sits at another version. A missing
  workshop mod gets a link to its page. None of it blocks the operation.
- The app says what a version changed, once, the first time it runs on it.
- The Updates window shows a release's notes in place. The button that used to
  send you to the release page in a browser now opens them under the row, and
  the page is still one press away inside.
- Delete a save slot from the app. A slot can lose its campaigns or be emptied
  down to nothing, including a slot that holds data but no campaign.
- The food a run starts with reads correctly instead of showing a negative
  number.
- The Updates window calls its channels Beta and Alpha.

## 1.0.0 - 2026-08-25

- First release. Back up the Rain World save folder into dated snapshots, read
  what each slot holds, and restore any snapshot.
- Keep a library of named saves outside the game's three slots, and put any of
  them into any slot.
- Copy one slot onto another, and export or import a save as a single `.rwsave`
  file.
- Read Rain Meadow's online saves beside the local ones.
- The app was called Rain World Save Manager until this release and moves its
  own folders on first launch.
