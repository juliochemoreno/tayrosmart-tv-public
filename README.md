# TayroSmart TV

A home screen for Samsung Tizen TVs, native (.NET 6 and Tizen NUI) rather than a web page. It runs as the custom
launcher of [Vetro](https://github.com/andrearicci93/vetro): Vetro does the system work (the Home key, the list of
installed apps, their order and looks, the TV's settings), TayroSmart draws the screen you land on.

Tested on a Samsung UN50U8000F (Tizen 10).

## What it does

- **Home**: a large shelf over a wallpaper, the row of your apps (in Vetro's order, with the pictures you gave them in
  Vetro) and rows of what apps on the TV recommend or let you continue, read from the TV's own preview data.
- **Apps page**, a **control center** and **settings** grouped by topic, plus a simple mode with less on screen.
- **A bar over apps**: pressing Home inside an app shows the apps row over it instead of leaving it.
- **Screen saver**: clock, date and weather over the wallpaper, optionally over Apple's aerial videos.
- **Weather**, Spanish and English (following the TV's language), themes, and Vetro's Shards (such as Ad-free
  YouTube) where they fit.

Live TV (channel list, guide, full screen) needs a local module that is not part of this repository; without it the TV
tab and tile are simply not there.

## Install

1. Install [Vetro](https://github.com/andrearicci93/vetro) on the TV.
2. Build the package (below) and install it with your own Samsung certificate, for example with Apps2Samsung or
   Tizen Studio (`tizen install`).
3. Make TayroSmart the Home key's launcher: in Vetro's dashboard set **TayroSmart TV** as the custom launcher, or
   install the companion Shard in [`shard/tayrosmart`](shard/tayrosmart) and press *Use TayroSmart on the Home key*.

## Build

Requires the [.NET 6 SDK](https://dotnet.microsoft.com/download/dotnet/6.0).

```bash
bash tools/scripts/build-tpk.sh       # unsigned dist/TayroSmartTV-<version>.tpk
dotnet test tests/TayroSmartTV.Tests  # pure logic, no TV needed
```

Tizen's libraries are on every TV and are never shipped in the package. The build uses the public
[`Tizen.NET`](https://www.nuget.org/packages/Tizen.NET) package (API level 12), or the TV's own copies when they are
placed in `sdk/tv-framework/`.

The Shard is packed with Vetro's tool: `node <vetro>/app/scripts/vetro-plugin.cjs pack shard/tayrosmart`.

## Privacy

- No accounts, ads or analytics.
- Weather comes from [Open-Meteo](https://open-meteo.com). Unless you pick a city in Settings, the city is approximated
  from your connection's public address with [ipwho.is](https://ipwho.is).
- Apple's aerial videos, when switched on, stream from Apple's servers.
- A development log is sent only when a file named `devlog` exists in the app's data folder, to the address it holds.

## Layout

```text
app/        the app: TayroSmartTV.*.cs (one partial class by area), Logic.cs and VetroClient.cs (pure, tested), res/
tests/      xUnit tests of the pure logic
shard/      the companion Vetro Shard
tools/      build-tpk.sh, devlog-server.mjs (receiver of the development log), make-patterns.swift (pattern wallpapers)
```

## License

MIT, see [LICENSE](LICENSE). Third-party code, pictures, fonts and logos: see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
