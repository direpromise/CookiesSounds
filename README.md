# CookiesSounds 2.2.0

A local sound pack for Lethal Company v81 (Steam build 22825947). Includes 353 OGG files covering gift openings, the scanner, ship and dropship music, escape tracks, item interactions, enemy sounds, and more.

## Install

Remove the previous CookiesSounds package before upgrading. Manual users should also remove the old CookiesSounds-specific audio folders marked `[cookie]` so they do not play twice. Keep other mods' files. This release loads its own clips and does not require CustomSounds, LCSoundTool or PizzaTowerEscapeMusic.

Use the mod manager, or install BepInEx 5 and merge the ZIP's BepInEx folder into the game folder. Keep Sounds and ogg next to the DLL. LethalConfig is optional for manual installs.

## Playing with friends

Use the same pack and chance settings. Every shared cue gets a weighted roll using the host's map seed, the sound name and the source's network object ID. Each gift can have a different opening sound. Near and far recordings use the same choice.

The same cue on the same source repeats its choice for the round. A new round seed or another source can roll a different variant. A missed play or late join never shifts subsequent choices. Sounds without a network source share one choice per cue and round.

Private scans still roll on each ping. Menu music is local. No extra network messages or host installation are needed. The game decides who can hear a sound and when. Clients cannot replay a missed cue for each other. Other sound mods, mismatched files or different settings can affect the result.

## Preview a sound

Open **LethalConfig → CookiesSounds → Preview**. Pick a sound and press **Play next** to hear a recording. Press it again to cycle through the other recordings for that cue. **Stop** ends only the preview. Samples use their own volume, start at 35% and stop after eight seconds or a scene change. Try choices before saving. You can preview a disabled category.

Previews are local. They use separate playback and leave the next gameplay roll and scanner sequence alone.

## Categories

The 13 switches cover gift openings, scanner pings, item drops, creatures and traps, player and voice, ship and terminal, alerts and quota, toys and tools, dropship music, background music, menu music, apparatus music and departure music. All start enabled.

Turning off a category leaves the game sound in place at the next cue. Both recordings of a near and far pair use the same switch. The existing effects and music switches still apply. The two extra tracks for departure and apparatus removal have their own toggles and share the escape volume. Turning off a playing extra track stops it.

Use the same categories, packs and chances with friends. Volume and preview settings can differ.

## Settings

Open **LethalConfig → CookiesSounds** from the main menu or pause menu. Adjust effect and music toggles, pack chance, scan chance, custom scan volume, one-shot volume and escape music volume. Set escape volume to zero to disable the apparatus and departure tracks. **Custom scan volume** scales only replacement pings, after the one-shot volume. Use 25% here and 80% for one-shots to play custom pings at 20% of the game volume.

**Stream solo tracks** saves memory on longer single-source tracks such as escape and menu music. Turn it off if another audio mod needs to play multiple copies of a solo track simultaneously. Restart after changing this option. Gift openings and other shared effects continue to support simultaneous playback.

Without LethalConfig, use `BepInEx/config/ChocolateCookies.CookiesSounds.cfg`. For custom scan sounds, place Ogg Vorbis files in `ogg`. Other groups use `Sounds/<game clip name>/<label>-<weight>.ogg`. Weights are relative. Restart after changing files. Clips that fail to load fall back to the game sound.
