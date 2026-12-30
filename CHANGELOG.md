# Changelog

## 1.1.0-rc.2 (release candidate)

### Fixed
- The mod loads again on Nuclear Option 0.35. Changed native part, map, wind, cloud, engine-audio, cargo and airdrop APIs are supported; 0.34 is no longer supported by this build.
- Recordings made on maps with their own buildings, such as Inland, can be opened.
- Replay aircraft near the camera no longer switch to full part physics, which made parts collide.
- Recordings containing dismounted pilots without a faction can be opened.
- Camera through terrain works with the 0.35 free camera's water height check.
- Playback no longer stops when a missile explodes after one of its effects has already been removed.
- Long or busy recordings, and recovering them, no longer use up all memory if the game's memory clean-up stops working.

### Improved
- Recordings are much smaller, because turrets and units that are not moving are no longer written repeatedly. Existing recordings are not changed.

The replay format is unchanged.

### Known limitations
- Units carried in a 0.35 cargo bay are not stored in replays, so the bay looks empty until they are deployed.

## 1.1.0-rc.1 (release candidate)

### Improved
- Replays run noticeably faster in busy scenes. In a 40-aircraft test fight, playback went from about 58 to 97 fps on the same PC; quieter replays gain less.
- Playback only moves units, aircraft parts and turrets whose pose actually changed, and replayed aircraft no longer recompute their mass properties every frame.

Recording and the replay format are unchanged.

## 1.0.0

First public release of Kelly's Replay Mod, continuing the original ReplayMod by chiester3105.

### Added
- Per-replay camera projects: paths with position, aim, roll and FOV; exact point restore and individual point deletion.
- Recent-gameplay buffer, recording integrity checks, interrupted-recording recovery and recoverable bulk deletion.
- Copilot and crew-seat views, two-aircraft framing, fixed-angle follow, camera rails and camera collision controls.
- Kelly's DOORMAN can check this repository for updates.
- Aircraft light controls, custom studio lights, replay weather and time of day, and adjustable UI colours.
- Mounted missiles, rockets and bombs are recorded per aircraft part, including bay drops and rail launches (replay format 12).
- Fresh recordings capture more turret, cargo, parachute and engine state.

### Fixed
- Map buildings such as revetments, bunkers and hangars keep their real orientation in replays, including recordings made with earlier 1.0 builds.
- Missiles no longer explode early, or differently after each rewind; replayed explosions come only from the recording.
- Space plays and pauses the replay while the game's camera panel is open.
- Studio sliders no longer change when flying the camera with A/D or the arrow keys, and Space no longer repeats the last clicked button.

### Known limitations
- Recordings made before format 12 do not contain mounted-store state, so fired stores stay visible in those replays.
- Under investigation: foliage flicker and an isolated replay-indexing crash.
