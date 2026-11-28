# FM27 · Auto Training

BepInEx 6 (IL2CPP) mod for **Football Manager 27** that applies a **cycle of training schedules** to
a team's upcoming weeks: you list the schedules once, press Apply, and the mod writes them week after
week. With **ANNUAL REFILL** on it repeats every season, for the main team, the B team and the U19s.

[**Download the latest release**](https://github.com/kase93/FM27AutoTraining/releases/latest) ·
unofficial, not affiliated with Sports Interactive or Sega.

## Screenshots

![Training screen with the AutoTraining link](docs/img/screen.png)

![The AutoTraining panel](docs/img/panel.png)

## Install

Requires **BepInEx 6 (IL2CPP, win-x64)** already installed in the game folder.

1. Copy `Fm27AutoTraining.dll` into `Football Manager 27\BepInEx\plugins\`.
2. Start the game.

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

## How it works

Training has no domain API: the tree is exposed through `SI.Bindable` bindings and the state changes
through a core event. The mod creates its own binding node, hangs context values on it
(`Human`, `team`, `Date`), and reads the weeks. A write is a clone of
`Human.TrainingCalendar.GeneralTrainingHumanControlled` — with the schedule name set — sent as the
`EventFmxConfirmTrainingSchedule` core event. One step per frame, all on the main thread.

[`docs/01-findings.md`](docs/01-findings.md) documents every path, event id and trap.

## Teams

For each team it resolves a `TeamReference` (`Club.MainTeam`, `Club.ReservesTeam`, `Club.YouthTeam`,
falling back to `Club.TrainingTeams` / `Club.YouthTeams` by `TeamType`) and applies that team's own
cycle to its own calendar. Two guards: if the game hands out the **same calendar** for two teams the
second is skipped with a warning; if a week is **not under human control** nothing is sent.

## Config

`BepInEx\config\fm27.autotraining.cfg` (created on first launch), sample in
[`config/fm27.settraining.cfg`](config/fm27.settraining.cfg). The cycle itself lives in
`BepInEx\config\fm27.autotraining.selection.txt`, saved by the panel.

| Key | Default | Meaning |
| --- | --- | --- |
| `SetTraining/Schedules` | empty | Fallback cycle for the main team |
| `Teams/MainSchedules` `ReserveSchedules` `YouthSchedules` | empty | Per-team cycle, comma or `;` separated |
| `AutoTraining/MaxWeeks` | 60 | Weeks scanned per run |
| `AutoTraining/SkipWeeks` | 1 | Weeks skipped from today |
| `AutoTraining/OnlyEmpty` | false | Only write weeks that have no schedule yet |
| `AutoTraining/DryRun` | false | Log the plan, send nothing |
| `Season/Month` `Day` `Weeks` | 6 / 1 / 52 | Refill date and number of weeks |
| `Season/AutoRollover` | true | Refill automatically |

## Logs

`BepInEx\LogOutput.log`, lines tagged `[AutoTraining]`:

```powershell
Select-String -Path "C:\Program Files (x86)\Steam\steamapps\common\Football Manager 27\BepInEx\LogOutput.log" -Pattern "AutoTraining" | Select-Object -Last 30
```

`plan: N weeks to change`, `N sent and N to verify`, `verification: N/N`, `cannot find schedule "…"`
are the lines worth reading first.

## Build

```bash
~/.dotnet/dotnet.exe build src/FM27AutoTraining -c Release \
  -p:FmGameDir="C:\Program Files (x86)\Steam\steamapps\common\Football Manager 27"
```

The build copies the `.dll` into `BepInEx\plugins` itself; if the game is running it warns and the
build still succeeds. `deploy.cmd` does the copy by hand and refuses while FM27 is open.

## License

MIT — see [LICENSE](LICENSE).
