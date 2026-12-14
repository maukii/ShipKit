# Ship Kit

One window that builds the game for every platform you tick, bumps the version and pushes each build to its itch.io channel with butler

Everything runs in the editor and nothing ends up in builds

## Install

1. Open **Window -> Package Manager**
2. Click **+** and choose **Install package from git URL...** (**Add package from git URL...** in older Unity versions)
3. Paste `https://github.com/maukii/ShipKit.git`

To use a local copy instead, choose **Install package from disk...** and pick `package.json`

Open the tool from **Window -> Ship Kit**

## Setup

1. Fill in **User** and **Game** under **itch.io**, both are in the game's page address: `user.itch.io/game`
2. Press **Get butler**, it downloads butler from itch.io's own download server
3. Press **Log in**, butler opens the browser and asks you to allow it on itch.io

butler that the itch app installed, or one on the `PATH`, is found without downloading, and **Locate...** points at any other copy

A `BUTLER_API_KEY` environment variable works instead of logging in, for build machines

## Build and push

Tick the platforms, check the version and press **Build and push**

Each platform builds to `Builds/<version>/<platform>` in the project folder (outside `Assets`), then goes to `user/game:channel` on itch.io with the version attached, so the itch page and the itch app show which build players have

**Push only** sends the builds of the current version that are already in the folder again, without building

The editor goes back to the platform it was on before

When it's done the window lists every platform with its size, build time and push time, and the same report goes to the Console

## Settings

Everything is saved in `ProjectSettings/ShipKitSettings.asset`, so it's shared with everyone working on the project

- **Version** - the game's version (Player Settings -> Version), `Application.version` in game
- **Bump before build** - adds one to the patch, minor or major number before building, `0.3.7` becomes `0.3.8`, `0.4.0` or `1.0.0`
- **Platforms** - Windows, Linux, macOS and WebGL, the field next to each one is its itch.io channel
- **Folder** - where the builds go, `Builds` by default
- **Development build** - builds with the development flag, for testing with the profiler
- **Zip each build** - also saves `<Product>-<version>-<platform>.zip` next to the builds, for uploading somewhere by hand
- **WebGL fallback** - builds WebGL with Decompression Fallback on so the compressed build loads on any host, your Player Settings are put back afterwards
- **Push with butler** - turn off to only build

Scenes come from the build scene list (**File -> Build Profiles**)

A platform needs its Build Support module, the window says when one is missing and Unity Hub adds it

## Channels

itch.io recognises channels with `windows`, `linux` and `mac` in the name and marks the upload for that platform

After the first WebGL push, open the game's edit page on itch.io and tick **This file will be played in the browser** on the `html5` upload

## Debug folders

Burst and IL2CPP put `_BurstDebugInformation_DoNotShip` and `_BackUpThisFolder_ButDontShipItWithYourGame` folders next to the game, they're moved to `Builds/<version>/DoNotShip` so they never get uploaded, and stay there for reading crash reports

## Command line

```
Unity -batchmode -quit -projectPath <project> -executeMethod ShipKitBuilder.CommandLine
```

Uses the same settings as the window, add `-shipkit-nopush` to only build and `-shipkit-nobump` to keep the version

The exit code is 0 when every platform built and pushed

## Requirements

Unity 2022.3 or newer

Pushing needs an itch.io account and a game page made on itch.io first, butler can't create one
