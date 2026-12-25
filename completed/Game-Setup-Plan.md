# Game setup plan

> **Archived plan.** Game setup is implemented. See the [UI checklist](../UI-Checklist.md) for outstanding acceptance checks and extensions. The original planning text follows.

[UI scope](../UI-Plan.md) · [Data contracts](../Data-Contracts.md) · [Table model](../Table-Model.md) · [Results](../Results-Plan.md) · [Build plan](Game-Setup-Build-Plan.md)

Game setup is where a user describes a table, the players at it and how much to simulate. The models and simulator inputs described here exist. The page does not. A [clickable mockup](../mockups/game-setup.html) shows the layout and awaits final approval. Items marked **Decision** were chosen while writing this plan and have not been individually confirmed.

## Page structure

Three sections, listed on the left: **Table**, **Players** and **Run**. The page opens on Players. A bar along the bottom always shows a one-line summary, the number of problems and the Run button. Clicking a problem goes to the control that fixes it.

Counting, strategy and entry rules are reached through a player, so they have no section of their own. Set table bet limits on this page and edit bets by count on the Results page.

The window can shrink to 1010 × 600. The table drawing shrinks to fit, and the open player panel sits beside it, so every seat stays visible.

## Approved look

Chosen on 2026-12-24. The mockups are the visual reference.

