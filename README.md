# CatsLandscape

An animated desktop background for Windows 11. Snow falls behind your desktop icons and piles up on four hills, and six pixel-art cats live in it. They sleep, play, roll snowballs, build a snowman, and react to your mouse.

![Snow-covered hills at night with five cats and a snowman with a hat](screenshots/landscape.png)

## What you can see

### Snow

Every flake that lands stays where it fell. The snow gets about 5 to 10 flakes deep. When a pile gets too steep, it suddenly slides out over its surroundings and fills up the valleys. The snow is saved, so after a restart the same hills are back.

### Cats

Each of the six cats has its own character: one plays a lot, another mostly sleeps. Usually three or four of them are in the picture, and they are quiet most of the time. In between they wander, wash, dig, race about, chase and ambush each other, or dive head first into the snow.

![A ginger cat with its head in a heap of snow, next to a snowman](screenshots/dive.png)

They also sleep against each other. Snow builds up on a cat that lies still, and it shakes it off when it gets up.

![Three cats lying against each other, with snow on their backs](screenshots/sleeping.png)

Now and then a cat scrapes a snowball together and rolls it over the hill. The ball grows with the snow it picks up.

![A ginger cat pushing a large snowball](screenshots/snowball.png)

Two cats can build a snowman together. That takes them 10 to 20 minutes, with a face and a hat to finish it. It stands until a cat that didn't help can't resist jumping on it.

![Two cats on their hind legs heaving a snowball onto a larger one](screenshots/building.png)

### Your mouse

The cats and the snow react when the mouse is over the bare desktop:

- **Move it fast** for a light breeze in the falling snow. A playful cat may chase it.
- **Move it slowly through the snow** to push flakes along. Going back and forth builds or flattens a pile. Cats stalk the moving bump and dive in after it.
- **Let it rest** and after a few seconds the cats come to have a look. They bat at it and jump. If it hangs too high, they push snow into a pile until they can reach it, which mostly takes a few minutes. If you move away, they go on with it for a while.

In this picture the mouse hangs above the pile. The cursor itself isn't drawn.

![A cat jumping up from the top of a steep pile of snow while another one watches](screenshots/pile.png)

Your icons and the right-click menu of the desktop keep working as usual.

## Installing

You need Windows 11 24H2 or later, and a graphics card with Direct3D 11.

1. Download `pvginkel.CatsLandscape-win-Setup.exe` from the [latest release](https://github.com/pvginkel/CatsLandscape/releases/latest) and run it. It doesn't need administrator rights.
2. Windows shows a SmartScreen warning, because the program isn't signed. Choose **More info**, and then **Run anyway**.

The hills start bare. Give the snow a few minutes to cover them.

The app updates itself when there is a new release. It starts with Windows, which you can turn off in the tray menu.

To remove it, uninstall CatsLandscape in Windows Settings. Your settings and the saved snow stay in `%LOCALAPPDATA%\CatsLandscape`. Delete that folder if you don't want to keep them.

## The tray menu

Right-click the snowflake in the tray, next to the clock:

- **Monitors:** tick the ones that should have snow. At first that is only the main monitor. Each monitor has its own landscape and its own cats.
- **Snowfall:** light, normal or heavy.
- **Pause**
- **Start with Windows**
- **Exit** brings back your normal wallpaper.

The app stops drawing when you can't see the desktop: behind a full-screen or maximised window, when the PC is locked, and when the screen is off.

## Building it yourself

You need the .NET 11 SDK. Run this in the `src` folder:

```powershell
dotnet publish -c Release --no-self-contained -o ../app
```

Then start `app/CatsLandscape.exe`. Exit a copy that is already running first. A copy that you build yourself keeps its settings and snow next to it, and doesn't update itself.

[SUGGESTIONS.md](SUGGESTIONS.md) describes the design: how the snow and the cats work, how the app draws behind the icons, and where to adjust things.

## Credits

- The cats are based on the [Pet Cats Pack](https://luizmelo.itch.io/pet-cat-pack) by LuizMelo (CC0), with extra moves for the snow.
- [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) for Direct3D in C#.
- [Velopack](https://github.com/velopack/velopack) for installing and updating.
