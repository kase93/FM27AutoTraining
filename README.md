# FM27 · Auto Training

BepInEx 6 (IL2CPP) mod for **Football Manager 27** that applies a **rotation of training schedules** you load to the team's free weeks, one after another.

In training overview, below responsabilities clic on AutoTraining. First set which training weeks you want and then set it on auto on a date you want. No clicks, no opening the training screen: it reads the weeks from the game's binding tree and applies them through the core event `EventFmxConfirmTrainingSchedule`.

## Install

If BepInEx 6 IL2CPP already installed in the game.
1. Copy `Fm27AutoTraining.dll` in `Football Manager 27\BepInEx\plugins\`.
2. Start.

## Three teams at once

`[Teams]` allows a different rotation per team:

```ini
MainSchedules    = A1, A2, A3, A4
ReserveSchedules = B1, B2, B3, B4
YouthSchedules   = u19
```

The mod walks the teams in order (main → reserve/B → youth): for each one it resolves its
`TeamReference` (`Club.MainTeam`, `Club.ReservesTeam`, `Club.YouthTeam`, falling back to
`Club.TrainingTeams` / `Club.YouthTeams` depending on `TeamType`), gets **its own** training
calendar and applies its own rotation.

Two safeguards:

- If the game returns the **same calendar** for two teams, the second one is skipped with a warning
  (the reserve's schedules are never applied to the main team).
- If a week is not under **human control**, nothing is sent and a warning is logged: in FM you must
  have the reserve/youth training under your control.


## Screenshots

![Training screen with the AutoTraining link](docs/img/screen.png)

| The `AutoTraining` link | The panel | Weeks filled by the cycle |
| --- | --- | --- |
| ![dock](docs/img/dock.png) | ![panel](docs/img/panel.png) | ![weeks](docs/img/weeks.png) |

## Build

```bash
~/.dotnet/dotnet.exe build src/Fm27AutoTraining -c Release \
  -p:FmGameDir="C:\Program Files (x86)\Steam\steamapps\common\Football Manager 27"
```

It copies the `.dll` into `BepInEx\plugins` by itself (if the game is running it warns and does not
break the build). To copy it by hand: `deploy.cmd` (it refuses while FM27 is open).

## License

MIT · unofficial, not affiliated with Sports Interactive or Sega.
