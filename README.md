# FM27 · Auto Training

BepInEx 6 (IL2CPP) mod for **Football Manager 27** that applies a **cycle of training schedules** to
a team's upcoming weeks: you list the schedules once, press Apply, and the mod writes them week after
week. With **ANNUAL REFILL** on it repeats every season, for the main team, the B team and the U19s.

![Training screen with the AutoTraining link](docs/img/screen.png)

## Install

Requires **BepInEx 6 (IL2CPP, win-x64)** already installed in the game folder.

1. Copy `Fm27AutoTraining.dll` into `Football Manager 27\BepInEx\plugins\`.
2. Start the game.

![The AutoTraining panel](docs/img/panel.png)

## Use

Training → Overview → click the **AutoTraining** link next to the `Training Schedule` title.

- **Main / B / U19** tabs — one cycle per team.
- **CYCLE** — the `+` in the header appends a week (max 12). Click a row to pick the schedule, `×`
  removes it. The cycle repeats over the scanned weeks.
- **Apply** — writes the cycle to the upcoming editable weeks of the selected team, reads each week
  back and reports `N sent · N verified · N failures`.
- **ANNUAL REFILL** — day of the year (default June 1) plus `auto` on/off. When the date passes and
  nothing else is running, all three teams are refilled.

Locked weeks (`Full Week of Rest`) are skipped and do not consume the week budget. A week is only
written when you actually control that team's training.


## License

MIT · unofficial, not affiliated with Sports Interactive or Sega.
