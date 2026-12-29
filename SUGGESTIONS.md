# CatsLandscape: suggestions

An animated Windows desktop background: dark, snowing, with cats playing in the snow. The mouse stirs up the air, and the cats react to it.

Status on 27 December 2026: everything in the build order is built, up to and including the snowman. The fine tuning that the user asked for and the test round are done too.

## Running it

The source is in `src`. To build the app, exit it if it is running, and run this in the `src` folder:

```powershell
dotnet publish -c Release --no-self-contained -o ../app
```

Then start `app/CatsLandscape.exe`. It needs no installation, and keeps its settings in `settings.json` next to it. Right-click the snowflake in the tray for the menu: monitors, snowfall, pause, start with Windows, exit.

To check a change to the look without waiting for snow to pile up, let it draw a picture after a number of simulated seconds:

```powershell
../app/CatsLandscape.exe --snapshot C:\Temp\snow.png 600 normal stir
```

`light`, `normal` or `heavy` sets the snowfall. `stir` adds a fast sweep of the mouse, and `push` a slow push through the nearest hill.

### On another PC

- **Installing:** download `pvginkel.CatsLandscape-win-Setup.exe` from the [latest release](https://github.com/pvginkel/CatsLandscape/releases/latest) and start it. It needs no admin rights and brings its own .NET. The program isn't signed, so SmartScreen warns about the download: choose "More info" and then "Run anyway".
- **Windows version:** it needs Windows 11 24H2 (build 26100) or later. Setup doesn't stop you on an older one, but the snow won't work there.
- **After installing:** it starts by itself and is in the Start menu. "Start with Windows" is on, and stays off once you turn it off in the tray menu. Only running Setup again turns it back on.
- **Updates:** they come by themselves. The program looks for a new release a minute or two after it starts and then once a day. It downloads the update, closes, and starts again as the new version, which shows the normal wallpaper for a few seconds. During a pause or while the PC is locked, it waits.
- **Settings and snow:** an installed copy keeps them in `%LOCALAPPDATA%\CatsLandscape`, where updates don't touch them. They also stay after uninstalling: delete that folder to get rid of them. A copy that isn't installed, like the one in `app`, keeps them next to itself and doesn't update.

### Making a release

Push a tag with a version number of three parts:

```powershell
git tag v1.2.3
git push origin v1.2.3
```

GitHub Actions (`.github/workflows/release.yml`) then builds it and publishes the release, and installed copies pick it up within a day. They ignore a release that is marked as pre-release on GitHub. If the run fails, the error is in its annotations. If it failed while publishing, delete the draft release before you run it again.

## Recommendation in short

- **Scene:** layered depth. The cats are flat sprites, but the ground runs from near to far, so cats play near and far. A few props to jump on cover the platform idea.
- **Cats:** pixel art, starting from a free pack of six cats. We draw the missing snow moves ourselves.
- **Program:** one small C# app that draws behind the desktop icons, with a tray menu to choose monitors.
- **First step:** prove the "behind the icons" part on this PC, because everything else depends on it. Done, it works.

## What you've already decided

- Layered depth as the scene style (option C below).
- Dark background, snow that falls and piles up at the bottom.
- Cats instead of the mascot: rolling, attacking the snow, building a snowman.
- Real snow: every flake that lands stays, with its own size, and piles behave physically. Cats and the mouse move those same flakes. Lying snow is on a grid.
- Snow is 5 to 10 layers deep. A pile that gets too big holds just a bit too long, and then a lot of it slides out over its surroundings at once.
- Shifting snow obeys gravity: it only goes down, so valleys fill up. Part of the flakes vanishes during a shift, and never at any other moment.
- Snow falls unevenly, so that piles form. The landscape may still be more varied than it is now, and that is the cats' job: they dig, push and pile.
- All flakes are white, in four sizes.
- The hills are filled with old snow below the real snow. It comes in the same four sizes, starts equally white and gradually fades out further down.
- The front snow lies on the bottom of the screen.
- The snow is still there after a restart.
- A fast mouse gives a breeze. A slow one in the snow is like a flake dragged through it: the snow closes behind it, and only going back and forth on purpose changes a pile.
- A resting mouse attracts the cats after a few seconds. If it hangs too high, they pile up snow to reach it, however long that takes.
- There is more than one cat. They are quiet most of the time.
- A cat stands on top of the top layer of snow, and is drawn in front of its own hill. Snow that falls on a lying cat stays on it, and not under it. It also lands on a cat that stands or walks, and falls off again bit by bit as it walks. Sometimes the flake under a paw that comes down moves to the next cell, down or sideways and never up, so a small mountain gets a bit flatter with every cat that walks over it. A rolling ball does the same. The chances are `PawChance` in `Cat.cs`, and `LeastPushChance` and `MostPushChance` in `Snowball.cs`.
- A cat never changes hill in sight. It walks out of the picture and comes in again on another hill.
- No interaction with other windows.
- It runs on the monitor with the taskbar. A right-click menu on the tray icon has a checkbox per monitor, and by default only the taskbar monitor is ticked.

## 1. Scene style

![Sketch of the four scene options](scene-options.svg)

| Option | What it gives | What it costs |
|---|---|---|
| **A. Flat strip** | Cats run left and right along the bottom. Simple, and closest to what you saw. | Most of a 4K screen stays empty. Groups get in each other's way. |
| **B. Platforms** | Ledges at different heights, with cats jumping between them. | Looks like a game level more than a landscape. Ledges end up behind your desktop icons. Cats need route finding. |
| **C. Layered depth** (recommended) | Near and far snow hills. Cats get smaller as they walk away, and groups play at different distances. | Slightly more work than A: sorting by depth and choosing sizes. |
| **D. Full 3D** | Real depth, lighting and camera movement. | Needs 3D cats with custom animations for every move. That is by far the most work, and the easiest to end up looking cheap. |

**Why C:** it gives you the part of 3D you described (cats running off into the distance, groups further away) and still uses flat drawings. Every new cat move is then a handful of small frames, not a 3D animation.

How it would look:

- The bottom 30% or so of the screen is ground, seen slightly from above, in four lanes from near to far (the sketch shows three).
- Far lanes are smaller and dimmer. Snow also falls at different depths, so near flakes are larger and faster.
- Cats stay on their hill. To get to another one they walk out of the picture and in again.
- Pixel art only looks clean at whole-number sizes, so each lane has a fixed one. At 4K, a 20×14 pixel cat is drawn at 8×, 6×, 5× and 4×, which makes it 160 pixels wide up close and 80 far away.
- The nearest ground line sits above the taskbar, so nothing plays out behind it.

## 2. The cats

### Art

| Source | Verdict |
|---|---|
| [Pet Cats Pack by LuizMelo](https://luizmelo.itch.io/pet-cat-pack) (recommended) | Six realistic-looking cats, 12 animations each: idle, walk, run, meow, lie down, scratch, sleep, sit, lick, stretch. Free and CC0, so we can change it freely. |
| [Cat Player Asset by JumpButton](https://jumpbutton.itch.io/cat-player-asset) | Free for personal use, and has jump, fall and attack. But it is one upright, big-headed platformer character, not a playful cat. |
| [Catset by seethingswarm](https://seethingswarm.itch.io/catset) | Five cats with 23 animations, including jump, sneak, dash and climb. Costs $14.99 or more. Worth a look if you want better jumping without drawing it. |
| Drawn from scratch | Full control, but a convincing four-legged walk is hard to draw. Not where I'd start. |

Pet Cats Pack has no snow moves, so we drew these in the same style: crouch and wiggle, pounce, roll, shake off snow, dig, turn round, a head in the snow, and bat with a paw.

The black cat would disappear against the dark background, so it has a thin light rim. The sheet with all moves is made by `art/make_cats.py` from the original pack.

### What they do

There are six cats, and usually three or four of them are in the picture. On average they are quiet 85% of the time.

**Alone:** wander, sit and watch the snow, wash, stretch, roll, dig, plough, race about, snap at flakes, dive head first into a drift, and sleep until snow covers them. Snow builds up on a cat that lies still, and it shakes it off when it gets up.

**Together:** chase each other, ambush a cat that isn't looking, tumble, and sleep together: sometimes against each other, but mostly on top of each other. A tired cat hops on the back of one that is asleep and lies down there. Two in a pile is a regular sight, three is rare, and there are never more. About once every 30 to 45 minutes a cat creeps up behind one that is awake, wiggles like it does for the mouse, and jumps on its back. That one gets such a fright that it runs out of the picture, and it is gone for 2 to 5 minutes. The cats do something together about once every two minutes when two cats are on the same hill.

**Snowballs:** about once every six or seven minutes a cat scrapes a ball together and rolls it over the hill. It is drawn in the same pixels as the cats, and it hides what is behind it. It is a white ball with the light from the top left: the lit side is as white as the snow around it, and towards the bottom right it goes to light grey in a few flat tones with rough borders. When it rolls the light stays where it is, and only the rough part turns along, one pixel at a time. It grows with the flakes it picks up, to a bit more than the height of a cat. Those flakes are still in it, but they don't show. One that lies around can become part of a snowman. A ball rolls down by itself: slowly on a gentle slope, faster on a steep one. Cats bat at a ball or pounce on it, and then it falls apart. The mouse can roll it too, slowly, also out of the picture. Then a cat makes a new one within a few minutes. Snow that falls on a ball or a snowman lies on top of it, and what finds no room slides off along the side. It comes off when the ball moves. A bit of snow also stays on top of the hat. Every ball has a random lifetime of 10 to 20 minutes, and then it sinks away in the snow, whatever happened to it in the meantime. That starts again when it becomes part of a snowman. There are never more than two on a hill, and three in all.

**The snowman:** a slow project over 10 to 20 minutes. Two cats roll the base, then the middle, then the head, and heave them up. When a snowball that is good for it lies on another hill, a cat sometimes brings that one: it rolls it out of the picture there, and comes in with it on the hill of the snowman a few seconds later. One fetches a hat from outside the picture, and the other makes the face. The first one starts 4 to 10 minutes after the start, and the next one 30 to 60 minutes after the last is gone. It stands for 10 to 40 minutes, until a cat that didn't build it can't resist jumping on it. An unfinished one is still there after a restart, and they go on with it.

**Characters:** each cat has its own mix of playful, lazy, curious and grumpy. Ginger is the average one, the kitten with the big ears plays most and the white one sleeps most.

**Pace:** quiet most of the time, with bursts of play.

### Where to adjust it

- **How many cats:** `CatCount` in `SnowScene.cs`. How many are in the picture at once: `CatGroup.cs`.
- **Characters:** `Character.cs`.
- **What they do alone and how often:** the list in `Choose` in `CatMind.cs`.
- **What they do together:** `CatMindTogether.cs`.
- **Snowballs:** the numbers at the top of `Snowball.cs` (`Level` and `Drag` for the rolling) and `Snowballs.cs`. What they look like: the numbers under "Snowballs" in `Shaders.hlsl` (`Tones`, `LightNeeded` for how much of the ball gets each tone, `LightFrom`, `Roughness` for the borders). How often: `StartBall` and `MissBall` in `CatGroup.cs`.
- **Snowman:** the numbers at the top of `SnowmanPlan.cs` (when, where, how long) and `Snowman.cs` (sizes, shoves).

## 3. Snow and mouse

The first version drew a dot pattern on the hills that rose as snow landed. The snow is now real: what lies on the ground is only what fell there.

### Every flake is real, on a grid

- A flake that lands stays as the same dot, with the same size. All flakes are white and come in four sizes, small ones more often than large ones. On hills further away all of them are smaller and a bit fainter, which gives the depth.
- Falling flakes move freely. Lying flakes each take one spot on a square grid, as in Claude Desktop. On a 4K screen the dots are 16, 12, 10 and 8 pixels apart, from the nearest hill to the farthest (Claude Desktop: 17).
- The grid looks deliberate, and it keeps the physics simple: every movement is a flake gliding to a neighbouring spot.
- It also suits pixel cats. One grid cell is exactly two cat pixels wide on every hill, so cats and snow look like parts of the same picture.
- Each of the four hills starts bare and slowly gets covered. The nearest one is not a slope: its snow lies on the bottom of the screen, on top of the taskbar.
- A flake with nothing under it falls, and it rolls off a step that is higher than one flake.
- Snow comes down thicker in some places than in others, up to about 80 times. Those places move slowly, so new piles keep forming elsewhere.
- **Old snow:** flakes in the same four sizes fill each hill from its bare ground down to the next hill, starting as white as the real snow and gradually getting more transparent further down. They never move, also not for the mouse, and they are the only flakes that didn't really fall. This replaces the black under the hills ([the options we compared](hill-options.png), where the old snow was still all one size).

### Shifting

- A pile gives way when its sides get too steep. The deeper the snow, the sooner that happens. Not every place holds equally well, so piles don't all go at the same height.
- Then everything within 30 to 60 grid cells on both sides comes loose at once. It slides down until the slope is gentle, and takes along snow that it runs into. The start is abrupt, and it comes to rest within about a second.
- No flake ever ends up higher than it was. A valley between two piles fills up.
- About 10% of the loose flakes vanish while they move: 3% in thin snow, up to 20% in the middle of deep snow. That is the only way snow disappears, and it's what keeps the depth in balance.
- Snow clings to the ground a little. Without that, the steep parts of the far hills would be swept bare.
- With normal snowfall, each hill shifts about ten times a minute, mostly gently. On average a hill stays between about 7 and 10 layers. A pile can be up to 13 high before it goes, and a thin spot about 5.
- **The trade-off:** all the snow that falls has to vanish in shifts. The less a shift takes away, the more shifts are needed, and each one flattens the snow a bit. A larger loss gives higher piles and fewer shifts (at 32% it was four a minute); less snowfall gives fewer shifts too.
- In normal snowfall a bare hill reaches 7 layers after 3 to 5 minutes.

### The snow is kept

The snow on the hills is saved when the app exits, when it pauses, and every few minutes. The next start continues with the same hills and the same flakes. Each monitor has its own file in the `snow` folder, next to the settings. Delete that file, with the app closed, to start with bare hills.

### Mouse

- **Fast:** a light breeze. Falling flakes near the mouse swirl a little, and the snow on the ground stays put.
- **Slow, in the snow:** as if you drag an invisible flake through it. The flakes in its way move ahead and up, a small bump travels along with it, and the snow above drops into the place behind it at once. There are no holes and no tunnels.
- One stroke changes no column by more than two layers. Going the same way over and over does move snow: twelve strokes gave a pile seven layers higher.
- **Resting:** the snow closes around the mouse.
- Snow you pile up too high shifts like any other pile.
- The mouse touches the hill you see under it, and stays on that hill until it leaves the snow.

### Where to adjust it

- **Reach of the mouse:** `GetReach` (in the snow), and the last number of `_wind.Push` in `MoveMouse` (breeze), in `SnowScene.cs`.
- **Strength of the breeze:** the two numbers in `MoveMouse`.
- **How slow is slow:** full push below 700 pixels per second, none above 1400, in `TouchSnow`.
- **Shifting:** the numbers at the top of `SnowPack.cs`: how steep and how heavy before a pile goes, how gentle it ends, how wide a shift is and how much vanishes.
- **Number of sizes:** the list in `FlakeSize.cs`. Leaving one out is enough to get three.
- **How uneven the snow falls:** `Unevenness` at the top of `SnowScene.cs`.
- **Old snow:** `GetOldSnow` in `Lane.cs`, including how fast it fades.
- **Shape and place of the hills:** `Lane.cs`.

### Cats and the mouse

Cats push snow the same way as the mouse, with their paws and bodies as solid shapes. Tracks, digging, rolling and diving into a drift then come from the same physics, not from separate tricks.

A slow or resting mouse is also what gets their attention:

| Mouse | Cats |
|---|---|
| Darts past | Nearby playful cats chase it and pounce |
| Moves slowly nearby | Heads turn and ears go up, then a crouch and a wiggle |
| **Burrows through the snow** | They follow the moving bump with their eyes, stalk it, and dive in head first. They come up with snow on their head |
| Disappears deep in the snow | They listen at the last bump and dig there |
| Rests on the screen for a few seconds | One cat notices, then others. They walk or run towards it. Cats on another hill walk out of the picture and come in on the hill of the mouse |
| Hangs within reach | They stand up, bat at it and jump |
| **Hangs too high** | They push snow into a pile under it, climb up and try again. If it is still too high, they make the pile bigger. If there is a pile close by that they made before, they go on with that one, and leap at the mouse from its top, up to 60 cat pixels to the side |
| Stays there | The pile keeps growing. Reaching it mostly takes one to four minutes, with breaks to wash or argue |
| Moves away halfway | An offended look at the pile. One or two of them go on with it for one to three minutes, unless something else comes up. If the mouse comes back there, the pile is a good start |
| Fast gust | Ears flat, a shake, an offended look |

- The pile is made of the flakes that are really there, so cats have to fetch snow from further away as it grows. New snow keeps falling on it too.
- Loose snow can't be piled steeper than the grid allows. Cats can press snow down so it holds, which is also what a snowman needs. When the loose edge of a pile gives way, the firmer middle stays. A pile that nobody works on any more holds for five to eight minutes.
- Everything works on everything: you move the snow, the snow moves the cats, and the cats move the snow and chase you.
- When the snow shifts, cats feel it under their feet: they stop, ears up, look down, and a nervous one jumps away.
- This only happens while the mouse is over the bare desktop. Over another program, or on another monitor, the cats ignore it.

## 4. How it works on Windows

### Drawing behind the icons

There is no official way to do this, but there is a well-known trick that live wallpaper apps use. It changed in Windows 11 24H2, so many older examples no longer work.

I checked this PC (Windows 11 26H2, build 26300), and it has the new layout. The steps are:

1. Ask the desktop window (`Progman`) to split off the wallpaper, using message `0x052C`.
2. Add our window as a layered, fully opaque child of `Progman`.
3. Place it directly under the icons (`SHELLDLL_DefView`) and above the normal wallpaper (`WorkerW`).
4. Put it back when Explorer restarts or Windows changes the order.
5. On exit, send the message again to join the icons and the wallpaper.

This matches what [Lively Wallpaper](https://github.com/rocksdanister/lively) does, and Microsoft's explanation quoted in [Lively issue 2074](https://github.com/lively-community/lively/issues/2074). Lively is GPL-licensed, so we use the technique and write our own code.

**What we found on this PC:** after step 1, Windows draws one picture across all monitors, whatever the wallpaper settings say. That moved the photo on the monitor without snow by half a screen. So on monitors that aren't ticked, the app draws the normal wallpaper itself, following the Windows settings.

Two things not to do: send the message in any other form than the app does (the split then can't be undone without restarting Explorer), or refresh the wallpaper with `SystemParametersInfo` (the wallpaper goes black).

**The risk:** a future Windows update can break it again, as 24H2 did. The app should then fall back to doing nothing, leaving your normal wallpaper in place.

### Mouse

A window behind the icons gets no mouse events. The app instead reads the mouse position once per frame, which is enough for both airflow and cats. Your icons and right-click menu keep working as usual.

### Monitors and tray menu

Both monitors are 4K. Only the main one has a taskbar, and that is the default. Each ticked monitor gets its own window and its own scene, with its own snow and cats. The landscape doesn't continue from one monitor to the other.

The tray menu:

- a checkbox per monitor
- snowfall: light, normal, heavy
- pause
- start with Windows
- exit

### Performance

Measured on this PC with normal snowfall on one 4K monitor: about 7.5% of one processor core, 95 MB of memory and 2% of the RTX 2070. The app stops drawing when a full-screen or maximised window hides the monitor, when the PC is locked, and when the screen is off.

### Technology

| Option | Verdict |
|---|---|
| **C# with Direct3D 11** (recommended) | One small program with full control over the window. You already have the .NET 11 SDK. [Vortice](https://github.com/amerkoleci/Vortice.Windows) gives C# access to Direct3D; its newest version is a 4.0 beta, so we use 3.9.0, the last stable one. |
| Web page inside a C# app (WebView2) | Fastest for trying out looks, but keeps a browser engine running all day. |
| Web page inside Lively Wallpaper | No desktop code to write, but you depend on another app, and the tray menu is theirs. |
| Godot or Unity | Makes sense for full 3D (option D). Heavy for this. |

The scene knows nothing about Windows, so it can also be drawn straight to a picture. That makes it much easier to test and adjust.

## 5. Build order

Each step ends with something you can look at.

1. **Desktop layer** (built): a dark window behind the icons on the right monitor, with the tray menu. Check that icons still work and that it survives an Explorer restart.
2. **Snow** (built): falling, airflow, piling up, shifting, dragging the mouse through it, kept between runs.
3. **One cat** (built): walks, sits, rolls, shakes off snow, reacts to the mouse.
4. **More cats** (built): six cats with their own character, that chase and surprise each other.
5. **Snowballs and the snowman** (built).
6. **Test round:** one thorough round of tests over everything, instead of long tests after every step.

## After the test round

The test round of 27 December 2026 is done. What it found is fixed, apart from these points.

Only seen in daily use, so not tested separately: pausing under a full-screen window, on lock and with the screen off, with cats; both monitors ticked for a longer time; stutters in the first minute after a start.

Known and left as it is, because it is rare or hardly visible:

- A cat looks a bit stretched when it climbs a steep heap.
- Snow that slides off a sleeping cat into higher snow climbs up in it.
- Narrow piles of one flake wide show up now and then, and go away by themselves.
- About 1 in 70 snowmen isn't finished, mostly because there is too little snow where they start a ball.
- When three loose balls lie on other hills, the builders can't begin and give up after 7 minutes.
- A hat that a cat carries isn't saved, so after a restart they fetch a new one.
- After a long pile, the nearest hill has more than 10 layers on average for a short time.

## Later

- **In spring:** the landscape changes from snow to a meadow. That is why the project is called CatsLandscape. How it should look and what the cats do there still has to be worked out.

## What has and hasn't been checked

- **Checked on this PC, desktop layer:** the snow sits behind the icons and above the wallpaper; the other monitor keeps its own photo; both monitors ticked; a second start does nothing. After an Explorer restart the snow comes back by itself. Exiting brings back the original desktop exactly, and after a crash the next start and exit does the same.
- **Checked on this PC, snow:** after an exit and a new start, the same hills and snow are back.
- **Checked in a simulation:** steep piles roll out until no step is higher than one flake; no two flakes share a spot, and none keep hanging in the air; in nine minutes of snow on all hills no flake ever ended up higher; every hill stays between 5 and 10 layers on average, with light, normal and heavy snowfall; the mouse loses no flakes and leaves no holes; a fast sweep moves no lying snow; a damaged or missing snow file gives bare hills.
- **Checked in a simulation, cats:** with six cats, snowballs and a snowman no flake is lost or made; two cats finish a snowman in 10 to 14 minutes, also when the mouse interrupts them; balls and snowman are still there after saving and loading; snow files of older versions still load.
- **Checked in the test round, all in a simulation:** 18 hours of snow with six cats, balls and snowmen without a lost flake; 46 hours of cats; 14 hours with a mouse; 324 snowmen, also on smaller screens; restarts in nearly every phase of the building; clocks that go on after days.
- **Checked on this PC, installer:** installing 0.9.0 from GitHub, its own update to 1.0.0 with the snow kept and "Start with Windows" still off, and uninstalling. The installed copy draws the same picture as a local build.
- **Not checked:** the points on the real desktop above; the installer on another PC, with the SmartScreen warning.
