# Changelog

## v1.0.2

- **ANNUAL REFILL** now fires on **1 July** instead of 1 June (the season ends in June/July).
  Existing `config/fm27.settraining.cfg` files keep their own `Month` value.
- The refilled year is marked as done only when the run **completes**: a refill cut short (game
  closed, stopped, a skipped team) retries once and no longer blocks the season for good.

## v1.0.1

- The `SI.Bindable` cache is dropped when the career changes (main menu, another save), so keys from
  the previous career are no longer reused.
- MIT license.

## v1.0.0

First public release.

- `AutoTraining` link docked next to the `Training Schedule` title (Training → Overview).
- **Main / B / U19** tabs, each with its own cycle of up to 12 weeks.
- **Apply** writes the cycle to the upcoming editable weeks, verifies every week and reports
  `N sent · N verified · N failures`.
- **ANNUAL REFILL**: day + on/off; refills all three teams after the season rolls over, waits for a
  quiet moment, resets itself if you load an earlier save.
- Locked weeks (`Full Week of Rest`) are skipped without consuming the week budget.
- Per-team resolver for main / reserve / youth, retried while the club lists are still loading.
