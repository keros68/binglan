# Native\companion-music\music-dl.exe

Optional external component: the go-music-dl online-music companion
(AGPL-3.0, an independent third-party project — this repository contains
none of its source code or binaries).

To enable online music, place the companion's official release binary
`music-dl.exe` together with its `LICENSE` file into the `companion-music\`
subfolder here. The .csproj then copies both into the install folder's
`companion-music\` subfolder, where `MusicCompanionHost` hosts the process
(its working/data directory is
`%LocalAppData%\BingLanWidgets\music-dl-data\`, kept apart from the binary).

Neither file is committed to git (see this folder's .gitignore). When the
binary is absent, online music degrades quietly to "companion not
deployed" and the music card keeps working as a local player.
