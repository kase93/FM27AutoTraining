# 01 · Findings: where training lives in FM27

Everything here is **observed** in the game binary (`BepInEx/interop/*.dll`) and in the code of
*Save My Time* 0.8.1 (`_ref/savemytime/`, decompiled with ilspycmd), not assumed.

## 0. Summary

Training has **no** accessible domain API: the simulation is native and is only exposed as a tree
of *bindings* (`SI.Bindable`) plus core events (`FM.GamePlugin.InteropEventIDs`).
Read = create your own node, hang context values on it (`Human`, `team`, `Date`) and read paths.
Write = send a core event with a `Record` (`SI.Core.Record`) as payload.

## 1. Services

```csharp
SI.Core.GameSubsystems.TryGet(out SI.Bindable.BindingSubsystem bindings);   // data tree
SI.Core.GameSubsystems.TryGet(out SI.Core.EventSubsystem events);           // UI→core events
Thread: main only. One step per frame.
```

`SI.Bindable.BindingSubsystem : Bindings`. Real methods (not the reflector's `<Invalid>` ones):

```csharp
Key  Create(ref ReadOnlySpan<char> path, NodeFlags flags = None);
void Set(ref Key key, TypedValue value, SetFlags setFlags = UpdateHandler);
Key  Bind(ref ReadOnlySpan<char> path, Il2CppSystem.Object owner, ValueChangedCallback cb);
void Unbind(ref Key key, ValueChangedCallback cb);
void Remove(ref Key key);
TypedValue Get(ref Key key);
TypedValue Get(ReadOnlySpan<char> path);
IReadOnlyNode GetNode(ref Key key);
```

The `ReadOnlySpan<char>` values are `Il2CppSystem.ReadOnlySpan<char>`
(`Il2CppSystem.MemoryExtensions.AsSpan`). `Bindings.NodeFlags`, `Bindings.SetFlags` and
`Bindings.Key` are **nested types**.

## 2. Tree paths

| Path | Type |
| --- | --- |
| `game.GameCurrentManager` | `FM.UI.PersonReference` |
| `game.GameCurrentManager.UniqueId` | `System.String` |
| `game.GameCurrentManagerClubTeam.Club.MainTeam` | `FM.UI.TeamReference` |
| `game.CurrentGameDate` | `FM.GamePlugin.GameDate` |
| `game.GameProcessing` / `game.GameSaving` / `game.IsDuringMatch` | `bool` |

Own context (a node created by the mod, with values we set):

```
<ctx>.Human = PersonReference      (manager)
<ctx>.team  = TeamReference
<ctx>.Date  = GameDate             ← the week to read
<ctx>.Human.TrainingCalendar                     → FM.UI.CalendarReference
<ctx>.Human.TrainingCalendar.IsTrainingCalendar   → bool
```

Once the calendar is resolved, a simpler node can be used:

```
<cal>.calendar = CalendarReference
<cal>.Date     = GameDate
<cal>.calendar.TrainingScheduleWeek                    → node (null = end of the horizon)
<cal>.calendar.TrainingScheduleWeek.WeekStartDate       → GameDate
<cal>.calendar.TrainingScheduleWeek.CanEditTrainingSchedule → bool
<cal>.calendar.TrainingScheduleWeek.TrainingScheduleID  → numeric (0/empty = no schedule)
<cal>.calendar.TrainingScheduleWeek.TrainingScheduleName→ visible text
<cal>.calendar.TrainingScheduleWeek.Monday … Sunday     → that day's session (Record or null)
```

That is: **a week is read by changing only `Date`**; there is no need to open the UI.

## 3. Schedule library

```
<cal>.calendar.TrainingScheduleCategoryDropdown     → list of rows (Record)
   row.RowData(0x5271c2c4) = { Display(0x7174bb16), Value(0x7075b06c) }
   Custom category  ⇔  Value is SI.Core.DynamicNumber == "7"
<cal>.TrainingScheduleCategory = <record of the Custom category>
<cal>.calendar.TrainingSchedules                    → list of schedules
   entry.Name(0x6e616d65)        text
   entry.Available(0x6456a0ed)   bool
   entry.EventData(0x65766574)   Record  ← the payload that gets applied
      EventData.Id(0x756e6f64)   string = schedule id
```

Schedules imported from `.fmf` show up here under the **Custom** category.

## 4. Applying a schedule to a week

Event `EventFmxConfirmTrainingSchedule = 1632595570`, target = the `CalendarReference`,
payload = a `DynamicReference` with three keys:

```
0x43746165 (Date)      = GameDate(monday)
0x65766574 (EventData) = deep clone of entry.EventData
0x6d61736e (Control)   = clone of <cal>.calendar.GeneralTrainingHumanControlled
                          (must carry 0x7665726f = true)
```

```csharp
events.SendEvent(new FM.GamePlugin.EventToPlugin {
    Target = calendarRef, ID = InteropEventIDs.EventFmxConfirmTrainingSchedule,
    DataToSend = TypedValue.Create<Record>(payload) });
```

Requirements the game checks before accepting it (the same ones *Save My Time* validates):
`IsTrainingCalendar == true`, `CanEditTrainingSchedule == true`,
`WeekStartDate == payload Date`, human control active.

Verification: after sending, that week's `TrainingScheduleID` becomes the applied id.

## 4-bis. Importing `.fmf` without a dialog

`EventLoadAddOn = 1330932841`, target `app` (`FM.UI.ApplicationReference`), payload:

```
{ 1415930221 (Team)     = TeamReference,
  1936487524 (Selected) = { 1818715758 FileName, 1718052462 Folder, 1851878758 Title } }
```

The catalogue the game knows is read from `app.AddOnsList` (a list of `{FileName, Folder}`);
`app.DefaultAddOnSaveMethod` carries the `Value` (0x7075b06c) the handler uses as `AddOnType`
(`SCHEDULE_TYPE_HANDLER` for schedules).

What is **not** verified: whether the handler compares `Title` with the title embedded in the
`.fmf` (the file is compressed/encrypted with an `afe`/`fmf` header, so it cannot be read by hand).
If it does compare, the title has to be read from the native dialog — which is what *Save My Time*
does (`NativeTrainingAdapterImport` captures the real `Selected` record from the UI).

## 5. Other useful events (from the real enum, 889 lines)

| Event | Id |
| --- | --- |
| `EventLoadAddOn` (import `.fmf`) | `1330932841` |
| `EventSaveAddOn` / `EventConfirmSaveAddOn` | `1749304659` / `911571250` |
| `EventFmxBeginCustomTrainingSchedule` | `1132029239` |
| `EventFmxSaveCustomTrainingSchedule` | `829774452` |
| `EventFmxClearTrainingSchedule` | `2053720650` |
| `EventFmxCopyTrainingWeek` / `Paste` / `Reset` | `962751567` / `1500406048` / `1181373009` |
| `EventFmxSetTrainingIntensity` | `1681470056` |

The full enum is in `_ref/InteropEventIDs.cs`.

## 5-bis. What took work to find (validated in a save)

| Point | What really happens |
| --- | --- |
| `TrainingScheduleWeek` | Read by changing `Date` on a new node; it takes a few frames to materialise. A week that does not materialise **does not invalidate the rest**: it is skipped and the run continues. |
| `GeneralTrainingHumanControlled` | Not ready on the first frame. Retrying is needed (~1 s) and, if it still fails, **a second pass** at the end: the first week of every batch usually fails while warming up. |
| Verification | Reading the week right after sending returns `null`: the node has to be built, wait ~8 frames and retry the read. |
| Idempotence | Comparing `TrainingScheduleName` with the expected name avoids re-sends; a second run reports `0 weeks to change · N already correct`. |
| Cycle anchor | Stored in `%TEMP%\fm27settraining\anchor.txt`; without it, every run would restart the cycle at C1 and shift the order. |
| `IsTrainingCalendar` | The valid path is `<node>.calendar.IsTrainingCalendar` (calendar form) or `Human.TrainingCalendar.IsTrainingCalendar`; do not mix them. |

## 5-ter. Several teams (main / reserve / youth)

The club exposes the relations (`gateway: game.GameCurrentManagerClubTeam.Club.`):

| Path | Content |
| --- | --- |
| `MainTeam` | `FM.UI.TeamReference` of the first team |
| `ReservesTeam` | reserve / B team |
| `YouthTeam` | youth team (also `HighestLevelYouthTeam`) |
| `Teams`, `TrainingTeams`, `YouthTeams` | lists of `TeamReference` |

Useful fields of every `TeamReference`: `UniqueId`, `Name`, `TeamType`, `Club.UniqueId`,
`CanViewTraining`.

The calendar resolves the same way as with the main team (node with `Human` + `team` + `Date`), but
it is **not confirmed** that `Human.TrainingCalendar` returns the calendar of the node's `team`
instead of the team the manager has selected. That is why the mod:

1. Records the native identity (`m_id`) of the team and of the calendar of every target.
2. If two targets return the **same** calendar, it skips the second one (writes nothing).
3. Checks `HumanControlled` before every send.

If the reserve comes back with the main team's calendar, the log says so and the pending step is
opening that team's training screen (as *Save My Time* does with its `Navigation`) so the context
changes.

## 5-quater. Annual fill

There is no "end of season" event in the tree: it uses `game.CurrentGameDate` and a 21-day window
around 1 June (`[Season]`). The cycle anchor is stored in `%TEMP%\fm27settraining\anchor.txt` and
reset on every fill, so the season starts at `C1`.

## 6. Known traps

- **Do not dispatch UI events** (`VisualElement.SendEvent`): `AccessViolationException`
  (confirmed by `docs/06-auto-read.md` in the ProjectFM27Skin project).
- Injected key presses do not reach Unity → file-based command channel.
- Property names are 32-bit hashes: compare them as hex, not as text.
- Schedules appear duplicated per language: keep the first one by `Id`.
- `TrainingScheduleWeek` becomes `null` past the plannable horizon: that is the end.
