# Zipline Arrow

An arrow with a coil of rope tied round it. Shoot it into something and it holds one end of the rope. A second arrow appears nocked on your bow, carrying the other end. Shoot that one, and the rope pulls tight between the two arrows into a zipline. Hook your bow over the line and ride it, or climb along it.

By Epic. A MelonLoader mod for A Township Tale.

## Install

1. Install MelonLoader on the game.
2. Put `ZiplineArrow.dll` in the `Mods` folder of the **server** and of **every player's game**. Both sides need it: the server makes the lines, and each player's game draws them and lets you ride them.
3. **SyncLib** is needed for the workbench recipe. Put it in the `Mods` folder on the server and on every player's game too.

## Using it

### Making a Zipline Arrow
- **At the workbench:** a **stick + a rope clump**.
- **The recipe page:** it turns up in loot as a random recipe page, the same way the game's own recipe pages do. Letting go of the original page adds it to your recipe book. To craft, open the book, tear out a copy of the Zipline page and put that copy on the workbench.
- **Or spawn the page:** set `Verbose` to true in the server's settings, and the server's log prints the page's prefab number at start-up (`Recipe page 'ATT_ZiplineArrowRecipe' is prefab N`). Spawn it with `spawn <player> N`.
- **Or spawn the arrow:** `spawn <player> 46068`
- Fit an arrowhead and feathers as usual. It's a real arrow shaft underneath.

### Stringing a line
1. **First shot:** shoot the Zipline Arrow into a tree, a wall or the ground. It has to **stick**. One that bounces off, or sticks in a creature, doesn't hold the rope.
2. **Second arrow:** when the first one sticks, a copy of it (same arrowhead and feathers) appears **nocked on your bow**, carrying the rope. You don't need to carry a second arrow.
3. **Second shot:** shoot it. Where it sticks, 3 to 120 m away, the rope pulls tight into a zipline. If it misses, the rope stays loaded: pick the arrow up and try again. The rope waits 90 seconds for the second shot.

The loaded second arrow only lasts as long as its rope. It disappears when the rope is dropped or the line comes down, and any part pulled off it disappears too, so it can't be kept as a free arrow. If you aren't holding a bow, or one already has an arrow nocked, no copy is made, and your next arrow carries the rope instead.

### Riding
- Hold your bow against the line and hold the bow hand's **trigger**: the bow hooks on.
- You follow the rope wherever it goes, hanging under it. Downhill you speed up, on the level you coast and slowly stop, and you brake to a stop just before either end.
- **Let go of the trigger** to drop off. You keep your speed.

### Climbing
With the **climbing skill**, grab the line with an empty hand and climb along it like any other climbable surface. Holding the rope uses **no climbing stamina**.

### Taking a line down
Pull either arrow out. Lines aren't saved: after a server restart the first arrow is still stuck where it was, but the line is gone, so shoot again.

## Settings

In `UserData/MelonPreferences.cfg`, under `[ZiplineArrow]`. "Server" settings go in the server's file; "your game" settings go in each player's own file.

| Setting | Default | Where | What it does |
|---|---|---|---|
| `MaxLength` | 120 | server | Longest line (m). |
| `MinLength` | 3 | server | Shortest line (m). |
| `WaitSeconds` | 90 | server | How long the rope stays loaded for the second shot. |
| `AutoLoadSecond` | true | server | Nock a copy of the first arrow on your bow to carry the rope. |
| `SecondMustBeZipline` | false | server | With `AutoLoadSecond` off: true means the far end needs a second Zipline Arrow. |
| `Sag` | 0.02 | server | How much the line droops, as a share of its length. |
| `GrabReach` | 0.3 | your game | How close the bow must be to the line to hook on (m). |
| `HookWithTrigger` | true | your game | false: touching the line hooks on, and a trigger press drops you off. |
| `MaxSpeed` | 16 | your game | Top speed on the line (m/s). |
| `Gravity` | 1 | your game | How strongly a slope speeds you up (1 = real gravity). |
| `Friction` | 0.6 | your game | How quickly you slow down on the level (m/s every second). |
| `HookHeight` | 0.04 | your game | How far above the rope the bow sits while riding (m). |
| `Climbable` | true | your game | Players with the climbing skill can climb the line, using no stamina. |
| `RopeThickness` | 2.4 | your game | Rope thickness in cm (looks only). |
| `Verbose` | false | both | Log shots, lines, rides and climbing, and the recipe page's prefab number, for testing. |

## IDs

| | |
|---|---|
| Zipline Arrow | item `0x5A495001`, prefab `46068` |
| Loaded second arrow | item `0x5A495002`, prefab `48769` (made by the server only) |
| Workbench recipe key | `ZiplineArrow/Workbench/v1` |

If another mod uses prefab 46068 or 48769, the two can't be installed together.

## Building from source

Needs the .NET SDK, and a copy of the game with MelonLoader and SyncLib installed.

```
dotnet build -c Release -p:GameDir="C:\path\to\A Township Tale\\" -p:SyncLibPath="C:\path\to\SyncLib.dll"
```

The DLL ends up in `bin/Release`.

## License

MIT. See `LICENSE`.