| Part | Choice | Reference |
|---|---|---|
| Table | **Evening.** Deep green felt on a dark background, a fine gold line and the payout printed on the table. Round numbered seats, with the analyzed player in gold. A curved line joins a player's two spots. | [Full mockup](../mockups/game-setup.html) |
| Strategy and counting editors | **Felt, with painting.** The same dark green and gold, rounded squares and a side panel showing the selected hand as cards. | [Look A](../mockups/strategy-looks.html#A-chart), with painting from [look B](../mockups/strategy-looks.html#B-chart) |

Navigation, saved players, the player panel, Table and Run stay light. The full mockup still shows the earlier light editors, and no mockup combines Felt with painting yet.

## Saved items

| Item | Contains | Never contains |
|---|---|---|
| **Basic strategy** | Changes to the hard, soft and pair charts, with backup actions | Anything that depends on the count |
| **Counting system** | Card tags, running or true count settings, starting counts, deviations, insurance | Bets |
| **Saved player** | One strategy, an optional counting system, second-spot and entry rules | Seat, bets, whether results are recorded |

Built-in items are Basic strategy, Hi-Lo and Knock-Out. They cannot be overwritten or deleted.

### What saving does

| Action | Effect |
|---|---|
| **Save** a strategy or counting system | Every player using it changes, in this setup and in any other setup when it is next opened. The button shows the reach, such as "Save (used by 3 players)". |
| **Save as new** | Creates a separate item and switches only the player being edited. |
| Edit a built-in item | Only **Save as new** is offered. |
| Change a placed player | Affects that seat only and marks it "modified". The user can then choose **Update saved player**, **Save as new player** or **Reset**. |
| Update a saved player | Every unmodified seat using it follows. Modified seats keep their changes. |
| Delete an item in use | Blocked, with a list of users and a way to choose a replacement. |

Completed runs and queued scenarios keep the inputs they were created with.

## Players section

A table drawn from above with the dealer at the top and seven seats around the edge. A tray of saved players sits beside it.

- Each occupied seat shows the player's name, counting system, strategy, and markers for modified, recorded and analyzed.
- Click an empty seat to add a saved or default player. Drag from the tray to a seat, or between seats to move.
- Click an occupied seat to open the player panel. Every drag action also has a keyboard and menu equivalent.
- A player with a second spot owns two linked seats, which need not be adjacent. Both open the same panel.
- Seats play in order from first to act to last. Empty seats do not affect the simulation.

### Player panel

| Part | Controls |
|---|---|
| Header | Name, saved player it came from, modified actions, duplicate, remove, **Show this player's results** |
| Counting | Counting system or None, **Edit**, **Use deviations** switch |
| Basic strategy | Strategy, **Edit chart** |
| Hands and entry | One spot, two spots, or a second spot at a chosen count. Play every round, or start in or out, enter at and leave at chosen counts |
| Results to record | Off or on. Optional win and loss counts, how often each play was made and full range of outcomes |

With no counting system, hide the deviations switch and every count-based choice. Turning **Use deviations** off also turns off insurance, because plain basic strategy never insures. The count still drives entry and, on the Results page, bets.

## Basic strategy chart

A full-page editor with Hard, Soft and Pairs tabs. The hand is on the side and the dealer card across the top. Each square is colored by its first action and also shows its letter, so color is never the only cue.

1. The chart opens for the current table's rules. A switch previews the other soft 17 rule.
2. Click a square to see the hand as cards in the side panel and choose the play from buttons. Where needed, choose its backup, for example "double, otherwise hit". Hard and soft squares must end in hit or stand. A pair can be set to "play as its total".
3. A change applies to both soft 17 rules unless the user limits it to one.
4. Changed squares have a corner mark. **Reset square** and **Reset all** return to the built-in play. With painting off, drag or Shift-click selects several squares.
5. **Paint** changes many squares quickly. Choose a play with its backup, then click or drag across squares. An eraser returns squares to the built-in play. Plays that a square cannot use are skipped. Escape turns painting off.

Painting is a switch that starts off, so clicking a square to inspect it never changes it. Painting follows the same soft 17 choice as other edits and also works by keyboard.

**Decision:** A strategy stores only its changed squares. The built-in chart underneath already adapts to deck count, soft 17 and double after split, so one saved strategy works across tables.

## Counting system editor

Two tabs. **Count** holds card tags, count type and insurance on one page, with each tag set under a picture of its card. **Deviations** holds the chart.

| Menu | Controls |
|---|---|
| **Card tags** | Ten whole-number tags, ace through ten. Shows whether the count is balanced. |
| **Count type** | Running or true count, rounding, deck-estimation step, starting count for each deck count |
| **Deviations** | The strategy chart, faded, with a number on squares that have deviations. Click to add "stand at +4 or higher" or "hit at 0 or lower", optionally for one soft 17 rule. Several per square are allowed. A strip in the side panel shows the play at every count. Choose a play and "and higher" or "and lower", then click the count where it starts. Painting applies one play, count and direction to several squares. |
| **Insurance** | Never, or at a chosen count and higher |

At the table, a deviation is tried first. If none applies, or its action is not allowed, the player follows the basic strategy square. When several "or higher" deviations apply, the highest number wins. "Or lower" works the opposite way. Overlapping "or higher" and "or lower" ranges on one square are an error.

For pairs, the pair square and its deviations are used before the hard or soft total. A deviation that matches what the strategy already does is labeled "no effect with this strategy" and kept.

Changing count type or tags leaves the deviation numbers alone but warns that they may no longer be right.

## Table section

| Group | Fields and defaults |
|---|---|
| Shoe | 1, 2, 4, **6** or 8 decks. Shuffle at a cut (**78 cards left**, also shown as percent and decks) or after fixed rounds. **0** burn cards |
| Dealer | **Stands** or hits on soft 17 |
| Payout | **3:2**, 6:5, 1:1 or custom |
| Doubling | **Any two cards** or limited totals. After splitting: **on** |
| Splitting | Up to **4** hands. Resplit aces: **off** |
| Surrender | None or **late** |
| Insurance | **Offered**, not offered, or blackjack only |
| Bets | Optional minimum and maximum in whole cents. Blank leaves that bound open. Limits apply to the initial bet per spot before splits and doubles. |
| Advanced | Early surrender, surrender by dealer card, after a split or on more than two cards, hitting split aces, splitting unlike tens, dealer's second card taken late and which bets are then lost |

Early surrender uses a fixed built-in policy that the chart cannot change yet. Show that beside the option. The built-in chart also assumes the dealer checks for blackjack, so a late second card shows a warning.

## Run section

- **Amount:** 10 million, **100 million** or 1 billion rounds, or a custom number of rounds or shoes. The 100 million default is a starting point to confirm against real precision and timing.
- **Advanced:** seed, worker count and low priority.
- **Running again** deals new cards, even with the same seed, so results can be combined for more precision. **Rerun with the same cards**, offered beside a matching saved result, deals that result's cards again.
- **Run** freezes the resolved inputs. If a matching saved result exists, offer **View saved result** beside Run.
- During a run, show progress with **Stop and save** and **Stop and discard**. The setup stays editable. On completion, offer **View results** without leaving the page automatically.
- **Add to queue** freezes the current setup as a scenario. The first version adds one at a time. Building a grid of rule combinations comes later.
- Table bet limits are frozen with each queued scenario or immediate run. The workspace remembers the limits for each saved result. Opening or rerunning a matching saved result uses the current limits, because they don't affect the cards.

## Problems shown to the user

| Level | Cases |
|---|---|
| Error, blocks Run | No players. Nobody certain to play the first round. No recorded player to analyze. Missing saved item. Count-based choice without a count. Impossible cut, burn or round total. Conflicting surrender rules. Square without a playable action. Overlapping deviations |
| Warning | Player can leave and re-enter at the same count. Chart does not match a late second card. Count edited under existing deviations. Cut deep enough that the shoe may run out |
| Note | Deviation has no effect |

**The first-round rule matters for back-counting.** The simulator stops with an error if every seat is empty at the start of a shoe. A lone back-counter therefore needs another player at the table. If everyone leaves later in a shoe, that shoe ends.

The count-edited warning belongs in the editor. The deep-cut warning appears below 20 cards plus 5 per occupied seat, from the [measured limits](../Validation.md#cards-left-at-the-cut). Shoes that end after fixed rounds have their own measured warning.

## Models and contracts

| Piece | Location | Role |
|---|---|---|
| Saved items, placed players, setup | [SetupModels.cs](../src/Blackjack.Application/Setup/SetupModels.cs) | Immutable models. Players refer to saved items by ID. A placed player's overrides are what "modified" means. |
| Library file | `SetupLibraryStore` in the same file | One versioned file, replaced atomically |
| Chart | [StrategyChart.cs](../src/Blackjack.Application/Setup/StrategyChart.cs) | Built-in chart read from the simulator, with a strategy's edits applied |
| Editing | [SetupEditing.cs](../src/Blackjack.Application/Setup/SetupEditing.cs) | Seat, saved player, delete, chart and deviation changes as pure functions |
| Run and queue | [SetupRun.cs](../src/Blackjack.Application/Setup/SetupRun.cs) | Runs a frozen setup, saves or discards it, finds a matching result, queues a scenario with its name, seed and size |
| Resolver | [SetupResolver.cs](../src/Blackjack.Application/Setup/SetupResolver.cs) | Setup and library in, frozen `SimulationConfig` and list of problems out |
| Workspace | `WorkspaceSnapshot.Setup` | Optional, so existing workspaces still open |
| Simulator input | [blackjack.h](../src/Blackjack.Native/include/blackjack.h) | Extended strategy and count text, `bj_builtin_chart_v2` |

The previous strategy text allowed one entry per square. A changed square could not also have a deviation, and backups always came from the built-in chart. The extension removes both limits and adds running counts, rounding and deck estimation. Older text still means the same thing, so existing results remain valid.

The resolver writes only differences from the built-in play, in a fixed order. Two setups that play identically therefore match the same saved results whatever their items are called.

## Not in the first version

- Entry rules that vary by shoe depth, return delays, exit restrictions, shuffle on exit and search time. The C++ engine has them, but the C# connection does not.
- Fractional or suit-specific tags, side counts, fractional thresholds and exact-card exceptions.
- Preset deviation lists such as the Illustrious 18. Each needs a cited source and checks before shipping.
- Bonus payouts and exposed burn cards.

## Delivery order

The [build plan](Game-Setup-Build-Plan.md) has the stages, checks and decisions to confirm. In short: finish the mockup and approve it, then build the page shell with Table and Run, Players, the strategy chart, the counting editor and the queue.

Opening a running-count result on the Results page sets the bet ramp to running count. The ramp covers −20 to +20, so Knock-Out in an eight-deck shoe, which starts at −28, puts its lowest counts in the end cell.

## Acceptance

- Change 16 against 10 in a strategy used by two players. Both change. Save as new from one, change it again, and only that player changes.
- Give one square both a basic change and two deviations. Check each count range against a scripted hand.
- Move a saved player to another seat and into another workspace. Settings travel, but the seat, recording and analysis choices do not.
- Rename and reorder saved items. The existing result still matches.
- Edit a strategy after a run and after queueing. The saved result and queued scenario are unchanged.
- Complete every table action by keyboard. Meet the [response targets](../UI-Plan.md#responsiveness-and-live-resizing) with the chart open during a run.

[SetupChecks.cs](../tests/Runner/SetupChecks.cs) and [SetupRunChecks.cs](../tests/Runner/SetupRunChecks.cs) cover the model and simulator parts of this list. The page behavior has no tests yet.
